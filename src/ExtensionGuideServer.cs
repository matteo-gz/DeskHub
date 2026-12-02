using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace DeskHub
{
    public sealed class ExtensionGuideServer : IDisposable
    {
        private const int FirstPort = 47331;
        private const int LastPort = 47340;

        private readonly object _gate = new object();
        private TcpListener _listener;
        private Thread _thread;
        private volatile bool _running;
        private bool _busy;
        private GuidePackage _package;

        public string GuideUrl { get; private set; }

        public void Publish(ManagedAppRecord app, string stageDir)
        {
            if (app == null) throw new ArgumentNullException("app");
            if (string.IsNullOrWhiteSpace(stageDir) || !File.Exists(Path.Combine(stageDir, "manifest.json")))
            {
                throw new InvalidOperationException("扩展目录里没有 manifest.json，无法提供下载。");
            }

            GuidePackage package = new GuidePackage();
            package.Id = string.IsNullOrWhiteSpace(app.Id) ? "extension" : app.Id.Trim();
            package.Name = string.IsNullOrWhiteSpace(app.Name) ? package.Id : app.Name.Trim();
            package.Tagline = app.Tagline ?? "";
            package.StageDir = stageDir;
            package.Version = BrowserExtensionService.ReadManifestVersion(stageDir);
            if (string.IsNullOrWhiteSpace(package.Version)) package.Version = "1.0.0";
            package.ZipName = SanitizeFileToken(package.Id) + "-" + SanitizeFileToken(package.Version) + ".zip";
            package.ZipBytes = CreateZip(stageDir);

            lock (_gate)
            {
                _package = package;
            }
        }

        public void EnsureStarted()
        {
            lock (_gate)
            {
                if (_running && _listener != null) return;

                TcpListener started = null;
                int port = 0;
                for (int candidate = FirstPort; candidate <= LastPort; candidate++)
                {
                    TcpListener listener = new TcpListener(IPAddress.Loopback, candidate);
                    try
                    {
                        listener.Start();
                        started = listener;
                        port = candidate;
                        break;
                    }
                    catch
                    {
                        try { listener.Stop(); } catch { }
                    }
                }

                if (started == null)
                {
                    throw new InvalidOperationException("本机安装页端口被占用，无法在 127.0.0.1 上提供下载。");
                }

                _listener = started;
                _running = true;
                GuideUrl = "http://127.0.0.1:" + port.ToString() + "/";
                _thread = new Thread(AcceptLoop);
                _thread.IsBackground = true;
                _thread.Name = "DeskHub Extension Guide";
                _thread.Start();
            }
        }

        public void OpenInBrowser()
        {
            EnsureStarted();
            if (string.IsNullOrEmpty(GuideUrl))
            {
                throw new InvalidOperationException("安装页还没有启动。");
            }

            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = GuideUrl;
            psi.UseShellExecute = true;
            Process proc = Process.Start(psi);
            if (proc != null) proc.Dispose();
        }

        public void Dispose()
        {
            _running = false;
            TcpListener listener = _listener;
            _listener = null;
            if (listener != null)
            {
                try { listener.Stop(); } catch { }
            }
        }

        private void AcceptLoop()
        {
            TcpListener listener = _listener;
            while (_running && listener != null)
            {
                TcpClient client = null;
                try
                {
                    client = listener.AcceptTcpClient();
                }
                catch
                {
                    if (!_running) break;
                    continue;
                }

                TcpClient captured = client;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        HandleClient(captured);
                    }
                    catch
                    {
                    }
                    finally
                    {
                        try { captured.Close(); } catch { }
                    }
                });
            }
        }

        private void HandleClient(TcpClient client)
        {
            client.ReceiveTimeout = 4000;
            client.SendTimeout = 8000;
            using (NetworkStream stream = client.GetStream())
            {
                string headerText = ReadHeaders(stream);
                if (string.IsNullOrEmpty(headerText))
                {
                    WriteBytes(stream, 400, "Bad Request", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("请求无效"), null);
                    return;
                }

                string[] lines = headerText.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length == 0)
                {
                    WriteBytes(stream, 400, "Bad Request", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("请求无效"), null);
                    return;
                }

                string[] parts = lines[0].Split(' ');
                if (parts.Length < 2)
                {
                    WriteBytes(stream, 400, "Bad Request", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("请求无效"), null);
                    return;
                }

                string method = parts[0].ToUpperInvariant();
                if (method != "GET" && method != "HEAD" && method != "POST")
                {
                    WriteBytes(stream, 405, "Method Not Allowed", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("不支持这个请求"), null);
                    return;
                }

                string target = parts[1];
                string path = target;
                int q = target.IndexOf('?');
                if (q >= 0)
                {
                    path = target.Substring(0, q);
                }
                try
                {
                    path = Uri.UnescapeDataString(path);
                }
                catch
                {
                    path = "/";
                }
                if (path.Length > 1) path = path.TrimEnd('/');
                if (path.IndexOf("..", StringComparison.Ordinal) >= 0)
                {
                    WriteBytes(stream, 400, "Bad Request", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("路径无效"), null);
                    return;
                }

                GuidePackage package;
                lock (_gate)
                {
                    package = _package;
                }

                if (path == "/install/chrome" || path == "/install/edge")
                {
                    WriteInstallResponse(stream, package, path.EndsWith("/edge", StringComparison.OrdinalIgnoreCase) ? "edge" : "chrome");
                    return;
                }

                string userAgent = HeaderValue(lines, "User-Agent");
                if (path == "/" || path == "/index.html")
                {
                    byte[] html = Encoding.UTF8.GetBytes(BuildPage(package, BrowserFromUserAgent(userAgent)));
                    if (method == "HEAD") html = new byte[0];
                    WriteBytes(stream, 200, "OK", "text/html; charset=utf-8", html, null);
                    return;
                }

                if (package != null && string.Equals(path, "/download/" + package.ZipName, StringComparison.OrdinalIgnoreCase))
                {
                    string disposition = "Content-Disposition: attachment; filename=\"" + package.ZipName + "\"\r\n";
                    byte[] body = method == "HEAD" ? new byte[0] : package.ZipBytes;
                    WriteBytes(stream, 200, "OK", "application/zip", body, disposition);
                    return;
                }

                WriteBytes(stream, 404, "Not Found", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("DeskHub 没有这个页面"), null);
            }
        }

        private void WriteInstallResponse(NetworkStream stream, GuidePackage package, string browserId)
        {
            string message;
            bool ok = false;
            if (package == null || string.IsNullOrEmpty(package.StageDir))
            {
                message = "安装页还没有准备好，请从 DeskHub 重新打开。";
            }
            else if (!TryBeginInstall())
            {
                message = "正在安装，请稍等。";
            }
            else
            {
                try
                {
                    BrowserExtensionLoader.Install(browserId, package.StageDir);
                    BrowserExtensionService.Invalidate(package.Id);
                    ok = true;
                    message = "已经装进 " + (browserId == "edge" ? "Edge" : "Chrome") + "。";
                }
                catch (Exception ex)
                {
                    message = string.IsNullOrWhiteSpace(ex.Message) ? "安装没有完成。" : ex.Message;
                }
                finally
                {
                    EndInstall();
                }
            }

            byte[] json = Encoding.UTF8.GetBytes("{\"ok\":" + (ok ? "true" : "false") + ",\"message\":\"" + JsonEscape(message) + "\"}");
            WriteBytes(stream, 200, "OK", "application/json; charset=utf-8", json, null);
        }

        private bool TryBeginInstall()
        {
            lock (_gate)
            {
                if (_busy) return false;
                _busy = true;
                return true;
            }
        }

        private void EndInstall()
        {
            lock (_gate)
            {
                _busy = false;
            }
        }

        private static string BuildPage(GuidePackage package, string browser)
        {
            if (package == null)
            {
                return PageShell("安装", "<p class=\"lead\">请先从 DeskHub 打开这个页面。</p>");
            }

            string first = string.Equals(browser, "edge", StringComparison.OrdinalIgnoreCase) ? "edge" : "chrome";
            string second = first == "edge" ? "chrome" : "edge";
            StringBuilder body = new StringBuilder();
            body.Append("<p class=\"kicker\">DeskHub</p>");
            body.Append("<h1>").Append(Html(package.Name)).Append("</h1>");
            body.Append("<p class=\"lead\">点一下就装进浏览器。</p>");
            body.Append(InstallButton(first));
            body.Append(InstallButton(second));
            body.Append("<p class=\"hint\">会自动在浏览器打开扩展页、开启开发者模式并加载扩展，不会关闭当前打开的网页。</p>");
            body.Append("<p id=\"status\" class=\"status\"></p>");
            body.Append("<script>");
            body.Append("document.querySelectorAll('[data-browser]').forEach(function(btn){");
            body.Append("btn.addEventListener('click',function(){");
            body.Append("var name=btn.getAttribute('data-browser');");
            body.Append("var status=document.getElementById('status');");
            body.Append("status.textContent='正在安装到 '+(name==='edge'?'Edge':'Chrome')+'，请稍候…';");
            body.Append("btn.disabled=true;");
            body.Append("fetch('/install/'+name,{method:'POST'}).then(function(r){return r.json();}).then(function(data){");
            body.Append("status.textContent=(data&&data.message)||'已完成';btn.disabled=false;");
            body.Append("}).catch(function(){status.textContent='安装请求已发送，请查看浏览器扩展页。';btn.disabled=false;});");
            body.Append("});});");
            body.Append("</script>");
            return PageShell("安装 " + package.Name, body.ToString());
        }

        private static string InstallButton(string browserId)
        {
            bool edge = browserId == "edge";
            return "<button class=\"go" + (edge ? " edge" : "") + "\" type=\"button\" data-browser=\"" + browserId + "\">安装到 " + (edge ? "Edge" : "Chrome") + "</button>";
        }

        private static string PageShell(string title, string body)
        {
            StringBuilder html = new StringBuilder();
            html.Append("<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
            html.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
            html.Append("<title>").Append(Html(title)).Append("</title>");
            html.Append("<style>");
            html.Append("body{margin:0;background:#eef2ff;color:#0f172a;font:16px/1.55 'Segoe UI','Microsoft YaHei',sans-serif;}");
            html.Append("main{max-width:680px;margin:40px auto;padding:28px 28px 22px;background:#fff;border:1px solid #e2e8f0;border-radius:16px;}");
            html.Append(".kicker{margin:0 0 8px;color:#4f46e5;font-size:13px;font-weight:700;}");
            html.Append("h1{margin:0;font-size:28px;}");
            html.Append(".lead{margin:8px 0 0;color:#475569;}");
            html.Append("button.go{display:block;width:100%;margin-top:14px;padding:14px 16px;border:0;border-radius:12px;background:#4f46e5;color:#fff;font:700 18px 'Segoe UI','Microsoft YaHei',sans-serif;cursor:pointer;}");
            html.Append("button.go.edge{background:#0f766e;}");
            html.Append("button.go:disabled{opacity:.65;cursor:wait;}");
            html.Append(".hint{margin:16px 0 0;color:#64748b;font-size:14px;}");
            html.Append(".status{min-height:1.4em;margin:12px 0 0;font-weight:650;}");
            html.Append("</style></head><body><main>");
            html.Append(body);
            html.Append("</main></body></html>");
            return html.ToString();
        }

        private static string JsonEscape(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            StringBuilder sb = new StringBuilder();
            foreach (char c in value)
            {
                if (c == '\\') sb.Append("\\\\");
                else if (c == '"') sb.Append("\\\"");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\n') sb.Append("\\n");
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private static string BrowserFromQuery(string query)
        {
            if (string.IsNullOrEmpty(query)) return "";
            string[] pairs = query.Split('&');
            foreach (string pair in pairs)
            {
                string[] kv = pair.Split(new char[] { '=' }, 2);
                if (kv.Length == 0) continue;
                if (!string.Equals(kv[0], "browser", StringComparison.OrdinalIgnoreCase)) continue;
                string value = kv.Length > 1 ? kv[1] : "";
                try { value = Uri.UnescapeDataString(value); } catch { }
                if (string.Equals(value, "edge", StringComparison.OrdinalIgnoreCase)) return "edge";
                if (string.Equals(value, "chrome", StringComparison.OrdinalIgnoreCase)) return "chrome";
            }
            return "";
        }

        private static string BrowserFromUserAgent(string userAgent)
        {
            if (string.IsNullOrEmpty(userAgent)) return "";
            if (userAgent.IndexOf("Edg/", StringComparison.OrdinalIgnoreCase) >= 0) return "edge";
            if (userAgent.IndexOf("Chrome/", StringComparison.OrdinalIgnoreCase) >= 0) return "chrome";
            return "";
        }

        private static string HeaderValue(string[] lines, string name)
        {
            string prefix = name + ":";
            for (int i = 1; i < lines.Length; i++)
            {
                if (lines[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return lines[i].Substring(prefix.Length).Trim();
                }
            }
            return "";
        }

        private static string ReadHeaders(NetworkStream stream)
        {
            MemoryStream ms = new MemoryStream();
            byte[] buffer = new byte[1];
            int seenCrLf = 0;
            while (ms.Length < 16384)
            {
                int read = stream.Read(buffer, 0, 1);
                if (read <= 0) break;
                ms.Write(buffer, 0, 1);
                byte b = buffer[0];
                if (b == (seenCrLf % 2 == 0 ? (byte)'\r' : (byte)'\n'))
                {
                    seenCrLf++;
                    if (seenCrLf >= 4) break;
                }
                else
                {
                    seenCrLf = b == (byte)'\r' ? 1 : 0;
                }
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        private static void WriteBytes(NetworkStream stream, int status, string reason, string contentType, byte[] body, string extraHeader)
        {
            if (body == null) body = new byte[0];
            StringBuilder sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n");
            sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
            sb.Append("Content-Length: ").Append(body.Length.ToString()).Append("\r\n");
            sb.Append("Connection: close\r\n");
            sb.Append("Cache-Control: no-store\r\n");
            sb.Append("X-Content-Type-Options: nosniff\r\n");
            if (!string.IsNullOrEmpty(extraHeader)) sb.Append(extraHeader);
            sb.Append("\r\n");
            byte[] head = Encoding.ASCII.GetBytes(sb.ToString());
            stream.Write(head, 0, head.Length);
            if (body.Length > 0) stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        private static byte[] CreateZip(string stageDir)
        {
            string tempZip = Path.Combine(Path.GetTempPath(), "deskhub-guide-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                ZipFile.CreateFromDirectory(stageDir, tempZip, CompressionLevel.Optimal, false);
                return File.ReadAllBytes(tempZip);
            }
            finally
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            }
        }

        private static string SanitizeFileToken(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "extension";
            StringBuilder sb = new StringBuilder();
            foreach (char c in value)
            {
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.' || c == '-' || c == '_')
                {
                    sb.Append(c);
                }
            }
            return sb.Length == 0 ? "extension" : sb.ToString();
        }

        private static string Html(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            return value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        private sealed class GuidePackage
        {
            public string Id;
            public string Name;
            public string Tagline;
            public string StageDir;
            public string Version;
            public string ZipName;
            public byte[] ZipBytes;
        }
    }
}

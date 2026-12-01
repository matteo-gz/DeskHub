using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace DeskHub
{
    public sealed class SubscriptionProbeResult
    {
        public CatalogAppEntry Entry { get; set; }
        public ReleaseSnapshot Release { get; set; }
    }

    public static class GitHubCatalogService
    {
        private const string UserAgent = "DeskHub-Client/1.0 (Windows NT; Native WPF)";

        static GitHubCatalogService()
        {
            try
            {
                // 强制启用 TLS 1.2 (以及系统支持时的 TLS 1.3)，确保 .NET 4.x 正常访问 GitHub HTTPS
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                try
                {
                    ServicePointManager.SecurityProtocol |= (SecurityProtocolType)12288;
                }
                catch
                {
                }
            }
            catch
            {
            }
        }

        public static string NormalizeRepoSlug(string rawInput)
        {
            if (string.IsNullOrWhiteSpace(rawInput)) return "";
            string s = rawInput.Trim();

            string prefixHttp = "http://github.com/";
            string prefixHttps = "https://github.com/";
            if (s.StartsWith(prefixHttps, StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(prefixHttps.Length);
            }
            else if (s.StartsWith(prefixHttp, StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(prefixHttp.Length);
            }

            if (s.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(0, s.Length - 4);
            }

            string[] parts = s.Split(new char[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                return parts[0].Trim() + "/" + parts[1].Trim();
            }
            return "";
        }

        public static string ApplyMirrorIfConfigured(string url, string mirrorPrefix)
        {
            if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(mirrorPrefix))
            {
                return url;
            }
            string prefix = mirrorPrefix.Trim();
            if (!prefix.EndsWith("/")) prefix += "/";

            if (url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("https://raw.githubusercontent.com/", StringComparison.OrdinalIgnoreCase))
            {
                return prefix + url;
            }
            return url;
        }

        public static CatalogFeed FetchRemoteCatalog(string catalogUrl, string mirrorPrefix, string token)
        {
            if (string.IsNullOrWhiteSpace(catalogUrl)) return null;
            string raw = DownloadStringWithFallback(catalogUrl.Trim(), mirrorPrefix, token, false);
            if (string.IsNullOrWhiteSpace(raw)) return null;

            JavaScriptSerializer serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = 4 * 1024 * 1024;
            return serializer.Deserialize<CatalogFeed>(raw);
        }

        public static ReleaseSnapshot FetchLatestRelease(string repoSlug, string token)
        {
            string cleanSlug = NormalizeRepoSlug(repoSlug);
            if (string.IsNullOrEmpty(cleanSlug))
            {
                throw new ArgumentException("无效的 GitHub 仓库地址: " + repoSlug);
            }

            string apiUrl = "https://api.github.com/repos/" + cleanSlug + "/releases/latest";
            string rawJson = DownloadStringWithFallback(apiUrl, "", token, true);

            JavaScriptSerializer serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = 4 * 1024 * 1024;
            Dictionary<string, object> root = serializer.Deserialize<Dictionary<string, object>>(rawJson);
            if (root == null) return null;

            ReleaseSnapshot snap = new ReleaseSnapshot();
            snap.TagName = GetDictString(root, "tag_name");
            snap.ReleaseTitle = GetDictString(root, "name");
            snap.PublishedAt = FormatIsoDateShort(GetDictString(root, "published_at"));
            snap.Body = GetDictString(root, "body");
            snap.HtmlUrl = GetDictString(root, "html_url");

            if (root.ContainsKey("assets") && root["assets"] is ArrayList)
            {
                ArrayList assets = (ArrayList)root["assets"];
                foreach (object item in assets)
                {
                    Dictionary<string, object> asset = item as Dictionary<string, object>;
                    if (asset == null) continue;

                    string name = GetDictString(asset, "name");
                    string dlUrl = GetDictString(asset, "browser_download_url");
                    long size = GetDictLong(asset, "size");
                    if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(dlUrl)) continue;

                    string lower = name.ToLowerInvariant();
                    if (lower == "sha256sums.txt" || (lower.Contains("sha256") && lower.EndsWith(".txt")))
                    {
                        snap.SumsDownloadUrl = dlUrl;
                    }
                    else if (lower.EndsWith(".zip"))
                    {
                        // 优先选取包含 win 的 zip 包
                        if (string.IsNullOrEmpty(snap.ZipDownloadUrl) || lower.Contains("win"))
                        {
                            snap.ZipDownloadUrl = dlUrl;
                            snap.ZipFileName = name;
                            snap.ZipSize = size;
                        }
                    }
                    else if (lower.EndsWith(".exe"))
                    {
                        if (string.IsNullOrEmpty(snap.ExeDownloadUrl))
                        {
                            snap.ExeDownloadUrl = dlUrl;
                            snap.ExeFileName = name;
                            snap.ExeSize = size;
                        }
                    }
                }
            }

            return snap;
        }

        public static SubscriptionProbeResult ProbeCustomRepository(string rawRepoInput, string token)
        {
            string slug = NormalizeRepoSlug(rawRepoInput);
            if (string.IsNullOrEmpty(slug))
            {
                throw new InvalidOperationException("请输入有效的 GitHub 仓库格式，例如 matteo-gz/DeskTimer 或完整 GitHub 链接。");
            }

            string[] parts = slug.Split('/');
            string repoName = parts[1];
            string desc = "";

            try
            {
                string repoApi = "https://api.github.com/repos/" + slug;
                string repoJson = DownloadStringWithFallback(repoApi, "", token, true);
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                Dictionary<string, object> repoObj = serializer.Deserialize<Dictionary<string, object>>(repoJson);
                if (repoObj != null)
                {
                    string n = GetDictString(repoObj, "name");
                    if (!string.IsNullOrEmpty(n)) repoName = n;
                    desc = GetDictString(repoObj, "description");
                }
            }
            catch
            {
            }

            ReleaseSnapshot release = null;
            try
            {
                release = FetchLatestRelease(slug, token);
            }
            catch
            {
                // 允许先订阅尚未发布首个 Release 的仓库
            }

            string inferredExe = repoName + ".exe";
            if (release != null && !string.IsNullOrEmpty(release.ExeFileName))
            {
                inferredExe = release.ExeFileName;
            }

            CatalogAppEntry entry = new CatalogAppEntry();
            entry.id = slug.Replace('/', '-').ToLowerInvariant();
            entry.name = repoName;
            entry.tagline = string.IsNullOrWhiteSpace(desc) ? ("来自 GitHub 订阅仓库 " + slug) : desc;
            entry.category = "自定义订阅";
            entry.repo = slug;
            entry.exeName = inferredExe;
            entry.iconSymbol = "🚀";
            entry.accentHex = "#6366F1";
            entry.supportsPortableFlag = true;
            entry.official = string.Equals(parts[0], "matteo-gz", StringComparison.OrdinalIgnoreCase);

            SubscriptionProbeResult res = new SubscriptionProbeResult();
            res.Entry = entry;
            res.Release = release;
            return res;
        }

        public static string DownloadStringWithFallback(string url, string mirrorPrefix, string token, bool isGitHubApi)
        {
            string primaryUrl = isGitHubApi ? url : ApplyMirrorIfConfigured(url, mirrorPrefix);
            try
            {
                return DownloadStringCore(primaryUrl, token, isGitHubApi);
            }
            catch
            {
                if (!string.Equals(primaryUrl, url, StringComparison.OrdinalIgnoreCase))
                {
                    return DownloadStringCore(url, token, isGitHubApi);
                }
                throw;
            }
        }

        private static string DownloadStringCore(string url, string token, bool isGitHubApi)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.UserAgent = UserAgent;
            req.Timeout = 15000;
            req.ReadWriteTimeout = 15000;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;

            if (isGitHubApi)
            {
                req.Accept = "application/vnd.github+json";
                if (!string.IsNullOrWhiteSpace(token))
                {
                    req.Headers["Authorization"] = "Bearer " + token.Trim();
                }
            }

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream stream = resp.GetResponseStream())
            using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
        }

        public static bool IsUpdateAvailable(string installedVersion, string latestVersion)
        {
            if (string.IsNullOrWhiteSpace(latestVersion)) return false;
            if (string.IsNullOrWhiteSpace(installedVersion)) return false;

            string vInst = StripLeadingV(installedVersion);
            string vLate = StripLeadingV(latestVersion);
            if (string.Equals(vInst, vLate, StringComparison.OrdinalIgnoreCase)) return false;

            int[] pInst = ParseVersionParts(vInst);
            int[] pLate = ParseVersionParts(vLate);
            if (pInst != null && pLate != null)
            {
                int maxLen = Math.Max(pInst.Length, pLate.Length);
                for (int i = 0; i < maxLen; i++)
                {
                    int a = i < pInst.Length ? pInst[i] : 0;
                    int b = i < pLate.Length ? pLate[i] : 0;
                    if (b > a) return true;
                    if (b < a) return false;
                }
                return false;
            }

            return !string.Equals(vInst, vLate, StringComparison.OrdinalIgnoreCase);
        }

        private static string StripLeadingV(string ver)
        {
            string s = (ver ?? "").Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(1);
            }
            int dash = s.IndexOf('-');
            if (dash > 0) s = s.Substring(0, dash);
            return s.Trim();
        }

        private static int[] ParseVersionParts(string ver)
        {
            string[] tokens = ver.Split('.');
            if (tokens.Length == 0) return null;
            int[] nums = new int[tokens.Length];
            for (int i = 0; i < tokens.Length; i++)
            {
                int val;
                if (!int.TryParse(tokens[i], out val)) return null;
                nums[i] = val;
            }
            return nums;
        }

        private static string GetDictString(Dictionary<string, object> dict, string key)
        {
            if (dict != null && dict.ContainsKey(key) && dict[key] != null)
            {
                return dict[key].ToString();
            }
            return "";
        }

        private static long GetDictLong(Dictionary<string, object> dict, string key)
        {
            if (dict != null && dict.ContainsKey(key) && dict[key] != null)
            {
                long val;
                if (long.TryParse(dict[key].ToString(), out val)) return val;
            }
            return 0;
        }

        private static string FormatIsoDateShort(string iso)
        {
            if (string.IsNullOrWhiteSpace(iso)) return "";
            DateTime dt;
            if (DateTime.TryParse(iso, out dt))
            {
                return dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            }
            return iso.Length >= 10 ? iso.Substring(0, 10) : iso;
        }
    }
}

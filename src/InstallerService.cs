using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace DeskHub
{
    public sealed class InstallResult
    {
        public string InstalledVersion { get; set; }
        public string InstalledExePath { get; set; }
        public bool Sha256Verified { get; set; }
        public bool Relaunched { get; set; }
    }

    public static class InstallerService
    {
        private const string UserAgent = "DeskHub-Installer/1.0 (Windows NT)";

        public static Dictionary<string, string> ParseSha256Sums(string sumsContent)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(sumsContent)) return map;

            string[] lines = sumsContent.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (line.Length < 66 || line.StartsWith("#")) continue;

                int spaceIdx = line.IndexOfAny(new char[] { ' ', '\t' });
                if (spaceIdx != 64) continue;

                string hashHex = line.Substring(0, 64).Trim().ToLowerInvariant();
                string fileName = line.Substring(spaceIdx).Trim().TrimStart('*', '.', '/', '\\');
                fileName = Path.GetFileName(fileName);

                if (!string.IsNullOrEmpty(fileName) && IsHex64(hashHex))
                {
                    map[fileName] = hashHex;
                }
            }
            return map;
        }

        public static string ComputeFileSha256(string filePath)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                byte[] hash = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder(64);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                return sb.ToString();
            }
        }

        public static InstallResult InstallOrUpdate(
            ManagedAppRecord app,
            StorageService storage,
            string mirrorPrefix,
            string githubToken,
            bool launchIfNewlyInstalled,
            bool preferLocalSource,
            Action<int, string> onProgress)
        {
            if (app == null) throw new ArgumentNullException("app");

            if (preferLocalSource)
            {
                Report(onProgress, 5, "正在读取本地软件包...");
                ReleaseSnapshot localSnap = GitHubCatalogService.FetchLocalRelease(app, storage);
                if (localSnap != null && !string.IsNullOrEmpty(localSnap.ExeDownloadUrl))
                {
                    ApplySnapshotToRecord(app, localSnap);
                }
            }

            if (string.IsNullOrEmpty(app.LatestVersion) ||
                (string.IsNullOrEmpty(app.LatestZipUrl) && string.IsNullOrEmpty(app.LatestExeUrl)))
            {
                Report(onProgress, 5, "正在获取最新 Release 元数据...");
                ReleaseSnapshot snap = GitHubCatalogService.FetchLatestRelease(app.Repo, githubToken);
                if (snap == null || string.IsNullOrEmpty(snap.TagName))
                {
                    throw new InvalidOperationException("仓库 " + app.Repo + " 尚未发布可用的 GitHub Release。");
                }
                ApplySnapshotToRecord(app, snap);
            }

            bool useZip = !string.IsNullOrEmpty(app.LatestZipUrl);
            string downloadUrl = useZip ? app.LatestZipUrl : app.LatestExeUrl;
            string downloadName = useZip ? app.LatestZipName : app.LatestExeName;

            if (string.IsNullOrEmpty(downloadUrl))
            {
                throw new InvalidOperationException("未在最新 Release 中找到可安装的 .zip 或 .exe 软件包。");
            }

            string installDir = string.IsNullOrWhiteSpace(app.InstallDir)
                ? Path.Combine(storage.AppsRootDir, app.Id)
                : app.InstallDir;
            app.InstallDir = installDir;

            string stagingDir = Path.Combine(installDir, ".staging_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            string extractDir = Path.Combine(stagingDir, "extracted");

            try
            {
                Directory.CreateDirectory(stagingDir);
                Directory.CreateDirectory(extractDir);

                // 1. 拉取 SHA256SUMS.txt 校验清单（若 Release 提供）
                Dictionary<string, string> expectedHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (!string.IsNullOrEmpty(app.LatestSumsUrl))
                {
                    Report(onProgress, 14, "正在获取 SHA256SUMS.txt 签名清单...");
                    string sumsText = GitHubCatalogService.DownloadStringWithFallback(
                        app.LatestSumsUrl,
                        mirrorPrefix,
                        githubToken,
                        false);
                    expectedHashes = ParseSha256Sums(sumsText);
                }

                // 2. 流式下载安装包或直接复制本地产物
                string pkgPath = Path.Combine(stagingDir, string.IsNullOrEmpty(downloadName) ? "package.bin" : downloadName);
                string localSourceFile;
                if (GitHubCatalogService.TryResolveLocalPath(downloadUrl, out localSourceFile) && File.Exists(localSourceFile))
                {
                    Report(onProgress, 45, "正在从本地源复制 " + downloadName + " ...");
                    File.Copy(localSourceFile, pkgPath, true);
                    Report(onProgress, 75, "本地文件复制完成");
                }
                else
                {
                    Report(onProgress, 20, "正在下载软件包 " + downloadName + " ...");
                    DownloadFileWithFallback(downloadUrl, mirrorPrefix, pkgPath, delegate(int dlPct)
                    {
                        int mapped = 20 + (int)(dlPct * 0.55);
                        Report(onProgress, mapped, string.Format("正在下载 ({0}%)...", dlPct));
                    });
                }

                // 3. 若 SHA256SUMS.txt 包含 zip 包本身的哈希，先校验外层压缩包
                bool shaVerified = false;
                if (!string.IsNullOrEmpty(downloadName) && expectedHashes.ContainsKey(downloadName))
                {
                    string actualPkgHash = ComputeFileSha256(pkgPath);
                    string expectedPkgHash = expectedHashes[downloadName];
                    if (!string.Equals(actualPkgHash, expectedPkgHash, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException(
                            string.Format("压缩包 SHA256 校验不匹配！期望 {0}，实际 {1}", expectedPkgHash.Substring(0, 12), actualPkgHash.Substring(0, 12)));
                    }
                    shaVerified = true;
                }

                // 4. 解压或复制至预备提取区
                if (useZip)
                {
                    Report(onProgress, 78, "正在安全解压软件包...");
                    ZipFile.ExtractToDirectory(pkgPath, extractDir);
                }
                else
                {
                    File.Copy(pkgPath, Path.Combine(extractDir, app.ExeName), true);
                }

                // 定位核心 EXE 文件（兼容压缩包内带一层子目录的情况）
                string stagedSourceRoot = ResolveExtractedRoot(extractDir, app.ExeName);
                string stagedExePath = Path.Combine(stagedSourceRoot, app.ExeName);
                if (!File.Exists(stagedExePath))
                {
                    // 若自动推断名不匹配，查找提取出的第一个 .exe
                    string[] anyExes = Directory.GetFiles(extractDir, "*.exe", SearchOption.AllDirectories);
                    if (anyExes.Length == 0)
                    {
                        throw new FileNotFoundException("解压后的软件包内未找到任何 .exe 可执行文件。");
                    }
                    stagedExePath = anyExes[0];
                    stagedSourceRoot = Path.GetDirectoryName(stagedExePath) ?? extractDir;
                    app.ExeName = Path.GetFileName(stagedExePath);
                }

                // 5. 对核心 EXE 执行严格的 SHA256 完整性校验！
                Report(onProgress, 85, "正在校验 " + app.ExeName + " 的 SHA256 摘要...");
                if (expectedHashes.ContainsKey(app.ExeName))
                {
                    string actualExeHash = ComputeFileSha256(stagedExePath);
                    string expectedExeHash = expectedHashes[app.ExeName];
                    if (!string.Equals(actualExeHash, expectedExeHash, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException(
                            string.Format("{0} 的 SHA256 校验失败，已拦截安装！（期望 {1}...，实际 {2}...）",
                                app.ExeName,
                                expectedExeHash.Substring(0, 12),
                                actualExeHash.Substring(0, 12)));
                    }
                    shaVerified = true;
                }

                // 6. 优雅关闭正在运行的旧版进程，释放文件锁
                string finalExePath = Path.Combine(installDir, app.ExeName);
                bool wasAlreadyInstalled = File.Exists(finalExePath);
                Report(onProgress, 91, "正在检查并热替换旧版本进程...");
                bool wasRunning = ProcessManager.StopAppGracefully(finalExePath, 3500);

                // 7. 原子替换目标目录文件（保留用户 data 目录与 portable.flag）
                Directory.CreateDirectory(installDir);
                CopyDirectoryContentsAtomic(stagedSourceRoot, installDir);

                // 同步子软件便携模式标记
                if (app.SupportsPortableFlag && (app.EnableChildPortableFlag || storage.IsPortableMode))
                {
                    string childPortable = Path.Combine(installDir, "portable.flag");
                    if (!File.Exists(childPortable))
                    {
                        File.WriteAllText(childPortable, "");
                    }
                }

                app.InstalledVersion = app.LatestVersion;
                Report(onProgress, 98, "安装完成，正在收尾...");

                bool relaunched = false;
                if (wasRunning || (!wasAlreadyInstalled && launchIfNewlyInstalled))
                {
                    ProcessManager.StartApp(finalExePath);
                    relaunched = true;
                }

                Report(onProgress, 100, "就绪");
                InstallResult res = new InstallResult();
                res.InstalledVersion = app.InstalledVersion;
                res.InstalledExePath = finalExePath;
                res.Sha256Verified = shaVerified;
                res.Relaunched = relaunched;
                return res;
            }
            finally
            {
                TryDeleteDirectory(stagingDir);
            }
        }

        public static void UninstallApp(ManagedAppRecord app, bool preserveDataSubfolder)
        {
            if (app == null) return;
            if (!string.IsNullOrWhiteSpace(app.InstallDir) && Directory.Exists(app.InstallDir))
            {
                string exePath = Path.Combine(app.InstallDir, app.ExeName);
                ProcessManager.StopAppGracefully(exePath, 3000);
                ShortcutHelper.RemoveAppShortcuts(app.Name);

                if (preserveDataSubfolder)
                {
                    foreach (string file in Directory.GetFiles(app.InstallDir))
                    {
                        try { File.Delete(file); } catch { }
                    }
                    foreach (string subDir in Directory.GetDirectories(app.InstallDir))
                    {
                        string dirName = Path.GetFileName(subDir);
                        if (!string.Equals(dirName, "data", StringComparison.OrdinalIgnoreCase))
                        {
                            TryDeleteDirectory(subDir);
                        }
                    }
                }
                else
                {
                    TryDeleteDirectory(app.InstallDir);
                }
            }
            app.InstalledVersion = "";
        }

        public static void ApplySnapshotToRecord(ManagedAppRecord app, ReleaseSnapshot snap)
        {
            if (app == null || snap == null) return;
            app.LatestVersion = snap.TagName ?? "";
            app.LatestPublishedAt = snap.PublishedAt ?? "";
            app.LatestNotes = snap.Body ?? "";
            app.LatestZipUrl = snap.ZipDownloadUrl ?? "";
            app.LatestZipName = snap.ZipFileName ?? "";
            app.LatestExeUrl = snap.ExeDownloadUrl ?? "";
            app.LatestExeName = snap.ExeFileName ?? "";
            app.LatestSumsUrl = snap.SumsDownloadUrl ?? "";
            app.PackageSizeBytes = snap.ZipSize > 0 ? snap.ZipSize : snap.ExeSize;
        }

        private static void DownloadFileWithFallback(
            string url,
            string mirrorPrefix,
            string destinationPath,
            Action<int> onPercent)
        {
            string mirrored = GitHubCatalogService.ApplyMirrorIfConfigured(url, mirrorPrefix);
            try
            {
                DownloadFileCore(mirrored, destinationPath, onPercent);
            }
            catch
            {
                if (!string.Equals(mirrored, url, StringComparison.OrdinalIgnoreCase))
                {
                    DownloadFileCore(url, destinationPath, onPercent);
                    return;
                }
                throw;
            }
        }

        private static void DownloadFileCore(string url, string destinationPath, Action<int> onPercent)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.UserAgent = UserAgent;
            req.Timeout = 25000;
            req.ReadWriteTimeout = 30000;
            req.AllowAutoRedirect = true;

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream netStream = resp.GetResponseStream())
            using (FileStream fileStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                long totalBytes = resp.ContentLength;
                byte[] buffer = new byte[16384];
                long received = 0;
                int lastPct = -1;
                int read;

                while ((read = netStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    fileStream.Write(buffer, 0, read);
                    received += read;
                    if (totalBytes > 0 && onPercent != null)
                    {
                        int pct = (int)((received * 100L) / totalBytes);
                        if (pct != lastPct)
                        {
                            lastPct = pct;
                            onPercent(pct);
                        }
                    }
                }
                fileStream.Flush(true);
            }
        }

        private static string ResolveExtractedRoot(string extractDir, string exeName)
        {
            string direct = Path.Combine(extractDir, exeName);
            if (File.Exists(direct)) return extractDir;

            string[] found = Directory.GetFiles(extractDir, exeName, SearchOption.AllDirectories);
            if (found.Length > 0)
            {
                return Path.GetDirectoryName(found[0]) ?? extractDir;
            }
            return extractDir;
        }

        private static void CopyDirectoryContentsAtomic(string sourceDir, string targetDir)
        {
            Directory.CreateDirectory(targetDir);

            foreach (string srcFile in Directory.GetFiles(sourceDir))
            {
                string fileName = Path.GetFileName(srcFile);
                string destFile = Path.Combine(targetDir, fileName);
                string backupOld = destFile + ".old";

                try
                {
                    if (File.Exists(backupOld)) File.Delete(backupOld);
                    if (File.Exists(destFile))
                    {
                        File.Move(destFile, backupOld);
                    }
                    File.Copy(srcFile, destFile, true);
                    if (File.Exists(backupOld))
                    {
                        try { File.Delete(backupOld); } catch { }
                    }
                }
                catch
                {
                    if (!File.Exists(destFile) && File.Exists(backupOld))
                    {
                        try { File.Move(backupOld, destFile); } catch { }
                    }
                    throw;
                }
            }

            foreach (string srcSub in Directory.GetDirectories(sourceDir))
            {
                string subName = Path.GetFileName(srcSub);
                if (subName.StartsWith(".staging_", StringComparison.OrdinalIgnoreCase)) continue;
                CopyDirectoryContentsAtomic(srcSub, Path.Combine(targetDir, subName));
            }
        }

        private static void TryDeleteDirectory(string dir)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch
            {
            }
        }

        private static bool IsHex64(string s)
        {
            if (s == null || s.Length != 64) return false;
            for (int i = 0; i < 64; i++)
            {
                char c = s[i];
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!ok) return false;
            }
            return true;
        }

        private static void Report(Action<int, string> cb, int pct, string msg)
        {
            if (cb != null) cb(pct, msg);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace DeskHub
{
    public sealed class BrowserExtensionStatus
    {
        public string BrowserId { get; set; }
        public string BrowserName { get; set; }
        public string ExePath { get; set; }
        public string ExtensionsUrl { get; set; }
        public string UserDataDir { get; set; }
        public bool BrowserInstalled { get; set; }
        public bool ExtensionPresent { get; set; }
        public bool ExtensionEnabled { get; set; }
        public string ExtensionId { get; set; }
        public string ExtensionVersion { get; set; }
        public string LoadedPath { get; set; }
        public string ProfileDirectory { get; set; }

        public BrowserExtensionStatus()
        {
            BrowserId = "";
            BrowserName = "";
            ExePath = "";
            ExtensionsUrl = "";
            UserDataDir = "";
            ExtensionId = "";
            ExtensionVersion = "";
            LoadedPath = "";
            ProfileDirectory = "";
        }
    }

    public sealed class WebExtensionSnapshot
    {
        public string StagePath { get; set; }
        public string SourcePath { get; set; }
        public string SourceVersion { get; set; }
        public string InstalledVersion { get; set; }
        public bool AnyPresent { get; set; }
        public bool AnyEnabled { get; set; }
        public List<BrowserExtensionStatus> Browsers { get; set; }

        public WebExtensionSnapshot()
        {
            StagePath = "";
            SourcePath = "";
            SourceVersion = "";
            InstalledVersion = "";
            Browsers = new List<BrowserExtensionStatus>();
        }

        public BrowserExtensionStatus FirstEnabled()
        {
            foreach (BrowserExtensionStatus item in Browsers)
            {
                if (item.ExtensionEnabled && !string.IsNullOrEmpty(item.ExtensionId)) return item;
            }
            return null;
        }
    }

    public static class BrowserExtensionService
    {
        private const string UserAgent = "DeskHub-Extension/1.0 (Windows NT)";
        private static readonly object CacheLock = new object();
        private static readonly Dictionary<string, CacheEntry> Cache = new Dictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);

        private sealed class CacheEntry
        {
            public DateTime BuiltUtc;
            public WebExtensionSnapshot Snap;
        }

        public static void Invalidate(string appId)
        {
            if (string.IsNullOrEmpty(appId)) return;
            lock (CacheLock)
            {
                Cache.Remove(appId);
            }
        }

        public static WebExtensionSnapshot Query(ManagedAppRecord app, StorageService storage)
        {
            if (app == null) return new WebExtensionSnapshot();

            lock (CacheLock)
            {
                CacheEntry cached;
                if (Cache.TryGetValue(app.Id ?? "", out cached))
                {
                    if ((DateTime.UtcNow - cached.BuiltUtc).TotalSeconds < 8 && cached.Snap != null)
                    {
                        return cached.Snap;
                    }
                }
            }

            WebExtensionSnapshot snap = BuildSnapshot(app, storage);
            lock (CacheLock)
            {
                CacheEntry entry = new CacheEntry();
                entry.BuiltUtc = DateTime.UtcNow;
                entry.Snap = snap;
                Cache[app.Id ?? ""] = entry;
            }
            return snap;
        }

        public static string Stage(
            ManagedAppRecord app,
            StorageService storage,
            string mirrorPrefix,
            string githubToken,
            bool preferLocalSource,
            Action<int, string> onProgress)
        {
            if (app == null) throw new ArgumentNullException("app");
            if (storage == null) throw new ArgumentNullException("storage");

            string stageDir = GetStageDir(storage, app);
            string source = ResolveSource(storage, app, stageDir);
            string sourceVersion = string.IsNullOrEmpty(source) ? "" : ReadManifestVersion(source);

            bool remoteNewer = !preferLocalSource &&
                               !string.IsNullOrEmpty(app.LatestZipUrl) &&
                               !string.IsNullOrEmpty(app.LatestVersion) &&
                               (string.IsNullOrEmpty(sourceVersion) ||
                                GitHubCatalogService.IsUpdateAvailable(sourceVersion, app.LatestVersion));

            Report(onProgress, 12, "正在准备扩展文件...");
            if (remoteNewer)
            {
                try
                {
                    StageFromZip(app.LatestZipUrl, mirrorPrefix, stageDir, onProgress);
                    app.InstallDir = stageDir;
                    Invalidate(app.Id);
                    Report(onProgress, 100, "扩展目录已更新");
                    return stageDir;
                }
                catch
                {
                    if (string.IsNullOrEmpty(source)) throw;
                }
            }

            if (string.IsNullOrEmpty(source) || !File.Exists(Path.Combine(source, "manifest.json")))
            {
                throw new InvalidOperationException(
                    "找不到书签栏管家的 manifest.json。请重新编译 DeskHub，或确认 chrome-bookmark-manager 目录就在仓库旁边。");
            }

            Report(onProgress, 55, "正在复制扩展文件...");
            if (!PathsEqual(source, stageDir))
            {
                CopyExtensionTree(source, stageDir);
            }

            app.InstallDir = stageDir;
            Invalidate(app.Id);
            Report(onProgress, 100, "扩展目录已就绪");
            return stageDir;
        }

        public static void DeleteStagedCopy(StorageService storage, ManagedAppRecord app)
        {
            if (storage == null || app == null) return;
            string stageDir = GetStageDir(storage, app);
            string root = Path.GetFullPath(storage.AppsRootDir);
            string full = Path.GetFullPath(stageDir);
            if (!IsSubPath(root, full)) return;
            try
            {
                if (Directory.Exists(full)) Directory.Delete(full, true);
            }
            catch (Exception ex)
            {
                throw new IOException("无法删除扩展目录（可能正被浏览器占用）：" + ex.Message);
            }
            app.InstallDir = Path.Combine(storage.AppsRootDir, app.Id);
            Invalidate(app.Id);
        }

        public static string ResolveSource(StorageService storage, ManagedAppRecord app, string stageDir)
        {
            List<string> candidates = new List<string>();
            if (storage != null && !string.IsNullOrWhiteSpace(app.LocalDir))
            {
                candidates.Add(Path.Combine(storage.AppBaseDir, app.LocalDir));
                string parent = Path.GetDirectoryName(storage.AppBaseDir);
                if (!string.IsNullOrEmpty(parent))
                {
                    candidates.Add(Path.Combine(parent, app.LocalDir));
                }
            }

            if (storage != null)
            {
                candidates.Add(Path.Combine(storage.AppBaseDir, "extensions", app.Id ?? ""));
                string walk = storage.AppBaseDir;
                for (int i = 0; i < 4 && !string.IsNullOrEmpty(walk); i++)
                {
                    candidates.Add(Path.Combine(walk, "chrome-bookmark-manager"));
                    if (!string.IsNullOrEmpty(app.Id))
                    {
                        candidates.Add(Path.Combine(walk, app.Id));
                    }
                    walk = Path.GetDirectoryName(walk);
                }
            }

            string best = "";
            string bestVersion = "";
            DateTime bestWrite = DateTime.MinValue;
            foreach (string candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                string manifestPath = Path.Combine(candidate, "manifest.json");
                if (!File.Exists(manifestPath)) continue;
                if (!string.IsNullOrEmpty(stageDir) && PathsEqual(candidate, stageDir)) continue;

                string version = ReadManifestVersion(candidate);
                DateTime write = GetTreeWriteTime(candidate);
                bool better = string.IsNullOrEmpty(best);
                if (!better && string.IsNullOrEmpty(bestVersion) && !string.IsNullOrEmpty(version)) better = true;
                if (!better && GitHubCatalogService.IsUpdateAvailable(bestVersion, version)) better = true;
                if (!better &&
                    !string.IsNullOrEmpty(version) &&
                    !GitHubCatalogService.IsUpdateAvailable(version, bestVersion) &&
                    write > bestWrite)
                {
                    better = true;
                }
                if (better)
                {
                    best = candidate;
                    bestVersion = version;
                    bestWrite = write;
                }
            }
            return best;
        }

        public static void OpenExtensionsPage(BrowserExtensionStatus browser)
        {
            if (browser == null || string.IsNullOrEmpty(browser.ExePath))
            {
                throw new InvalidOperationException("未找到浏览器程序。");
            }
            OpenUrl(browser, browser.ExtensionsUrl);
        }

        public static void OpenManager(BrowserExtensionStatus browser)
        {
            if (browser == null || string.IsNullOrEmpty(browser.ExtensionId))
            {
                throw new InvalidOperationException("浏览器里还没有可打开的书签栏管家。");
            }
            OpenUrl(browser, "chrome-extension://" + browser.ExtensionId + "/manager.html");
        }

        private static WebExtensionSnapshot BuildSnapshot(ManagedAppRecord app, StorageService storage)
        {
            WebExtensionSnapshot snap = new WebExtensionSnapshot();
            string stageDir = storage == null ? "" : GetStageDir(storage, app);
            snap.StagePath = stageDir;
            snap.SourcePath = storage == null ? "" : ResolveSource(storage, app, stageDir);

            if (!string.IsNullOrEmpty(stageDir) && File.Exists(Path.Combine(stageDir, "manifest.json")))
            {
                snap.SourceVersion = ReadManifestVersion(stageDir);
            }
            else if (!string.IsNullOrEmpty(snap.SourcePath))
            {
                snap.SourceVersion = ReadManifestVersion(snap.SourcePath);
            }

            string expectedName = ReadManifestName(string.IsNullOrEmpty(snap.SourcePath) ? stageDir : snap.SourcePath);
            List<string> knownPaths = new List<string>();
            if (!string.IsNullOrEmpty(stageDir)) knownPaths.Add(Norm(stageDir));
            if (!string.IsNullOrEmpty(snap.SourcePath)) knownPaths.Add(Norm(snap.SourcePath));

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            snap.Browsers.Add(InspectBrowser(
                "chrome",
                "Chrome",
                "chrome.exe",
                "chrome://extensions/",
                Path.Combine(localAppData, "Google", "Chrome", "User Data"),
                new string[]
                {
                    Path.Combine(localAppData, "Google", "Chrome", "Application", "chrome.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Google", "Chrome", "Application", "chrome.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Google", "Chrome", "Application", "chrome.exe")
                },
                expectedName,
                knownPaths));

            snap.Browsers.Add(InspectBrowser(
                "edge",
                "Edge",
                "msedge.exe",
                "edge://extensions/",
                Path.Combine(localAppData, "Microsoft", "Edge", "User Data"),
                new string[]
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft", "Edge", "Application", "msedge.exe"),
                    Path.Combine(localAppData, "Microsoft", "Edge", "Application", "msedge.exe")
                },
                expectedName,
                knownPaths));

            foreach (BrowserExtensionStatus browser in snap.Browsers)
            {
                if (!browser.ExtensionPresent) continue;
                snap.AnyPresent = true;
                if (browser.ExtensionEnabled) snap.AnyEnabled = true;
                if (string.IsNullOrEmpty(snap.InstalledVersion) ||
                    GitHubCatalogService.IsUpdateAvailable(snap.InstalledVersion, browser.ExtensionVersion))
                {
                    snap.InstalledVersion = browser.ExtensionVersion ?? "";
                }
            }

            return snap;
        }

        private static BrowserExtensionStatus InspectBrowser(
            string browserId,
            string browserName,
            string exeName,
            string extensionsUrl,
            string userDataDir,
            string[] exeCandidates,
            string expectedName,
            List<string> knownPaths)
        {
            BrowserExtensionStatus status = new BrowserExtensionStatus();
            status.BrowserId = browserId;
            status.BrowserName = browserName;
            status.ExtensionsUrl = extensionsUrl;
            status.UserDataDir = userDataDir;
            status.ExePath = FindBrowserExe(exeName, exeCandidates);
            status.BrowserInstalled = !string.IsNullOrEmpty(status.ExePath);

            if (!Directory.Exists(userDataDir)) return status;

            try
            {
                foreach (string profileDir in Directory.GetDirectories(userDataDir))
                {
                    string profileName = Path.GetFileName(profileDir);
                    if (string.IsNullOrEmpty(profileName)) continue;
                    if (profileName.StartsWith("System", StringComparison.OrdinalIgnoreCase)) continue;
                    if (profileName.StartsWith("Guest", StringComparison.OrdinalIgnoreCase)) continue;

                    string securePrefs = Path.Combine(profileDir, "Secure Preferences");
                    string prefs = Path.Combine(profileDir, "Preferences");
                    if (TryMatchProfile(securePrefs, expectedName, knownPaths, status, profileName)) continue;
                    TryMatchProfile(prefs, expectedName, knownPaths, status, profileName);
                }
            }
            catch
            {
            }

            return status;
        }

        private static bool TryMatchProfile(
            string prefsPath,
            string expectedName,
            List<string> knownPaths,
            BrowserExtensionStatus status,
            string profileName)
        {
            Dictionary<string, object> root = ReadJsonObject(prefsPath);
            if (root == null) return false;
            Dictionary<string, object> extensions = GetDict(root, "extensions");
            if (extensions == null) return false;
            Dictionary<string, object> settings = GetDict(extensions, "settings");
            if (settings == null) return false;

            bool matched = false;
            foreach (KeyValuePair<string, object> pair in settings)
            {
                Dictionary<string, object> item = pair.Value as Dictionary<string, object>;
                if (item == null) continue;

                Dictionary<string, object> manifest = GetDict(item, "manifest");
                string manifestName = manifest == null ? "" : GetString(manifest, "name");
                string path = GetString(item, "path");
                string normPath = Norm(path);
                bool pathHit = !string.IsNullOrEmpty(normPath) && knownPaths.Contains(normPath);
                bool nameHit = NameHits(manifestName, expectedName);
                if (!pathHit && !nameHit) continue;

                int state = ReadInt(item, "state");
                int disableReasons = ReadInt(item, "disable_reasons");
                bool enabled = state != 0 && disableReasons <= 0;
                string version = manifest == null ? "" : GetString(manifest, "version");

                bool replace = !status.ExtensionPresent || (enabled && !status.ExtensionEnabled);
                if (!replace) continue;

                status.ExtensionPresent = true;
                status.ExtensionEnabled = enabled;
                status.ExtensionId = pair.Key ?? "";
                status.ExtensionVersion = version;
                status.LoadedPath = path;
                status.ProfileDirectory = profileName;
                matched = true;
            }

            return matched;
        }

        private static string FindBrowserExe(string exeName, string[] candidates)
        {
            string fromReg = ReadAppPath(exeName);
            if (!string.IsNullOrEmpty(fromReg) && File.Exists(fromReg)) return fromReg;
            if (candidates == null) return "";
            foreach (string candidate in candidates)
            {
                if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate)) return candidate;
            }
            return "";
        }

        private static string ReadAppPath(string exeName)
        {
            string subKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exeName;
            string[] hives = new string[] { "HKCU", "HKLM" };
            foreach (string hive in hives)
            {
                try
                {
                    RegistryKey root = hive == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
                    using (RegistryKey key = root.OpenSubKey(subKey, false))
                    {
                        if (key == null) continue;
                        object value = key.GetValue("");
                        if (value == null) continue;
                        string path = value.ToString().Trim().Trim('"');
                        if (!string.IsNullOrEmpty(path)) return path;
                    }
                }
                catch
                {
                }
            }
            return "";
        }

        private static void OpenUrl(BrowserExtensionStatus browser, string url)
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = browser.ExePath;
            psi.UseShellExecute = true;
            if (!string.IsNullOrEmpty(browser.ProfileDirectory))
            {
                psi.Arguments = "--profile-directory=\"" + browser.ProfileDirectory + "\" " + url;
            }
            else
            {
                psi.Arguments = url;
            }
            Process proc = Process.Start(psi);
            if (proc != null) proc.Dispose();
        }

        private static string GetStageDir(StorageService storage, ManagedAppRecord app)
        {
            if (!string.IsNullOrWhiteSpace(app.InstallDir)) return app.InstallDir;
            return Path.Combine(storage.AppsRootDir, app.Id);
        }

        private static void StageFromZip(string zipUrl, string mirrorPrefix, string stageDir, Action<int, string> onProgress)
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "deskhub-ext-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                string zipPath = Path.Combine(tempRoot, "extension.zip");
                Report(onProgress, 30, "正在下载扩展压缩包...");
                DownloadFile(zipUrl, mirrorPrefix, zipPath, delegate(int pct)
                {
                    Report(onProgress, 30 + (pct / 2), "正在下载扩展压缩包 " + pct + "%");
                });

                string extractDir = Path.Combine(tempRoot, "extract");
                Directory.CreateDirectory(extractDir);
                ZipFile.ExtractToDirectory(zipPath, extractDir);
                string manifestRoot = FindManifestRoot(extractDir);
                if (string.IsNullOrEmpty(manifestRoot))
                {
                    throw new InvalidOperationException("下载的压缩包里没有 manifest.json。");
                }
                Report(onProgress, 88, "正在写入扩展目录...");
                CopyExtensionTree(manifestRoot, stageDir);
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch
                {
                }
            }
        }

        private static string FindManifestRoot(string extractDir)
        {
            string direct = Path.Combine(extractDir, "manifest.json");
            if (File.Exists(direct)) return extractDir;

            string[] found = Directory.GetFiles(extractDir, "manifest.json", SearchOption.AllDirectories);
            string best = "";
            int bestLen = int.MaxValue;
            string extractFull = Path.GetFullPath(extractDir);
            foreach (string file in found)
            {
                string dir = Path.GetDirectoryName(file);
                if (string.IsNullOrEmpty(dir)) continue;
                string full = Path.GetFullPath(dir);
                if (!IsSubPath(extractFull, full)) continue;
                if (full.Length < bestLen)
                {
                    best = dir;
                    bestLen = full.Length;
                }
            }
            return best;
        }

        private static void CopyExtensionTree(string sourceDir, string targetDir)
        {
            Directory.CreateDirectory(targetDir);
            foreach (string srcFile in Directory.GetFiles(sourceDir))
            {
                string name = Path.GetFileName(srcFile);
                if (string.Equals(name, "desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                string dest = Path.Combine(targetDir, name);
                File.Copy(srcFile, dest, true);
            }

            foreach (string srcSub in Directory.GetDirectories(sourceDir))
            {
                string name = Path.GetFileName(srcSub);
                if (ShouldSkipDir(name)) continue;
                CopyExtensionTree(srcSub, Path.Combine(targetDir, name));
            }
        }

        private static DateTime GetTreeWriteTime(string dir)
        {
            DateTime best = DateTime.MinValue;
            try
            {
                foreach (string file in Directory.GetFiles(dir))
                {
                    DateTime write = File.GetLastWriteTimeUtc(file);
                    if (write > best) best = write;
                }
                foreach (string sub in Directory.GetDirectories(dir))
                {
                    if (ShouldSkipDir(Path.GetFileName(sub))) continue;
                    DateTime write = GetTreeWriteTime(sub);
                    if (write > best) best = write;
                }
            }
            catch
            {
            }
            return best;
        }

        private static bool ShouldSkipDir(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            if (name.StartsWith(".staging_", StringComparison.OrdinalIgnoreCase)) return true;
            return string.Equals(name, ".git", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, ".vs", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "node_modules", StringComparison.OrdinalIgnoreCase);
        }

        private static void DownloadFile(string url, string mirrorPrefix, string destinationPath, Action<int> onPercent)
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

        public static string ReadManifestVersion(string extensionDir)
        {
            Dictionary<string, object> manifest = ReadManifest(extensionDir);
            if (manifest == null) return "";
            return GetString(manifest, "version");
        }

        private static string ReadManifestName(string extensionDir)
        {
            Dictionary<string, object> manifest = ReadManifest(extensionDir);
            if (manifest == null) return "";
            return GetString(manifest, "name");
        }

        private static Dictionary<string, object> ReadManifest(string extensionDir)
        {
            if (string.IsNullOrWhiteSpace(extensionDir)) return null;
            return ReadJsonObject(Path.Combine(extensionDir, "manifest.json"));
        }

        private static Dictionary<string, object> ReadJsonObject(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
                FileInfo info = new FileInfo(path);
                if (info.Length <= 0 || info.Length > 24L * 1024L * 1024L) return null;

                string raw;
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (StreamReader reader = new StreamReader(fs, Encoding.UTF8, true))
                {
                    raw = reader.ReadToEnd();
                }
                if (string.IsNullOrWhiteSpace(raw)) return null;

                JavaScriptSerializer serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = 32 * 1024 * 1024;
                return serializer.Deserialize<Dictionary<string, object>>(raw);
            }
            catch
            {
                return null;
            }
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key)) return null;
            return dict[key] as Dictionary<string, object>;
        }

        private static string GetString(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return "";
            return dict[key].ToString();
        }

        private static int ReadInt(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return -1;
            try
            {
                return Convert.ToInt32(dict[key]);
            }
            catch
            {
                return -1;
            }
        }

        private static bool NameHits(string manifestName, string expectedName)
        {
            if (string.IsNullOrWhiteSpace(manifestName)) return false;
            if (manifestName.IndexOf("书签栏管家", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (!string.IsNullOrWhiteSpace(expectedName) &&
                manifestName.IndexOf(expectedName, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            return false;
        }

        private static string Norm(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                return Path.GetFullPath(path).TrimEnd('\\', '/').ToLowerInvariant();
            }
            catch
            {
                return path.Replace('/', '\\').TrimEnd('\\').ToLowerInvariant();
            }
        }

        private static bool PathsEqual(string left, string right)
        {
            return string.Equals(Norm(left), Norm(right), StringComparison.Ordinal);
        }

        private static bool IsSubPath(string root, string candidate)
        {
            string left = Norm(root);
            string right = Norm(candidate);
            if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right)) return false;
            if (string.Equals(left, right, StringComparison.Ordinal)) return true;
            return right.StartsWith(left + "\\", StringComparison.Ordinal);
        }

        private static void Report(Action<int, string> cb, int pct, string msg)
        {
            if (cb != null) cb(pct, msg);
        }
    }
}

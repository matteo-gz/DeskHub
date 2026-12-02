using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace DeskHub
{
    public sealed class StorageService
    {
        private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "DeskHub";

        public string AppBaseDir { get; private set; }
        public string PortableFlagPath { get; private set; }
        public bool IsPortableMode { get; private set; }
        public string DataDir { get; private set; }
        public string AppsRootDir { get; private set; }
        public string StateFilePath { get; private set; }

        private readonly object _saveLock = new object();
        private readonly JavaScriptSerializer _json;

        public StorageService()
        {
            _json = new JavaScriptSerializer();
            _json.MaxJsonLength = 8 * 1024 * 1024;

            string exeLoc = Assembly.GetExecutingAssembly().Location;
            AppBaseDir = Path.GetDirectoryName(exeLoc) ?? AppDomain.CurrentDomain.BaseDirectory;
            PortableFlagPath = Path.Combine(AppBaseDir, "portable.flag");
            RefreshPaths();
        }

        public void RefreshPaths()
        {
            IsPortableMode = File.Exists(PortableFlagPath);
            if (IsPortableMode)
            {
                DataDir = Path.Combine(AppBaseDir, "data");
                AppsRootDir = Path.Combine(AppBaseDir, "apps");
            }
            else
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string root = Path.Combine(localAppData, "DeskHub");
                DataDir = root;
                AppsRootDir = Path.Combine(root, "apps");
            }

            if (!Directory.Exists(DataDir)) Directory.CreateDirectory(DataDir);
            if (!Directory.Exists(AppsRootDir)) Directory.CreateDirectory(AppsRootDir);
            StateFilePath = Path.Combine(DataDir, "state.json");
        }

        public void SetPortableMode(bool enable)
        {
            try
            {
                if (enable && !File.Exists(PortableFlagPath))
                {
                    File.WriteAllText(PortableFlagPath, "");
                }
                else if (!enable && File.Exists(PortableFlagPath))
                {
                    File.Delete(PortableFlagPath);
                }
            }
            catch
            {
            }
            RefreshPaths();
        }

        public HubState LoadState()
        {
            HubState loaded = TryReadStateFile(StateFilePath);
            if (loaded == null)
            {
                loaded = TryReadStateFile(StateFilePath + ".bak");
            }
            if (loaded == null)
            {
                loaded = new HubState();
            }

            EnsureSeedCatalogApps(loaded);
            loaded.LaunchAtStartup = IsStartupRegistryEnabled();
            return loaded;
        }

        private HubState TryReadStateFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                string raw = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(raw)) return null;
                return _json.Deserialize<HubState>(raw);
            }
            catch
            {
                return null;
            }
        }

        public void SaveState(HubState state)
        {
            if (state == null) return;
            lock (_saveLock)
            {
                try
                {
                    if (!Directory.Exists(DataDir)) Directory.CreateDirectory(DataDir);
                    string jsonText = _json.Serialize(state);
                    byte[] bytes = Encoding.UTF8.GetBytes(jsonText);

                    string tmpPath = StateFilePath + ".tmp";
                    string bakPath = StateFilePath + ".bak";

                    using (FileStream fs = new FileStream(
                        tmpPath,
                        FileMode.Create,
                        FileAccess.Write,
                        FileShare.None,
                        4096,
                        FileOptions.WriteThrough))
                    {
                        fs.Write(bytes, 0, bytes.Length);
                        fs.Flush(true);
                    }

                    if (File.Exists(StateFilePath))
                    {
                        File.Replace(tmpPath, StateFilePath, bakPath, true);
                    }
                    else
                    {
                        File.Move(tmpPath, StateFilePath);
                    }
                }
                catch
                {
                }
            }
        }

        public void EnsureSeedCatalogApps(HubState state)
        {
            if (state.Apps == null) state.Apps = new List<ManagedAppRecord>();

            List<CatalogAppEntry> seeds = LoadBundledOrDefaultSeeds();
            MergeCatalogEntries(state, seeds, true);

            // 检查每个应用本地目录中是否实际存在可执行文件，修正安装状态
            foreach (ManagedAppRecord app in state.Apps)
            {
                if (string.IsNullOrEmpty(app.InstallDir))
                {
                    app.InstallDir = Path.Combine(AppsRootDir, app.Id);
                }
                if (app.IsWebApp()) continue;

                string exeFull = GetInstalledExePath(app);
                if (!File.Exists(exeFull))
                {
                    app.InstalledVersion = "";
                }
            }
        }

        public void MergeCatalogEntries(HubState state, List<CatalogAppEntry> entries, bool autoSubscribeFirstRun)
        {
            if (entries == null) return;
            bool isEmptyInitial = state.Apps.Count == 0;

            foreach (CatalogAppEntry entry in entries)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.repo)) continue;
                string id = string.IsNullOrWhiteSpace(entry.id)
                    ? entry.repo.Replace('/', '-').ToLowerInvariant()
                    : entry.id.Trim().ToLowerInvariant();

                ManagedAppRecord existing = null;
                foreach (ManagedAppRecord item in state.Apps)
                {
                    if (string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(item.Repo, entry.repo, StringComparison.OrdinalIgnoreCase))
                    {
                        existing = item;
                        break;
                    }
                }

                bool isWeb = string.Equals(entry.kind, "web", StringComparison.OrdinalIgnoreCase);
                if (existing == null)
                {
                    ManagedAppRecord rec = new ManagedAppRecord();
                    rec.Id = id;
                    rec.Name = string.IsNullOrWhiteSpace(entry.name) ? id : entry.name;
                    rec.Tagline = entry.tagline ?? "";
                    rec.Category = string.IsNullOrWhiteSpace(entry.category) ? "生态工具" : entry.category;
                    rec.Repo = entry.repo.Trim();
                    rec.Kind = isWeb ? "web" : "desktop";
                    rec.LocalDir = entry.localDir ?? "";
                    rec.ExeName = isWeb
                        ? ""
                        : (string.IsNullOrWhiteSpace(entry.exeName) ? (rec.Name + ".exe") : entry.exeName);
                    rec.IconSymbol = string.IsNullOrWhiteSpace(entry.iconSymbol) ? "📦" : entry.iconSymbol;
                    rec.AccentHex = string.IsNullOrWhiteSpace(entry.accentHex) ? "#2563EB" : entry.accentHex;
                    rec.SupportsPortableFlag = isWeb ? false : entry.supportsPortableFlag;
                    rec.Official = entry.official;
                    rec.Subscribed = isEmptyInitial && autoSubscribeFirstRun;
                    rec.Policy = (int)SubscriptionPolicy.NotifyOnly;
                    rec.InstallDir = Path.Combine(AppsRootDir, id);
                    state.Apps.Add(rec);
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(entry.name)) existing.Name = entry.name;
                    if (!string.IsNullOrWhiteSpace(entry.tagline)) existing.Tagline = entry.tagline;
                    if (!string.IsNullOrWhiteSpace(entry.category)) existing.Category = entry.category;
                    if (!string.IsNullOrWhiteSpace(entry.kind)) existing.Kind = entry.kind;
                    if (!string.IsNullOrWhiteSpace(entry.localDir)) existing.LocalDir = entry.localDir;
                    if (isWeb)
                    {
                        existing.ExeName = "";
                        existing.SupportsPortableFlag = false;
                    }
                    else if (!string.IsNullOrWhiteSpace(entry.exeName))
                    {
                        existing.ExeName = entry.exeName;
                    }
                    if (!string.IsNullOrWhiteSpace(entry.iconSymbol)) existing.IconSymbol = entry.iconSymbol;
                    if (!string.IsNullOrWhiteSpace(entry.accentHex)) existing.AccentHex = entry.accentHex;
                    if (!isWeb) existing.SupportsPortableFlag = entry.supportsPortableFlag;
                    if (entry.official) existing.Official = true;
                }
            }
        }

        private List<CatalogAppEntry> LoadBundledOrDefaultSeeds()
        {
            try
            {
                string localCatalog = Path.Combine(AppBaseDir, "catalog.json");
                if (File.Exists(localCatalog))
                {
                    string raw = File.ReadAllText(localCatalog, Encoding.UTF8);
                    CatalogFeed feed = _json.Deserialize<CatalogFeed>(raw);
                    if (feed != null && feed.apps != null && feed.apps.Count > 0)
                    {
                        return feed.apps;
                    }
                }
            }
            catch
            {
            }

            List<CatalogAppEntry> list = new List<CatalogAppEntry>();

            CatalogAppEntry dt = new CatalogAppEntry();
            dt.id = "desktimer";
            dt.name = "DeskTimer";
            dt.tagline = "极致轻量原生 Windows 桌面倒计时与温和置顶闹钟提醒工具 (~90KB)";
            dt.category = "效率专注";
            dt.repo = "matteo-gz/DeskTimer";
            dt.exeName = "DeskTimer.exe";
            dt.iconSymbol = "⏱";
            dt.accentHex = "#2563EB";
            dt.supportsPortableFlag = true;
            dt.official = true;
            list.Add(dt);

            CatalogAppEntry pn = new CatalogAppEntry();
            pn.id = "pinnote";
            pn.name = "PinNote";
            pn.tagline = "零暗病、永远钉在眼前的原生桌面置顶便签与待办清单工具 (~70KB)";
            pn.category = "笔记待办";
            pn.repo = "matteo-gz/PinNote";
            pn.exeName = "PinNote.exe";
            pn.iconSymbol = "📌";
            pn.accentHex = "#D97706";
            pn.supportsPortableFlag = true;
            pn.official = true;
            list.Add(pn);

            CatalogAppEntry bm = new CatalogAppEntry();
            bm.id = "chrome-bookmark-manager";
            bm.name = "书签栏管家";
            bm.tagline = "Chrome / Edge 书签栏可视化管理：多列整理、语义星图、域名归类与备份恢复";
            bm.category = "浏览器扩展";
            bm.kind = "web";
            bm.repo = "matteo-gz/chrome-bookmark-manager";
            bm.exeName = "";
            bm.localDir = "extensions/chrome-bookmark-manager";
            bm.iconSymbol = "🔖";
            bm.accentHex = "#7C3AED";
            bm.supportsPortableFlag = false;
            bm.official = true;
            list.Add(bm);

            return list;
        }

        public string GetInstalledExePath(ManagedAppRecord app)
        {
            if (app == null) return "";
            string dir = string.IsNullOrWhiteSpace(app.InstallDir)
                ? Path.Combine(AppsRootDir, app.Id)
                : app.InstallDir;
            return Path.Combine(dir, app.ExeName);
        }

        public bool IsAppInstalled(ManagedAppRecord app)
        {
            if (app != null && app.IsWebApp())
            {
                WebExtensionSnapshot snap = BrowserExtensionService.Query(app, this);
                if (snap.AnyPresent && !string.IsNullOrEmpty(snap.InstalledVersion))
                {
                    app.InstalledVersion = snap.InstalledVersion;
                }
                return snap.AnyPresent;
            }

            string exePath = GetInstalledExePath(app);
            return !string.IsNullOrEmpty(exePath) && File.Exists(exePath);
        }

        public static void AppendLog(HubState state, string appName, string message, bool isError)
        {
            if (state == null) return;
            if (state.Logs == null) state.Logs = new List<ActivityLogItem>();

            ActivityLogItem log = new ActivityLogItem();
            log.TimeText = DateTime.Now.ToString("MM-dd HH:mm:ss");
            log.AppName = appName ?? "DeskHub";
            log.Summary = message ?? "";
            log.IsError = isError;

            state.Logs.Insert(0, log);
            if (state.Logs.Count > 80)
            {
                state.Logs.RemoveRange(80, state.Logs.Count - 80);
            }
        }

        public bool IsStartupRegistryEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(RunValueName);
                    return val != null && !string.IsNullOrWhiteSpace(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        public void SetStartupRegistry(bool enable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, true))
                {
                    if (key == null) return;
                    if (enable)
                    {
                        string exePath = Assembly.GetExecutingAssembly().Location;
                        key.SetValue(RunValueName, string.Format("\"{0}\" --minimized", exePath));
                    }
                    else
                    {
                        key.DeleteValue(RunValueName, false);
                    }
                }
            }
            catch
            {
            }
        }
    }
}

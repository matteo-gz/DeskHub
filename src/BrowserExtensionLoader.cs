using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Automation;
using Microsoft.Win32;

namespace DeskHub
{
    public static class BrowserExtensionLoader
    {
        public static string Install(string browserId, string extensionDir)
        {
            if (string.IsNullOrWhiteSpace(extensionDir) || !File.Exists(Path.Combine(extensionDir, "manifest.json")))
            {
                throw new InvalidOperationException("扩展文件不完整，无法安装。");
            }

            BrowserSpec spec = Resolve(browserId);
            if (string.IsNullOrEmpty(spec.ExePath) || !File.Exists(spec.ExePath))
            {
                throw new InvalidOperationException("这台电脑上没有找到 " + spec.DisplayName + "。");
            }

            string profile = ReadLastProfile(spec.UserDataDir);
            return InstallViaUiAutomation(spec, spec.UserDataDir, profile, extensionDir, false);
        }

        public static string SelfTest()
        {
            StringBuilder report = new StringBuilder();
            report.AppendLine(TestBrowser("chrome"));
            report.AppendLine(TestBrowser("edge"));
            return report.ToString();
        }

        private static string TestBrowser(string browserId)
        {
            BrowserSpec spec = Resolve(browserId);
            if (string.IsNullOrEmpty(spec.ExePath)) return browserId + " missing-exe";

            string userData = Path.Combine(Path.GetTempPath(), "deskhub-uia-selftest-" + browserId);
            try
            {
                if (Directory.Exists(userData)) Directory.Delete(userData, true);
            }
            catch
            {
            }
            Directory.CreateDirectory(userData);

            string extensionDir = FindTestExtension();
            if (string.IsNullOrEmpty(extensionDir)) return browserId + " missing-extension";

            int launchedPid = 0;
            try
            {
                string id = InstallViaUiAutomation(spec, userData, "Default", extensionDir, true, out launchedPid);
                string loaded = ReadExtensionState(userData, "Default", extensionDir);
                return browserId + " id=" + id + " loaded=" + loaded;
            }
            catch (Exception ex)
            {
                return browserId + " FAIL " + ex.Message;
            }
            finally
            {
                if (launchedPid > 0) KillTree(launchedPid);
                Thread.Sleep(400);
                try { if (Directory.Exists(userData)) Directory.Delete(userData, true); } catch { }
            }
        }

        private static string FindTestExtension()
        {
            string baseDir = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location) ?? "";
            string bundled = Path.Combine(baseDir, "extensions", "chrome-bookmark-manager");
            if (File.Exists(Path.Combine(bundled, "manifest.json"))) return bundled;
            string scratch = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "chrome-bookmark-manager"));
            if (File.Exists(Path.Combine(scratch, "manifest.json"))) return scratch;
            return "";
        }

        private static string InstallViaUiAutomation(
            BrowserSpec spec,
            string userDataDir,
            string profileDir,
            string extensionDir,
            bool tempProfile)
        {
            int ignoredPid;
            return InstallViaUiAutomation(spec, userDataDir, profileDir, extensionDir, tempProfile, out ignoredPid);
        }

        private static string InstallViaUiAutomation(
            BrowserSpec spec,
            string userDataDir,
            string profileDir,
            string extensionDir,
            bool tempProfile,
            out int launchedPid)
        {
            launchedPid = 0;
            string fullExtDir = Path.GetFullPath(extensionDir).TrimEnd('\\');
            string manifestName = ReadManifestName(fullExtDir);
            ResetLog();
            Log("Install start browser=" + spec.DisplayName + " profile=" + profileDir + " ext=" + fullExtDir);

            AutomationElement browserWindow = OpenOrReuseBrowserWindow(spec, userDataDir, profileDir, tempProfile, out launchedPid);
            if (browserWindow == null)
            {
                Log("No browser window found");
                throw new InvalidOperationException("没有找到 " + spec.DisplayName + " 窗口，请确认浏览器可以正常打开。");
            }

            IntPtr hwnd = new IntPtr(browserWindow.Current.NativeWindowHandle);
            uint windowPid;
            GetWindowThreadProcessId(hwnd, out windowPid);
            Log("Selected window hwnd=" + hwnd + " pid=" + windowPid + " title='" + WindowTitle(hwnd) + "'");

            BringToFront(hwnd);
            NavigateAddressBar(browserWindow, hwnd, spec.ExtensionsUrl);

            AutomationElement devToggle = WaitForDevModeToggle(browserWindow, spec.IsEdge, 10000);
            if (devToggle == null)
            {
                throw new InvalidOperationException(spec.DisplayName + " 扩展页没有加载出开发者模式开关。");
            }

            EnsureDeveloperModeOn(devToggle);

            AutomationElement loadButton = WaitForLoadUnpackedButton(browserWindow, 6000);
            if (loadButton == null)
            {
                throw new InvalidOperationException(spec.DisplayName + " 扩展页没有找到“加载已解压的扩展程序”按钮。");
            }

            FolderPick pick = new FolderPick();
            pick.BrowserHwnd = hwnd;
            pick.ProcessId = (int)windowPid;
            pick.ProcessName = spec.ProcessName;
            pick.Folder = fullExtDir;
            Thread picker = new Thread(delegate() { pick.Run(); });
            picker.SetApartmentState(ApartmentState.STA);
            picker.IsBackground = true;
            picker.Start();

            InvokeElement(loadButton);

            picker.Join(16000);
            pick.Done = true;

            if (!pick.Succeeded && !string.IsNullOrEmpty(pick.Error))
            {
                throw new InvalidOperationException(spec.DisplayName + " 没有自动选中扩展目录：" + pick.Error);
            }

            string extId = WaitForExtensionInstalled(browserWindow, userDataDir, profileDir, fullExtDir, manifestName, 8000);
            if (string.IsNullOrEmpty(extId))
            {
                throw new InvalidOperationException(spec.DisplayName + " 没有完成加载扩展，请再试一次。");
            }

            return extId;
        }

        private static AutomationElement OpenOrReuseBrowserWindow(
            BrowserSpec spec,
            string userDataDir,
            string profileDir,
            bool tempProfile,
            out int launchedPid)
        {
            launchedPid = 0;
            if (tempProfile)
            {
                string args = "--user-data-dir=\"" + userDataDir + "\""
                    + " --profile-directory=\"" + profileDir + "\""
                    + " --no-first-run --no-default-browser-check --disable-sync"
                    + " --force-renderer-accessibility --window-size=1280,800 about:blank";
                Process proc = StartBrowserProcess(spec.ExePath, args);
                if (proc != null)
                {
                    launchedPid = proc.Id;
                    proc.Dispose();
                }
                return WaitForBrowserWindow(spec.ProcessName, launchedPid, 12000);
            }

            AutomationElement existing = FindBrowserWindow(spec.ProcessName, 0);
            if (existing != null)
            {
                // Open a new blank tab in the existing browser without closing any user tabs.
                Process tabProc = StartBrowserProcess(spec.ExePath, "about:blank");
                if (tabProc != null) tabProc.Dispose();
                Thread.Sleep(700);
                AutomationElement active = FindForegroundBrowserWindow(spec.ProcessName);
                return active ?? FindBrowserWindow(spec.ProcessName, 0) ?? existing;
            }

            StringBuilder launchArgs = new StringBuilder();
            if (!string.IsNullOrEmpty(profileDir))
            {
                launchArgs.Append("--profile-directory=\"").Append(profileDir).Append("\" ");
            }
            launchArgs.Append("--force-renderer-accessibility about:blank");
            Process started = StartBrowserProcess(spec.ExePath, launchArgs.ToString());
            if (started != null)
            {
                launchedPid = started.Id;
                started.Dispose();
            }
            return WaitForBrowserWindow(spec.ProcessName, 0, 12000);
        }

        private static Process StartBrowserProcess(string exePath, string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = exePath;
            psi.Arguments = args;
            psi.UseShellExecute = false;
            return Process.Start(psi);
        }

        private static AutomationElement WaitForBrowserWindow(string processName, int targetPid, int timeoutMs)
        {
            int waited = 0;
            while (waited < timeoutMs)
            {
                AutomationElement win = FindBrowserWindow(processName, targetPid);
                if (win != null) return win;
                Thread.Sleep(250);
                waited += 250;
            }
            return FindBrowserWindow(processName, targetPid);
        }

        private static AutomationElement FindForegroundBrowserWindow(string processName)
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return null;
            if (!IsMatchingBrowserHwnd(fg, processName)) return null;
            try
            {
                return AutomationElement.FromHandle(fg);
            }
            catch
            {
                return null;
            }
        }

        private static AutomationElement FindBrowserWindow(string processName, int targetPid)
        {
            HashSet<int> pids = new HashSet<int>();
            if (targetPid > 0)
            {
                pids.Add(targetPid);
            }
            else
            {
                Process[] procs = Process.GetProcessesByName(processName);
                foreach (Process p in procs)
                {
                    try { pids.Add(p.Id); } catch { }
                    p.Dispose();
                }
            }
            if (pids.Count == 0) return null;

            List<IntPtr> candidates = new List<IntPtr>();
            EnumWindows(delegate(IntPtr hwnd, IntPtr lParam)
            {
                if (!IsWindowVisible(hwnd)) return true;
                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (!pids.Contains((int)pid)) return true;
                string cls = WindowClass(hwnd);
                if (!string.Equals(cls, "Chrome_WidgetWin_1", StringComparison.Ordinal)) return true;
                string title = WindowTitle(hwnd);
                if (string.IsNullOrWhiteSpace(title)) return true;
                if (!IsIconic(hwnd))
                {
                    RECT rect;
                    if (GetWindowRect(hwnd, out rect))
                    {
                        if ((rect.Right - rect.Left) < 250 || (rect.Bottom - rect.Top) < 200) return true;
                    }
                }
                candidates.Add(hwnd);
                return true;
            }, IntPtr.Zero);

            if (candidates.Count == 0) return null;

            AutomationElement bestFallback = null;
            foreach (IntPtr hwnd in candidates)
            {
                try
                {
                    AutomationElement el = AutomationElement.FromHandle(hwnd);
                    if (el == null) continue;
                    Log("Candidate hwnd=" + hwnd + " title='" + WindowTitle(hwnd) + "'");
                    if (FindAddressBar(el) != null)
                    {
                        return el;
                    }
                    if (bestFallback == null) bestFallback = el;
                }
                catch
                {
                }
            }
            return bestFallback;
        }

        private static bool IsMatchingBrowserHwnd(IntPtr hwnd, string processName)
        {
            if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd)) return false;
            if (!string.Equals(WindowClass(hwnd), "Chrome_WidgetWin_1", StringComparison.Ordinal)) return false;
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            try
            {
                using (Process proc = Process.GetProcessById((int)pid))
                {
                    return string.Equals(proc.ProcessName, processName, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
                return false;
            }
        }

        private static void BringToFront(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            if (IsIconic(hwnd)) ShowWindow(hwnd, 9);
            SetForegroundWindow(hwnd);
            Thread.Sleep(200);
        }

        private static void NavigateAddressBar(AutomationElement browserWindow, IntPtr hwnd, string url)
        {
            AutomationElement addr = null;
            int waited = 0;
            while (waited < 4000)
            {
                addr = FindAddressBar(browserWindow);
                if (addr != null) break;
                Thread.Sleep(250);
                waited += 250;
            }

            if (addr != null)
            {
                Log("Address bar found via UIA: name='" + SafeName(addr) + "' aid='" + SafeAutomationId(addr) + "'");
                try
                {
                    addr.SetFocus();
                    Thread.Sleep(100);
                    object patternObj;
                    if (addr.TryGetCurrentPattern(ValuePattern.Pattern, out patternObj))
                    {
                        ValuePattern vp = (ValuePattern)patternObj;
                        vp.SetValue(url);
                        Thread.Sleep(150);
                        SendEnterKey(hwnd);
                        Thread.Sleep(800);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    Log("UIA address bar failed, falling back to Ctrl+L: " + ex.Message);
                }
            }
            else
            {
                Log("Address bar not found via UIA, using Ctrl+L + SendInput fallback");
            }

            BringToFront(hwnd);
            SendCtrlKey('L');
            Thread.Sleep(200);
            SendUnicodeText(url);
            Thread.Sleep(150);
            SendEnterKey(hwnd);
            Thread.Sleep(900);
        }

        private static AutomationElement FindAddressBar(AutomationElement browserWindow)
        {
            try
            {
                Condition editCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit);
                AutomationElementCollection edits = browserWindow.FindAll(TreeScope.Descendants, editCond);
                AutomationElement fallback = null;
                for (int i = 0; i < edits.Count; i++)
                {
                    AutomationElement el = edits[i];
                    string name = SafeName(el);
                    string aid = SafeAutomationId(el);
                    if (name.IndexOf("Address", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("地址", StringComparison.Ordinal) >= 0 ||
                        aid.StartsWith("view_101", StringComparison.OrdinalIgnoreCase))
                    {
                        return el;
                    }
                    if (fallback == null) fallback = el;
                }
                return fallback;
            }
            catch
            {
                return null;
            }
        }

        private static AutomationElement WaitForDevModeToggle(AutomationElement browserWindow, bool isEdge, int timeoutMs)
        {
            int waited = 0;
            bool triedEdgeMenu = false;
            while (waited < timeoutMs)
            {
                AutomationElement toggle = FindDevModeToggle(browserWindow);
                if (toggle != null) return toggle;

                if (isEdge && !triedEdgeMenu && waited >= 1500)
                {
                    AutomationElement menu = FindButtonMatching(browserWindow, null, new string[] { "Extensions menu", "扩展菜单" });
                    if (menu != null)
                    {
                        triedEdgeMenu = true;
                        InvokeElement(menu);
                        Thread.Sleep(600);
                        toggle = FindDevModeToggle(browserWindow);
                        if (toggle != null) return toggle;
                    }
                }

                Thread.Sleep(350);
                waited += 350;
            }
            return FindDevModeToggle(browserWindow);
        }

        private static AutomationElement FindDevModeToggle(AutomationElement browserWindow)
        {
            return FindToggleOrButtonMatching(
                browserWindow,
                new string[] { "devMode", "dev-switch" },
                new string[] { "Developer mode", "开发者模式", "开发人员模式" });
        }

        private static AutomationElement WaitForLoadUnpackedButton(AutomationElement browserWindow, int timeoutMs)
        {
            int waited = 0;
            while (waited < timeoutMs)
            {
                AutomationElement btn = FindButtonMatching(
                    browserWindow,
                    new string[] { "loadUnpacked" },
                    new string[] { "Load unpacked", "加载已解压", "加载解压缩" });
                if (btn != null) return btn;
                Thread.Sleep(300);
                waited += 300;
            }
            return null;
        }

        private static AutomationElement FindToggleOrButtonMatching(AutomationElement root, string[] automationIds, string[] names)
        {
            try
            {
                Condition cond = new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox));
                AutomationElementCollection items = root.FindAll(TreeScope.Descendants, cond);
                for (int i = 0; i < items.Count; i++)
                {
                    AutomationElement el = items[i];
                    if (MatchesAny(SafeAutomationId(el), automationIds, true) || MatchesAny(SafeName(el), names, false))
                    {
                        return el;
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private static AutomationElement FindButtonMatching(AutomationElement root, string[] automationIds, string[] names)
        {
            try
            {
                Condition cond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
                AutomationElementCollection items = root.FindAll(TreeScope.Descendants, cond);
                for (int i = 0; i < items.Count; i++)
                {
                    AutomationElement el = items[i];
                    if (MatchesAny(SafeAutomationId(el), automationIds, true) || MatchesAny(SafeName(el), names, false))
                    {
                        return el;
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private static bool MatchesAny(string actual, string[] expected, bool exact)
        {
            if (string.IsNullOrEmpty(actual) || expected == null) return false;
            foreach (string token in expected)
            {
                if (string.IsNullOrEmpty(token)) continue;
                if (exact)
                {
                    if (string.Equals(actual, token, StringComparison.OrdinalIgnoreCase)) return true;
                }
                else
                {
                    if (actual.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                }
            }
            return false;
        }

        private static void EnsureDeveloperModeOn(AutomationElement devToggle)
        {
            object patternObj;
            if (devToggle.TryGetCurrentPattern(TogglePattern.Pattern, out patternObj))
            {
                TogglePattern tp = (TogglePattern)patternObj;
                if (tp.Current.ToggleState != ToggleState.On)
                {
                    tp.Toggle();
                    Thread.Sleep(700);
                }
                return;
            }

            InvokeElement(devToggle);
            Thread.Sleep(700);
        }

        private static void InvokeElement(AutomationElement element)
        {
            object patternObj;
            if (element.TryGetCurrentPattern(InvokePattern.Pattern, out patternObj))
            {
                ((InvokePattern)patternObj).Invoke();
                return;
            }
            if (element.TryGetCurrentPattern(TogglePattern.Pattern, out patternObj))
            {
                ((TogglePattern)patternObj).Toggle();
                return;
            }
            throw new InvalidOperationException("无法触发浏览器扩展页按钮。");
        }

        private static string WaitForExtensionInstalled(
            AutomationElement browserWindow,
            string userDataDir,
            string profileDir,
            string extensionDir,
            string manifestName,
            int timeoutMs)
        {
            int waited = 0;
            bool seenInUi = false;
            while (waited < timeoutMs)
            {
                string id = ReadInstalledExtensionId(userDataDir, profileDir, extensionDir, manifestName);
                if (IsExtensionId(id)) return id;

                if (!seenInUi && waited >= 1000 && PageShowsExtension(browserWindow, manifestName))
                {
                    seenInUi = true;
                }

                if (seenInUi)
                {
                    string uiId = FindExtensionIdInUi(browserWindow, manifestName);
                    if (IsExtensionId(uiId)) return uiId;
                }

                Thread.Sleep(400);
                waited += 400;
            }
            string finalId = ReadInstalledExtensionId(userDataDir, profileDir, extensionDir, manifestName);
            if (IsExtensionId(finalId)) return finalId;
            return seenInUi ? "installed" : "";
        }

        private static bool PageShowsExtension(AutomationElement browserWindow, string manifestName)
        {
            if (string.IsNullOrEmpty(manifestName)) return false;
            try
            {
                Condition textCond = new PropertyCondition(AutomationElement.NameProperty, manifestName);
                AutomationElement hit = browserWindow.FindFirst(TreeScope.Descendants, textCond);
                return hit != null;
            }
            catch
            {
                return false;
            }
        }

        private static string FindExtensionIdInUi(AutomationElement browserWindow, string manifestName)
        {
            try
            {
                Condition textCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text);
                AutomationElementCollection items = browserWindow.FindAll(TreeScope.Descendants, textCond);
                bool afterManifest = string.IsNullOrEmpty(manifestName);
                for (int i = 0; i < items.Count; i++)
                {
                    string name = SafeName(items[i]);
                    if (string.IsNullOrEmpty(name)) continue;
                    if (!afterManifest)
                    {
                        if (name.IndexOf(manifestName, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            afterManifest = true;
                        }
                        continue;
                    }
                    string candidate = ExtractExtensionId(name);
                    if (IsExtensionId(candidate)) return candidate;
                }
            }
            catch
            {
            }
            return "";
        }

        private static string ExtractExtensionId(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length < 32) return "";
            int run = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c >= 'a' && c <= 'p')
                {
                    run++;
                    if (run == 32)
                    {
                        bool leftBoundary = (i - 32 < 0) || !char.IsLetterOrDigit(text[i - 32]);
                        bool rightBoundary = (i + 1 >= text.Length) || !char.IsLetterOrDigit(text[i + 1]);
                        if (leftBoundary && rightBoundary)
                        {
                            return text.Substring(i - 31, 32);
                        }
                    }
                }
                else
                {
                    run = 0;
                }
            }
            return "";
        }

        private static string ReadManifestName(string extensionDir)
        {
            try
            {
                string path = Path.Combine(extensionDir, "manifest.json");
                if (!File.Exists(path)) return "";
                string raw = File.ReadAllText(path, Encoding.UTF8);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(raw);
                if (root != null && root.ContainsKey("name") && root["name"] != null)
                {
                    return root["name"].ToString().Trim();
                }
            }
            catch
            {
            }
            return "";
        }

        private static string ReadInstalledExtensionId(string userDataDir, string profileDir, string extensionDir, string manifestName)
        {
            string normTarget = extensionDir.TrimEnd('\\');
            string[] files = new string[]
            {
                Path.Combine(userDataDir, profileDir, "Secure Preferences"),
                Path.Combine(userDataDir, profileDir, "Preferences")
            };
            foreach (string file in files)
            {
                try
                {
                    if (!File.Exists(file)) continue;
                    string raw;
                    using (FileStream fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (StreamReader reader = new StreamReader(fs, Encoding.UTF8, true))
                    {
                        raw = reader.ReadToEnd();
                    }
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    ser.MaxJsonLength = 32 * 1024 * 1024;
                    Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(raw);
                    if (root == null || !root.ContainsKey("extensions")) continue;
                    Dictionary<string, object> extensions = root["extensions"] as Dictionary<string, object>;
                    if (extensions == null || !extensions.ContainsKey("settings")) continue;
                    Dictionary<string, object> settings = extensions["settings"] as Dictionary<string, object>;
                    if (settings == null) continue;

                    foreach (KeyValuePair<string, object> pair in settings)
                    {
                        Dictionary<string, object> item = pair.Value as Dictionary<string, object>;
                        if (item == null) continue;
                        string loadedPath = item.ContainsKey("path") && item["path"] != null ? item["path"].ToString().TrimEnd('\\') : "";
                        if (!string.IsNullOrEmpty(loadedPath) && string.Equals(loadedPath, normTarget, StringComparison.OrdinalIgnoreCase))
                        {
                            return pair.Key;
                        }
                        if (!string.IsNullOrEmpty(manifestName))
                        {
                            Dictionary<string, object> manifest = item.ContainsKey("manifest") ? item["manifest"] as Dictionary<string, object> : null;
                            string itemName = manifest != null && manifest.ContainsKey("name") && manifest["name"] != null ? manifest["name"].ToString() : "";
                            if (string.Equals(itemName, manifestName, StringComparison.OrdinalIgnoreCase))
                            {
                                return pair.Key;
                            }
                        }
                    }
                }
                catch
                {
                }
            }
            return "";
        }

        private static string ReadExtensionState(string userDataDir, string profileDir, string extensionDir)
        {
            string id = ReadInstalledExtensionId(userDataDir, profileDir, extensionDir, ReadManifestName(extensionDir));
            return IsExtensionId(id) ? "installed(" + id + ")" : "absent";
        }

        private static string ReadLastProfile(string userDataDir)
        {
            try
            {
                string path = Path.Combine(userDataDir, "Local State");
                if (!File.Exists(path)) return "Default";
                string raw = File.ReadAllText(path, Encoding.UTF8);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = 8 * 1024 * 1024;
                Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(raw);
                if (root == null || !root.ContainsKey("profile")) return "Default";
                Dictionary<string, object> profile = root["profile"] as Dictionary<string, object>;
                if (profile == null || !profile.ContainsKey("last_used") || profile["last_used"] == null) return "Default";
                string name = profile["last_used"].ToString();
                if (string.IsNullOrWhiteSpace(name)) return "Default";
                foreach (char c in name)
                {
                    bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == ' ' || c == '-' || c == '_';
                    if (!ok) return "Default";
                }
                return name;
            }
            catch
            {
                return "Default";
            }
        }

        private static BrowserSpec Resolve(string browserId)
        {
            bool edge = string.Equals(browserId, "edge", StringComparison.OrdinalIgnoreCase);
            BrowserSpec spec = new BrowserSpec();
            spec.IsEdge = edge;
            spec.DisplayName = edge ? "Edge" : "Chrome";
            spec.ProcessName = edge ? "msedge" : "chrome";
            spec.ExtensionsUrl = edge ? "edge://extensions/" : "chrome://extensions/";
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (edge)
            {
                spec.UserDataDir = Path.Combine(local, "Microsoft", "Edge", "User Data");
                spec.ExePath = FindExe("msedge.exe", new string[]
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft", "Edge", "Application", "msedge.exe"),
                    Path.Combine(local, "Microsoft", "Edge", "Application", "msedge.exe")
                });
            }
            else
            {
                spec.UserDataDir = Path.Combine(local, "Google", "Chrome", "User Data");
                spec.ExePath = FindExe("chrome.exe", new string[]
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Google", "Chrome", "Application", "chrome.exe"),
                    Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Google", "Chrome", "Application", "chrome.exe")
                });
            }
            return spec;
        }

        private static string FindExe(string exeName, string[] candidates)
        {
            try
            {
                string subKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exeName;
                RegistryKey[] roots = new RegistryKey[] { Registry.CurrentUser, Registry.LocalMachine };
                foreach (RegistryKey root in roots)
                {
                    using (RegistryKey key = root.OpenSubKey(subKey, false))
                    {
                        if (key == null) continue;
                        object value = key.GetValue("");
                        if (value == null) continue;
                        string path = value.ToString().Trim().Trim('"');
                        if (File.Exists(path)) return path;
                    }
                }
            }
            catch
            {
            }
            foreach (string candidate in candidates)
            {
                if (File.Exists(candidate)) return candidate;
            }
            return "";
        }

        private static void KillTree(int pid)
        {
            if (pid <= 0) return;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "taskkill.exe";
                psi.Arguments = "/PID " + pid.ToString() + " /T /F";
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                Process proc = Process.Start(psi);
                if (proc != null)
                {
                    proc.WaitForExit(6000);
                    proc.Dispose();
                }
            }
            catch
            {
            }
        }

        private sealed class FolderPick
        {
            public IntPtr BrowserHwnd;
            public int ProcessId;
            public string ProcessName;
            public string Folder;
            public volatile bool Done;
            public volatile bool Succeeded;
            public string Error;
            private readonly List<IntPtr> _hwnds = new List<IntPtr>();

            public void Run()
            {
                try
                {
                    int waited = 0;
                    IntPtr seenDialog = IntPtr.Zero;
                    while (!Done && waited < 15000)
                    {
                        IntPtr dialog = FindDialog();
                        if (dialog != IntPtr.Zero)
                        {
                            if (seenDialog != dialog)
                            {
                                // Wait for IFileOpenDialog to finish its initial folder navigation.
                                seenDialog = dialog;
                                Thread.Sleep(550);
                                if (!IsWindow(dialog)) continue;
                            }
                            try { ChooseFolder(dialog, Folder); } catch { }
                            Thread.Sleep(600);
                            if (!IsWindow(dialog))
                            {
                                Succeeded = true;
                                return;
                            }
                        }
                        Thread.Sleep(250);
                        waited += 250;
                    }
                    if (!Done && !Succeeded) Error = "文件夹选择框没有响应。";
                }
                catch (Exception ex)
                {
                    Error = ex.Message;
                }
            }

            private IntPtr FindDialog()
            {
                CollectWindows();
                IntPtr fallback = IntPtr.Zero;
                foreach (IntPtr hwnd in _hwnds)
                {
                    string cls = WindowClass(hwnd);
                    string title = WindowTitle(hwnd);
                    if (cls == "#32770" && title.Length > 0) return hwnd;
                    if (fallback == IntPtr.Zero && (cls == "#32770" || LooksLikeDialog(title))) fallback = hwnd;
                }
                return fallback;
            }

            private void CollectWindows()
            {
                _hwnds.Clear();
                HashSet<int> browserPids = new HashSet<int>();
                if (ProcessId > 0) browserPids.Add(ProcessId);
                if (!string.IsNullOrEmpty(ProcessName))
                {
                    Process[] procs = Process.GetProcessesByName(ProcessName);
                    foreach (Process p in procs)
                    {
                        try { browserPids.Add(p.Id); } catch { }
                        p.Dispose();
                    }
                }

                EnumWindows(delegate(IntPtr hwnd, IntPtr lParam)
                {
                    if (!IsWindowVisible(hwnd)) return true;
                    string cls = WindowClass(hwnd);
                    if (cls != "#32770") return true;
                    string title = WindowTitle(hwnd);
                    uint pid;
                    GetWindowThreadProcessId(hwnd, out pid);
                    IntPtr owner = GetWindow(hwnd, 4);
                    if ((BrowserHwnd != IntPtr.Zero && owner == BrowserHwnd) ||
                        browserPids.Contains((int)pid) ||
                        LooksLikeDialog(title))
                    {
                        _hwnds.Add(hwnd);
                    }
                    return true;
                }, IntPtr.Zero);
            }

            private static bool LooksLikeDialog(string title)
            {
                if (string.IsNullOrEmpty(title)) return false;
                if (title.IndexOf("Chrome", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                if (title.IndexOf("Edge", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                if (title.IndexOf("Select", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                if (title.IndexOf("Folder", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                if (title.IndexOf("选择", StringComparison.Ordinal) >= 0) return true;
                if (title.IndexOf("文件夹", StringComparison.Ordinal) >= 0) return true;
                if (title.IndexOf("扩展", StringComparison.Ordinal) >= 0) return true;
                if (title.IndexOf("extension", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                return false;
            }
        }

        private static void ChooseFolder(IntPtr dialog, string folder)
        {
            SetForegroundWindow(dialog);
            Thread.Sleep(80);
            IntPtr edit = FindChildWithId(dialog, 1152);
            if (edit == IntPtr.Zero) edit = FindChildWithId(dialog, 1148);
            if (edit != IntPtr.Zero)
            {
                SendMessageText(edit, 0x000C, IntPtr.Zero, folder);
                Thread.Sleep(200);
                // Re-apply once in case initial folder load cleared it
                if (!string.Equals(WindowTitle(edit).Trim(), folder, StringComparison.OrdinalIgnoreCase))
                {
                    SendMessageText(edit, 0x000C, IntPtr.Zero, folder);
                    Thread.Sleep(150);
                }
            }
            IntPtr ok = FindChildWithId(dialog, 1);
            if (ok != IntPtr.Zero)
            {
                SendMessageText(ok, 0x00F5, IntPtr.Zero, null);
            }
        }

        private static IntPtr FindChildWithId(IntPtr parent, int id)
        {
            IntPtr direct = GetDlgItem(parent, id);
            if (direct != IntPtr.Zero) return direct;
            IntPtr found = IntPtr.Zero;
            EnumChildWindows(parent, delegate(IntPtr child, IntPtr lParam)
            {
                if (GetDlgCtrlID(child) == id)
                {
                    found = child;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        private static void SendEnterKey(IntPtr hwnd)
        {
            PostMessage(hwnd, 0x0100, new IntPtr(0x0D), new IntPtr(0x001C0001));
            PostMessage(hwnd, 0x0101, new IntPtr(0x0D), new IntPtr(unchecked((int)0xC01C0001)));
        }

        private static void SendCtrlKey(char key)
        {
            ushort vk = (ushort)char.ToUpperInvariant(key);
            INPUT[] inputs = new INPUT[4];
            inputs[0] = MakeKeyInput(0x11, 0, 0);        // VK_CONTROL down
            inputs[1] = MakeKeyInput(vk, 0, 0);          // key down
            inputs[2] = MakeKeyInput(vk, 0, 0x0002);     // key up
            inputs[3] = MakeKeyInput(0x11, 0, 0x0002);   // VK_CONTROL up
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        private static void SendUnicodeText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            INPUT[] inputs = new INPUT[text.Length * 2];
            for (int i = 0; i < text.Length; i++)
            {
                ushort ch = (ushort)text[i];
                inputs[i * 2] = MakeKeyInput(0, ch, 0x0004);          // KEYEVENTF_UNICODE
                inputs[i * 2 + 1] = MakeKeyInput(0, ch, 0x0004 | 0x0002);
            }
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        private static INPUT MakeKeyInput(ushort vk, ushort scan, uint flags)
        {
            INPUT input = new INPUT();
            input.type = 1; // INPUT_KEYBOARD
            input.u.ki.wVk = vk;
            input.u.ki.wScan = scan;
            input.u.ki.dwFlags = flags;
            return input;
        }

        private static void ResetLog()
        {
            try
            {
                string path = Path.Combine(Path.GetTempPath(), "deskhub-ext-install.log");
                File.WriteAllText(path, "", Encoding.UTF8);
            }
            catch
            {
            }
        }

        private static void Log(string line)
        {
            try
            {
                string path = Path.Combine(Path.GetTempPath(), "deskhub-ext-install.log");
                File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss.fff ") + line + "\r\n", Encoding.UTF8);
            }
            catch
            {
            }
        }

        private static string SafeName(AutomationElement el)
        {
            try { return el.Current.Name ?? ""; } catch { return ""; }
        }

        private static string SafeAutomationId(AutomationElement el)
        {
            try { return el.Current.AutomationId ?? ""; } catch { return ""; }
        }

        private static bool IsExtensionId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length != 32) return false;
            foreach (char c in id)
            {
                if (c < 'a' || c > 'p') return false;
            }
            return true;
        }

        private struct BrowserSpec
        {
            public bool IsEdge;
            public string DisplayName;
            public string ProcessName;
            public string ExePath;
            public string UserDataDir;
            public string ExtensionsUrl;
        }

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion u;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDlgItem(IntPtr hDlg, int nIDDlgItem);

        [DllImport("user32.dll")]
        private static extern int GetDlgCtrlID(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
        private static extern IntPtr SendMessageText(IntPtr hWnd, uint msg, IntPtr wParam, string lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        private static string WindowTitle(IntPtr hwnd)
        {
            StringBuilder sb = new StringBuilder(512);
            GetWindowText(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        private static string WindowClass(IntPtr hwnd)
        {
            StringBuilder sb = new StringBuilder(256);
            GetClassName(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }
    }
}

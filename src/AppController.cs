using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace DeskHub
{
    public sealed class AppInstallTaskProgress
    {
        public int Percent { get; set; }
        public string Message { get; set; }
    }

    public sealed class AppController : IDisposable
    {
        private readonly Application _app;
        private readonly uint _activateMsg;
        private readonly bool _startMinimized;

        public StorageService Storage { get; private set; }
        public HubState State { get; private set; }
        public bool HasUserSwitchedTab { get; set; }

        private MainWindow _window;
        private Forms.NotifyIcon _trayIcon;
        private Icon _generatedIcon;
        private DispatcherTimer _pollTimer;
        private DispatcherTimer _runningMonitorTimer;
        private bool _isCheckingAll;
        private readonly Dictionary<string, AppInstallTaskProgress> _activeTasks;
        private readonly ExtensionGuideServer _guideServer;

        public AppController(Application app, uint activateMsg, bool startMinimized)
        {
            _app = app;
            _activateMsg = activateMsg;
            _startMinimized = startMinimized;
            _activeTasks = new Dictionary<string, AppInstallTaskProgress>(StringComparer.OrdinalIgnoreCase);
            _guideServer = new ExtensionGuideServer();

            Storage = new StorageService();
            State = Storage.LoadState();
        }

        public void Initialize()
        {
            SetupTrayIcon();

            _window = new MainWindow(this, _activateMsg);
            if (!_startMinimized)
            {
                _window.Show();
            }

            // 仅当主面板打开可见时才每 3 秒刷新子软件运行状态，最小化到托盘时严格 0% CPU
            _runningMonitorTimer = new DispatcherTimer();
            _runningMonitorTimer.Interval = TimeSpan.FromSeconds(3);
            _runningMonitorTimer.Tick += delegate
            {
                if (_window != null && _window.IsVisible && _activeTasks.Count == 0)
                {
                    _window.RebuildCurrentView();
                }
            };
            _runningMonitorTimer.Start();

            SetupBackgroundUpdateTimer();

            // 启动后延迟 2 秒自动静默拉取最新生态软件版本信息
            DispatcherTimer bootCheck = new DispatcherTimer();
            bootCheck.Interval = TimeSpan.FromSeconds(2);
            bootCheck.Tick += delegate
            {
                bootCheck.Stop();
                CheckAllUpdatesAsync(false);
            };
            bootCheck.Start();
        }

        private void SetupBackgroundUpdateTimer()
        {
            if (_pollTimer != null)
            {
                _pollTimer.Stop();
                _pollTimer = null;
            }

            if (State.CheckIntervalMinutes <= 0) return;

            _pollTimer = new DispatcherTimer();
            _pollTimer.Interval = TimeSpan.FromMinutes(State.CheckIntervalMinutes);
            _pollTimer.Tick += delegate
            {
                CheckAllUpdatesAsync(false);
            };
            _pollTimer.Start();
        }

        public void UpdateCheckInterval(int minutes)
        {
            State.CheckIntervalMinutes = minutes;
            Storage.SaveState(State);
            SetupBackgroundUpdateTimer();
            SetStatus(minutes > 0
                ? string.Format("已设置每 {0} 分钟自动检查订阅更新", minutes)
                : "已关闭后台定时检查");
        }

        public void SetTheme(string themeName)
        {
            State.Theme = themeName;
            Storage.SaveState(State);
            if (_window != null)
            {
                _window.ApplyTheme(ThemePalette.FromName(themeName));
            }
        }

        public void SetLaunchAtStartup(bool enable)
        {
            Storage.SetStartupRegistry(enable);
            State.LaunchAtStartup = Storage.IsStartupRegistryEnabled();
            Storage.SaveState(State);
            RebuildTrayMenu();
        }

        public void TogglePortableMode(bool enable)
        {
            Storage.SetPortableMode(enable);
            Storage.SaveState(State);
            if (_window != null)
            {
                _window.RebuildCurrentView();
                SetStatus("已切换存储目录至: " + Storage.AppsRootDir);
            }
        }

        public void SaveAndRefresh()
        {
            Storage.SaveState(State);
            RebuildTrayMenu();
            if (_window != null) _window.RebuildCurrentView();
        }

        public AppInstallTaskProgress GetInstallProgress(string appId)
        {
            AppInstallTaskProgress p;
            if (_activeTasks.TryGetValue(appId, out p)) return p;
            return null;
        }

        public void ShowMainWindow()
        {
            if (_window == null) return;
            if (!_window.IsVisible) _window.Show();
            if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
            _window.Activate();
            NativeMethods.SetForegroundWindow(new System.Windows.Interop.WindowInteropHelper(_window).Handle);
            _window.RebuildCurrentView();
        }

        public void LaunchApp(ManagedAppRecord app)
        {
            if (app != null && app.IsWebApp())
            {
                LaunchWebApp(app);
                return;
            }

            try
            {
                string exePath = Storage.GetInstalledExePath(app);
                ProcessManager.StartApp(exePath);
                SetStatus("已启动 " + app.Name);
                if (_window != null) _window.RebuildCurrentView();
            }
            catch (Exception ex)
            {
                LogEvent(app.Name, "启动失败: " + ex.Message, true);
                SetStatus("启动失败: " + ex.Message);
            }
        }

        private void LaunchWebApp(ManagedAppRecord app)
        {
            try
            {
                WebExtensionSnapshot snap = BrowserExtensionService.Query(app, Storage);
                BrowserExtensionStatus target = snap.FirstEnabled();
                if (target == null)
                {
                    InstallOrUpdateAppAsync(app, true);
                    return;
                }

                BrowserExtensionService.OpenManager(target);
                SetStatus("已在 " + target.BrowserName + " 打开 " + app.Name);
            }
            catch (Exception ex)
            {
                LogEvent(app.Name, "打开扩展失败: " + ex.Message, true);
                SetStatus("打开扩展失败: " + ex.Message);
            }
        }

        public void StopApp(ManagedAppRecord app)
        {
            try
            {
                string exePath = Storage.GetInstalledExePath(app);
                ProcessManager.StopAppGracefully(exePath, 2500);
                SetStatus("已停止 " + app.Name);
                if (_window != null) _window.RebuildCurrentView();
            }
            catch (Exception ex)
            {
                SetStatus("停止进程失败: " + ex.Message);
            }
        }

        public void UninstallApp(ManagedAppRecord app)
        {
            try
            {
                if (app != null && app.IsWebApp())
                {
                    WebExtensionSnapshot snap = BrowserExtensionService.Query(app, Storage);
                    BrowserExtensionService.DeleteStagedCopy(Storage, app);
                    app.InstalledVersion = "";
                    LogEvent(app.Name, "已删除扩展副本。浏览器里若仍显示，请在扩展页点移除。书签不会被删除。", false);
                    SaveAndRefresh();
                    SetStatus("已移除 " + app.Name + " 的本地扩展文件");
                    if (snap != null)
                    {
                        foreach (BrowserExtensionStatus browser in snap.Browsers)
                        {
                            if (!browser.ExtensionPresent || string.IsNullOrEmpty(browser.ExePath)) continue;
                            try { BrowserExtensionService.OpenExtensionsPage(browser); } catch { }
                        }
                    }
                    return;
                }

                InstallerService.UninstallApp(app, true);
                LogEvent(app.Name, "已卸载程序文件（保留用户数据）", false);
                SaveAndRefresh();
                SetStatus("已卸载 " + app.Name);
            }
            catch (Exception ex)
            {
                LogEvent(app.Name, "卸载出错: " + ex.Message, true);
                SetStatus("卸载出错: " + ex.Message);
            }
        }

        public void SubscribeCustomRepoAsync(string repoSlug, SubscriptionPolicy policy, bool installNow)
        {
            SetStatus("正在连接 GitHub 获取仓库 " + repoSlug + " 信息...");
            string token = State.GitHubToken;

            Task.Run(delegate
            {
                try
                {
                    SubscriptionProbeResult probe = GitHubCatalogService.ProbeCustomRepository(repoSlug, token);
                    _app.Dispatcher.Invoke(new Action(delegate
                    {
                        List<CatalogAppEntry> single = new List<CatalogAppEntry>();
                        single.Add(probe.Entry);
                        Storage.MergeCatalogEntries(State, single, false);

                        ManagedAppRecord added = null;
                        foreach (ManagedAppRecord a in State.Apps)
                        {
                            if (string.Equals(a.Repo, probe.Entry.repo, StringComparison.OrdinalIgnoreCase))
                            {
                                added = a;
                                break;
                            }
                        }

                        if (added != null)
                        {
                            added.Subscribed = true;
                            added.Policy = (int)policy;
                            if (probe.Release != null)
                            {
                                InstallerService.ApplySnapshotToRecord(added, probe.Release);
                            }
                            LogEvent(added.Name, "已添加 GitHub 仓库订阅 (" + added.Repo + ")", false);
                            SaveAndRefresh();
                            SetStatus("成功订阅 " + added.Name);

                            if (installNow && probe.Release != null)
                            {
                                InstallOrUpdateAppAsync(added, true);
                            }
                        }
                    }));
                }
                catch (Exception ex)
                {
                    _app.Dispatcher.Invoke(new Action(delegate
                    {
                        LogEvent(repoSlug, "添加订阅失败: " + ex.Message, true);
                        SetStatus("订阅失败: " + ex.Message);
                    }));
                }
            });
        }

        public void CheckAllUpdatesAsync(bool manualTrigger)
        {
            if (_isCheckingAll) return;
            _isCheckingAll = true;
            if (manualTrigger)
            {
                SetStatus(State.PreferLocalSource
                    ? "正在从本地源同步生态清单并检查本地最新版本..."
                    : "正在同步生态清单并检查 GitHub Releases 最新版本...");
            }

            string catalogUrl = State.CatalogUrl;
            string mirror = State.MirrorPrefix;
            string token = State.GitHubToken;
            bool preferLocal = State.PreferLocalSource;
            List<ManagedAppRecord> snapshotApps = new List<ManagedAppRecord>(State.Apps);

            Task.Run(delegate
            {
                CatalogFeed remoteFeed = null;
                try
                {
                    string effectiveCatalog = catalogUrl;
                    string resolvedLocal;
                    if (preferLocal && !GitHubCatalogService.TryResolveLocalPath(effectiveCatalog, out resolvedLocal))
                    {
                        string localCat = Path.Combine(Storage.AppBaseDir, "catalog.json");
                        if (!File.Exists(localCat))
                        {
                            string parentDir = Path.GetDirectoryName(Storage.AppBaseDir);
                            if (!string.IsNullOrEmpty(parentDir))
                            {
                                localCat = Path.Combine(parentDir, "catalog.json");
                            }
                        }
                        if (File.Exists(localCat)) effectiveCatalog = localCat;
                    }
                    remoteFeed = GitHubCatalogService.FetchRemoteCatalog(effectiveCatalog, mirror, token);
                }
                catch
                {
                    // 远程生态仓库尚未创建或离线时静默使用本地已知应用列表
                }

                if (remoteFeed != null && remoteFeed.apps != null && remoteFeed.apps.Count > 0)
                {
                    _app.Dispatcher.Invoke(new Action(delegate
                    {
                        Storage.MergeCatalogEntries(State, remoteFeed.apps, false);
                        snapshotApps = new List<ManagedAppRecord>(State.Apps);
                    }));
                }

                List<ManagedAppRecord> autoUpdateQueue = new List<ManagedAppRecord>();
                List<string> notifyNames = new List<string>();
                int checkedCount = 0;

                foreach (ManagedAppRecord app in snapshotApps)
                {
                    if (!manualTrigger && (!app.Subscribed || app.GetPolicy() == SubscriptionPolicy.Manual))
                    {
                        continue;
                    }

                    try
                    {
                        ReleaseSnapshot snap = null;
                        if (preferLocal)
                        {
                            snap = GitHubCatalogService.FetchLocalRelease(app, Storage);
                        }
                        if (snap == null)
                        {
                            snap = GitHubCatalogService.FetchLatestRelease(app.Repo, token);
                        }
                        if (snap != null && !string.IsNullOrEmpty(snap.TagName))
                        {
                            checkedCount++;
                            _app.Dispatcher.Invoke(new Action(delegate
                            {
                                string prevLatest = app.LatestVersion;
                                InstallerService.ApplySnapshotToRecord(app, snap);

                                bool isInstalled = Storage.IsAppInstalled(app);
                                if (isInstalled && GitHubCatalogService.IsUpdateAvailable(app.InstalledVersion, app.LatestVersion))
                                {
                                    if (app.Subscribed && app.GetPolicy() == SubscriptionPolicy.AutoUpdate)
                                    {
                                        autoUpdateQueue.Add(app);
                                    }
                                    else if (app.Subscribed && (manualTrigger || !string.Equals(prevLatest, app.LatestVersion, StringComparison.OrdinalIgnoreCase)))
                                    {
                                        notifyNames.Add(app.Name + " " + app.LatestVersion);
                                    }
                                }
                            }));
                        }
                    }
                    catch (Exception ex)
                    {
                        if (manualTrigger && !IsBenignMissingRelease(app, ex))
                        {
                            _app.Dispatcher.Invoke(new Action(delegate
                            {
                                LogEvent(app.Name, "检查版本失败: " + ex.Message, true);
                            }));
                        }
                    }
                }

                _app.Dispatcher.Invoke(new Action(delegate
                {
                    _isCheckingAll = false;
                    Storage.SaveState(State);
                    if (_window != null) _window.RebuildCurrentView();

                    if (notifyNames.Count > 0)
                    {
                        string joined = string.Join("、", notifyNames.ToArray());
                        ShowTrayBalloon("发现软件新版本", joined + " 已发布，点击打开面板一键更新。");
                        SetStatus("发现可用更新: " + joined);
                    }
                    else if (manualTrigger)
                    {
                        SetStatus(string.Format("检查完毕（共核验 {0} 款软件，当前均为最新状态）", checkedCount));
                    }

                    // 依次执行订阅了「后台静默自动更新」的软件升级
                    foreach (ManagedAppRecord target in autoUpdateQueue)
                    {
                        InstallOrUpdateAppAsync(target, false);
                    }
                }));
            });
        }

        public void InstallOrUpdateAppAsync(ManagedAppRecord app, bool launchIfFirstInstall)
        {
            if (app == null || _activeTasks.ContainsKey(app.Id)) return;
            if (app.IsWebApp())
            {
                InstallWebExtensionAsync(app);
                return;
            }

            bool wasUpdate = Storage.IsAppInstalled(app);
            AppInstallTaskProgress prog = new AppInstallTaskProgress();
            prog.Percent = 1;
            prog.Message = "准备中...";
            _activeTasks[app.Id] = prog;

            if (_window != null) _window.RebuildCurrentView();

            string mirror = State.MirrorPrefix;
            string token = State.GitHubToken;
            bool preferLocal = State.PreferLocalSource;

            Task.Run(delegate
            {
                try
                {
                    InstallResult res = InstallerService.InstallOrUpdate(
                        app,
                        Storage,
                        mirror,
                        token,
                        launchIfFirstInstall,
                        preferLocal,
                        delegate(int pct, string msg)
                        {
                            _app.Dispatcher.Invoke(new Action(delegate
                            {
                                prog.Percent = pct;
                                prog.Message = msg;
                                if (_window != null && _window.IsVisible)
                                {
                                    _window.RebuildCurrentView();
                                }
                            }));
                        });

                    _app.Dispatcher.Invoke(new Action(delegate
                    {
                        _activeTasks.Remove(app.Id);
                        HasUserSwitchedTab = true;
                        string verifyTag = res.Sha256Verified ? "SHA256 严格校验通过" : "解压完成";
                        string actionWord = wasUpdate ? "已热更新至 " : "已成功安装 ";
                        LogEvent(app.Name, actionWord + res.InstalledVersion + " (" + verifyTag + ")", false);

                        SaveAndRefresh();
                        if (!wasUpdate && _window != null)
                        {
                            _window.SwitchToTab("installed");
                        }
                        SetStatus(app.Name + " " + actionWord + res.InstalledVersion + " · " + verifyTag);

                        if (wasUpdate && (_window == null || !_window.IsVisible))
                        {
                            ShowTrayBalloon("软件自动热更新完成", app.Name + " 已升级至 " + res.InstalledVersion);
                        }
                    }));
                }
                catch (Exception ex)
                {
                    _app.Dispatcher.Invoke(new Action(delegate
                    {
                        _activeTasks.Remove(app.Id);
                        LogEvent(app.Name, "安装/更新失败: " + ex.Message, true);
                        SaveAndRefresh();
                        SetStatus(app.Name + " 失败: " + ex.Message);
                        if (_window != null && _window.IsVisible)
                        {
                            MessageBox.Show(_window, app.Name + " 安装/更新未完成：\n" + ex.Message, "DeskHub 提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                        }
                    }));
                }
            });
        }

        private void SetupTrayIcon()
        {
            _generatedIcon = BuildRuntimeTrayIcon();
            _trayIcon = new Forms.NotifyIcon();
            _trayIcon.Icon = _generatedIcon;
            _trayIcon.Text = "DeskHub - 轻量桌面软件生态中心";
            _trayIcon.Visible = true;

            _trayIcon.MouseClick += delegate(object s, Forms.MouseEventArgs e)
            {
                if (e.Button == Forms.MouseButtons.Left)
                {
                    if (_window != null && _window.IsVisible && _window.WindowState != WindowState.Minimized)
                    {
                        _window.Hide();
                    }
                    else
                    {
                        ShowMainWindow();
                    }
                }
            };

            _trayIcon.BalloonTipClicked += delegate { ShowMainWindow(); };
            RebuildTrayMenu();
        }

        public void RebuildTrayMenu()
        {
            if (_trayIcon == null) return;
            Forms.ContextMenuStrip cms = new Forms.ContextMenuStrip();

            Forms.ToolStripMenuItem openHub = new Forms.ToolStripMenuItem("打开 DeskHub 面板");
            openHub.Font = new Font(openHub.Font, System.Drawing.FontStyle.Bold);
            openHub.Click += delegate { ShowMainWindow(); };
            cms.Items.Add(openHub);

            cms.Items.Add(new Forms.ToolStripSeparator());

            bool anyInstalled = false;
            foreach (ManagedAppRecord app in State.Apps)
            {
                if (!Storage.IsAppInstalled(app)) continue;
                anyInstalled = true;
                ManagedAppRecord captured = app;
                string label = app.IsWebApp()
                    ? "🔖 打开 " + app.Name
                    : "▶ 启动 " + app.Name + " (" + app.InstalledVersion + ")";
                Forms.ToolStripMenuItem appItem = new Forms.ToolStripMenuItem(label);
                appItem.Click += delegate { LaunchApp(captured); };
                cms.Items.Add(appItem);
            }

            if (anyInstalled)
            {
                cms.Items.Add(new Forms.ToolStripSeparator());
            }

            Forms.ToolStripMenuItem checkItem = new Forms.ToolStripMenuItem("↻ 立即检查全部更新");
            checkItem.Click += delegate { CheckAllUpdatesAsync(true); };
            cms.Items.Add(checkItem);

            Forms.ToolStripMenuItem autoBoot = new Forms.ToolStripMenuItem("开机自动启动 DeskHub");
            autoBoot.Checked = State.LaunchAtStartup;
            autoBoot.Click += delegate { SetLaunchAtStartup(!State.LaunchAtStartup); };
            cms.Items.Add(autoBoot);

            cms.Items.Add(new Forms.ToolStripSeparator());

            Forms.ToolStripMenuItem exitItem = new Forms.ToolStripMenuItem("退出 DeskHub");
            exitItem.Click += delegate { ExitApplication(); };
            cms.Items.Add(exitItem);

            _trayIcon.ContextMenuStrip = cms;
        }

        private void InstallWebExtensionAsync(ManagedAppRecord app)
        {
            AppInstallTaskProgress prog = new AppInstallTaskProgress();
            prog.Percent = 8;
            prog.Message = "正在准备浏览器扩展...";
            _activeTasks[app.Id] = prog;
            if (_window != null) _window.RebuildCurrentView();

            string mirror = State.MirrorPrefix;
            string token = State.GitHubToken;

            Task.Run(delegate
            {
                try
                {
                    string stagePath = BrowserExtensionService.Stage(
                        app,
                        Storage,
                        mirror,
                        token,
                        State.PreferLocalSource,
                        delegate(int pct, string msg)
                        {
                            _app.Dispatcher.Invoke(new Action(delegate
                            {
                                prog.Percent = pct;
                                prog.Message = msg;
                                if (_window != null && _window.IsVisible)
                                {
                                    _window.RebuildCurrentView();
                                }
                            }));
                        });

                    _app.Dispatcher.Invoke(new Action(delegate
                    {
                        _activeTasks.Remove(app.Id);
                        app.InstallDir = stagePath;
                        try
                        {
                            _guideServer.Publish(app, stagePath);
                            _guideServer.OpenInBrowser();
                            LogEvent(app.Name, "已打开本机安装页 " + _guideServer.GuideUrl, false);
                            SetStatus(app.Name + " 的安装页已在浏览器打开");
                            if (_window == null || !_window.IsVisible)
                            {
                                ShowTrayBalloon("安装页已打开", "在页面上点一下，把「" + app.Name + "」装进 Chrome 或 Edge。");
                            }
                        }
                        catch (Exception openEx)
                        {
                            LogEvent(app.Name, "打开安装页失败: " + openEx.Message, true);
                            SetStatus("安装页打开失败: " + openEx.Message);
                            if (_window != null && _window.IsVisible)
                            {
                                MessageBox.Show(_window, "安装页没有打开：\n" + openEx.Message, "DeskHub 提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                            }
                        }
                        BrowserExtensionService.Invalidate(app.Id);
                        SaveAndRefresh();
                    }));
                }
                catch (Exception ex)
                {
                    _app.Dispatcher.Invoke(new Action(delegate
                    {
                        _activeTasks.Remove(app.Id);
                        LogEvent(app.Name, "准备扩展失败: " + ex.Message, true);
                        SaveAndRefresh();
                        SetStatus(app.Name + " 失败: " + ex.Message);
                        if (_window != null && _window.IsVisible)
                        {
                            MessageBox.Show(_window, app.Name + " 未能准备扩展文件：\n" + ex.Message, "DeskHub 提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                        }
                    }));
                }
            });
        }

        private static bool IsBenignMissingRelease(ManagedAppRecord app, Exception ex)
        {
            if (app == null || !app.IsWebApp() || ex == null) return false;
            string msg = ex.Message ?? "";
            return msg.IndexOf("404", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   msg.IndexOf("Not Found", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   msg.IndexOf("未找到", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void ShowTrayBalloon(string title, string text)
        {
            if (_trayIcon == null) return;
            try
            {
                _trayIcon.ShowBalloonTip(4000, title, text, Forms.ToolTipIcon.Info);
            }
            catch
            {
            }
        }

        private void LogEvent(string appName, string msg, bool isErr)
        {
            StorageService.AppendLog(State, appName, msg, isErr);
        }

        private void SetStatus(string msg)
        {
            if (_window != null) _window.SetStatusBanner(msg);
        }

        public void ExitApplication()
        {
            Dispose();
            _app.Shutdown();
        }

        public void Dispose()
        {
            if (_guideServer != null) _guideServer.Dispose();
            if (_pollTimer != null) _pollTimer.Stop();
            if (_runningMonitorTimer != null) _runningMonitorTimer.Stop();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            if (_generatedIcon != null)
            {
                _generatedIcon.Dispose();
                _generatedIcon = null;
            }
        }

        private static Icon BuildRuntimeTrayIcon()
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(System.Drawing.Color.Transparent);

                Rectangle rect = new Rectangle(2, 2, 28, 28);
                using (LinearGradientBrush bg = new LinearGradientBrush(
                    rect,
                    System.Drawing.Color.FromArgb(255, 59, 130, 246),
                    System.Drawing.Color.FromArgb(255, 79, 70, 229),
                    45f))
                {
                    g.FillEllipse(bg, rect);
                }

                // 白色四格生态方块图标
                using (SolidBrush wb = new SolidBrush(System.Drawing.Color.White))
                {
                    g.FillRectangle(wb, 9, 9, 6, 6);
                    g.FillRectangle(wb, 17, 9, 6, 6);
                    g.FillRectangle(wb, 9, 17, 6, 6);
                    g.FillRectangle(wb, 17, 17, 6, 6);
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    Icon cloned = (Icon)Icon.FromHandle(hIcon).Clone();
                    return cloned;
                }
                finally
                {
                    NativeMethods.DestroyIcon(hIcon);
                }
            }
        }
    }
}

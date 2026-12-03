using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace DeskHub
{
    public sealed class MainWindow : Window
    {
        private readonly AppController _controller;
        private readonly uint _activateMsg;
        private ThemePalette _palette;

        private string _activeTab; // "installed" | "discover" | "updates" | "settings"
        private string _searchKeyword;

        private Border _outerBorder;
        private Grid _headerGrid;
        private TextBlock _titleLabel;
        private TextBlock _subtitleLabel;
        private Button _refreshBtn;
        private Button _addRepoBtn;
        private TextBox _searchBox;
        private StackPanel _tabStrip;
        private ScrollViewer _contentScroll;
        private StackPanel _contentList;
        private Border _statusBar;
        private TextBlock _statusText;

        public MainWindow(AppController controller, uint activateMsg)
        {
            _controller = controller;
            _activateMsg = activateMsg;
            _activeTab = "installed";
            _searchKeyword = "";
            _palette = ThemePalette.FromName(_controller.State.Theme);

            Title = "DeskHub - 轻量软件生态中心";
            Width = 446;
            Height = 660;
            MinWidth = 400;
            MinHeight = 520;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            BuildVisualTree();
            ApplyTheme(_palette);
            RebuildCurrentView();

            SourceInitialized += OnSourceInitialized;
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            HwndSource source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            if (source != null)
            {
                source.AddHook(WndProc);
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (_activateMsg != 0 && (uint)msg == _activateMsg)
            {
                _controller.ShowMainWindow();
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void BuildVisualTree()
        {
            _outerBorder = new Border();
            _outerBorder.CornerRadius = new CornerRadius(12);
            _outerBorder.BorderThickness = new Thickness(1);
            _outerBorder.Margin = new Thickness(8);

            DropShadowEffect shadow = new DropShadowEffect();
            shadow.BlurRadius = 16;
            shadow.ShadowDepth = 3;
            shadow.Opacity = 0.28;
            shadow.Color = Colors.Black;
            _outerBorder.Effect = shadow;

            Grid mainGrid = new Grid();
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Header
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Search & Tabs
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Body
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Footer status

            // 1. Top Header (Toolbox Style)
            _headerGrid = new Grid();
            _headerGrid.Margin = new Thickness(16, 13, 12, 10);
            _headerGrid.Background = Brushes.Transparent;
            _headerGrid.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                if (e.ClickCount == 2)
                {
                    WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                }
                else if (e.ButtonState == MouseButtonState.Pressed)
                {
                    DragMove();
                }
            };

            _headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel brandRow = new StackPanel();
            brandRow.Orientation = Orientation.Horizontal;
            brandRow.VerticalAlignment = VerticalAlignment.Center;

            Border logoBadge = new Border();
            logoBadge.Width = 30;
            logoBadge.Height = 30;
            logoBadge.CornerRadius = new CornerRadius(8);
            logoBadge.Background = ThemePalette.BrushFromHex("#3B82F6", Brushes.RoyalBlue);
            logoBadge.Margin = new Thickness(0, 0, 10, 0);

            TextBlock logoGlyph = new TextBlock();
            logoGlyph.Text = "◈";
            logoGlyph.FontSize = 16;
            logoGlyph.FontWeight = FontWeights.Bold;
            logoGlyph.Foreground = Brushes.White;
            logoGlyph.HorizontalAlignment = HorizontalAlignment.Center;
            logoGlyph.VerticalAlignment = VerticalAlignment.Center;
            logoBadge.Child = logoGlyph;
            brandRow.Children.Add(logoBadge);

            StackPanel brandTextCol = new StackPanel();
            _titleLabel = new TextBlock();
            _titleLabel.Text = "DeskHub";
            _titleLabel.FontSize = 15.5;
            _titleLabel.FontWeight = FontWeights.Bold;

            _subtitleLabel = new TextBlock();
            _subtitleLabel.FontSize = 11;
            brandTextCol.Children.Add(_titleLabel);
            brandTextCol.Children.Add(_subtitleLabel);
            brandRow.Children.Add(brandTextCol);
            Grid.SetColumn(brandRow, 0);

            StackPanel winActions = new StackPanel();
            winActions.Orientation = Orientation.Horizontal;
            winActions.VerticalAlignment = VerticalAlignment.Center;

            _refreshBtn = CreateFlatButton("↻ 检查更新", 11.5, new Thickness(9, 4, 9, 4));
            _refreshBtn.Margin = new Thickness(0, 0, 6, 0);
            _refreshBtn.ToolTip = "同步生态源并检查所有已订阅软件的新版本";
            _refreshBtn.Click += delegate { _controller.CheckAllUpdatesAsync(true); };

            _addRepoBtn = CreateFlatButton("+ 订阅", 11.5, new Thickness(9, 4, 9, 4));
            _addRepoBtn.Margin = new Thickness(0, 0, 8, 0);
            _addRepoBtn.ToolTip = "手动添加 GitHub 软件仓库订阅";
            _addRepoBtn.Click += OnAddSubscriptionClick;

            Button hideBtn = CreateFlatButton("×", 14, new Thickness(8, 2, 8, 2));
            hideBtn.ToolTip = "收起到右下角系统托盘（右键托盘图标可彻底退出）";
            hideBtn.Click += delegate { Hide(); };

            winActions.Children.Add(_refreshBtn);
            winActions.Children.Add(_addRepoBtn);
            winActions.Children.Add(hideBtn);
            Grid.SetColumn(winActions, 1);

            _headerGrid.Children.Add(brandRow);
            _headerGrid.Children.Add(winActions);
            Grid.SetRow(_headerGrid, 0);
            mainGrid.Children.Add(_headerGrid);

            // 2. Search & Segmented Navigation Bar
            StackPanel navArea = new StackPanel();
            navArea.Margin = new Thickness(16, 0, 16, 8);

            Grid searchWrap = new Grid();
            searchWrap.Margin = new Thickness(0, 0, 0, 10);

            _searchBox = new TextBox();
            _searchBox.Height = 31;
            _searchBox.Padding = new Thickness(10, 5, 10, 5);
            _searchBox.FontSize = 12.5;
            _searchBox.TextChanged += delegate
            {
                _searchKeyword = (_searchBox.Text ?? "").Trim();
                RebuildCurrentView();
            };
            searchWrap.Children.Add(_searchBox);
            navArea.Children.Add(searchWrap);

            _tabStrip = new StackPanel();
            _tabStrip.Orientation = Orientation.Horizontal;
            navArea.Children.Add(_tabStrip);

            Grid.SetRow(navArea, 1);
            mainGrid.Children.Add(navArea);

            // 3. Scrollable Cards Content Area
            _contentScroll = new ScrollViewer();
            _contentScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _contentScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _contentScroll.Padding = new Thickness(16, 2, 16, 12);

            _contentList = new StackPanel();
            _contentScroll.Content = _contentList;
            Grid.SetRow(_contentScroll, 2);
            mainGrid.Children.Add(_contentScroll);

            // 4. Bottom Status Bar
            _statusBar = new Border();
            _statusBar.CornerRadius = new CornerRadius(0, 0, 11, 11);
            _statusBar.BorderThickness = new Thickness(0, 1, 0, 0);
            _statusBar.Padding = new Thickness(16, 7, 16, 7);

            _statusText = new TextBlock();
            _statusText.FontSize = 11.5;
            _statusText.TextTrimming = TextTrimming.CharacterEllipsis;
            _statusBar.Child = _statusText;
            Grid.SetRow(_statusBar, 3);
            mainGrid.Children.Add(_statusBar);

            _outerBorder.Child = mainGrid;
            Content = _outerBorder;
        }

        public void ApplyTheme(ThemePalette palette)
        {
            _palette = palette;
            _outerBorder.Background = palette.WindowBg;
            _outerBorder.BorderBrush = palette.BorderBrush;
            _titleLabel.Foreground = palette.TextPrimary;
            _subtitleLabel.Foreground = palette.TextMuted;

            _searchBox.Background = palette.InputBg;
            _searchBox.Foreground = palette.TextPrimary;
            _searchBox.BorderBrush = palette.BorderBrush;
            _searchBox.CaretBrush = palette.TextPrimary;

            _statusBar.Background = palette.HeaderBg;
            _statusBar.BorderBrush = palette.BorderBrush;
            _statusText.Foreground = palette.TextMuted;

            StyleButton(_refreshBtn, palette.CardBg, palette.TextSecondary, palette.BorderBrush);
            StyleButton(_addRepoBtn, palette.PrimarySoftBg, palette.PrimaryAccent, palette.PrimaryAccent);

            RebuildCurrentView();
        }

        public void SetStatusBanner(string text)
        {
            if (_statusText != null)
            {
                _statusText.Text = text ?? "";
            }
        }

        public void SwitchToTab(string tabKey)
        {
            _activeTab = tabKey;
            RebuildCurrentView();
        }

        public void RebuildCurrentView()
        {
            if (_contentList == null) return;

            int installedCount = 0;
            int updatableCount = 0;
            foreach (ManagedAppRecord app in _controller.State.Apps)
            {
                if (_controller.Storage.IsAppInstalled(app))
                {
                    installedCount++;
                    if (GitHubCatalogService.IsUpdateAvailable(app.InstalledVersion, app.LatestVersion))
                    {
                        updatableCount++;
                    }
                }
            }

            _subtitleLabel.Text = string.Format("v{0} · {1} · 已装 {2} 款{3}",
                Program.AppVersion,
                _controller.Storage.IsPortableMode ? "便携模式" : "标准模式",
                installedCount,
                updatableCount > 0 ? string.Format(" ({0} 款可更新)", updatableCount) : "");

            // 如果之前没有任何已安装软件且首次打开，自动聚焦「生态发现」便于直接一键订阅安装 DeskTimer / PinNote
            if (_activeTab == "installed" && installedCount == 0 && !_controller.HasUserSwitchedTab)
            {
                _activeTab = "discover";
            }

            RebuildTabStrip(installedCount, _controller.State.Apps.Count, updatableCount);

            _contentList.Children.Clear();
            if (_activeTab == "installed")
            {
                BuildInstalledTab();
            }
            else if (_activeTab == "discover")
            {
                BuildDiscoverTab();
            }
            else if (_activeTab == "updates")
            {
                BuildUpdatesAndLogsTab();
            }
            else if (_activeTab == "settings")
            {
                BuildSettingsTab();
            }

            if (string.IsNullOrEmpty(_statusText.Text))
            {
                _statusText.Text = "目录: " + _controller.Storage.AppsRootDir;
            }
        }

        private void RebuildTabStrip(int installedCount, int totalCount, int updatableCount)
        {
            _tabStrip.Children.Clear();
            AddTabButton("installed", string.Format("已安装 ({0})", installedCount));
            AddTabButton("discover", string.Format("生态订阅 ({0})", totalCount));
            AddTabButton("updates", updatableCount > 0 ? string.Format("更新动态 ({0})", updatableCount) : "更新动态");
            AddTabButton("settings", "设置");
        }

        private void AddTabButton(string key, string label)
        {
            bool active = string.Equals(_activeTab, key, StringComparison.OrdinalIgnoreCase);
            Button btn = new Button();
            btn.Content = label;
            btn.Padding = new Thickness(11, 5, 11, 5);
            btn.Margin = new Thickness(0, 0, 6, 0);
            btn.FontSize = 12.5;
            btn.FontWeight = active ? FontWeights.Bold : FontWeights.Normal;
            btn.Cursor = Cursors.Hand;
            StyleButton(
                btn,
                active ? _palette.PrimaryAccent : _palette.CardBg,
                active ? Brushes.White : _palette.TextSecondary,
                active ? _palette.PrimaryAccent : _palette.BorderBrush);

            btn.Click += delegate
            {
                _controller.HasUserSwitchedTab = true;
                _activeTab = key;
                RebuildCurrentView();
            };
            _tabStrip.Children.Add(btn);
        }

        private void BuildInstalledTab()
        {
            List<ManagedAppRecord> installed = new List<ManagedAppRecord>();
            foreach (ManagedAppRecord app in _controller.State.Apps)
            {
                if (_controller.Storage.IsAppInstalled(app) && MatchesSearch(app))
                {
                    installed.Add(app);
                }
            }

            if (installed.Count == 0)
            {
                Border emptyCard = CreateCardContainer();
                StackPanel sp = new StackPanel();
                sp.HorizontalAlignment = HorizontalAlignment.Center;
                sp.Margin = new Thickness(10, 18, 10, 18);

                TextBlock emptyTitle = new TextBlock();
                emptyTitle.Text = string.IsNullOrEmpty(_searchKeyword)
                    ? "尚未安装软件"
                    : "没有匹配的已安装软件";
                emptyTitle.FontSize = 14;
                emptyTitle.FontWeight = FontWeights.Bold;
                emptyTitle.Foreground = _palette.TextPrimary;
                emptyTitle.HorizontalAlignment = HorizontalAlignment.Center;

                TextBlock emptySub = new TextBlock();
                emptySub.Text = "前往「生态订阅」安装 DeskTimer、PinNote，或打开书签栏管家的安装页";
                emptySub.FontSize = 12;
                emptySub.Foreground = _palette.TextMuted;
                emptySub.TextWrapping = TextWrapping.Wrap;
                emptySub.TextAlignment = TextAlignment.Center;
                emptySub.Margin = new Thickness(0, 6, 0, 12);

                Button goDiscover = CreateFlatButton("浏览生态订阅库 →", 12.5, new Thickness(14, 6, 14, 6));
                goDiscover.HorizontalAlignment = HorizontalAlignment.Center;
                StyleButton(goDiscover, _palette.PrimaryAccent, Brushes.White, _palette.PrimaryAccent);
                goDiscover.Click += delegate
                {
                    _controller.HasUserSwitchedTab = true;
                    _activeTab = "discover";
                    RebuildCurrentView();
                };

                sp.Children.Add(emptyTitle);
                sp.Children.Add(emptySub);
                sp.Children.Add(goDiscover);
                emptyCard.Child = sp;
                _contentList.Children.Add(emptyCard);
                return;
            }

            foreach (ManagedAppRecord app in installed)
            {
                _contentList.Children.Add(BuildAppCard(app, true));
            }
        }

        private void BuildDiscoverTab()
        {
            foreach (ManagedAppRecord app in _controller.State.Apps)
            {
                if (!MatchesSearch(app)) continue;
                _contentList.Children.Add(BuildAppCard(app, false));
            }

            // 底部生态扩展提示卡
            Border footerCard = CreateCardContainer();
            StackPanel sp = new StackPanel();

            TextBlock tip = new TextBlock();
            tip.Text = "🌱 持续扩展软件生态：catalog.json 可推送桌面软件，也可推送浏览器扩展。也能手动订阅带 Release 的 GitHub 仓库。";
            tip.FontSize = 11.5;
            tip.Foreground = _palette.TextMuted;
            tip.TextWrapping = TextWrapping.Wrap;
            tip.Margin = new Thickness(0, 0, 0, 8);

            StackPanel btnRow = new StackPanel();
            btnRow.Orientation = Orientation.Horizontal;

            Button addBtn = CreateFlatButton("+ 订阅新 GitHub 仓库", 12, new Thickness(11, 5, 11, 5));
            StyleButton(addBtn, _palette.PrimarySoftBg, _palette.PrimaryAccent, _palette.PrimaryAccent);
            addBtn.Margin = new Thickness(0, 0, 8, 0);
            addBtn.Click += OnAddSubscriptionClick;

            Button syncBtn = CreateFlatButton("↻ 同步官方生态源", 12, new Thickness(11, 5, 11, 5));
            StyleButton(syncBtn, _palette.InputBg, _palette.TextSecondary, _palette.BorderBrush);
            syncBtn.Click += delegate { _controller.CheckAllUpdatesAsync(true); };

            btnRow.Children.Add(addBtn);
            btnRow.Children.Add(syncBtn);

            sp.Children.Add(tip);
            sp.Children.Add(btnRow);
            footerCard.Child = sp;
            _contentList.Children.Add(footerCard);
        }

        private Border BuildAppCard(ManagedAppRecord app, bool isInstalledView)
        {
            Border card = CreateCardContainer();
            StackPanel cardStack = new StackPanel();

            bool isWeb = app.IsWebApp();
            WebExtensionSnapshot webSnap = isWeb ? BrowserExtensionService.Query(app, _controller.Storage) : null;
            bool isInstalled = isWeb
                ? (webSnap != null && webSnap.AnyPresent)
                : _controller.Storage.IsAppInstalled(app);
            string exePath = _controller.Storage.GetInstalledExePath(app);
            bool isRunning = !isWeb && isInstalled && ProcessManager.IsAppRunning(exePath);
            bool hasUpdate = false;
            if (isWeb && webSnap != null)
            {
                string haveVer = string.IsNullOrEmpty(webSnap.InstalledVersion) ? app.InstalledVersion : webSnap.InstalledVersion;
                if (isInstalled && !string.IsNullOrEmpty(haveVer)) app.InstalledVersion = haveVer;
                hasUpdate = isInstalled && (
                    GitHubCatalogService.IsUpdateAvailable(haveVer, app.LatestVersion) ||
                    GitHubCatalogService.IsUpdateAvailable(haveVer, webSnap.SourceVersion));
            }
            else
            {
                hasUpdate = isInstalled && GitHubCatalogService.IsUpdateAvailable(app.InstalledVersion, app.LatestVersion);
            }
            AppInstallTaskProgress taskProg = _controller.GetInstallProgress(app.Id);

            Grid topRow = new Grid();
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // App Icon Badge
            Border iconBox = new Border();
            iconBox.Width = 38;
            iconBox.Height = 38;
            iconBox.CornerRadius = new CornerRadius(10);
            iconBox.Background = ThemePalette.BrushFromHex(app.AccentHex, (SolidColorBrush)_palette.PrimaryAccent);
            iconBox.Margin = new Thickness(0, 0, 11, 0);
            iconBox.VerticalAlignment = VerticalAlignment.Top;

            TextBlock iconTxt = new TextBlock();
            iconTxt.Text = string.IsNullOrEmpty(app.IconSymbol) ? "📦" : app.IconSymbol;
            iconTxt.FontSize = 18;
            iconTxt.Foreground = Brushes.White;
            iconTxt.HorizontalAlignment = HorizontalAlignment.Center;
            iconTxt.VerticalAlignment = VerticalAlignment.Center;
            iconBox.Child = iconTxt;
            Grid.SetColumn(iconBox, 0);

            // Title + Version + Running Status + Tagline
            StackPanel midCol = new StackPanel();
            WrapPanel titleWrap = new WrapPanel();
            titleWrap.VerticalAlignment = VerticalAlignment.Center;

            TextBlock nameTxt = new TextBlock();
            nameTxt.Text = app.Name;
            nameTxt.FontSize = 14;
            nameTxt.FontWeight = FontWeights.Bold;
            nameTxt.Foreground = _palette.TextPrimary;
            nameTxt.Margin = new Thickness(0, 0, 6, 0);
            titleWrap.Children.Add(nameTxt);

            string verText;
            if (isWeb && webSnap != null)
            {
                if (isInstalled && !string.IsNullOrEmpty(app.InstalledVersion)) verText = app.InstalledVersion;
                else if (!string.IsNullOrEmpty(webSnap.SourceVersion)) verText = webSnap.SourceVersion;
                else verText = "待加载";
            }
            else
            {
                verText = isInstalled
                    ? app.InstalledVersion
                    : (string.IsNullOrEmpty(app.LatestVersion) ? "待检查" : app.LatestVersion);
            }
            titleWrap.Children.Add(CreatePillBadge(verText, _palette.InputBg, _palette.TextMuted));

            if (isWeb && webSnap != null)
            {
                foreach (BrowserExtensionStatus browser in webSnap.Browsers)
                {
                    if (!browser.BrowserInstalled)
                    {
                        titleWrap.Children.Add(CreatePillBadge(browser.BrowserName + " 未安装", _palette.InputBg, _palette.TextMuted));
                    }
                    else if (browser.ExtensionEnabled)
                    {
                        titleWrap.Children.Add(CreatePillBadge(browser.BrowserName + " 已加载", _palette.UpdateGreenSoft, _palette.UpdateGreen));
                    }
                    else if (browser.ExtensionPresent)
                    {
                        titleWrap.Children.Add(CreatePillBadge(browser.BrowserName + " 已停用", _palette.DangerSoft, _palette.DangerRed));
                    }
                    else
                    {
                        titleWrap.Children.Add(CreatePillBadge(browser.BrowserName + " 未加载", _palette.InputBg, _palette.TextMuted));
                    }
                }
            }
            else if (isRunning)
            {
                titleWrap.Children.Add(CreatePillBadge("● 运行中", _palette.UpdateGreenSoft, _palette.UpdateGreen));
            }
            else if (app.Official && !isInstalledView)
            {
                titleWrap.Children.Add(CreatePillBadge(app.Category, _palette.PrimarySoftBg, _palette.PrimaryAccent));
            }

            midCol.Children.Add(titleWrap);

            TextBlock descTxt = new TextBlock();
            descTxt.Text = app.Tagline;
            descTxt.FontSize = 11.8;
            descTxt.Foreground = _palette.TextSecondary;
            descTxt.TextWrapping = TextWrapping.Wrap;
            descTxt.Margin = new Thickness(0, 4, 6, 0);
            midCol.Children.Add(descTxt);

            // Meta line: Repo + Subscription Policy + Size
            TextBlock metaTxt = new TextBlock();
            string policyStr = app.Subscribed
                ? (app.GetPolicy() == SubscriptionPolicy.AutoUpdate ? "★ 已订阅(自动更新)" : "★ 已订阅(新版本提醒)")
                : "☆ 未订阅自动检查";
            if (isWeb)
            {
                string webState = "尚未加载到浏览器";
                if (webSnap != null && webSnap.AnyEnabled) webState = "已在浏览器中启用";
                else if (webSnap != null && webSnap.AnyPresent) webState = "已安装但未启用";
                metaTxt.Text = string.Format("浏览器扩展 · {0} · {1}", webState, policyStr);
            }
            else
            {
                string sizeStr = app.PackageSizeBytes > 0
                    ? string.Format(" · {0} KB", Math.Max(1, app.PackageSizeBytes / 1024))
                    : "";
                metaTxt.Text = string.Format("{0} · {1}{2}", app.Repo, policyStr, sizeStr);
            }
            metaTxt.FontSize = 11;
            metaTxt.Foreground = _palette.TextMuted;
            metaTxt.Margin = new Thickness(0, 4, 0, 0);
            midCol.Children.Add(metaTxt);

            Grid.SetColumn(midCol, 1);

            // Right Action Buttons
            StackPanel actionCol = new StackPanel();
            actionCol.Orientation = Orientation.Horizontal;
            actionCol.VerticalAlignment = VerticalAlignment.Center;

            if (taskProg != null)
            {
                Button busyBtn = CreateFlatButton(string.Format("{0}%", taskProg.Percent), 12, new Thickness(11, 5, 11, 5));
                busyBtn.IsEnabled = false;
                StyleButton(busyBtn, _palette.InputBg, _palette.TextMuted, _palette.BorderBrush);
                actionCol.Children.Add(busyBtn);
            }
            else if (hasUpdate)
            {
                string updateLabel = isWeb ? "⬆ 更新扩展" : ("⬆ 更新 " + app.LatestVersion);
                Button updBtn = CreateFlatButton(updateLabel, 12, new Thickness(10, 5, 10, 5));
                StyleButton(updBtn, _palette.UpdateGreen, Brushes.White, _palette.UpdateGreen);
                ManagedAppRecord captured = app;
                updBtn.Click += delegate { _controller.InstallOrUpdateAppAsync(captured, true); };
                actionCol.Children.Add(updBtn);
            }
            else if (isInstalled)
            {
                if (isWeb)
                {
                    Button openWebBtn = CreateFlatButton(webSnap != null && webSnap.AnyEnabled ? "打开管理页" : "打开安装页", 12, new Thickness(10, 5, 10, 5));
                    if (webSnap != null && webSnap.AnyEnabled)
                    {
                        StyleButton(openWebBtn, _palette.PrimaryAccent, Brushes.White, _palette.PrimaryAccent);
                    }
                    else
                    {
                        StyleButton(openWebBtn, _palette.UpdateGreenSoft, _palette.UpdateGreen, _palette.UpdateGreen);
                    }
                    ManagedAppRecord capturedWeb = app;
                    bool webEnabled = webSnap != null && webSnap.AnyEnabled;
                    openWebBtn.Click += delegate
                    {
                        if (webEnabled) _controller.LaunchApp(capturedWeb);
                        else _controller.InstallOrUpdateAppAsync(capturedWeb, true);
                    };
                    actionCol.Children.Add(openWebBtn);
                }
                else if (isInstalledView)
                {
                    Button runStopBtn = CreateFlatButton(isRunning ? "停止" : "▶ 启动", 12, new Thickness(11, 5, 11, 5));
                    if (isRunning)
                    {
                        StyleButton(runStopBtn, _palette.DangerSoft, _palette.DangerRed, _palette.DangerRed);
                    }
                    else
                    {
                        StyleButton(runStopBtn, _palette.PrimaryAccent, Brushes.White, _palette.PrimaryAccent);
                    }
                    ManagedAppRecord captured = app;
                    bool runningNow = isRunning;
                    runStopBtn.Click += delegate
                    {
                        if (runningNow) _controller.StopApp(captured);
                        else _controller.LaunchApp(captured);
                    };
                    actionCol.Children.Add(runStopBtn);
                }
                else
                {
                    Button openBtn = CreateFlatButton("✓ 已安装 · 启动", 11.5, new Thickness(10, 5, 10, 5));
                    StyleButton(openBtn, _palette.UpdateGreenSoft, _palette.UpdateGreen, _palette.UpdateGreen);
                    ManagedAppRecord captured = app;
                    openBtn.Click += delegate { _controller.LaunchApp(captured); };
                    actionCol.Children.Add(openBtn);
                }
            }
            else
            {
                Button instBtn = CreateFlatButton(isWeb ? "打开安装页" : "⬇ 订阅并安装", 12, new Thickness(10, 5, 10, 5));
                StyleButton(instBtn, _palette.PrimaryAccent, Brushes.White, _palette.PrimaryAccent);
                ManagedAppRecord captured = app;
                instBtn.Click += delegate
                {
                    captured.Subscribed = true;
                    _controller.InstallOrUpdateAppAsync(captured, true);
                };
                actionCol.Children.Add(instBtn);
            }

            // More '...' menu button
            Button moreBtn = CreateFlatButton("⋯", 13, new Thickness(7, 4, 7, 4));
            moreBtn.Margin = new Thickness(5, 0, 0, 0);
            StyleButton(moreBtn, _palette.InputBg, _palette.TextSecondary, _palette.BorderBrush);
            ManagedAppRecord menuApp = app;
            moreBtn.Click += delegate(object s, RoutedEventArgs e)
            {
                ShowAppContextMenu(moreBtn, menuApp);
            };
            actionCol.Children.Add(moreBtn);

            Grid.SetColumn(actionCol, 2);

            topRow.Children.Add(iconBox);
            topRow.Children.Add(midCol);
            topRow.Children.Add(actionCol);
            cardStack.Children.Add(topRow);

            // Progress Bar when installing/updating
            if (taskProg != null)
            {
                StackPanel progBox = new StackPanel();
                progBox.Margin = new Thickness(0, 8, 0, 0);

                ProgressBar pb = new ProgressBar();
                pb.Minimum = 0;
                pb.Maximum = 100;
                pb.Value = taskProg.Percent;
                pb.Height = 5;
                pb.Foreground = _palette.PrimaryAccent;
                pb.Background = _palette.InputBg;

                TextBlock pMsg = new TextBlock();
                pMsg.Text = taskProg.Message;
                pMsg.FontSize = 11;
                pMsg.Foreground = _palette.PrimaryAccent;
                pMsg.Margin = new Thickness(0, 3, 0, 0);

                progBox.Children.Add(pb);
                progBox.Children.Add(pMsg);
                cardStack.Children.Add(progBox);
            }

            card.Child = cardStack;
            return card;
        }

        private void ShowWebContextMenu(Button anchor, ManagedAppRecord app)
        {
            ContextMenu menu = new ContextMenu();
            WebExtensionSnapshot snap = BrowserExtensionService.Query(app, _controller.Storage);

            if (snap.FirstEnabled() != null)
            {
                AddMenuItem(menu, "打开管理页", delegate { _controller.LaunchApp(app); });
            }

            foreach (BrowserExtensionStatus browser in snap.Browsers)
            {
                if (!browser.ExtensionEnabled || string.IsNullOrEmpty(browser.ExtensionId)) continue;
                BrowserExtensionStatus captured = browser;
                AddMenuItem(menu, "用 " + browser.BrowserName + " 打开管理页", delegate
                {
                    try { BrowserExtensionService.OpenManager(captured); }
                    catch (Exception ex) { SetStatusBanner(ex.Message); }
                });
            }

            AddMenuItem(menu, "打开安装页", delegate
            {
                app.Subscribed = true;
                _controller.InstallOrUpdateAppAsync(app, true);
            });
            AddMenuItem(menu, "打开扩展文件目录", delegate
            {
                string dir = app.InstallDir;
                if (string.IsNullOrEmpty(dir) || !File.Exists(Path.Combine(dir, "manifest.json")))
                {
                    dir = BrowserExtensionService.ResolveSource(_controller.Storage, app, app.InstallDir);
                }
                if (!string.IsNullOrEmpty(dir)) ProcessManager.OpenFolderInExplorer(dir);
            });

            menu.Items.Add(new Separator());
            AddCheckMenuItem(menu, "订阅策略：新版本弹窗提醒", app.Subscribed && app.GetPolicy() == SubscriptionPolicy.NotifyOnly, delegate
            {
                app.Subscribed = true;
                app.Policy = (int)SubscriptionPolicy.NotifyOnly;
                _controller.SaveAndRefresh();
            });
            AddCheckMenuItem(menu, "订阅策略：后台静默自动更新", app.Subscribed && app.GetPolicy() == SubscriptionPolicy.AutoUpdate, delegate
            {
                app.Subscribed = true;
                app.Policy = (int)SubscriptionPolicy.AutoUpdate;
                _controller.SaveAndRefresh();
            });
            AddCheckMenuItem(menu, "取消自动更新订阅（仅手动）", !app.Subscribed || app.GetPolicy() == SubscriptionPolicy.Manual, delegate
            {
                app.Subscribed = false;
                app.Policy = (int)SubscriptionPolicy.Manual;
                _controller.SaveAndRefresh();
            });

            if (!string.IsNullOrWhiteSpace(app.Repo))
            {
                menu.Items.Add(new Separator());
                AddMenuItem(menu, "在浏览器查看 GitHub 仓库", delegate
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo("https://github.com/" + app.Repo) { UseShellExecute = true });
                    }
                    catch { }
                });
            }

            menu.Items.Add(new Separator());
            AddMenuItem(menu, "移除扩展副本（书签会保留）", delegate
            {
                MessageBoxResult r = MessageBox.Show(
                    this,
                    "将删除 DeskHub 准备的「" + app.Name + "」扩展副本。\n如果浏览器里还留着它，请再到扩展页点一次「移除」。\n书签本身不会被删除。",
                    "确认移除扩展",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (r == MessageBoxResult.Yes)
                {
                    _controller.UninstallApp(app);
                }
            });

            menu.PlacementTarget = anchor;
            menu.IsOpen = true;
        }

        private void ShowAppContextMenu(Button anchor, ManagedAppRecord app)
        {
            if (app != null && app.IsWebApp())
            {
                ShowWebContextMenu(anchor, app);
                return;
            }

            ContextMenu menu = new ContextMenu();
            bool isInstalled = _controller.Storage.IsAppInstalled(app);
            string exePath = _controller.Storage.GetInstalledExePath(app);
            bool isRunning = isInstalled && ProcessManager.IsAppRunning(exePath);

            if (isInstalled)
            {
                AddMenuItem(menu, isRunning ? "停止运行" : "立即启动程序", delegate
                {
                    if (isRunning) _controller.StopApp(app);
                    else _controller.LaunchApp(app);
                });
                AddMenuItem(menu, "重新下载并覆盖修复安装", delegate
                {
                    _controller.InstallOrUpdateAppAsync(app, false);
                });
                menu.Items.Add(new Separator());
            }

            // 订阅策略选项
            AddCheckMenuItem(menu, "订阅策略：新版本弹窗提醒", app.Subscribed && app.GetPolicy() == SubscriptionPolicy.NotifyOnly, delegate
            {
                app.Subscribed = true;
                app.Policy = (int)SubscriptionPolicy.NotifyOnly;
                _controller.SaveAndRefresh();
            });
            AddCheckMenuItem(menu, "订阅策略：后台静默自动更新", app.Subscribed && app.GetPolicy() == SubscriptionPolicy.AutoUpdate, delegate
            {
                app.Subscribed = true;
                app.Policy = (int)SubscriptionPolicy.AutoUpdate;
                _controller.SaveAndRefresh();
            });
            AddCheckMenuItem(menu, "取消自动更新订阅（仅手动）", !app.Subscribed || app.GetPolicy() == SubscriptionPolicy.Manual, delegate
            {
                app.Subscribed = false;
                app.Policy = (int)SubscriptionPolicy.Manual;
                _controller.SaveAndRefresh();
            });

            menu.Items.Add(new Separator());

            if (isInstalled)
            {
                AddMenuItem(menu, "创建桌面快捷方式", delegate
                {
                    if (ShortcutHelper.CreateDesktopShortcut(app.Name, exePath, app.Tagline))
                        SetStatusBanner("已在桌面创建 " + app.Name + " 快捷方式");
                });
                AddMenuItem(menu, "创建开始菜单快捷方式", delegate
                {
                    if (ShortcutHelper.CreateStartMenuShortcut(app.Name, exePath, app.Tagline))
                        SetStatusBanner("已添加到开始菜单 DeskHub Apps 目录");
                });

                if (app.SupportsPortableFlag)
                {
                    string pFlag = Path.Combine(app.InstallDir, "portable.flag");
                    bool hasFlag = File.Exists(pFlag);
                    AddCheckMenuItem(menu, "启用子软件便携数据存储 (portable.flag)", hasFlag, delegate
                    {
                        try
                        {
                            if (hasFlag) File.Delete(pFlag);
                            else File.WriteAllText(pFlag, "");
                            app.EnableChildPortableFlag = !hasFlag;
                            _controller.SaveAndRefresh();
                        }
                        catch { }
                    });
                }

                AddMenuItem(menu, "打开安装文件夹", delegate
                {
                    ProcessManager.OpenFolderInExplorer(app.InstallDir);
                });
            }

            AddMenuItem(menu, "在浏览器查看 GitHub 仓库", delegate
            {
                try
                {
                    Process.Start(new ProcessStartInfo("https://github.com/" + app.Repo) { UseShellExecute = true });
                }
                catch { }
            });

            if (isInstalled)
            {
                menu.Items.Add(new Separator());
                AddMenuItem(menu, "卸载此软件（保留个人笔记/定时数据）", delegate
                {
                    MessageBoxResult r = MessageBox.Show(
                        this,
                        "确定卸载 " + app.Name + " 的程序文件吗？\n（你在 AppData 或 data 目录下的个人数据将被安全保留）",
                        "确认卸载",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);
                    if (r == MessageBoxResult.Yes)
                    {
                        _controller.UninstallApp(app);
                    }
                });
            }
            else if (!app.Official)
            {
                menu.Items.Add(new Separator());
                AddMenuItem(menu, "移除此自定义订阅源", delegate
                {
                    _controller.State.Apps.Remove(app);
                    _controller.SaveAndRefresh();
                });
            }

            menu.PlacementTarget = anchor;
            menu.IsOpen = true;
        }

        private void BuildUpdatesAndLogsTab()
        {
            // 1. 各软件最新 Release 说明卡片
            foreach (ManagedAppRecord app in _controller.State.Apps)
            {
                if (string.IsNullOrEmpty(app.LatestVersion)) continue;

                Border noteCard = CreateCardContainer();
                StackPanel sp = new StackPanel();

                TextBlock hdr = new TextBlock();
                hdr.Text = string.Format("{0}  {1}  {2}",
                    app.IconSymbol,
                    app.Name,
                    app.LatestVersion);
                hdr.FontSize = 13.5;
                hdr.FontWeight = FontWeights.Bold;
                hdr.Foreground = _palette.TextPrimary;
                sp.Children.Add(hdr);

                if (!string.IsNullOrEmpty(app.LatestPublishedAt))
                {
                    TextBlock pub = new TextBlock();
                    pub.Text = "发布时间: " + app.LatestPublishedAt + " · SHA256SUMS 校验支持";
                    pub.FontSize = 11;
                    pub.Foreground = _palette.TextMuted;
                    pub.Margin = new Thickness(0, 2, 0, 5);
                    sp.Children.Add(pub);
                }

                TextBlock body = new TextBlock();
                body.Text = string.IsNullOrWhiteSpace(app.LatestNotes)
                    ? "该版本暂无详细文字更新日志。"
                    : app.LatestNotes.Trim();
                body.FontSize = 12;
                body.Foreground = _palette.TextSecondary;
                body.TextWrapping = TextWrapping.Wrap;
                sp.Children.Add(body);

                noteCard.Child = sp;
                _contentList.Children.Add(noteCard);
            }

            // 2. 操作与安全校验日志列表
            Border logCard = CreateCardContainer();
            StackPanel logPanel = new StackPanel();

            TextBlock logTitle = new TextBlock();
            logTitle.Text = "最近安装、热更新与 SHA256 校验记录";
            logTitle.FontSize = 13;
            logTitle.FontWeight = FontWeights.Bold;
            logTitle.Foreground = _palette.TextPrimary;
            logTitle.Margin = new Thickness(0, 0, 0, 8);
            logPanel.Children.Add(logTitle);

            if (_controller.State.Logs == null || _controller.State.Logs.Count == 0)
            {
                TextBlock none = new TextBlock();
                none.Text = "暂无活动记录";
                none.FontSize = 12;
                none.Foreground = _palette.TextMuted;
                logPanel.Children.Add(none);
            }
            else
            {
                int shown = Math.Min(25, _controller.State.Logs.Count);
                for (int i = 0; i < shown; i++)
                {
                    ActivityLogItem item = _controller.State.Logs[i];
                    TextBlock line = new TextBlock();
                    line.Text = string.Format("[{0}] {1}: {2}", item.TimeText, item.AppName, item.Summary);
                    line.FontSize = 11.5;
                    line.Foreground = item.IsError ? _palette.DangerRed : _palette.TextSecondary;
                    line.TextWrapping = TextWrapping.Wrap;
                    line.Margin = new Thickness(0, 0, 0, 4);
                    logPanel.Children.Add(line);
                }
            }

            logCard.Child = logPanel;
            _contentList.Children.Add(logCard);
        }

        private void BuildSettingsTab()
        {
            Border generalCard = CreateCardContainer();
            StackPanel sp = new StackPanel();

            AddSectionHeader(sp, "外观与常驻策略");

            // 主题切换
            StackPanel themeRow = new StackPanel();
            themeRow.Orientation = Orientation.Horizontal;
            themeRow.Margin = new Thickness(0, 4, 0, 10);

            Button darkBtn = CreateFlatButton("🌙 极夜深空", 12, new Thickness(12, 5, 12, 5));
            darkBtn.Margin = new Thickness(0, 0, 8, 0);
            StyleButton(
                darkBtn,
                _palette.IsDark ? _palette.PrimaryAccent : _palette.InputBg,
                _palette.IsDark ? Brushes.White : _palette.TextSecondary,
                _palette.IsDark ? _palette.PrimaryAccent : _palette.BorderBrush);
            darkBtn.Click += delegate { _controller.SetTheme("Dark"); };

            Button lightBtn = CreateFlatButton("☀ 清爽浅白", 12, new Thickness(12, 5, 12, 5));
            StyleButton(
                lightBtn,
                !_palette.IsDark ? _palette.PrimaryAccent : _palette.InputBg,
                !_palette.IsDark ? Brushes.White : _palette.TextSecondary,
                !_palette.IsDark ? _palette.PrimaryAccent : _palette.BorderBrush);
            lightBtn.Click += delegate { _controller.SetTheme("Light"); };

            themeRow.Children.Add(darkBtn);
            themeRow.Children.Add(lightBtn);
            sp.Children.Add(themeRow);

            // 轮询间隔
            TextBlock pollLabel = CreateFieldLabel("后台订阅更新检查频率：");
            sp.Children.Add(pollLabel);

            ComboBox pollCombo = new ComboBox();
            pollCombo.Height = 29;
            pollCombo.Margin = new Thickness(0, 0, 0, 10);
            int[] mins = new int[] { 30, 120, 360, 0 };
            pollCombo.Items.Add("每 30 分钟自动检查");
            pollCombo.Items.Add("每 2 小时自动检查（推荐）");
            pollCombo.Items.Add("每 6 小时自动检查");
            pollCombo.Items.Add("关闭定时轮询（仅手动检查）");

            int selIdx = 1;
            for (int i = 0; i < mins.Length; i++)
            {
                if (_controller.State.CheckIntervalMinutes == mins[i]) selIdx = i;
            }
            pollCombo.SelectedIndex = selIdx;
            pollCombo.SelectionChanged += delegate
            {
                if (pollCombo.SelectedIndex >= 0 && pollCombo.SelectedIndex < mins.Length)
                {
                    _controller.UpdateCheckInterval(mins[pollCombo.SelectedIndex]);
                }
            };
            sp.Children.Add(pollCombo);

            CheckBox startupCheck = new CheckBox();
            startupCheck.Content = "开机自动静默启动 DeskHub 到右下角系统托盘";
            startupCheck.IsChecked = _controller.State.LaunchAtStartup;
            startupCheck.Foreground = _palette.TextSecondary;
            startupCheck.FontSize = 12.5;
            startupCheck.Margin = new Thickness(0, 2, 0, 8);
            startupCheck.Click += delegate
            {
                _controller.SetLaunchAtStartup(startupCheck.IsChecked == true);
            };
            sp.Children.Add(startupCheck);

            CheckBox portableCheck = new CheckBox();
            portableCheck.Content = "启用纯便携模式（在 DeskHub.exe 同级创建 portable.flag 随 U 盘携带）";
            portableCheck.IsChecked = _controller.Storage.IsPortableMode;
            portableCheck.Foreground = _palette.TextSecondary;
            portableCheck.FontSize = 12.5;
            portableCheck.Margin = new Thickness(0, 0, 0, 6);
            portableCheck.Click += delegate
            {
                _controller.TogglePortableMode(portableCheck.IsChecked == true);
            };
            sp.Children.Add(portableCheck);

            generalCard.Child = sp;
            _contentList.Children.Add(generalCard);

            // 2. 生态源与网络加速配置卡片
            Border netCard = CreateCardContainer();
            StackPanel netPanel = new StackPanel();
            AddSectionHeader(netPanel, "生态订阅源与下载网络配置");

            CheckBox localSourceCheck = new CheckBox();
            localSourceCheck.Content = "优先使用本地源（开发模式：直接读取本地 catalog.json 与本地编译产物/扩展目录，不走 GitHub）";
            localSourceCheck.IsChecked = _controller.State.PreferLocalSource;
            localSourceCheck.Foreground = _palette.TextSecondary;
            localSourceCheck.FontSize = 12.5;
            localSourceCheck.Margin = new Thickness(0, 0, 0, 10);
            localSourceCheck.Click += delegate
            {
                _controller.State.PreferLocalSource = localSourceCheck.IsChecked == true;
                _controller.SaveAndRefresh();
                SetStatusBanner(_controller.State.PreferLocalSource
                    ? "已开启「优先本地源」模式：检查更新与安装将直接读取本地目录"
                    : "已切换回 GitHub Releases 远程源模式");
            };
            netPanel.Children.Add(localSourceCheck);

            netPanel.Children.Add(CreateFieldLabel("生态清单 JSON 地址（支持 HTTP URL 或本地文件路径，如 C:\\...\\catalog.json）："));
            TextBox catalogBox = CreateThemedTextBox(_controller.State.CatalogUrl);
            netPanel.Children.Add(catalogBox);

            netPanel.Children.Add(CreateFieldLabel("GitHub 下载镜像加速前缀（可选，如 https://ghfast.top/ ，留空直连）："));
            TextBox mirrorBox = CreateThemedTextBox(_controller.State.MirrorPrefix);
            netPanel.Children.Add(mirrorBox);

            netPanel.Children.Add(CreateFieldLabel("GitHub Personal Token（可选，避免频繁刷新的 60次/小时 API 限流）："));
            TextBox tokenBox = CreateThemedTextBox(_controller.State.GitHubToken);
            netPanel.Children.Add(tokenBox);

            WrapPanel saveRow = new WrapPanel();
            saveRow.Margin = new Thickness(0, 6, 0, 0);

            Button saveBtn = CreateFlatButton("保存源配置", 12, new Thickness(12, 5, 12, 5));
            StyleButton(saveBtn, _palette.PrimaryAccent, Brushes.White, _palette.PrimaryAccent);
            saveBtn.Margin = new Thickness(0, 0, 8, 6);
            saveBtn.Click += delegate
            {
                _controller.State.CatalogUrl = (catalogBox.Text ?? "").Trim();
                _controller.State.MirrorPrefix = (mirrorBox.Text ?? "").Trim();
                _controller.State.GitHubToken = (tokenBox.Text ?? "").Trim();
                _controller.State.PreferLocalSource = localSourceCheck.IsChecked == true;
                _controller.SaveAndRefresh();
                SetStatusBanner("已保存生态订阅源与镜像加速设置");
            };

            Button useLocalCatBtn = CreateFlatButton("一键指向本地 catalog.json", 12, new Thickness(12, 5, 12, 5));
            StyleButton(useLocalCatBtn, _palette.InputBg, _palette.PrimaryAccent, _palette.PrimaryAccent);
            useLocalCatBtn.Margin = new Thickness(0, 0, 8, 6);
            useLocalCatBtn.Click += delegate
            {
                string localCat = Path.Combine(_controller.Storage.AppBaseDir, "catalog.json");
                string parentDir = Path.GetDirectoryName(_controller.Storage.AppBaseDir);
                if (!string.IsNullOrEmpty(parentDir) && File.Exists(Path.Combine(parentDir, "catalog.json")))
                {
                    localCat = Path.Combine(parentDir, "catalog.json");
                }
                catalogBox.Text = localCat;
                localSourceCheck.IsChecked = true;
                _controller.State.CatalogUrl = localCat;
                _controller.State.PreferLocalSource = true;
                _controller.SaveAndRefresh();
                SetStatusBanner("已切换为本地源: " + localCat);
            };

            Button openDirBtn = CreateFlatButton("打开软件安装总目录", 12, new Thickness(12, 5, 12, 5));
            StyleButton(openDirBtn, _palette.InputBg, _palette.TextSecondary, _palette.BorderBrush);
            openDirBtn.Margin = new Thickness(0, 0, 8, 6);
            openDirBtn.Click += delegate
            {
                ProcessManager.OpenFolderInExplorer(_controller.Storage.AppsRootDir);
            };

            Button quitBtn = CreateFlatButton("彻底退出 DeskHub", 12, new Thickness(12, 5, 12, 5));
            StyleButton(quitBtn, _palette.DangerSoft, _palette.DangerRed, _palette.DangerRed);
            quitBtn.Margin = new Thickness(0, 0, 0, 6);
            quitBtn.Click += delegate { _controller.ExitApplication(); };

            saveRow.Children.Add(saveBtn);
            saveRow.Children.Add(useLocalCatBtn);
            saveRow.Children.Add(openDirBtn);
            saveRow.Children.Add(quitBtn);
            netPanel.Children.Add(saveRow);

            netCard.Child = netPanel;
            _contentList.Children.Add(netCard);
        }

        private void OnAddSubscriptionClick(object sender, RoutedEventArgs e)
        {
            AddRepoDialog dlg = new AddRepoDialog(_palette);
            dlg.Owner = this;
            if (dlg.ShowDialog() == true)
            {
                _controller.SubscribeCustomRepoAsync(dlg.RepoInputText, dlg.SelectedPolicy, dlg.InstallImmediately);
            }
        }

        private bool MatchesSearch(ManagedAppRecord app)
        {
            if (string.IsNullOrEmpty(_searchKeyword)) return true;
            string kw = _searchKeyword.ToLowerInvariant();
            return (app.Name != null && app.Name.ToLowerInvariant().Contains(kw)) ||
                   (app.Tagline != null && app.Tagline.ToLowerInvariant().Contains(kw)) ||
                   (app.Category != null && app.Category.ToLowerInvariant().Contains(kw)) ||
                   (app.Repo != null && app.Repo.ToLowerInvariant().Contains(kw));
        }

        private Border CreateCardContainer()
        {
            Border b = new Border();
            b.Background = _palette.CardBg;
            b.BorderBrush = _palette.BorderBrush;
            b.BorderThickness = new Thickness(1);
            b.CornerRadius = new CornerRadius(10);
            b.Padding = new Thickness(13, 12, 13, 12);
            b.Margin = new Thickness(0, 0, 0, 10);
            return b;
        }

        private static Border CreatePillBadge(string text, Brush bg, Brush fg)
        {
            Border b = new Border();
            b.Background = bg;
            b.CornerRadius = new CornerRadius(5);
            b.Padding = new Thickness(6, 1.5, 6, 1.5);
            b.Margin = new Thickness(0, 0, 5, 0);
            b.VerticalAlignment = VerticalAlignment.Center;

            TextBlock t = new TextBlock();
            t.Text = text;
            t.FontSize = 10.5;
            t.FontWeight = FontWeights.SemiBold;
            t.Foreground = fg;
            b.Child = t;
            return b;
        }

        private static Button CreateFlatButton(string text, double fontSize, Thickness padding)
        {
            Button btn = new Button();
            btn.Content = text;
            btn.FontSize = fontSize;
            btn.Padding = padding;
            btn.BorderThickness = new Thickness(1);
            btn.Cursor = Cursors.Hand;
            return btn;
        }

        private static void StyleButton(Button btn, Brush bg, Brush fg, Brush border)
        {
            if (btn == null) return;
            btn.Background = bg;
            btn.Foreground = fg;
            btn.BorderBrush = border;
        }

        private void AddSectionHeader(StackPanel parent, string text)
        {
            TextBlock tb = new TextBlock();
            tb.Text = text;
            tb.FontSize = 13;
            tb.FontWeight = FontWeights.Bold;
            tb.Foreground = _palette.TextPrimary;
            tb.Margin = new Thickness(0, 0, 0, 6);
            parent.Children.Add(tb);
        }

        private TextBlock CreateFieldLabel(string text)
        {
            TextBlock tb = new TextBlock();
            tb.Text = text;
            tb.FontSize = 11.8;
            tb.Foreground = _palette.TextMuted;
            tb.Margin = new Thickness(0, 2, 0, 4);
            return tb;
        }

        private TextBox CreateThemedTextBox(string initialValue)
        {
            TextBox tb = new TextBox();
            tb.Height = 29;
            tb.Padding = new Thickness(8, 4, 8, 4);
            tb.FontSize = 12;
            tb.Text = initialValue ?? "";
            tb.Background = _palette.InputBg;
            tb.Foreground = _palette.TextPrimary;
            tb.BorderBrush = _palette.BorderBrush;
            tb.CaretBrush = _palette.TextPrimary;
            tb.Margin = new Thickness(0, 0, 0, 8);
            return tb;
        }

        private static void AddMenuItem(ContextMenu menu, string header, Action onClick)
        {
            MenuItem mi = new MenuItem();
            mi.Header = header;
            mi.Click += delegate { onClick(); };
            menu.Items.Add(mi);
        }

        private static void AddCheckMenuItem(ContextMenu menu, string header, bool isChecked, Action onClick)
        {
            MenuItem mi = new MenuItem();
            mi.Header = header;
            mi.IsCheckable = false;
            mi.IsChecked = isChecked;
            if (isChecked) mi.Header = "✓ " + header;
            mi.Click += delegate { onClick(); };
            menu.Items.Add(mi);
        }
    }
}

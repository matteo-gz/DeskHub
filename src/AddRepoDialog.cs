using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DeskHub
{
    public sealed class AddRepoDialog : Window
    {
        public string RepoInputText { get; private set; }
        public SubscriptionPolicy SelectedPolicy { get; private set; }
        public bool InstallImmediately { get; private set; }

        private readonly TextBox _repoBox;
        private readonly ComboBox _policyCombo;
        private readonly CheckBox _installNowCheck;

        public AddRepoDialog(ThemePalette palette)
        {
            RepoInputText = "";
            SelectedPolicy = SubscriptionPolicy.NotifyOnly;
            InstallImmediately = true;

            Title = "订阅 GitHub 软件仓库";
            Width = 390;
            Height = 265;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;

            Border outer = new Border();
            outer.CornerRadius = new CornerRadius(12);
            outer.Background = palette.CardBg;
            outer.BorderBrush = palette.BorderBrush;
            outer.BorderThickness = new Thickness(1.2);
            outer.Margin = new Thickness(8);

            StackPanel root = new StackPanel();
            root.Margin = new Thickness(18, 16, 18, 16);

            Grid header = new Grid();
            header.Background = Brushes.Transparent;
            header.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                if (e.ButtonState == MouseButtonState.Pressed) DragMove();
            };

            TextBlock titleText = new TextBlock();
            titleText.Text = "+ 订阅 GitHub 软件仓库";
            titleText.FontSize = 15;
            titleText.FontWeight = FontWeights.Bold;
            titleText.Foreground = palette.TextPrimary;
            header.Children.Add(titleText);
            root.Children.Add(header);

            TextBlock hint = new TextBlock();
            hint.Text = "输入 owner/repo 或粘贴 GitHub 链接（需含 Release 安装包）：";
            hint.FontSize = 12;
            hint.Foreground = palette.TextMuted;
            hint.Margin = new Thickness(0, 10, 0, 6);
            root.Children.Add(hint);

            _repoBox = new TextBox();
            _repoBox.Height = 32;
            _repoBox.Padding = new Thickness(8, 5, 8, 5);
            _repoBox.FontSize = 13;
            _repoBox.Background = palette.InputBg;
            _repoBox.Foreground = palette.TextPrimary;
            _repoBox.BorderBrush = palette.BorderBrush;
            _repoBox.CaretBrush = palette.TextPrimary;
            _repoBox.Text = "matteo-gz/";
            _repoBox.SelectionStart = _repoBox.Text.Length;
            root.Children.Add(_repoBox);

            Grid policyRow = new Grid();
            policyRow.Margin = new Thickness(0, 12, 0, 8);
            policyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            policyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TextBlock policyLbl = new TextBlock();
            policyLbl.Text = "更新策略：";
            policyLbl.VerticalAlignment = VerticalAlignment.Center;
            policyLbl.Foreground = palette.TextSecondary;
            policyLbl.FontSize = 12.5;
            policyLbl.Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(policyLbl, 0);

            _policyCombo = new ComboBox();
            _policyCombo.Height = 28;
            _policyCombo.FontSize = 12.5;
            _policyCombo.Items.Add("订阅 · 发现新版本时弹窗提醒");
            _policyCombo.Items.Add("订阅 · 后台自动静默下载并热更新");
            _policyCombo.SelectedIndex = 0;
            Grid.SetColumn(_policyCombo, 1);

            policyRow.Children.Add(policyLbl);
            policyRow.Children.Add(_policyCombo);
            root.Children.Add(policyRow);

            _installNowCheck = new CheckBox();
            _installNowCheck.Content = "添加成功后立即下载并安装最新版";
            _installNowCheck.IsChecked = true;
            _installNowCheck.Foreground = palette.TextSecondary;
            _installNowCheck.FontSize = 12.5;
            _installNowCheck.Margin = new Thickness(0, 2, 0, 14);
            root.Children.Add(_installNowCheck);

            StackPanel btnRow = new StackPanel();
            btnRow.Orientation = Orientation.Horizontal;
            btnRow.HorizontalAlignment = HorizontalAlignment.Right;

            Button cancelBtn = CreateDialogButton("取消", palette.InputBg, palette.TextSecondary, palette.BorderBrush);
            cancelBtn.Margin = new Thickness(0, 0, 8, 0);
            cancelBtn.Click += delegate { DialogResult = false; Close(); };

            Button okBtn = CreateDialogButton("确认订阅", palette.PrimaryAccent, Brushes.White, palette.PrimaryAccent);
            okBtn.Click += OnConfirmClick;

            btnRow.Children.Add(cancelBtn);
            btnRow.Children.Add(okBtn);
            root.Children.Add(btnRow);

            outer.Child = root;
            Content = outer;

            Loaded += delegate { _repoBox.Focus(); };
        }

        private void OnConfirmClick(object sender, RoutedEventArgs e)
        {
            string slug = GitHubCatalogService.NormalizeRepoSlug(_repoBox.Text);
            if (string.IsNullOrEmpty(slug))
            {
                MessageBox.Show(this, "请输入形如 owner/repo 的有效 GitHub 仓库地址。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            RepoInputText = slug;
            SelectedPolicy = _policyCombo.SelectedIndex == 1
                ? SubscriptionPolicy.AutoUpdate
                : SubscriptionPolicy.NotifyOnly;
            InstallImmediately = _installNowCheck.IsChecked == true;
            DialogResult = true;
            Close();
        }

        private static Button CreateDialogButton(string text, Brush bg, Brush fg, Brush border)
        {
            Button btn = new Button();
            btn.Content = text;
            btn.Padding = new Thickness(14, 5, 14, 5);
            btn.FontSize = 12.5;
            btn.Cursor = Cursors.Hand;
            btn.Background = bg;
            btn.Foreground = fg;
            btn.BorderBrush = border;
            btn.BorderThickness = new Thickness(1);
            return btn;
        }
    }
}

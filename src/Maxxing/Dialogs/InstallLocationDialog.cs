using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Maxxing.Models;
using Maxxing.Services;

namespace Maxxing.Dialogs;

/// <summary>用户在「选择安装位置」弹窗里确认后的方案。</summary>
public sealed record InstallLocationPlan(string Directory, bool Interactive, string InstallerType);

/// <summary>
/// 软件推荐「一键安装」前弹出的安装位置选择窗口。
/// 默认优先选中非系统盘；显示每块盘的剩余空间与占用条；支持自定义目录与浏览文件夹；
/// 允许在「静默按所选目录安装」和「打开官方安装向导亲手确认路径」之间切换。
/// </summary>
public sealed class InstallLocationDialog : Window
{
    public InstallLocationPlan? Result { get; private set; }

    private readonly RecommendedApp _app;
    private readonly List<DriveCard> _drives = new();
    private string _selectedDriveRoot = "";
    private bool _syncingPath;

    private TextBox _txtPath = null!;
    private TextBlock _txtPathHint = null!;
    private TextBlock _txtError = null!;
    private TextBlock _txtPathSummary = null!;

    private Border _cardSilent = null!;
    private Border _dotSilent = null!;
    private Border _cardWizard = null!;
    private Border _dotWizard = null!;
    private bool _silentSelected = true;
    private bool _userTouchedMode;

    private Border _compatBox = null!;
    private TextBlock _txtCompatTitle = null!;
    private TextBlock _txtCompatBody = null!;
    private string _installerType = "";
    private bool _closed;

    private sealed class DriveCard
    {
        public string Root = "";
        public string Label = "";
        public double TotalGb;
        public double FreeGb;
        public bool IsSystem;
        public Border Card = null!;
        public Border Ring = null!;
        public TextBlock TxtSpace = null!;
        public Border BarFill = null!;
        public TextBlock TxtTag = null!;
        public Border TagBg = null!;
    }

    public InstallLocationDialog(RecommendedApp app, string? lastDir)
    {
        _app = app;
        Title = $"选择安装位置 - {app.Name}";
        Width = 660;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI Variable Text, Segoe UI");
        Foreground = new SolidColorBrush(Color.FromRgb(0x17, 0x21, 0x3A));

        BuildContent(lastDir);

        Loaded += (_, _) =>
        {
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
            _ = ProbeInstallerTypeAsync();
        };
        Closed += (_, _) => _closed = true;
        Motion.AttachCloseFade(this);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Result = null;
                Close();
            }
        };
    }

    public static InstallLocationPlan? ShowModal(Window? owner, RecommendedApp app, string? lastDir)
    {
        var dlg = new InstallLocationDialog(app, lastDir);
        if (owner != null) dlg.Owner = owner;
        dlg.ShowDialog();
        return dlg.Result;
    }

    // ==================== 界面搭建 ====================

    private static Brush HexB(string hex) => UiTokens.Hex(hex);

    private void BuildContent(string? lastDir)
    {
        var outer = new Grid { Margin = new Thickness(24) };

        var shell = new Border
        {
            CornerRadius = UiTokens.RadiusXl,
            Background = HexB("#FCFDFF"),
            BorderBrush = HexB("#DCE5F4"),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 36, ShadowDepth = 10, Opacity = 0.20, Color = Color.FromRgb(0x1B, 0x27, 0x4F) },
        };
        outer.Children.Add(shell);

        var mainGrid = new Grid();
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // ---- 顶部标题栏 ----
        var header = new Grid { Margin = new Thickness(26, 18, 20, 8) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconTile = new Border
        {
            Width = 50, Height = 50, CornerRadius = UiTokens.RadiusMd,
            Background = HexB("#F3F6FD"), BorderBrush = HexB("#E4EBF7"), BorderThickness = new Thickness(1),
            Child = new Image { Source = PickIcons.Load(_app.Id) ?? IconService.GetIcon(_app.InstalledPath) ?? IconService.GetGenericAppIcon(), Width = 38, Height = 38, Stretch = Stretch.Uniform },
        };
        RenderOptions.SetBitmapScalingMode((Image)iconTile.Child, BitmapScalingMode.HighQuality);
        Grid.SetColumn(iconTile, 0);
        header.Children.Add(iconTile);

        var titleStack = new StackPanel { Margin = new Thickness(14, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock { Text = "选择安装位置", FontSize = UiTokens.Title, FontWeight = FontWeights.Bold, Foreground = HexB("#17213A") });
        string sub = string.IsNullOrWhiteSpace(_app.WingetId) ? _app.Name : $"{_app.Name}  ·  winget: {_app.WingetId}";
        titleStack.Children.Add(new TextBlock { Text = sub, FontSize = UiTokens.Caption, Foreground = HexB("#6F7E99"), Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(titleStack, 1);
        header.Children.Add(titleStack);

        var closeBtn = new Button
        {
            Content = "✕", FontSize = 14, FontWeight = FontWeights.SemiBold,
            Foreground = HexB("#6F7E99"), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Width = 34, Height = 34, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Top,
            Template = ButtonTemplate("#00000000", "#EEF3FB", "#DCE9FF", 10),
        };
        closeBtn.Click += (_, _) => { Result = null; Close(); };
        Grid.SetColumn(closeBtn, 2);
        header.Children.Add(closeBtn);
        mainGrid.Children.Add(header);

        // ---- 主体滚动区 ----
        var sv = new ScrollViewer { MaxHeight = Math.Max(420, Math.Min(612, SystemParameters.WorkArea.Height - 190)), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(0) };
        var body = new StackPanel { Margin = new Thickness(26, 2, 26, 4) };
        sv.Content = body;
        Grid.SetRow(sv, 1);
        mainGrid.Children.Add(sv);

        // 1. 磁盘选择
        var driveHead = new Grid();
        driveHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        driveHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        driveHead.Children.Add(SectionTitle("1. 选择安装在哪个盘"));
        driveHead.Children.Add(new TextBlock { Text = "默认优先非系统盘，点卡片即可切换", FontSize = UiTokens.Micro, Foreground = HexB("#7F8CA6"), VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(driveHead.Children[1], 1);
        body.Children.Add(driveHead);

        LoadDriveCards(out var drivePanel, lastDir);
        body.Children.Add(drivePanel);

        // 2. 完整目录
        body.Children.Add(SectionTitle("2. 具体安装文件夹", topMargin: 10));
        var pathRow = new Grid();
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _txtPath = new TextBox
        {
            Height = 40, FontSize = 13.5, Padding = new Thickness(11, 0, 11, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            BorderBrush = HexB("#C7D8FA"), BorderThickness = new Thickness(1),
            Background = Brushes.White, Foreground = HexB("#17213A"),
            Text = DefaultDirectoryForDrive(string.IsNullOrEmpty(_selectedDriveRoot) ? "C:\\" : _selectedDriveRoot, lastDir),
        };
        _txtPath.TextChanged += (_, _) =>
        {
            if (_syncingPath) return;
            SyncDriveHighlightFromPath();
            UpdatePathHint();
            _txtError.Visibility = Visibility.Collapsed;
        };
        Grid.SetColumn(_txtPath, 0);
        pathRow.Children.Add(_txtPath);

        var browseBtn = new Button
        {
            Content = "浏览…", FontSize = UiTokens.Caption, FontWeight = FontWeights.SemiBold,
            Foreground = HexB("#2F6BFF"), Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(10, 0, 0, 0),
            BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
            Template = ButtonTemplate("#EAF1FF", "#DCE9FF", "#C7D8FA", 10),
        };
        browseBtn.Click += (_, _) => BrowseFolder();
        Grid.SetColumn(browseBtn, 1);
        pathRow.Children.Add(browseBtn);
        body.Children.Add(pathRow);

        _txtPathHint = new TextBlock { FontSize = UiTokens.Micro, Foreground = HexB("#6F7E99"), Margin = new Thickness(2, 6, 0, 0) };
        body.Children.Add(_txtPathHint);

        _txtError = new TextBlock
        {
            FontSize = UiTokens.Caption, FontWeight = FontWeights.SemiBold, Foreground = HexB("#C93B48"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 6, 0, 0), Visibility = Visibility.Collapsed,
        };
        body.Children.Add(_txtError);

        // 3. 安装方式
        body.Children.Add(SectionTitle("3. 用哪种方式安装", topMargin: 10));
        _cardSilent = BuildModeCard(out _dotSilent, "按所选目录自动安装（静默）", "后台直接安装，并通过 winget 的 --location 参数把目录指定为上面的路径，不需要你一步步点下一步。", isFirst: true, onClick: () => SelectMode(true));
        body.Children.Add(_cardSilent);
        _cardWizard = BuildModeCard(out _dotWizard, "打开官方安装向导，亲手确认目录", "弹出安装程序自己的图形向导（同时尝试预填上面的目录），安装路径和勾选项全部由你最后把关。适合不支持静默改路径的软件包。", isFirst: false, onClick: () => SelectMode(false));
        body.Children.Add(_cardWizard);

        // 安装器类型检测提示
        _compatBox = new Border { CornerRadius = UiTokens.RadiusMd, Padding = new Thickness(12, 7, 12, 8), Margin = new Thickness(0, 8, 0, 0), Background = HexB("#F3F6FD"), BorderBrush = HexB("#DCE5F4"), BorderThickness = new Thickness(1) };
        var compatStack = new StackPanel();
        _txtCompatTitle = new TextBlock { Text = "正在检测安装包类型…", FontSize = UiTokens.Caption, FontWeight = FontWeights.SemiBold, Foreground = HexB("#33415E") };
        _txtCompatBody = new TextBlock { Text = "正在向 winget 查询安装器类型（Inno / NSIS / MSI 等）…", FontSize = UiTokens.Micro, Foreground = HexB("#6F7E99"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
        compatStack.Children.Add(_txtCompatTitle);
        compatStack.Children.Add(_txtCompatBody);
        _compatBox.Child = compatStack;
        body.Children.Add(_compatBox);

        // 风险提示（合并到这里，不再额外弹第二次窗）
        if (_app.HasRisk)
        {
            var riskBox = new Border
            {
                CornerRadius = UiTokens.RadiusMd, Padding = new Thickness(12, 9, 12, 10), Margin = new Thickness(0, 10, 0, 0),
                Background = HexB("#FFF7E8"), BorderBrush = HexB("#F3D9A4"), BorderThickness = new Thickness(1),
            };
            var rs = new StackPanel();
            rs.Children.Add(new TextBlock { Text = "⚠ " + _app.RiskBadgeText, FontSize = UiTokens.Caption, FontWeight = FontWeights.Bold, Foreground = HexB("#B45309") });
            if (!string.IsNullOrWhiteSpace(_app.RiskNote))
                rs.Children.Add(new TextBlock { Text = _app.RiskNote, FontSize = UiTokens.Micro, Foreground = HexB("#7A5208"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            rs.Children.Add(new TextBlock { Text = "点击「确认并开始安装」即表示你已了解上述风险。", FontSize = UiTokens.Micro, Foreground = HexB("#7A5208"), Margin = new Thickness(0, 4, 0, 0) });
            riskBox.Child = rs;
            body.Children.Add(riskBox);
        }

        // ---- 底部按钮 ----
        var footer = new Grid { Margin = new Thickness(26, 10, 26, 16) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _txtPathSummary = new TextBlock
        {
            FontSize = UiTokens.Micro, Foreground = HexB("#7F8CA6"), VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = _txtPath.Text,
        };
        footer.Children.Add(_txtPathSummary);

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancelBtn = new Button
        {
            Content = "取消", FontSize = UiTokens.Body, FontWeight = FontWeights.SemiBold,
            Foreground = HexB("#43526F"), Padding = new Thickness(22, 9, 22, 9),
            BorderThickness = new Thickness(0), Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 10, 0),
            Template = ButtonTemplate("#FFFFFF", "#F1F5FD", "#E4EAF6", 11, borderHex: "#DCE5F4"),
        };
        cancelBtn.Click += (_, _) => { Result = null; Close(); };
        btnRow.Children.Add(cancelBtn);

        var okBtn = new Button
        {
            Content = "确认并开始安装", FontSize = UiTokens.Body, FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White, Padding = new Thickness(22, 9, 22, 9),
            BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
            Template = ButtonTemplate("#2F6BFF", "#1E52D6", "#1A46BC", 11),
        };
        okBtn.Click += (_, _) => ConfirmInstall();
        btnRow.Children.Add(okBtn);
        Grid.SetColumn(btnRow, 1);
        footer.Children.Add(btnRow);
        Grid.SetRow(footer, 2);
        mainGrid.Children.Add(footer);

        shell.Child = mainGrid;
        outer.Background = Brushes.Transparent;
        Content = outer;
        shell.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        };

        SelectMode(InitialSilentMode(), userInitiated: false);
        UpdatePathHint();
    }

    private bool InitialSilentMode() => !(_installerType.Length > 0 && !InstallLocationPlanner.SuggestsSilentLocation(_installerType));

    private static TextBlock SectionTitle(string text, double topMargin = 0) => new()
    {
        Text = text, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = HexB("#243252"),
        Margin = new Thickness(2, topMargin, 0, 6),
    };

    private static ControlTemplate ButtonTemplate(string bg, string hover, string pressed, double radius, string? borderHex = null)
    {
        string borderSetter = borderHex != null ? $"BorderBrush=\"{borderHex}\" BorderThickness=\"1\"" : "";
        var xaml = $$"""
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
              <Border x:Name="bd" CornerRadius="{{radius}}" Background="{{bg}}" {{borderSetter}} Padding="{TemplateBinding Padding}">
                <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="bd" Property="Background" Value="{{hover}}"/></Trigger>
                <Trigger Property="IsPressed" Value="True"><Setter TargetName="bd" Property="Background" Value="{{pressed}}"/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
            """;
        return (ControlTemplate)XamlReader.Parse(xaml);
    }

    // ==================== 磁盘卡片 ====================

    private void LoadDriveCards(out WrapPanel panel, string? lastDir)
    {
        _initialLastDir = lastDir;
        panel = new WrapPanel { Margin = new Thickness(0, 0, -8, -8) };
        var infos = new List<DriveCard>();
        string sysRoot = "";
        try { sysRoot = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\"; } catch { sysRoot = "C:\\"; }

        foreach (var drv in DriveInfo.GetDrives().OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (drv.DriveType != DriveType.Fixed || !drv.IsReady) continue;
                double gb = 1024.0 * 1024 * 1024;
                string label;
                try { label = string.IsNullOrWhiteSpace(drv.VolumeLabel) ? "本地磁盘" : drv.VolumeLabel; } catch { label = "本地磁盘"; }
                infos.Add(new DriveCard
                {
                    Root = drv.Name.ToUpperInvariant(),
                    Label = label,
                    TotalGb = drv.TotalSize / gb,
                    FreeGb = drv.AvailableFreeSpace / gb,
                    IsSystem = string.Equals(drv.Name, sysRoot, StringComparison.OrdinalIgnoreCase),
                });
            }
            catch { }
        }

        foreach (var d in infos)
        {
            var ring = new Border
            {
                CornerRadius = new CornerRadius(13), Padding = new Thickness(2), Margin = new Thickness(0, 0, 8, 8),
            };
            var card = new Border
            {
                Width = 188, CornerRadius = UiTokens.RadiusMd, Padding = new Thickness(12, 10, 12, 11),
                Background = Brushes.White, BorderBrush = HexB("#DCE5F4"), BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand, Child = null,
            };
            d.Card = card;
            d.Ring = ring;

            var sp = new StackPanel();
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var letterBox = new Border
            {
                Background = HexB("#EEF3FB"), CornerRadius = new CornerRadius(7), Padding = new Thickness(7, 2, 7, 2),
                Child = new TextBlock { Text = d.Root.TrimEnd('\\'), FontSize = 15, FontWeight = FontWeights.Bold, Foreground = HexB("#2F6BFF") },
            };
            top.Children.Add(letterBox);
            var nameBox = new StackPanel { Margin = new Thickness(8, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
            nameBox.Children.Add(new TextBlock { Text = d.Label, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = HexB("#33415E"), TextTrimming = TextTrimming.CharacterEllipsis });
            top.Children.Add(nameBox);
            Grid.SetColumn(nameBox, 1);

            var tagBg = new Border
            {
                CornerRadius = UiTokens.RadiusPill, Padding = new Thickness(6, 2, 6, 2),
                Background = d.IsSystem ? HexB("#F1F5FD") : HexB("#E2F6EE"),
                Child = null, VerticalAlignment = VerticalAlignment.Center,
            };
            var tagTxt = new TextBlock
            {
                Text = d.IsSystem ? "系统盘" : "推荐",
                FontSize = 10, FontWeight = FontWeights.SemiBold,
                Foreground = d.IsSystem ? HexB("#6F7E99") : HexB("#0E8F63"),
            };
            tagBg.Child = tagTxt;
            d.TagBg = tagBg;
            d.TxtTag = tagTxt;
            top.Children.Add(tagBg);
            Grid.SetColumn(tagBg, 2);
            sp.Children.Add(top);

            d.TxtSpace = new TextBlock
            {
                Text = $"可用 {FormatGb(d.FreeGb)} GB / 共 {FormatGb(d.TotalGb)} GB",
                FontSize = UiTokens.Micro, Foreground = HexB("#5F6E8C"), Margin = new Thickness(0, 9, 0, 6),
            };
            sp.Children.Add(d.TxtSpace);

            var barBg = new Border { Height = 5, CornerRadius = new CornerRadius(3), Background = HexB("#EAEFF7"), ClipToBounds = true };
            var barGrid = new Grid { Width = 160 };
            var fill = new Border
            {
                Height = 5, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left,
                Width = Math.Max(4, 160 * (d.TotalGb > 0 ? d.FreeGb / d.TotalGb : 0)),
                Background = HexB(d.FreeGb < 15 ? "#D97706" : "#2F6BFF"),
            };
            d.BarFill = fill;
            barGrid.Children.Add(fill);
            barBg.Child = barGrid;
            sp.Children.Add(barBg);

            card.Child = sp;
            string root = d.Root;
            card.MouseLeftButtonUp += (_, _) => SelectDrive(root);
            ring.Child = card;
            panel.Children.Add(ring);
            _drives.Add(d);
        }

        // 默认盘符：优先上次选择的盘；否则第一个非系统盘；实在没有非系统盘才退回第一个盘。
        string initialRoot = PickInitialDriveRoot();
        _selectedDriveRoot = initialRoot;
        RefreshDriveVisuals();
    }

    private string? _initialLastDir;

    private string PickInitialDriveRoot()
    {
        if (!string.IsNullOrWhiteSpace(_initialLastDir) && _initialLastDir.Length >= 3 && _initialLastDir[1] == ':')
        {
            string r = (_initialLastDir.Substring(0, 2) + "\\").ToUpperInvariant();
            if (_drives.Any(d => string.Equals(d.Root, r, StringComparison.OrdinalIgnoreCase))) return r;
        }
        var nonSys = _drives.FirstOrDefault(d => !d.IsSystem);
        return nonSys?.Root ?? _drives.FirstOrDefault()?.Root ?? "C:\\";
    }

    private string DefaultDirectoryForDrive(string driveRoot, string? lastDir)
    {
        string folderName = SafeFolderName(_app.Name);
        if (!string.IsNullOrWhiteSpace(lastDir) && lastDir.Length >= 3)
        {
            try
            {
                string parent = Path.GetDirectoryName(lastDir.TrimEnd('\\')) ?? "";
                // 沿用上次选的父文件夹（例如上次选了 D:\Apps\7-Zip，这次默认 D:\Apps\新软件）
                if (!string.IsNullOrWhiteSpace(parent) && InstallLocationPlanner.TryValidateTargetDir(Path.Combine(parent, folderName), out var candidate, out _))
                    return candidate;
            }
            catch { }
        }
        return Path.Combine(driveRoot, "Apps", folderName);
    }

    private static string SafeFolderName(string name)
    {
        string s = (name ?? "App").Trim();
        foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '-');
        s = s.Trim(' ', '.');
        if (s.Length > 32) s = s.Substring(0, 32);
        return s.Length > 0 ? s : "App";
    }

    private static string FormatGb(double gb) => gb >= 100 ? Math.Round(gb).ToString("0") : gb.ToString("0.0");

    private void SelectDrive(string root, bool firstInit = false)
    {
        if (string.IsNullOrWhiteSpace(root)) return;
        _selectedDriveRoot = root;
        _syncingPath = true;
        if (firstInit)
        {
            _txtPath.Text = DefaultDirectoryForDrive(root, _initialLastDir);
        }
        else
        {
            string relativeTail = @"Apps\" + SafeFolderName(_app.Name);
            string cur = _txtPath.Text.Trim();
            if (cur.Length > 3 && cur[1] == ':')
            {
                string tail = cur.Substring(2).TrimStart('\\');
                if (tail.Length > 0) relativeTail = tail;
            }
            _txtPath.Text = Path.Combine(root, relativeTail);
        }
        _syncingPath = false;
        _txtError.Visibility = Visibility.Collapsed;
        RefreshDriveVisuals();
        UpdatePathHint();
    }

    private void SyncDriveHighlightFromPath()
    {
        string t = _txtPath.Text.Trim();
        if (t.Length >= 2 && t[1] == ':') _selectedDriveRoot = (t.Substring(0, 2) + "\\").ToUpperInvariant();
        RefreshDriveVisuals();
    }

    private void RefreshDriveVisuals()
    {
        foreach (var d in _drives)
        {
            bool sel = string.Equals(d.Root, _selectedDriveRoot, StringComparison.OrdinalIgnoreCase);
            d.Ring.Background = sel ? HexB("#2F6BFF") : Brushes.Transparent;
            d.Card.BorderBrush = sel ? HexB("#2F6BFF") : HexB("#DCE5F4");
            d.Card.Background = sel ? HexB("#F4F8FF") : Brushes.White;
            d.TagBg.Background = d.IsSystem
                ? (sel ? HexB("#FFF1D9") : HexB("#F1F5FD"))
                : HexB("#E2F6EE");
            d.TxtTag.Foreground = d.IsSystem
                ? (sel ? HexB("#B45309") : HexB("#6F7E99"))
                : HexB("#0E8F63");
        }
    }

    private void UpdatePathHint()
    {
        string t = _txtPath.Text.Trim();
        string driveTxt = (t.Length >= 2 && t[1] == ':') ? (t.Substring(0, 2).ToUpperInvariant() + " 盘") : "未识别盘符";
        var d = _drives.FirstOrDefault(x => string.Equals(x.Root, _selectedDriveRoot, StringComparison.OrdinalIgnoreCase));
        _txtPathHint.Text = d != null
            ? $"目标磁盘：{driveTxt} · 剩余可用 {FormatGb(d.FreeGb)} GB（安装器若支持自定义路径，主程序就会装在这里）"
            : $"目标磁盘：{driveTxt}";
        RefreshPathSummary();
    }

    private void RefreshPathSummary()
    {
        if (_txtPathSummary == null || _txtPath == null) return;
        string t = _txtPath.Text.Trim();
        bool hasNotice = _txtError != null && _txtError.Visibility == Visibility.Visible;
        _txtPathSummary.Text = hasNotice ? "未开始安装 · 请先查看上方提示" : ("安装到：" + t);
        _txtPathSummary.Foreground = HexB(hasNotice ? "#B45309" : "#7F8CA6");
        _txtPathSummary.ToolTip = t;
    }

    private void BrowseFolder()
    {
        try
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog
            {
                Title = $"选择 {_app.Name} 的安装文件夹",
                Multiselect = false,
            };
            if (Directory.Exists(_txtPath.Text)) dlg.InitialDirectory = _txtPath.Text;
            else
            {
                string dir = Path.GetDirectoryName(_txtPath.Text) ?? "";
                if (Directory.Exists(dir)) dlg.InitialDirectory = dir;
            }
            if (dlg.ShowDialog(this) == true)
            {
                // 用户选中的是一个父目录时，自动在其下追加软件名文件夹；若文件夹名本身就带软件名则不重复拼
                string chosen = dlg.FolderName.TrimEnd('\\');
                string leaf = Path.GetFileName(chosen);
                string appFolder = SafeFolderName(_app.Name);
                string finalPath = chosen;
                if (InstallLocationPlanner.TryValidateTargetDir(chosen, out _, out _) &&
                    !leaf.Contains(appFolder, StringComparison.OrdinalIgnoreCase) &&
                    !appFolder.Contains(leaf, StringComparison.OrdinalIgnoreCase))
                {
                    finalPath = Path.Combine(chosen, appFolder);
                }
                _txtPath.Text = finalPath;
                _txtError.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            _txtError.Text = "打开文件夹选择器失败：" + ex.Message;
            _txtError.Visibility = Visibility.Visible;
        }
    }

    // ==================== 安装方式选择 ====================

    private Border BuildModeCard(out Border dotInner, string title, string desc, bool isFirst, Action onClick)
    {
        var outer = new Border
        {
            CornerRadius = UiTokens.RadiusMd, Padding = new Thickness(12, 10, 12, 11),
            Margin = new Thickness(0, isFirst ? 0 : 8, 0, 0),
            Background = Brushes.White, BorderBrush = HexB("#DCE5F4"), BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
        };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var radioCircle = new Border
        {
            Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Margin = new Thickness(1, 2, 11, 0),
            VerticalAlignment = VerticalAlignment.Top, BorderBrush = HexB("#B9C7DF"), BorderThickness = new Thickness(1.5),
            Background = Brushes.White, Child = new Border(),
        };
        dotInner = new Border
        {
            Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = HexB("#2F6BFF"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
        };
        ((Border)radioCircle.Child).Child = dotInner;
        g.Children.Add(radioCircle);

        var textStack = new StackPanel();
        textStack.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = HexB("#17213A") });
        textStack.Children.Add(new TextBlock { Text = desc, FontSize = UiTokens.Micro, Foreground = HexB("#6F7E99"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), LineHeight = 18 });
        Grid.SetColumn(textStack, 1);
        g.Children.Add(textStack);

        outer.Child = g;
        outer.Tag = radioCircle;
        outer.MouseLeftButtonUp += (_, _) => onClick();
        return outer;
    }

    private void SelectMode(bool silent, bool userInitiated = true)
    {
        _silentSelected = silent;
        if (userInitiated) _userTouchedMode = true;

        _cardSilent.Background = silent ? HexB("#EEF4FF") : Brushes.White;
        _cardSilent.BorderBrush = silent ? HexB("#2F6BFF") : HexB("#DCE5F4");
        ((Border)_cardSilent.Tag!).BorderBrush = silent ? HexB("#2F6BFF") : HexB("#B9C7DF");
        _dotSilent.Visibility = silent ? Visibility.Visible : Visibility.Collapsed;

        _cardWizard.Background = !silent ? HexB("#EEF4FF") : Brushes.White;
        _cardWizard.BorderBrush = !silent ? HexB("#2F6BFF") : HexB("#DCE5F4");
        ((Border)_cardWizard.Tag!).BorderBrush = !silent ? HexB("#2F6BFF") : HexB("#B9C7DF");
        _dotWizard.Visibility = !silent ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyCompatCard(string title, string body, string bgHex, string borderHex, string titleHex)
    {
        _compatBox.Background = HexB(bgHex);
        _compatBox.BorderBrush = HexB(borderHex);
        _txtCompatTitle.Text = title;
        _txtCompatTitle.Foreground = HexB(titleHex);
        _txtCompatBody.Text = body;
    }

    private async Task ProbeInstallerTypeAsync()
    {
        string type = "";
        try
        {
            string id = _app.WingetId.Replace("\"", "");
            var psi = new ProcessStartInfo("winget", $"show --id \"{id}\" -e --source winget --accept-source-agreements --disable-interactivity")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            type = await Task.Run(() =>
            {
                try
                {
                    using var p = Process.Start(psi);
                    if (p == null) return "";
                    var stdoutTask = p.StandardOutput.ReadToEndAsync();
                    var stderrTask = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(22000))
                    {
                        try { p.Kill(entireProcessTree: true); } catch { }
                        return "";
                    }
                    Task.WaitAll(stdoutTask, stderrTask);
                    return InstallLocationPlanner.ParseInstallerType(stdoutTask.Result);
                }
                catch { return ""; }
            });
        }
        catch { }

        if (_closed) return;
        _installerType = type ?? "";

        string friendly = InstallLocationPlanner.FriendlyTypeName(_installerType);
        bool silentOk = InstallLocationPlanner.SuggestsSilentLocation(_installerType);
        string body = InstallLocationPlanner.CompatibilityTip(_installerType);
        if (silentOk)
            ApplyCompatCard($"安装包类型：{friendly} · 支持指定目录", body, "#E2F6EE", "#BFEAD6", "#0E8F63");
        else if (_installerType.Length > 0)
            ApplyCompatCard($"安装包类型：{friendly} · 建议用安装向导确认路径", body, "#FFF7E8", "#F3D9A4", "#B45309");
        else
            ApplyCompatCard("未自动查到安装包类型", body, "#FFF7E8", "#F3D9A4", "#B45309");

        if (!_userTouchedMode && _installerType.Length > 0)
            SelectMode(silentOk, userInitiated: false);
    }

    private void ConfirmInstall()
    {
        if (!InstallLocationPlanner.TryValidateTargetDir(_txtPath.Text, out string full, out string err))
        {
            _txtError.Text = err;
            _txtError.Foreground = HexB("#C93B48");
            _txtError.Visibility = Visibility.Visible;
            RefreshPathSummary();
            _txtPath.Focus();
            return;
        }
        if (_silentSelected && _installerType.Length > 0 && !InstallLocationPlanner.SuggestsSilentLocation(_installerType))
        {
            // 包类型明显不支持静默改目录时，不允许静默硬装去默认盘：自动切向导或二次确认
            SelectMode(false, userInitiated: true);
            _txtError.Text = "该安装包（" + InstallLocationPlanner.FriendlyTypeName(_installerType) + "）在静默模式下可能忽略目录参数、仍然装进默认盘。已帮你切到「打开官方安装向导」，点一下「确认并开始安装」即可打开官方界面，里面会显示/预填这个路径。";
            _txtError.Foreground = HexB("#B45309");
            _txtError.Visibility = Visibility.Visible;
            RefreshPathSummary();
            return;
        }

        RefreshPathSummary();
        Result = new InstallLocationPlan(full, !_silentSelected, _installerType);
        Close();
    }

    /// <summary>供 UI 测试在无人工点击时填好选择并触发确认逻辑（不会真的执行安装）。</summary>
    internal (bool ClosedWithPlan, InstallLocationPlan? Plan, string ErrorText, Visibility ErrorVisibility) TestConfirm(string customPath, bool silent)
    {
        _txtPath.Text = customPath;
        SelectMode(silent, userInitiated: true);
        ConfirmInstall();
        return (Result != null, Result, _txtError.Text, _txtError.Visibility);
    }
}

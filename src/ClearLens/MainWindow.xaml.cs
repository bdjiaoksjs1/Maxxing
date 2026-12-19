using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using ClearLens.Dialogs;
using ClearLens.Models;
using ClearLens.Services;
using ClearLens.Services.Battery;

namespace ClearLens;

public partial class MainWindow : Window
{
    private AppSettings _settings = new();
    private ScanOutcome? _outcome;
    private List<UpdateItem> _verifiedAll = new();
    private List<PortableItem> _portablesAll = new();
    private readonly ObservableCollection<TaskStepView> _updateSteps = new();
    private readonly ObservableCollection<TaskStepView> _releaseSteps = new();
    private readonly List<TaskStepView> _currentUpdateStepViews = new();
    private readonly List<TaskStepView> _currentReleaseStepViews = new();
    private readonly List<string> _currentReleaseStepNames = new();
    private readonly List<UpdateItem> _failedUpdateItems = new();
    private OccupancyDiagnosis? _releaseDiag;
    private ReleaseOutcome? _pendingReleaseOutcome;
    private bool _isScanning;
    private bool _isUpdating;
    private bool _isReleasing;
    private bool _syncingCheckAll;
    private bool _syncingGlass;
    private bool _loaded;
    private TrayIconService? _tray;
    private bool _allowExit;
    private bool _skipBoundsSave;
    private bool _trayTipShown;
    private readonly DispatcherTimer _batteryTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private PeripheralCapsuleWindow? _capsule;
    private AiQuotaCapsuleWindow? _quotaCapsule;
    private bool _usageBusy;
    private PeripheralSnapshot? _batterySnap;
    private bool _batteryUiReady;
    private bool _batteryBusy;
    private BatteryToastWindow? _batteryToast;
    private readonly Queue<BatteryAlert> _batteryAlertQueue = new();

    // 软件推荐
    private bool _picksUiReady;
    private List<RecommendedApp> _picksAll = new();
    private string _pickCategory = "全部推荐";

    // 桌面布局
    private readonly DispatcherTimer _layoutTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer _layoutRestoreDelay = new() { Interval = TimeSpan.FromMilliseconds(1600) };
    private bool _layoutUiReady;
    private bool _layoutBusy;
    private bool _layoutRestoring;
    private DateTime _lastDisplayChange = DateTime.MinValue;
    private List<DesktopLayout> _layouts = new();
    private DesktopLayout? _layoutBaseline;
    private DesktopReadResult? _layoutCurrent;
    private HwndSource? _hwndSource;

    // AI 额度
    private readonly DispatcherTimer _usageTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private bool _usageUiReady;
    private AiUsageSnapshot? _usageSnap;
    private TextBox? _txtDoubaoDate, _txtDoubaoTask, _txtDoubaoAmount;
    private string _doubaoDraftDate = DateTime.Today.ToString("yyyy-MM-dd");
    private string _doubaoDraftTask = "";
    private string _doubaoDraftAmount = "";

    // 使用时长
    private readonly DispatcherTimer _timeTick = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _timeRefresh = new() { Interval = TimeSpan.FromSeconds(10) };
    private DateTime _timeFrom, _timeTo;
    private bool _timeRangeReady;

    // 占用哨兵
    private readonly DispatcherTimer _guardTimer = new() { Interval = TimeSpan.FromSeconds(9) };
    private bool _guardBusy;
    private OccupancyToastWindow? _toast;

    #if DEV_EDITION
    /// <summary>开发版统一换成红色背景图标，方便与正常版区分（窗口、任务栏、托盘和页面内 Logo）。</summary>
    private void ApplyDevEditionIcon()
    {
        try
        {
            Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/app_dev.ico", UriKind.Absolute));
            var logo = new BitmapImage(new Uri("pack://application:,,,/Assets/app_dev.png", UriKind.Absolute));
            ImgBrandLogo.Source = logo;
            ImgAboutLogo.Source = logo;
            ImgScanLogo.Source = logo;
        }
        catch { }
    }
#endif

    public MainWindow()
    {
        InitializeComponent();
#if DEV_EDITION
        ApplyDevEditionIcon();
#endif
        UpdateStepList.ItemsSource = _updateSteps;
        ReleaseStepList.ItemsSource = _releaseSteps;
        _batteryTimer.Tick += (_, _) => RefreshBatteryData(silent: true);
        _layoutTimer.Tick += async (_, _) => await UpdateLayoutBaselineAsync();
        _layoutRestoreDelay.Tick += (_, _) => { _layoutRestoreDelay.Stop(); RestoreAfterDisplayChange(); };
        _usageTimer.Tick += (_, _) =>
        {
            if ((NavUsage?.IsChecked == true && !IsDoubaoFormFocused()) || (_settings?.AiQuotaCapsuleEnabled == true))
                RefreshUsageData(silent: true);
        };
        _timeTick.Tick += (_, _) =>
        {
            UsageTimeService.Enabled = _settings.UsageTrackingEnabled;
            UsageTimeService.IdleSeconds = _settings.UsageIdleSeconds;
            string app = UsageTimeService.Tick();
            UsageTimeService.SaveIfDue();
            if (NavTimeUse?.IsChecked == true)
            {
                TimeLiveText.Text = app.Length > 0 ? $"正在记录 · {app}" : (UsageTimeService.IsIdle ? "空闲，已暂停" : "已暂停");
                TimeLiveChip.Background = new SolidColorBrush(app.Length > 0 ? Color.FromRgb(230, 246, 239) : Color.FromRgb(238, 241, 246));
            }
        };
        _guardTimer.Tick += async (_, _) => await GuardTickAsync();
        _timeRefresh.Tick += (_, _) => { if (NavTimeUse?.IsChecked == true) RefreshTimeUsePage(); };
        _timeTick.Start();
        _timeRefresh.Start();
        Closed += (_, _) => UsageTimeService.SaveIfDue(force: true);
        Closed += MainWindow_Closed;
        if (System.Windows.Application.Current != null)
            System.Windows.Application.Current.SessionEnding += (_, _) => _allowExit = true;
        InitTray();
        // 屏幕较小时自动收缩到工作区内，避免窗口超出屏幕
        var wa = SystemParameters.WorkArea;
        if (Width > wa.Width - 16) Width = Math.Max(MinWidth, wa.Width - 16);
        if (Height > wa.Height - 16) Height = Math.Max(MinHeight, wa.Height - 16);
        // 恢复上次窗口位置；若副屏已拔掉或分辨率变了则校正回可见区域
        try
        {
            var boot = Storage.LoadSettings();
            if (Services.WindowBounds.TryResolve(boot.WindowLeft, boot.WindowTop, boot.WindowWidth, boot.WindowHeight,
                    MinWidth, MinHeight, SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                    SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight, out var saved))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = saved.Left;
                Top = saved.Top;
                Width = saved.Width;
                Height = saved.Height;
                if (boot.WindowMaximized) WindowState = WindowState.Maximized;
            }
        }
        catch { }
    }

    private void SaveWindowBounds()
    {
        try
        {
            // 从备份恢复后旧的内存设置不能覆盖刚恢复的 settings.json
            if (_skipBoundsSave || _settings == null || WindowState == WindowState.Minimized) return;
            var b = WindowState == WindowState.Maximized
                ? RestoreBounds
                : new Rect(Left, Top, Width, Height);
            if (double.IsNaN(b.Width) || double.IsNaN(b.Height) || b.Width < MinWidth - 1 || b.Height < MinHeight - 1) return;
            _settings.WindowLeft = b.Left;
            _settings.WindowTop = b.Top;
            _settings.WindowWidth = b.Width;
            _settings.WindowHeight = b.Height;
            _settings.WindowMaximized = WindowState == WindowState.Maximized;
            Storage.SaveSettings(_settings);
        }
        catch { }
    }

    // ==================== 窗口外观 ====================
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            // Windows 11 使用系统原生圆角；Windows 10 不支持该属性，改用窗口区域裁出圆角。
            if (Environment.OSVersion.Version.Build >= 22000)
            {
                int pref = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(hwnd, 33, ref pref, sizeof(int));
            }
            else
            {
                ApplyWin10RoundCorners(hwnd);
            }
            _hwndSource = HwndSource.FromHwnd(hwnd);
            _hwndSource?.AddHook(WndProc);
        }
        catch { }
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int w, int h);
    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hwnd, IntPtr hRgn, bool redraw);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private void ApplyWin10RoundCorners(IntPtr hwnd)
    {
        try
        {
            if (hwnd == IntPtr.Zero || Environment.OSVersion.Version.Build >= 22000) return;
            if (WindowState != WindowState.Normal)
            {
                SetWindowRgn(hwnd, IntPtr.Zero, true);
                return;
            }
            if (!GetWindowRect(hwnd, out RECT r)) return;
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            if (w <= 0 || h <= 0) return;
            uint dpi = 96;
            try { dpi = GetDpiForWindow(hwnd); } catch { }
            if (dpi == 0) dpi = 96;
            int radius = (int)Math.Round(16 * dpi / 96.0) * 2;
            IntPtr rgn = CreateRoundRectRgn(0, 0, w + 1, h + 1, radius, radius);
            SetWindowRgn(hwnd, rgn, true);
        }
        catch { }
    }

    private const int WM_DISPLAYCHANGE = 0x007E;
    private const int WM_SIZE = 0x0005;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_DISPLAYCHANGE)
        {
            _lastDisplayChange = DateTime.Now;
            Dispatcher.BeginInvoke(new Action(OnDisplayChanged));
        }
        else if (msg == WM_SIZE)
        {
            Dispatcher.BeginInvoke(new Action(() => ApplyWin10RoundCorners(hwnd)));
        }
        return IntPtr.Zero;
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { ToggleMaximize(); return; }
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void ToggleMaximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void Close_Click(object sender, RoutedEventArgs e) => HideToTray();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowExit)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        base.OnClosing(e);
        if (_allowExit) SaveWindowBounds();
    }

    private void InitTray()
    {
        if (_tray != null) return;
        _tray = new TrayIconService(Storage.IsDevEdition ? "Maxxing 开发版" : "Maxxing");
        _tray.OpenRequested += () => Dispatcher.BeginInvoke(new Action(ShowMainWindow));
        _tray.ExitRequested += () => Dispatcher.BeginInvoke(new Action(ExitApplication));
    }

    private void HideToTray()
    {
        InitTray();
        SaveWindowBounds();
        Hide();
        if (!_trayTipShown)
        {
            _trayTipShown = true;
            _tray?.ShowBalloon("Maxxing", "已最小化到系统托盘，点击托盘图标可重新打开；右键可退出。");
        }
    }

    public void ShowMainWindow()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        ShowInTaskbar = true;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void ExitApplication()
    {
        _allowExit = true;
        try { _tray?.Dispose(); } catch { }
        _tray = null;
        System.Windows.Application.Current.Shutdown();
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (BtnMaxIcon != null) BtnMaxIcon.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    // ==================== 启动 ====================
    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        _settings = Storage.LoadSettings();
        Services.AppLog.Info($"启动 Maxxing {CurrentVersionText} · {Storage.EditionName}");
        if (TxtAboutVersion != null) TxtAboutVersion.Text = "版本 " + CurrentVersionText + " · " + Storage.EditionName;
        Title = Storage.IsDevEdition ? "Maxxing 开发版" : "Maxxing";
        ToggleDeep.IsChecked = _settings.DeepCheck;
        TxtDataDir.Text = Storage.DataDir;
        InitAdminState();
        LoadHistory();
        GlassSlider.Value = Math.Clamp(_settings.GlassLevel, 0, 100);
        ApplyGlass(_settings.GlassLevel, syncControls: true);
        _batteryUiReady = true;
        ChkBatteryCapsule.IsChecked = _settings.PeripheralCapsuleEnabled;
        UpdateBatteryThresholdButton();
        RefreshBatteryData(silent: true);
        _batteryTimer.Start();
        _picksUiReady = true;
        _usageUiReady = true;
        if (ChkQuotaCapsule != null) ChkQuotaCapsule.IsChecked = _settings.AiQuotaCapsuleEnabled;
        RefreshUsageData(silent: true);
        _usageTimer.Start();
        _layoutUiReady = true;
        InitDesktopLayout();
        _layoutTimer.Start();
        InitGuard();
        _guardTimer.Start();
        NavOverview.IsChecked = true;
        ShowPage(PageOverview);
        if (Storage.IsDevEdition)
        {
            // 开发版：首页展示一键重置入口；启动时不自动检测软件更新，由用户手动点「重新扫描」。
            DevResetService.CleanupOldResets();
            DevResetCard.Visibility = Visibility.Visible;
            ShowDevUnscannedOverview();
        }
        else
        {
            await RescanAsync();
        }
    }

    private void ShowDevUnscannedOverview()
    {
        TxtOverviewSub.Text = "点击左侧「重新扫描」手动检测本机软件更新；开发版不会在启动时自动检测。";
        TxtLastScan.Text = "上次扫描：未扫描";
        TxtSidebarInfo.Text = "开发版 · 手动扫描\n点击「重新扫描」开始检测";
        TxtSidebarInfo.ToolTip = null;
        TxtHeroTitle.Text = "等待扫描";
        TxtHeroNumber.Text = "—";
        TxtHeroSub.Text = "开发版不会自动检测更新。点击左侧「重新扫描」开始。";
        TxtHeroHint.Text = "手动扫描模式";
        BtnHeroUpdate.IsEnabled = false;
        TxtPreviewEmpty.Text = "尚未扫描。点击左侧「重新扫描」开始检测。";
        TxtPreviewEmpty.Visibility = Visibility.Visible;
    }

    private void DevResetAll_Click(object sender, RoutedEventArgs e)
    {
        if (!Storage.IsDevEdition) return;
        if (!AppDialog.Confirm(this, "一键恢复到原貌",
                "将清空开发版在本机的全部数据：设置、AI 平台凭据、额度缓存、历史记录、桌面布局、使用时长、电量记录、日志和备份。\n\n正常版数据不会受影响。清空后应用会自动重启，回到首次安装状态。",
                "清空并恢复", "取消", DialogTone.Error)) return;
        _skipBoundsSave = true;
        UsageTimeService.SuppressSave = true;
        var result = DevResetService.ResetAll();
        if (!result.Ok)
        {
            _skipBoundsSave = false;
            UsageTimeService.SuppressSave = false;
            AppDialog.Error(this, "恢复失败", result.Message);
            return;
        }
        RestartApplication();
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _batteryTimer.Stop();
        _usageTimer.Stop();
        _layoutTimer.Stop();
        _layoutRestoreDelay.Stop();
        _timeTick.Stop();
        _timeRefresh.Stop();
        _guardTimer.Stop();
        try { _hwndSource?.RemoveHook(WndProc); } catch { }
        try { _capsule?.Close(); } catch { }
        _capsule = null;
        try { _quotaCapsule?.Close(); } catch { }
        _quotaCapsule = null;
        try { _tray?.Dispose(); } catch { }
        _tray = null;
    }

    private void InitAdminState()
    {
        bool admin = false;
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            admin = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { }

        if (admin)
        {
            TxtAdminState.Text = "当前已以管理员身份运行，更新系统级组件时无需再次提权。";
            BtnRestartAdmin.Visibility = Visibility.Collapsed;
        }
        else
        {
            TxtAdminState.Text = "当前以普通权限运行。大多数软件可直接更新；遇到系统级组件，winget 会自动弹出 UAC 权限提示，确认即可。";
            BtnRestartAdmin.Visibility = Visibility.Visible;
        }
    }

    // ==================== 毛玻璃浓度 ====================
    private static readonly (string Name, int Value)[] GlassPresets =
    {
        ("超薄", 18), ("薄", 38), ("标准", 62), ("厚", 80), ("极厚", 96),
    };

    private static string GlassLevelName(int level)
    {
        if (level < 28) return "超薄";
        if (level < 50) return "薄";
        if (level < 72) return "标准";
        if (level < 89) return "厚";
        return "极厚";
    }

    private void GlassSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_loaded || GlassSlider == null || TxtGlassLevel == null) return;
        int level = (int)Math.Round(e.NewValue);
        _settings.GlassLevel = level;
        ApplyGlass(level, syncControls: true);
        Storage.SaveSettings(_settings);
    }

    private void GlassPreset_Checked(object sender, RoutedEventArgs e)
    {
        if (!_loaded || _syncingGlass) return;
        if (sender is FrameworkElement fe && fe.Tag is string tag && int.TryParse(tag, out int val))
        {
            if (Math.Abs(GlassSlider.Value - val) > 0.5) GlassSlider.Value = val;
            else { _settings.GlassLevel = val; ApplyGlass(val, syncControls: true); Storage.SaveSettings(_settings); }
        }
    }

    private RadioButton[] PresetRadios => new[] { GlassPresetThin1, GlassPresetThin2, GlassPresetStd, GlassPresetThick, GlassPresetUltra };

    private void ApplyGlass(int level, bool syncControls)
    {
        level = Math.Clamp(level, 0, 100);
        double t = level / 100.0;
        byte A(double min, double max) => (byte)Math.Round(255 * (min + (max - min) * t));

        // 0（超薄）最通透；100（极厚）最接近不透明。最低值也保留足够底色，保证文字对比度。
        SetGlassBrush("GlassBrush", 255, 255, 255, A(0.30, 0.86));
        SetGlassBrush("GlassStrongBrush", 255, 255, 255, A(0.46, 0.97));
        SetGlassBrush("GlassSoftBrush", 255, 255, 255, A(0.20, 0.72));
        SetGlassBrush("GlassBorderBrush", 255, 255, 255, A(0.55, 0.95));
        SetGlassBrush("SidebarBrush", 255, 255, 255, A(0.24, 0.82));
        SetGlassBrush("NavSelectedBrush", 47, 107, 255, A(0.15, 0.30));
        SetGlassBrush("InputBrush", 255, 255, 255, A(0.45, 0.96));
        SetGlassBrush("NestedBrush", 246, 249, 255, A(0.34, 0.82));
        SetGlassBrush("OverlayBrush", 241, 245, 252, A(0.50, 0.93));
        if (BackdropBlur != null) BackdropBlur.Radius = 130 - 70 * t;

        if (TxtGlassLevel != null) TxtGlassLevel.Text = $"{GlassLevelName(level)} · {level}%";
        if (syncControls)
        {
            // 滑块落在某个预设附近时高亮该预设，否则都不选中
            RadioButton? match = null;
            int best = 999;
            foreach (var r in PresetRadios)
            {
                if (r?.Tag is string tag && int.TryParse(tag, out int v))
                {
                    int d = Math.Abs(v - level);
                    if (d < best) { best = d; match = r; }
                }
            }
            _syncingGlass = true;
            foreach (var r in PresetRadios) if (r != null) r.IsChecked = ReferenceEquals(r, match) && best <= 6;
            _syncingGlass = false;
        }
    }

    private static void SetGlassBrush(string key, byte r, byte g, byte b, byte a)
    {
        // 资源里的画刷可能已被 WPF 冻结（只读），直接整体替换成新画刷，DynamicResource 引用会自动刷新。
        var nb = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        nb.Freeze();
        Application.Current.Resources[key] = nb;
    }

    // ==================== 导航 ====================
    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageOverview == null) return;
        if (ReferenceEquals(sender, NavOverview)) ShowPage(PageOverview);
        else if (ReferenceEquals(sender, NavVerified)) ShowPage(PageVerified);
        else if (ReferenceEquals(sender, NavUncertain)) ShowPage(PageUncertain);
        else if (ReferenceEquals(sender, NavIntercepted)) ShowPage(PageIntercepted);
        else if (ReferenceEquals(sender, NavGreen)) ShowPage(PageGreen);
        else if (ReferenceEquals(sender, NavPicks)) ShowPage(PagePicks);
        else if (ReferenceEquals(sender, NavBattery)) ShowPage(PageBattery);
        else if (ReferenceEquals(sender, NavRelease)) ShowPage(PageRelease);
        else if (ReferenceEquals(sender, NavLayout)) ShowPage(PageLayout);
        else if (ReferenceEquals(sender, NavUsage)) ShowPage(PageUsage);
        else if (ReferenceEquals(sender, NavTimeUse)) ShowPage(PageTimeUse);
        else if (ReferenceEquals(sender, NavHistory)) ShowPage(PageHistory);
        else if (ReferenceEquals(sender, NavSettings)) ShowPage(PageSettings);
        else if (ReferenceEquals(sender, NavAbout)) ShowPage(PageAbout);
    }

    private void ShowPage(FrameworkElement page)
    {
        foreach (var p in new FrameworkElement[] { PageOverview, PageVerified, PageUncertain, PageIntercepted, PageGreen, PagePicks, PageBattery, PageRelease, PageLayout, PageUsage, PageTimeUse, PageHistory, PageSettings, PageAbout })
            p.Visibility = ReferenceEquals(p, page) ? Visibility.Visible : Visibility.Collapsed;
        if (ReferenceEquals(page, PageBattery)) RefreshBatteryData(silent: true);
        if (ReferenceEquals(page, PagePicks) && _picksUiReady) RefreshPicksPage();
        if (ReferenceEquals(page, PageLayout) && _layoutUiReady) RefreshLayoutPage();
        if (ReferenceEquals(page, PageUsage) && _usageUiReady) RefreshUsageData(silent: true);
        if (ReferenceEquals(page, PageTimeUse)) RefreshTimeUsePage();
    }

    private void GoVerified_Click(object sender, RoutedEventArgs e)
    {
        NavVerified.IsChecked = true;
    }

    // ==================== 扫描 ====================
    private async void Rescan_Click(object sender, RoutedEventArgs e)
    {
        await RescanAsync();
    }

    private async Task RescanAsync()
    {
        if (_isScanning || _isUpdating) return;
        _isScanning = true;
        TxtHeroTitle.Text = "已核验可更新";
        BtnRescan.IsEnabled = false;
        BtnUpdateSelected.IsEnabled = false;
        ScanOverlay.Visibility = Visibility.Visible;
        StartRingSpin(ScanRingRotate);
        TxtScanStage.Text = "正在准备更新清单…";
        TxtScanDetail.Text = "";
        ScanBar.Value = 4;

        try
        {
            var outcome = await Task.Run(() => ScanService.ScanAsync(p => Dispatcher.BeginInvoke(new Action(() => OnScanProgress(p))), _settings.DeepCheck));
            ApplyOutcome(outcome);
        }
        catch (Exception ex)
        {
            ApplyScanFailure(ex.Message);
        }
        finally
        {
            _isScanning = false;
            BtnRescan.IsEnabled = true;
            StopRingSpin(ScanRingRotate);
            ScanOverlay.Visibility = Visibility.Collapsed;
            UpdateSelectionUi();
        }
    }

    private void OnScanProgress(ScanProgress p)
    {
        string st = p.Stage ?? "";
        if (st.Contains("升级清单")) { st = "正在准备更新清单…"; }
        else if (st.Contains("全表")) { st = "正在读取已安装软件…"; }
        else if (st.Contains("安装记录")) { st = "正在核对安装记录…"; }
        else if (st.Contains("仓库清单")) { st = "正在比对最新版本…"; }
        else if (st.Contains("溯源") || st.Contains("注册表")) { st = "正在核对版本来源…"; }
        else if (st.Contains("绿色版") || st.Contains("便携") || st.Contains("快捷方式") || st.Contains("运行中")) { st = "正在整理绿色版…"; }
        else { st = "正在核验…"; }
        TxtScanStage.Text = st;
        TxtScanDetail.Text = p.Total > 0 ? $"已完成 {Math.Min(p.Current, p.Total)} / {p.Total}" : "";
        double v;
        if (p.Stage.Contains("升级清单")) v = 8;
        else if (p.Stage.Contains("全表")) v = 26;
        else if (p.Stage.Contains("安装记录")) v = 36;
        else if (p.Stage.Contains("仓库清单")) v = p.Total > 0 ? 38 + 44.0 * p.Current / p.Total : 42;
        else if (p.Stage.Contains("溯源") || p.Stage.Contains("注册表")) v = 86;
        else if (p.Stage.Contains("绿色版") || p.Stage.Contains("便携") || p.Stage.Contains("快捷方式") || p.Stage.Contains("运行中")) v = 95;
        else v = 5;
        if (v > ScanBar.Value) ScanBar.Value = Math.Min(v, 99);
    }

    private void ApplyScanFailure(string message)
    {
        TxtSidebarInfo.Text = "扫描失败，请确认 winget 可用后点击「重新扫描」。";
        Dialogs.AppDialog.Warn(this, "扫描失败", message);
    }

    private void ApplyOutcome(ScanOutcome outcome)
    {
        _outcome = outcome;
        foreach (var it in outcome.Items)
        {
            try { it.Icon = IconService.GetIcon(it.IconPath); } catch { }
        }

        _verifiedAll = outcome.Items.Where(i => i.Status == VerifyStatus.Verified).ToList();
        var uncertain = outcome.Items.Where(i => i.Status == VerifyStatus.Uncertain).ToList();
        var intercepted = outcome.Items.Where(i => i.Status == VerifyStatus.Intercepted).ToList();
        _portablesAll = outcome.Portables;

        SearchBox.Text = "";
        ListVerified.ItemsSource = _verifiedAll;
        ListUncertain.ItemsSource = uncertain;
        ListIntercepted.ItemsSource = intercepted;
        ListPreview.ItemsSource = _verifiedAll.Take(5).ToList();
        ListGreen.ItemsSource = _portablesAll;

        string v = outcome.VerifiedCount.ToString();
        TxtStatVerified.Text = v;
        TxtStatUncertain.Text = outcome.UncertainCount.ToString();
        TxtStatIntercepted.Text = outcome.InterceptedCount.ToString();
        TxtStatPortable.Text = outcome.PortableCount.ToString();
        TxtStatInstalled.Text = outcome.InstalledCount.ToString();
        TxtStatInstalledSub.Text = $"项已安装 · {outcome.WingetMatchedCount} 项关联 winget";
        TxtHeroNumber.Text = v;

        NavVerifiedCount.Text = v;
        NavUncertainCount.Text = outcome.UncertainCount.ToString();
        NavInterceptedCount.Text = outcome.InterceptedCount.ToString();
        NavGreenCount.Text = outcome.PortableCount.ToString();
        TxtChipVerified.Text = $"{outcome.VerifiedCount} 项已核验";
        TxtChipUncertain.Text = $"{outcome.UncertainCount} 项待确认";
        TxtChipIntercepted.Text = $"{outcome.InterceptedCount} 项已拦截";
        TxtChipGreen.Text = $"{outcome.PortableCount} 项绿色版";
        TxtLastScan.Text = $"上次扫描：{outcome.ScanTime:yyyy-MM-dd HH:mm:ss}";

        int pcount = outcome.PortableCount;
        TxtHeroSub.Text = outcome.VerifiedCount > 0
            ? $"这 {outcome.VerifiedCount} 项已核对本机版本与 winget 清单；另有 {outcome.UncertainCount} 项待确认、{outcome.InterceptedCount} 项误报被拦截、{pcount} 项绿色版已跳过。"
            : (outcome.UncertainCount + outcome.InterceptedCount + pcount > 0
                ? $"当前没有已核验的更新；另有 {outcome.UncertainCount} 项待确认、{outcome.InterceptedCount} 项误报被拦截、{pcount} 项绿色版已跳过。"
                : "所有纳入检测的软件都已是最新版本。");
        TxtHeroHint.Text = outcome.VerifiedCount > 0 ? $"共 {outcome.VerifiedCount} 项 · 逐项执行并留痕" : "当前没有已核验的更新";
        BtnHeroUpdate.IsEnabled = outcome.VerifiedCount > 0;

        TxtSidebarInfo.Text = $"winget {outcome.WingetVersion} · {outcome.ScanTime:MM-dd HH:mm}\n已安装 {outcome.InstalledCount} 项 · 关联 {outcome.WingetMatchedCount} 项\n绿色版 {pcount} 项 · 已跳过更新";
        TxtSidebarInfo.ToolTip = outcome.Notices.Count > 0 ? string.Join("\n", outcome.Notices) : null;

        TxtPreviewEmpty.Visibility = _verifiedAll.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyUncertain.Visibility = uncertain.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyIntercepted.Visibility = intercepted.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyGreen.Visibility = _portablesAll.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        _syncingCheckAll = true;
        CheckAll.IsChecked = false;
        _syncingCheckAll = false;
        UpdateVerifiedEmptyState();
        UpdateSelectionUi();
        RefreshReleaseQuickChips();
    }

    // ==================== 可更新列表交互 ====================
    private void UpdateVerifiedEmptyState()
    {
        int shown = _verifiedAll.Count;
        if (SearchBox.Text.Trim().Length > 0)
            shown = (ListVerified.ItemsSource as IEnumerable<UpdateItem>)?.Count() ?? 0;

        if (shown == 0)
        {
            EmptyVerified.Visibility = Visibility.Visible;
            if (_verifiedAll.Count == 0)
            {
                TxtEmptyVerifiedTitle.Text = "全部已是最新";
                TxtEmptyVerifiedSub.Text = "本次扫描没有可更新的软件。";
            }
            else
            {
                TxtEmptyVerifiedTitle.Text = "没有匹配的软件";
                TxtEmptyVerifiedSub.Text = $"没有找到与“{SearchBox.Text.Trim()}”匹配的可更新软件。";
            }
        }
        else
        {
            EmptyVerified.Visibility = Visibility.Collapsed;
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ListVerified == null) return;
        var q = SearchBox.Text.Trim();
        if (q.Length == 0) ListVerified.ItemsSource = _verifiedAll;
        else
            ListVerified.ItemsSource = _verifiedAll.Where(i =>
                i.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || i.Id.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        UpdateVerifiedEmptyState();
        UpdateSelectionUi();
    }

    private void UpdateSelectionUi()
    {
        int count = _verifiedAll.Count(i => i.IsSelected);
        TxtSelected.Text = $"已选 {count} 项";
        BtnUpdateSelected.Content = count > 0 ? $"更新所选 ({count})" : "更新所选";
        BtnUpdateSelected.IsEnabled = count > 0 && !_isUpdating && !_isScanning;
        if (!_syncingCheckAll)
        {
            _syncingCheckAll = true;
            CheckAll.IsChecked = count > 0 && count == _verifiedAll.Count;
            _syncingCheckAll = false;
        }
    }

    private void CheckAll_Click(object sender, RoutedEventArgs e)
    {
        bool c = CheckAll.IsChecked == true;
        foreach (var it in _verifiedAll) it.IsSelected = c;
        UpdateSelectionUi();
    }

    private void ItemCheck_Click(object sender, RoutedEventArgs e)
    {
        UpdateSelectionUi();
    }

    // ==================== 绿色版 ====================
    private void OpenPortableFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not PortableItem p) return;
        try
        {
            if (File.Exists(p.ExePath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{p.ExePath}\"") { UseShellExecute = true });
            else if (Directory.Exists(p.DirPath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{p.DirPath}\"") { UseShellExecute = true });
        }
        catch { }
    }

    // ==================== 更新动作 ====================
    private bool Confirm(string title, string message, string confirmText = "确认", bool danger = false)
    {
        var dlg = new ConfirmDialog(title, message, confirmText, danger) { Owner = this };
        return dlg.ShowDialog() == true;
    }

    private async void HeroUpdateAll_Click(object sender, RoutedEventArgs e)
    {
        if (_verifiedAll.Count == 0 || _isUpdating || _isScanning) return;
        int n = _verifiedAll.Count;
        if (!Confirm("一键更新全部", $"将更新全部 {n} 项已核验软件。\n\n更新过程中可能弹出系统权限提示（UAC），请选择“是”；部分软件会自动关闭并重启。", "开始更新")) return;
        await RunUpdatesAsync(_verifiedAll.ToList());
    }

    private async void UpdateSelected_Click(object sender, RoutedEventArgs e)
    {
        if (_isUpdating || _isScanning) return;
        var items = _verifiedAll.Where(i => i.IsSelected).ToList();
        if (items.Count == 0) return;
        if (!Confirm("更新所选", $"将更新选中的 {items.Count} 项已核验软件。\n\n更新过程中可能弹出系统权限提示（UAC），请选择“是”。", "开始更新")) return;
        await RunUpdatesAsync(items);
    }

    private async void ItemUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_isUpdating || _isScanning) return;
        if (sender is FrameworkElement fe && fe.DataContext is UpdateItem item && item.Status == VerifyStatus.Verified)
            await RunUpdatesAsync(new List<UpdateItem> { item });
    }

    private async void ItemTryUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_isUpdating || _isScanning) return;
        if (sender is FrameworkElement fe && fe.DataContext is UpdateItem item && item.Status == VerifyStatus.Uncertain)
        {
            if (!Confirm("仍要尝试更新？", $"「{item.Name}」被列为待确认：\n{item.StatusReason}\n\nwinget 仍可尝试升级该项，但可能无效、重装或失败，请自行判断。", "仍然更新", danger: true)) return;
            await RunUpdatesAsync(new List<UpdateItem> { item });
        }
    }

    private async void ItemRepair_Click(object sender, RoutedEventArgs e)
    {
        if (_isUpdating || _isScanning) return;
        if (sender is not FrameworkElement fe || fe.DataContext is not UpdateItem item || !item.NeedsRepair) return;

        BtnRescan.IsEnabled = false;
        ArpRepairResult res;
        try { res = await ArpRepairService.RepairAsync(item); }
        finally { BtnRescan.IsEnabled = true; }

        if (res.Success)
        {
            item.NeedsRepair = false;
            var lines = new List<string> { $"「{item.Name}」的系统登记已改成实际安装版本 {item.InstalledVersion}。" };
            if (res.Changes.Count > 0) lines.AddRange(res.Changes.Select(c => "· " + c));
            lines.Add("");
            lines.Add("winget 再列清单时会读到这个版本号，不会再把它当成可更新。");
            Dialogs.AppDialog.Success(this, "已修复", string.Join("\n", lines));
            await RescanAsync();
        }
        else if (res.Canceled)
        {
            Dialogs.AppDialog.Info(this, "没有改动", res.Message);
        }
        else
        {
            Dialogs.AppDialog.Error(this, "修复没有完成", res.Message);
        }
    }

    private static SolidColorBrush Brush(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

    private async Task RunUpdatesAsync(List<UpdateItem> items)
    {
        if (_isUpdating || _isScanning || items.Count == 0) return;
        _isUpdating = true;
        BtnRescan.IsEnabled = false;
        BtnUpdateSelected.IsEnabled = false;
        BtnHeroUpdate.IsEnabled = false;
        _failedUpdateItems.Clear();
        BtnUpdateRescue.Visibility = Visibility.Collapsed;

        _updateSteps.Clear();
        _currentUpdateStepViews.Clear();
        foreach (var it in items)
        {
            var step = new TaskStepView { Title = it.Name, Subtitle = $"{it.InstalledVersion} → {it.AvailableVersion}" };
            step.SetPending();
            _updateSteps.Add(step);
            _currentUpdateStepViews.Add(step);
        }

        // 重置进度视觉状态
        UpdateOverlay.Visibility = Visibility.Visible;
        UpdateDoneBadge.Visibility = Visibility.Collapsed;
        UpdateHeroIconHost.Visibility = Visibility.Visible;
        UpdateRingSpinner.Visibility = Visibility.Visible;
        UpdateHeroRing.Stroke = Brush("#E1EAF9");
        UpdatePhasePanel.Visibility = Visibility.Visible;
        UpdateShimmerTrack.Visibility = Visibility.Visible;
        ApplyUpdateStage(0);
        UpdateRingSpinner.Stroke = new LinearGradientBrush(ColorFromHex("#2F6BFF"), ColorFromHex("#77B2FF"), 45);
        TxtUpdateTitle.Text = items.Count == 1 ? $"正在更新 {items[0].Name}" : $"正在更新 {items.Count} 项";
        TxtUpdateCounter.Text = $"1 / {items.Count}";
        TxtUpdateSub.Text = items.Count == 1
            ? $"{items[0].InstalledVersion} → {items[0].AvailableVersion}"
            : $"{items[0].Name}  {items[0].InstalledVersion} → {items[0].AvailableVersion}";
        TxtUpdateState.Text = "";
        TxtUpdateState.Foreground = Brush("#4E5D7A");
        BtnUpdateDone.IsEnabled = false;
        BtnUpdateDone.Content = "更新中…";
        if (items[0].Icon != null) ImgUpdateHero.Source = items[0].Icon;
        StartRingSpin(UpdateRingRotate);
        StartShimmer(UpdateShimmerShift);

        int ok = 0, fail = 0, idx = 0;
        var totalSw = Stopwatch.StartNew();
        foreach (var item in items)
        {
            idx++;
            var stepView = _currentUpdateStepViews[idx - 1];
            stepView.SetRunning($"正在准备更新  {item.InstalledVersion} → {item.AvailableVersion}");
            TxtUpdateCounter.Text = $"{idx} / {items.Count}";
            TxtUpdateTitle.Text = items.Count == 1 ? $"正在更新 {item.Name}" : $"正在更新 {items.Count} 项";
            TxtUpdateSub.Text = $"{item.Name}  {item.InstalledVersion} → {item.AvailableVersion}";
            if (item.Icon != null) ImgUpdateHero.Source = item.Icon;
            ApplyUpdateStage(0);

            item.UpdateState = "Running";
            item.UpdateMessage = "正在更新…";
            int stage = 0;
            var sw = Stopwatch.StartNew();
            var (success, message, _) = await UpdateService.UpgradeAsync(item, line => Dispatcher.BeginInvoke(new Action(() =>
            {
                int next = ClassifyUpdateStage(line, stage);
                if (next != stage)
                {
                    stage = next;
                    ApplyUpdateStage(stage);
                }
            })));
            sw.Stop();

            if (success)
            {
                ok++;
                item.UpdateState = "Success";
                item.UpdateMessage = $"✓ 已更新到 {item.AvailableVersion}";
                stepView.SetSuccess($"{sw.Elapsed.TotalSeconds:0.0} 秒", $"已更新到 {item.AvailableVersion}");
                ApplyUpdateStage(4);
            }
            else
            {
                fail++;
                _failedUpdateItems.Add(item);
                item.UpdateState = "Failed";
                bool lockLike = OccupancyRules.LooksLikeLockFailure(message);
                item.UpdateMessage = "✗ " + message + (lockLike ? "（疑似文件被占用，可用「解除占用」处理后重试）" : "");
                string shortMsg = message.Length > 64 ? message[..64] + "…" : message;
                stepView.SetFailed(lockLike ? "疑似文件被占用，可解除占用后重试" : shortMsg, "失败");
            }
            item.IsSelected = false;
            Storage.AppendHistory(new HistoryEntry
            {
                Time = DateTime.Now,
                Name = item.Name,
                Id = item.Id,
                FromVersion = item.InstalledVersion,
                ToVersion = item.AvailableVersion,
                Success = success,
                Message = message,
                DurationSeconds = sw.Elapsed.TotalSeconds,
            });
        }
        totalSw.Stop();

        LoadHistory();
        UpdateSelectionUi();

        // 完成态：停止动画，换成完成徽标与摘要
        StopRingSpin(UpdateRingRotate);
        StopShimmer(UpdateShimmerShift);
        UpdateRingSpinner.Visibility = Visibility.Collapsed;
        UpdatePhasePanel.Visibility = Visibility.Collapsed;
        UpdateShimmerTrack.Visibility = Visibility.Collapsed;
        UpdateHeroIconHost.Visibility = Visibility.Collapsed;
        UpdateHeroRing.Stroke = Brush(fail == 0 ? "#A9E3CE" : (ok > 0 ? "#F3D59A" : "#F1B8BE"));
        RevealDoneBadge(UpdateDoneBadge, UpdateDoneScale);
        if (fail == 0)
        {
            TxtUpdateTitle.Text = "更新完成";
            TxtUpdateSub.Text = items.Count == 1 ? $"{items[0].Name} 已更新到 {items[0].AvailableVersion}" : $"{ok} 项应用已更新到最新版本";
            TxtUpdatePhase.Text = "全部完成";
            TxtUpdateState.Text = $"成功 {ok} 项 · 用时 {FormatDuration(totalSw.Elapsed)}";
            TxtUpdateState.Foreground = Brush("#0E8F63");
            BtnUpdateDone.Content = "完成并重新扫描";
        }
        else
        {
            bool anyLock = _failedUpdateItems.Any(i => OccupancyRules.LooksLikeLockFailure(i.UpdateMessage));
            TxtUpdateTitle.Text = ok > 0 ? "部分更新完成" : "更新未完成";
            TxtUpdateSub.Text = $"成功 {ok} 项 · 失败 {fail} 项";
            TxtUpdatePhase.Text = ok > 0 ? "部分完成" : "未完成";
            TxtUpdateState.Text = anyLock ? "失败项可能被占用，可点「解除占用并重试」" : $"失败 {fail} 项，详情见更新记录";
            TxtUpdateState.Foreground = ok > 0 ? Brush("#B86E00") : Brush("#C93B48");
            BtnUpdateDone.Content = "完成";
        }
        _isUpdating = false;
        RefreshFailedRescueUi();
        BtnUpdateDone.IsEnabled = true;
    }

    private static string FormatDuration(TimeSpan t)
        => t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} 分 {t.Seconds} 秒" : $"{t.TotalSeconds:0.0} 秒";

    private static int ClassifyUpdateStage(string line, int current)
    {
        string l = (line ?? "").ToLowerInvariant();
        int s = current;
        if (l.Contains("哈希") || l.Contains("验证") || l.Contains("校验") || l.Contains("sha256") || l.Contains("hash"))
            s = Math.Max(s, 2);
        else if (l.Contains("正在启动程序包安装") || l.Contains("正在安装") || l.Contains("开始安装") || l.Contains("installing"))
            s = Math.Max(s, 3);
        else if (l.Contains("正在下载") || l.Contains("下载") || l.Contains("http://") || l.Contains("https://") || l.Contains("downloading"))
            s = Math.Max(s, 1);
        if (l.Contains("已成功安装") || l.Contains("安装成功") || l.Contains("successfully installed"))
            s = 4;
        return Math.Clamp(s, 0, 4);
    }

    private void ApplyUpdateStage(int stage)
    {
        var dots = new[] { UpdDot0, UpdDot1, UpdDot2, UpdDot3 };
        var texts = new[] { UpdText0, UpdText1, UpdText2, UpdText3 };
        bool done = stage >= 4;
        for (int i = 0; i < dots.Length; i++)
        {
            bool finished = done || stage > i;
            bool active = !done && stage == i;
            dots[i].Fill = Brush(finished ? "#0E8F63" : active ? "#2F6BFF" : "#C9D5EA");
            texts[i].Foreground = Brush(finished ? "#0E8F63" : active ? "#2F6BFF" : "#8A97B0");
            texts[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
        TxtUpdatePhase.Text = stage switch
        {
            0 => "正在准备安装…",
            1 => "正在下载安装包…",
            2 => "正在校验安装包…",
            3 => "正在安装…",
            _ => "安装完成",
        };
    }

    private void StartRingSpin(RotateTransform rt)
    {
        rt.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.05)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    private void StopRingSpin(RotateTransform rt)
    {
        rt.BeginAnimation(RotateTransform.AngleProperty, null);
    }

    private void StartShimmer(TranslateTransform shift, double travel = 680)
    {
        shift.X = -190;
        shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-190, travel, TimeSpan.FromSeconds(1.3)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    private void StopShimmer(TranslateTransform shift)
    {
        shift.BeginAnimation(TranslateTransform.XProperty, null);
    }

    private void RevealDoneBadge(Border badge, ScaleTransform scale)
    {
        badge.Visibility = Visibility.Visible;
        var ease = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(460);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.5, 1, dur) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.5, 1, dur) { EasingFunction = ease });
    }

    private async void UpdateDone_Click(object sender, RoutedEventArgs e)
    {
        if (_isUpdating) return;
        UpdateOverlay.Visibility = Visibility.Collapsed;
        await RescanAsync();
    }

    // ==================== 更新记录 ====================
    private void LoadHistory()
    {
        var list = Storage.LoadHistory();
        ListHistory.ItemsSource = list;
        EmptyHistory.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        if (!Confirm("清空更新记录", "确定清空本机保存的全部更新记录吗？此操作不可撤销。", "清空", danger: true)) return;
        Storage.SaveHistory(new List<HistoryEntry>());
        LoadHistory();
    }

    // ==================== 设置 ====================
    private void ToggleDeep_Click(object sender, RoutedEventArgs e)
    {
        _settings.DeepCheck = ToggleDeep.IsChecked == true;
        Storage.SaveSettings(_settings);
    }

    private void RestartAdmin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            Process.Start(new ProcessStartInfo { FileName = exe, Arguments = "--restarted", UseShellExecute = true, Verb = "runas" });
            _allowExit = true;
            (System.Windows.Application.Current as App)?.ReleaseSingleInstance();
            System.Windows.Application.Current.Shutdown();
        }
        catch (Win32Exception)
        {
            // 用户取消了 UAC 授权，保持现状
        }
        catch (Exception ex)
        {
            Dialogs.AppDialog.Warn(this, "无法以管理员身份重启", ex.Message);
        }
    }

    private void OpenAboutDataDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(Storage.DataDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Storage.DataDir}\"") { UseShellExecute = true });
        }
        catch { }
    }

    private void RestartApplication()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return;
        _allowExit = true;
        SaveWindowBounds();
        (System.Windows.Application.Current as App)?.ReleaseSingleInstance();
        try
        {
            Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _allowExit = false;
            AppDialog.Warn(this, "无法重新启动", ex.Message + "\n请手动重新打开 Maxxing。");
            return;
        }
        System.Windows.Application.Current.Shutdown();
    }

    private void OpenBackup_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new BackupDialog(this) { Owner = this };
        dlg.ShowDialog();
        if (dlg.Action == BackupAction.Restored)
        {
            _skipBoundsSave = true;
            UsageTimeService.SuppressSave = true;
            RestartApplication();
        }
    }

    private void OpenLogDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppLog.LogDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppLog.LogDir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Warn("打开日志目录失败", ex);
        }
    }

    private void ExportDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        var sfd = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出诊断包",
            Filter = "ZIP 压缩包 (*.zip)|*.zip",
            FileName = $"Maxxing诊断-{DateTime.Now:yyyyMMdd-HHmm}.zip",
            AddExtension = true,
            DefaultExt = ".zip",
        };
        try
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (Directory.Exists(desktop)) sfd.InitialDirectory = desktop;
        }
        catch { }
        if (sfd.ShowDialog(this) != true) return;
        try
        {
            var path = DiagnosticsService.CreatePackage(sfd.FileName);
            AppLog.Info("导出诊断包");
            AppDialog.Success(this, "诊断包已导出", $"已保存到：\n{path}\n\n诊断包只包含版本、系统信息和本地错误日志，不包含 API 密钥、设置或历史记录。");
        }
        catch (Exception ex)
        {
            AppLog.Error("导出诊断包失败", ex);
            AppDialog.Error(this, "导出失败", ex.Message);
        }
    }

    // ==================== 解除占用 ====================

    private static string GetReleasePath(UpdateItem item)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(item.InstallDir))
            {
                var d = item.InstallDir.Trim().Trim('"');
                if (Directory.Exists(d)) return d;
            }
            if (!string.IsNullOrWhiteSpace(item.FilePath) && File.Exists(item.FilePath)) return item.FilePath;
        }
        catch { }
        return "";
    }

    private void RefreshFailedRescueUi()
    {
        var hit = _failedUpdateItems.FirstOrDefault(i => GetReleasePath(i).Length > 0);
        if (BtnReleaseFromFail != null)
        {
            if (hit != null)
            {
                string path = GetReleasePath(hit);
                BtnReleaseFromFail.Content = $"更新失败的：{hit.Name}";
                BtnReleaseFromFail.Tag = path;
                BtnReleaseFromFail.ToolTip = path;
                BtnReleaseFromFail.Visibility = Visibility.Visible;
            }
            else BtnReleaseFromFail.Visibility = Visibility.Collapsed;
        }
        if (BtnUpdateRescue != null)
            BtnUpdateRescue.Visibility = hit != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshReleaseQuickChips()
    {
        if (ReleaseQuickChips == null) return;
        ReleaseQuickChips.Children.Clear();
        int added = 0;
        foreach (var it in _verifiedAll)
        {
            string path = GetReleasePath(it);
            if (path.Length == 0) continue;
            var btn = new Button
            {
                Style = (Style)FindResource("SmallGhostButton"),
                Content = it.Name,
                Tag = path,
                ToolTip = path,
                Padding = new Thickness(12, 6, 12, 6),
                FontSize = 13,
                Margin = new Thickness(0, 3, 6, 3)
            };
            btn.Click += ReleaseQuickChip_Click;
            ReleaseQuickChips.Children.Add(btn);
            if (++added >= 4) break;
        }
        if (added == 0)
        {
            ReleaseQuickChips.Children.Add(new TextBlock
            {
                Text = "扫描完成后，可直接点选可更新软件",
                FontSize = 13,
                Foreground = Brush("#8A97B0"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 3, 0, 3)
            });
        }
        RefreshFailedRescueUi();
    }

    private async void ReleaseQuickChip_Click(object sender, RoutedEventArgs e)
    {
        if (_isReleasing || sender is not Button { Tag: string path } || path.Length == 0) return;
        ReleaseQueryBox.Text = path;
        await RunReleaseDiagnosisAsync();
    }

    private async void ReleaseFromFail_Click(object sender, RoutedEventArgs e)
    {
        if (_isReleasing || sender is not Button { Tag: string path } || path.Length == 0) return;
        ReleaseQueryBox.Text = path;
        await RunReleaseDiagnosisAsync();
    }

    private void ReleaseQueryBox_TextChanged(object sender, TextChangedEventArgs e) { }

    private async void ReleaseBrowse_Click(object sender, RoutedEventArgs e)
    {
        if (_isReleasing) return;
        try
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "选择软件安装目录",
                Multiselect = false
            };
            if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
            {
                ReleaseQueryBox.Text = dlg.FolderName;
                await RunReleaseDiagnosisAsync();
            }
        }
        catch (Exception ex)
        {
            ShowReleaseBanner("error", "无法打开文件夹选择框：" + ex.Message);
        }
    }

    private async void ReleaseDiagnose_Click(object sender, RoutedEventArgs e)
    {
        await RunReleaseDiagnosisAsync();
    }

    private async Task RunReleaseDiagnosisAsync()
    {
        if (_isReleasing) return;
        string query = ReleaseQueryBox.Text.Trim();
        if (query.Length == 0)
        {
            ReleaseIntroPanel.Visibility = Visibility.Visible;
            ReleaseResultPanel.Visibility = Visibility.Collapsed;
            ShowReleaseBanner("warn", "请先输入软件名、进程名、exe 路径或安装目录，再点「诊断占用」。");
            return;
        }
        BtnReleaseDiagnose.IsEnabled = false;
        BtnReleaseRediagnose.IsEnabled = false;
        try
        {
            HideReleaseBanner();
            var diag = await OccupancyService.DiagnoseAsync(query);
            ApplyReleaseDiagnosis(diag);
        }
        catch (Exception ex)
        {
            ShowReleaseBanner("error", "诊断失败：" + ex.Message);
        }
        finally
        {
            BtnReleaseDiagnose.IsEnabled = true;
            BtnReleaseRediagnose.IsEnabled = true;
        }
    }

    private void ApplyReleaseDiagnosis(OccupancyDiagnosis diag)
    {
        _releaseDiag = diag;
        foreach (var o in diag.Occupiers)
        {
            try { o.Icon = IconService.GetIcon(o.ExePath); } catch { }
        }
        if (!diag.Target.IsReady)
        {
            ReleaseResultPanel.Visibility = Visibility.Collapsed;
            ReleaseIntroPanel.Visibility = Visibility.Visible;
            ShowReleaseBanner("warn", diag.Notice);
            return;
        }

        ReleaseIntroPanel.Visibility = Visibility.Collapsed;
        ReleaseResultPanel.Visibility = Visibility.Visible;
        TxtReleaseTargetName.Text = string.IsNullOrWhiteSpace(diag.Target.DisplayName) ? diag.Target.Query : diag.Target.DisplayName;
        TxtReleaseTargetKind.Text = diag.Target.KindLabel;
        TxtReleaseTargetPath.Text = diag.Target.DisplayPath;
        TxtReleaseScanTime.Text = $"诊断时间 {diag.ScanTime:HH:mm:ss}";
        TxtReleaseAdminHint.Visibility = diag.IsAdmin ? Visibility.Collapsed : Visibility.Visible;
        TxtReleaseAdminHint.Text = "当前为普通权限：若占用进程属于管理员或系统服务，结束 / 停止可能失败。可到「设置」以管理员身份重启后再试。";

        ListReleaseOccupiers.ItemsSource = null;
        ListReleaseOccupiers.ItemsSource = diag.Occupiers;
        int count = diag.Occupiers.Count;
        TxtReleaseCountChip.Text = count == 0 ? "没有发现占用者" : $"发现 {count} 个占用者";
        if (count == 0) SetReleaseCountBadge("#E2F6EE", "#0E8F63");
        else if (diag.SafeCount > 0) SetReleaseCountBadge("#E8F0FF", "#1E52D6");
        else SetReleaseCountBadge("#FFF1D9", "#B86E00");

        ReleaseEmptyPanel.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (count == 0)
        {
            TxtReleaseEmptySub.Text = diag.Target.Kind == OccupancyTargetKind.Keyword
                ? $"“{diag.Target.Query}”当前没有正在运行的匹配进程，Restart Manager 也没有报告文件占用。"
                : "目标目录当前没有正在运行的相关进程，Restart Manager 也没有报告文件占用。";
        }

        if (count == 0 && !string.IsNullOrEmpty(diag.Notice)) ShowReleaseBanner("warn", diag.Notice);
        else if (!string.IsNullOrEmpty(diag.RmNote)) ShowReleaseBanner("warn", diag.RmNote + " 当前结果来自目录进程与服务枚举。");
        else HideReleaseBanner();
        UpdateReleaseSelectionUi();
    }

    private void SetReleaseCountBadge(string bg, string fg)
    {
        ReleaseCountBadge.Background = Brush(bg);
        TxtReleaseCountChip.Foreground = Brush(fg);
    }

    private void ShowReleaseBanner(string kind, string text)
    {
        ReleaseBanner.Visibility = Visibility.Visible;
        ReleaseBannerText.Text = text;
        switch (kind)
        {
            case "success":
                ReleaseBanner.Background = Brush("#E6F7F0"); ReleaseBanner.BorderBrush = Brush("#B7E7D3");
                ReleaseBannerText.Foreground = Brush("#175E46"); ReleaseBannerIcon.Foreground = Brush("#0E8F63");
                ReleaseBannerIcon.Text = "\uE930";
                break;
            case "error":
                ReleaseBanner.Background = Brush("#FDECEE"); ReleaseBanner.BorderBrush = Brush("#F2C8CD");
                ReleaseBannerText.Foreground = Brush("#8A323C"); ReleaseBannerIcon.Foreground = Brush("#C93B48");
                ReleaseBannerIcon.Text = "\uE783";
                break;
            case "info":
                ReleaseBanner.Background = Brush("#EAF1FF"); ReleaseBanner.BorderBrush = Brush("#C7D8FA");
                ReleaseBannerText.Foreground = Brush("#29488F"); ReleaseBannerIcon.Foreground = Brush("#2F6BFF");
                ReleaseBannerIcon.Text = "\uE946";
                break;
            default:
                ReleaseBanner.Background = Brush("#FFF6E4"); ReleaseBanner.BorderBrush = Brush("#F1D9AA");
                ReleaseBannerText.Foreground = Brush("#7A5208"); ReleaseBannerIcon.Foreground = Brush("#B86E00");
                ReleaseBannerIcon.Text = "\uE7BA";
                break;
        }
    }

    private void HideReleaseBanner()
    {
        ReleaseBanner.Visibility = Visibility.Collapsed;
    }

    private void ReleaseItemCheck_Click(object sender, RoutedEventArgs e)
    {
        UpdateReleaseSelectionUi();
    }

    private void UpdateReleaseSelectionUi()
    {
        if (TxtReleaseSelected == null || BtnReleaseApply == null) return;
        var diag = _releaseDiag;
        if (diag == null) return;
        int selected = diag.Occupiers.Count(o => o.IsSelected && o.CanSelect);
        TxtReleaseSelected.Text = $"已选择 {selected} 个占用者";
        if (diag.Occupiers.Count == 0)
            TxtReleaseSelectedHint.Text = "当前没有需要解除的占用";
        else if (diag.SelectableCount == 0)
            TxtReleaseSelectedHint.Text = "清单里只有受保护的系统进程，迈新不会结束它们";
        else if (diag.SafeCount == 0)
            TxtReleaseSelectedHint.Text = "没有安装目录内的自有进程，外部占用者需你手动勾选";
        else
            TxtReleaseSelectedHint.Text = "默认只勾选安装目录内的自有进程，其余请按需勾选";
        BtnReleaseApply.IsEnabled = selected > 0 && !_isReleasing;
    }

    private async void ReleaseApply_Click(object sender, RoutedEventArgs e)
    {
        if (_isReleasing || _releaseDiag == null) return;
        var selected = _releaseDiag.Occupiers.Where(o => o.IsSelected && o.CanSelect).ToList();
        if (selected.Count == 0) return;

        var lines = string.Join("\n", selected.Take(8).Select(o => o.IsService ? $"• 服务 {o.Name}" : $"• {o.Name}（PID {o.Pid}）"));
        if (selected.Count > 8) lines += $"\n…以及另外 {selected.Count - 8} 个";
        string msg = $"将关闭以下 {selected.Count} 个占用者：\n\n{lines}\n\n处理顺序：先发送关闭消息等待自行退出；不退出再强制结束；服务会被停止。\n\n关闭未保存的文档或正在安装的程序可能造成数据丢失，请确认后继续。";
        if (!Confirm("解除所选占用", msg, "确认解除", danger: true)) return;
        await ExecuteReleaseAsync(selected);
    }

    private async Task ExecuteReleaseAsync(List<OccupierItem> selected)
    {
        if (_releaseDiag == null || _isReleasing) return;
        _isReleasing = true;
        _pendingReleaseOutcome = null;

        _releaseSteps.Clear();
        _currentReleaseStepViews.Clear();
        _currentReleaseStepNames.Clear();
        foreach (var o in selected)
        {
            string title = o.IsService ? $"服务 {o.Name}" : o.Name;
            string sub = o.IsService ? "Windows 服务" : $"PID {o.Pid}" + (o.IsProtected ? " · 受保护" : (o.Risk == OccupancyRisk.Caution ? " · 需谨慎" : ""));
            var step = new TaskStepView { Title = title, Subtitle = sub };
            step.SetPending();
            _releaseSteps.Add(step);
            _currentReleaseStepViews.Add(step);
            _currentReleaseStepNames.Add(o.Name);
        }

        ReleaseOverlay.Visibility = Visibility.Visible;
        ReleaseDoneBadge.Visibility = Visibility.Collapsed;
        ReleaseHeroIconHost.Visibility = Visibility.Visible;
        ReleaseRingSpinner.Visibility = Visibility.Visible;
        ReleaseHeroRing.Stroke = Brush("#E1EAF9");
        ReleaseShimmerTrack.Visibility = Visibility.Visible;
        ReleaseRingSpinner.Stroke = new LinearGradientBrush(ColorFromHex("#2F6BFF"), ColorFromHex("#77B2FF"), 45);
        StartRingSpin(ReleaseRingRotate);
        StartShimmer(ReleaseShimmerShift);
        TxtReleaseOverlayTitle.Text = "正在解除占用";
        TxtReleaseOverlaySub.Text = $"{_releaseDiag.Target.DisplayName} · {selected.Count} 个占用者";
        TxtReleaseOverlayCounter.Text = $"0 / {selected.Count}";
        TxtReleasePhase.Text = "正在处理占用进程…";
        TxtReleaseOverlayState.Text = "";
        TxtReleaseOverlayState.Foreground = Brush("#4E5D7A");
        BtnReleaseOverlayDone.IsEnabled = false;
        BtnReleaseOverlayDone.Content = "处理中…";
        BtnReleaseApply.IsEnabled = false;
        BtnReleaseRediagnose.IsEnabled = false;
        BtnReleaseDiagnose.IsEnabled = false;
        try
        {
            string query = _releaseDiag.Target.Query;
            var outcome = await OccupancyService.ReleaseAsync(query, selected, line =>
                Dispatcher.BeginInvoke(new Action(() => HandleReleaseLine(line))));
            _pendingReleaseOutcome = outcome;

            // 用最终动作结果校准每一行状态
            for (int i = 0; i < _currentReleaseStepViews.Count; i++)
            {
                var view = _currentReleaseStepViews[i];
                string name = _currentReleaseStepNames[i];
                var act = outcome.Actions.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase))
                          ?? outcome.Actions.FirstOrDefault(a => a.Name.Length > 0 && (name.Contains(a.Name, StringComparison.OrdinalIgnoreCase) || a.Name.Contains(name, StringComparison.OrdinalIgnoreCase)));
                if (act != null)
                {
                    if (act.Success) view.SetSuccess(act.Method.Length > 0 ? act.Method : "已解除", act.Detail.Length > 0 ? ShortText(act.Detail, 56) : "已结束");
                    else view.SetFailed(act.Detail.Length > 0 ? ShortText(act.Detail, 56) : "未能关闭", "失败");
                }
                else if (view.State == "pending" || view.State == "running")
                {
                    bool remains = outcome.FinalDiagnosis.Occupiers.Any(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (remains) view.SetFailed("仍在占用", "未解除");
                    else view.SetSkipped("未处理", "");
                }
            }

            StopRingSpin(ReleaseRingRotate);
            StopShimmer(ReleaseShimmerShift);
            ReleaseRingSpinner.Visibility = Visibility.Collapsed;
            ReleaseShimmerTrack.Visibility = Visibility.Collapsed;
            ReleaseHeroIconHost.Visibility = Visibility.Collapsed;
            ReleaseHeroRing.Stroke = Brush(outcome.FullyReleased ? "#A9E3CE" : "#F3D59A");
            RevealDoneBadge(ReleaseDoneBadge, ReleaseDoneScale);
            TxtReleaseOverlayCounter.Text = $"{selected.Count} / {selected.Count}";
            TxtReleasePhase.Text = outcome.FullyReleased ? "占用已全部解除" : (outcome.AnySuccess ? "部分占用已解除" : "未能解除占用");
            TxtReleaseOverlayState.Text = outcome.Summary;
            TxtReleaseOverlayState.Foreground = outcome.FullyReleased ? Brush("#0E8F63") : Brush("#B86E00");
            BtnReleaseOverlayDone.Content = "完成并查看结果";
        }
        catch (Exception ex)
        {
            foreach (var view in _currentReleaseStepViews.Where(v => v.State == "running"))
                view.SetFailed(ShortText(ex.Message, 52), "失败");
            StopRingSpin(ReleaseRingRotate);
            StopShimmer(ReleaseShimmerShift);
            ReleaseRingSpinner.Visibility = Visibility.Collapsed;
            ReleaseShimmerTrack.Visibility = Visibility.Collapsed;
            ReleaseHeroIconHost.Visibility = Visibility.Collapsed;
            ReleaseHeroRing.Stroke = Brush("#F1B8BE");
            RevealDoneBadge(ReleaseDoneBadge, ReleaseDoneScale);
            TxtReleasePhase.Text = "处理出错";
            TxtReleaseOverlayState.Text = "解除占用时出错：" + ex.Message;
            TxtReleaseOverlayState.Foreground = Brush("#C93B48");
            BtnReleaseOverlayDone.Content = "关闭";
        }
        finally
        {
            _isReleasing = false;
            BtnReleaseOverlayDone.IsEnabled = true;
            BtnReleaseDiagnose.IsEnabled = true;
            BtnReleaseRediagnose.IsEnabled = true;
            UpdateReleaseSelectionUi();
        }
    }

    private static string ShortText(string s, int max) => string.IsNullOrEmpty(s) ? "" : (s.Length <= max ? s : s[..max] + "…");

    private void HandleReleaseLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        string l = line.ToLowerInvariant();
        if (l.Contains("停止服务") || l.Contains("服务")) TxtReleasePhase.Text = "正在停止服务…";
        else if (l.Contains("强制") || l.Contains("终止") || l.Contains("kill")) TxtReleasePhase.Text = "正在强制结束进程…";
        else if (l.Contains("关闭") || l.Contains("退出") || l.Contains("发送")) TxtReleasePhase.Text = "正在温和关闭进程…";
        else if (l.Contains("复查") || l.Contains("重新") || l.Contains("最终")) TxtReleasePhase.Text = "正在复查占用…";

        for (int i = 0; i < _currentReleaseStepViews.Count; i++)
        {
            string name = _currentReleaseStepNames[i];
            if (name.Length == 0 || !line.Contains(name, StringComparison.OrdinalIgnoreCase)) continue;
            var view = _currentReleaseStepViews[i];
            if (l.Contains("跳过") || l.Contains("受保护")) { view.SetSkipped("受保护，未处理", "跳过"); continue; }
            if (l.Contains("✗") || l.Contains("失败") || l.Contains("无法") || l.Contains("拒绝") || l.Contains("未退出"))
            {
                view.SetFailed(ShortText(line.TrimStart(' ', '✗', '•'), 52), "失败");
            }
            else if (l.Contains("✓") || l.Contains("已结束") || l.Contains("已关闭") || l.Contains("已停止") || l.Contains("已退出") || l.Contains("成功"))
            {
                string method = l.Contains("强制") || l.Contains("终止") ? "强制结束" : (l.Contains("服务") ? "停止服务" : "温和关闭");
                view.SetSuccess(method, "已结束");
            }
            else if (view.State != "success" && view.State != "failed")
            {
                view.SetRunning("正在处理…");
                TxtReleaseOverlayPhaseSafe();
            }
        }
        int done = _currentReleaseStepViews.Count(v => v.State == "success" || v.State == "failed" || v.State == "skipped");
        TxtReleaseOverlayCounter.Text = $"{Math.Min(done, _currentReleaseStepViews.Count)} / {_currentReleaseStepViews.Count}";
    }

    private void TxtReleaseOverlayPhaseSafe()
    {
        if (TxtReleasePhase.Text.Length == 0) TxtReleasePhase.Text = "正在处理占用进程…";
    }

    private async void ReleaseOverlayDone_Click(object sender, RoutedEventArgs e)
    {
        if (_isReleasing) return;
        ReleaseOverlay.Visibility = Visibility.Collapsed;
        var outcome = _pendingReleaseOutcome;
        _pendingReleaseOutcome = null;
        if (outcome != null)
        {
            ApplyReleaseDiagnosis(outcome.FinalDiagnosis);
            ShowReleaseBanner(outcome.FullyReleased ? "success" : "warn", outcome.Summary);
        }
        else
        {
            await RunReleaseDiagnosisAsync();
        }
    }

    private async void UpdateRescue_Click(object sender, RoutedEventArgs e)
    {
        if (_isUpdating) return;
        var hit = _failedUpdateItems.FirstOrDefault(i => GetReleasePath(i).Length > 0);
        if (hit == null) return;
        string path = GetReleasePath(hit);
        UpdateOverlay.Visibility = Visibility.Collapsed;
        NavRelease.IsChecked = true;
        ReleaseQueryBox.Text = path;
        await RunReleaseDiagnosisAsync();
    }

    // ==================== 外设电量 ====================

    private async void RefreshBatteryData(bool silent)
    {
        if (!_batteryUiReady || BatteryListPanel == null) return;
        if (_batteryBusy) return;
        _batteryBusy = true;
        try
        {
            int threshold = Math.Clamp(_settings.LowBatteryThreshold, 0, 50);
            PeripheralSnapshot snap;
            try { snap = await Task.Run(() => PeripheralBatteryService.Load(threshold)); }
            catch (Exception ex)
            {
                snap = new PeripheralSnapshot { LowThreshold = threshold, SourceName = "Maxxing 原生 HID 直读", ErrorNote = "读取外设电量失败：" + ex.Message };
            }
            ApplyBatterySnapshot(snap, threshold);
        }
        finally { _batteryBusy = false; }
    }

    private void ApplyBatterySnapshot(PeripheralSnapshot snap, int threshold)
    {
        _batterySnap = snap;
        if (NavBatteryCount != null) NavBatteryCount.Text = snap.Devices.Count.ToString();
        string updated = snap.DataUpdated?.ToString("MM-dd HH:mm:ss") ?? snap.ScanTime.ToString("HH:mm:ss");
        string historyNote = snap.ImportedLegacy ? " · 首次运行时导入过 BatteryHub 留下的旧采样，之后全部由 Maxxing 自己记录" : "";
        if (snap.Available)
        {
            TxtBatterySummary.Text = snap.Summary;
            BatteryInfoHint.ToolTip = $"每 30 秒查询一次，历史保留 30 天。\n{snap.SourceName} · {snap.TotalDrivers} 个驱动（品牌协议 {snap.VendorDrivers} 个）· 本轮 {snap.PollMs} 毫秒{historyNote}";
            TxtBatteryUpdated.Text = $"更新于 {updated} · 历史 {snap.HistoryPoints} 条";
            BatteryListPanel.Visibility = Visibility.Visible;
            BatteryEmptyPanel.Visibility = Visibility.Collapsed;
            RenderBatteryCards(snap);
            if (threshold > 0 && snap.LowCount > 0)
            {
                var low = snap.LowDevices.Take(3).Select(d => $"{d.Title}（{d.Percent}%）");
                string rest = snap.LowCount > 3 ? $" 等 {snap.LowCount} 个设备" : "";
                TxtBatteryLowText.Text = $"{string.Join("、", low)}{rest} 电量已低于 {threshold}%，建议尽快充电。";
                BatteryLowBanner.Visibility = Visibility.Visible;
            }
            else BatteryLowBanner.Visibility = Visibility.Collapsed;
        }
        else
        {
            TxtBatterySummary.Text = "尚未发现外设电量数据";
            BatteryInfoHint.ToolTip = $"每 30 秒查询一次，历史保留 30 天。\n{snap.SourceName} · {snap.TotalDrivers} 个驱动（品牌协议 {snap.VendorDrivers} 个）· 本轮 {snap.PollMs} 毫秒{historyNote}";
            TxtBatteryUpdated.Text = $"更新于 {snap.ScanTime:HH:mm:ss}";
            TxtBatteryEmptySub.Text = snap.ErrorNote.Length > 0 ? snap.ErrorNote : "这一轮没有读到任何外设电量。";
            BatteryListPanel.Visibility = Visibility.Collapsed;
            BatteryListPanel.Children.Clear();
            BatteryEmptyPanel.Visibility = Visibility.Visible;
            BatteryLowBanner.Visibility = Visibility.Collapsed;
        }
        UpdateBatteryCapsule(snap);
        ShowPendingBatteryAlerts();
    }

    private Popup? _batteryThresholdPopup;
    private static readonly int[] BatteryThresholdChoices = { 0, 5, 10, 15, 20, 25, 30, 35, 40 };

    private void UpdateBatteryThresholdButton()
    {
        if (BtnBatteryThreshold == null) return;
        int v = Math.Clamp(_settings.LowBatteryThreshold, 0, 50);
        BtnBatteryThreshold.Content = v <= 0 ? "低电提醒 已关闭" : $"低电提醒 {v}%";
    }

    private void BatteryThreshold_Click(object sender, RoutedEventArgs e)
    {
        if (!_batteryUiReady || BtnBatteryThreshold == null) return;
        if (_batteryThresholdPopup != null)
        {
            _batteryThresholdPopup.IsOpen = false;
            return;
        }
        int cur = Math.Clamp(_settings.LowBatteryThreshold, 0, 50);
        var panel = new StackPanel();
        foreach (int v in BatteryThresholdChoices)
        {
            bool on = v == cur;
            var btn = new Button
            {
                Content = v <= 0 ? "关闭低电提醒" : $"低于 {v}% 提醒",
                HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(14, 8, 24, 8),
                FontSize = 13.5, Cursor = Cursors.Hand, BorderThickness = new Thickness(0),
                Background = on ? new SolidColorBrush(Color.FromRgb(232, 240, 255)) : Brushes.Transparent,
                Foreground = on ? new SolidColorBrush(Color.FromRgb(30, 82, 214)) : new SolidColorBrush(Color.FromRgb(51, 65, 94)),
                FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal,
            };
            int val = v;
            btn.Click += (_, _) =>
            {
                if (_batteryThresholdPopup != null) _batteryThresholdPopup.IsOpen = false;
                SetBatteryThreshold(val);
            };
            panel.Children.Add(btn);
        }
        var popup = new Popup
        {
            PlacementTarget = BtnBatteryThreshold, Placement = PlacementMode.Bottom, StaysOpen = false,
            AllowsTransparency = true, VerticalOffset = 6,
            Child = new Border
            {
                Background = Brushes.White, CornerRadius = new CornerRadius(14), Padding = new Thickness(6),
                BorderBrush = new SolidColorBrush(Color.FromArgb(30, 30, 50, 90)), BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Opacity = 0.18, Color = Color.FromRgb(20, 30, 60) },
                Child = panel,
            }
        };
        popup.Closed += (_, _) => { if (ReferenceEquals(_batteryThresholdPopup, popup)) _batteryThresholdPopup = null; };
        _batteryThresholdPopup = popup;
        popup.IsOpen = true;
    }

    private void SetBatteryThreshold(int v)
    {
        if (_settings.LowBatteryThreshold == v) return;
        _settings.LowBatteryThreshold = v;
        Storage.SaveSettings(_settings);
        BatteryAlerts.ResetAll();
        if (v == 0) BatteryLowBanner.Visibility = Visibility.Collapsed;
        UpdateBatteryThresholdButton();
        RefreshBatteryData(silent: true);
    }

    private void ShowPendingBatteryAlerts()
    {
        foreach (var a in PeripheralBatteryService.DrainAlerts()) _batteryAlertQueue.Enqueue(a);
        ShowNextBatteryAlert();
    }

    private void ShowNextBatteryAlert()
    {
        if (_batteryToast != null || _batteryAlertQueue.Count == 0) return;
        var a = _batteryAlertQueue.Dequeue();
        Color accent;
        string glyph;
        switch (a.Kind)
        {
            case Services.Battery.BatteryAlertKind.Emergency: accent = Color.FromRgb(255, 92, 104); glyph = "\uE7BA"; break;
            case Services.Battery.BatteryAlertKind.Critical: accent = Color.FromRgb(255, 140, 66); glyph = "\uE7BA"; break;
            case Services.Battery.BatteryAlertKind.Low: accent = Color.FromRgb(255, 190, 84); glyph = "\uE7BA"; break;
            case Services.Battery.BatteryAlertKind.Charged: accent = Color.FromRgb(92, 222, 168); glyph = "\uE930"; break;
            case Services.Battery.BatteryAlertKind.ChargeLimit: accent = Color.FromRgb(120, 178, 255); glyph = "\uE946"; break;
            default: accent = Color.FromRgb(190, 160, 255); glyph = "\uE9D9"; break;
        }
        var toast = new BatteryToastWindow(a.Title, a.Text, accent, glyph);
        toast.Clicked += () =>
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Show();
            Activate();
            NavBattery.IsChecked = true;
        };
        toast.Dismissed += () =>
        {
            if (!ReferenceEquals(_batteryToast, toast)) return;
            _batteryToast = null;
            Dispatcher.BeginInvoke(new Action(ShowNextBatteryAlert));
        };
        _batteryToast = toast;
        toast.Show();
    }

    private void RenderBatteryCards(PeripheralSnapshot snap)
    {
        BatteryListPanel.Children.Clear();
        foreach (var g in PeripheralBrands.BuildGroups(snap.Devices))
            BatteryListPanel.Children.Add(BuildBrandCard(g, snap.LowThreshold));
    }

    private static Border Pill(string text, string bg, string fg, Thickness? margin = null) => new()
    {
        Background = Brush(bg),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(9, 3, 9, 3),
        Margin = margin ?? new Thickness(0),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Brush(fg) }
    };

    private Border BuildBatteryCard(PeripheralDevice d, int threshold)
    {
        var card = new Border { Margin = new Thickness(0, 0, 0, 12), Padding = new Thickness(22, 18, 22, 18) };
        card.SetResourceReference(Border.StyleProperty, "GlassCard");
        var root = new StackPanel();

        bool low = d.Connected && !d.Charging && d.Percent is int pv && pv <= threshold;
        bool disconnected = !d.Connected;
        Color accent = low ? Color.FromRgb(201, 59, 72)
            : d.Charging ? Color.FromRgb(14, 143, 99)
            : disconnected ? Color.FromRgb(127, 140, 166)
            : Color.FromRgb(47, 107, 255);
        var accentBrush = new SolidColorBrush(accent);

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconTile = new Border
        {
            Width = 54, Height = 54, CornerRadius = new CornerRadius(17),
            Background = new SolidColorBrush(low ? Color.FromRgb(253, 232, 234) : Color.FromRgb(232, 240, 255)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "\uE83F", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 23,
                Foreground = accentBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetColumn(iconTile, 0);
        top.Children.Add(iconTile);

        var mid = new StackPanel { Margin = new Thickness(14, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        var heading = new StackPanel { Orientation = Orientation.Horizontal };
        heading.Children.Add(new TextBlock { Text = d.Name, FontSize = 19, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        heading.Children.Add(Pill(d.KindLabel, "#E8F0FF", "#1E52D6", new Thickness(10, 0, 0, 0)));
        if (d.Low || low) heading.Children.Add(Pill("电量偏低", "#FDE8EA", "#C93B48", new Thickness(8, 0, 0, 0)));
        if (d.Charging) heading.Children.Add(Pill("充电中", "#E2F6EE", "#0E8F63", new Thickness(8, 0, 0, 0)));
        if (!d.Connected) heading.Children.Add(Pill("未连接", "#EEF1F6", "#5F6E8C", new Thickness(8, 0, 0, 0)));
        if (d.Asleep && d.Connected) heading.Children.Add(Pill("休眠中", "#FFF1D9", "#B86E00", new Thickness(8, 0, 0, 0)));
        mid.Children.Add(heading);
        mid.Children.Add(new TextBlock
        {
            Text = d.StatusLine.Length > 0 ? d.StatusLine : "连接方式未知",
            FontSize = 13.5, Foreground = Brush("#5F6E8C"), Margin = new Thickness(0, 5, 0, 0)
        });
        Grid.SetColumn(mid, 1);
        top.Children.Add(mid);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(new TextBlock
        {
            Text = d.PercentText, FontSize = 40, FontWeight = FontWeights.Bold,
            Foreground = accentBrush, VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(right, 2);
        top.Children.Add(right);
        root.Children.Add(top);

        // 电量进度条（Grid 星号列自适应宽度）
        int pct = disconnected ? 0 : d.SafePercent;
        var track = new Border
        {
            Height = 10, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(Color.FromRgb(223, 230, 242)),
            Margin = new Thickness(0, 14, 0, 0), ClipToBounds = true
        };
        var barGrid = new Grid();
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(pct == 0 ? 0.01 : pct, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, 100 - pct), GridUnitType.Star) });
        var fill = new Border { CornerRadius = new CornerRadius(5), Background = accentBrush };
        Grid.SetColumn(fill, 0);
        barGrid.Children.Add(fill);
        track.Child = barGrid;
        root.Children.Add(track);

        var h24 = d.Last24h;
        var h7 = d.Last7d;
        var charts = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var c24 = BuildTrendPanel("最近 24 小时", h24, d.HistorySummary24h, Color.FromRgb(47, 107, 255));
        var c7 = BuildTrendPanel("最近 7 天", h7, d.HistorySummary7d, Color.FromRgb(14, 143, 99));
        Grid.SetColumn(c24, 0);
        Grid.SetColumn(c7, 2);
        charts.Children.Add(c24);
        charts.Children.Add(c7);
        root.Children.Add(charts);

        if (!string.IsNullOrEmpty(d.LastChargeText))
        {
            root.Children.Add(new TextBlock
            {
                Text = d.LastChargeText + " · 记录来自本机充电历史", FontSize = 12.5,
                Foreground = Brush("#7F8CA6"), Margin = new Thickness(2, 8, 0, 0)
            });
        }
        card.Child = root;
        return card;
    }

    // ==================== 占用哨兵 ====================

    private void InitGuard()
    {
        if (GuardToggle == null) return;
        GuardToggle.IsChecked = _settings.OccupancyGuardEnabled;
        RenderGuardPaths();
    }

    private void RenderGuardPaths()
    {
        if (GuardPathPanel == null) return;
        GuardPathPanel.Children.Clear();
        if (_settings.OccupancyGuardPaths.Count == 0)
        {
            GuardPathPanel.Children.Add(new TextBlock
            {
                Text = "还没有守护路径。添加一个常被占用的安装目录后，Maxxing 会在后台检查。",
                FontSize = 13, Foreground = Brush("#8A97AD"), Margin = new Thickness(0, 2, 0, 0)
            });
            return;
        }
        foreach (var path in _settings.OccupancyGuardPaths.ToList())
        {
            var chip = new Border
            {
                CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Color.FromRgb(238, 241, 246)),
                Padding = new Thickness(10, 5, 6, 5), Margin = new Thickness(0, 0, 8, 8)
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock
            {
                Text = System.IO.Path.GetFileName(path.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : path,
                FontSize = 12.5, Foreground = Brush("#4E5D7A"), VerticalAlignment = VerticalAlignment.Center,
                ToolTip = path, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis
            });
            var del = new Button
            {
                Content = "×", FontSize = 14, Width = 20, Height = 20, Margin = new Thickness(6, 0, 0, 0),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Foreground = Brush("#8A97AD"), Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "移除"
            };
            del.Click += (_, _) =>
            {
                _settings.OccupancyGuardPaths.Remove(path);
                OccupancyGuard.Forget(path);
                Storage.SaveSettings(_settings);
                RenderGuardPaths();
            };
            row.Children.Add(del);
            chip.Child = row;
            GuardPathPanel.Children.Add(chip);
        }
    }

    private void GuardToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loaded) return;
        _settings.OccupancyGuardEnabled = GuardToggle.IsChecked == true;
        Storage.SaveSettings(_settings);
        if (_settings.OccupancyGuardEnabled && _settings.OccupancyGuardPaths.Count == 0)
            Dialogs.AppDialog.Info(this, "还没有守护路径", "先添加一个常被占用的文件夹或文件，Maxxing 会在后台检查。");
    }

    private void GuardAddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "选择要守护的文件夹", Multiselect = false };
        if (dlg.ShowDialog(this) != true) return;
        AddGuardPath(dlg.FolderName);
    }

    private void GuardAddFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "选择要守护的文件", CheckFileExists = true };
        if (dlg.ShowDialog(this) != true) return;
        AddGuardPath(dlg.FileName);
    }

    private void AddGuardPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (_settings.OccupancyGuardPaths.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)))
        {
            Dialogs.AppDialog.Info(this, "已经在清单里", "这个位置已经在守护清单里了。");
            return;
        }
        _settings.OccupancyGuardPaths.Add(path);
        _settings.OccupancyGuardEnabled = true;
        GuardToggle.IsChecked = true;
        Storage.SaveSettings(_settings);
        RenderGuardPaths();
    }

    private async Task GuardTickAsync()
    {
        if (!_loaded || _guardBusy || !_settings.OccupancyGuardEnabled) return;
        if (_settings.OccupancyGuardPaths.Count == 0) return;
        if (_toast != null) return;
        _guardBusy = true;
        try
        {
            var hit = await OccupancyGuard.ScanAsync(_settings.OccupancyGuardPaths);
            if (hit == null) return;
            ShowGuardToast(hit);
        }
        catch { }
        finally { _guardBusy = false; }
    }

    private void ShowGuardToast(GuardHit hit)
    {
        try { _toast?.Close(); } catch { }
        var toast = new OccupancyToastWindow(hit.Path, hit.Items.Count, hit.Items.Select(i => i.Name), OccupancyService.IsAdministrator());
        toast.ReleaseRequested += async () =>
        {
            var targets = hit.Items.Where(i => i.Risk != OccupancyRisk.Protected).ToList();
            if (targets.Count == 0) return;
            NavRelease.IsChecked = true;
            ReleaseQueryBox.Text = hit.Path;
            await ReleaseOneClickAsync(hit.Path, targets);
        };
        toast.OpenDetails += () =>
        {
            NavRelease.IsChecked = true;
            ReleaseQueryBox.Text = hit.Path;
            ReleaseDiagnose_Click(this, new RoutedEventArgs());
        };
        toast.Dismissed += () => { if (ReferenceEquals(_toast, toast)) _toast = null; };
        _toast = toast;
        toast.Show();
    }

    private async Task ReleaseOneClickAsync(string query, List<OccupierItem> targets)
    {
        try
        {
            var outcome = await OccupancyService.ReleaseAsync(query, targets, _ => { });
            ReleaseDiagnose_Click(this, new RoutedEventArgs());
            if (outcome.FullyReleased)
                Dialogs.AppDialog.Success(this, "占用已解除", "可以继续删除或更新了。");
            else if (!string.IsNullOrWhiteSpace(outcome.Summary))
                Dialogs.AppDialog.Warn(this, "还有占用没解除", outcome.Summary);
        }
        catch (Exception ex)
        {
            Dialogs.AppDialog.Warn(this, "解除占用失败", ex.Message);
        }
    }

    // ==================== 使用时长 ====================

    private void TimeRange_Checked(object sender, RoutedEventArgs e)
    {
        if (PageTimeUse == null || !IsLoaded) return;
        ApplyTimeRange();
        RefreshTimeUsePage();
    }

    private void ApplyTimeRange()
    {
        var weekStart = DateTime.Today.AddDays(-(((int)DateTime.Today.DayOfWeek + 6) % 7));
        if (TimeRangeWeek.IsChecked == true) { _timeFrom = weekStart; _timeTo = DateTime.Today; }
        else if (TimeRangeAll.IsChecked == true)
        {
            var cov = UsageTimeService.Coverage();
            _timeFrom = cov.First ?? DateTime.Today;
            _timeTo = DateTime.Today;
        }
        else { _timeFrom = DateTime.Today; _timeTo = DateTime.Today; }
        _timeRangeReady = true;
    }

    private void RefreshTimeUsePage()
    {
        if (!_timeRangeReady) ApplyTimeRange();
        var from = _timeFrom;
        var to = _timeTo;
        var all = UsageTimeService.Aggregate(from, to);
        double total = all.Sum(a => a.Seconds);
        int dayCount = Math.Max(1, (int)(to.Date - from.Date).TotalDays + 1);

        TimeLiveText.Text = UsageTimeService.Enabled ? "正在记录" : "记录已暂停";
        if (TimePauseButton != null) TimePauseButton.Content = UsageTimeService.Enabled ? "暂停记录" : "继续记录";
        TimeLiveChip.Background = new SolidColorBrush(UsageTimeService.Enabled ? Color.FromRgb(230, 246, 239) : Color.FromRgb(238, 241, 246));

        // 四块概览
        TimeStatPanel.Children.Clear();
        string topName = all.Count > 0 ? all[0].Name : "—";
        var categories = all.GroupBy(a => a.Category).Select(g => (Name: g.Key, Seconds: g.Sum(x => x.Seconds))).OrderByDescending(g => g.Seconds).ToList();
        string topCategory = categories.Count > 0 ? $"{categories[0].Name} {(total > 0 ? categories[0].Seconds / total * 100 : 0):0}%" : "—";
        TimeStatPanel.Children.Add(TimeStatTile("区间总时长", UsageTimeService.FormatDuration(total), $"{from:MM-dd} — {to:MM-dd}"));
        TimeStatPanel.Children.Add(TimeStatTile("日均", UsageTimeService.FormatDuration(total / dayCount), $"记录 {dayCount} 天"));
        TimeStatPanel.Children.Add(TimeStatTile("用过的应用", $"{all.Count}", all.Count > 0 ? $"最久：{topName}" : "还没有记录"));
        TimeStatPanel.Children.Add(TimeStatTile("主要类别", topCategory, "按前台时间归类"));

        // 排行
        TimeRankPanel.Children.Clear();
        TimeRankHint.Text = total > 0 ? $"合计 {UsageTimeService.FormatDuration(total)}" : "";
        var top = all.Take(10).ToList();
        if (top.Count == 0)
        {
            TimeRankPanel.Children.Add(new Border
            {
                Style = (Style)FindResource("GlassCard"), Padding = new Thickness(20, 22, 20, 22),
                Child = new TextBlock { Text = "还没攒到数据。保持 Maxxing 在后台运行，一会儿这里就有内容了。", FontSize = 14, Foreground = Brush("#7F8CA6") }
            });
        }
        else
        {
            var card = new Border { Style = (Style)FindResource("GlassCard"), Padding = new Thickness(20, 8, 20, 14) };
            var list = new StackPanel();
            double max = top[0].Seconds <= 0 ? 1 : top[0].Seconds;
            for (int i = 0; i < top.Count; i++) list.Children.Add(TimeRankRow(top[i], total, max, i + 1));
            card.Child = list;
            TimeRankPanel.Children.Add(card);
        }

        // 应用热力
        TimeHeatPanel.Children.Clear();
        var heat = all.Take(30).ToList();
        double heatMax = heat.Count > 0 ? Math.Max(1, heat[0].Seconds) : 1;
        foreach (var a in heat) TimeHeatPanel.Children.Add(TimeHeatTile(a, heatMax));
        if (heat.Count == 0) TimeHeatPanel.Children.Add(new TextBlock { Text = "暂无数据", FontSize = 13.5, Foreground = Brush("#8A97AD") });

        // 每小时活跃（只看今天）
        TimeHourPanel.Children.Clear();
        var hours = UsageTimeService.HourTotals(DateTime.Today);
        double hourMax = hours.Length > 0 ? Math.Max(1, hours.Max()) : 1;
        var bars = new Grid { Height = 132 };
        for (int i = 0; i < 24; i++)
        {
            bars.ColumnDefinitions.Add(new ColumnDefinition());
            var col = new Grid();
            col.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            col.RowDefinitions.Add(new RowDefinition { Height = new GridLength(18) });
            double h = Math.Max(2, hours[i] / hourMax * 96);
            var bar = new Border
            {
                Width = 14, Height = h, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Bottom,
                Background = new SolidColorBrush(hours[i] <= 0 ? Color.FromRgb(232, 236, 244) : Color.FromRgb(47, 107, 255)),
                ToolTip = $"{i:00}:00 — {i + 1:00}:00 · {UsageTimeService.FormatDuration(hours[i])}"
            };
            var holder = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center };
            holder.Children.Add(bar);
            Grid.SetRow(holder, 0);
            col.Children.Add(holder);
            var lbl = new TextBlock
            {
                Text = i % 3 == 0 ? $"{i}" : "", FontSize = 11, Foreground = Brush("#8A97AD"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom
            };
            Grid.SetRow(lbl, 1);
            col.Children.Add(lbl);
            Grid.SetColumn(col, i);
            bars.Children.Add(col);
        }
        TimeHourPanel.Children.Add(bars);
        TimeHourPanel.Children.Add(new TextBlock
        {
            Text = $"今天累计 {UsageTimeService.FormatDuration(hours.Sum())}，柱子按小时累计。",
            FontSize = 12.5, Foreground = Brush("#8A97AD"), Margin = new Thickness(0, 8, 0, 0)
        });

        // 分类
        TimeCategoryPanel.Children.Clear();
        if (categories.Count == 0)
            TimeCategoryPanel.Children.Add(new TextBlock { Text = "暂无数据", FontSize = 13.5, Foreground = Brush("#8A97AD") });
        foreach (var (name, seconds) in categories.Take(7))
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            var label = new TextBlock { Text = name, FontSize = 13.5, Foreground = Brush("#4E5D7A"), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(label, 0);
            row.Children.Add(label);
            var track = new Border { Height = 10, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(Color.FromRgb(232, 236, 244)), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            var barGrid = new Grid();
            double ratio = total <= 0 ? 0 : seconds / total;
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, ratio), GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, 1 - ratio), GridUnitType.Star) });
            var fill = new Border { CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(CategoryColor(name)) };
            Grid.SetColumn(fill, 0);
            barGrid.Children.Add(fill);
            track.Child = barGrid;
            Grid.SetColumn(track, 1);
            row.Children.Add(track);
            var val = new TextBlock
            {
                Text = $"{UsageTimeService.FormatDuration(seconds)} · {ratio * 100:0}%", FontSize = 12.5,
                Foreground = Brush("#5F6E8C"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(val, 2);
            row.Children.Add(val);
            TimeCategoryPanel.Children.Add(row);
        }
    }

    private Border TimeStatTile(string title, string value, string hint)
    {
        var card = new Border { Style = (Style)FindResource("StatCard"), Margin = new Thickness(0, 0, 12, 0), Padding = new Thickness(18, 16, 18, 14) };
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = title, FontSize = 12.5, Foreground = Brush("#7F8CA6") });
        sp.Children.Add(new TextBlock { Text = value, FontSize = 24, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 8, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        sp.Children.Add(new TextBlock { Text = hint, FontSize = 11.5, Foreground = Brush("#8A97AD"), Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        card.Child = sp;
        return card;
    }

    private UIElement TimeRankRow(UsageAggregate a, double total, double max, int index)
    {
        var grid = new Grid { Margin = new Thickness(0, 9, 0, 3) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });

        var rank = new TextBlock { Text = index.ToString(), FontSize = 12.5, Foreground = Brush("#9AA6BA"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(rank, 0);
        grid.Children.Add(rank);

        var tile = new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(Color.FromArgb(22, 47, 107, 255)), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = Initial(a.Name), FontSize = 13, FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(30, 82, 214)),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetColumn(tile, 1);
        grid.Children.Add(tile);

        var mid = new StackPanel { Margin = new Thickness(10, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        var nameLine = new StackPanel { Orientation = Orientation.Horizontal };
        nameLine.Children.Add(new TextBlock { Text = a.Name, FontSize = 14.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 320 });
        nameLine.Children.Add(Pill(a.Category, "#EEF1F6", "#4E5D7A", new Thickness(8, 0, 0, 0)));
        mid.Children.Add(nameLine);
        var track = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromRgb(232, 236, 244)), Margin = new Thickness(0, 6, 0, 0) };
        var barGrid = new Grid();
        double ratio = max <= 0 ? 0 : a.Seconds / max;
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, ratio), GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, 1 - ratio), GridUnitType.Star) });
        var fill = new Border { CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromRgb(47, 107, 255)) };
        Grid.SetColumn(fill, 0);
        barGrid.Children.Add(fill);
        track.Child = barGrid;
        mid.Children.Add(track);
        Grid.SetColumn(mid, 2);
        grid.Children.Add(mid);

        var val = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        val.Children.Add(new TextBlock { Text = a.TimeText, FontSize = 14, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right });
        val.Children.Add(new TextBlock { Text = total <= 0 ? "" : $"{a.Seconds / total * 100:0.0}%", FontSize = 11.5, Foreground = Brush("#8A97AD"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 0) });
        Grid.SetColumn(val, 3);
        grid.Children.Add(val);
        return grid;
    }

    private UIElement TimeHeatTile(UsageAggregate a, double max)
    {
        double ratio = max <= 0 ? 0 : Math.Clamp(a.Seconds / max, 0, 1);
        byte alpha = (byte)(28 + ratio * 200);
        var tile = new Border
        {
            Width = 82, Height = 82, CornerRadius = new CornerRadius(16), Margin = new Thickness(0, 0, 8, 8),
            Background = new SolidColorBrush(Color.FromArgb(alpha, 47, 107, 255)),
            ToolTip = $"{a.Name}\n{a.TimeText} · {a.Category}\n{(a.Path.Length > 0 ? a.Path : a.Exe)}"
        };
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 9, 0) };
        sp.Children.Add(new TextBlock
        {
            Text = a.Name, FontSize = 12, FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(ratio > 0.55 ? Colors.White : Color.FromRgb(30, 46, 74)),
            TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 64
        });
        sp.Children.Add(new TextBlock
        {
            Text = a.TimeText, FontSize = 10.5,
            Foreground = new SolidColorBrush(ratio > 0.55 ? Color.FromArgb(230, 255, 255, 255) : Color.FromRgb(94, 110, 138)),
            Margin = new Thickness(0, 3, 0, 0)
        });
        tile.Child = sp;
        return tile;
    }

    private static string Initial(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";
        var ch = name.Trim()[0];
        return char.IsLetter(ch) ? char.ToUpperInvariant(ch).ToString() : ch.ToString();
    }

    private static Color CategoryColor(string name) => name switch
    {
        "开发" => Color.FromRgb(47, 107, 255),
        "设计" => Color.FromRgb(139, 92, 246),
        "浏览" => Color.FromRgb(14, 143, 99),
        "办公" => Color.FromRgb(230, 145, 56),
        "通讯" => Color.FromRgb(10, 124, 147),
        "娱乐" => Color.FromRgb(219, 68, 120),
        "系统" => Color.FromRgb(120, 132, 156),
        _ => Color.FromRgb(150, 160, 178),
    };

    private void TimePause_Click(object sender, RoutedEventArgs e)
    {
        _settings.UsageTrackingEnabled = !_settings.UsageTrackingEnabled;
        UsageTimeService.Enabled = _settings.UsageTrackingEnabled;
        Storage.SaveSettings(_settings);
        TimePauseButton.Content = _settings.UsageTrackingEnabled ? "暂停记录" : "继续记录";
        RefreshTimeUsePage();
    }

    private void TimeExport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "导出使用时长",
                FileName = $"Maxxing-使用时长-{DateTime.Now:yyyyMMdd-HHmm}.csv",
                Filter = "CSV 文件|*.csv",
            };
            if (dlg.ShowDialog(this) == true)
            {
                UsageTimeService.ExportCsv(dlg.FileName);
                Dialogs.AppDialog.Success(this, "已导出", "文件位置：\n" + dlg.FileName);
            }
        }
        catch (Exception ex)
        {
            Dialogs.AppDialog.Warn(this, "导出失败", ex.Message);
        }
    }

    private void TimeClear_Click(object sender, RoutedEventArgs e)
    {
        if (!Dialogs.AppDialog.Confirm(this, "清空使用记录", "清空本机记录的使用时长？这一步不可撤销。", "清空", "取消", Dialogs.DialogTone.Warn)) return;
        UsageTimeService.ClearAll();
        RefreshTimeUsePage();
    }

    // ==================== 外设电量：按品牌归组 ====================

    private static readonly Dictionary<PeripheralKind, (string Tint, string Ink)> KindLook = new()
    {
        [PeripheralKind.Headset] = ("#E8EEFF", "#1E52D6"),
        [PeripheralKind.Mouse] = ("#E6F6EF", "#0E8F63"),
        [PeripheralKind.Keyboard] = ("#F2ECFF", "#6D28D9"),
        [PeripheralKind.Controller] = ("#FFF1E2", "#C2691A"),
        [PeripheralKind.Speaker] = ("#E8F6FA", "#0A7C93"),
        [PeripheralKind.Microphone] = ("#FFE9F1", "#C2255C"),
        [PeripheralKind.Phone] = ("#E9F3FF", "#1B6AC9"),
        [PeripheralKind.Other] = ("#EEF1F6", "#5F6E8C"),
    };

    internal static (string Tint, string Ink) KindLookFor(PeripheralKind kind) => KindLook.TryGetValue(kind, out var v) ? v : KindLook[PeripheralKind.Other];

    /// <summary>设备类型的线性图标，24×24 画布，随品牌卡片一起缩放。</summary>
    internal static FrameworkElement KindGlyph(PeripheralKind kind, Color ink)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        var stroke = new SolidColorBrush(ink);
        var fill = new SolidColorBrush(ink);

        void Line(string data, double thickness = 1.7)
        {
            canvas.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(data),
                Stroke = stroke,
                StrokeThickness = thickness,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
            });
        }
        void Solid(string data) => canvas.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse(data), Fill = fill });
        void Ring(double cx, double cy, double r, double thickness = 1.7)
        {
            var e = new Ellipse { Width = r * 2, Height = r * 2, Stroke = stroke, StrokeThickness = thickness };
            Canvas.SetLeft(e, cx - r);
            Canvas.SetTop(e, cy - r);
            canvas.Children.Add(e);
        }
        void Dot(double cx, double cy, double r)
        {
            var e = new Ellipse { Width = r * 2, Height = r * 2, Fill = fill };
            Canvas.SetLeft(e, cx - r);
            Canvas.SetTop(e, cy - r);
            canvas.Children.Add(e);
        }

        switch (kind)
        {
            case PeripheralKind.Headset:
                Line("M4.6 13.4V12a7.4 7.4 0 0 1 14.8 0v1.4");
                Solid("M3.7 12.7h2.4a1.1 1.1 0 0 1 1.1 1.1v5.2a1.1 1.1 0 0 1-1.1 1.1H3.7a1.1 1.1 0 0 1-1.1-1.1v-5.2a1.1 1.1 0 0 1 1.1-1.1z");
                Solid("M17.9 12.7h2.4a1.1 1.1 0 0 1 1.1 1.1v5.2a1.1 1.1 0 0 1-1.1 1.1h-2.4a1.1 1.1 0 0 1-1.1-1.1v-5.2a1.1 1.1 0 0 1 1.1-1.1z");
                break;
            case PeripheralKind.Mouse:
                Line("M12 3.2c3.1 0 5.6 2.5 5.6 5.6v6.3a5.6 5.6 0 0 1-11.2 0V8.8c0-3.1 2.5-5.6 5.6-5.6z");
                Line("M12 3.4v6.3");
                Line("M6.6 9.9h10.8");
                break;
            case PeripheralKind.Keyboard:
                Line("M3.5 6.6h17a1.7 1.7 0 0 1 1.7 1.7v7.4a1.7 1.7 0 0 1-1.7 1.7h-17a1.7 1.7 0 0 1-1.7-1.7V8.3A1.7 1.7 0 0 1 3.5 6.6z");
                Solid("M4.4 9.1h2v1.7h-2z");
                Solid("M7.7 9.1h2v1.7h-2z");
                Solid("M11 9.1h2v1.7h-2z");
                Solid("M14.3 9.1h2v1.7h-2z");
                Solid("M17.6 9.1h2v1.7h-2z");
                Solid("M4.4 12.1h2v1.7h-2z");
                Solid("M7.7 12.1h8.6v1.7H7.7z");
                Solid("M17.6 12.1h2v1.7h-2z");
                break;
            case PeripheralKind.Controller:
                Line("M7.5 8.5h9a4.6 4.6 0 0 1 4.6 4.6v.5c0 2.1-1.7 3.8-3.8 3.8-.9 0-1.7-.3-2.3-.9l-.9-.8h-4.2l-.9.8c-.6.6-1.4.9-2.3.9-2.1 0-3.8-1.7-3.8-3.8v-.5a4.6 4.6 0 0 1 4.6-4.6z");
                Solid("M8 10.7v1.8H6.2v1.5H8v1.8h1.5v-1.8h1.8v-1.5H9.5v-1.8z");
                Dot(15.7, 11.4, 1.05);
                Dot(17.9, 13.5, 1.05);
                break;
            case PeripheralKind.Speaker:
                Line("M6.3 3.6h11.4a2 2 0 0 1 2 2v12.8a2 2 0 0 1-2 2H6.3a2 2 0 0 1-2-2V5.6a2 2 0 0 1 2-2z");
                Ring(12, 8.1, 1.7);
                Ring(12, 15.1, 3.4);
                break;
            case PeripheralKind.Microphone:
                Line("M12 3.4a2.6 2.6 0 0 1 2.6 2.6v4.6a2.6 2.6 0 0 1-5.2 0V6a2.6 2.6 0 0 1 2.6-2.6z");
                Line("M5.8 11.4a6.2 6.2 0 0 0 12.4 0");
                Line("M12 17.6v3.2");
                Line("M8.6 20.8h6.8");
                break;
            case PeripheralKind.Phone:
                Line("M8.6 2.8h6.8a1.5 1.5 0 0 1 1.5 1.5v15.4a1.5 1.5 0 0 1-1.5 1.5H8.6a1.5 1.5 0 0 1-1.5-1.5V4.3a1.5 1.5 0 0 1 1.5-1.5z");
                Line("M10.6 18.4h2.8");
                break;
            default:
                Line("M4.2 5.8h15.6a1.7 1.7 0 0 1 1.7 1.7v8.8a1.7 1.7 0 0 1-1.7 1.7H4.2a1.7 1.7 0 0 1-1.7-1.7V7.5a1.7 1.7 0 0 1 1.7-1.7z");
                Line("M8.4 20.6h7.2");
                Line("M12 17.9v2.7");
                break;
        }

        return new Viewbox { Width = 23, Height = 23, Child = canvas, Stretch = Stretch.Uniform };
    }

private Border BuildBrandCard(PeripheralBrands.Group g, int threshold)
    {
        var card = new Border { Margin = new Thickness(0, 0, 0, 12), Padding = new Thickness(22, 18, 22, 16) };
        card.SetResourceReference(Border.StyleProperty, "GlassCard");

        var root = new StackPanel();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 品牌图块：品牌色打底，有官方 logo 就放 logo，没收录的放首字母
        var tileColor = ColorFromHex(g.Color);
        FrameworkElement tileFace = BrandGlyph.Logo(g.Logo, Colors.White, 42) ?? new TextBlock
        {
            Text = BrandGlyph.Initial(g.Mark), Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 30,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var tile = new Border
        {
            Width = 66, Height = 66, CornerRadius = new CornerRadius(18),
            Background = new SolidColorBrush(tileColor),
            VerticalAlignment = VerticalAlignment.Center,
            Child = tileFace
        };
        Grid.SetColumn(tile, 0);
        head.Children.Add(tile);

        var info = new StackPanel { Margin = new Thickness(16, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock { Text = g.Name, FontSize = 20, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        titleRow.Children.Add(Pill(g.CountText, "#EEF1F6", "#4E5D7A", new Thickness(10, 0, 0, 0)));
        if (threshold > 0 && g.HasLow(threshold)) titleRow.Children.Add(Pill("电量偏低", "#FDE8EA", "#C93B48", new Thickness(8, 0, 0, 0)));
        info.Children.Add(titleRow);
        info.Children.Add(new TextBlock
        {
            Text = $"{g.Mark}{(string.Equals(g.Mark, g.Name, StringComparison.OrdinalIgnoreCase) ? "" : " · " + g.Name)} · {g.Devices.Count} 件设备",
            FontSize = 12.5, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 5, 0, 0)
        });
        Grid.SetColumn(info, 1);
        head.Children.Add(info);

        var lowest = g.Devices.Where(d => d.Percent.HasValue).Select(d => d.Percent!.Value).DefaultIfEmpty(-1).Min();
        if (lowest >= 0)
        {
            var low = threshold > 0 && g.HasLow(threshold);
            var stamp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            stamp.Children.Add(new TextBlock
            {
                Text = $"{lowest}%", FontSize = 30, FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(low ? Color.FromRgb(201, 59, 72) : ColorFromHex(g.Color)),
                HorizontalAlignment = HorizontalAlignment.Right
            });
            stamp.Children.Add(new TextBlock
            {
                Text = g.Count > 1 ? "最低电量" : "当前电量", FontSize = 11.5, Foreground = Brush("#8A97AD"),
                HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 0)
            });
            Grid.SetColumn(stamp, 2);
            head.Children.Add(stamp);
        }
        root.Children.Add(head);

        foreach (var d in g.Devices)
            root.Children.Add(BuildDeviceRow(d, threshold));

        card.Child = root;
        return card;
    }

    private UIElement BuildDeviceRow(PeripheralDevice d, int threshold)
    {
        bool low = d.Connected && !d.Charging && threshold > 0 && d.Percent is int pv && pv <= threshold;
        bool offline = !d.Connected;
        bool asleep = d.Asleep;
        Color accent = offline ? Color.FromRgb(127, 140, 166)
            : low ? Color.FromRgb(201, 59, 72)
            : d.Charging ? Color.FromRgb(14, 143, 99)
            : asleep ? Color.FromRgb(150, 162, 184)
            : Color.FromRgb(47, 107, 255);
        var accentBrush = new SolidColorBrush(accent);

        var wrap = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        wrap.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(28, 30, 50, 90)), Margin = new Thickness(0, 0, 0, 12) });

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var look = KindLookFor(d.Kind);
        var badge = new Border
        {
            Width = 42, Height = 42, CornerRadius = new CornerRadius(13),
            Background = new SolidColorBrush(ColorFromHex(look.Tint)), VerticalAlignment = VerticalAlignment.Top,
            Child = KindGlyph(d.Kind, ColorFromHex(look.Ink))
        };
        Grid.SetColumn(badge, 0);
        row.Children.Add(badge);

        var mid = new StackPanel { Margin = new Thickness(13, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        var nameRow = new WrapPanel { Orientation = Orientation.Horizontal };
        nameRow.Children.Add(new TextBlock { Text = d.Title, FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 2) });
        nameRow.Children.Add(Pill(d.KindLabel, look.Tint, look.Ink, new Thickness(8, 0, 0, 0)));
        if (d.Charging && !d.Full) nameRow.Children.Add(Pill("充电中", "#E2F6EE", "#0E8F63", new Thickness(7, 0, 0, 0)));
        if (d.Full) nameRow.Children.Add(Pill("已充满", "#E2F6EE", "#0E8F63", new Thickness(7, 0, 0, 0)));
        if (low) nameRow.Children.Add(Pill("该充电了", "#FDE8EA", "#C93B48", new Thickness(7, 0, 0, 0)));
        if (offline) nameRow.Children.Add(Pill("未连接", "#EEF1F6", "#5F6E8C", new Thickness(7, 0, 0, 0)));
        else if (asleep) nameRow.Children.Add(Pill("休眠中", "#FFF1D9", "#B86E00", new Thickness(7, 0, 0, 0)));
        mid.Children.Add(nameRow);

        string line2;
        if (asleep)
        {
            var parts = new List<string>();
            if (d.Via.Length > 0) parts.Add(d.Via);
            parts.Add(d.LastKnownAt.HasValue ? $"最后已知 {d.PercentText} · {d.LastKnownAt.Value:MM-dd HH:mm}（休眠中，唤醒后更新）" : "休眠中，这台设备还没有读到过电量");
            if (d.Detail.Length > 0) parts.Add(d.Detail);
            line2 = string.Join(" · ", parts);
        }
        else if (offline)
        {
            var parts = new List<string>();
            if (d.Via.Length > 0) parts.Add(d.Via);
            parts.Add("未连接");
            if (d.LastKnownAt.HasValue) parts.Add($"上次读到 {d.PercentText} · {d.LastKnownAt.Value:MM-dd HH:mm}");
            if (d.Detail.Length > 0) parts.Add(d.Detail);
            line2 = string.Join(" · ", parts);
        }
        else
        {
            var parts = new List<string>();
            if (d.StatusLine.Length > 0) parts.Add(d.StatusLine);
            if (d.LastKnownAt.HasValue && d.Percent.HasValue) parts.Add($"读于 {d.LastKnownAt.Value:HH:mm:ss}");
            line2 = string.Join(" · ", parts);
            if (line2.Length == 0) line2 = "连接方式未知";
        }
        mid.Children.Add(new TextBlock
        {
            Text = line2, FontSize = 12.5, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });

        // 分析结果：预计可用 / 充电估计 / 掉电速率 / 电池健康（只显示算得出来的）
        var insightParts = new List<string>();
        if (d.EstimateText.Length > 0) insightParts.Add(d.EstimateText);
        if (d.ChargeText.Length > 0) insightParts.Add(d.ChargeText);
        if (d.DrainText.Length > 0) insightParts.Add(d.DrainText);
        if (d.HealthText.Length > 0) insightParts.Add(d.HealthText);
        if (insightParts.Count > 0)
        {
            mid.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", insightParts), FontSize = 12.5, Foreground = Brush("#33415E"),
                Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap
            });
        }

        // 分部件电量（左耳 / 右耳 / 充电盒等）
        if (d.HasComponents)
        {
            var chips = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            foreach (var c in d.Components)
            {
                bool cLow = threshold > 0 && c.Percent >= 0 && c.Percent <= threshold && !c.Charging;
                string pctText = c.Percent >= 0 ? $"{c.Percent}%" : "—";
                if (c.Charging) pctText += " 充电中";
                chips.Children.Add(Pill($"{c.Label} {pctText}", cLow ? "#FDE8EA" : "#EEF3FC", cLow ? "#C93B48" : "#31508F", new Thickness(0, 0, 6, 4)));
            }
            mid.Children.Add(chips);
        }
        Grid.SetColumn(mid, 1);
        row.Children.Add(mid);

        var pctStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        pctStack.Children.Add(new TextBlock { Text = d.PercentText, FontSize = 26, FontWeight = FontWeights.Bold, Foreground = accentBrush, HorizontalAlignment = HorizontalAlignment.Right });
        pctStack.Children.Add(new TextBlock
        {
            Text = d.PercentCaption, FontSize = 11.5, Foreground = Brush("#8A97AD"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 1, 0, 0)
        });
        Grid.SetColumn(pctStack, 2);
        row.Children.Add(pctStack);
        wrap.Children.Add(row);

        // 24 小时迷你曲线（真实采样，不够两点就说明还在攒）
        var samples = d.Last24h;
        var chartBorder = new Border
        {
            Height = 44, CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Color.FromArgb(18, 47, 107, 255)),
            Margin = new Thickness(55, 10, 0, 0), Padding = new Thickness(8, 4, 8, 4), ClipToBounds = true
        };
        var chartGrid = new Grid();
        var canvas = new Canvas { ClipToBounds = true, Background = Brushes.Transparent };
        chartGrid.Children.Add(canvas);
        if (samples.Count < 2)
        {
            chartGrid.Children.Add(new TextBlock
            {
                Text = "24 小时曲线还在攒采样（一般每 30 分钟记一条，充电或电量变化时提前记）", FontSize = 11.5,
                Foreground = Brush("#8A97AD"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        canvas.SizeChanged += (_, _) => DrawSparkline(canvas, samples, accent);
        chartBorder.Child = chartGrid;
        wrap.Children.Add(chartBorder);

        int pct = d.Connected || d.Percent.HasValue ? d.SafePercent : 0;
        var track = new Border
        {
            Height = 8, CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(Color.FromRgb(226, 232, 242)),
            Margin = new Thickness(55, 10, 0, 0), ClipToBounds = true
        };
        var barGrid = new Grid();
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(pct == 0 ? 0.01 : pct, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, 100 - pct), GridUnitType.Star) });
        var fill = new Border { CornerRadius = new CornerRadius(4), Background = accentBrush };
        Grid.SetColumn(fill, 0);
        barGrid.Children.Add(fill);
        track.Child = barGrid;
        wrap.Children.Add(track);

        // 底行：来源驱动 + 上次充电，右侧“历史记录”
        var foot = new Grid { Margin = new Thickness(55, 9, 0, 0) };
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var footParts = new List<string>();
        if (d.SourceLine.Length > 0) footParts.Add(d.SourceLine);
        if (d.LastChargeText.Length > 0) footParts.Add(d.LastChargeText);
        foot.Children.Add(new TextBlock
        {
            Text = string.Join(" · ", footParts), FontSize = 12, Foreground = Brush("#8A97AD"), VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 10, 0),
            ToolTip = string.Join("\n", footParts)
        });
        var hist = new Button
        {
            Content = d.ChargeSessions.Count > 0 ? $"历史与充电记录（{d.ChargeSessions.Count}）" : "历史记录",
            FontSize = 12.5, Padding = new Thickness(10, 4, 10, 4), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center
        };
        hist.SetResourceReference(Button.StyleProperty, "SmallGhostButton");
        hist.Click += (_, _) => OpenBatteryHistory(d);
        Grid.SetColumn(hist, 1);
        foot.Children.Add(hist);
        wrap.Children.Add(foot);
        return wrap;
    }

    private void OpenBatteryHistory(PeripheralDevice d)
    {
        try
        {
            var win = new BatteryHistoryWindow(d, () => RefreshBatteryData(silent: true)) { Owner = this };
            win.ShowDialog();
            RefreshBatteryData(silent: true);
        }
        catch (Exception ex)
        {
            ShowBatteryBanner(false, "打开历史窗口失败：" + ex.Message);
        }
    }

    private void BatteryClearHistory_Click(object sender, RoutedEventArgs e)
    {
        if (!Dialogs.AppDialog.Confirm(this, "清除电量历史", "清除本机全部外设的电量采样、充电记录和提醒状态？设备当前读数不受影响，但历史曲线会清空。", "清除", "取消", Dialogs.DialogTone.Warn)) return;
        BatteryStore.ClearAll();
        BatteryCharges.ClearAll();
        BatteryAlerts.ResetAll();
        RefreshBatteryData(silent: true);
        ShowBatteryBanner(true, "已清除本机全部电量历史与充电记录。");
    }

    // ==================== 关于与自更新检查 ====================

    private const string RepoUrl = "https://github.com/bdjiaoksjs1/Maxxing";

    private static string CurrentVersionText
    {
        get
        {
            var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version ?? new Version(2, 6, 0);
            return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        }
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e) => await CheckSelfUpdateAsync();

    private async Task CheckSelfUpdateAsync()
    {
        if (BtnCheckUpdate == null) return;
        BtnCheckUpdate.IsEnabled = false;
        TxtUpdateCheckStatus.Text = "正在查询 GitHub…";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Maxxing/" + CurrentVersionText);
            string json = await http.GetStringAsync(RepoUrl.Replace("github.com", "api.github.com/repos") + "/releases/latest");
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            string tag = doc.RootElement.TryGetProperty("tag_name", out var tagEl) ? (tagEl.GetString() ?? "") : "";
            string url = doc.RootElement.TryGetProperty("html_url", out var urlEl) ? (urlEl.GetString() ?? RepoUrl + "/releases") : RepoUrl + "/releases";
            string clean = tag.TrimStart('v', 'V');
            var current = Version.TryParse(CurrentVersionText, out var cv) ? cv : new Version(2, 6, 0);
            var latest = Version.TryParse(clean, out var lv) ? lv : current;

            if (latest > current)
            {
                TxtUpdateCheckStatus.Text = $"有新版本 {tag}";
                if (Dialogs.AppDialog.Confirm(this, "发现新版本", $"最新版本 {tag}，当前 {CurrentVersionText}。现在打开下载页？", "打开下载页", "稍后", Dialogs.DialogTone.Info))
                {
                    OpenUrl(url);
                }
            }
            else
            {
                TxtUpdateCheckStatus.Text = $"已是最新（{CurrentVersionText}）";
                Dialogs.AppDialog.Success(this, "检查更新", $"已经是最新版本 {CurrentVersionText}。");
            }
        }
        catch (Exception ex)
        {
            TxtUpdateCheckStatus.Text = "检查失败，可稍后重试";
            Dialogs.AppDialog.Warn(this, "检查更新失败", ex.Message + "\n可以直接打开仓库的 Releases 页查看。");
        }
        finally
        {
            BtnCheckUpdate.IsEnabled = true;
        }
    }

    private void OpenGitHub_Click(object sender, RoutedEventArgs e) => OpenUrl(RepoUrl);
    private void OpenReleases_Click(object sender, RoutedEventArgs e) => OpenUrl(RepoUrl + "/releases");
    private void OpenIssues_Click(object sender, RoutedEventArgs e) => OpenUrl(RepoUrl + "/issues");

    private void CopyVersionInfo_Click(object sender, RoutedEventArgs e)
    {
        string info = $"Maxxing {CurrentVersionText} · {Environment.OSVersion.VersionString} · .NET {Environment.Version}";
        try
        {
            Clipboard.SetText(info);
            TxtUpdateCheckStatus.Text = "版本信息已复制";
        }
        catch (Exception ex)
        {
            Dialogs.AppDialog.Warn(this, "复制失败", ex.Message);
        }
    }

    private static Color ColorFromHex(string hex)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex)!; } catch { return Color.FromRgb(47, 107, 255); }
    }

    private Border BuildTrendPanel(string title, List<BatterySample> samples, string summary, Color lineColor)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 10, 14, 9),
            Background = new SolidColorBrush(Color.FromArgb(184, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(102, 255, 255, 255)),
            BorderThickness = new Thickness(1)
        };
        var sp = new StackPanel();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Brush("#33415E") });
        var count = new TextBlock { Text = samples.Count > 0 ? $"{samples.Count} 个采样点" : "暂无采样", FontSize = 12, Foreground = Brush("#7F8CA6") };
        Grid.SetColumn(count, 1);
        head.Children.Add(count);
        sp.Children.Add(head);

        var chartGrid = new Grid { Height = 64, Margin = new Thickness(0, 6, 0, 0), ClipToBounds = true };
        var canvas = new Canvas { Background = Brushes.Transparent, ClipToBounds = true };
        chartGrid.Children.Add(canvas);
        if (samples.Count < 2)
        {
            chartGrid.Children.Add(new TextBlock
            {
                Text = "数据不足，继续采集后会出现曲线", FontSize = 12, Foreground = Brush("#8A97B0"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            });
        }
        canvas.SizeChanged += (_, _) => DrawSparkline(canvas, samples, lineColor);
        sp.Children.Add(chartGrid);
        sp.Children.Add(new TextBlock { Text = summary, FontSize = 12.5, Foreground = Brush("#5F6E8C"), Margin = new Thickness(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap });
        border.Child = sp;
        return border;
    }

    private static void DrawSparkline(Canvas canvas, List<BatterySample> samples, Color lineColor)
    {
        canvas.Children.Clear();
        double w = canvas.ActualWidth, h = canvas.ActualHeight;
        if (w < 20 || h < 12) return;
        var guide = new SolidColorBrush(Color.FromArgb(26, 47, 60, 90));
        for (int i = 1; i <= 3; i++)
        {
            double y = h * i / 4.0;
            canvas.Children.Add(new Line { X1 = 0, Y1 = y, X2 = w, Y2 = y, Stroke = guide, StrokeThickness = 1 });
        }
        if (samples.Count < 2) return;

        DateTime start = samples[0].Time, end = samples[^1].Time;
        double span = Math.Max(1, (end - start).TotalSeconds);
        var linePoints = new PointCollection();
        var areaPoints = new PointCollection();
        foreach (var s in samples)
        {
            double x = Math.Clamp((s.Time - start).TotalSeconds / span, 0, 1) * (w - 4) + 2;
            double y = h - 4 - Math.Clamp(s.Percent, 0, 100) / 100.0 * (h - 8);
            linePoints.Add(new Point(x, y));
            areaPoints.Add(new Point(x, y));
        }
        areaPoints.Add(new Point(linePoints[^1].X, h));
        areaPoints.Add(new Point(linePoints[0].X, h));
        canvas.Children.Add(new Polygon
        {
            Points = areaPoints,
            Fill = new SolidColorBrush(Color.FromArgb(34, lineColor.R, lineColor.G, lineColor.B)),
            StrokeThickness = 0
        });
        canvas.Children.Add(new Polyline
        {
            Points = linePoints,
            Stroke = new SolidColorBrush(lineColor),
            StrokeThickness = 2.4,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        });
        var last = linePoints[^1];
        var dot = new Ellipse
        {
            Width = 7, Height = 7, Fill = new SolidColorBrush(lineColor),
            Stroke = Brushes.White, StrokeThickness = 1.5
        };
        Canvas.SetLeft(dot, last.X - 3.5);
        Canvas.SetTop(dot, last.Y - 3.5);
        canvas.Children.Add(dot);
    }

    private void ShowBatteryBanner(bool success, string text)
    {
        BatteryBanner.Visibility = Visibility.Visible;
        BatteryBannerText.Text = text;
        BatteryBanner.Background = Brush(success ? "#E6F7F0" : "#FFF6E4");
        BatteryBanner.BorderBrush = Brush(success ? "#B7E7D3" : "#F1D9AA");
        BatteryBannerText.Foreground = Brush(success ? "#175E46" : "#7A5208");
        BatteryBannerIcon.Foreground = Brush(success ? "#0E8F63" : "#B86E00");
        BatteryBannerIcon.Text = success ? "\uE930" : "\uE7BA";
    }

    private async void BatteryRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (_batteryBusy) return;
        RefreshBatteryData(silent: true);
        await Task.Delay(50);
        while (_batteryBusy) await Task.Delay(40);
        var snap = _batterySnap;
        ShowBatteryBanner(snap?.Available == true, snap?.Available == true
            ? $"已重新向设备查询（{DateTime.Now:HH:mm:ss}，{snap.TotalDrivers} 个驱动、耗时 {snap.PollMs} 毫秒），页面和任务栏胶囊都同步了。"
            : "查询完成，这一轮仍没有读到任何外设电量，原因写在下方。");
    }

    private void BatteryExport_Click(object sender, RoutedEventArgs e)
    {
        var snap = _batterySnap;
        if (snap == null || !snap.Available)
        {
            ShowBatteryBanner(false, "当前没有可导出的外设电量数据。");
            return;
        }
        try
        {
            string path = PeripheralBatteryService.ExportCsv(snap);
            ShowBatteryBanner(true, $"已导出 CSV（UTF-8 带 BOM，可直接用 Excel 打开）：{path}");
        }
        catch (Exception ex)
        {
            ShowBatteryBanner(false, "导出 CSV 失败：" + ex.Message);
        }
    }

    private void BatteryCapsule_Click(object sender, RoutedEventArgs e)
    {
        if (!_batteryUiReady) return;
        bool on = ChkBatteryCapsule.IsChecked == true;
        _settings.PeripheralCapsuleEnabled = on;
        Storage.SaveSettings(_settings);
        UpdateBatteryCapsule(_batterySnap);
        ShowBatteryBanner(on, on ? "任务栏电量胶囊已开启；点击胶囊可回到本页。" : "任务栏电量胶囊已关闭。");
    }

    private void UpdateBatteryCapsule(PeripheralSnapshot? snap)
    {
        if (_settings.PeripheralCapsuleEnabled && snap != null && snap.Available)
        {
            if (_capsule == null)
            {
                _capsule = new PeripheralCapsuleWindow();
                _capsule.Clicked += () => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                    Show();
                    Activate();
                    NavBattery.IsChecked = true;
                }));
                _capsule.RefreshRequested += () => Dispatcher.BeginInvoke(new Action(() => RefreshBatteryData(silent: true)));
                _capsule.HideRequested += () => Dispatcher.BeginInvoke(new Action(() =>
                {
                    _settings.PeripheralCapsuleEnabled = false;
                    Storage.SaveSettings(_settings);
                    if (ChkBatteryCapsule != null) ChkBatteryCapsule.IsChecked = false;
                    if (_capsule != null && _capsule.IsVisible) _capsule.Hide();
                }));
                _capsule.ExitRequested += () => Dispatcher.BeginInvoke(new Action(Close));
            }
            _capsule.UpdateDevices(snap.Devices, snap.LowThreshold);
            if (!_capsule.IsVisible) _capsule.Show();
        }
        else if (_capsule != null && _capsule.IsVisible)
        {
            _capsule.Hide();
        }
    }

    // ==================== 软件推荐 ====================

    private void RefreshPicksPage()
    {
        try { _picksAll = RecommendationCatalog.BuildAll(); }
        catch (Exception ex) { TxtPicksSummary.Text = "读取推荐列表失败：" + ex.Message; return; }
        BuildPickCategories();
        RenderPicks();
    }

    private void BuildPickCategories()
    {
        var cats = new List<string> { "全部推荐" };
        foreach (var c in _picksAll.Select(a => a.Category).Distinct())
            if (!cats.Contains(c)) cats.Add(c);
        if (!cats.Contains(_pickCategory)) _pickCategory = "全部推荐";
        PickCategoryPanel.Children.Clear();
        foreach (var c in cats)
        {
            var rb = new RadioButton
            {
                Content = c,
                Style = (Style)FindResource("PresetRadio"),
                Margin = new Thickness(0, 0, 8, 8),
                IsChecked = c == _pickCategory,
                Tag = c,
                GroupName = "PickCats",
            };
            rb.Checked += (s, _) =>
            {
                if (s is FrameworkElement fe && fe.Tag is string cat)
                {
                    _pickCategory = cat;
                    RenderPicks();
                }
            };
            PickCategoryPanel.Children.Add(rb);
        }
    }

    private void RenderPicks()
    {
        if (!_picksUiReady || PicksListPanel == null) return;
        var shown = _pickCategory == "全部推荐" ? _picksAll : _picksAll.Where(a => a.Category == _pickCategory).ToList();
        int installed = _picksAll.Count(a => a.IsInstalled);
        TxtPicksSummary.Text = $"共整理 {_picksAll.Count} 款工具 · 本机常见路径检测到 {installed} 款";
        TxtPicksHint.Text = $"当前筛选：{_pickCategory}（{shown.Count} 款）· {DateTime.Now:HH:mm:ss}";
        PicksListPanel.Children.Clear();
        foreach (var app in shown) PicksListPanel.Children.Add(BuildPickCard(app));
    }

    private Border BuildPickCard(RecommendedApp app)
    {
        var card = new Border { Margin = new Thickness(6, 6, 6, 6), Padding = new Thickness(18, 16, 18, 14), MinHeight = 216 };
        card.SetResourceReference(Border.StyleProperty, "GlassCard");

        var root = new StackPanel();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Color accent = ColorFromHex(app.AccentHex);
        var iconSource = app.IsInstalled ? IconService.GetIcon(app.InstalledPath) : null;
        var tile = new Border
        {
            Width = 46, Height = 46, CornerRadius = new CornerRadius(14),
            Background = iconSource != null ? new SolidColorBrush(Color.FromRgb(243, 246, 253)) : new SolidColorBrush(accent),
            Child = iconSource != null
                ? new Image { Source = iconSource, Width = 32, Height = 32, Stretch = Stretch.Uniform }
                : new TextBlock
                {
                    Text = app.Glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 20,
                    Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
        };
        Grid.SetColumn(tile, 0);
        head.Children.Add(tile);

        var titleBox = new StackPanel { Margin = new Thickness(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        titleBox.Children.Add(new TextBlock { Text = app.Name, FontSize = 17, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        titleBox.Children.Add(new TextBlock { Text = app.Category, FontSize = 12, Foreground = Brush("#8A97AD"), Margin = new Thickness(0, 3, 0, 0) });
        Grid.SetColumn(titleBox, 1);
        head.Children.Add(titleBox);

        var state = new Border
        {
            Background = new SolidColorBrush(app.IsInstalled ? Color.FromRgb(226, 246, 238) : Color.FromRgb(238, 241, 246)),
            CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 3, 8, 3), VerticalAlignment = VerticalAlignment.Top
        };
        state.Child = new TextBlock
        {
            Text = app.IsInstalled ? (app.InstalledVersion.Length > 0 ? "v" + app.InstalledVersion : "已装") : "未装",
            FontSize = 11.5, FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(app.IsInstalled ? Color.FromRgb(14, 143, 99) : Color.FromRgb(95, 110, 140))
        };
        Grid.SetColumn(state, 2);
        head.Children.Add(state);
        root.Children.Add(head);

        root.Children.Add(new TextBlock
        {
            Text = app.Tagline, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Brush("#33415E"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0)
        });
        root.Children.Add(new TextBlock
        {
            Text = app.Description, FontSize = 12.5, Foreground = Brush("#5F6E8C"), TextWrapping = TextWrapping.Wrap,
            LineHeight = 19, Margin = new Thickness(0, 5, 0, 0), MaxHeight = 96
        });

        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var btnSite = new Button { Content = "官网", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 6, 6) };
        btnSite.SetResourceReference(Button.StyleProperty, "SmallGhostButton");
        btnSite.Click += (_, _) => OpenUrl(app.OfficialUrl);
        actions.Children.Add(btnSite);
        if (app.WingetId.Length > 0)
        {
            var btnCopy = new Button { Content = "复制安装命令", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 6, 6), ToolTip = app.WingetCommand };
            btnCopy.SetResourceReference(Button.StyleProperty, "SmallGhostButton");
            btnCopy.Click += (_, _) =>
            {
                try { Clipboard.SetText(app.WingetCommand); TxtPicksHint.Text = $"已复制到剪贴板：{app.WingetCommand}"; }
                catch (Exception ex) { TxtPicksHint.Text = "复制失败：" + ex.Message; }
            };
            actions.Children.Add(btnCopy);
        }
        if (app.IsInstalled && app.InstalledPath != null)
        {
            var btnFolder = new Button { Content = "打开目录", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 6, 6) };
            btnFolder.SetResourceReference(Button.StyleProperty, "SmallGhostButton");
            btnFolder.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{app.InstalledPath}\"") { UseShellExecute = true }); }
                catch (Exception ex) { TxtPicksHint.Text = "打开文件夹失败：" + ex.Message; }
            };
            actions.Children.Add(btnFolder);
        }
        root.Children.Add(actions);
        card.Child = root;
        return card;
    }

    private void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { TxtPicksSummary.Text = "打开链接失败：" + ex.Message + " · " + url; }
    }

    private void PicksRefresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshPicksPage();
    }

    // ==================== 桌面布局 ====================

    private void InitDesktopLayout()
    {
        _layouts = DesktopLayoutStore.LoadLayouts();
        ChkLayoutAuto.IsChecked = _settings.DesktopAutoRestore;
        _layoutBaseline = DesktopLayoutStore.LoadAutoBaseline();
        RenderLayoutList();
        _ = UpdateLayoutBaselineAsync(force: true);
    }

    private DesktopLayout? GetRestoreTarget() => _layouts.Count > 0 ? _layouts[0] : _layoutBaseline;

    private async Task UpdateLayoutBaselineAsync(bool force = false)
    {
        if (!_layoutUiReady || _layoutBusy || _layoutRestoring) return;
        if (!force && (DateTime.Now - _lastDisplayChange).TotalSeconds < 4.5) return;
        _layoutBusy = true;
        try
        {
            var r = await Task.Run(() => DesktopLayoutService.ReadIcons());
            _layoutCurrent = r;
            if (r.Success)
            {
                if (_layoutBaseline == null || _layoutBaseline.Icons.Count == 0 || !DesktopLayoutService.SamePositions(_layoutBaseline.Icons, r.Icons))
                {
                    _layoutBaseline = new DesktopLayout
                    {
                        Id = "auto",
                        Name = "自动基线",
                        SavedAt = DateTime.Now,
                        ScreenWidth = r.ScreenWidth,
                        ScreenHeight = r.ScreenHeight,
                        Icons = r.Icons,
                    };
                    DesktopLayoutStore.SaveAutoBaseline(_layoutBaseline);
                }
            }
            if (NavLayout?.IsChecked == true) UpdateLayoutStatusText();
        }
        catch { }
        finally { _layoutBusy = false; }
    }

    private void UpdateLayoutStatusText()
    {
        if (TxtLayoutSummary == null) return;
        if (_layoutCurrent == null) return;
        if (_layoutCurrent.Success)
        {
            TxtLayoutSummary.Text = $"当前桌面：{_layoutCurrent.Icons.Count} 个图标 · {_layoutCurrent.ScreenWidth} × {_layoutCurrent.ScreenHeight}";
            var target = _layouts.FirstOrDefault();
            string targetText = target != null
                ? $"布局「{target.Name}」{target.SavedAt:MM-dd HH:mm} · {target.Icons.Count} 图标"
                : (_layoutBaseline != null ? $"自动基线 {_layoutBaseline.SavedAt:HH:mm} · {_layoutBaseline.Icons.Count} 图标" : "尚无基线");
            TxtLayoutSub.Text = $"最近读取 {DateTime.Now:HH:mm:ss} · 自动恢复：{(_settings.DesktopAutoRestore ? "已开启" : "已关闭")} · 目标：{targetText}";
        }
        else
        {
            TxtLayoutSummary.Text = "读取桌面布局失败";
            TxtLayoutSub.Text = _layoutCurrent.Error;
        }
    }

    private void RefreshLayoutPage()
    {
        if (ChkLayoutAuto != null) ChkLayoutAuto.IsChecked = _settings.DesktopAutoRestore;
        RenderLayoutList();
        UpdateLayoutStatusText();
        if (_layoutCurrent == null) _ = UpdateLayoutBaselineAsync(force: true);
    }

    private void RenderLayoutList()
    {
        if (LayoutListPanel == null) return;
        LayoutListPanel.Children.Clear();
        LayoutEmptyPanel.Visibility = _layouts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtLayoutListTitle.Text = _layouts.Count > 0 ? $"已保存的布局（{_layouts.Count}）" : "已保存的布局";
        foreach (var layout in _layouts) LayoutListPanel.Children.Add(BuildLayoutCard(layout));
    }

    private Border BuildLayoutCard(DesktopLayout layout)
    {
        var card = new Border
        {
            Background = Brush("#B3FFFFFF"), CornerRadius = new CornerRadius(16),
            BorderBrush = Brush("#CCFFFFFF"), BorderThickness = new Thickness(1),
            Padding = new Thickness(18, 16, 18, 14), Margin = new Thickness(6, 6, 6, 6), MinHeight = 168
        };
        var root = new StackPanel();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tile = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(12), Background = Brush("#E2F6EE"),
            Child = new TextBlock
            {
                Text = "\uE8FD", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 18,
                Foreground = Brush("#0E8F63"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetColumn(tile, 0);
        head.Children.Add(tile);

        var mid = new StackPanel { Margin = new Thickness(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        mid.Children.Add(new TextBlock { Text = layout.Name, FontSize = 16, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        mid.Children.Add(new TextBlock { Text = layout.ResolutionText, FontSize = 12, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 3, 0, 0) });
        Grid.SetColumn(mid, 1);
        head.Children.Add(mid);

        var count = new Border { Background = Brush("#EAF1FF"), CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 3, 9, 3), VerticalAlignment = VerticalAlignment.Top };
        count.Child = new TextBlock { Text = $"{layout.Icons.Count} 图标", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Brush("#1E52D6") };
        Grid.SetColumn(count, 2);
        head.Children.Add(count);
        root.Children.Add(head);

        root.Children.Add(new TextBlock
        {
            Text = layout.TimeText, FontSize = 12.5, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 12, 0, 0)
        });

        var right = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        var btnRestore = new Button { Content = "恢复这份布局", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 6, 0) };
        btnRestore.SetResourceReference(Button.StyleProperty, "SmallPrimaryButton");
        btnRestore.Click += async (_, _) => await RestoreLayoutAsync(layout, auto: false);
        right.Children.Add(btnRestore);
        var btnDelete = new Button { Content = "删除", Padding = new Thickness(12, 6, 12, 6) };
        btnDelete.SetResourceReference(Button.StyleProperty, "SmallGhostButton");
        btnDelete.Click += (_, _) =>
        {
            if (!Dialogs.AppDialog.Confirm(this, "删除布局", $"确定删除「{layout.Name}」？\n只删这条保存记录，不会改动当前桌面。", "删除", "取消", Dialogs.DialogTone.Warn)) return;
            _layouts.Remove(layout);
            DesktopLayoutStore.SaveLayouts(_layouts);
            RenderLayoutList();
            UpdateLayoutStatusText();
            ShowLayoutBanner(true, $"已删除布局「{layout.Name}」。");
        };
        right.Children.Add(btnDelete);
        root.Children.Add(right);

        card.Child = root;
        return card;
    }

    private async void LayoutSave_Click(object sender, RoutedEventArgs e)
    {
        if (!_layoutUiReady || _layoutBusy || _layoutRestoring) return;
        _layoutBusy = true;
        try
        {
            var r = await Task.Run(() => DesktopLayoutService.ReadIcons());
            _layoutCurrent = r;
            if (!r.Success)
            {
                ShowLayoutBanner(false, "保存失败：" + r.Error);
                return;
            }
            var layout = new DesktopLayout
            {
                Name = $"布局 {DateTime.Now:MM-dd HH:mm}",
                SavedAt = DateTime.Now,
                ScreenWidth = r.ScreenWidth,
                ScreenHeight = r.ScreenHeight,
                Icons = r.Icons,
            };
            _layouts.Insert(0, layout);
            if (_layouts.Count > 20) _layouts = _layouts.Take(20).ToList();
            DesktopLayoutStore.SaveLayouts(_layouts);
            RenderLayoutList();
            UpdateLayoutStatusText();
            ShowLayoutBanner(true, $"已保存「{layout.Name}」：{r.Icons.Count} 个图标，{r.ScreenWidth} × {r.ScreenHeight}。切换分辨率后会自动以这份布局为目标恢复。");
        }
        catch (Exception ex) { ShowLayoutBanner(false, "保存失败：" + ex.Message); }
        finally { _layoutBusy = false; }
    }

    private async void LayoutRestoreLatest_Click(object sender, RoutedEventArgs e)
    {
        if (!_layoutUiReady || _layoutBusy || _layoutRestoring) return;
        var target = GetRestoreTarget();
        if (target == null)
        {
            ShowLayoutBanner(false, "还没有可恢复的布局，请先点「保存当前布局」。");
            return;
        }
        await RestoreLayoutAsync(target, auto: false);
    }

    private async Task RestoreLayoutAsync(DesktopLayout layout, bool auto)
    {
        if (_layoutBusy || _layoutRestoring) return;
        _layoutRestoring = true;
        try
        {
            ShowLayoutBanner(true, (auto ? "检测到分辨率变化，正在自动还原" : "正在恢复") + $"布局「{layout.Name}」（{layout.Icons.Count} 个图标）…");
            var res = await Task.Run(() => DesktopLayoutService.Restore(layout));
            _lastDisplayChange = DateTime.Now; // 稳定期内不让基线轮询把刚恢复的画面又覆盖掉
            _layoutCurrent = await Task.Run(() => DesktopLayoutService.ReadIcons());
            UpdateLayoutStatusText();
            RenderLayoutList();
            ShowLayoutBanner(res.Success, (auto ? "分辨率变化后已自动恢复：" : "恢复结果：") + res.Message);
        }
        catch (Exception ex) { ShowLayoutBanner(false, "恢复失败：" + ex.Message); }
        finally { _layoutRestoring = false; }
    }

    private void LayoutAuto_Click(object sender, RoutedEventArgs e)
    {
        if (!_layoutUiReady) return;
        bool on = ChkLayoutAuto.IsChecked == true;
        _settings.DesktopAutoRestore = on;
        Storage.SaveSettings(_settings);
        UpdateLayoutStatusText();
        ShowLayoutBanner(on, on ? "已开启自动恢复：切换分辨率并稳定约 1.6 秒后，自动还原最近保存的布局（没有保存过则使用自动基线）。" : "已关闭自动恢复：分辨率变化后迈新不会改动桌面图标。");
    }

    private void OnDisplayChanged()
    {
        if (!_layoutUiReady) return;
        if (_settings.DesktopAutoRestore && GetRestoreTarget() != null)
        {
            _layoutRestoreDelay.Stop();
            _layoutRestoreDelay.Start();
            if (NavLayout?.IsChecked == true) ShowLayoutBanner(true, "检测到分辨率变化，等待桌面稳定后自动还原布局…");
        }
        else
        {
            UpdateLayoutStatusText();
        }
    }

    private void RestoreAfterDisplayChange()
    {
        var target = GetRestoreTarget();
        if (target == null || !_settings.DesktopAutoRestore) return;
        _ = RestoreLayoutAsync(target, auto: true);
    }

    private void ShowLayoutBanner(bool success, string text)
    {
        LayoutBanner.Visibility = Visibility.Visible;
        LayoutBannerText.Text = text;
        LayoutBanner.Background = Brush(success ? "#E6F7F0" : "#FFF6E4");
        LayoutBanner.BorderBrush = Brush(success ? "#B7E7D3" : "#F1D9AA");
        LayoutBannerText.Foreground = Brush(success ? "#175E46" : "#7A5208");
        LayoutBannerIcon.Foreground = Brush(success ? "#0E8F63" : "#B86E00");
        LayoutBannerIcon.Text = success ? "\uE930" : "\uE7BA";
    }

    // ==================== AI 额度 ====================

    private bool IsDoubaoFormFocused()
        => _txtDoubaoDate?.IsKeyboardFocused == true || _txtDoubaoTask?.IsKeyboardFocused == true || _txtDoubaoAmount?.IsKeyboardFocused == true;

    private void RefreshUsageData(bool silent)
    {
        if (!_usageUiReady || UsageContentPanel == null) return;
        if (_usageBusy) return;
        _ = RunUsageRefreshAsync(silent, forceNetwork: false);
    }

    private async Task RunUsageRefreshAsync(bool silent, bool forceNetwork)
    {
        if (!_usageUiReady || UsageContentPanel == null) return;
        _usageBusy = true;
        try
        {
            // 先快速呈现本机记录 + 上次网络缓存，不让网络探测卡住页面。
            AiUsageSnapshot snap;
            try
            {
                snap = await Task.Run(() => AiUsageService.Load());
            }
            catch (Exception ex)
            {
                if (TxtUsageUpdated != null) TxtUsageUpdated.Text = "读取失败：" + ex.Message;
                return;
            }
            snap.NetworkQuotas = AiQuotaService.LoadCache();
            AiQuotaService.ApplyToSnapshot(snap);
            _usageSnap = snap;
            ApplyUsageView(snap);

            // 再刷新网络额度（5 分钟缓存；手动刷新强制请求）。
            List<NetworkQuotaResult> net;
            try { net = await AiQuotaService.RefreshNetworkAsync(forceNetwork); }
            catch { net = snap.NetworkQuotas; }
            AiUsageSnapshot localNow;
            try { localNow = await Task.Run(() => AiUsageService.Load()); }
            catch { localNow = snap; }
            localNow.NetworkQuotas = net;
            AiQuotaService.ApplyToSnapshot(localNow);
            _usageSnap = localNow;
            ApplyUsageView(localNow);
        }
        finally { _usageBusy = false; }
    }

    private void ApplyUsageView(AiUsageSnapshot snap)
    {
        if (TxtUsageUpdated != null)
        {
            int liveCount = snap.Quotas.Count(q => q.IsLive);
            TxtUsageUpdated.Text = $"最近读取 {snap.ScannedAt:HH:mm:ss} · {liveCount} 个实时额度";
        }
        if (NavUsage?.IsChecked == true && !IsDoubaoFormFocused()) RenderUsage(snap);
        UpdateQuotaCapsule(snap);
    }

    private async void UsageRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (_usageBusy) return;
        if (BtnUsageRefresh != null) BtnUsageRefresh.IsEnabled = false;
        try
        {
            await RunUsageRefreshAsync(silent: true, forceNetwork: true);
        }
        finally
        {
            if (BtnUsageRefresh != null) BtnUsageRefresh.IsEnabled = true;
        }
        var snap = _usageSnap;
        if (snap == null) return;
        var errs = new List<string>();
        foreach (var q in snap.Quotas)
            if (q.State == QuotaState.Error && q.Hint.Length > 0) errs.Add($"{q.Name}：{q.Hint}");
        if (errs.Count == 0)
            ShowUsageBanner(true, $"已刷新（{snap.ScannedAt:HH:mm:ss}），实时额度已更新。");
        else
            ShowUsageBanner(false, "部分平台未能刷新：" + string.Join("；", errs));
    }

    private void QuotaCapsule_Click(object sender, RoutedEventArgs e)
    {
        if (!_usageUiReady) return;
        bool on = ChkQuotaCapsule.IsChecked == true;
        _settings.AiQuotaCapsuleEnabled = on;
        Storage.SaveSettings(_settings);
        if (_usageSnap != null) UpdateQuotaCapsule(_usageSnap);
    }

    private void UpdateQuotaCapsule(AiUsageSnapshot snap)
    {
        if (_settings.AiQuotaCapsuleEnabled && snap.Quotas.Any(q => q.IsLive))
        {
            if (_quotaCapsule == null)
            {
                _quotaCapsule = new AiQuotaCapsuleWindow();
                _quotaCapsule.OpenRequested += () => Dispatcher.BeginInvoke(new Action(() => OpenUsagePageFromCapsule()));
                _quotaCapsule.RefreshRequested += () => Dispatcher.BeginInvoke(new Action(async () =>
                {
                    if (_usageBusy) return;
                    await RunUsageRefreshAsync(silent: true, forceNetwork: true);
                }));
                _quotaCapsule.HideRequested += () => Dispatcher.BeginInvoke(new Action(() =>
                {
                    _settings.AiQuotaCapsuleEnabled = false;
                    Storage.SaveSettings(_settings);
                    if (ChkQuotaCapsule != null) ChkQuotaCapsule.IsChecked = false;
                    if (_quotaCapsule != null && _quotaCapsule.IsVisible) _quotaCapsule.Hide();
                }));
                _quotaCapsule.ExitRequested += () => Dispatcher.BeginInvoke(new Action(Close));
            }
            _quotaCapsule.UpdateQuotas(snap.Quotas);
        }
        else if (_quotaCapsule != null && _quotaCapsule.IsVisible)
        {
            _quotaCapsule.Hide();
        }
    }

    private void OpenUsagePageFromCapsule()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
        NavUsage.IsChecked = true;
    }

    private void RenderUsage(AiUsageSnapshot snap)
    {
        UsageContentPanel.Children.Clear();
        _txtDoubaoDate = _txtDoubaoTask = _txtDoubaoAmount = null;
        var now = DateTime.Now;
        var today = now.Date;
        var week = AiUsageMath.WeekStart(now);

        UsageContentPanel.Children.Add(BuildQuotaOverview(snap));
        UsageContentPanel.Children.Add(BuildWorkBuddyCard(snap, today, week));
        UsageContentPanel.Children.Add(BuildDeepSeekCard(snap, today, week));
        UsageContentPanel.Children.Add(BuildDoubaoCard(snap, today, week));
    }

    private Border BuildQuotaOverview(AiUsageSnapshot snap)
    {
        var card = new Border { Margin = new Thickness(0, 0, 0, 16), Padding = new Thickness(24, 18, 24, 20) };
        card.SetResourceReference(Border.StyleProperty, "GlassCard");
        var root = new StackPanel();
        var live = snap.Quotas.Where(q => q.IsLive).ToList();
        var rest = AiQuotaService.ConfiguredWithoutLive(snap.Quotas);
        int activeCount = live.Count + rest.Count;

        var heading = new StackPanel { Orientation = Orientation.Horizontal };
        heading.Children.Add(new TextBlock { Text = "额度总览", FontSize = 19, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        if (snap.Quotas.Any(q => q.UpdatedAt.HasValue))
        {
            var latest = snap.Quotas.Where(q => q.UpdatedAt.HasValue).Max(q => q.UpdatedAt!.Value);
            heading.Children.Add(new TextBlock
            {
                Text = $"{latest:HH:mm} 更新", FontSize = 12.5, Foreground = Brush("#7F8CA6"),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 2, 0, 0),
            });
        }
        heading.Children.Add(new TextBlock
        {
            Text = activeCount > 0 ? $"{live.Count} 个实时 · 已配置 {activeCount} 个" : "尚未配置平台",
            FontSize = 12.5, Foreground = Brush("#8A97AD"),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 2, 0, 0),
        });
        heading.Children.Add(new TextBlock
        {
            Text = "点击卡片可配置", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Brush("#3D6FE8"),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 2, 0, 0),
        });
        root.Children.Add(heading);

        if (live.Count > 0)
        {
            var grid = new UniformGrid { Columns = live.Count <= 5 ? live.Count : 4, Margin = new Thickness(0, 13, 0, 0) };
            foreach (var q in live)
                grid.Children.Add(BuildQuotaTile(q));
            root.Children.Add(grid);
        }
        else
        {
            root.Children.Add(new TextBlock
            {
                Text = "还没有读取到实时额度，点击下面「配置更多平台」登录或填写凭据即可点亮。", FontSize = 12.5,
                Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 10, 0, 0),
            });
        }

        if (rest.Count > 0)
        {
            root.Children.Add(new TextBlock
            {
                Text = "已配置，暂无实时额度", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brush("#52627F"),
                Margin = new Thickness(0, 18, 0, 0),
            });
            var wrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var q in rest)
            {
                var chip = new Border
                {
                    Width = 208, Height = 42, Margin = new Thickness(0, 0, 8, 8),
                    Background = Brush("#66FFFFFF"), CornerRadius = new CornerRadius(12),
                    BorderBrush = Brush("#99FFFFFF"), BorderThickness = new Thickness(1),
                    Padding = new Thickness(10, 6, 10, 6), Cursor = Cursors.Hand,
                };
                chip.MouseEnter += (_, _) => { chip.Background = Brush("#E8FFFFFF"); chip.BorderBrush = Brush("#A9C1F5"); };
                chip.MouseLeave += (_, _) => { chip.Background = Brush("#66FFFFFF"); chip.BorderBrush = Brush("#99FFFFFF"); };
                var qid = q.Id;
                chip.MouseLeftButtonUp += (_, e) => { OpenProviderConfig(qid); e.Handled = true; };
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var logo = ProviderLogos.Create(q.Id, 22);
                if (logo != null)
                {
                    logo.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(logo, 0);
                    row.Children.Add(logo);
                }
                else
                {
                    var badge = new Border
                    {
                        Width = 22, Height = 22, CornerRadius = new CornerRadius(7), Background = new SolidColorBrush(ColorFromHex(q.AccentHex)),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = q.Badge, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
                            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        },
                    };
                    Grid.SetColumn(badge, 0);
                    row.Children.Add(badge);
                }
                var nm = new TextBlock
                {
                    Text = q.Name, FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(7, 0, 4, 0), TextTrimming = TextTrimming.CharacterEllipsis,
                };
                Grid.SetColumn(nm, 1);
                row.Children.Add(nm);
                var st = new TextBlock
                {
                    Text = q.StatusText, FontSize = 11, Foreground = Brush("#8A97AD"),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(st, 2);
                row.Children.Add(st);
                var gear = new TextBlock
                {
                    Text = "\uE713", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11,
                    Foreground = Brush("#9AA7BC"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0),
                };
                Grid.SetColumn(gear, 3);
                row.Children.Add(gear);
                chip.Child = row;
                string chipTip = q.TooltipText + (AiQuotaConfig.IsConfigured(q.Id) ? "\n\n已保存配置，点击可修改或清除" : "\n\n点击配置这个平台");
                chip.ToolTip = new ToolTip
                {
                    Style = Application.Current?.TryFindResource("CapsuleToolTip") as Style,
                    Content = new TextBlock { Text = chipTip, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, LineHeight = 19 },
                };
                wrap.Children.Add(chip);
            }
            root.Children.Add(wrap);
        }
        root.Children.Add(BuildMoreProvidersEntry(snap, activeCount));
        card.Child = root;
        return card;
    }

    private Border BuildMoreProvidersEntry(AiUsageSnapshot snap, int activeCount)
    {
        var entry = new Border
        {
            Margin = new Thickness(0, 16, 0, 0), Padding = new Thickness(14, 11, 14, 11),
            Background = Brush("#66FFFFFF"), CornerRadius = new CornerRadius(14),
            BorderBrush = Brush("#99FFFFFF"), BorderThickness = new Thickness(1), Cursor = Cursors.Hand,
        };
        entry.MouseEnter += (_, _) => { entry.Background = Brush("#E8FFFFFF"); entry.BorderBrush = Brush("#A9C1F5"); };
        entry.MouseLeave += (_, _) => { entry.Background = Brush("#66FFFFFF"); entry.BorderBrush = Brush("#99FFFFFF"); };
        entry.MouseLeftButtonUp += (_, e) => { OpenMoreProvidersDialog(); e.Handled = true; };

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconBox = new Border
        {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(11), Background = Brush("#E8F0FF"),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "\uE710", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 16,
                Foreground = Brush("#2F6BFF"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        Grid.SetColumn(iconBox, 0);
        row.Children.Add(iconBox);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(11, 0, 8, 0) };
        text.Children.Add(new TextBlock
        {
            Text = "配置更多平台", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brush("#22304F"),
        });
        text.Children.Add(new TextBlock
        {
            Text = $"已配置 {activeCount} 个 · 共 {snap.Quotas.Count} 个平台可选，点击选择要配置的平台",
            FontSize = 12, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 3, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);

        var arrow = new TextBlock
        {
            Text = "\uE76C", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12,
            Foreground = Brush("#9AA7BC"), VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(arrow, 2);
        row.Children.Add(arrow);
        entry.Child = row;
        return entry;
    }

    private void OpenMoreProvidersDialog()
    {
        var quotas = _usageSnap?.Quotas ?? new List<ProviderQuota>();
        ProviderPickerDialog? picker = null;
        picker = new ProviderPickerDialog(this, quotas, async (id, action) =>
        {
            await RefreshAfterProviderConfigAsync(id, action == ProviderConfigAction.Saved);
            picker?.UpdateQuotas(_usageSnap?.Quotas ?? new List<ProviderQuota>());
        });
        picker.ShowDialog();
    }

    private Border BuildQuotaTile(ProviderQuota q)
    {
        var accent = ColorFromHex(q.AccentHex);
        var accentBrush = new SolidColorBrush(accent);
        var tile = new Border
        {
            Background = Brush("#99FFFFFF"), CornerRadius = new CornerRadius(16),
            BorderBrush = Brush("#CCFFFFFF"), BorderThickness = new Thickness(1),
            Padding = new Thickness(13, 12, 13, 13), Margin = new Thickness(0, 0, 9, 0), Cursor = Cursors.Hand,
        };
        tile.MouseEnter += (_, _) => { tile.Background = Brush("#E8FFFFFF"); tile.BorderBrush = Brush("#A9C1F5"); };
        tile.MouseLeave += (_, _) => { tile.Background = Brush("#99FFFFFF"); tile.BorderBrush = Brush("#CCFFFFFF"); };
        string qid = q.Id;
        tile.MouseLeftButtonUp += (_, e) => { OpenProviderConfig(qid); e.Handled = true; };
        var sp = new StackPanel();
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var logo = ProviderLogos.Create(q.Id, 26);
        if (logo != null)
        {
            logo.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(logo, 0);
            top.Children.Add(logo);
        }
        else
        {
            var badge = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(8), Background = accentBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = q.Badge, FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            Grid.SetColumn(badge, 0);
            top.Children.Add(badge);
        }
        var nameText = new TextBlock
        {
            Text = q.Name, FontSize = 13.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(7, 0, 4, 0), TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(nameText, 1);
        top.Children.Add(nameText);
        var tileGear = new TextBlock
        {
            Text = "\uE713", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11,
            Foreground = Brush("#9AA7BC"), VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(tileGear, 2);
        top.Children.Add(tileGear);
        sp.Children.Add(top);

        sp.Children.Add(new TextBlock
        {
            Text = q.Headline, FontSize = 27, FontWeight = FontWeights.Bold,
            Foreground = q.IsLive ? accentBrush : Brush("#9AA6BC"), Margin = new Thickness(0, 10, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        sp.Children.Add(new TextBlock
        {
            Text = q.IsLive ? (q.HeadlineLabel.Length > 0 ? q.HeadlineLabel + (q.Plan.Length > 0 ? " · " + q.Plan : "") : q.Plan) : q.StatusText,
            FontSize = 12, Foreground = Brush(q.IsLive ? "#5F6E8C" : "#8A97AD"), Margin = new Thickness(0, 1, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        if (q.Percent.HasValue)
        {
            var bar = new ProgressBar
            {
                Maximum = 100, Value = Math.Clamp(q.Percent.Value, 0, 100), Height = 6,
                Foreground = accentBrush, Background = Brush("#E4EAF6"), BorderThickness = new Thickness(0),
                Margin = new Thickness(0, 10, 0, 0),
            };
            bar.SetResourceReference(ProgressBar.StyleProperty, "SlimProgress");
            sp.Children.Add(bar);
        }
        else
        {
            sp.Children.Add(new Border { Height = 6, Margin = new Thickness(0, 10, 0, 0) });
        }

        string detail = q.IsLive
            ? (q.Windows.Count > 0 ? q.Windows[0].MetaText : q.DetailLine)
            : (q.Hint.Length > 0 ? q.Hint : q.DetailLine);
        if (detail.Length == 0) detail = q.DetailLine;
        sp.Children.Add(new TextBlock
        {
            Text = detail, FontSize = 11.5, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 8, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis, LineHeight = 16, MaxHeight = 32, TextWrapping = TextWrapping.Wrap,
        });
        tile.Child = sp;
        string tileTip = q.TooltipText + (AiQuotaConfig.IsConfigured(q.Id) ? "\n\n已保存配置，点击可修改或清除" : "\n\n点击配置这个平台");
        tile.ToolTip = new ToolTip
        {
            Style = Application.Current?.TryFindResource("CapsuleToolTip") as Style,
            Content = new TextBlock { Text = tileTip, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, LineHeight = 19 },
        };
        return tile;
    }

    private void OpenProviderConfig(string id)
    {
        var guide = AiQuotaConfig.Guide(id);
        if (guide == null) return;
        var dlg = new ProviderConfigDialog(this, guide);
        dlg.ShowDialog();
        if (dlg.Action == ProviderConfigAction.Saved || dlg.Action == ProviderConfigAction.Cleared)
            _ = RefreshAfterProviderConfigAsync(id, dlg.Action == ProviderConfigAction.Saved);
    }

    private async Task RefreshAfterProviderConfigAsync(string id, bool saved)
    {
        try
        {
            for (int i = 0; i < 30 && _usageBusy; i++) await Task.Delay(100);
            await RunUsageRefreshAsync(silent: true, forceNetwork: true);
            var guide = AiQuotaConfig.Guide(id);
            string name = guide?.Name ?? id;
            var q = _usageSnap?.Quotas.FirstOrDefault(x => x.Id == id);
            if (saved && q != null && q.State == QuotaState.Error)
                ShowUsageBanner(false, $"{name}：{q.Hint}");
            else if (saved)
                ShowUsageBanner(true, $"已保存 {name} 的配置并刷新额度。");
            else
                ShowUsageBanner(true, $"已清除 {name} 的本机配置并刷新。");
        }
        catch (Exception ex)
        {
            ShowUsageBanner(false, "刷新额度失败：" + ex.Message);
        }
    }

    private Border BuildUsageShell(string title, string badge, string accentHex, string softHex, string providerId, string subtitle,
        List<(string Label, string Value, string Sub, string AccentHex)> stats, string note, List<FrameworkElement> children)
    {
        var card = new Border { Margin = new Thickness(0, 0, 0, 16), Padding = new Thickness(24, 20, 24, 20) };
        card.SetResourceReference(Border.StyleProperty, "GlassCard");
        var root = new StackPanel();

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Color accent = ColorFromHex(accentHex);
        FrameworkElement tileContent = ProviderLogos.Create(providerId, 34) ?? new TextBlock
        {
            Text = title[..Math.Min(1, title.Length)], FontSize = 22, FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(accent), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var tile = new Border
        {
            Width = 52, Height = 52, CornerRadius = new CornerRadius(16), Background = Brush(softHex),
            VerticalAlignment = VerticalAlignment.Center,
            Child = tileContent,
        };
        Grid.SetColumn(tile, 0);
        top.Children.Add(tile);
        var head = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var heading = new StackPanel { Orientation = Orientation.Horizontal };
        heading.Children.Add(new TextBlock { Text = title, FontSize = 22, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        heading.Children.Add(Pill(badge, softHex, accentHex, new Thickness(10, 0, 0, 0)));
        string tipText = string.Join("\n", new[] { subtitle, note }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (tipText.Length > 0)
        {
            var info = new TextBlock { Margin = new Thickness(9, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            info.SetResourceReference(FrameworkElement.StyleProperty, "InfoHint");
            info.ToolTip = new ToolTip
            {
                Style = Application.Current?.TryFindResource("CapsuleToolTip") as Style,
                Content = new TextBlock { Text = tipText, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, LineHeight = 19, MaxWidth = 330 },
            };
            heading.Children.Add(info);
        }
        head.Children.Add(heading);
        Grid.SetColumn(head, 1);
        top.Children.Add(head);
        root.Children.Add(top);

        var statGrid = new Grid { Margin = new Thickness(0, 16, 0, 0) };
        AddUsageStats(statGrid, stats);
        root.Children.Add(statGrid);

        foreach (var child in children)
        {
            if (child is TextBlock && ((TextBlock)child).FontSize <= 14.5 && ((TextBlock)child).Text.StartsWith("任务明细") == false)
                child.Margin = new Thickness(2, 12, 0, 6);
            root.Children.Add(child);
        }
        card.Child = root;
        return card;
    }

    private static void AddUsageStats(Grid grid, List<(string Label, string Value, string Sub, string AccentHex)> stats)
    {
        for (int i = 0; i < stats.Count; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < stats.Count; i++)
        {
            var st = stats[i];
            var box = new Border
            {
                Background = Brush("#99FFFFFF"), CornerRadius = new CornerRadius(14),
                BorderBrush = Brush("#CCFFFFFF"), BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 10, 14, 11),
                Margin = new Thickness(0, 0, i == stats.Count - 1 ? 0 : 10, 0),
            };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = st.Label, FontSize = 12.5, Foreground = Brush("#5F6E8C") });
            sp.Children.Add(new TextBlock
            {
                Text = st.Value, FontSize = 24, FontWeight = FontWeights.Bold, Foreground = Brush(st.AccentHex),
                Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (st.Sub.Length > 0)
                sp.Children.Add(new TextBlock { Text = st.Sub, FontSize = 12, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap, LineHeight = 17 });
            box.Child = sp;
            Grid.SetColumn(box, i);
            grid.Children.Add(box);
        }
    }

    private Border BuildUsageTaskRow(string title, bool isToday, string meta, string bigValue, string bigUnit, string accentHex, string subLine = "")
    {
        var row = new Border
        {
            Background = Brush("#B3FFFFFF"), CornerRadius = new CornerRadius(14),
            BorderBrush = Brush("#CCFFFFFF"), BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 11, 16, 11), Margin = new Thickness(0, 0, 0, 8)
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var heading = new StackPanel { Orientation = Orientation.Horizontal };
        heading.Children.Add(new TextBlock { Text = title, FontSize = 15.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 560 });
        if (isToday) heading.Children.Add(Pill("今天", "#E8F0FF", "#1E52D6", new Thickness(8, 0, 0, 0)));
        left.Children.Add(heading);
        left.Children.Add(new TextBlock { Text = meta, FontSize = 12.5, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        var line = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        line.Children.Add(new TextBlock { Text = bigValue, FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brush(accentHex), VerticalAlignment = VerticalAlignment.Center });
        if (bigUnit.Length > 0)
            line.Children.Add(new TextBlock { Text = " " + bigUnit, FontSize = 12.5, Foreground = Brush("#7F8CA6"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) });
        right.Children.Add(line);
        if (subLine.Length > 0)
            right.Children.Add(new TextBlock { Text = subLine, FontSize = 12, Foreground = Brush("#7F8CA6"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 0) });
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        row.Child = grid;
        return row;
    }

    private static TextBlock SectionLabel(string text) => new()
    {
        Text = text, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Brush("#4E5D7A"), Margin = new Thickness(2, 14, 0, 8)
    };

    private static Border MiniNotice(bool warn, string text)
    {
        return new Border
        {
            Background = Brush(warn ? "#FFF6E4" : "#EEF4FF"), CornerRadius = new CornerRadius(12),
            BorderBrush = Brush(warn ? "#F1D9AA" : "#D5E2FB"), BorderThickness = new Thickness(1),
            Padding = new Thickness(13, 9, 13, 9), Margin = new Thickness(0, 0, 0, 8),
            Child = new TextBlock { Text = text, FontSize = 13.5, Foreground = Brush(warn ? "#7A5208" : "#29488F"), TextWrapping = TextWrapping.Wrap, LineHeight = 20 }
        };
    }

    private Border BuildWorkBuddyCard(AiUsageSnapshot snap, DateTime today, DateTime week)
    {
        var sessions = snap.WorkBuddySessions;
        decimal dToday = AiUsageMath.WorkBuddySum(sessions, today);
        decimal dWeek = AiUsageMath.WorkBuddySum(sessions, week);
        decimal dAll = AiUsageMath.WorkBuddySum(sessions);
        string balValue = snap.WorkBuddyBalanceRemaining.HasValue ? AiUsageMath.FormatCredit(snap.WorkBuddyBalanceRemaining.Value) : "—";
        string balSub = snap.WorkBuddyBalanceRemaining.HasValue
            ? (snap.WorkBuddyBalanceTotal.HasValue ? $"/ {AiUsageMath.FormatCredit(snap.WorkBuddyBalanceTotal.Value)} 总额" : "本地缓存") + (snap.WorkBuddyBalanceUpdated.Length > 0 ? $" · {snap.WorkBuddyBalanceUpdated}" : "")
            : "本机插件缓存未找到";
        var stats = new List<(string, string, string, string)>
        {
            ("今日消耗", AiUsageMath.FormatCredit(dToday), "额度 · 从今天 00:00 起", "#2F6BFF"),
            ("本周消耗", AiUsageMath.FormatCredit(dWeek), "额度 · 从周一 00:00 起", "#1E52D6"),
            ("累计消耗", AiUsageMath.FormatCredit(dAll), $"额度 · {sessions.Count} 个有记录会话", "#0E8F63"),
            ("账户余额", balValue, balSub, "#B86E00"),
        };
        string note = $"数据来源：{AiUsageService.WorkBuddyDbPath}（只读打开）。每个任务的消耗 = session_usage.credit_json 中该会话每一轮额度相加，不是上下文 token 数。";
        var children = new List<FrameworkElement>();
        if (snap.WorkBuddyError.Length > 0)
        {
            children.Add(MiniNotice(true, snap.WorkBuddyError));
        }
        else if (sessions.Count == 0)
        {
            children.Add(MiniNotice(false, "还没有读到带额度的 WorkBuddy 会话。"));
        }
        else
        {
            children.Add(SectionLabel("最近会话"));
            foreach (var s in sessions.Take(8))
            {
                children.Add(BuildUsageTaskRow(
                    s.Title, s.LastActive.Date == today,
                    $"{s.TimeText} · 共 {s.Turns} 轮 · 会话 {s.SessionId[..Math.Min(8, s.SessionId.Length)]}…",
                    "+" + AiUsageMath.FormatCredit(s.Credits ?? 0), "额度", "#2F6BFF"));
            }
            if (sessions.Count > 8) children.Add(new TextBlock { Text = $"另有 {sessions.Count - 8} 个更早会话", FontSize = 12, Foreground = Brush("#8A97AD"), Margin = new Thickness(2, 2, 0, 0) });
        }
        return BuildUsageShell("WorkBuddy", "自动 · 平台额度", "#2F6BFF", "#E8F0FF", "workbuddy",
            "直接读取本机 workbuddy.db 中每个会话的额度记录", stats, note, children);
    }

    private Border BuildDeepSeekCard(AiUsageSnapshot snap, DateTime today, DateTime week)
    {
        var sessions = snap.DeepSeekSessions;
        var dToday = AiUsageMath.DeepSeekSum(sessions, today);
        var dWeek = AiUsageMath.DeepSeekSum(sessions, week);
        var dAll = AiUsageMath.DeepSeekSum(sessions);
        var stats = new List<(string, string, string, string)>
        {
            ("今日用量", AiUsageMath.FormatTokens(dToday.Total), $"输入 {AiUsageMath.FormatTokens(dToday.Input)} · 输出 {AiUsageMath.FormatTokens(dToday.Output)}", "#2F6BFF"),
            ("本周用量", AiUsageMath.FormatTokens(dWeek.Total), $"输入 {AiUsageMath.FormatTokens(dWeek.Input)} · 输出 {AiUsageMath.FormatTokens(dWeek.Output)}", "#1E52D6"),
            ("累计用量", AiUsageMath.FormatTokens(dAll.Total), $"缓存读取 {AiUsageMath.FormatTokens(dAll.CacheRead)} · 输出 {AiUsageMath.FormatTokens(dAll.Output)}", "#0E8F63"),
            ("估算成本", AiUsageMath.FormatUsd(dAll.Cost), "按本机模型价目表估算 · USD", "#B86E00"),
        };
        string bal = snap.DeepSeekBalanceCny.HasValue
            ? $"客户端余额缓存：¥{snap.DeepSeekBalanceCny.Value:0.00}" + (snap.DeepSeekBalanceAt.HasValue ? $"（缓存时间 {snap.DeepSeekBalanceAt.Value:MM-dd HH:mm}）" : "") + "。"
            : "客户端余额缓存未找到（启动 DeepSeek Harness 后会产生缓存）。";
        string note = $"数据来源：DeepSeek Harness 本地会话缓存（token 为精确计数）；成本是按本机价目表估算的美元参考值，不是官方扣费账单。{bal}";
        var children = new List<FrameworkElement>();
        if (snap.DeepSeekError.Length > 0)
        {
            children.Add(MiniNotice(true, snap.DeepSeekError));
        }
        else if (sessions.Count == 0)
        {
            children.Add(MiniNotice(false, "还没有读到带 token 用量的 DeepSeek Harness 会话。"));
        }
        else
        {
            children.Add(SectionLabel("最近会话"));
            foreach (var s in sessions.Take(8))
            {
                string sub = s.EstimatedCostUsd.HasValue ? $"估算 {AiUsageMath.FormatUsd(s.EstimatedCostUsd.Value)}" : "";
                children.Add(BuildUsageTaskRow(
                    s.Title, s.LastActive.Date == today,
                    $"{s.TimeText} · {s.Model}" + (s.Turns > 0 ? $" · 第 {s.Turns} 轮" : "") + $" · 输入 {AiUsageMath.FormatTokens(s.InputTokens)} / 输出 {AiUsageMath.FormatTokens(s.OutputTokens)} / 缓存 {AiUsageMath.FormatTokens(s.CacheReadTokens + s.CacheWriteTokens)}",
                    AiUsageMath.FormatTokens(s.TotalTokens), "tokens", "#2F6BFF", sub));
            }
            if (sessions.Count > 8) children.Add(new TextBlock { Text = $"另有 {sessions.Count - 8} 个更早会话", FontSize = 12, Foreground = Brush("#8A97AD"), Margin = new Thickness(2, 2, 0, 0) });
        }
        return BuildUsageShell("DeepSeek", "自动 · Token + 余额缓存", "#4D6BFE", "#EAF0FF", "deepseek",
            "读取 DeepSeek Harness 本地会话 token 与客户端余额缓存", stats, note, children);
    }

    private Border BuildDoubaoCard(AiUsageSnapshot snap, DateTime today, DateTime week)
    {
        var entries = snap.DoubaoEntries;
        decimal dToday = AiUsageMath.DoubaoSum(entries, today);
        decimal dWeek = AiUsageMath.DoubaoSum(entries, week);
        decimal dAll = AiUsageMath.DoubaoSum(entries);
        var stats = new List<(string, string, string, string)>
        {
            ("今日消耗", AiUsageMath.FormatCredit(dToday), "额度 · 手动记录汇总", "#2F6BFF"),
            ("本周消耗", AiUsageMath.FormatCredit(dWeek), "额度 · 从周一 00:00 起", "#1E52D6"),
            ("累计消耗", AiUsageMath.FormatCredit(dAll), $"额度 · {entries.Count} 条记录", "#0E8F63"),
            ("记录条数", entries.Count.ToString(), "条手动明细", "#B86E00"),
        };
        string note = "豆包个人额度没有公开 API，本机也没有单任务消耗记录，这里只汇总手动录入的明细。";
        var children = new List<FrameworkElement>();
        if (snap.DoubaoError.Length > 0) children.Add(MiniNotice(true, snap.DoubaoError));

        // 手动记账表单
        var form = new Border
        {
            Background = Brush("#B3FFFFFF"), CornerRadius = new CornerRadius(14),
            BorderBrush = Brush("#CCFFFFFF"), BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 0, 10)
        };
        var fs = new StackPanel();
        fs.Children.Add(new TextBlock { Text = "记录一笔豆包消耗", FontSize = 15.5, FontWeight = FontWeights.SemiBold });
        var fg = new Grid { Margin = new Thickness(0, 9, 0, 0) };
        fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(126) });
        fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(124) });
        fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        fg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _txtDoubaoDate = MakeUsageInput(_doubaoDraftDate, true, "日期，格式 yyyy-MM-dd");
        _txtDoubaoDate.TextChanged += (s, _) => { if (s is TextBox tb) _doubaoDraftDate = tb.Text; };
        Grid.SetColumn(_txtDoubaoDate, 0); fg.Children.Add(_txtDoubaoDate);

        _txtDoubaoTask = MakeUsageInput(_doubaoDraftTask, false, "任务名称，例如：整理文献笔记");
        _txtDoubaoTask.TextChanged += (s, _) => { if (s is TextBox tb) _doubaoDraftTask = tb.Text; };
        Grid.SetColumn(_txtDoubaoTask, 2); fg.Children.Add(_txtDoubaoTask);

        _txtDoubaoAmount = MakeUsageInput(_doubaoDraftAmount, true, "本次任务消耗的额度，例如 12.5");
        _txtDoubaoAmount.TextChanged += (s, _) => { if (s is TextBox tb) _doubaoDraftAmount = tb.Text; };
        Grid.SetColumn(_txtDoubaoAmount, 4); fg.Children.Add(_txtDoubaoAmount);

        var btnAdd = new Button { Content = "记录", Padding = new Thickness(18, 8, 18, 8) };
        btnAdd.SetResourceReference(Button.StyleProperty, "PrimaryButton");
        btnAdd.Click += AddDoubaoEntry_Click;
        Grid.SetColumn(btnAdd, 6); fg.Children.Add(btnAdd);
        fs.Children.Add(fg);
        form.Child = fs;
        children.Add(form);

        if (entries.Count == 0)
        {
            children.Add(new TextBlock { Text = "还没有记录", FontSize = 13.5, Foreground = Brush("#8A97AD"), Margin = new Thickness(2, 6, 0, 0) });
        }
        else
        {
            children.Add(SectionLabel("已记录"));
            foreach (var e in entries.Take(30))
            {
                var row = new Border
                {
                    Background = Brush("#B3FFFFFF"), CornerRadius = new CornerRadius(14),
                    BorderBrush = Brush("#CCFFFFFF"), BorderThickness = new Thickness(1),
                    Padding = new Thickness(16, 11, 16, 11), Margin = new Thickness(0, 0, 0, 8)
                };
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var l = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                l.Children.Add(new TextBlock { Text = e.TaskName, FontSize = 15.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                l.Children.Add(new TextBlock { Text = e.DateText + (e.Note.Length > 0 ? " · " + e.Note : "") + " · 手动录入，按原值记录", FontSize = 12.5, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 4, 0, 0) });
                Grid.SetColumn(l, 0); g.Children.Add(l);
                var r = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var amt = new TextBlock { Text = AiUsageMath.FormatCredit(e.Amount), FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brush("#2F6BFF"), VerticalAlignment = VerticalAlignment.Center };
                r.Children.Add(amt);
                var unit = new TextBlock { Text = " 额度", FontSize = 12.5, Foreground = Brush("#7F8CA6"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) };
                r.Children.Add(unit);
                var btnDel = new Button { Content = "删除", Padding = new Thickness(11, 5, 11, 5), Margin = new Thickness(12, 0, 0, 0) };
                btnDel.SetResourceReference(Button.StyleProperty, "SmallGhostButton");
                var entry = e;
                btnDel.Click += (_, _) =>
                {
                    if (_usageSnap == null) return;
                    AiUsageService.RemoveManualEntry(_usageSnap.DoubaoEntries, entry.Id);
                    AiQuotaService.ApplyToSnapshot(_usageSnap);
                    ApplyUsageView(_usageSnap);
                    RefreshUsageData(silent: true);
                    ShowUsageBanner(true, $"已删除「{entry.TaskName}」");
                };
                r.Children.Add(btnDel);
                Grid.SetColumn(r, 1); g.Children.Add(r);
                row.Child = g;
                children.Add(row);
            }
            if (entries.Count > 30) children.Add(new TextBlock { Text = $"仅显示最近 30 条，共 {entries.Count} 条", FontSize = 12, Foreground = Brush("#8A97AD"), Margin = new Thickness(2, 2, 0, 0) });
        }
        return BuildUsageShell("豆包", "手动记账", "#E0558A", "#FFEAF2", "doubao",
            "没有公开接口，用明细记账", stats, note, children);
    }

    private TextBox MakeUsageInput(string text, bool fixedWidth, string tooltip)
    {
        var tb = new TextBox
        {
            Text = text,
            FontSize = 14.5,
            Padding = new Thickness(10, 7, 10, 7),
            Background = Brushes.White,
            Foreground = Brush("#17213A"),
            BorderBrush = Brush("#C9D5EA"),
            BorderThickness = new Thickness(1),
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = tooltip,
            MaxLength = 120,
        };
        if (fixedWidth) tb.Width = 124;
        else tb.HorizontalAlignment = HorizontalAlignment.Stretch;
        return tb;
    }

    private void AddDoubaoEntry_Click(object sender, RoutedEventArgs e)
    {
        if (_usageSnap == null) RefreshUsageData(silent: true);
        if (_usageSnap == null) return;
        string dateText = _doubaoDraftDate.Trim();
        string task = _doubaoDraftTask.Trim();
        string amtText = _doubaoDraftAmount.Trim().Replace(",", "").Replace("，", "");
        if (!DateTime.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            ShowUsageBanner(false, "日期格式应为 yyyy-MM-dd");
            return;
        }
        if (task.Length == 0)
        {
            ShowUsageBanner(false, "请填写任务名称");
            return;
        }
        if (!decimal.TryParse(amtText, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal amount) || amount <= 0)
        {
            ShowUsageBanner(false, "额度需为大于 0 的数字");
            return;
        }
        try
        {
            AiUsageService.AddManualEntry(_usageSnap.DoubaoEntries, task, amount, date);
            _doubaoDraftTask = "";
            _doubaoDraftAmount = "";
            AiQuotaService.ApplyToSnapshot(_usageSnap);
            ApplyUsageView(_usageSnap);
            RefreshUsageData(silent: true);
            ShowUsageBanner(true, $"已记录「{task}」 {AiUsageMath.FormatCredit(amount)} 额度");
        }
        catch (Exception ex) { ShowUsageBanner(false, "记录失败：" + ex.Message); }
    }

    private void ShowUsageBanner(bool success, string text)
    {
        UsageBanner.Visibility = Visibility.Visible;
        UsageBannerText.Text = text;
        UsageBanner.Background = Brush(success ? "#E6F7F0" : "#FFF6E4");
        UsageBanner.BorderBrush = Brush(success ? "#B7E7D3" : "#F1D9AA");
        UsageBannerText.Foreground = Brush(success ? "#175E46" : "#7A5208");
        UsageBannerIcon.Foreground = Brush(success ? "#0E8F63" : "#B86E00");
        UsageBannerIcon.Text = success ? "\uE930" : "\uE7BA";
    }
}



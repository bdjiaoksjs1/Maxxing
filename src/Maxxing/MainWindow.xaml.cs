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
using Microsoft.Win32;
using Maxxing.Dialogs;
using Maxxing.Models;
using Maxxing.Services;
using Maxxing.Services.Battery;

namespace Maxxing;

public partial class MainWindow : Window
{
    private AppSettings _settings = new();
    private ScanOutcome? _outcome;
    private List<UpdateItem> _verifiedAll = new();
    private List<UpdateItem> _updatableAll = new();
    private HashSet<string> _ignoredUpdateIds = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _excludedPortableDirs = new(StringComparer.OrdinalIgnoreCase);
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
    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _updateCts;
    private readonly DispatcherTimer _snackTimer = new() { Interval = TimeSpan.FromSeconds(2.8) };
    private int _snackToken;
    private Action? _snackAction;
    private readonly DispatcherTimer _updateProgressTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Stopwatch _updateElapsed = new();
    private readonly object _updateProgLock = new();
    private double? _updateProgPercent, _updateProgDownloaded, _updateProgTotal, _updateProgSpeed, _updateProgLastDownloaded;
    private DateTime _updateProgLastAt = DateTime.MinValue;
    private int _updateStage;
    private bool _isReleasing;
    private bool _syncingCheckAll;
    private bool _syncingGlass;
    private bool _loaded;
    private TrayIconService? _tray;
    private bool _allowExit;
    private bool _sessionEnding;
    private bool _closePromptInProgress;
    private bool _skipBoundsSave;
    private bool _trayTipShown;
    private bool _batteryPaused;
    private bool _syncingCloseAction;
    private string _lastPageName = "PageOverview";
    private readonly DispatcherTimer _batteryTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly Services.Battery.BatteryRefreshMonitor _batteryRefresh = new();
    private readonly Services.Battery.BatteryEventMonitor _batteryEvents = new();
    private readonly DispatcherTimer _batteryEventTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private bool _batteryImmediateWake;
    private HashSet<string> _batteryAwakeBefore = new(StringComparer.OrdinalIgnoreCase);
    private PeripheralCapsuleWindow? _capsule;
    private AiQuotaCapsuleWindow? _quotaCapsule;
    private bool _usageBusy;
    private PeripheralSnapshot? _batterySnap;
    private bool _batteryUiReady;
    private bool _batteryBusy;
    private BatteryToastWindow? _batteryToast;
    private readonly Queue<BatteryAlert> _batteryAlertQueue = new();

    // 窄窗口响应式布局（komorebi 平铺等窄宽度场景）
    private readonly Dictionary<FrameworkElement, Thickness> _responsiveMargins = new();
    private readonly Dictionary<FrameworkElement, Thickness> _responsivePaddings = new();
    private bool? _compactLayout;
    private bool _applyingResponsive;
    private Visibility _devResetWideVisibility = Visibility.Collapsed;

    // 软件推荐
    private bool _picksUiReady;
    private List<RecommendedApp> _picksAll = new();
    private string _pickCategory = "全部推荐";
    private string _picksScanSummary = "";
    private int _picksScanToken;
    private DateTime _picksScannedAt = DateTime.MinValue;

    // 桌面布局
    private readonly DispatcherTimer _layoutTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer _layoutRestoreDelay = new() { Interval = TimeSpan.FromMilliseconds(1600) };
    private bool _layoutUiReady;
    private bool _layoutBusy;
    private bool _layoutRestoring;
    private DateTime _lastDisplayChange = DateTime.MinValue;
    private List<DesktopLayout> _layouts = new();
    private List<DesktopLayout> _layoutBaselines = new();
    private DesktopReadResult? _layoutCurrent;
    private bool _layoutExitSaved;
    private bool _layoutHotkeysRegistered;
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
        ApplyNavIcons();
        Application.Current.SessionEnding += MainWindow_SessionEnding;
#if DEV_EDITION
        ApplyDevEditionIcon();
        if (BtnDevResetSidebar != null) BtnDevResetSidebar.Visibility = Visibility.Visible;
#endif
        UpdateStepList.ItemsSource = _updateSteps;
        ReleaseStepList.ItemsSource = _releaseSteps;
        _updateProgressTimer.Tick += (_, _) => UpdateElapsedUi();
        _snackTimer.Tick += (_, _) => HideSnack();
        _batteryTimer.Tick += async (_, _) => await BatteryTimerTickAsync();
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
            UsageTimeService.SaveIfDueInBackground();
            if (NavTimeUse?.IsChecked == true)
            {
                TimeLiveText.Text = !UsageTimeService.Enabled
                    ? "记录已暂停（点右侧「继续记录」恢复）"
                    : app.Length > 0
                        ? $"正在记录 · {app}"
                        : UsageTimeService.IsIdle
                            ? $"空闲中，已暂停记录（超过 {Math.Max(1, _settings.UsageIdleSeconds / 60)} 分钟无操作）"
                            : "正在记录 · 暂未识别到前台应用";
                TimeLiveText.ToolTip = TimeLiveText.Text;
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
            _settings.LastPage = _lastPageName;
            Storage.SaveSettings(_settings);
        }
        catch { }
    }

    // ==================== 窗口外观 ====================
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const long WS_CAPTION = 0x00C00000L;
    private const long WS_EX_WINDOWEDGE = 0x00000100L;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;

    /// <summary>
    /// komorebi 等平铺窗口管理器只接管带 WS_CAPTION + WS_THICKFRAME + WS_EX_WINDOWEDGE 的窗口。
    /// WPF 的 WindowStyle=None 不会带 WS_CAPTION，这里补上标志位（不改 Maxxing 自己的无边框界面）。
    /// </summary>
    private static void EnsureWindowManagerEligible(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        long exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        long newStyle = style | WS_CAPTION;
        long newExStyle = exStyle | WS_EX_WINDOWEDGE;
        if (newStyle == style && newExStyle == exStyle) return;
        SetWindowLongPtr(hwnd, GWL_STYLE, new IntPtr(newStyle));
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(newExStyle));
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            EnsureWindowManagerEligible(hwnd);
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
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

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
    private const int WM_DEVICECHANGE = 0x0219;
    private const int WM_POWERBROADCAST = 0x0218;
    private const int DBT_DEVICEARRIVAL = 0x8000;
    private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
    private const int DBT_DEVNODES_CHANGED = 0x0007;
    private const int PBT_APMSUSPEND = 0x0004;
    private const int PBT_APMRESUMEAUTOMATIC = 0x0012;
    private const int PBT_APMRESUMESUSPEND = 0x0007;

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
        else if (msg == WM_DEVICECHANGE)
        {
            int evt = wParam.ToInt32() & 0xFFFF;
            if (evt == DBT_DEVICEARRIVAL || evt == DBT_DEVICEREMOVECOMPLETE || evt == DBT_DEVNODES_CHANGED)
                Dispatcher.BeginInvoke(new Action(() => OnBatteryDeviceChanged(evt)));
        }
        else if (msg == WM_POWERBROADCAST)
        {
            int evt = wParam.ToInt32() & 0xFFFF;
            if (evt == PBT_APMSUSPEND)
                Dispatcher.BeginInvoke(new Action(OnBatterySystemSuspending));
            else if (evt == PBT_APMRESUMEAUTOMATIC || evt == PBT_APMRESUMESUSPEND)
                Dispatcher.BeginInvoke(new Action(OnBatterySystemResumed));
        }
        else if (msg == 0x0312) // WM_HOTKEY
        {
            int id = wParam.ToInt32();
            if (id >= 0x4C00 && id < 0x4C20)
            {
                int slot = id & 0x0F;
                bool save = (id & 0x10) != 0;
                Dispatcher.BeginInvoke(new Action(async () => await HandleLayoutHotkeyAsync(slot, save)));
            }
            else if (id == TodoHotkeyId)
            {
                Dispatcher.BeginInvoke(new Action(ShowTodoQuickCapture));
            }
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
    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (string.Equals(_settings?.CloseAction, "exit", StringComparison.OrdinalIgnoreCase)) ExitApplication();
        else HideToTray();
    }

    /// <summary>所有测试模式进程（--xxx-ui-test / --xxx-test / --tray-menu-ui-test / --selftest / --unittest 等）：不注册真托盘、关窗直接退出且数据目录自动隔离。</summary>
    internal static bool IsUiTestProcess => Storage.IsTestMode;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (IsUiTestProcess)
        {
            _allowExit = true;
            try { _tray?.Dispose(); } catch { }
            _tray = null;
            base.OnClosing(e);
            return;
        }
        if (_sessionEnding) _allowExit = true;
        if (!_allowExit)
        {
            // 首次点击 ×：像 QQ 一样先询问「最小化到托盘 / 直接退出」，支持勾选不再提醒
            if (!_closePromptInProgress && _settings != null && !_settings.CloseActionPrompted)
            {
                e.Cancel = true;
                try { ShowMainWindow(); } catch { }
                PromptCloseActionAndApply();
                return;
            }
            if (string.Equals(_settings?.CloseAction, "exit", StringComparison.OrdinalIgnoreCase))
            {
                _allowExit = true;
                try { _tray?.Dispose(); } catch { }
                _tray = null;
                AutoSaveLayoutOnExit();
                base.OnClosing(e);
                SaveWindowBounds();
                return;
            }
            e.Cancel = true;
            HideToTray();
            return;
        }
        AutoSaveLayoutOnExit();
        try { _tray?.Dispose(); } catch { }
        _tray = null;
        base.OnClosing(e);
        if (_allowExit && !IsUiTestProcess) SaveWindowBounds();
    }

    private void MainWindow_SessionEnding(object? sender, SessionEndingCancelEventArgs e)
    {
        // 系统关机/注销时绝不弹模态框或拦截关闭，直接标记允许退出
        _sessionEnding = true;
        _allowExit = true;
    }

    private void PromptCloseActionAndApply()
    {
        if (_closePromptInProgress || _settings == null) return;
        _closePromptInProgress = true;
        try
        {
            var res = AppDialog.PromptCloseAction(this, _settings.CloseAction);
            if (!res.Confirmed)
            {
                ShowMainWindow();
                return;
            }
            _settings.CloseAction = res.Action == "exit" ? "exit" : "tray";
            if (res.DontAskAgain) _settings.CloseActionPrompted = true;
            Storage.SaveSettings(_settings);
            SyncCloseActionRadios();

            if (_settings.CloseAction == "exit")
            {
                _allowExit = true;
                try { _tray?.Dispose(); } catch { }
                _tray = null;
                AutoSaveLayoutOnExit();
                SaveWindowBounds();
                Close();
            }
            else
            {
                HideToTray();
            }
        }
        catch
        {
            try { ShowMainWindow(); } catch { }
        }
        finally { _closePromptInProgress = false; }
    }

    private void InitTray()
    {
        if (IsUiTestProcess) return;
        if (_tray != null) return;
        _tray = new TrayIconService(Storage.IsDevEdition ? "Maxxing 开发版" : "Maxxing");
        _tray.OpenRequested += () => Dispatcher.BeginInvoke(new Action(ShowMainWindow));
        _tray.TodoRequested += () => Dispatcher.BeginInvoke(new Action(ShowTodoQuickCapture));
        _tray.ExitRequested += () => Dispatcher.BeginInvoke(new Action(ExitApplication));
        _tray.SettingsRequested += () => Dispatcher.BeginInvoke(new Action(() => { ShowMainWindow(); NavSettings.IsChecked = true; }));
        _tray.CheckUpdateRequested += () => Dispatcher.BeginInvoke(new Action(async () => { ShowMainWindow(); await CheckSelfUpdateAsync(); }));
        _tray.ToggleBatteryRequested += () => Dispatcher.BeginInvoke(new Action(ToggleBatteryMonitorPaused));
        _tray.UpdateBatteryPauseLabel(_batteryPaused);
    }

    private void ToggleBatteryMonitorPaused()
    {
        _batteryPaused = !_batteryPaused;
        if (_settings != null)
        {
            _settings.BatteryMonitorPaused = _batteryPaused;
            Storage.SaveSettings(_settings);
        }
        _tray?.UpdateBatteryPauseLabel(_batteryPaused);
        if (!_batteryPaused)
        {
            // 从暂停恢复：按“刚启动”的节奏追查，而不是等下一个 30 秒整点。
            _batteryRefresh.BeginStartup();
            _ = BatteryStartupPollAsync();
        }
        else _batteryRefresh.Reset();
        if (NavBattery?.IsChecked == true)
            ShowBatteryBanner(!_batteryPaused, _batteryPaused
                ? "已暂停后台电量监控（不再定时查询）；可在托盘右键菜单点「继续电量监控」恢复。"
                : "已恢复后台电量监控：常规每 30 秒查询一次，启动、唤醒或插拔设备后会自动加密追查。");
        if (TxtBatteryUpdated != null && _batteryPaused) TxtBatteryUpdated.Text = "后台电量监控已暂停 · 可在托盘右键菜单恢复";
    }

    private void HideToTray()
    {
        InitTray();
        SaveWindowBounds();
        Hide();
        if (!_trayTipShown)
        {
            _trayTipShown = true;
            string appTitle = Storage.IsDevEdition ? "Maxxing 开发版" : "Maxxing";
            _tray?.ShowBalloon(appTitle, "已最小化到系统托盘，点击托盘图标可重新打开；右键可退出或暂停电量监控。");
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

    private bool _isExiting;

    private void ExitApplication()
    {
        if (_isExiting) return;
        _isExiting = true;
        _allowExit = true;
        ShowInTaskbar = false;
        try { _tray?.Dispose(); } catch { }
        _tray = null;
        try { Application.Current.Shutdown(0); } catch { }
    }

    /// <summary>外部 --exit 指令（或软件内更新/替换前的退出指令）触发的优雅退出：销毁托盘、保存窗口位置、关窗退出并释放单实例锁。</summary>
    internal void ExitApplicationFromExternal()
    {
        try { if (!_skipBoundsSave) SaveWindowBounds(); } catch { }
        ExitApplication();
    }

    /// <summary>测试或 OnExit 统一收尾：置 _allowExit=true 并销毁托盘句柄。</summary>
    internal void PrepareForFinalExit()
    {
        _allowExit = true;
        ShowInTaskbar = false;
        try { _tray?.Dispose(); } catch { }
        _tray = null;
    }

    internal bool HasTrayForTest => _tray != null;

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (BtnMaxIcon != null) BtnMaxIcon.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    // ==================== 启动 ====================
    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        CaptureResponsiveBaseline();
        _settings = Storage.LoadSettings();
        Services.AppLog.Info($"启动 Maxxing {CurrentVersionText} · {Storage.EditionName}");
        if (TxtAboutVersion != null) TxtAboutVersion.Text = "版本 " + CurrentVersionText + " · " + Storage.EditionName;
        Title = Storage.IsDevEdition ? "Maxxing 开发版" : "Maxxing";
        ToggleDeep.IsChecked = _settings.DeepCheck;
        _batteryPaused = _settings.BatteryMonitorPaused;
        SyncCloseActionRadios();
        UpdateDeepOffHints();
        TxtDataDir.Text = Storage.DataDir;
        InitInteractionLayer();
        InitTodoPage();
        InitAdminState();
        LoadHistory();
        GlassSlider.Value = Math.Clamp(_settings.GlassLevel, 0, 100);
        ApplyGlass(_settings.GlassLevel, syncControls: true);
        _batteryUiReady = true;
        ChkBatteryCapsule.IsChecked = _settings.PeripheralCapsuleEnabled;
        if (ChkBatteryCapsuleTransparent != null) ChkBatteryCapsuleTransparent.IsChecked = _settings.CapsuleTransparentBackground;
        UpdateBatteryThresholdButton();
        if (!_batteryPaused)
        {
            _batteryRefresh.BeginStartup();
            _ = BatteryStartupPollAsync();
        }
        StartBatteryEventMonitor();
        _picksUiReady = true;
        _usageUiReady = true;
        if (ChkQuotaCapsule != null) ChkQuotaCapsule.IsChecked = _settings.AiQuotaCapsuleEnabled;
        if (ChkQuotaCapsuleTransparent != null) ChkQuotaCapsuleTransparent.IsChecked = _settings.CapsuleTransparentBackground;
        RefreshUsageData(silent: true);
        _usageTimer.Start();
        _layoutUiReady = true;
        InitDesktopLayout();
        _layoutTimer.Start();
        if (_settings.DesktopAutoRestoreOnStart)
            _ = RestoreLayoutOnStartupAsync();
        var startupArgs = Environment.GetCommandLineArgs();
        if (_settings.DesktopStartInTray || startupArgs.Any(a => string.Equals(a, "--background", StringComparison.OrdinalIgnoreCase)))
            Dispatcher.BeginInvoke(new Action(HideToTray));
        InitGuard();
        _guardTimer.Start();
        RestoreLastPage();
        ApplyResponsiveLayout(force: true);
        ShowNotScannedEmptyStates();
        _ = RefreshLeftoversAsync();
        if (Storage.IsDevEdition)
        {
            // 开发版：界面与正常版一致，只在左下角多一个重置按钮；启动时不自动检测软件更新，由用户手动点「重新扫描」。
            DevResetService.CleanupOldResets();
            ShowDevUnscannedOverview();
        }
        else
        {
            await RescanAsync();
        }
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyResponsiveLayout();
    }

    private void CaptureResponsiveBaseline()
    {
        if (_responsiveMargins.Count > 0) return;
        _devResetWideVisibility = BtnDevResetSidebar?.Visibility ?? Visibility.Collapsed;

        var pages = new FrameworkElement?[]
        {
            PageOverview, PageVerified, PageGreen, PageBattery,
            PageRelease, PagePicks, PageLayout, PageUsage, PageTimeUse, PageTodo, PageHistory, PageSettings, PageAbout
        };
        foreach (var page in pages)
        {
            if (page == null) continue;
            CollectResponsiveMetrics(page);
        }
    }

    private void CollectResponsiveMetrics(DependencyObject parent)
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement fe)
            {
                var m = fe.Margin;
                if (m.Left >= 29.5 && m.Left <= 30.5 && !_responsiveMargins.ContainsKey(fe))
                    _responsiveMargins[fe] = m;
                if (fe is Control ctl)
                {
                    var p = ctl.Padding;
                    if (p.Left >= 29.5 && p.Left <= 30.5 && !_responsivePaddings.ContainsKey(fe))
                        _responsivePaddings[fe] = p;
                }
                else if (fe is Border bd)
                {
                    var p = bd.Padding;
                    if (p.Left >= 29.5 && p.Left <= 30.5 && !_responsivePaddings.ContainsKey(fe))
                        _responsivePaddings[fe] = p;
                }
            }
            CollectResponsiveMetrics(child);
        }
    }

    private void ApplyResponsiveLayout(bool force = false)
    {
        if (_applyingResponsive) return;
        if (!force && !_loaded) return;
        if (double.IsNaN(ActualWidth) || ActualWidth <= 0) return;

        bool compact = ActualWidth < 1040;
        if (!force && _compactLayout == compact) return;
        bool changed = _compactLayout != compact;
        _compactLayout = compact;
        _applyingResponsive = true;
        try
        {
            // 1. 侧边栏：窄屏收成 68px 图标栏
            SidebarColumn.Width = new GridLength(compact ? 68 : 286);
            SidebarBorder.Margin = compact ? new Thickness(10, 10, 0, 10) : new Thickness(14, 14, 0, 14);
            SidebarBorder.CornerRadius = compact ? UiTokens.RadiusLg : UiTokens.RadiusXl;
            SidebarBrandPanel.Margin = compact ? new Thickness(0, 12, 0, 6) : new Thickness(20, 16, 16, 6);
            SidebarBrandPanel.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            SidebarBrandText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            ImgBrandLogo.Width = compact ? 36 : 44;
            ImgBrandLogo.Height = compact ? 36 : 44;

            BtnRescan.Height = compact ? 36 : 42;
            BtnRescan.Margin = compact ? new Thickness(9, 4, 9, 2) : new Thickness(16, 4, 16, 2);
            BtnRescan.Padding = compact ? new Thickness(0) : new Thickness(14, 0, 14, 0);
            BtnRescan.HorizontalContentAlignment = HorizontalAlignment.Center;
            RescanLabel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            BtnRescan.ToolTip = compact ? "重新扫描" : null;

            NavGroupOverview.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            NavGroupUpdate.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            NavGroupLocal.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            NavGroupProductivity.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            NavGroupTools.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;

            var compactNav = (Style)FindResource("CompactNavRadio");
            var normalNav = (Style)FindResource("NavRadio");
            var navItems = new (RadioButton Rb, string Tip)[]
            {
                (NavOverview, "总览"), (NavVerified, "可更新"),
                (NavHistory, "更新记录"), (NavGreen, "绿色版"), (NavPicks, "软件推荐"), (NavBattery, "外设电量"),
                (NavTodo, "待办记事"), (NavRelease, "解除占用"), (NavLayout, "桌面布局"), (NavUsage, "AI 额度"), (NavFreeTier, "AI额度白嫖榜"), (NavTimeUse, "使用时长"),
                (NavSettings, "设置"), (NavAbout, "关于")
            };
            foreach (var (rb, tip) in navItems)
            {
                if (rb == null) continue;
                rb.Style = compact ? compactNav : normalNav;
                rb.ToolTip = compact ? tip : null;
            }
            ApplyNavIcons();


            BtnDevResetSidebar.Visibility = compact ? Visibility.Collapsed : _devResetWideVisibility;
            TopBarRow.Height = new GridLength(compact ? 38 : 50);
            TopBarButtons.Margin = compact ? new Thickness(0, 0, 8, 0) : new Thickness(0, 0, 12, 0);

            // 2. 页面边距与 Padding 收紧
            foreach (var kv in _responsiveMargins)
            {
                if (!compact) { kv.Key.Margin = kv.Value; continue; }
                var m = kv.Value;
                double top = m.Top <= 6 ? 2 : Math.Min(m.Top, 12);
                double bottom = m.Bottom <= 0 ? 0 : Math.Min(m.Bottom, 20);
                double right = m.Right <= 22 ? 12 : 16;
                kv.Key.Margin = new Thickness(16, top, right, bottom);
            }
            foreach (var kv in _responsivePaddings)
            {
                var p = compact ? new Thickness(16, 10, 16, 18) : kv.Value;
                if (kv.Key is Control ctl2) ctl2.Padding = p;
                else if (kv.Key is Border bd2) bd2.Padding = p;
            }

            // 3. 外设电量工具条：宽屏单行，窄屏上下两行并可折行
            if (compact)
            {
                Grid.SetRow(BatteryToolbarActions, 1);
                Grid.SetColumn(BatteryToolbarActions, 0);
                Grid.SetColumnSpan(BatteryToolbarActions, 2);
                BatteryToolbarActions.Margin = new Thickness(0, 10, 0, 0);
                BatteryToolbarActions.HorizontalAlignment = HorizontalAlignment.Stretch;
                TxtBatteryUpdated.Margin = new Thickness(0);
                TxtBatteryUpdated.TextAlignment = TextAlignment.Left;
                BatteryToolbarCard.Padding = new Thickness(16, 12, 16, 12);
            }
            else
            {
                Grid.SetRow(BatteryToolbarActions, 0);
                Grid.SetColumn(BatteryToolbarActions, 1);
                Grid.SetColumnSpan(BatteryToolbarActions, 1);
                BatteryToolbarActions.Margin = new Thickness(12, 0, 0, 0);
                BatteryToolbarActions.HorizontalAlignment = HorizontalAlignment.Right;
                TxtBatteryUpdated.Margin = new Thickness(0, 0, 16, 0);
                TxtBatteryUpdated.TextAlignment = TextAlignment.Left;
                BatteryToolbarCard.Padding = new Thickness(24, 16, 24, 16);
            }

            // 4. 总览页头部：窄屏下右侧统计移到标题下方
            if (compact)
            {
                Grid.SetRow(OverviewHeaderStats, 1);
                Grid.SetColumn(OverviewHeaderStats, 0);
                Grid.SetColumnSpan(OverviewHeaderStats, 2);
                OverviewHeaderStats.HorizontalAlignment = HorizontalAlignment.Left;
                OverviewHeaderStats.Margin = new Thickness(0, 10, 0, 0);
            }
            else
            {
                Grid.SetRow(OverviewHeaderStats, 0);
                Grid.SetColumn(OverviewHeaderStats, 1);
                Grid.SetColumnSpan(OverviewHeaderStats, 1);
                OverviewHeaderStats.HorizontalAlignment = HorizontalAlignment.Right;
                OverviewHeaderStats.Margin = new Thickness(0);
            }

            // 5. 固定列卡片在窄屏改为少列
            PicksListPanel.Columns = compact ? 2 : 3;
            LayoutListPanel.Columns = compact ? 2 : 3;
            TimeStatPanel.Columns = compact ? 2 : 4;
            ApplyTodoResponsive(compact);

            if (changed && _batteryUiReady && _batterySnap != null && !_batteryBusy)
            {
                Dispatcher.BeginInvoke(new Action(() => { if (_batterySnap != null) RenderBatteryCards(_batterySnap); }), DispatcherPriority.Background);
            }
        }
        finally
        {
            _applyingResponsive = false;
        }
    }

    private void ShowDevUnscannedOverview()
    {
        TxtOverviewSub.Text = "点击左侧「重新扫描」，或按 F5 手动检测本机软件更新。";
        TxtLastScan.Text = "上次扫描：未扫描";
        TxtHeroTitle.Text = "尚未扫描";
        TxtHeroNumber.Text = "—";
        TxtHeroSub.Text = "启动时不自动检测更新。点击左侧「重新扫描」或按 F5 开始。";
        TxtHeroHint.Text = "手动扫描模式";
        BtnHeroUpdate.IsEnabled = false;
        TxtStatVerified.Text = "—";
        TxtStatUncertain.Text = "—";
        TxtStatPortable.Text = "—";
        TxtPreviewEmpty.Text = "尚未扫描。点击左侧「重新扫描」或按 F5 开始检测。";
        TxtPreviewEmpty.Visibility = Visibility.Visible;
    }

    private void DevResetAll_Click(object sender, RoutedEventArgs e)
    {
        if (!Storage.IsDevEdition) return;
        if (!AppDialog.Confirm(this, "重置开发版数据",
                "将清空开发版在本机的全部数据：设置、AI 平台凭据、额度缓存、历史记录、桌面布局、使用时长、电量记录、日志和备份。\n\n正常版数据不会受影响。清空后应用会自动重启，回到第一次打开时的状态。",
                "重置并重启", "取消", DialogTone.Error)) return;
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
        try { _scanCts?.Cancel(); } catch { }
        _snackTimer.Stop();
        _batteryTimer.Stop();
        _batteryEventTimer.Stop();
        try { _batteryEvents.Stop(); } catch { }
        UnregisterLayoutHotkeys();
        StopTodoRuntime();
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
        ("关闭", 0), ("超薄", 18), ("薄", 38), ("标准", 62), ("厚", 80), ("极厚", 96),
    };

    private static string GlassLevelName(int level)
    {
        if (level <= 0) return "关闭";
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

    private RadioButton[] PresetRadios => new[] { GlassPresetOff, GlassPresetThin1, GlassPresetThin2, GlassPresetStd, GlassPresetThick, GlassPresetUltra };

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

        if (TxtGlassLevel != null) TxtGlassLevel.Text = level == 0 ? "关闭 · 0%（无毛玻璃）" : $"{GlassLevelName(level)} · {level}%";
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

    // ==================== 轻提示与快捷键 ====================
    private void ShowSnack(string text, bool success = true, int ms = 2800, Action? action = null, string actionLabel = "撤销")
    {
        if (SnackBar == null || SnackText == null || string.IsNullOrWhiteSpace(text)) return;
        _snackToken++;
        _snackAction = action;
        SnackText.Text = text;
        SnackText.MaxWidth = action != null ? 440 : 560;
        if (SnackIcon != null)
        {
            SnackIcon.Text = success ? "\uE930" : "\uE946";
            SnackIcon.Foreground = Brush(success ? "#8FE3C3" : "#A9C7FF");
        }
        if (BtnSnackAction != null)
        {
            BtnSnackAction.Content = string.IsNullOrWhiteSpace(actionLabel) ? "撤销" : actionLabel;
            BtnSnackAction.Visibility = action != null ? Visibility.Visible : Visibility.Collapsed;
        }
        SnackBar.IsHitTestVisible = action != null;
        SnackBar.Visibility = Visibility.Visible;
        SnackBar.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
        SnackShift?.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
        _snackTimer.Stop();
        _snackTimer.Interval = TimeSpan.FromMilliseconds(ms);
        _snackTimer.Start();
    }

    private void SnackAction_Click(object sender, RoutedEventArgs e)
    {
        var action = _snackAction;
        _snackAction = null;
        HideSnack();
        try { action?.Invoke(); }
        catch (Exception ex) { try { AppLog.Info("轻提示操作失败：" + ex.Message); } catch { } }
    }

    private void HideSnack()
    {
        _snackTimer.Stop();
        if (SnackBar == null) return;
        _snackAction = null;
        if (BtnSnackAction != null) BtnSnackAction.Visibility = Visibility.Collapsed;
        SnackBar.IsHitTestVisible = false;
        int token = _snackToken;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        fade.Completed += (_, _) =>
        {
            if (token == _snackToken && SnackBar != null) SnackBar.Visibility = Visibility.Collapsed;
        };
        SnackBar.BeginAnimation(OpacityProperty, fade);
        SnackShift?.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, 6, TimeSpan.FromMilliseconds(160)));
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Handled) { base.OnPreviewKeyDown(e); return; }
        bool busyOverlay = (UpdateOverlay?.Visibility == Visibility.Visible) || (ReleaseOverlay?.Visibility == Visibility.Visible);

        if (TodoDetailOverlay?.Visibility == Visibility.Visible && e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            e.Handled = true;
            TodoEditSave_Click(this, new RoutedEventArgs());
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (TodoDetailOverlay?.Visibility == Visibility.Visible) { CloseTodoDetail(); e.Handled = true; return; }
            if (_isScanning) { RequestScanCancel(); e.Handled = true; return; }
            if (!busyOverlay && PageTodo?.Visibility == Visibility.Visible)
            {
                if (TxtTodoSearch != null && TxtTodoSearch.Text.Length > 0)
                {
                    ClearTodoSearch();
                    ShowSnack("已清空搜索");
                    e.Handled = true;
                    return;
                }
                if (TxtTodoQuickAdd != null && TxtTodoQuickAdd.Text.Length > 0)
                {
                    TxtTodoQuickAdd.Text = "";
                    if (TxtTodoQuickNote != null) TxtTodoQuickNote.Text = "";
                    if (TodoQuickNotePanel != null) TodoQuickNotePanel.Visibility = Visibility.Collapsed;
                    e.Handled = true;
                    return;
                }
                if (TxtTodoQuickNote != null && TxtTodoQuickNote.Text.Length > 0)
                {
                    TxtTodoQuickNote.Text = "";
                    if (TodoQuickNotePanel != null) TodoQuickNotePanel.Visibility = Visibility.Collapsed;
                    e.Handled = true;
                    return;
                }
                if (TodoQuickNotePanel?.Visibility == Visibility.Visible)
                {
                    TodoQuickNotePanel.Visibility = Visibility.Collapsed;
                    e.Handled = true;
                    return;
                }
            }
            if (!busyOverlay && PageVerified?.Visibility == Visibility.Visible && SearchBox != null && SearchBox.Text.Length > 0)
            {
                SearchBox.Text = "";
                ShowSnack("已清空搜索");
                e.Handled = true;
                return;
            }
        }

        var action = ShortcutActionFor(e.Key, Keyboard.Modifiers);
        if (action == "shortcuts")
        {
            if (!busyOverlay && !_isScanning) { ShowShortcutHelp(); e.Handled = true; }
            return;
        }
        if (action == "search")
        {
            if (!busyOverlay && !_isScanning)
            {
                if (PageTodo?.Visibility == Visibility.Visible) FocusTodoSearch();
                else FocusVerifiedSearch();
                e.Handled = true;
            }
            return;
        }
        if (action == "rescan")
        {
            if (!busyOverlay && !_isScanning && !_isUpdating)
            {
                _ = RescanAsync(notifyCompletion: true);
                e.Handled = true;
            }
            return;
        }
        if (action != null && !busyOverlay && !_isScanning)
        {
            RadioButton? target = action switch
            {
                "PageOverview" => NavOverview,
                "PageVerified" => NavVerified,
                "PageHistory" => NavHistory,
                "PageGreen" => NavGreen,
                "PagePicks" => NavPicks,
                "PageBattery" => NavBattery,
                "PageTodo" => NavTodo,
                "PageRelease" => NavRelease,
                "PageSettings" => NavSettings,
                _ => null
            };
            if (target != null)
            {
                target.IsChecked = true;
                if (action == "PageTodo") FocusTodoQuickAdd();
                e.Handled = true;
                return;
            }
        }
        base.OnPreviewKeyDown(e);
    }

    internal static string? ShortcutActionFor(Key key, ModifierKeys modifiers)
    {
        bool ctrl = (modifiers & ModifierKeys.Control) != 0;
        bool alt = (modifiers & ModifierKeys.Alt) != 0;
        if (key == Key.F1) return "shortcuts";
        if (ctrl && key == Key.F) return "search";
        if (key == Key.F5 || (ctrl && key == Key.R)) return "rescan";
        if (!ctrl || alt) return null;
        return key switch
        {
            Key.D1 or Key.NumPad1 => "PageOverview",
            Key.D2 or Key.NumPad2 => "PageVerified",
            Key.D3 or Key.NumPad3 => "PageHistory",
            Key.D4 or Key.NumPad4 => "PageGreen",
            Key.D5 or Key.NumPad5 => "PagePicks",
            Key.D6 or Key.NumPad6 => "PageBattery",
            Key.D7 or Key.NumPad7 => "PageRelease",
            Key.D0 or Key.NumPad0 => "PageSettings",
            Key.T => "PageTodo",
            _ => null
        };
    }

    private void FocusVerifiedSearch()
    {
        if (NavVerified == null || SearchBox == null) return;
        if (NavVerified.IsChecked != true) NavVerified.IsChecked = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }), DispatcherPriority.Input);
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        if (SearchBox == null) return;
        bool hadText = SearchBox.Text.Length > 0;
        if (hadText) SearchBox.Text = "";
        SearchBox.Focus();
        if (hadText) ShowSnack("已清空搜索");
    }

    private void ShowShortcuts_Click(object sender, RoutedEventArgs e) => ShowShortcutHelp();

    private void ShowShortcutHelp()
    {
        string message =
            "窗口快捷键（Maxxing 在前台时生效）\n" +
            "Ctrl+F　可更新页聚焦搜索；在待办页聚焦待办搜索\n" +
            "Esc　　取消正在进行的扫描；关闭待办详情（有未保存修改会先确认）或清空当前搜索 / 快速输入\n" +
            "F5 / Ctrl+R　重新扫描本机软件\n" +
            "Ctrl+1~7　依次直达：总览、可更新（含待确认）、更新记录、绿色版、软件推荐、外设电量、解除占用\n" +
            "Ctrl+0　打开设置\n" +
            "Ctrl+T　打开待办记事并聚焦输入框\n" +
            "Enter　添加待办（在快速输入框里按 Shift+Enter 展开备注）\n" +
            "Ctrl+Enter　保存待办编辑；在待办备注框里快速添加\n" +
            "F1　　查看这份快捷键说明\n\n" +
            "待办全局热键（Maxxing 在后台也生效）\n" +
            "Alt+Shift+A　随时呼出 Maxxing 快速记一笔\n\n" +
            "桌面布局全局热键（任何时候生效）\n" +
            "Ctrl+Alt+1~5　恢复对应槽位的布局\n" +
            "Ctrl+Alt+Shift+1~5　把当前桌面保存到对应槽位";
        Dialogs.AppDialog.Info(this, "键盘快捷键", message);
    }

    // ==================== 导航 ====================
    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageOverview == null) return;
        if (ReferenceEquals(sender, NavFreeTier)) ShowPage(PageFreeTier);
        else if (ReferenceEquals(sender, NavOverview)) ShowPage(PageOverview);
        else if (ReferenceEquals(sender, NavVerified)) ShowPage(PageVerified);
        else if (ReferenceEquals(sender, NavGreen)) ShowPage(PageGreen);
        else if (ReferenceEquals(sender, NavPicks)) ShowPage(PagePicks);
        else if (ReferenceEquals(sender, NavBattery)) ShowPage(PageBattery);
        else if (ReferenceEquals(sender, NavTodo)) ShowPage(PageTodo);
        else if (ReferenceEquals(sender, NavRelease)) ShowPage(PageRelease);
        else if (ReferenceEquals(sender, NavLayout)) ShowPage(PageLayout);
        else if (ReferenceEquals(sender, NavUsage)) ShowPage(PageUsage);
        else if (ReferenceEquals(sender, NavTimeUse)) ShowPage(PageTimeUse);
        else if (ReferenceEquals(sender, NavHistory)) ShowPage(PageHistory);
        else if (ReferenceEquals(sender, NavSettings)) ShowPage(PageSettings);
        else if (ReferenceEquals(sender, NavAbout)) ShowPage(PageAbout);
    }

    private void RestoreLastPage()
    {
        // 记忆上次停留的页面；没有记录或名称不认识时回到总览
        var map = new Dictionary<string, RadioButton>(StringComparer.OrdinalIgnoreCase)
        {
            ["PageOverview"] = NavOverview, ["PageVerified"] = NavVerified, ["PageUncertain"] = NavVerified,
            ["PageGreen"] = NavGreen, ["PagePicks"] = NavPicks,
            ["PageBattery"] = NavBattery, ["PageTodo"] = NavTodo, ["PageRelease"] = NavRelease, ["PageLayout"] = NavLayout,
            ["PageUsage"] = NavUsage, ["PageTimeUse"] = NavTimeUse, ["PageHistory"] = NavHistory,
            ["PageSettings"] = NavSettings, ["PageAbout"] = NavAbout, ["PageFreeTier"] = NavFreeTier,
        };
        if (!string.IsNullOrEmpty(_settings?.LastPage) && map.TryGetValue(_settings.LastPage, out var rb) && rb != null)
            rb.IsChecked = true;
        else
        {
            NavOverview.IsChecked = true;
            ShowPage(PageOverview);
        }
    }

    private void SyncCloseActionRadios()
    {
        _syncingCloseAction = true;
        bool exit = string.Equals(_settings?.CloseAction, "exit", StringComparison.OrdinalIgnoreCase);
        if (CloseActionTray != null) CloseActionTray.IsChecked = !exit;
        if (CloseActionExit != null) CloseActionExit.IsChecked = exit;
        _syncingCloseAction = false;
    }

    private void CloseAction_Checked(object sender, RoutedEventArgs e)
    {
        if (!_loaded || _syncingCloseAction || _settings == null) return;
        if (sender is FrameworkElement fe && fe.Tag is string tag)
        {
            _settings.CloseAction = tag == "exit" ? "exit" : "tray";
            _settings.CloseActionPrompted = true;
            Storage.SaveSettings(_settings);
        }
    }

    private void ShowPage(FrameworkElement page)
    {
        _lastPageName = page.Name ?? "PageOverview";
        foreach (var p in new FrameworkElement[] { PageOverview, PageVerified, PageGreen, PagePicks, PageBattery, PageRelease, PageLayout, PageUsage, PageFreeTier, PageTimeUse, PageTodo, PageHistory, PageSettings, PageAbout })
            p.Visibility = ReferenceEquals(p, page) ? Visibility.Visible : Visibility.Collapsed;
        if (ReferenceEquals(page, PageFreeTier)) EnsureFreeTierPage();
        if (ReferenceEquals(page, PageBattery)) RefreshBatteryData(silent: true);
        if (ReferenceEquals(page, PageTodo)) RefreshTodoPageOnShow();
        if (ReferenceEquals(page, PagePicks) && _picksUiReady) RefreshPicksPage(force: false);
        if (ReferenceEquals(page, PageLayout) && _layoutUiReady) RefreshLayoutPage();
        if (ReferenceEquals(page, PageUsage) && _usageUiReady) RefreshUsageData(silent: true);
        if (ReferenceEquals(page, PageTimeUse)) RefreshTimeUsePage();
        if (IsLoaded) PlayPageEnter(page);
    }

    /// <summary>切换页面时做一次很轻的淡入上浮，让导航切换有回应但不拖沓。</summary>
    private static void PlayPageEnter(FrameworkElement page)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease };
        var slide = new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease };
        var tt = page.RenderTransform as TranslateTransform;
        if (tt == null || tt.IsFrozen)
        {
            tt = new TranslateTransform();
            page.RenderTransform = tt;
        }
        page.BeginAnimation(OpacityProperty, fade);
        tt.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private void GoVerified_Click(object sender, RoutedEventArgs e)
    {
        NavVerified.IsChecked = true;
    }

    // ==================== 扫描 ====================
    private async void Rescan_Click(object sender, RoutedEventArgs e)
    {
        await RescanAsync(notifyCompletion: true);
    }

    private async Task RescanAsync(bool notifyCompletion = false)
    {
        if (_isScanning || _isUpdating) return;
        _isScanning = true;
        TxtHeroTitle.Text = "正在扫描…";
        BtnRescan.IsEnabled = false;
        BtnUpdateSelected.IsEnabled = false;
        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;
        if (BtnScanCancel != null)
        {
            BtnScanCancel.IsEnabled = true;
            BtnScanCancel.Content = "取消扫描";
        }
        ScanOverlay.Visibility = Visibility.Visible;
        StartRingSpin(ScanRingRotate);
        TxtScanStage.Text = "正在准备更新清单…";
        TxtScanDetail.Text = "";
        ScanBar.BeginAnimation(ProgressBar.ValueProperty, null);
        ScanBar.Value = 4;
        bool scanSucceeded = false;
        try
        {
            var swScan = System.Diagnostics.Stopwatch.StartNew();
            var outcome = await Task.Run(() => ScanService.ScanAsync(p => Dispatcher.BeginInvoke(new Action(() => OnScanProgress(p))), _settings.DeepCheck, ct));
            swScan.Stop();
            AppLog.Info($"扫描完成（{swScan.Elapsed.TotalSeconds:0.0}s）：已安装 {outcome.InstalledCount} 项 / 关联 winget {outcome.WingetMatchedCount} 项；可更新 {outcome.VerifiedCount}、待确认 {outcome.UncertainCount}、已拦截 {outcome.InterceptedCount}、绿色版 {outcome.PortableCount}；winget {outcome.WingetVersion}；深核对={outcome.DeepCheck}；提示 {outcome.Notices.Count} 条。");
            foreach (var n in outcome.Notices) AppLog.Warn("扫描提示：" + n);
            ApplyOutcome(outcome);
            scanSucceeded = true;
            if (notifyCompletion)
                ShowSnack($"扫描完成：可更新 {outcome.VerifiedCount} 项，待确认 {outcome.UncertainCount} 项，绿色版 {outcome.PortableCount} 项");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            AppLog.Info("用户取消扫描，保留上一次结果。");
            ShowSnack("已取消扫描，保留上一次结果", success: false);
        }
        catch (Exception ex)
        {
            AppLog.Error("扫描失败", ex);
            ApplyScanFailure(ex.Message);
        }
        finally
        {
            _isScanning = false;
            _scanCts?.Dispose();
            _scanCts = null;
            if (BtnScanCancel != null)
            {
                BtnScanCancel.IsEnabled = true;
                BtnScanCancel.Content = "取消扫描";
            }
            BtnRescan.IsEnabled = true;
            StopRingSpin(ScanRingRotate);
            ScanOverlay.Visibility = Visibility.Collapsed;
            UpdateSelectionUi();
        }
        if (scanSucceeded)
            Dispatcher.BeginInvoke(new Action(PlayOverviewScanCelebration), DispatcherPriority.Loaded);
    }

    private void BtnScanCancel_Click(object sender, RoutedEventArgs e) => RequestScanCancel();

    private void RequestScanCancel()
    {
        if (!_isScanning || _scanCts == null || _scanCts.IsCancellationRequested) return;
        try { _scanCts.Cancel(); } catch { }
        if (BtnScanCancel != null)
        {
            BtnScanCancel.IsEnabled = false;
            BtnScanCancel.Content = "正在取消…";
        }
        if (TxtScanStage != null) TxtScanStage.Text = "正在取消扫描…";
        if (TxtScanDetail != null) TxtScanDetail.Text = "";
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
        if (v > ScanBar.Value) Motion.Tween(ScanBar, ProgressBar.ValueProperty, Math.Min(v, 99), Motion.Base);
    }

    private void ApplyScanFailure(string message)
    {
        TxtLastScan.Text = "上次扫描：失败";
        TxtLastScan.ToolTip = "扫描失败，请确认 winget 可用后点击「重新扫描」。\n" + message;
        Dialogs.AppDialog.Warn(this, "扫描失败", message);
    }

    private void ApplyOutcome(ScanOutcome outcome, bool recordSnapshot = true)
    {
        _outcome = outcome;
        foreach (var it in outcome.Items)
        {
            try { it.Icon = IconService.GetAppIcon(it.IconPath, it.FilePath, it.InstallDir, it.Name); } catch { }
        }

        var ignored = Storage.LoadIgnoredUpdates();
        _ignoredUpdateIds = new HashSet<string>(ignored.Select(i => i.Id).Where(id => !string.IsNullOrWhiteSpace(id)), StringComparer.OrdinalIgnoreCase);
        var active = outcome.Items.Where(i => !_ignoredUpdateIds.Contains(i.Id)).ToList();

        // 后端三分类保留：绿环 Verified 可直接更新，黄环 Uncertain 合入可更新页用颜色区分；
        // Intercepted 不再在界面展示。批量更新只取 _verifiedAll（绿环），绝不带上黄环。
        _verifiedAll = active.Where(i => i.Status == VerifyStatus.Verified).ToList();
        _updatableAll = active.Where(i => i.Status is VerifyStatus.Verified or VerifyStatus.Uncertain)
            .OrderBy(i => i.Status == VerifyStatus.Verified ? 0 : 1)
            .ToList();
        var excludedPortables = Storage.LoadExcludedPortables();
        _excludedPortableDirs = new HashSet<string>(excludedPortables.Select(p => NormalizeDirKey(p.DirPath)).Where(d => d.Length > 0), StringComparer.OrdinalIgnoreCase);
        _portablesAll = outcome.Portables.Where(p => !_excludedPortableDirs.Contains(NormalizeDirKey(p.DirPath)) && !_excludedPortableDirs.Contains(NormalizeDirKeySafe(p.ExePath))).ToList();
        if (BtnRestorePortables != null)
        {
            int excludedCount = excludedPortables.Count;
            BtnRestorePortables.Content = $"恢复已排除 ({excludedCount})";
            BtnRestorePortables.Visibility = excludedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        if (BtnRestoreIgnored != null)
        {
            int ignoredCount = ignored.Count;
            BtnRestoreIgnored.Content = $"恢复已忽略 ({ignoredCount})";
            BtnRestoreIgnored.Visibility = ignoredCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        SearchBox.Text = "";
        ListVerified.ItemsSource = _updatableAll;
        ListPreview.ItemsSource = _updatableAll.Take(5).ToList();
        ListGreen.ItemsSource = _portablesAll;

        int verifiedCount = _verifiedAll.Count;
        int uncertainCount = _updatableAll.Count - verifiedCount;
        int pcount = _portablesAll.Count;
        UpdateOverviewStatsAnimated(verifiedCount, uncertainCount, pcount, outcome.InstalledCount);
        if (!_interactionReady)
        {
            TxtStatVerified.Text = verifiedCount.ToString();
            TxtStatUncertain.Text = uncertainCount.ToString();
            TxtStatPortable.Text = pcount.ToString();
            TxtStatInstalled.Text = outcome.InstalledCount.ToString();
            TxtHeroNumber.Text = verifiedCount.ToString();
        }
        TxtStatInstalledSub.Text = $"项已安装（其中 {outcome.WingetMatchedCount} 项可由 winget 管理）";

        NavVerifiedCount.Text = _updatableAll.Count.ToString();
        NavGreenCount.Text = pcount.ToString();
        TxtChipVerified.Text = uncertainCount > 0
            ? $"{verifiedCount} 项可直接更新 · {uncertainCount} 项待确认"
            : $"{verifiedCount} 项可更新";
        TxtChipGreen.Text = $"{pcount} 项绿色版";
        TxtLastScan.Text = $"上次扫描：{outcome.ScanTime:yyyy-MM-dd HH:mm:ss}";
        TxtLastScan.ToolTip = outcome.Notices.Count > 0 ? string.Join("\n", outcome.Notices) : null;
        TxtHeroTitle.Text = "可直接更新";

        TxtHeroSub.Text = verifiedCount > 0
            ? (uncertainCount > 0
                ? $"{verifiedCount} 项可直接更新，另有 {uncertainCount} 项待确认已在「可更新」页用黄环标出。"
                : $"{verifiedCount} 项可直接更新，本机版本与最新清单已逐项核对。")
            : (uncertainCount > 0
                ? $"没有可直接更新的软件；另有 {uncertainCount} 项待确认已用黄环标出，可在「可更新」页查看。"
                : "所有纳入检测的软件都已是最新版本。");
        TxtHeroHint.Text = verifiedCount > 0 ? $"仅更新 {verifiedCount} 项绿环软件 · 逐项留痕" : "当前没有可直接更新的软件";
        BtnHeroUpdate.IsEnabled = verifiedCount > 0;

        TxtPreviewEmpty.Text = "本次扫描没有可更新或待确认的软件。";
        TxtPreviewEmpty.Visibility = _updatableAll.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyGreen.Visibility = _portablesAll.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _hasScanResult = true;
        SetEmptyState(TxtEmptyGreenIcon, TxtEmptyGreenTitle, TxtEmptyGreenSub, "\uE7B8", "#0A8C99", "没有发现绿色版软件", "本机没有找到位于独立目录、且没有安装记录的便携软件。");

        _syncingCheckAll = true;
        CheckAll.IsChecked = false;
        _syncingCheckAll = false;
        UpdateVerifiedEmptyState();
        UpdateSelectionUi();
        RefreshReleaseQuickChips();

        // 保存本次扫描快照供后续比对（不再显示黄色对比横幅）。
        try
        {
            if (recordSnapshot)
            {
                Storage.SaveScanSnapshot(new ScanSnapshot
                {
                    Time = outcome.ScanTime,
                    WingetVersion = outcome.WingetVersion,
                    InstalledCount = outcome.InstalledCount,
                    WingetMatchedCount = outcome.WingetMatchedCount,
                    VerifiedCount = verifiedCount,
                    UncertainCount = uncertainCount,
                    InterceptedCount = active.Count(i => i.Status == VerifyStatus.Intercepted),
                    PortableCount = outcome.PortableCount,
                    DeepCheck = outcome.DeepCheck,
                    Verified = _verifiedAll.Select(i => new ScanSnapshotEntry { Id = i.Id, Name = i.Name, From = i.InstalledVersion, To = i.AvailableVersion }).ToList(),
                    Uncertain = active.Where(i => i.Status == VerifyStatus.Uncertain).Select(i => new ScanSnapshotEntry { Id = i.Id, Name = i.Name, From = i.InstalledVersion, To = i.AvailableVersion }).ToList(),
                    Notices = outcome.Notices.Take(20).ToList(),
                });
            }
        }
        catch (Exception ex) { AppLog.Warn("保存扫描快照/对比失败：" + ex.Message); }

        _ = RefreshLeftoversAsync();
    }

    // ==================== 旧版本残留（更新后新版装到别处、旧目录还留在硬盘上） ====================

    private List<LeftoverItem> _leftovers = new();
    private bool _leftoverRefreshing;

    /// <summary>重新读 leftovers.json，校验目录还在不在，并到后台做“有没有被引用”的检查，最后刷新提示条。</summary>
    private async Task RefreshLeftoversAsync()
    {
        if (_leftoverRefreshing) return;
        _leftoverRefreshing = true;
        try
        {
            var entries = Storage.LoadLeftovers();
            var alive = entries.Where(e => !string.IsNullOrWhiteSpace(e.OldDir) && Directory.Exists(e.OldDir)).ToList();
            if (alive.Count != entries.Count) Storage.SaveLeftovers(alive);
            if (alive.Count == 0)
            {
                _leftovers = new List<LeftoverItem>();
                if (ListLeftovers != null) ListLeftovers.ItemsSource = _leftovers;
                UpdateLeftoverBannerUi();
                return;
            }

            bool sizeChanged = false;
            var items = await Task.Run(() =>
            {
                var list = new List<LeftoverItem>();
                foreach (var e in alive)
                {
                    if (e.SizeBytes <= 0)
                    {
                        var (bytes, files, complete) = LeftoverService.MeasureDir(e.OldDir);
                        e.SizeBytes = bytes; e.FileCount = files; e.SizeComplete = complete;
                        sizeChanged = true;
                    }
                    var it = new LeftoverItem(e);
                    try
                    {
                        var (inUse, reason) = LeftoverService.CheckInUse(e.OldDir);
                        it.InUse = inUse;
                        it.InUseReason = reason;
                    }
                    catch { }
                    try { it.Icon = IconService.GetAppIcon(e.IconPath, e.OldDir, e.Name); } catch { }
                    list.Add(it);
                }
                return list;
            });
            if (sizeChanged) Storage.SaveLeftovers(alive);

            _leftovers = items;
            if (ListLeftovers != null) ListLeftovers.ItemsSource = _leftovers;
            UpdateLeftoverBannerUi();
        }
        catch (Exception ex) { AppLog.Warn("刷新旧版本残留列表失败：" + ex.Message); }
        finally { _leftoverRefreshing = false; }
    }

    private void UpdateLeftoverBannerUi()
    {
        if (LeftoverBanner == null) return;
        int n = _leftovers.Count;
        LeftoverBanner.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (n == 0) return;
        long total = _leftovers.Sum(i => i.Entry.SizeBytes);
        string totalText = LeftoverService.FormatSize(total);
        TxtLeftoverTitle.Text = n == 1
            ? $"发现旧版本残留：{_leftovers[0].Name} 的旧版本还在硬盘上（{totalText}）"
            : $"发现 {n} 项旧版本残留，共 {totalText}";
        if (BtnLeftoverCleanAll != null) BtnLeftoverCleanAll.Visibility = n > 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RememberLeftover(LeftoverEntry entry)
    {
        try
        {
            var list = Storage.LoadLeftovers();
            list.RemoveAll(x => string.Equals(LeftoverService.Norm(x.OldDir), LeftoverService.Norm(entry.OldDir), StringComparison.OrdinalIgnoreCase));
            list.Insert(0, entry);
            if (list.Count > 30) list = list.Take(30).ToList();
            Storage.SaveLeftovers(list);
        }
        catch { }
    }

    private void LeftoverOpen_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not LeftoverItem it) return;
        try
        {
            if (Directory.Exists(it.OldDir))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{it.OldDir}\"") { UseShellExecute = true });
            else
                ShowSnack("这个旧目录已经不在了", false);
        }
        catch (Exception ex) { AppDialog.Warn(this, "打开失败", ex.Message); }
    }

    private async void LeftoverClean_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not LeftoverItem it) return;
        if (it.Busy || it.InUse) return;

        string msg = $"将把「{it.Name}」的旧版本目录整个移到回收站：\n\n{it.OldDir}\n（{it.SizeText}，{it.Entry.FileCount:N0} 个文件）\n\n" +
                     "· 只会移到回收站，不会直接删除，误删可以从回收站还原；\n" +
                     "· 如果有别的工具、脚本或配置写死了这个路径，它们可能会失效。\n\n确认清理吗？";
        if (!AppDialog.Confirm(this, "清理旧版本残留", msg, "移到回收站", "取消", DialogTone.Warn)) return;
        await CleanLeftoverCoreAsync(it);
    }

    private async void LeftoverCleanAll_Click(object sender, RoutedEventArgs e)
    {
        var targets = _leftovers.Where(i => !i.InUse && !i.Busy).ToList();
        if (targets.Count == 0) return;
        long total = targets.Sum(i => i.Entry.SizeBytes);
        string dirs = string.Join("\n", targets.Select(i => "· " + i.OldDir));
        string msg = $"将把以下 {targets.Count} 个旧目录移到回收站（共 {LeftoverService.FormatSize(total)}）：\n\n{dirs}\n\n" +
                     "· 只会移到回收站，不会直接删除，误删可以还原；\n" +
                     "· 如果有别的工具、脚本或配置写死了这些路径，它们可能会失效。\n\n确认清理吗？";
        if (!AppDialog.Confirm(this, "清理全部旧版本残留", msg, "全部移到回收站", "取消", DialogTone.Warn)) return;

        var cleaned = 0; var failed = new List<string>();
        foreach (var it in targets)
        {
            var (ok, _) = await CleanLeftoverCoreAsync(it, confirm: false, silent: true);
            if (ok) cleaned++; else failed.Add(it.Name);
        }
        if (cleaned > 0) ShowSnack($"已把 {cleaned} 个旧目录移到回收站");
        if (failed.Count > 0) AppDialog.Warn(this, "部分没有清理成功", $"以下软件有文件被占用或清理失败，可以稍后单独处理：\n{string.Join("、", failed)}");
    }

    /// <summary>把一条旧版本残留移到回收站：先复查有没有被引用，成功后从 leftovers.json 移除。</summary>
    private async Task<(bool ok, string error)> CleanLeftoverCoreAsync(LeftoverItem it, bool confirm = false, bool silent = false)
    {
        if (it.Busy) return (false, "正在处理");
        if (it.InUse)
        {
            if (!silent) AppDialog.Warn(this, "暂不建议清理", $"「{it.Name}」的旧目录现在还被引用：{it.InUseReason}。\n\n先关掉相关程序或快捷方式指向，再回来清理更稳妥。");
            return (false, it.InUseReason);
        }

        // 动手前再查一次：确认这期间没有进程起来、快捷方式没被改回去
        try
        {
            var (inUse2, reason2) = await Task.Run(() => LeftoverService.CheckInUse(it.OldDir));
            if (inUse2)
            {
                it.InUse = true;
                it.InUseReason = reason2;
                UpdateLeftoverBannerUi();
                if (!silent) AppDialog.Warn(this, "暂不建议清理", $"「{it.Name}」的旧目录刚刚被检测到还在被使用：{reason2}。\n\n先处理掉占用再清理更稳妥。");
                return (false, reason2);
            }
        }
        catch { }

        it.Busy = true;
        bool ok; string err;
        try
        {
            (ok, err) = await Task.Run(() =>
            {
                var r = LeftoverService.MoveDirectoryToRecycleBin(it.OldDir, out var e);
                return (r, e);
            });
        }
        finally { it.Busy = false; }

        if (ok)
        {
            try
            {
                var list = Storage.LoadLeftovers();
                list.RemoveAll(x => string.Equals(LeftoverService.Norm(x.OldDir), LeftoverService.Norm(it.OldDir), StringComparison.OrdinalIgnoreCase));
                Storage.SaveLeftovers(list);
            }
            catch { }
            _leftovers.Remove(it);
            if (ListLeftovers != null)
            {
                ListLeftovers.ItemsSource = null;
                ListLeftovers.ItemsSource = _leftovers;
            }
            UpdateLeftoverBannerUi();
            AppLog.Info($"旧版本残留已移到回收站：{it.Name} {it.OldDir}（{it.SizeText}）");
            if (!silent) ShowSnack($"已把「{it.Name}」的旧目录移到回收站（{it.SizeText}）");
            return (true, "");
        }

        AppLog.Warn($"旧版本残留清理失败：{it.Name} {it.OldDir}：{err}");
        if (!silent)
            AppDialog.Warn(this, "没有清理成功", $"没能把 {it.OldDir} 移到回收站：\n{err}\n\n可能还有文件被占用。可以先关闭相关程序，或点「打开旧目录」手动处理。");
        return (false, err);
    }

    private void LeftoverIgnore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not LeftoverItem it) return;
        try
        {
            var list = Storage.LoadLeftovers();
            list.RemoveAll(x => string.Equals(LeftoverService.Norm(x.OldDir), LeftoverService.Norm(it.OldDir), StringComparison.OrdinalIgnoreCase));
            Storage.SaveLeftovers(list);
        }
        catch { }
        _leftovers.Remove(it);
        if (ListLeftovers != null)
        {
            ListLeftovers.ItemsSource = null;
            ListLeftovers.ItemsSource = _leftovers;
        }
        UpdateLeftoverBannerUi();
        ShowSnack($"已保留「{it.OldDir}」，之后不再提示");
    }

    // ==================== 未扫描时的空状态 ====================
    private bool _hasScanResult;

    private void SetEmptyState(TextBlock? icon, TextBlock? title, TextBlock? sub, string glyph, string iconHex, string titleText, string subText)
    {
        if (icon != null) { icon.Text = glyph; icon.Foreground = Brush(iconHex); }
        if (title != null) title.Text = titleText;
        if (sub != null) sub.Text = subText;
    }

    /// <summary>首次扫描前，四个列表页显示「尚未扫描」空态，避免整页空白。</summary>
    private void ShowNotScannedEmptyStates()
    {
        if (_hasScanResult) return;
        SetEmptyState(TxtEmptyVerifiedIcon, TxtEmptyVerifiedTitle, TxtEmptyVerifiedSub, "\uE72C", "#66758C", "还没有扫描", "点击左侧「重新扫描」或按 F5 开始检测本机软件更新。");
        SetEmptyState(TxtEmptyGreenIcon, TxtEmptyGreenTitle, TxtEmptyGreenSub, "\uE72C", "#66758C", "还没有扫描", "扫描完成后，位于独立目录的便携软件会出现在这里。");
        EmptyVerified.Visibility = Visibility.Visible;
        EmptyGreen.Visibility = Visibility.Visible;
        if (BtnEmptyClearSearch != null) BtnEmptyClearSearch.Visibility = Visibility.Collapsed;
        if (BtnEmptyRescan != null) BtnEmptyRescan.Visibility = Visibility.Visible;
    }

    // ==================== 可更新列表交互 ====================
    private void UpdateVerifiedEmptyState()
    {
        bool filtered = SearchBox != null && SearchBox.Text.Trim().Length > 0;
        int shown = _updatableAll.Count;
        if (filtered)
            shown = (ListVerified.ItemsSource as IEnumerable<UpdateItem>)?.Count() ?? 0;

        if (shown == 0)
        {
            bool noUpdates = _updatableAll.Count == 0;
            EmptyVerified.Visibility = Visibility.Visible;
            if (!_hasScanResult)
            {
                SetEmptyState(TxtEmptyVerifiedIcon, TxtEmptyVerifiedTitle, TxtEmptyVerifiedSub, "\uE72C", "#66758C", "还没有扫描", "点击左侧「重新扫描」或按 F5 开始检测本机软件更新。");
            }
            else if (noUpdates)
            {
                SetEmptyState(TxtEmptyVerifiedIcon, TxtEmptyVerifiedTitle, TxtEmptyVerifiedSub, "\uE930", "#0E8F63", "全部已是最新", "本次扫描没有可更新的软件。");
            }
            else
            {
                SetEmptyState(TxtEmptyVerifiedIcon, TxtEmptyVerifiedTitle, TxtEmptyVerifiedSub, "\uE721", "#66758C", "没有匹配的软件", $"没有找到与“{SearchBox.Text.Trim()}”匹配的可更新软件。");
            }
            if (BtnEmptyClearSearch != null)
                BtnEmptyClearSearch.Visibility = !noUpdates && filtered ? Visibility.Visible : Visibility.Collapsed;
            if (BtnEmptyRescan != null)
                BtnEmptyRescan.Visibility = noUpdates ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            EmptyVerified.Visibility = Visibility.Collapsed;
        }
    }

    private List<UpdateItem> VisibleVerified()
        => (ListVerified?.ItemsSource as IEnumerable<UpdateItem>)?.ToList() ?? new List<UpdateItem>();

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ListVerified == null) return;
        string raw = SearchBox.Text ?? "";
        if (BtnClearSearch != null) BtnClearSearch.Visibility = raw.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (SearchMagnifier != null) SearchMagnifier.Visibility = raw.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        var q = raw.Trim();
        if (q.Length == 0) ListVerified.ItemsSource = _updatableAll;
        else
            ListVerified.ItemsSource = FilterVerifiedItems(_updatableAll, q);
        // 筛选变化后只保留当前可见结果的勾选，避免把隐藏项一起更新
        var visible = new HashSet<UpdateItem>(VisibleVerified());
        foreach (var it in _updatableAll)
            if (!visible.Contains(it)) it.IsSelected = false;
        UpdateVerifiedEmptyState();
        UpdateSelectionUi();
    }

    internal static List<UpdateItem> FilterVerifiedItems(IEnumerable<UpdateItem> source, string? query)
    {
        string q = (query ?? "").Trim();
        if (q.Length == 0) return source.ToList();
        return source.Where(i =>
            (i.Name ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)
            || (i.Id ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void UpdateSelectionUi()
    {
        var visible = VisibleVerified();
        var selectable = visible.Where(i => i.CanSelect).ToList();
        int count = selectable.Count(i => i.IsSelected);
        bool filtered = SearchBox != null && SearchBox.Text.Trim().Length > 0;
        TxtSelected.Text = filtered ? $"已选 {count} 项 · 列表共 {visible.Count} 项" : $"已选 {count} 项";
        BtnUpdateSelected.Content = count > 0
            ? (filtered ? $"更新筛选结果 ({count})" : $"更新所选 ({count})")
            : "更新所选";
        BtnUpdateSelected.IsEnabled = count > 0 && !_isUpdating && !_isScanning;
        if (CheckAll != null) CheckAll.IsEnabled = selectable.Count > 0 && !_isUpdating && !_isScanning;
        if (!_syncingCheckAll && CheckAll != null)
        {
            _syncingCheckAll = true;
            CheckAll.IsChecked = selectable.Count > 0 && count == selectable.Count;
            _syncingCheckAll = false;
        }
    }

    private void CheckAll_Click(object sender, RoutedEventArgs e)
    {
        bool c = CheckAll.IsChecked == true;
        foreach (var it in VisibleVerified()) it.IsSelected = c && it.CanSelect;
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

    private static string NormalizeDirKey(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try { return System.IO.Path.GetFullPath(path.Trim()).TrimEnd('\\', '/'); } catch { return path.Trim().TrimEnd('\\', '/'); }
    }

    private static string NormalizeDirKeySafe(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return "";
        try { return NormalizeDirKey(System.IO.Path.GetDirectoryName(exePath)); } catch { return ""; }
    }

    private void PortableExclude_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is PortableItem p)
            ExcludePortable(p, wrongJudgment: false);
    }

    private void PortableWrong_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is PortableItem p)
            ExcludePortable(p, wrongJudgment: true);
    }

    private void ExcludePortable(PortableItem p, bool wrongJudgment)
    {
        string dir = !string.IsNullOrWhiteSpace(p.DirPath) ? p.DirPath : System.IO.Path.GetDirectoryName(p.ExePath) ?? "";
        string key = NormalizeDirKey(dir);
        if (key.Length == 0) return;
        string title = wrongJudgment ? "纠正判断" : "排除这个目录？";
        string message = wrongJudgment
            ? $"「{p.Name}」被判定为绿色版，判定依据：\n{p.FactsSummary}\n位置：{dir}\n\n如果它其实是你用安装包装的，或者你确认这个判断不对，可以把它排除出绿色版列表——只会不再显示，不会删除或移动任何文件。"
            : $"不再把来自下面这个目录的软件列在绿色版列表里？只影响显示，不会删除或移动任何文件。\n\n{p.Name}\n{dir}";
        if (!Dialogs.AppDialog.Confirm(this, title, message, "排除此目录", "保持现状", Dialogs.DialogTone.Info)) return;
        var list = Storage.LoadExcludedPortables();
        if (!list.Any(x => string.Equals(NormalizeDirKey(x.DirPath), key, StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(new ExcludedPortable { DirPath = dir, Name = p.Name, Time = DateTime.Now });
            Storage.SaveExcludedPortables(list);
            AppLog.Info($"用户排除绿色版目录：{p.Name} · {dir}");
        }
        if (_outcome != null) ApplyOutcome(_outcome, recordSnapshot: false);
        ShowSnack(wrongJudgment ? $"已按你的判断排除「{p.Name}」" : $"已从绿色版列表排除「{p.Name}」");
    }

    private void RestorePortables_Click(object sender, RoutedEventArgs e)
    {
        var list = Storage.LoadExcludedPortables();
        if (list.Count == 0) return;
        int n = list.Count;
        if (!Dialogs.AppDialog.Confirm(this, "恢复已排除的目录？", $"将恢复之前排除的 {n} 个目录，重新在绿色版列表里显示。", "全部恢复", "取消", Dialogs.DialogTone.Info)) return;
        Storage.SaveExcludedPortables(new List<ExcludedPortable>());
        AppLog.Info($"用户恢复了 {n} 个已排除的绿色版目录");
        if (_outcome != null) ApplyOutcome(_outcome, recordSnapshot: false);
        ShowSnack($"已恢复 {n} 个绿色版目录");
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
        if (!Confirm("一键更新全部", $"将更新全部 {n} 项可直接更新（绿环）的软件。\n\n更新过程中可能弹出系统权限提示（UAC），请选择“是”；部分软件会自动关闭并重启。", "开始更新")) return;
        await RunUpdatesAsync(_verifiedAll.ToList());
    }

    private async void UpdateSelected_Click(object sender, RoutedEventArgs e)
    {
        if (_isUpdating || _isScanning) return;
        // 只更新当前可见（筛选后）列表里勾选的项，隐藏项不会被带上
        var items = VisibleVerified().Where(i => i.IsSelected && i.CanSelect).ToList();
        if (items.Count == 0) return;
        bool filtered = SearchBox != null && SearchBox.Text.Trim().Length > 0;
        string scope = filtered ? $"当前筛选结果中选中的 {items.Count} 项可直接更新的软件（搜索词：{SearchBox!.Text.Trim()}）" : $"选中的 {items.Count} 项可直接更新的软件";
        if (!Confirm("更新所选", $"将更新{scope}。\n\n更新过程中可能弹出系统权限提示（UAC），请选择“是”。", "开始更新")) return;
        await RunUpdatesAsync(items);
    }

    private async void ItemUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_isUpdating || _isScanning) return;
        if (sender is FrameworkElement fe && fe.DataContext is UpdateItem item && item.Status == VerifyStatus.Verified)
        {
            if (!Confirm("确认更新", $"将把「{item.Name}」从 {item.InstalledVersion} 更新到 {item.AvailableVersion}。\n\n更新方式：winget（{item.Id}）\n更新过程中该软件可能会被关闭并重启，或弹出 UAC 权限提示，请选择“是”。", "开始更新")) return;
            await RunUpdatesAsync(new List<UpdateItem> { item });
        }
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

    private void ItemOpenLocation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not UpdateItem item) return;
        try
        {
            if (!string.IsNullOrWhiteSpace(item.FilePath) && System.IO.File.Exists(item.FilePath))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{item.FilePath}\"") { UseShellExecute = true });
            }
            else if (!string.IsNullOrWhiteSpace(item.InstallDir) && System.IO.Directory.Exists(item.InstallDir))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{item.InstallDir}\"") { UseShellExecute = true });
            }
            else
            {
                Dialogs.AppDialog.Info(this, "没有找到安装位置", $"没有定位到「{item.Name}」的安装目录。可以在开始菜单打开它，再到「关于 / 检查更新」里手动确认。");
            }
        }
        catch (Exception ex)
        {
            Dialogs.AppDialog.Warn(this, "打开位置失败", ex.Message);
        }
    }

    private void ItemIgnore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not UpdateItem item) return;
        var ignored = Storage.LoadIgnoredUpdates();
        if (!ignored.Any(i => string.Equals(i.Id, item.Id, StringComparison.OrdinalIgnoreCase)))
        {
            ignored.Add(new IgnoredUpdate { Id = item.Id, Name = item.Name, Time = DateTime.Now });
            Storage.SaveIgnoredUpdates(ignored);
            AppLog.Info($"用户忽略更新项：{item.Name}（{item.Id}）");
        }
        if (_outcome != null) ApplyOutcome(_outcome, recordSnapshot: false);
        ShowSnack($"已忽略「{item.Name}」，可在可更新页右上角恢复");
    }

    private void RestoreIgnored_Click(object sender, RoutedEventArgs e)
    {
        var ignored = Storage.LoadIgnoredUpdates();
        if (ignored.Count == 0) return;
        int n = ignored.Count;
        if (!Dialogs.AppDialog.Confirm(this, "恢复已忽略的条目？", $"将恢复之前忽略的 {n} 个软件，重新显示在对应列表里。", "全部恢复", "取消", Dialogs.DialogTone.Info)) return;
        Storage.SaveIgnoredUpdates(new List<IgnoredUpdate>());
        AppLog.Info($"用户恢复了 {n} 个已忽略的更新项");
        if (_outcome != null) ApplyOutcome(_outcome, recordSnapshot: false);
        ShowSnack($"已恢复 {n} 个被忽略的软件");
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

    private static SolidColorBrush Brush(string hex) => UiTokens.Brush(hex) ?? (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

    /// <summary>让代码后置创建的面板跟随「毛玻璃浓度」滑块：背景与描边改用资源引用，滑块变化时实时刷新。</summary>
    private static void Glass(Border element, string? backgroundKey, string? borderKey)
    {
        if (backgroundKey != null) element.SetResourceReference(Border.BackgroundProperty, backgroundKey);
        if (borderKey != null) element.SetResourceReference(Border.BorderBrushProperty, borderKey);
    }

    private async Task RunUpdatesAsync(List<UpdateItem> items)
    {
        if (_isUpdating || _isScanning || items.Count == 0) return;
        _isUpdating = true;
        _updateCts?.Dispose();
        _updateCts = new CancellationTokenSource();
        ResetUpdateProgress();
        _updateElapsed.Restart();
        _updateProgressTimer.Start();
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
        if (BtnUpdateCancel != null)
        {
            BtnUpdateCancel.Visibility = Visibility.Visible;
            BtnUpdateCancel.IsEnabled = true;
            BtnUpdateCancel.Content = "取消更新";
        }
        if (TxtUpdateProgressDetail != null) TxtUpdateProgressDetail.Text = "已用时 00:00 · 正在准备…";
        if (items[0].Icon != null) ImgUpdateHero.Source = items[0].Icon;
        StartRingSpin(UpdateRingRotate);
        StartShimmer(UpdateShimmerShift);

        int ok = 0, fail = 0, canceled = 0, skipped = 0, idx = 0, leftoversFound = 0;
        var totalSw = Stopwatch.StartNew();
        for (int itemIndex = 0; itemIndex < items.Count; itemIndex++)
        {
            var item = items[itemIndex];
            if (_updateCts.IsCancellationRequested)
            {
                skipped = items.Count - itemIndex;
                for (int j = itemIndex; j < items.Count; j++)
                {
                    items[j].UpdateState = "Skipped";
                    items[j].UpdateMessage = "未执行（更新已取消）";
                    _currentUpdateStepViews[j].SetSkipped("未执行（更新已取消）", "");
                }
                break;
            }
            idx++;
            var stepView = _currentUpdateStepViews[itemIndex];
            ResetUpdateProgress();
            _updateElapsed.Restart();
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
            Action<string> rawProgress = raw =>
            {
                var p = UpdateService.TryParseProgress(raw);
                if (p == null) return;
                var now = DateTime.UtcNow;
                lock (_updateProgLock)
                {
                    if (p.DownloadedMb.HasValue)
                    {
                        if (_updateProgLastDownloaded.HasValue && _updateProgLastAt != DateTime.MinValue)
                        {
                            double dt = (now - _updateProgLastAt).TotalSeconds;
                            double dm = p.DownloadedMb.Value - _updateProgLastDownloaded.Value;
                            if (dt > 0.15 && dm >= 0) _updateProgSpeed = dm / dt;
                        }
                        _updateProgLastDownloaded = p.DownloadedMb.Value;
                        _updateProgLastAt = now;
                    }
                    if (p.TotalMb.HasValue) _updateProgTotal = p.TotalMb.Value;
                    if (p.DownloadedMb.HasValue) _updateProgDownloaded = p.DownloadedMb.Value;
                    if (p.Percent.HasValue) _updateProgPercent = p.Percent.Value;
                }
            };
            // 升级前先记下它现在装在哪个目录，升级成功后用来判断旧版本目录有没有被留下
            var oldDirs = LeftoverService.CaptureOldDirs(item);
            var (success, message, _) = await UpdateService.UpgradeAsync(item, line => Dispatcher.BeginInvoke(new Action(() =>
            {
                int next = ClassifyUpdateStage(line, stage);
                if (next != stage)
                {
                    stage = next;
                    ApplyUpdateStage(stage);
                }
            })), rawProgress, _updateCts.Token);
            sw.Stop();

            bool wasCanceled = message == "已取消更新";
            if (success)
            {
                ok++;
                item.UpdateState = "Success";
                item.UpdateMessage = $"✓ 已更新到 {item.AvailableVersion}";
                stepView.SetSuccess($"{sw.Elapsed.TotalSeconds:0.0} 秒", $"已更新到 {item.AvailableVersion}");
                ApplyUpdateStage(4);
                try
                {
                    // 新版装到了别处、旧目录还留在硬盘上？记一条“旧版本残留”，完成后在可更新页顶部提示清理
                    var leftover = await Task.Run(() => LeftoverService.DetectAfterUpgrade(item, oldDirs));
                    if (leftover != null)
                    {
                        RememberLeftover(leftover);
                        leftoversFound++;
                        string sizeText = LeftoverService.FormatSize(leftover.SizeBytes);
                        item.UpdateMessage = $"✓ 已更新到 {item.AvailableVersion} · 旧版本目录还留在 {leftover.OldDir}（{sizeText}）";
                        stepView.SetSuccess($"{sw.Elapsed.TotalSeconds:0.0} 秒", $"已更新到 {item.AvailableVersion} · 旧版残留 {sizeText}");
                        AppLog.Info($"旧版本残留：{item.Name} 旧目录 {leftover.OldDir}（{sizeText}），新版在 {leftover.NewDir}");
                    }
                }
                catch { }
            }
            else if (wasCanceled)
            {
                canceled++;
                item.UpdateState = "Canceled";
                item.UpdateMessage = "已取消更新";
                stepView.SetSkipped("已取消更新", "已取消");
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
                Engine = "winget",
                IconPath = item.IconPath ?? "",
            });
            AppLog.Info($"更新 {item.Name} {item.InstalledVersion} → {item.AvailableVersion}：{(success ? "成功" : wasCanceled ? "已取消" : "失败")}（{sw.Elapsed.TotalSeconds:0.0}s）{(success ? "" : " · " + message)}");
        }
        totalSw.Stop();
        _updateProgressTimer.Stop();
        _updateElapsed.Stop();
        if (BtnUpdateCancel != null) { BtnUpdateCancel.Visibility = Visibility.Collapsed; BtnUpdateCancel.IsEnabled = false; }

        LoadHistory();
        UpdateSelectionUi();

        // 完成态：停止动画，换成完成徽标与摘要
        StopRingSpin(UpdateRingRotate);
        StopShimmer(UpdateShimmerShift);
        UpdateRingSpinner.Visibility = Visibility.Collapsed;
        UpdatePhasePanel.Visibility = Visibility.Collapsed;
        UpdateShimmerTrack.Visibility = Visibility.Collapsed;
        UpdateHeroIconHost.Visibility = Visibility.Collapsed;
        UpdateHeroRing.Stroke = Brush(canceled > 0 ? "#F3D59A" : fail == 0 ? "#A9E3CE" : (ok > 0 ? "#F3D59A" : "#F1B8BE"));
        RevealDoneBadge(UpdateDoneBadge, UpdateDoneScale);
        if (canceled > 0)
        {
            TxtUpdateTitle.Text = "更新已取消";
            TxtUpdateSub.Text = $"成功 {ok} 项 · 已取消 {canceled} 项" + (skipped > 0 ? $" · 未执行 {skipped} 项" : "") + (fail > 0 ? $" · 失败 {fail} 项" : "");
            TxtUpdatePhase.Text = "已取消";
            TxtUpdateState.Text = "已停止当前更新，已完成的项不受影响；可点完成重新扫描。";
            TxtUpdateState.Foreground = Brush("#B86E00");
            if (TxtUpdateProgressDetail != null) TxtUpdateProgressDetail.Text = $"总用时 {FormatDuration(totalSw.Elapsed)}";
            BtnUpdateDone.Content = "完成并重新扫描";
        }
        else if (fail == 0)
        {
            TxtUpdateTitle.Text = "更新完成";
            TxtUpdateSub.Text = items.Count == 1 ? $"{items[0].Name} 已更新到 {items[0].AvailableVersion}" : $"{ok} 项应用已更新到最新版本";
            TxtUpdatePhase.Text = "全部完成";
            TxtUpdateState.Text = $"成功 {ok} 项 · 用时 {FormatDuration(totalSw.Elapsed)}" + (leftoversFound > 0 ? $" · 发现 {leftoversFound} 项旧版本残留（点完成后查看）" : "");
            TxtUpdateState.Foreground = Brush("#0E8F63");
            if (TxtUpdateProgressDetail != null) TxtUpdateProgressDetail.Text = $"总用时 {FormatDuration(totalSw.Elapsed)}";
            BtnUpdateDone.Content = "完成并重新扫描";
        }
        else
        {
            bool anyLock = _failedUpdateItems.Any(i => OccupancyRules.LooksLikeLockFailure(i.UpdateMessage));
            TxtUpdateTitle.Text = ok > 0 ? "部分更新完成" : "更新未完成";
            TxtUpdateSub.Text = $"成功 {ok} 项 · 失败 {fail} 项";
            TxtUpdatePhase.Text = ok > 0 ? "部分完成" : "未完成";
            TxtUpdateState.Text = (anyLock ? "失败项可能被占用，可点「解除占用并重试」" : $"失败 {fail} 项，详情见更新记录") + (leftoversFound > 0 ? $"；另有 {leftoversFound} 项旧版本残留，点完成后查看" : "");
            TxtUpdateState.Foreground = ok > 0 ? Brush("#B86E00") : Brush("#C93B48");
            if (TxtUpdateProgressDetail != null) TxtUpdateProgressDetail.Text = $"总用时 {FormatDuration(totalSw.Elapsed)}";
            BtnUpdateDone.Content = "完成";
        }
        await RefreshLeftoversAsync();
        _isUpdating = false;
        try { _updateCts?.Dispose(); } catch { }
        _updateCts = null;
        RefreshFailedRescueUi();
        BtnUpdateDone.IsEnabled = true;
    }

    private void UpdateCancel_Click(object sender, RoutedEventArgs e)
    {
        if (!_isUpdating || _updateCts == null) return;
        try { _updateCts.Cancel(); } catch { }
        if (BtnUpdateCancel != null)
        {
            BtnUpdateCancel.IsEnabled = false;
            BtnUpdateCancel.Content = "正在取消…";
        }
        if (TxtUpdatePhase != null) TxtUpdatePhase.Text = "正在取消…";
    }

    private void ResetUpdateProgress()
    {
        lock (_updateProgLock)
        {
            _updateProgPercent = null;
            _updateProgDownloaded = null;
            _updateProgTotal = null;
            _updateProgSpeed = null;
            _updateProgLastDownloaded = null;
            _updateProgLastAt = DateTime.MinValue;
        }
    }

    private void UpdateElapsedUi()
    {
        if (!_isUpdating || TxtUpdateProgressDetail == null) return;
        double? pct, dl, total, speed;
        lock (_updateProgLock)
        {
            pct = _updateProgPercent; dl = _updateProgDownloaded; total = _updateProgTotal; speed = _updateProgSpeed;
        }
        string elapsed = _updateElapsed.Elapsed.ToString(@"mm\:ss");
        if (pct.HasValue)
        {
            var sb = new System.Text.StringBuilder($"进度 {pct.Value:0}%");
            if (dl.HasValue && total.HasValue && total.Value > 0) sb.Append($" · {dl.Value:0.0} / {total.Value:0.0} MB");
            else if (dl.HasValue) sb.Append($" · 已下载 {dl.Value:0.0} MB");
            if (speed.HasValue && speed.Value > 0.01)
            {
                sb.Append($" · {speed.Value:0.0} MB/s");
                if (dl.HasValue && total.HasValue && total.Value > dl.Value)
                {
                    double eta = (total.Value - dl.Value) / speed.Value;
                    if (eta > 0 && eta < 3600) sb.Append($" · 约剩 {(int)Math.Ceiling(eta)} 秒");
                }
            }
            sb.Append($" · 已用时 {elapsed}");
            TxtUpdateProgressDetail.Text = sb.ToString();
        }
        else
        {
            string[] names = { "准备", "下载", "校验", "安装", "收尾" };
            string phase = names[Math.Clamp(_updateStage, 0, names.Length - 1)];
            TxtUpdateProgressDetail.Text = $"已用时 {elapsed} · 正在{phase}（winget 暂未提供可解析的下载百分比）";
        }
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
        _updateStage = stage;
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
    private bool _historyFailedOnly;
    private int _historyIconToken;

    private void LoadHistory()
    {
        var all = Storage.LoadHistory();
        int failed = all.Count(e => !e.Success);
        var list = _historyFailedOnly ? all.Where(e => !e.Success).ToList() : all;

        // 先用本地注册表与快捷方式毫秒级同步取一轮真实图标；剩下的后台深度定位主程序 exe。
        var pending = new List<HistoryEntry>();
        foreach (var e in list)
        {
            var fast = HistoryIconResolver.ResolveFast(e);
            if (fast != null) e.Icon = fast;
            else pending.Add(e);
        }

        var view = new System.Windows.Data.ListCollectionView(list);
        view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(HistoryEntry.DateGroup)));
        ListHistory.ItemsSource = view;

        int token = ++_historyIconToken;
        if (pending.Count > 0)
        {
            _ = Task.Run(() =>
            {
                foreach (var e in pending)
                {
                    if (token != _historyIconToken) return;
                    e.Icon = HistoryIconResolver.ResolveDeep(e);
                }
            }).ContinueWith(_ =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (token == _historyIconToken && ListHistory != null) ListHistory.Items.Refresh();
                }));
            }, TaskScheduler.Default);
        }
        if (TxtHistorySummary != null)
            TxtHistorySummary.Text = all.Count == 0
                ? ""
                : _historyFailedOnly
                    ? $"仅显示失败 / 已取消（{list.Count} 条，共 {all.Count} 条）"
                    : $"共 {all.Count} 条记录" + (failed > 0 ? $" · 失败或已取消 {failed} 条" : "");
        EmptyHistory.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (EmptyHistoryTitle != null) EmptyHistoryTitle.Text = all.Count == 0 ? "还没有更新记录" : "没有失败或取消的记录";
        if (EmptyHistorySub != null) EmptyHistorySub.Text = all.Count == 0 ? "执行过一次更新后，这里会留下每一笔记录。" : "取消勾选「只看失败 / 已取消」可查看全部记录。";
    }

    private void HistoryFailedOnly_Click(object sender, RoutedEventArgs e)
    {
        _historyFailedOnly = ChkHistoryFailedOnly?.IsChecked == true;
        LoadHistory();
    }

    private async void HistoryRetry_Click(object sender, RoutedEventArgs e)
    {
        if (_isUpdating || _isScanning) return;
        if (sender is not FrameworkElement fe || fe.Tag is not string id || string.IsNullOrWhiteSpace(id)) return;
        var item = _verifiedAll.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        if (item == null)
        {
            AppDialog.Warn(this, "暂时不能重试", $"当前可更新列表里没有找到「{id}」。它可能已经更新、已不适用，或还没扫描到。\n\n请先到「可更新」页点「重新扫描」后再试。");
            return;
        }
        if (!Confirm("重试更新", $"将重新尝试更新「{item.Name}」：{item.InstalledVersion} → {item.AvailableVersion}。\n\n更新方式：winget（{item.Id}）", "重试更新")) return;
        await RunUpdatesAsync(new List<UpdateItem> { item });
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        if (!Confirm("清空更新记录", "确定清空本机保存的全部更新记录吗？此操作不可撤销。", "清空", danger: true)) return;
        Storage.SaveHistory(new List<HistoryEntry>());
        LoadHistory();
        ShowSnack("已清空本机更新记录");
    }

    // ==================== 设置 ====================
    private void ToggleDeep_Click(object sender, RoutedEventArgs e)
    {
        _settings.DeepCheck = ToggleDeep.IsChecked == true;
        Storage.SaveSettings(_settings);
        UpdateDeepOffHints();
        ShowSnack(_settings.DeepCheck ? "已开启联网核对最新版本，重新扫描后生效" : "已关闭联网核对最新版本，重新扫描后生效");
    }

    private void UpdateDeepOffHints()
    {
        bool off = !_settings.DeepCheck;
        if (TxtDeepOffHint != null) TxtDeepOffHint.Visibility = off ? Visibility.Visible : Visibility.Collapsed;
        if (DeepOffBanner != null) DeepOffBanner.Visibility = off ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RestartAdmin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            // 先发起 UAC 提权启动（带 --restarted，新进程最多等旧实例释放互斥锁 8 秒）；若用户取消 UAC 则保持当前实例不动
            Process.Start(new ProcessStartInfo { FileName = exe, Arguments = "--restarted", UseShellExecute = true, Verb = "runas" });
            // 提权进程已拉起后：当前实例走统一优雅退出（_allowExit=true、销毁托盘、保存窗口位置、真正退出并释放单实例锁）
            try { if (!_skipBoundsSave) SaveWindowBounds(); } catch { }
            ExitApplication();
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

        // 写一个一次性临时批处理：先等当前进程 PID 真正退出（每 0.5 秒查一次，最多等约 30 秒），再启动带 --restarted 的新实例。
        // 绝不强杀旧进程，也不新旧重叠运行；新实例本身还有 8 秒互斥锁重试兜底。批处理执行完自动删除。
        string batPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"maxxing-restart-{Environment.ProcessId}-{Guid.NewGuid():N}.cmd");
        string Esc(string s) => s.Replace("\"", "\"\"");
        string bat =
            "@echo off\r\n" +
            "setlocal\r\n" +
            "set \"OLDPID=" + Environment.ProcessId + "\"\r\n" +
            "for /l %%i in (1,1,60) do (\r\n" +
            "  tasklist /FI \"PID eq %OLDPID%\" /NH 2>nul | find /I \" %OLDPID% \" >nul\r\n" +
            "  if errorlevel 1 goto runnew\r\n" +
            "  ping -n 1 -w 500 127.0.0.1 >nul 2>&1\r\n" +
            ")\r\n" +
            ":runnew\r\n" +
            "start \"\" \"" + Esc(exe) + "\" --restarted\r\n" +
            "endlocal\r\n" +
            "del \"%~f0\" >nul 2>&1\r\n";
        try
        {
            File.WriteAllText(batPath, bat, System.Text.Encoding.Default);
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/d /c \"{batPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
        }
        catch (Exception ex)
        {
            try { File.Delete(batPath); } catch { }
            AppDialog.Warn(this, "无法重新启动", ex.Message + "\n请手动重新打开 Maxxing。");
            return;
        }

        // 优雅退出当前实例：先销毁托盘并保存窗口位置，进程退出时释放单实例锁
        _skipBoundsSave = true; // 上方/调用方已决定窗口位置策略，这里保存一次当前位置
        try { SaveWindowBounds(); } catch { }
        ExitApplication();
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
            InitialDirectory = ResolveExportDir(),
        };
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
                FontSize = UiTokens.Caption,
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
                FontSize = UiTokens.Caption,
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
            try { o.Icon = IconService.GetAppIcon(o.ExePath, o.Name); } catch { }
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
        var shared = selected.Where(o => o.IsSharedService).ToList();
        string sharedWarn = shared.Count > 0
            ? $"\n\n⚠ 其中包含 {shared.Count} 个系统服务 / 共用组件（{string.Join("、", shared.Take(3).Select(o => o.Name))}），停止后可能影响其它设备或软件（如设备同步、驱动服务）。"
            : "";
        string msg = $"将关闭以下 {selected.Count} 个占用者：\n\n{lines}{sharedWarn}\n\n处理顺序：先发送关闭消息等待自行退出；不退出再强制结束；服务会被温和停止。\n\n⚠ 请先手动保存各软件里未保存的文档（迈新不会替软件自动保存）；关闭未保存的文档或正在安装的程序可能造成数据丢失，请确认后继续。";
        if (!Confirm("解除所选占用", msg, "确认解除", danger: true)) return;
        if (shared.Count > 0)
        {
            if (!Dialogs.AppDialog.Confirm(this, "再次确认：包含系统服务", $"所选项目里有 {shared.Count} 个系统服务 / 共用组件。\n\n停止它们可能导致其它设备断开、驱动或同步服务暂时不可用，通常需要重新启动相关软件或重启电脑才能恢复。\n\n确定仍要停止吗？", "仍要停止", "取消", Dialogs.DialogTone.Warn)) return;
        }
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

    // 启动/唤醒/设备到达后按 3/7/15 或 3/5/10/15 秒加密追查；
    // 常规恢复 30 秒一轮，设备热插拔或休眠唤醒事件会把当前等待提前结束（每步最多 4 次）。
    private bool _batteryEventTimerWired;
    private void StartBatteryEventMonitor()
    {
        if (!_batteryEventTimerWired)
        {
            _batteryEventTimerWired = true;
            _batteryEventTimer.Tick += (_, _) =>
            {
                _batteryEventTimer.Stop();
                if (!_batteryUiReady || _batteryPaused) return;
                // 接收器推送了设备上线/离线：不抢先推进退避步骤，只把当前等待提前到 350ms 后刷新。
                _batteryImmediateWake = true;
                _batteryTimer.Stop();
                _batteryTimer.Interval = TimeSpan.FromMilliseconds(350);
                _batteryTimer.Start();
            };
        }
        _batteryEvents.Start(delayMs =>
        {
            if (!_batteryUiReady || _batteryPaused) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_batteryUiReady || _batteryPaused) return;
                _batteryEventTimer.Stop();
                _batteryEventTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(delayMs, 300, 5000));
                _batteryEventTimer.Start();
            }));
        });
    }

    private async Task BatteryStartupPollAsync()
    {
        var snap = await RefreshBatteryData(silent: true);
        if (!_batteryPaused && _batteryUiReady) ArmBatteryTimerFromPolicy(snap);
    }

    private async Task BatteryTimerTickAsync()
    {
        if (!_batteryUiReady || _batteryPaused) return;
        if (_batteryBusy)
        {
            // 上一轮（例如用户手动点刷新或打开历史窗）还没结束：稍后再试，不丢节奏。
            _batteryTimer.Stop();
            _batteryTimer.Interval = TimeSpan.FromMilliseconds(1200);
            _batteryTimer.Start();
            return;
        }
        bool immediateWake = _batteryImmediateWake;
        _batteryImmediateWake = false;
        // 设备事件提前唤醒时，KickBatteryRefresh 已经记过一次 eventWake，这里只在正常到点时推进步骤。
        if (!immediateWake) _batteryRefresh.OnWaitFinished(true);
        var snap = await RefreshBatteryData(silent: true);
        if (!_batteryPaused && _batteryUiReady) ArmBatteryTimerFromPolicy(snap);
    }

    private void ArmBatteryTimerFromPolicy(PeripheralSnapshot? snap)
    {
        if (!_batteryUiReady || _batteryPaused) return;
        var devices = (IReadOnlyList<Models.PeripheralDevice>?)snap?.Devices ?? Array.Empty<Models.PeripheralDevice>();
        long delay = _batteryRefresh.DelayAfterPoll(devices, PeripheralBatteryService.PollIntervalSeconds * 1000L);
        _batteryTimer.Stop();
        _batteryTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(500, delay));
        _batteryTimer.Start();
    }

    private void KickBatteryRefresh(bool eventWake)
    {
        if (!_batteryUiReady || _batteryPaused) return;
        if (eventWake) _batteryRefresh.OnWaitFinished(false);
        _batteryImmediateWake = true;
        _batteryTimer.Stop();
        _batteryTimer.Interval = TimeSpan.FromMilliseconds(350);  // 合并同一瞬间的多条设备消息
        _batteryTimer.Start();
    }

    private void OnBatteryDeviceChanged(int evt)
    {
        try { _batteryEvents.DevicesChanged(); } catch { }
        if (!_batteryUiReady || _batteryPaused) return;
        if (evt == DBT_DEVICEARRIVAL || evt == DBT_DEVNODES_CHANGED)
        {
            var readyBefore = (_batterySnap?.Devices ?? new List<Models.PeripheralDevice>())
                .Where(d => d.Connected && d.Percent.HasValue).Select(d => d.Key);
            _batteryRefresh.BeginArrival(readyBefore);
        }
        KickBatteryRefresh(eventWake: true);
    }

    private void OnBatterySystemSuspending()
    {
        // 睡前记下“当时醒着的设备”，醒来后要等它们全部重新拿到读数或报告休眠。
        _batteryAwakeBefore = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_batterySnap == null) return;
        foreach (var d in _batterySnap.Devices)
            if (d.Connected && !d.Asleep && !d.Unsupported) _batteryAwakeBefore.Add(d.Key);
    }

    private void OnBatterySystemResumed()
    {
        try { _batteryEvents.DevicesChanged(); } catch { }
        if (!_batteryUiReady || _batteryPaused) return;
        _batteryRefresh.BeginResume(_batteryAwakeBefore);
        KickBatteryRefresh(eventWake: true);
    }

    private async Task<PeripheralSnapshot?> RefreshBatteryData(bool silent)
    {
        if (!_batteryUiReady || BatteryListPanel == null) return null;
        if (_batteryBusy) return null;
        _batteryBusy = true;
        try
        {
            int threshold = Math.Clamp(_settings.LowBatteryThreshold, 0, 50);
            PeripheralSnapshot snap;
            try { snap = await Task.Run(() => PeripheralBatteryService.Load(threshold, new Dictionary<string, int>(_settings.BatteryAlertOverrides, StringComparer.OrdinalIgnoreCase))); }
            catch (Exception ex)
            {
                snap = new PeripheralSnapshot { LowThreshold = threshold, SourceName = "Maxxing 原生 HID 直读", ErrorNote = "读取外设电量失败：" + ex.Message };
            }
            ApplyBatterySnapshot(snap, threshold);
            return snap;
        }
        finally { _batteryBusy = false; }
    }

    private void ApplyBatterySnapshot(PeripheralSnapshot snap, int threshold)
    {
        _batterySnap = snap;
        if (NavBatteryCount != null) NavBatteryCount.Text = snap.Devices.Count.ToString();
        string updated = snap.DataUpdated?.ToString("MM-dd HH:mm:ss") ?? "—";
        string historyNote = "";
        if (snap.Available)
        {
            TxtBatteryUpdated.Text = snap.FreshCount > 0
                ? $"最近轮询 {snap.ScanTime:HH:mm:ss} · 最近新读数 {updated} · 历史 {snap.HistoryPoints} 条"
                : $"最近轮询 {snap.ScanTime:HH:mm:ss} · 本轮没有新读数（{snap.CachedCount} 台休眠/未响应，显示最后读数 {updated}）· 历史 {snap.HistoryPoints} 条";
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
            BatteryInfoHint.ToolTip = $"常规每 30 秒查询一次，启动/唤醒/插拔后按 3–15 秒加密追查；历史保留 30 天。\n{snap.SourceName} · {snap.TotalDrivers} 个驱动（品牌协议 {snap.VendorDrivers} 个）· 本轮 {snap.PollMs} 毫秒{historyNote}";
            TxtBatteryUpdated.Text = $"最近轮询 {snap.ScanTime:HH:mm:ss} · 本轮没有读到外设";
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
                FontSize = UiTokens.Body, Cursor = Cursors.Hand, BorderThickness = new Thickness(0),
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
                Background = Brushes.White, CornerRadius = UiTokens.RadiusMd, Padding = new Thickness(6),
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
        ShowSnack(v == 0 ? "低电提醒已关闭" : $"低电提醒已设为 {v}%");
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
        CornerRadius = UiTokens.RadiusMd,
        Padding = new Thickness(9, 3, 9, 3),
        Margin = margin ?? new Thickness(0),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = UiTokens.Caption, FontWeight = FontWeights.SemiBold, Foreground = Brush(fg) }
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
            Width = 54, Height = 54, CornerRadius = UiTokens.RadiusLg,
            Background = new SolidColorBrush(low ? Color.FromRgb(253, 232, 234) : Color.FromRgb(232, 240, 255)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "\uE83F", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = UiTokens.MetricS,
                Foreground = accentBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetColumn(iconTile, 0);
        top.Children.Add(iconTile);

        var mid = new StackPanel { Margin = new Thickness(14, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        var heading = new StackPanel { Orientation = Orientation.Horizontal };
        heading.Children.Add(new TextBlock { Text = d.Name, FontSize = UiTokens.Title, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        heading.Children.Add(Pill(d.KindLabel, "#E8F0FF", "#1E52D6", new Thickness(10, 0, 0, 0)));
        if (d.Low || low) heading.Children.Add(Pill("电量偏低", "#FDE8EA", "#C93B48", new Thickness(8, 0, 0, 0)));
        if (d.Charging) heading.Children.Add(Pill("充电中", "#E2F6EE", "#0E8F63", new Thickness(8, 0, 0, 0)));
        if (!d.Connected) heading.Children.Add(Pill("未连接", "#EEF1F6", "#5F6E8C", new Thickness(8, 0, 0, 0)));
        if (d.Asleep && d.Connected) heading.Children.Add(Pill("休眠中", "#FFF1D9", "#B86E00", new Thickness(8, 0, 0, 0)));
        mid.Children.Add(heading);
        mid.Children.Add(new TextBlock
        {
            Text = d.StatusLine.Length > 0 ? d.StatusLine : "连接方式未知",
            FontSize = UiTokens.Body, Foreground = Brush("#5F6E8C"), Margin = new Thickness(0, 5, 0, 0)
        });
        if (d.ReadingTimeText.Length > 0)
        {
            mid.Children.Add(new TextBlock
            {
                Text = d.ReadingTimeText, FontSize = UiTokens.Caption,
                Foreground = d.IsCachedReading ? Brush("#B86E00") : Brush("#7F8CA6"),
                Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap,
            });
        }
        if (d.FreshnessText.Length > 0)
        {
            mid.Children.Add(new TextBlock
            {
                Text = d.FreshnessText, FontSize = UiTokens.Caption,
                Foreground = d.StaleReading ? Brush("#C93B48") : Brush("#B86E00"),
                Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap,
            });
        }
        Grid.SetColumn(mid, 1);
        top.Children.Add(mid);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(new TextBlock
        {
            Text = d.PercentText, FontSize = UiTokens.MetricM, FontWeight = FontWeights.Bold,
            Foreground = accentBrush, VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(right, 2);
        top.Children.Add(right);
        root.Children.Add(top);

        // 电量进度条（Grid 星号列自适应宽度）
        int pct = disconnected ? 0 : d.SafePercent;
        var track = new Border
        {
            Height = 10, CornerRadius = UiTokens.RadiusSm, Background = new SolidColorBrush(Color.FromRgb(223, 230, 242)),
            Margin = new Thickness(0, 14, 0, 0), ClipToBounds = true
        };
        var barGrid = new Grid();
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(pct == 0 ? 0.01 : pct, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, 100 - pct), GridUnitType.Star) });
        var fill = new Border { CornerRadius = UiTokens.RadiusSm, Background = accentBrush };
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
                Text = d.LastChargeText + " · 记录来自本机充电历史", FontSize = UiTokens.Caption,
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
                FontSize = UiTokens.Caption, Foreground = Brush("#8A97AD"), Margin = new Thickness(0, 2, 0, 0)
            });
            return;
        }
        foreach (var path in _settings.OccupancyGuardPaths.ToList())
        {
            var chip = new Border
            {
                CornerRadius = UiTokens.RadiusMd, Background = new SolidColorBrush(Color.FromRgb(238, 241, 246)),
                Padding = new Thickness(10, 5, 6, 5), Margin = new Thickness(0, 0, 8, 8)
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock
            {
                Text = System.IO.Path.GetFileName(path.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : path,
                FontSize = UiTokens.Caption, Foreground = Brush("#4E5D7A"), VerticalAlignment = VerticalAlignment.Center,
                ToolTip = path, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis
            });
            var del = new Button
            {
                Content = "×", FontSize = UiTokens.Body, Width = 20, Height = 20, Margin = new Thickness(6, 0, 0, 0),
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
        UpdateTimeRangePill(animate: _interactionReady && IsLoaded);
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
        int recordedDays = UsageTimeService.DailySeries(from, to).Count(d => d.Seconds > 0);
        double dailyAvg = recordedDays > 0 ? total / recordedDays : 0;

        TimeLiveText.Text = UsageTimeService.Enabled
            ? (UsageTimeService.IsIdle ? "空闲中，已暂停记录" : "正在记录")
            : "记录已暂停（点右侧「继续记录」恢复）";
        TimeLiveText.ToolTip = TimeLiveText.Text;
        if (TimePauseButton != null) TimePauseButton.Content = UsageTimeService.Enabled ? "暂停记录" : "继续记录";
        TimeLiveChip.Background = new SolidColorBrush(UsageTimeService.Enabled ? Color.FromRgb(230, 246, 239) : Color.FromRgb(238, 241, 246));

        // 四块概览
        TimeStatPanel.Children.Clear();
        string topName = all.Count > 0 ? all[0].Name : "—";
        var categories = all.GroupBy(a => a.Category).Select(g => (Name: g.Key, Seconds: g.Sum(x => x.Seconds))).OrderByDescending(g => g.Seconds).ToList();
        string topCategory = categories.Count > 0 ? $"{categories[0].Name} {(total > 0 ? categories[0].Seconds / total * 100 : 0):0}%" : "—";
        TimeStatPanel.Children.Add(TimeStatTile("区间总时长", UsageTimeService.FormatDuration(total), $"{from:MM-dd} — {to:MM-dd}"));
        TimeStatPanel.Children.Add(TimeStatTile("日均", UsageTimeService.FormatDuration(dailyAvg), recordedDays > 0 ? $"有记录 {recordedDays} 天" : "还没有记录"));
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
                Child = new TextBlock { Text = "还没攒到数据。保持 Maxxing 在后台运行，一会儿这里就有内容了。", FontSize = UiTokens.Body, Foreground = Brush("#7F8CA6") }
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
        double heatWidth = HeatTileWidth(heat);
        foreach (var a in heat) TimeHeatPanel.Children.Add(TimeHeatTile(a, heatMax, heatWidth));
        if (heat.Count == 0) TimeHeatPanel.Children.Add(new TextBlock { Text = "暂无数据", FontSize = UiTokens.Body, Foreground = Brush("#8A97AD") });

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
                Width = 14, Height = h, CornerRadius = UiTokens.RadiusSm, VerticalAlignment = VerticalAlignment.Bottom,
                Background = new SolidColorBrush(hours[i] <= 0 ? Color.FromRgb(232, 236, 244) : Color.FromRgb(47, 107, 255)),
                ToolTip = $"{i:00}:00 — {i + 1:00}:00 · {UsageTimeService.FormatDuration(hours[i])}"
            };
            var holder = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center };
            holder.Children.Add(bar);
            Grid.SetRow(holder, 0);
            col.Children.Add(holder);
            var lbl = new TextBlock
            {
                Text = i % 3 == 0 ? $"{i}" : "", FontSize = UiTokens.Micro, Foreground = Brush("#8A97AD"),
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
            FontSize = UiTokens.Caption, Foreground = Brush("#8A97AD"), Margin = new Thickness(0, 8, 0, 0)
        });

        // 分类
        TimeCategoryPanel.Children.Clear();
        if (categories.Count == 0)
            TimeCategoryPanel.Children.Add(new TextBlock { Text = "暂无数据", FontSize = UiTokens.Body, Foreground = Brush("#8A97AD") });
        foreach (var (name, seconds) in categories.Take(7))
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            var label = new TextBlock { Text = name, FontSize = UiTokens.Body, Foreground = Brush("#4E5D7A"), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(label, 0);
            row.Children.Add(label);
            var track = new Border { Height = 10, CornerRadius = UiTokens.RadiusSm, Background = new SolidColorBrush(Color.FromRgb(232, 236, 244)), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            var barGrid = new Grid();
            double ratio = total <= 0 ? 0 : seconds / total;
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, ratio), GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, 1 - ratio), GridUnitType.Star) });
            var fill = new Border { CornerRadius = UiTokens.RadiusSm, Background = new SolidColorBrush(CategoryColor(name)) };
            Grid.SetColumn(fill, 0);
            barGrid.Children.Add(fill);
            track.Child = barGrid;
            Grid.SetColumn(track, 1);
            row.Children.Add(track);
            var val = new TextBlock
            {
                Text = $"{UsageTimeService.FormatDuration(seconds)} · {ratio * 100:0}%", FontSize = UiTokens.Caption,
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
        sp.Children.Add(new TextBlock { Text = title, FontSize = UiTokens.Caption, Foreground = Brush("#7F8CA6") });
        sp.Children.Add(new TextBlock { Text = value, FontSize = UiTokens.MetricS, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 8, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        sp.Children.Add(new TextBlock { Text = hint, FontSize = UiTokens.Micro, Foreground = Brush("#8A97AD"), Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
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

        var rank = new TextBlock { Text = index.ToString(), FontSize = UiTokens.Caption, Foreground = Brush("#9AA6BA"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(rank, 0);
        grid.Children.Add(rank);

        var appIcon = IconService.GetAppIcon(a.Path, a.Exe, a.Name);
        var iconImage = new Image { Source = appIcon, Width = 28, Height = 28, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(iconImage, BitmapScalingMode.HighQuality);
        var tile = new Border
        {
            Width = 32, Height = 32, CornerRadius = UiTokens.RadiusSm, Padding = new Thickness(2),
            Background = Brush("#F3F6FD"), VerticalAlignment = VerticalAlignment.Center,
            Child = iconImage
        };
        Grid.SetColumn(tile, 1);
        grid.Children.Add(tile);

        var mid = new StackPanel { Margin = new Thickness(10, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        var nameLine = new StackPanel { Orientation = Orientation.Horizontal };
        nameLine.Children.Add(new TextBlock { Text = a.Name, FontSize = UiTokens.Body, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 320 });
        nameLine.Children.Add(Pill(a.Category, "#EEF1F6", "#4E5D7A", new Thickness(8, 0, 0, 0)));
        mid.Children.Add(nameLine);
        var track = new Border { Height = 6, CornerRadius = UiTokens.RadiusSm, Background = new SolidColorBrush(Color.FromRgb(232, 236, 244)), Margin = new Thickness(0, 6, 0, 0) };
        var barGrid = new Grid();
        double ratio = max <= 0 ? 0 : a.Seconds / max;
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, ratio), GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, 1 - ratio), GridUnitType.Star) });
        var fill = new Border { CornerRadius = UiTokens.RadiusSm, Background = new SolidColorBrush(Color.FromRgb(47, 107, 255)) };
        Grid.SetColumn(fill, 0);
        barGrid.Children.Add(fill);
        track.Child = barGrid;
        mid.Children.Add(track);
        Grid.SetColumn(mid, 2);
        grid.Children.Add(mid);

        var val = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        val.Children.Add(new TextBlock { Text = a.TimeText, FontSize = UiTokens.Body, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right });
        val.Children.Add(new TextBlock { Text = total <= 0 ? "" : $"{a.Seconds / total * 100:0.0}%", FontSize = UiTokens.Micro, Foreground = Brush("#8A97AD"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 0) });
        Grid.SetColumn(val, 3);
        grid.Children.Add(val);
        return grid;
    }

    // 应用热力 tile：名称区可用宽度 = tile 宽 - 左右内边距 18 - 图标 24 - 名称左间距 5。
    private const double HeatTileMinWidth = 106;
    private const double HeatTileMaxWidth = 176;
    private const double HeatNameChrome = 18 + 24 + 5;

    private double MeasureHeatName(string text)
    {
        if (text.Length == 0) return 0;
        var probe = new TextBlock
        {
            Text = text, FontSize = UiTokens.Micro, FontWeight = FontWeights.SemiBold,
            FontFamily = (FontFamily)FindResource("FontFamilyUI"),
        };
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return probe.DesiredSize.Width;
    }

    /// <summary>名称里最长不可断词的宽度：WPF 遇到比可用宽度还长的单词会强制从词中间断开。</summary>
    private double HeatLongestToken(string name)
    {
        double longest = 0;
        foreach (var token in name.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            longest = Math.Max(longest, MeasureHeatName(token));
        return longest;
    }

    /// <summary>按最长不可断词统一 tile 宽度，让长名称在词边界换行，而不是被拦腰截断。</summary>
    private double HeatTileWidth(IReadOnlyList<UsageAggregate> items)
    {
        double longest = 0;
        foreach (var a in items) longest = Math.Max(longest, HeatLongestToken(a.Name));
        return Math.Clamp(Math.Ceiling(longest) + HeatNameChrome + 2, HeatTileMinWidth, HeatTileMaxWidth);
    }

    private UIElement TimeHeatTile(UsageAggregate a, double max, double tileWidth)
    {
        double ratio = max <= 0 ? 0 : Math.Clamp(a.Seconds / max, 0, 1);
        byte alpha = (byte)(28 + ratio * 200);
        var tile = new Border
        {
            Width = tileWidth, Height = 88, CornerRadius = UiTokens.RadiusLg, Margin = new Thickness(0, 0, 8, 8),
            Background = new SolidColorBrush(Color.FromArgb(alpha, 47, 107, 255)),
            ToolTip = $"{a.Name}\n{a.TimeText} · {a.Category}\n{(a.Path.Length > 0 ? a.Path : a.Exe)}"
        };
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 9, 0) };
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var appIcon = IconService.GetAppIcon(a.Path, a.Exe, a.Name);
        var iconImage = new Image { Source = appIcon, Width = 20, Height = 20, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(iconImage, BitmapScalingMode.HighQuality);
        var badge = new Border
        {
            Width = 24, Height = 24, CornerRadius = UiTokens.RadiusSm, Padding = new Thickness(2),
            Background = new SolidColorBrush(Color.FromArgb(238, 255, 255, 255)),
            VerticalAlignment = VerticalAlignment.Top,
            Child = iconImage,
        };
        Grid.SetColumn(badge, 0);
        top.Children.Add(badge);

        // 超过宽度上限的长词改用单行省略，避免出现 WorkBud / dy 这类词中断行。
        bool nameFits = HeatLongestToken(a.Name) <= tileWidth - HeatNameChrome;
        var nameText = new TextBlock
        {
            Text = a.Name, FontSize = UiTokens.Micro, FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(ratio > 0.55 ? Colors.White : Color.FromRgb(30, 46, 74)),
            TextWrapping = nameFits ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = nameFits ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            LineHeight = 14, MaxHeight = 29, Margin = new Thickness(5, 0, 0, 0),
        };
        ToolTipService.SetShowDuration(nameText, 20000);
        Grid.SetColumn(nameText, 1);
        top.Children.Add(nameText);
        sp.Children.Add(top);
        sp.Children.Add(new TextBlock
        {
            Text = a.TimeText, FontSize = UiTokens.Micro,
            Foreground = new SolidColorBrush(ratio > 0.55 ? Color.FromArgb(230, 255, 255, 255) : Color.FromRgb(94, 110, 138)),
            Margin = new Thickness(0, 4, 0, 0)
        });
        tile.Child = sp;
        return tile;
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
        ShowSnack(_settings.UsageTrackingEnabled ? "已继续记录使用时长" : "已暂停记录使用时长");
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
                DefaultExt = ".csv",
                AddExtension = true,
                InitialDirectory = ResolveExportDir(),
            };
            if (dlg.ShowDialog(this) == true)
            {
                UsageTimeService.ExportCsv(dlg.FileName, _timeFrom, _timeTo);
                RememberExportDir(_settings, dlg.FileName);
                Dialogs.AppDialog.Success(this, "已导出", $"范围：{_timeFrom:yyyy-MM-dd} 至 {_timeTo:yyyy-MM-dd}\n文件位置：\n" + dlg.FileName);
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
        ShowSnack("已清空本机使用时长记录");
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
    internal static FrameworkElement KindGlyph(PeripheralKind kind, Color ink, double size = 23, double strokeWeight = 1.7)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        var stroke = new SolidColorBrush(ink);
        var fill = new SolidColorBrush(ink);

        void Line(string data, double thickness = 0)
        {
            if (thickness <= 0) thickness = strokeWeight;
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
        void Ring(double cx, double cy, double r, double thickness = 0)
        {
            if (thickness <= 0) thickness = strokeWeight;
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

        return new Viewbox { Width = size, Height = size, Child = canvas, Stretch = Stretch.Uniform, SnapsToDevicePixels = true, UseLayoutRounding = true };
    }

private Border BuildBrandCard(PeripheralBrands.Group g, int threshold)
    {
        bool compact = _compactLayout == true;
        var card = new Border { Margin = new Thickness(0, 0, 0, 12), Padding = compact ? new Thickness(16, 14, 16, 12) : new Thickness(24, 20, 24, 18) };
        card.SetResourceReference(Border.StyleProperty, "GlassCard");

        var root = new StackPanel();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 品牌图块：品牌色打底，有官方 logo 就放 logo；没收录的放通用外设图形，不再放首字母
        var tileColor = ColorFromHex(g.Color);
        int tileSize = compact ? 58 : 72;
        double logoSize = compact ? 38 : 46;
        FrameworkElement tileFace = BrandGlyph.Logo(g.Logo, Colors.White, logoSize, g.LogoWidth, g.LogoHeight)
            ?? BrandGlyph.Neutral(Colors.White, logoSize);
        var tile = new Border
        {
            Width = tileSize, Height = tileSize, CornerRadius = compact ? UiTokens.RadiusLg : UiTokens.RadiusXl,
            Background = new SolidColorBrush(tileColor),
            VerticalAlignment = VerticalAlignment.Center,
            Child = tileFace
        };
        Grid.SetColumn(tile, 0);
        head.Children.Add(tile);

        var info = new StackPanel { Margin = compact ? new Thickness(12, 0, 8, 0) : new Thickness(17, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new WrapPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock { Text = g.Name, FontSize = compact ? UiTokens.TitleLarge : UiTokens.MetricS, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        titleRow.Children.Add(Pill(g.CountText, "#EEF1F6", "#4E5D7A", new Thickness(10, 0, 0, 0)));
        if (threshold > 0 && g.HasLow(threshold)) titleRow.Children.Add(Pill("电量偏低", "#FDE8EA", "#C93B48", new Thickness(8, 0, 0, 0)));
        info.Children.Add(titleRow);
        info.Children.Add(new TextBlock
        {
            Text = g.Mark,
            FontSize = compact ? UiTokens.Caption : UiTokens.Body, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap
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
                Text = $"{lowest}%", FontSize = compact ? UiTokens.Display : UiTokens.MetricM, FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(low ? Color.FromRgb(201, 59, 72) : ColorFromHex(g.Color)),
                HorizontalAlignment = HorizontalAlignment.Right
            });
            stamp.Children.Add(new TextBlock
            {
                Text = g.Count > 1 ? "最低电量" : "当前电量", FontSize = UiTokens.Caption, Foreground = Brush("#8A97AD"),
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
            : asleep || !d.Percent.HasValue ? Color.FromRgb(150, 162, 184)
            : Color.FromRgb(47, 107, 255);
        var accentBrush = new SolidColorBrush(accent);

        var wrap = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
        wrap.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(28, 30, 50, 90)), Margin = new Thickness(0, 0, 0, 14) });

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var look = KindLookFor(d.Kind);
        var badge = new Border
        {
            Width = 46, Height = 46, CornerRadius = UiTokens.RadiusLg,
            Background = new SolidColorBrush(ColorFromHex(look.Tint)), VerticalAlignment = VerticalAlignment.Top,
            Child = KindGlyph(d.Kind, ColorFromHex(look.Ink), 26)
        };
        Grid.SetColumn(badge, 0);
        row.Children.Add(badge);

        var mid = new StackPanel { Margin = new Thickness(15, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        var nameRow = new WrapPanel { Orientation = Orientation.Horizontal };
        nameRow.Children.Add(new TextBlock { Text = d.Title, FontSize = UiTokens.Title, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 2) });
        nameRow.Children.Add(Pill(d.KindLabel, look.Tint, look.Ink, new Thickness(9, 0, 0, 0)));
        if (d.Charging && !d.Full) nameRow.Children.Add(Pill("充电中", "#E2F6EE", "#0E8F63", new Thickness(7, 0, 0, 0)));
        if (d.Full) nameRow.Children.Add(Pill("已充满", "#E2F6EE", "#0E8F63", new Thickness(7, 0, 0, 0)));
        if (low) nameRow.Children.Add(Pill("该充电了", "#FDE8EA", "#C93B48", new Thickness(7, 0, 0, 0)));
        if (offline) nameRow.Children.Add(Pill("未连接", "#EEF1F6", "#5F6E8C", new Thickness(7, 0, 0, 0)));
        else if (asleep) nameRow.Children.Add(Pill("休眠中", "#FFF1D9", "#B86E00", new Thickness(7, 0, 0, 0)));
        mid.Children.Add(nameRow);

        string line2 = "";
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
        else if (!(d.Unsupported && !d.Percent.HasValue))
        {
            var parts = new List<string>();
            if (d.StatusLine.Length > 0) parts.Add(d.StatusLine);
            if (d.LastKnownAt.HasValue && d.Percent.HasValue) parts.Add($"读于 {d.LastKnownAt.Value:HH:mm:ss}");
            line2 = string.Join(" · ", parts);
            if (line2.Length == 0) line2 = "连接方式未知";
        }
        if (line2.Length > 0)
        {
            mid.Children.Add(new TextBlock
            {
                Text = line2, FontSize = UiTokens.Body, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 5, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
        }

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
                Text = string.Join(" · ", insightParts), FontSize = UiTokens.Body, Foreground = Brush("#33415E"),
                Margin = new Thickness(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap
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
        pctStack.Children.Add(new TextBlock { Text = d.PercentText, FontSize = UiTokens.MetricM, FontWeight = FontWeights.Bold, Foreground = accentBrush, HorizontalAlignment = HorizontalAlignment.Right });
        pctStack.Children.Add(new TextBlock
        {
            Text = d.PercentCaption, FontSize = UiTokens.Caption, Foreground = Brush("#8A97AD"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 1, 0, 0)
        });
        Grid.SetColumn(pctStack, 2);
        row.Children.Add(pctStack);
        wrap.Children.Add(row);

        // 24 小时迷你曲线：有真实采样才画曲线框；有线/未适配设备保留说明；普通设备不再放空占位框
        var samples = d.Last24h;
        bool unsupportedNoReading = d.Unsupported && !d.Percent.HasValue;
        if (samples.Count >= 2 || unsupportedNoReading)
        {
            var chartBorder = new Border
            {
                Height = samples.Count >= 2 ? 50 : 42, CornerRadius = UiTokens.RadiusMd, Background = new SolidColorBrush(Color.FromArgb(18, 47, 107, 255)),
                Margin = new Thickness(55, 12, 0, 0), Padding = new Thickness(8, 4, 8, 4), ClipToBounds = true
            };
            var chartGrid = new Grid();
            if (samples.Count < 2)
            {
                chartGrid.Children.Add(new TextBlock
                {
                    Text = "有线外设或协议尚未适配，没有可记录的电量曲线", FontSize = UiTokens.Caption,
                    Foreground = Brush("#8A97AD"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
            else
            {
                var canvas = new Canvas { ClipToBounds = true, Background = Brushes.Transparent };
                chartGrid.Children.Add(canvas);
                canvas.SizeChanged += (_, _) => DrawSparkline(canvas, samples, accent);
            }
            chartBorder.Child = chartGrid;
            wrap.Children.Add(chartBorder);
        }

        int pct = d.Connected || d.Percent.HasValue ? d.SafePercent : 0;
        var track = new Border
        {
            Height = 10, CornerRadius = UiTokens.RadiusSm, Background = new SolidColorBrush(Color.FromRgb(226, 232, 242)),
            Margin = new Thickness(55, 12, 0, 0), ClipToBounds = true
        };
        var barGrid = new Grid();
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(pct == 0 ? 0.01 : pct, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, 100 - pct), GridUnitType.Star) });
        var fill = new Border { CornerRadius = UiTokens.RadiusSm, Background = accentBrush };
        Grid.SetColumn(fill, 0);
        barGrid.Children.Add(fill);
        track.Child = barGrid;
        if (d.Percent.HasValue || d.Asleep || offline) wrap.Children.Add(track);

        // 底行：上次充电信息（如有）+ 右侧“历史记录”；不再显示协议/驱动来源
        var footParts = new List<string>();
        if (d.LastChargeText.Length > 0) footParts.Add(d.LastChargeText);
        var foot = new Grid { Margin = new Thickness(55, footParts.Count > 0 ? 11 : 9, 0, 0) };
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (footParts.Count > 0)
        {
            foot.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", footParts), FontSize = UiTokens.Body, Foreground = Brush("#8A97AD"), VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 10, 0),
                ToolTip = string.Join("\n", footParts)
            });
        }
        var hist = new Button
        {
            Content = d.ChargeSessions.Count > 0 ? $"历史与充电记录（{d.ChargeSessions.Count}）" : "历史记录",
            FontSize = UiTokens.Body, Padding = new Thickness(12, 6, 12, 6), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center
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
            int alertOverride = _settings.BatteryAlertOverrides.TryGetValue(d.Key, out int ov) ? ov : -2;
            string deviceKey = d.Key;
            var win = new BatteryHistoryWindow(d, () => RefreshBatteryData(silent: true), alertOverride, (val) =>
            {
                if (val == -2) _settings.BatteryAlertOverrides.Remove(deviceKey);
                else _settings.BatteryAlertOverrides[deviceKey] = val;
                Storage.SaveSettings(_settings);
                BatteryAlerts.Reset(deviceKey);
                _ = RefreshBatteryData(silent: true);
            }) { Owner = this };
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
            ShowSnack("版本信息已复制到剪贴板");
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
            CornerRadius = UiTokens.RadiusMd, Padding = new Thickness(14, 10, 14, 9),
            Background = new SolidColorBrush(Color.FromArgb(184, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(102, 255, 255, 255)),
            BorderThickness = new Thickness(1)
        };
        var sp = new StackPanel();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock { Text = title, FontSize = UiTokens.Body, FontWeight = FontWeights.SemiBold, Foreground = Brush("#33415E") });
        var count = new TextBlock { Text = samples.Count > 0 ? $"{samples.Count} 个采样点" : "暂无采样", FontSize = UiTokens.Caption, Foreground = Brush("#7F8CA6") };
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
                Text = "数据不足，继续采集后会出现曲线", FontSize = UiTokens.Caption, Foreground = Brush("#8A97B0"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            });
        }
        canvas.SizeChanged += (_, _) => DrawSparkline(canvas, samples, lineColor);
        sp.Children.Add(chartGrid);
        sp.Children.Add(new TextBlock { Text = summary, FontSize = UiTokens.Caption, Foreground = Brush("#5F6E8C"), Margin = new Thickness(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap });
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
        if (BatteryBannerActions != null) BatteryBannerActions.Visibility = Visibility.Collapsed;
        BatteryBanner.Background = Brush(success ? "#E6F7F0" : "#FFF6E4");
        BatteryBanner.BorderBrush = Brush(success ? "#B7E7D3" : "#F1D9AA");
        BatteryBannerText.Foreground = Brush(success ? "#175E46" : "#7A5208");
        BatteryBannerIcon.Foreground = Brush(success ? "#0E8F63" : "#B86E00");
        BatteryBannerIcon.Text = success ? "\uE930" : "\uE7BA";
    }

    private async void BatteryRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (_batteryBusy)
        {
            ShowBatteryBanner(false, "上一轮查询还在进行中，请稍候再试。");
            return;
        }
        var before = _batterySnap?.Devices.ToDictionary(d => d.Key, d => d.UpdatedAt ?? DateTime.MinValue, StringComparer.OrdinalIgnoreCase)
                     ?? new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        if (BtnBatteryRefresh != null)
        {
            BtnBatteryRefresh.IsEnabled = false;
            BtnBatteryRefresh.Content = "正在查询…";
        }
        PeripheralSnapshot? snap = null;
        try
        {
            snap = await RefreshBatteryData(silent: true);
        }
        finally
        {
            if (BtnBatteryRefresh != null)
            {
                BtnBatteryRefresh.IsEnabled = true;
                BtnBatteryRefresh.Content = "立即查询";
            }
        }
        if (snap == null)
        {
            ShowBatteryBanner(false, "上一轮查询还在进行中，请稍候再试。");
            return;
        }
        if (!snap.Available)
        {
            ShowBatteryBanner(false, $"查询完成（{snap.ScanTime:HH:mm:ss}），这一轮仍没有读到任何外设电量，原因写在下方。");
            return;
        }
        int freshNew = 0, cached = 0;
        foreach (var d in snap.Devices)
        {
            if (d.Live && d.UpdatedAt.HasValue && (!before.TryGetValue(d.Key, out var oldAt) || d.UpdatedAt.Value > oldAt)) freshNew++;
            else if (!d.Live && d.Percent.HasValue) cached++;
        }
        if (freshNew > 0)
        {
            // 刷新成功不再弹绿色提示横幅：读数与轮询时间已经在上方更新，避免占地方。
            BatteryBanner.Visibility = Visibility.Collapsed;
            if (BatteryBannerActions != null) BatteryBannerActions.Visibility = Visibility.Collapsed;
        }
        else
        {
            string when = snap.DataUpdated?.ToString("HH:mm") ?? "—";
            ShowBatteryBanner(false, $"{Math.Max(cached, snap.CachedCount)} 台设备休眠/未响应，仍显示 {when} 的缓存读数；唤醒设备或重新连接后会自动更新。");
        }
    }

    /// <summary>导出文件的默认目录：优先沿用上次选择（桌面除外），否则用「文档\Maxxing」，避免往桌面堆文件。</summary>
    internal static string ResolveExportDirectory(string? lastDir)
    {
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string last = (lastDir ?? "").Trim();
        if (last.Length > 0 && Directory.Exists(last))
        {
            try
            {
                string fullLast = System.IO.Path.GetFullPath(last).TrimEnd('\\', '/');
                string fullDesktop = string.IsNullOrEmpty(desktop) ? "" : System.IO.Path.GetFullPath(desktop).TrimEnd('\\', '/');
                if (fullDesktop.Length == 0 || !string.Equals(fullLast, fullDesktop, StringComparison.OrdinalIgnoreCase))
                    return last;
            }
            catch { }
        }
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (!string.IsNullOrWhiteSpace(docs))
        {
            string dir = System.IO.Path.Combine(docs, "Maxxing");
            try { Directory.CreateDirectory(dir); } catch { }
            if (Directory.Exists(dir)) return dir;
            if (Directory.Exists(docs)) return docs;
        }
        try { Directory.CreateDirectory(Storage.DataDir); } catch { }
        return Storage.DataDir;
    }

    private string ResolveExportDir() => ResolveExportDirectory(_settings.LastExportDir);

    private static void RememberExportDir(AppSettings settings, string filePath)
    {
        string? dir = System.IO.Path.GetDirectoryName(filePath);
        if (string.IsNullOrEmpty(dir)) return;
        settings.LastExportDir = dir;
        Storage.SaveSettings(settings);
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
            string initDir = ResolveExportDir();
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "导出外设电量 CSV",
                Filter = "CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*",
                DefaultExt = ".csv",
                AddExtension = true,
                OverwritePrompt = true,
                InitialDirectory = initDir,
                FileName = PeripheralBatteryService.SuggestCsvFileName(snap),
            };
            if (dlg.ShowDialog(this) != true) return;
            string path = PeripheralBatteryService.ExportCsv(snap, dlg.FileName);
            _lastBatteryExportPath = path;
            RememberExportDir(_settings, path);
            string? dir = System.IO.Path.GetDirectoryName(path);
            int oldCount = 0;
            try
            {
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    oldCount = Directory.GetFiles(dir, "Maxxing-外设电量-*.csv").Length - 1;
            }
            catch { }
            string extra = oldCount > 0 ? $"（该文件夹里另有 {oldCount} 个旧的迈新导出文件，可自行清理）" : "";
            ShowBatteryBanner(true, $"已导出 CSV（UTF-8 带 BOM，可直接用 Excel 打开）：{path}{extra}");
            if (BatteryBannerActions != null) BatteryBannerActions.Visibility = Visibility.Visible;
            AppLog.Info($"已导出外设电量 CSV：{path}（{snap.Devices.Count} 台设备）");
        }
        catch (Exception ex)
        {
            ShowBatteryBanner(false, "导出 CSV 失败：" + ex.Message);
            if (BatteryBannerActions != null) BatteryBannerActions.Visibility = Visibility.Collapsed;
        }
    }

    private string _lastBatteryExportPath = "";

    private void BatteryOpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastBatteryExportPath) || !File.Exists(_lastBatteryExportPath))
        {
            ShowBatteryBanner(false, "导出的文件不存在了，可能已被移动或删除。");
            return;
        }
        try { Process.Start(new ProcessStartInfo(_lastBatteryExportPath) { UseShellExecute = true }); }
        catch (Exception ex) { ShowBatteryBanner(false, "打开文件失败：" + ex.Message); }
    }

    private void BatteryOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastBatteryExportPath)) return;
        try
        {
            if (File.Exists(_lastBatteryExportPath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_lastBatteryExportPath}\"") { UseShellExecute = true });
            else if (Directory.Exists(System.IO.Path.GetDirectoryName(_lastBatteryExportPath)))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{System.IO.Path.GetDirectoryName(_lastBatteryExportPath)}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { ShowBatteryBanner(false, "打开文件夹失败：" + ex.Message); }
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

    private bool _syncingCapsuleTransparency;

    private void ApplyCapsuleTransparency()
    {
        bool transparent = _settings.CapsuleTransparentBackground;
        _syncingCapsuleTransparency = true;
        try
        {
            if (ChkBatteryCapsuleTransparent != null) ChkBatteryCapsuleTransparent.IsChecked = transparent;
            if (ChkQuotaCapsuleTransparent != null) ChkQuotaCapsuleTransparent.IsChecked = transparent;
        }
        finally { _syncingCapsuleTransparency = false; }
        _capsule?.SetTransparentBackground(transparent);
        _quotaCapsule?.SetTransparentBackground(transparent);
    }

    private void CapsuleTransparency_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncingCapsuleTransparency || _settings == null) return;
        bool transparent = sender is CheckBox cb && cb.IsChecked == true;
        if (_settings.CapsuleTransparentBackground == transparent) return;
        _settings.CapsuleTransparentBackground = transparent;
        Storage.SaveSettings(_settings);
        ApplyCapsuleTransparency();
    }

    private void ToggleCapsuleTransparency()
    {
        if (_settings == null) return;
        _settings.CapsuleTransparentBackground = !_settings.CapsuleTransparentBackground;
        Storage.SaveSettings(_settings);
        ApplyCapsuleTransparency();
    }

    private void UpdateBatteryCapsule(PeripheralSnapshot? snap)
    {
        if (_settings.PeripheralCapsuleEnabled && snap != null && snap.Available)
        {
            if (_capsule == null)
            {
                _capsule = new PeripheralCapsuleWindow(_settings.CapsuleTransparentBackground);
                _capsule.Clicked += () => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                    Show();
                    Activate();
                    NavBattery.IsChecked = true;
                }));
                _capsule.RefreshRequested += () => Dispatcher.BeginInvoke(new Action(() => RefreshBatteryData(silent: true)));
                _capsule.BackgroundToggleRequested += () => Dispatcher.BeginInvoke(new Action(ToggleCapsuleTransparency));
                _capsule.HideRequested += () => Dispatcher.BeginInvoke(new Action(() =>
                {
                    _settings.PeripheralCapsuleEnabled = false;
                    Storage.SaveSettings(_settings);
                    if (ChkBatteryCapsule != null) ChkBatteryCapsule.IsChecked = false;
                    if (_capsule != null && _capsule.IsVisible) _capsule.Hide();
                }));
                _capsule.ExitRequested += () => Dispatcher.BeginInvoke(new Action(Close));
            }
            _capsule.SetTransparentBackground(_settings.CapsuleTransparentBackground);
            _capsule.UpdateDevices(snap.Devices, snap.LowThreshold);
            if (!_capsule.IsVisible) _capsule.Show();
        }
        else if (_capsule != null && _capsule.IsVisible)
        {
            _capsule.Hide();
        }
    }

    // ==================== 软件推荐 ====================

    private void RefreshPicksPage(bool force = true) => _ = RefreshPicksPageAsync(null, force);

    private async Task RefreshPicksPageAsync(string? flashHint = null, bool force = true)
    {
        if (!_picksUiReady || PicksListPanel == null) return;
        if (!force && _picksAll.Count > 0 && (DateTime.Now - _picksScannedAt).TotalSeconds < 20) return;
        int token = ++_picksScanToken;
        try
        {
            TxtPicksSummary.Text = "正在扫描已安装软件…";
            TxtPicksHint.Text = "检查卸载注册表、Windows Installer、Store 应用、开始菜单/桌面快捷方式、运行进程与常用绿色版目录";
            var manualPaths = Storage.LoadPickPaths();
            var result = await Task.Run(() => RecommendationCatalog.BuildAllDetailed(manualPaths));
            if (token != _picksScanToken || !_picksUiReady) return;
            _picksAll = result.Apps;
            _picksScanSummary = result.SourceSummary;
            _picksScannedAt = DateTime.Now;
            BuildPickCategories();
            RenderPicks();
            if (!string.IsNullOrEmpty(flashHint)) TxtPicksHint.Text = flashHint + " · " + TxtPicksHint.Text;
        }
        catch (Exception ex)
        {
            if (token == _picksScanToken && _picksUiReady) TxtPicksSummary.Text = "读取推荐列表失败：" + ex.Message;
        }
    }

    internal async Task<bool> CapturePicksUiAsync(string outBase)
    {
        ShowPage(PagePicks);
        if (NavPicks != null) NavPicks.IsChecked = true;
        ApplyCaptureSize();
        var deadline = DateTime.Now.AddSeconds(15);
        while (DateTime.Now < deadline && (TxtPicksSummary.Text.Contains("正在扫描") || _picksAll.Count == 0))
            await Task.Delay(100);
        await Task.Delay(200);
        UpdateLayout();
        CapturePicksTo(outBase);
        // 额外截一张「安装位置选择」弹窗，验证选盘、剩余空间、路径输入与安装方式选项正常展示
        string dir0 = System.IO.Path.GetDirectoryName(outBase) ?? "";
        var sampleApp = _picksAll.FirstOrDefault(a => !a.IsInstalled && a.WingetId.Length > 0) ?? _picksAll.FirstOrDefault();
        if (sampleApp != null)
        {
            var locDlg = new Dialogs.InstallLocationDialog(sampleApp, _settings?.LastInstallDir);
            locDlg.Owner = this;
            locDlg.Show();
            await Task.Delay(3200); // 等 winget show 类型探测完成
            locDlg.BeginAnimation(OpacityProperty, null);
            locDlg.Opacity = 1;
            UpdateLayout();
            locDlg.UpdateLayout();
            if (locDlg.Content is FrameworkElement dlgContent)
                CaptureVisualTo(dlgContent, System.IO.Path.Combine(dir0, "picks-install-location.png"));
            locDlg.Close();
            await Task.Delay(250);
        }
        _pickCategory = "全部推荐";
        BuildPickCategories();
        RenderPicks();
        var sv = FindVisualChild<ScrollViewer>(PagePicks);
        if (sv != null && sv.ScrollableHeight > 1)
        {
            sv.ScrollToVerticalOffset(sv.ScrollableHeight);
            await Task.Delay(250);
            UpdateLayout();
            CapturePicksTo(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(outBase) ?? "",
                System.IO.Path.GetFileNameWithoutExtension(outBase) + "-bottom" + System.IO.Path.GetExtension(outBase)));
        }
        return _picksAll.Count > 0;
    }

    internal async Task WaitForAutoScanAsync()
    {
        await Task.Delay(350);
        for (int i = 0; i < 240 && ScanOverlay.Visibility == Visibility.Visible; i++)
            await Task.Delay(250);
        await Task.Delay(200);
    }

    internal async Task<bool> CaptureBatteryUiAsync(string outBase)
    {
        await WaitForAutoScanAsync();
        ShowPage(PageBattery);
        if (NavBattery != null) NavBattery.IsChecked = true;
        ApplyCaptureSize();
        int threshold = Math.Clamp(_settings.LowBatteryThreshold, 0, 50);
        var snap = await Task.Run(() => PeripheralBatteryService.Load(threshold));
        ApplyBatterySnapshot(snap, threshold);
        await Task.Delay(300);
        UpdateLayout();
        CaptureRootTo(outBase);
        string dir = System.IO.Path.GetDirectoryName(outBase) ?? "";
        string stem = System.IO.Path.GetFileNameWithoutExtension(outBase);
        string ext = System.IO.Path.GetExtension(outBase);
        if (_capsule != null && _capsule.IsVisible && _capsule.Content is FrameworkElement capRoot)
        {
            capRoot.UpdateLayout();
            CaptureVisualTo(capRoot, System.IO.Path.Combine(dir, stem + "-capsule" + ext));
        }
        var sv = FindVisualChild<ScrollViewer>(PageBattery);
        if (sv != null && sv.ScrollableHeight > 1)
        {
            sv.ScrollToVerticalOffset(sv.ScrollableHeight);
            await Task.Delay(250);
            UpdateLayout();
            CaptureRootTo(System.IO.Path.Combine(dir, stem + "-bottom" + ext));
        }
        var histDev = snap.Devices.FirstOrDefault(x => x.History != null && x.History.Count > 0);
        if (histDev != null)
        {
            try
            {
                var hw = new BatteryHistoryWindow(histDev, null, -2, null)
                {
                    Left = 40, Top = 40, ShowActivated = false, Owner = this,
                };
                hw.Show();
                await Task.Delay(400);
                hw.UpdateLayout();
                if (hw.Content is FrameworkElement hr)
                    CaptureVisualTo(hr, System.IO.Path.Combine(dir, stem + "-history" + ext));
                hw.Close();
            }
            catch { }
        }
        return snap.Devices.Count > 0;
    }

    internal async Task<bool> CaptureLayoutUiAsync(string outBase)
    {
        await WaitForAutoScanAsync();
        ApplyCaptureSize();
        if (NavOverview != null) NavOverview.IsChecked = true;
        ShowPage(PageOverview);
        await Task.Delay(350);
        UpdateLayout();
        CaptureRootTo(outBase);
        string dir = System.IO.Path.GetDirectoryName(outBase) ?? "";
        string stem = System.IO.Path.GetFileNameWithoutExtension(outBase);
        string ext = System.IO.Path.GetExtension(outBase);
        if (NavLayout != null) NavLayout.IsChecked = true;
        ShowPage(PageLayout);
        await UpdateLayoutBaselineAsync(force: true);
        await Task.Delay(450);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-layout" + ext));
        var sv = FindVisualChild<ScrollViewer>(PageLayout);
        if (sv != null && sv.ScrollableHeight > 1)
        {
            sv.ScrollToVerticalOffset(sv.ScrollableHeight);
            await Task.Delay(250);
            UpdateLayout();
            CaptureRootTo(System.IO.Path.Combine(dir, stem + "-layout-bottom" + ext));
        }
        return _layoutCurrent?.Success == true;
    }

    internal async Task<bool> CaptureUsageUiAsync(string outBase)
    {
        await WaitForAutoScanAsync();
        ShowPage(PageTimeUse);
        if (NavTimeUse != null) NavTimeUse.IsChecked = true;
        ApplyCaptureSize();
        _timeFrom = DateTime.Today;
        _timeTo = DateTime.Today;
        _timeRangeReady = true;
        RefreshTimeUsePage();
        await Task.Delay(450);
        UpdateLayout();
        CaptureRootTo(outBase);
        var sv = FindVisualChild<ScrollViewer>(PageTimeUse);
        if (sv != null && sv.ScrollableHeight > 1)
        {
            string dir = System.IO.Path.GetDirectoryName(outBase) ?? "";
            string stem = System.IO.Path.GetFileNameWithoutExtension(outBase);
            string ext = System.IO.Path.GetExtension(outBase);
            sv.ScrollToVerticalOffset(Math.Min(sv.ScrollableHeight, 460));
            await Task.Delay(250);
            UpdateLayout();
            CaptureRootTo(System.IO.Path.Combine(dir, stem + "-mid" + ext));
            sv.ScrollToVerticalOffset(sv.ScrollableHeight);
            await Task.Delay(250);
            UpdateLayout();
            CaptureRootTo(System.IO.Path.Combine(dir, stem + "-bottom" + ext));
        }
        return UsageTimeService.Aggregate(_timeFrom, _timeTo).Count > 0;
    }

    /// <summary>截图校验钩子（--leftover-ui-test）：可更新页 + 旧版本残留提示条 + 每张卡片的安装位置。</summary>
    internal async Task<bool> CaptureLeftoverUiAsync(string outBase)
    {
        await WaitForAutoScanAsync();
        await RescanAsync();
        ShowPage(PageVerified);
        if (NavVerified != null) NavVerified.IsChecked = true;
        ApplyCaptureSize();

        // 造一条演示用的“旧版本残留”，指向一个临时目录（截图完就删，不写进 leftovers.json）
        string fakeDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "maxxing-leftover-ui-demo");
        try
        {
            if (Directory.Exists(fakeDir)) Directory.Delete(fakeDir, true);
            Directory.CreateDirectory(fakeDir);
            File.WriteAllBytes(System.IO.Path.Combine(fakeDir, "app.bin"), new byte[65536]);
            File.WriteAllBytes(System.IO.Path.Combine(fakeDir, "readme.txt"), new byte[512]);
            var entry = new LeftoverEntry
            {
                Id = "Demo.App",
                Name = "示例软件",
                OldDir = fakeDir,
                NewDir = @"C:\Users\me\AppData\Local\DemoApp\Application",
                OldVersion = "2.39.22",
                NewVersion = "2.41.16",
                SizeBytes = 66048,
                FileCount = 2,
                SizeComplete = true,
                DetectedAt = DateTime.Now,
            };
            var item = new LeftoverItem(entry);
            var (inUse, reason) = await Task.Run(() => LeftoverService.CheckInUse(fakeDir));
            item.InUse = inUse;
            item.InUseReason = reason;
            try { item.Icon = IconService.GetAppIcon(Environment.ProcessPath); } catch { }
            _leftovers = new List<LeftoverItem> { item };
            ListLeftovers.ItemsSource = _leftovers;
            UpdateLeftoverBannerUi();
        }
        catch { }

        await Task.Delay(450);
        UpdateLayout();
        CaptureRootTo(outBase);

        try
        {
            _leftovers = new List<LeftoverItem>();
            ListLeftovers.ItemsSource = _leftovers;
            UpdateLeftoverBannerUi();
            if (Directory.Exists(fakeDir)) Directory.Delete(fakeDir, true);
        }
        catch { }
        return _verifiedAll.Count > 0;
    }

    private void CapturePicksTo(string path) => CaptureRootTo(path);

    private void CaptureRootTo(string path)
    {
        if (Content is FrameworkElement root) CaptureVisualTo(root, path);
    }

    /// <summary>UI 测试截图尺寸：默认不超过工作区；设置 MAXXING_UI_TEST_SIZE=1920x1080 可覆盖，用于检查大窗口下的布局。</summary>
    private static (double Width, double Height) CaptureSize()
    {
        var raw = Environment.GetEnvironmentVariable("MAXXING_UI_TEST_SIZE");
        if (!string.IsNullOrWhiteSpace(raw))
        {
            var parts = raw.Trim().Split('x', 'X', '*');
            if (parts.Length == 2 && double.TryParse(parts[0], out double w) && double.TryParse(parts[1], out double h) && w >= 320 && h >= 240)
                return (w, h);
        }
        return (Math.Min(1440, SystemParameters.WorkArea.Width), Math.Min(980, SystemParameters.WorkArea.Height));
    }

    /// <summary>按截图尺寸布置窗口。窗口本身会被系统钳制到当前屏幕，所以同时把根元素强制成目标尺寸，
    /// 让 RenderTargetBitmap 渲染出真实的大窗口布局（检查溢出 / 裁切 / 横向滚动条）。</summary>
    private void ApplyCaptureSize()
    {
        var (w, h) = CaptureSize();
        // 最大化状态下 Width/Height 会被忽略，先回到普通状态
        if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
        Width = w; Height = h;
        UpdateLayout();
        // 窗口仍被系统钳制时，退而求其次：把根元素强制成目标尺寸（超出窗口的部分会被裁掉，但布局是真实的大窗口布局）
        if (Content is FrameworkElement root && (Math.Abs(root.ActualWidth - w) > 2 || Math.Abs(root.ActualHeight - h) > 2))
        {
            root.Width = w;
            root.Height = h;
            root.UpdateLayout();
        }
    }

    private static void CaptureVisualTo(FrameworkElement root, string path)
    {
        root.UpdateLayout();
        int w = Math.Max(1, (int)Math.Ceiling(root.ActualWidth));
        int h = Math.Max(1, (int)Math.Ceiling(root.ActualHeight));
        if (w <= 1 || h <= 1) return;
        // 截图尺寸大于屏幕时，窗口给根元素的布局槽偏小，WPF 会按槽裁掉超出部分；
        // 这里按根元素自身尺寸重新排一次版，布局槽与渲染尺寸一致就不会被裁。
        root.Measure(new Size(w, h));
        root.Arrange(new Rect(0, 0, w, h));
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) return t;
            var nested = FindVisualChild<T>(child);
            if (nested != null) return nested;
        }
        return null;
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
        IEnumerable<RecommendedApp> query = _pickCategory switch
        {
            "全部推荐" => _picksAll,
            _ => _picksAll.Where(a => a.Category == _pickCategory),
        };
        var shown = query.OrderBy(a => a.IsInstalled ? 1 : 0).ToList();
        int installed = _picksAll.Count(a => a.IsInstalled);
        int uninstalled = _picksAll.Count - installed;
        TxtPicksSummary.Text = uninstalled == 0
            ? $"共整理 {_picksAll.Count} 款工具 · 本机已全部安装"
            : $"共整理 {_picksAll.Count} 款口碑工具 · 本机已装 {installed} 款 · 未安装 {uninstalled} 款";
        TxtPicksHint.Text = $"当前筛选：{_pickCategory}（{shown.Count} 款）· 「一键安装」会先让你选择安装盘和目录，也可点「官网」自行下载"
                            + (_picksScanSummary.Length > 0 ? $" · 扫描范围：{_picksScanSummary}" : "")
                            + $" · {DateTime.Now:HH:mm:ss}";
        PicksListPanel.Children.Clear();
        foreach (var app in shown) PicksListPanel.Children.Add(BuildPickCard(app));
    }

    private Border BuildPickCard(RecommendedApp app)
    {
        var card = new Border
        {
            Margin = new Thickness(7),
            Padding = new Thickness(22, 20, 22, 20),
            MinHeight = 258,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        card.SetResourceReference(Border.StyleProperty, "GlassCard");
        card.Background = Brushes.White;

        var outer = new Grid { VerticalAlignment = VerticalAlignment.Stretch };
        var body = new Grid { VerticalAlignment = VerticalAlignment.Stretch };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // 1) 大图标居中放在圆角柔光底座上
        var iconSource = PickIcons.Load(app.Id)
                         ?? IconService.GetIcon(app.InstalledPath)
                         ?? IconService.GetGenericAppIcon();
        var iconImg = new Image { Source = iconSource, Width = 64, Height = 64, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(iconImg, BitmapScalingMode.HighQuality);
        var iconBox = new Border
        {
            Width = 92, Height = 92, CornerRadius = new CornerRadius(24),
            Background = new SolidColorBrush(Color.FromRgb(246, 248, 253)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(233, 238, 248)),
            BorderThickness = new Thickness(1),
            Child = iconImg, HorizontalAlignment = HorizontalAlignment.Center,
        };

        var iconPanel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
        iconPanel.Children.Add(iconBox);

        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        nameRow.Children.Add(new TextBlock
        {
            Text = app.Name, FontSize = 20, FontWeight = FontWeights.SemiBold,
            Foreground = Brush("#1F2B44"), TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 265, VerticalAlignment = VerticalAlignment.Center, ToolTip = app.Name,
        });
        if (app.HasRisk)
        {
            bool high = app.RiskLevel == "高";
            nameRow.Children.Add(new Border
            {
                Width = 21, Height = 21, CornerRadius = new CornerRadius(10.5),
                Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(high ? Color.FromRgb(253, 232, 234) : Color.FromRgb(255, 241, 217)),
                ToolTip = "⚠ " + app.RiskBadgeText + "\n（完整风险说明见悬浮提示；点击安装前仍会弹窗确认）",
                Child = new TextBlock
                {
                    Text = "!", FontSize = 13, FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(high ? Color.FromRgb(0xC9, 0x3B, 0x48) : Color.FromRgb(0xB8, 0x6E, 0x00)),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            });
        }
        iconPanel.Children.Add(nameRow);
        body.Children.Add(iconPanel);

        // 2) 一行介绍（完整描述、版本、发布者、许可、分类全部放进悬浮 ToolTip，不占卡片版面）
        string oneLine = !string.IsNullOrWhiteSpace(app.Tagline) ? app.Tagline.Trim() : app.Description;
        var tipLines = new List<string>();
        if (!string.IsNullOrWhiteSpace(app.Description)) tipLines.Add(app.Description);
        if (!string.IsNullOrWhiteSpace(app.VersionLine)) tipLines.Add(app.VersionLine);
        if (!string.IsNullOrWhiteSpace(app.SubLine)) tipLines.Add(app.SubLine);
        if (!string.IsNullOrWhiteSpace(app.InfoLine)) tipLines.Add(app.InfoLine);
        if (app.HasRisk) tipLines.Add("风险提示：" + app.RiskBadgeText);
        var intro = new TextBlock
        {
            Text = oneLine, FontSize = 14.5, Foreground = Brush("#4F5F7D"),
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(4, 10, 4, 0),
            ToolTip = string.Join("\n\n", tipLines),
        };
        intro.Margin = new Thickness(4, 10, 4, 0);
        iconPanel.Children.Add(intro);

        // 3) 底部按钮横向平分撑满卡片宽度
        var actions = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 16, 0, 0) };
        bool showInstall = app.WingetId.Length > 0;
        if (showInstall)
        {
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var btnInstall = new Button
            {
                Content = "一键安装", Height = 42, Padding = new Thickness(6, 0, 6, 0), FontSize = 14.5,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
                ToolTip = (app.IsInstalled ? "本机已安装（右上角绿标为当前版本）：再次安装会先经过 winget 已装/升级检测。\n" : "") + (app.HasRisk ? "注意：" + app.RiskBadgeText + "（点击后会先确认）\n" : "") + "选择安装盘后通过 winget 官方源安装：" + app.WingetId,
            };
            btnInstall.SetResourceReference(Button.StyleProperty, "SmallPrimaryButton");
            btnInstall.Click += async (_, _) => await RunPickInstallAsync(app, btnInstall);
            Grid.SetColumn(btnInstall, 0);
            actions.Children.Add(btnInstall);
        }

        var btnSite = new Button
        {
            Content = "官网", Height = 42, Padding = new Thickness(6, 0, 6, 0), FontSize = 14.5,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        btnSite.SetResourceReference(Button.StyleProperty, "SmallGhostButton");
        btnSite.Click += (_, _) => OpenUrl(app.OfficialUrl);
        if (showInstall) Grid.SetColumn(btnSite, 2);
        else { btnSite.HorizontalAlignment = HorizontalAlignment.Center; btnSite.Width = 200; }
        actions.Children.Add(btnSite);

        Grid.SetRow(actions, 2);
        body.Children.Add(actions);
        outer.Children.Add(body);

        // 右上角绿色已安装版本小胶囊（叠放显示，不影响中央对齐）
        if (app.IsInstalled)
        {
            var state = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(230, 247, 239)),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 3, 8, 3),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -10, -8, 0), ToolTip = app.VersionLine,
            };
            state.Child = new TextBlock
            {
                Text = app.InstalledVersion.Length > 0 ? "v" + app.InstalledVersion : "已安装",
                FontSize = 12, FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(14, 143, 99)),
            };
            outer.Children.Add(state);
        }

        card.Child = outer;
        return card;
    }
    /// <summary>一键安装完整流程：弹选盘弹窗 → 建目录并带 --location 安装 → 装完核对实际落盘位置。</summary>
    private async Task RunPickInstallAsync(RecommendedApp app, Button btnInstall)
    {
        var plan = Dialogs.InstallLocationDialog.ShowModal(this, app, _settings?.LastInstallDir);
        if (plan == null) return;
        await ExecutePickInstallPlanAsync(app, btnInstall, plan);
    }

    private async Task ExecutePickInstallPlanAsync(RecommendedApp app, Button btnInstall, Dialogs.InstallLocationPlan plan)
    {
        try
        {
            if (_settings != null)
            {
                _settings.LastInstallDir = plan.Directory;
                try { Storage.SaveSettings(_settings); } catch { }
            }

            btnInstall.IsEnabled = false;
            btnInstall.Content = plan.Interactive ? "等待向导安装…" : "安装中…";
            TxtPicksSummary.Text = $"正在安装 {app.Name} 到 {plan.Directory}，请勿重复点击…";
            TxtPicksHint.Text = plan.Interactive
                ? "已打开官方安装界面，请在安装向导中确认目录；安装完成后回到这里会自动刷新状态。"
                : "后台静默安装中（首次运行或弹 UAC 授权时需要稍等片刻），完成后会自动核对实际安装位置。";

            // 提前建好目标目录，避免 winget 因 --location 目录尚不存在而报错；并记录安装前注册表快照用于核对真实落点
            try { System.IO.Directory.CreateDirectory(plan.Directory); } catch { }
            var beforeArp = await Task.Run(InstallLocationPlanner.SnapshotArpLocations);

            string args = InstallLocationPlanner.BuildInstallArguments(app.WingetId, plan.Directory, plan.Interactive);
            var res = await WingetRunner.RunAsync(
                args,
                600000,
                line => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (line.Length > 0 && plan.Interactive == false)
                        TxtPicksHint.Text = $"[{app.Name}] " + (line.Length > 110 ? line[..110] + "…" : line);
                })));

            bool alreadyInstalled = res.ExitCode == unchecked((int)0x8A150014) || res.ExitCode == unchecked((int)0x8A15002B);
            if (res.ExitCode == 0 || alreadyInstalled)
            {
                AppLog.Info($"软件推荐：winget 安装 {app.Name} 成功（目标 {plan.Directory}），ExitCode={res.ExitCode}");
                var actual = plan.Interactive
                    ? null
                    : await Task.Run(() => InstallLocationPlanner.FindNewInstallLocation(beforeArp, plan.Directory, app.WingetId, app.Name));

                btnInstall.IsEnabled = true;
                btnInstall.Content = "一键安装";
                await RefreshPicksPageAsync($"✔ {app.Name} 安装完成，状态已刷新");

                if (actual != null && !actual.OnChosenDrive)
                {
                    bool openActual = Dialogs.AppDialog.Confirm(this, "安装完成，但装到了别的盘",
                        $"「{app.Name}」已经安装完成，但它没有装进你选的盘。\n\n" +
                        $"你选择的目录：\n{plan.Directory}\n\n" +
                        $"安装器实际写入的位置：\n{actual.Directory}\n\n" +
                        "原因通常是该软件安装包自身锁定了路径、忽略了目录参数（静默模式下不会弹窗问你）。\n\n" +
                        "点「打开实际目录」可以查看它的文件位置；确认是保留，还是去「软件卸载」卸载它后改用「打开官方安装向导」重装。",
                        "打开实际目录", "知道了", DialogTone.Warn);
                    if (openActual) OpenLocalFolderInExplorer(actual.Directory);
                    await RefreshPicksPageAsync($"✔ {app.Name} 已安装，实际位于 {actual.DriveRoot}");
                }
                else if (actual != null && !actual.InChosenDirectory)
                {
                    bool openFolder = Dialogs.AppDialog.Confirm(this, "安装完成（在同一盘，但目录不同）",
                        $"「{app.Name}」已安装在你选的 {actual.DriveRoot} 盘上，不过安装器把目录放在了自己定义的位置：\n\n" +
                        $"实际安装目录：\n{actual.Directory}\n\n你原本填写的是：\n{plan.Directory}\n\n要打开实际安装目录看看吗？",
                        "打开实际目录", "知道了", DialogTone.Info);
                    if (openFolder) OpenLocalFolderInExplorer(actual.Directory);
                    await RefreshPicksPageAsync($"✔ {app.Name} 已安装到 {actual.DriveRoot}");
                }
                else
                {
                    string where = actual != null ? actual.Directory : plan.Directory;
                    Dialogs.AppDialog.Success(this, "安装完成",
                        $"{app.Name} 已安装完成！\n\n目标位置：\n{where}\n\n卡片状态与本机版本号已刷新。");
                    await RefreshPicksPageAsync($"✔ {app.Name} 安装完成");
                }
            }
            else
            {
                string tail = string.Join("\n", (res.StdErr + "\n" + res.StdOut)
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim())
                    .Where(s => s.Length > 0)
                    .TakeLast(8));
                AppLog.Info($"软件推荐：winget 安装 {app.Name} 返回 ExitCode={res.ExitCode}（目标 {plan.Directory}）");
                btnInstall.IsEnabled = true;
                btnInstall.Content = app.HasRisk ? "⚠ 重试安装" : "重试安装";
                TxtPicksSummary.Text = $"{app.Name} 安装未成功（退出码 {res.ExitCode}）";

                bool locationRefused = !plan.Interactive &&
                    ((tail.Contains("location", StringComparison.OrdinalIgnoreCase) || tail.Contains("安装位置") || tail.Contains("目录")) &&
                     (tail.Contains("不支持") || tail.Contains("not support") || tail.Contains("不支持指定的") || tail.Contains("参数")));

                if (locationRefused)
                {
                    bool retryWizard = Dialogs.AppDialog.Confirm(this, "该安装包不支持静默指定目录",
                        $"「{app.Name}」的安装包不支持静默传 --location 参数（winget 退出码 {res.ExitCode}）。\n\n" +
                        "我没有擅自去掉目录参数重试，所以它没有被装去 C 盘或其他默认位置。\n\n" +
                        "点「改用安装向导重试」会弹出官方安装界面（已预填你选的目录），你可以手动指定安装路径。",
                        "改用安装向导重试", "取消", DialogTone.Warn);
                    if (retryWizard)
                    {
                        await ExecutePickInstallPlanAsync(app, btnInstall, plan with { Interactive = true });
                        return;
                    }
                }
                else
                {
                    Dialogs.AppDialog.Warn(this, "安装未完成",
                        $"winget 返回退出码 {res.ExitCode}。\n\n" +
                        (plan.Interactive ? "如果你刚才在安装向导里点了取消，软件不会被安装。\n\n" : "常见原因：网络下载超时、管理员授权被取消，或安装包不支持静默安装。\n\n") +
                        $"输出摘要：\n{tail}\n\n" +
                        "你也可以重新点「一键安装」选择「打开官方安装向导」，或点「官网」下载安装包。");
                }
                TxtPicksHint.Text = "安装未完成：可重新点「一键安装」换「打开官方安装向导」，或点「官网」下载。";
            }
        }
        catch (Exception ex)
        {
            btnInstall.IsEnabled = true;
            btnInstall.Content = "重试安装";
            TxtPicksHint.Text = "安装异常：" + ex.Message;
            Dialogs.AppDialog.Error(this, "安装异常", ex.Message);
        }
    }

    private static void OpenLocalFolderInExplorer(string dir)
    {
        try
        {
            if (System.IO.Directory.Exists(dir))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch { }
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
        _layoutBaselines = DesktopLayoutStore.LoadAutoBaselines();
        SyncLayoutOptionChecks();
        RegisterLayoutHotkeys();
        RenderLayoutList();
        UpdateLayoutUndoButton();
        _ = UpdateLayoutBaselineAsync(force: true);
    }

    private void SyncLayoutOptionChecks()
    {
        if (ChkLayoutSaveOnExit != null) ChkLayoutSaveOnExit.IsChecked = _settings.DesktopSaveOnExit;
        if (ChkLayoutRestoreOnStart != null) ChkLayoutRestoreOnStart.IsChecked = _settings.DesktopAutoRestoreOnStart;
        if (ChkLayoutStartTray != null) ChkLayoutStartTray.IsChecked = _settings.DesktopStartInTray;
        if (ChkLayoutRunAtStartup != null) ChkLayoutRunAtStartup.IsChecked = _settings.DesktopRunAtStartup;
        if (ChkLayoutAutoFix != null) ChkLayoutAutoFix.IsChecked = _settings.DesktopAutoFixAutoArrange;
        if (ChkLayoutSaveMetrics != null) ChkLayoutSaveMetrics.IsChecked = _settings.DesktopSaveMetrics;
    }

    private void RegisterLayoutHotkeys()
    {
        if (_layoutHotkeysRegistered) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        bool any = false;
        for (int slot = 1; slot <= 5; slot++)
        {
            if (RegisterHotKey(hwnd, 0x4C00 + slot, 0x0001 | 0x0002 | 0x4000, (uint)(0x30 + slot))) any = true;
            if (RegisterHotKey(hwnd, 0x4C10 + slot, 0x0001 | 0x0002 | 0x0004 | 0x4000, (uint)(0x30 + slot))) any = true;
        }
        _layoutHotkeysRegistered = any;
    }

    private void UnregisterLayoutHotkeys()
    {
        if (!_layoutHotkeysRegistered) return;
        _layoutHotkeysRegistered = false;
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            for (int slot = 1; slot <= 5; slot++)
            {
                UnregisterHotKey(hwnd, 0x4C00 + slot);
                UnregisterHotKey(hwnd, 0x4C10 + slot);
            }
        }
        catch { }
    }

    private DateTime _lastTimerBaselinePollUtc = DateTime.MinValue;
    private DateTime _lastDesktopIconChangeUtc = DateTime.UtcNow;

    private async Task UpdateLayoutBaselineAsync(bool force = false)
    {
        if (!_layoutUiReady || _layoutBusy || _layoutRestoring) return;
        if (!force && (DateTime.Now - _lastDisplayChange).TotalSeconds < 4.5) return;
        if (!force)
        {
            // 后台自动基线自适应退避：只有 _layoutTimer 走这里（布局页打开/恢复/手动刷新均传 force:true 实时读取，不受影响）。
            // 旧版即使最小化到托盘也每 3 秒对 100+ 桌面图标做约 600 次跨进程 SendMessage/RPM/WPM，是常驻后台 CPU 与句柄抖动源。
            double minIntervalSec = NavLayout?.IsChecked == true && IsVisible
                ? 4.5
                : ((DateTime.UtcNow - _lastDesktopIconChangeUtc).TotalSeconds < 60 ? 12 : 45);
            if ((DateTime.UtcNow - _lastTimerBaselinePollUtc).TotalSeconds < minIntervalSec) return;
            _lastTimerBaselinePollUtc = DateTime.UtcNow;
        }
        _layoutBusy = true;
        try
        {
            var r = await Task.Run(() => DesktopLayoutService.ReadIcons());
            _layoutCurrent = r;
            if (r.Success && r.Icons.Count > 0)
            {
                // 按分辨率分别保存自动基线：切换分辨率后不会覆盖另一个分辨率上一次的正常位置。
                var existing = DesktopLayoutRules.FindBaselineForResolution(_layoutBaselines, r.ScreenWidth, r.ScreenHeight);
                if (existing == null || !DesktopLayoutService.SamePositions(existing.Icons, r.Icons))
                {
                    _lastDesktopIconChangeUtc = DateTime.UtcNow;
                    var nb = new DesktopLayout
                    {
                        Id = $"auto-{r.ScreenWidth}x{r.ScreenHeight}",
                        Name = $"自动基线 {r.ScreenWidth}×{r.ScreenHeight}",
                        SavedAt = DateTime.Now,
                        ScreenWidth = r.ScreenWidth,
                        ScreenHeight = r.ScreenHeight,
                        SpacingX = r.SpacingX,
                        SpacingY = r.SpacingY,
                        IconSize = r.IconSize,
                        Icons = r.Icons,
                    };
                    _layoutBaselines.RemoveAll(b => b.MatchesResolution(r.ScreenWidth, r.ScreenHeight));
                    _layoutBaselines.Insert(0, nb);
                    if (_layoutBaselines.Count > 16) _layoutBaselines = _layoutBaselines.Take(16).ToList();
                    DesktopLayoutStore.SaveAutoBaselines(_layoutBaselines);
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
            int w = _layoutCurrent.ScreenWidth, h = _layoutCurrent.ScreenHeight;
            string screenText = _layoutCurrent.MultiMonitor
                ? $"{w} × {h}（多屏虚拟桌面 {_layoutCurrent.VirtualWidth} × {_layoutCurrent.VirtualHeight}）"
                : $"{w} × {h}";
            TxtLayoutSummary.Text = $"当前桌面：{_layoutCurrent.Icons.Count} 个图标 · {screenText}";
            int exactSaved = _layouts.Count(l => l.Icons.Count > 0 && l.MatchesResolution(w, h));
            var autoTarget = DesktopLayoutRules.PickForAutoRestore(_layouts, _layoutBaselines, w, h);
            string targetText = autoTarget != null
                ? $"{(autoTarget.Id.StartsWith("auto-", StringComparison.Ordinal) || autoTarget.Name.StartsWith("自动基线", StringComparison.Ordinal) ? "自动基线" : $"布局「{autoTarget.Name}」")} {autoTarget.SavedAt:MM-dd HH:mm} · {autoTarget.Icons.Count} 图标"
                : "当前分辨率尚未保存布局（不会套用其它分辨率的坐标）";
            TxtLayoutSub.Text = $"最近读取 {DateTime.Now:HH:mm:ss} · 自动恢复：{(_settings.DesktopAutoRestore ? "已开启" : "已关闭")} · 当前分辨率已保存 {exactSaved} 份 · 自动恢复目标：{targetText}"
                                + (_layoutCurrent.AutoArrange ? (_settings.DesktopAutoFixAutoArrange ? " · 桌面开启了「自动排列图标」，恢复时会先尝试自动关闭" : " · 桌面开启了「自动排列图标」，恢复前需先关闭") : "");
        }
        else
        {
            TxtLayoutSummary.Text = "读取桌面布局失败";
            TxtLayoutSub.Text = _layoutCurrent.Error;
        }
    }

    private void UpdateLayoutUndoButton()
    {
        if (BtnLayoutUndo == null) return;
        var snap = DesktopLayoutStore.LoadPreRestoreSnapshot();
        BtnLayoutUndo.IsEnabled = snap != null;
        BtnLayoutUndo.ToolTip = snap != null
            ? $"把桌面恢复到 {snap.SavedAt:MM-dd HH:mm}（{snap.ResolutionText}，{snap.Icons.Count} 个图标）恢复之前的位置"
            : "还没有可撤销的恢复操作";
    }

    private async Task<DesktopOrganizePlan?> BuildAutoOrganizePlanFromDesktopAsync()
    {
        var read = await Task.Run(() => DesktopLayoutService.ReadIcons());
        if (!read.Success)
        {
            ShowLayoutBanner(false, string.IsNullOrWhiteSpace(read.Error) ? "读取当前桌面图标失败。" : read.Error);
            return null;
        }
        _layoutCurrent = read;
        UpdateLayoutStatusText();
        var hints = await Task.Run(() => DesktopAutoOrganizer.BuildDesktopHints());
        var plan = DesktopAutoOrganizer.CreatePlan(
            read.Icons, read.ScreenWidth, read.ScreenHeight,
            read.VirtualLeft, read.VirtualTop, read.VirtualWidth, read.VirtualHeight,
            read.SpacingX, read.SpacingY, hints);
        return plan;
    }

    private async void LayoutAutoOrganizePreview_Click(object sender, RoutedEventArgs e)
    {
        if (!_layoutUiReady || _layoutRestoring || _layoutBusy) return;
        if (TxtAutoOrganizePreview != null) TxtAutoOrganizePreview.Text = "正在读取当前桌面图标与文件类型并计算分组方案…";
        try
        {
            var plan = await BuildAutoOrganizePlanFromDesktopAsync();
            if (plan == null)
            {
                if (TxtAutoOrganizePreview != null) TxtAutoOrganizePreview.Text = "读取桌面图标失败，未生成整理方案。";
                return;
            }
            if (!plan.Success)
            {
                if (TxtAutoOrganizePreview != null) TxtAutoOrganizePreview.Text = plan.Message;
                ShowLayoutBanner(false, plan.Message);
                return;
            }
            if (TxtAutoOrganizePreview != null)
                TxtAutoOrganizePreview.Text = $"整理预览（共 {plan.Layout.Icons.Count} 个图标，其中 {plan.PinnedCount} 个系统图标原位不动）：\n" + plan.PreviewSummary
                    + "\n\n确认后点击右上角「一键自动整理」执行；执行前会自动备份当前位置，不满意可一键撤销。";
            ShowLayoutBanner(true, "已生成自动整理预览（尚未改动桌面），确认后点击「一键自动整理」即可应用。");
        }
        catch (Exception ex)
        {
            if (TxtAutoOrganizePreview != null) TxtAutoOrganizePreview.Text = "生成预览失败：" + ex.Message;
        }
    }

    private async void LayoutAutoOrganizeRun_Click(object sender, RoutedEventArgs e)
    {
        if (!_layoutUiReady || _layoutRestoring || _layoutBusy) return;
        _layoutRestoring = true;
        try
        {
            if (TxtAutoOrganizePreview != null) TxtAutoOrganizePreview.Text = "正在自动整理桌面：先备份当前位置快照，再按类别写入新坐标并回读验证…";
            var plan = await BuildAutoOrganizePlanFromDesktopAsync();
            if (plan == null || !plan.Success)
            {
                string msg = plan?.Message ?? "无法生成自动整理方案。";
                if (TxtAutoOrganizePreview != null) TxtAutoOrganizePreview.Text = msg;
                ShowLayoutBanner(false, msg);
                return;
            }

            DesktopLayoutStore.SavePreRestoreSnapshot(new DesktopLayout
            {
                Id = "pre-restore",
                Name = "自动整理前自动备份",
                SavedAt = DateTime.Now,
                ScreenWidth = _layoutCurrent.ScreenWidth,
                ScreenHeight = _layoutCurrent.ScreenHeight,
                SpacingX = _layoutCurrent.SpacingX,
                SpacingY = _layoutCurrent.SpacingY,
                IconSize = _layoutCurrent.IconSize,
                Icons = _layoutCurrent.Icons,
            });

            ShowLayoutBanner(true, "正在按类别分组排列桌面图标（此电脑/回收站等保持原位）…");
            var res = await Task.Run(() => DesktopLayoutService.Restore(plan.Layout, autoDisableAutoArrange: true));
            _lastDisplayChange = DateTime.Now;
            _layoutCurrent = await Task.Run(() => DesktopLayoutService.ReadIcons());
            UpdateLayoutStatusText();
            RenderLayoutList();
            UpdateLayoutUndoButton();

            if (TxtAutoOrganizePreview != null)
                TxtAutoOrganizePreview.Text = plan.PreviewSummary + $"\n\n最近一次整理：{DateTime.Now:HH:mm:ss} 完成，{res.Message}";
            ShowLayoutBanner(res.Success, "桌面自动整理：" + res.Message + "  如想还原，点击上方「撤销整理」或「撤销上次恢复」即可。");
        }
        catch (Exception ex)
        {
            if (TxtAutoOrganizePreview != null) TxtAutoOrganizePreview.Text = "自动整理失败：" + ex.Message;
            ShowLayoutBanner(false, "自动整理桌面失败：" + ex.Message);
        }
        finally
        {
            _layoutRestoring = false;
            UpdateLayoutUndoButton();
        }
    }
    private void RefreshLayoutPage()
    {
        if (ChkLayoutAuto != null) ChkLayoutAuto.IsChecked = _settings.DesktopAutoRestore;
        SyncLayoutOptionChecks();
        RenderLayoutList();
        UpdateLayoutStatusText();
        UpdateLayoutUndoButton();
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
            CornerRadius = UiTokens.RadiusLg,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(18, 16, 18, 14), Margin = new Thickness(6, 6, 6, 6), MinHeight = 168
        };
        Glass(card, "GlassBrush", "GlassBorderBrush");
        var root = new StackPanel();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tile = new Border
        {
            Width = 40, Height = 40, CornerRadius = UiTokens.RadiusMd, Background = Brush("#E2F6EE"),
            Child = new TextBlock
            {
                Text = "\uE8FD", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = UiTokens.Title,
                Foreground = Brush("#0E8F63"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetColumn(tile, 0);
        head.Children.Add(tile);

        var mid = new StackPanel { Margin = new Thickness(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        mid.Children.Add(new TextBlock { Text = layout.Name, FontSize = UiTokens.Subtitle, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        mid.Children.Add(new TextBlock { Text = layout.ResolutionText, FontSize = UiTokens.Caption, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 3, 0, 0) });
        Grid.SetColumn(mid, 1);
        head.Children.Add(mid);

        var badges = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        if (layout.Slot > 0)
        {
            badges.Children.Add(new Border
            {
                Background = Brush("#FFF1E2"), CornerRadius = UiTokens.RadiusSm, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = $"槽位 {layout.Slot}", FontSize = UiTokens.Micro, FontWeight = FontWeights.SemiBold, Foreground = Brush("#B45309") }
            });
        }
        if (_layoutCurrent != null && _layoutCurrent.Success && layout.MatchesResolution(_layoutCurrent.ScreenWidth, _layoutCurrent.ScreenHeight))
        {
            badges.Children.Add(new Border
            {
                Background = Brush("#E2F6EE"), CornerRadius = UiTokens.RadiusSm, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = "当前分辨率", FontSize = UiTokens.Micro, FontWeight = FontWeights.SemiBold, Foreground = Brush("#0E8F63") }
            });
        }
        badges.Children.Add(new Border
        {
            Background = Brush("#EAF1FF"), CornerRadius = UiTokens.RadiusSm, Padding = new Thickness(9, 3, 9, 3), VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock { Text = $"{layout.Icons.Count} 图标", FontSize = UiTokens.Micro, FontWeight = FontWeights.SemiBold, Foreground = Brush("#1E52D6") }
        });
        Grid.SetColumn(badges, 2);
        head.Children.Add(badges);
        root.Children.Add(head);

        root.Children.Add(new TextBlock
        {
            Text = layout.TimeText, FontSize = UiTokens.Caption, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 12, 0, 0)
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

    private async void LayoutSave_Click(object sender, RoutedEventArgs e) => await SaveLayoutAsync(0);

    private async Task SaveLayoutAsync(int slot)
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
            bool metrics = _settings.DesktopSaveMetrics;
            var layout = new DesktopLayout
            {
                Name = slot > 0 ? $"槽位 {slot} · {r.ScreenWidth}×{r.ScreenHeight}" : $"布局 {DateTime.Now:MM-dd HH:mm}",
                SavedAt = DateTime.Now,
                ScreenWidth = r.ScreenWidth,
                ScreenHeight = r.ScreenHeight,
                Slot = slot,
                SpacingX = metrics ? r.SpacingX : 0,
                SpacingY = metrics ? r.SpacingY : 0,
                IconSize = metrics ? r.IconSize : 0,
                Icons = r.Icons,
            };
            if (slot > 0) _layouts.RemoveAll(l => l.Slot == slot && l.MatchesResolution(r.ScreenWidth, r.ScreenHeight));
            _layouts.Insert(0, layout);
            if (_layouts.Count > 30) _layouts = _layouts.Take(30).ToList();
            DesktopLayoutStore.SaveLayouts(_layouts);
            RenderLayoutList();
            UpdateLayoutStatusText();
            string extra = metrics && r.IconSize > 0 ? $"，图标大小 {r.IconSize}" : "";
            ShowLayoutBanner(true, slot > 0
                ? $"已保存到槽位 {slot}：{r.Icons.Count} 个图标，{r.ScreenWidth} × {r.ScreenHeight}{extra}。按 Ctrl+Alt+{slot} 可随时恢复。"
                : $"已保存「{layout.Name}」：{r.Icons.Count} 个图标，{r.ScreenWidth} × {r.ScreenHeight}{extra}。以后回到这个分辨率时会自动以这份布局为目标恢复（其它分辨率需各自保存）。");
        }
        catch (Exception ex) { ShowLayoutBanner(false, "保存失败：" + ex.Message); }
        finally { _layoutBusy = false; }
    }

    private async Task HandleLayoutHotkeyAsync(int slot, bool save)
    {
        if (slot < 1 || slot > 5) return;
        if (!_layoutUiReady || _layoutBusy || _layoutRestoring) return;
        if (save)
        {
            await SaveLayoutAsync(slot);
            return;
        }
        DesktopReadResult info;
        try { info = await Task.Run(() => DesktopLayoutService.ReadIcons()); }
        catch { return; }
        _layoutCurrent = info;
        if (!info.Success) return;
        var target = DesktopLayoutRules.PickForSlot(_layouts, slot, info.ScreenWidth, info.ScreenHeight);
        if (target == null)
        {
            ShowLayoutBanner(false, $"槽位 {slot} 还没有保存布局。先按 Ctrl+Alt+Shift+{slot} 把当前桌面保存进去。");
            return;
        }
        await RestoreLayoutAsync(target, auto: false);
    }

    private async void LayoutSaveSlot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag && int.TryParse(tag, out int slot))
            await SaveLayoutAsync(slot);
    }

    private async void LayoutRestoreSlot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag && int.TryParse(tag, out int slot))
            await HandleLayoutHotkeyAsync(slot, save: false);
    }

    private async void LayoutOption_Click(object sender, RoutedEventArgs e)
    {
        if (!_layoutUiReady) return;
        bool oldRun = _settings.DesktopRunAtStartup;
        _settings.DesktopSaveOnExit = ChkLayoutSaveOnExit?.IsChecked == true;
        _settings.DesktopAutoRestoreOnStart = ChkLayoutRestoreOnStart?.IsChecked == true;
        _settings.DesktopStartInTray = ChkLayoutStartTray?.IsChecked == true;
        _settings.DesktopRunAtStartup = ChkLayoutRunAtStartup?.IsChecked == true;
        _settings.DesktopAutoFixAutoArrange = ChkLayoutAutoFix?.IsChecked == true;
        _settings.DesktopSaveMetrics = ChkLayoutSaveMetrics?.IsChecked == true;
        Storage.SaveSettings(_settings);
        if (_settings.DesktopRunAtStartup != oldRun) ApplyRunAtStartup(_settings.DesktopRunAtStartup);
        SyncLayoutOptionChecks();
        UpdateLayoutStatusText();
        ShowLayoutBanner(true, "桌面布局选项已保存。");
    }

    private static void ApplyRunAtStartup(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
            if (key == null) return;
            string name = Storage.IsDevEdition ? "MaxxingDev" : "Maxxing";
            if (on)
            {
                string? exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return;
                key.SetValue(name, $"\"{exe}\" --background");
            }
            else
            {
                key.DeleteValue(name, false);
            }
        }
        catch { }
    }

    private async void LayoutToggleIcons_Click(object sender, RoutedEventArgs e)
    {
        bool ok = await Task.Run(() => DesktopLayoutService.ToggleDesktopIcons());
        ShowLayoutBanner(ok, ok ? "已切换桌面图标的显示状态（显示 ↔ 隐藏）。" : "切换桌面图标失败，请稍后重试。");
    }

    private void LayoutSystemIcons_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "rundll32.exe",
                Arguments = "shell32.dll,Control_RunDLL desk.cpl,,0",
                UseShellExecute = true,
            });
        }
        catch (Exception ex) { ShowLayoutBanner(false, "打开系统图标设置失败：" + ex.Message); }
    }

    private async Task RestoreLayoutOnStartupAsync()
    {
        try { await Task.Delay(1800); } catch { }
        if (!_settings.DesktopAutoRestoreOnStart || _layoutBusy || _layoutRestoring || !_layoutUiReady) return;
        DesktopReadResult info;
        try { info = await Task.Run(() => DesktopLayoutService.ReadIcons()); }
        catch { return; }
        _layoutCurrent = info;
        if (!info.Success) return;
        var target = DesktopLayoutRules.PickForAutoRestore(_layouts, _layoutBaselines, info.ScreenWidth, info.ScreenHeight);
        if (target == null) return;
        await RestoreLayoutAsync(target, auto: true);
    }

    private void AutoSaveLayoutOnExit()
    {
        if (_layoutExitSaved || _skipBoundsSave || _settings == null || !_layoutUiReady) return;
        if (!_settings.DesktopSaveOnExit) return;
        _layoutExitSaved = true;
        try
        {
            var r = DesktopLayoutService.ReadIcons();
            if (!r.Success || r.Icons.Count == 0) return;
            bool metrics = _settings.DesktopSaveMetrics;
            string id = $"exit-{r.ScreenWidth}x{r.ScreenHeight}";
            _layouts.RemoveAll(l => l.Id == id);
            _layouts.Insert(0, new DesktopLayout
            {
                Id = id,
                Name = $"退出时自动保存 {r.ScreenWidth}×{r.ScreenHeight}",
                SavedAt = DateTime.Now,
                ScreenWidth = r.ScreenWidth,
                ScreenHeight = r.ScreenHeight,
                SpacingX = metrics ? r.SpacingX : 0,
                SpacingY = metrics ? r.SpacingY : 0,
                IconSize = metrics ? r.IconSize : 0,
                Icons = r.Icons,
            });
            if (_layouts.Count > 30) _layouts = _layouts.Take(30).ToList();
            DesktopLayoutStore.SaveLayouts(_layouts);
        }
        catch { }
    }

    private async void LayoutRestoreLatest_Click(object sender, RoutedEventArgs e)
    {
        if (!_layoutUiReady || _layoutBusy || _layoutRestoring) return;
        DesktopReadResult current;
        _layoutBusy = true;
        try
        {
            current = await Task.Run(() => DesktopLayoutService.ReadIcons());
            _layoutCurrent = current;
        }
        catch (Exception ex)
        {
            ShowLayoutBanner(false, "读取当前桌面失败：" + ex.Message);
            return;
        }
        finally { _layoutBusy = false; }

        int w = current.Success ? current.ScreenWidth : 0;
        int h = current.Success ? current.ScreenHeight : 0;
        var target = DesktopLayoutRules.PickForManualRestore(_layouts, _layoutBaselines, w, h);
        if (target == null)
        {
            ShowLayoutBanner(false, "还没有可恢复的布局，请先点「保存当前布局」。");
            return;
        }
        await RestoreLayoutAsync(target, auto: false);
    }

    private async void LayoutUndo_Click(object sender, RoutedEventArgs e)
    {
        if (!_layoutUiReady || _layoutBusy || _layoutRestoring) return;
        var snap = DesktopLayoutStore.LoadPreRestoreSnapshot();
        if (snap == null)
        {
            UpdateLayoutUndoButton();
            ShowLayoutBanner(false, "还没有可以撤销的恢复操作。");
            return;
        }
        bool ok = await RestoreLayoutAsync(snap, auto: false, saveUndoSnapshot: false);
        if (ok)
        {
            DesktopLayoutStore.DeletePreRestoreSnapshot();
            UpdateLayoutUndoButton();
            ShowLayoutBanner(true, "已撤销上次恢复，桌面回到恢复前的位置。");
        }
    }

    private async Task<bool> RestoreLayoutAsync(DesktopLayout layout, bool auto, bool saveUndoSnapshot = true)
    {
        if (_layoutBusy || _layoutRestoring) return false;
        _layoutRestoring = true;
        try
        {
            // 恢复前先自动留一份当前桌面快照，点错布局或恢复结果不理想时可一键撤销。
            if (saveUndoSnapshot)
            {
                var before = await Task.Run(() => DesktopLayoutService.ReadIcons());
                if (before.Success && before.Icons.Count > 0)
                {
                    DesktopLayoutStore.SavePreRestoreSnapshot(new DesktopLayout
                    {
                        Id = "pre-restore",
                        Name = "恢复前自动备份",
                        SavedAt = DateTime.Now,
                        ScreenWidth = before.ScreenWidth,
                        ScreenHeight = before.ScreenHeight,
                        SpacingX = before.SpacingX,
                        SpacingY = before.SpacingY,
                        IconSize = before.IconSize,
                        Icons = before.Icons,
                    });
                    UpdateLayoutUndoButton();
                }
            }

            bool mismatch = _layoutCurrent != null && _layoutCurrent.Success &&
                            !layout.MatchesResolution(_layoutCurrent.ScreenWidth, _layoutCurrent.ScreenHeight);
            string prefix = auto ? "检测到分辨率变化，正在自动还原"
                : mismatch ? $"这份布局保存于 {layout.ResolutionText}，与当前屏幕不同，正在按名称写回（越界坐标会收拢）"
                : "正在恢复";
            ShowLayoutBanner(true, prefix + $"布局「{layout.Name}」（{layout.Icons.Count} 个图标）…");
            var res = await Task.Run(() => DesktopLayoutService.Restore(layout, _settings.DesktopAutoFixAutoArrange));
            _lastDisplayChange = DateTime.Now; // 稳定期内不让基线轮询把刚恢复的画面又覆盖掉
            _layoutCurrent = await Task.Run(() => DesktopLayoutService.ReadIcons());
            UpdateLayoutStatusText();
            RenderLayoutList();
            UpdateLayoutUndoButton();
            string tail = mismatch && res.Success && _layoutCurrent.Success
                ? $" （布局来自 {layout.ResolutionText}，当前屏幕 {_layoutCurrent.ScreenWidth}×{_layoutCurrent.ScreenHeight}）"
                : "";
            ShowLayoutBanner(res.Success, (auto ? "分辨率变化后已自动恢复：" : "恢复结果：") + res.Message + tail);
            return res.Success;
        }
        catch (Exception ex) { ShowLayoutBanner(false, "恢复失败：" + ex.Message); return false; }
        finally { _layoutRestoring = false; }
    }

    private void LayoutAuto_Click(object sender, RoutedEventArgs e)
    {
        if (!_layoutUiReady) return;
        bool on = ChkLayoutAuto.IsChecked == true;
        _settings.DesktopAutoRestore = on;
        Storage.SaveSettings(_settings);
        UpdateLayoutStatusText();
        ShowLayoutBanner(on, on
            ? "已开启自动恢复：切换分辨率并稳定约 1.6 秒后，按当前分辨率匹配最近保存的布局；没有对应布局时使用该分辨率自己的自动基线，不会把其它分辨率的坐标硬套过来。"
            : "已关闭自动恢复：分辨率变化后迈新不会改动桌面图标。");
    }

    private void OnDisplayChanged()
    {
        if (!_layoutUiReady) return;
        if (_settings.DesktopAutoRestore && (_layouts.Count > 0 || _layoutBaselines.Count > 0))
        {
            _layoutRestoreDelay.Stop();
            _layoutRestoreDelay.Start();
            if (NavLayout?.IsChecked == true) ShowLayoutBanner(true, "检测到分辨率变化，等待桌面稳定后按当前分辨率匹配布局…");
        }
        else
        {
            UpdateLayoutStatusText();
        }
    }

    private async void RestoreAfterDisplayChange()
    {
        if (!_settings.DesktopAutoRestore) return;
        DesktopReadResult info;
        try { info = await Task.Run(() => DesktopLayoutService.ReadIcons()); }
        catch { return; }
        _layoutCurrent = info;
        if (!info.Success) return;
        var target = DesktopLayoutRules.PickForAutoRestore(_layouts, _layoutBaselines, info.ScreenWidth, info.ScreenHeight);
        if (target == null)
        {
            UpdateLayoutStatusText();
            if (NavLayout?.IsChecked == true)
                ShowLayoutBanner(true, $"当前分辨率 {info.ScreenWidth}×{info.ScreenHeight} 还没有保存过布局或自动基线，未改动桌面。");
            return;
        }
        await RestoreLayoutAsync(target, auto: true);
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
        SetUsageHint("正在联网刷新实时额度…", "#B86E00");
        try
        {
            // 先快速呈现本机记录 + 上次网络缓存，不让网络探测卡住页面；同时明确标出“这是缓存，正在刷新”。
            AiUsageSnapshot snap;
            try
            {
                if (_usageSnap == null)
                {
                    var cached = AiQuotaService.LoadCache();
                    bool hasCache = cached.Count > 0;
                    if (TxtUsageUpdated != null)
                        TxtUsageUpdated.Text = hasCache ? "正在读取本机记录与上次缓存…" : "正在读取本机记录，实时额度刷新中…";
                    SetUsageHint(hasCache ? "当前显示上次缓存，正在联网刷新实时额度…" : "首次查询实时额度通常需要几秒，请稍候…", "#B86E00");
                }
                snap = await Task.Run(() => AiUsageService.Load());
            }
            catch (Exception ex)
            {
                if (TxtUsageUpdated != null) TxtUsageUpdated.Text = "读取失败：" + ex.Message;
                SetUsageHint("读取本机额度失败；可点右侧「立即刷新」重试。", "#C93B48");
                return;
            }
            snap.NetworkQuotas = AiQuotaService.LoadCache();
            AiQuotaService.ApplyToSnapshot(snap);
            _usageSnap = snap;
            ApplyUsageView(snap, UsageViewPhase.CachedRefreshing);

            // 再刷新网络额度（5 分钟缓存；手动刷新强制请求）。
            List<NetworkQuotaResult> net;
            string? netError = null;
            try { net = await AiQuotaService.RefreshNetworkAsync(forceNetwork); }
            catch (Exception ex)
            {
                net = snap.NetworkQuotas;
                netError = ex.Message;
            }
            AiUsageSnapshot localNow;
            try { localNow = await Task.Run(() => AiUsageService.Load()); }
            catch { localNow = snap; }
            localNow.NetworkQuotas = net;
            AiQuotaService.ApplyToSnapshot(localNow);
            _usageSnap = localNow;
            ApplyUsageView(localNow, netError == null ? UsageViewPhase.Fresh : UsageViewPhase.CacheFailed, netError);
        }
        finally { _usageBusy = false; }
    }

    private enum UsageViewPhase { CachedRefreshing, Fresh, CacheFailed }

    private void SetUsageHint(string text, string colorHex)
    {
        if (TxtUsageHint == null) return;
        if (string.IsNullOrEmpty(text)) { TxtUsageHint.Visibility = Visibility.Collapsed; return; }
        TxtUsageHint.Text = text;
        TxtUsageHint.Foreground = Brush(colorHex);
        TxtUsageHint.Visibility = Visibility.Visible;
    }

    private static (int NetFresh, int NetCached, int Local) CountQuotaSources(IEnumerable<ProviderQuota> quotas)
    {
        int netFresh = 0, netCached = 0, local = 0;
        foreach (var q in quotas)
        {
            if (!q.IsLive) continue;
            if (!q.NetworkLive) local++;
            else if (q.IsStaleCache) netCached++;
            else netFresh++;
        }
        return (netFresh, netCached, local);
    }

    private void ApplyUsageView(AiUsageSnapshot snap, UsageViewPhase phase = UsageViewPhase.Fresh, string? netError = null)
    {
        if (TxtUsageUpdated != null)
        {
            var (netFresh, netCached, localLive) = CountQuotaSources(snap.Quotas);
            string cacheAt = snap.NetworkQuotas.Count > 0 && snap.NetworkQuotas.Max(q => q.FetchedAt) != default
                ? snap.NetworkQuotas.Max(q => q.FetchedAt).ToString("HH:mm:ss")
                : snap.ScannedAt.ToString("HH:mm:ss");
            switch (phase)
            {
                case UsageViewPhase.CachedRefreshing:
                    TxtUsageUpdated.Text = $"缓存于 {cacheAt} · 正在刷新联网额度…";
                    SetUsageHint(snap.NetworkQuotas.Count > 0
                        ? $"当前显示的是 {cacheAt} 的缓存，联网额度正在刷新，完成后会自动更新。"
                        : "本机记录已显示；正在联网查询额度，通常需要几秒…", "#B86E00");
                    break;
                case UsageViewPhase.CacheFailed:
                    bool hasNetCache = snap.NetworkQuotas.Count > 0;
                    TxtUsageUpdated.Text = hasNetCache ? $"缓存于 {cacheAt} · 刷新失败" : $"最近读取 {snap.ScannedAt:HH:mm:ss} · 刷新失败";
                    SetUsageHint(hasNetCache
                        ? $"刷新失败：{netError ?? "网络不可用"} · 仍显示 {cacheAt} 的缓存，点「立即刷新」重试。"
                        : $"刷新失败：{netError ?? "网络不可用"} · 点「立即刷新」重试。", "#C93B48");
                    break;
                default:
                    string srcText = (netFresh + netCached) > 0
                        ? $"{netFresh} 个联网额度" + (netCached > 0 ? $" · {netCached} 个缓存" : "")
                        : (localLive > 0 ? $"本机数据 {localLive} 项" : "暂无额度");
                    TxtUsageUpdated.Text = $"最近读取 {snap.ScannedAt:HH:mm:ss} · {srcText}";
                    if (netCached > 0)
                        SetUsageHint($"部分平台暂时无法刷新（{netCached} 个），仍显示上次缓存；点「立即刷新」可重试。", "#B86E00");
                    else if (netFresh > 0)
                        SetUsageHint("联网额度已刷新，均为最新", "#0E8F63");
                    else if (localLive > 0)
                        SetUsageHint("已读取本机数据，尚未配置或登录联网平台", "#5F6E8C");
                    else
                        SetUsageHint("已读取本机记录，暂无联网额度", "#5F6E8C");
                    break;
            }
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
        var staleNames = new List<string>();
        foreach (var q in snap.Quotas)
        {
            if (q.State == QuotaState.Error && q.Hint.Length > 0) errs.Add($"{q.Name}：{q.Hint}");
            else if (q.IsStaleCache) staleNames.Add(q.Name);
        }
        var (netFresh, netCached, _) = CountQuotaSources(snap.Quotas);
        if (staleNames.Count > 0)
            ShowUsageBanner(false, $"部分平台未能刷新，仍显示上次缓存：{string.Join("、", staleNames)}" + (errs.Count > 0 ? "；" + string.Join("；", errs) : ""));
        else if (errs.Count > 0)
            ShowUsageBanner(false, "部分平台未能刷新：" + string.Join("；", errs));
        else if (netFresh > 0)
            ShowUsageBanner(true, $"已刷新（{snap.ScannedAt:HH:mm:ss}），{netFresh} 个联网额度已更新。");
        else if (netCached > 0)
            ShowUsageBanner(false, "联网额度暂时无法刷新，仍显示上次缓存。");
        else
            ShowUsageBanner(true, $"已刷新（{snap.ScannedAt:HH:mm:ss}），已读取本机记录（暂无联网额度）。");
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
                _quotaCapsule = new AiQuotaCapsuleWindow(_settings.CapsuleTransparentBackground);
                _quotaCapsule.OpenRequested += () => Dispatcher.BeginInvoke(new Action(() => OpenUsagePageFromCapsule()));
                _quotaCapsule.RefreshRequested += () => Dispatcher.BeginInvoke(new Action(async () =>
                {
                    if (_usageBusy) return;
                    await RunUsageRefreshAsync(silent: true, forceNetwork: true);
                }));
                _quotaCapsule.BackgroundToggleRequested += () => Dispatcher.BeginInvoke(new Action(ToggleCapsuleTransparency));
                _quotaCapsule.HideRequested += () => Dispatcher.BeginInvoke(new Action(() =>
                {
                    _settings.AiQuotaCapsuleEnabled = false;
                    Storage.SaveSettings(_settings);
                    if (ChkQuotaCapsule != null) ChkQuotaCapsule.IsChecked = false;
                    if (_quotaCapsule != null && _quotaCapsule.IsVisible) _quotaCapsule.Hide();
                }));
                _quotaCapsule.ExitRequested += () => Dispatcher.BeginInvoke(new Action(Close));
            }
            _quotaCapsule.SetTransparentBackground(_settings.CapsuleTransparentBackground);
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
        heading.Children.Add(new TextBlock { Text = "额度总览", FontSize = UiTokens.Title, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        if (snap.Quotas.Any(q => q.UpdatedAt.HasValue))
        {
            var latest = snap.Quotas.Where(q => q.UpdatedAt.HasValue).Max(q => q.UpdatedAt!.Value);
            heading.Children.Add(new TextBlock
            {
                Text = $"{latest:HH:mm} 更新", FontSize = UiTokens.Caption, Foreground = Brush("#7F8CA6"),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 2, 0, 0),
            });
        }
        var (netFresh, netCached, localLive) = CountQuotaSources(snap.Quotas);
        string sourceSummary = (netFresh + netCached) > 0
            ? (netCached > 0 ? $"{netFresh} 个联网 · {netCached} 个缓存 · 已配置 {activeCount} 个" : $"{netFresh} 个联网额度 · 已配置 {activeCount} 个")
            : (localLive > 0 ? $"{localLive} 个本机数据 · 已配置 {activeCount} 个" : "尚未配置平台");
        heading.Children.Add(new TextBlock
        {
            Text = activeCount > 0 ? sourceSummary : "尚未配置平台",
            FontSize = UiTokens.Caption, Foreground = Brush("#8A97AD"),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 2, 0, 0),
        });
        heading.Children.Add(new TextBlock
        {
            Text = "点击卡片可配置", FontSize = UiTokens.Caption, FontWeight = FontWeights.SemiBold, Foreground = Brush("#2F6BFF"),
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
                Text = "还没有读取到额度，点击下面「配置更多平台」登录或填写凭据即可点亮。", FontSize = UiTokens.Caption,
                Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 10, 0, 0),
            });
        }

        if (rest.Count > 0)
        {
            root.Children.Add(new TextBlock
            {
                Text = "已配置，暂无可用额度", FontSize = UiTokens.Caption, FontWeight = FontWeights.SemiBold, Foreground = Brush("#52627F"),
                Margin = new Thickness(0, 18, 0, 0),
            });
            var wrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var q in rest)
            {
                var chip = new Border
                {
                    Width = 208, Height = 42, Margin = new Thickness(0, 0, 8, 8),
                    CornerRadius = UiTokens.RadiusMd,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(10, 6, 10, 6), Cursor = Cursors.Hand,
                };
                Glass(chip, "GlassSoftBrush", "GlassBorderBrush");
                chip.MouseEnter += (_, _) => { Glass(chip, "GlassStrongBrush", null); chip.BorderBrush = Brush("#A9C1F5"); };
                chip.MouseLeave += (_, _) => Glass(chip, "GlassSoftBrush", "GlassBorderBrush");
        Motion.AttachLift(chip, 1);
                var qid = q.Id;
                chip.MouseLeftButtonUp += (_, e) => { OpenProviderConfig(qid); e.Handled = true; };
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var logo = ProviderLogos.Create(q.Id, 22);
                logo.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(logo, 0);
                row.Children.Add(logo);
                var nm = new TextBlock
                {
                    Text = q.Name, FontSize = UiTokens.Caption, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(7, 0, 4, 0), TextTrimming = TextTrimming.CharacterEllipsis,
                };
                Grid.SetColumn(nm, 1);
                row.Children.Add(nm);
                var st = new TextBlock
                {
                    Text = q.StatusText, FontSize = UiTokens.Micro, Foreground = Brush("#8A97AD"),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(st, 2);
                row.Children.Add(st);
                var gear = new TextBlock
                {
                    Text = "\uE713", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = UiTokens.Micro,
                    Foreground = Brush("#9AA7BC"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0),
                };
                Grid.SetColumn(gear, 3);
                row.Children.Add(gear);
                chip.Child = row;
                string chipTip = q.TooltipText + (AiQuotaConfig.IsConfigured(q.Id) ? "\n\n已保存配置，点击可修改或清除" : "\n\n点击配置这个平台");
                chip.ToolTip = new ToolTip
                {
                    Style = Application.Current?.TryFindResource("CapsuleToolTip") as Style,
                    Content = new TextBlock { Text = chipTip, FontSize = UiTokens.Caption, TextWrapping = TextWrapping.Wrap, LineHeight = 19 },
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
            CornerRadius = UiTokens.RadiusMd,
            BorderThickness = new Thickness(1), Cursor = Cursors.Hand,
        };
        Glass(entry, "GlassSoftBrush", "GlassBorderBrush");
        entry.MouseEnter += (_, _) => { Glass(entry, "GlassStrongBrush", null); entry.BorderBrush = Brush("#A9C1F5"); };
        entry.MouseLeave += (_, _) => Glass(entry, "GlassSoftBrush", "GlassBorderBrush");
        Motion.AttachLift(entry);
        entry.MouseLeftButtonUp += (_, e) => { OpenMoreProvidersDialog(); e.Handled = true; };

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconBox = new Border
        {
            Width = 36, Height = 36, CornerRadius = UiTokens.RadiusMd, Background = Brush("#E8F0FF"),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "\uE710", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = UiTokens.Subtitle,
                Foreground = Brush("#2F6BFF"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        Grid.SetColumn(iconBox, 0);
        row.Children.Add(iconBox);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(11, 0, 8, 0) };
        text.Children.Add(new TextBlock
        {
            Text = "配置更多平台", FontSize = UiTokens.Body, FontWeight = FontWeights.SemiBold, Foreground = Brush("#22304F"),
        });
        text.Children.Add(new TextBlock
        {
            Text = $"已配置 {activeCount} 个 · 共 {snap.Quotas.Count} 个平台可选，点击选择要配置的平台",
            FontSize = UiTokens.Caption, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 3, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);

        var arrow = new TextBlock
        {
            Text = "\uE76C", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = UiTokens.Caption,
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
            string result = await RefreshAfterProviderConfigAsync(id, action == ProviderConfigAction.Saved);
            picker?.UpdateQuotas(_usageSnap?.Quotas ?? new List<ProviderQuota>());
            return result;
        });
        picker.ShowDialog();
    }

    private Border BuildQuotaTile(ProviderQuota q)
    {
        var accent = ColorFromHex(q.AccentHex);
        var accentBrush = new SolidColorBrush(accent);
        var tile = new Border
        {
            CornerRadius = UiTokens.RadiusLg,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(13, 12, 13, 13), Margin = new Thickness(0, 0, 9, 0), Cursor = Cursors.Hand,
        };
        Glass(tile, "NestedBrush", "GlassBorderBrush");
        tile.MouseEnter += (_, _) => { Glass(tile, "GlassStrongBrush", null); tile.BorderBrush = Brush("#A9C1F5"); };
        tile.MouseLeave += (_, _) => Glass(tile, "NestedBrush", "GlassBorderBrush");
        Motion.AttachLift(tile);
        string qid = q.Id;
        tile.MouseLeftButtonUp += (_, e) => { OpenProviderConfig(qid); e.Handled = true; };
        var sp = new StackPanel();
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var logo = ProviderLogos.Create(q.Id, 26);
        logo.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(logo, 0);
        top.Children.Add(logo);
        var nameText = new TextBlock
        {
            Text = q.Name, FontSize = UiTokens.Body, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(7, 0, 4, 0), TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(nameText, 1);
        top.Children.Add(nameText);
        var tileGear = new TextBlock
        {
            Text = "\uE713", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = UiTokens.Micro,
            Foreground = Brush("#9AA7BC"), VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(tileGear, 2);
        top.Children.Add(tileGear);
        sp.Children.Add(top);

        sp.Children.Add(new TextBlock
        {
            Text = q.Headline, FontSize = UiTokens.Display, FontWeight = FontWeights.Bold,
            Foreground = q.IsLive ? accentBrush : Brush("#9AA6BC"), Margin = new Thickness(0, 10, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        sp.Children.Add(new TextBlock
        {
            Text = q.IsLive
                ? (q.HeadlineLabel.Length > 0 ? q.HeadlineLabel + (q.Plan.Length > 0 ? " · " + q.Plan : "") : q.Plan) + (q.IsStaleCache ? " · 上次缓存" : (q.NetworkLive ? "" : " · 本机"))
                : q.StatusText,
            FontSize = UiTokens.Caption, Foreground = Brush(q.IsLive ? (q.IsStaleCache ? "#B86E00" : "#5F6E8C") : "#8A97AD"), Margin = new Thickness(0, 1, 0, 0),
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

        string detail = q.IsStaleCache
            ? q.Hint
            : (q.IsLive
                ? (q.Windows.Count > 0 ? q.Windows[0].MetaText : q.DetailLine)
                : (q.Hint.Length > 0 ? q.Hint : q.DetailLine));
        if (detail.Length == 0) detail = q.DetailLine;
        sp.Children.Add(new TextBlock
        {
            Text = detail, FontSize = UiTokens.Micro, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 8, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis, LineHeight = 16, MaxHeight = 32, TextWrapping = TextWrapping.Wrap,
        });
        tile.Child = sp;
        string tileTip = q.TooltipText + (AiQuotaConfig.IsConfigured(q.Id) ? "\n\n已保存配置，点击可修改或清除" : "\n\n点击配置这个平台");
        tile.ToolTip = new ToolTip
        {
            Style = Application.Current?.TryFindResource("CapsuleToolTip") as Style,
            Content = new TextBlock { Text = tileTip, FontSize = UiTokens.Caption, TextWrapping = TextWrapping.Wrap, LineHeight = 19 },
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

    private async Task<string> RefreshAfterProviderConfigAsync(string id, bool saved)
    {
        try
        {
            for (int i = 0; i < 30 && _usageBusy; i++) await Task.Delay(100);
            await RunUsageRefreshAsync(silent: true, forceNetwork: true);
            var guide = AiQuotaConfig.Guide(id);
            string name = guide?.Name ?? id;
            var q = _usageSnap?.Quotas.FirstOrDefault(x => x.Id == id);
            if (!saved)
            {
                string cleared = $"{name} 的配置已清除。";
                ShowUsageBanner(true, cleared);
                return cleared;
            }
            if (guide != null && guide.IsNoteOnly)
            {
                string note = $"{name}：已保存备注（该平台没有公开额度接口，无法自动检测）。";
                ShowUsageBanner(true, note);
                return note;
            }
            if (q != null && q.IsLive)
            {
                string head = q.HeadlineLabel.Length > 0 ? $"{q.HeadlineLabel} {q.Headline}" : q.Headline;
                string ok = $"{name}：检测成功，{head}" + (q.Plan.Length > 0 ? " · " + q.Plan : "");
                ShowUsageBanner(true, ok);
                return ok;
            }
            if (q != null && q.State == QuotaState.Error)
            {
                string fail = $"{name} 检测失败：{q.Hint}";
                ShowUsageBanner(false, fail);
                return fail;
            }
            string pending = $"{name}：已保存，暂未读取到数据" + (q != null && q.Hint.Length > 0 ? "：" + q.Hint : "");
            ShowUsageBanner(id is "workbuddy" or "deepseek", pending);
            return pending;
        }
        catch (Exception ex)
        {
            string err = "刷新额度失败：" + ex.Message;
            ShowUsageBanner(false, err);
            return err;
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
        FrameworkElement tileContent = ProviderLogos.Create(providerId, 34);
        var tile = new Border
        {
            Width = 52, Height = 52, CornerRadius = UiTokens.RadiusLg, Background = Brush(softHex),
            VerticalAlignment = VerticalAlignment.Center,
            Child = tileContent,
        };
        Grid.SetColumn(tile, 0);
        top.Children.Add(tile);
        var head = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var heading = new StackPanel { Orientation = Orientation.Horizontal };
        heading.Children.Add(new TextBlock { Text = title, FontSize = UiTokens.TitleLarge, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        heading.Children.Add(Pill(badge, softHex, accentHex, new Thickness(10, 0, 0, 0)));
        string tipText = string.Join("\n", new[] { subtitle, note }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (tipText.Length > 0)
        {
            var info = new TextBlock { Margin = new Thickness(9, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            info.SetResourceReference(FrameworkElement.StyleProperty, "InfoHint");
            info.ToolTip = new ToolTip
            {
                Style = Application.Current?.TryFindResource("CapsuleToolTip") as Style,
                Content = new TextBlock { Text = tipText, FontSize = UiTokens.Caption, TextWrapping = TextWrapping.Wrap, LineHeight = 19, MaxWidth = 330 },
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
                CornerRadius = UiTokens.RadiusMd,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 10, 14, 11),
                Margin = new Thickness(0, 0, i == stats.Count - 1 ? 0 : 10, 0),
            };
            Glass(box, "NestedBrush", "GlassBorderBrush");
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = st.Label, FontSize = UiTokens.Caption, Foreground = Brush("#5F6E8C") });
            sp.Children.Add(new TextBlock
            {
                Text = st.Value, FontSize = UiTokens.MetricS, FontWeight = FontWeights.Bold, Foreground = Brush(st.AccentHex),
                Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (st.Sub.Length > 0)
                sp.Children.Add(new TextBlock { Text = st.Sub, FontSize = UiTokens.Caption, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap, LineHeight = 17 });
            box.Child = sp;
            Grid.SetColumn(box, i);
            grid.Children.Add(box);
        }
    }

    private Border BuildUsageTaskRow(string title, bool isToday, string meta, string bigValue, string bigUnit, string accentHex, string subLine = "")
    {
        var row = new Border
        {
            CornerRadius = UiTokens.RadiusMd,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 11, 16, 11), Margin = new Thickness(0, 0, 0, 8)
        };
        Glass(row, "GlassBrush", "GlassBorderBrush");
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var heading = new StackPanel { Orientation = Orientation.Horizontal };
        heading.Children.Add(new TextBlock { Text = title, FontSize = UiTokens.Subtitle, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 560 });
        if (isToday) heading.Children.Add(Pill("今天", "#E8F0FF", "#1E52D6", new Thickness(8, 0, 0, 0)));
        left.Children.Add(heading);
        left.Children.Add(new TextBlock { Text = meta, FontSize = UiTokens.Caption, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        var line = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        line.Children.Add(new TextBlock { Text = bigValue, FontSize = UiTokens.TitleLarge, FontWeight = FontWeights.Bold, Foreground = Brush(accentHex), VerticalAlignment = VerticalAlignment.Center });
        if (bigUnit.Length > 0)
            line.Children.Add(new TextBlock { Text = " " + bigUnit, FontSize = UiTokens.Caption, Foreground = Brush("#7F8CA6"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) });
        right.Children.Add(line);
        if (subLine.Length > 0)
            right.Children.Add(new TextBlock { Text = subLine, FontSize = UiTokens.Caption, Foreground = Brush("#7F8CA6"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 0) });
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        row.Child = grid;
        return row;
    }

    private static TextBlock SectionLabel(string text) => new()
    {
        Text = text, FontSize = UiTokens.Body, FontWeight = FontWeights.SemiBold, Foreground = Brush("#4E5D7A"), Margin = new Thickness(2, 14, 0, 8)
    };

    private static Border MiniNotice(bool warn, string text)
    {
        return new Border
        {
            Background = Brush(warn ? "#FFF6E4" : "#EEF4FF"), CornerRadius = UiTokens.RadiusMd,
            BorderBrush = Brush(warn ? "#F1D9AA" : "#D5E2FB"), BorderThickness = new Thickness(1),
            Padding = new Thickness(13, 9, 13, 9), Margin = new Thickness(0, 0, 0, 8),
            Child = new TextBlock { Text = text, FontSize = UiTokens.Body, Foreground = Brush(warn ? "#7A5208" : "#29488F"), TextWrapping = TextWrapping.Wrap, LineHeight = 20 }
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
            if (sessions.Count > 8) children.Add(new TextBlock { Text = $"另有 {sessions.Count - 8} 个更早会话", FontSize = UiTokens.Caption, Foreground = Brush("#8A97AD"), Margin = new Thickness(2, 2, 0, 0) });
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
            if (sessions.Count > 8) children.Add(new TextBlock { Text = $"另有 {sessions.Count - 8} 个更早会话", FontSize = UiTokens.Caption, Foreground = Brush("#8A97AD"), Margin = new Thickness(2, 2, 0, 0) });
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
            CornerRadius = UiTokens.RadiusMd,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 0, 10)
        };
        Glass(form, "GlassBrush", "GlassBorderBrush");
        var fs = new StackPanel();
        fs.Children.Add(new TextBlock { Text = "记录一笔豆包消耗", FontSize = UiTokens.Subtitle, FontWeight = FontWeights.SemiBold });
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
            children.Add(new TextBlock { Text = "还没有记录", FontSize = UiTokens.Body, Foreground = Brush("#8A97AD"), Margin = new Thickness(2, 6, 0, 0) });
        }
        else
        {
            children.Add(SectionLabel("已记录"));
            foreach (var e in entries.Take(30))
            {
                var row = new Border
                {
                    CornerRadius = UiTokens.RadiusMd,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(16, 11, 16, 11), Margin = new Thickness(0, 0, 0, 8)
                };
                Glass(row, "GlassBrush", "GlassBorderBrush");
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var l = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                l.Children.Add(new TextBlock { Text = e.TaskName, FontSize = UiTokens.Subtitle, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                l.Children.Add(new TextBlock { Text = e.DateText + (e.Note.Length > 0 ? " · " + e.Note : "") + " · 手动录入，按原值记录", FontSize = UiTokens.Caption, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 4, 0, 0) });
                Grid.SetColumn(l, 0); g.Children.Add(l);
                var r = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var amt = new TextBlock { Text = AiUsageMath.FormatCredit(e.Amount), FontSize = UiTokens.TitleLarge, FontWeight = FontWeights.Bold, Foreground = Brush("#2F6BFF"), VerticalAlignment = VerticalAlignment.Center };
                r.Children.Add(amt);
                var unit = new TextBlock { Text = " 额度", FontSize = UiTokens.Caption, Foreground = Brush("#7F8CA6"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) };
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
            if (entries.Count > 30) children.Add(new TextBlock { Text = $"仅显示最近 30 条，共 {entries.Count} 条", FontSize = UiTokens.Caption, Foreground = Brush("#8A97AD"), Margin = new Thickness(2, 2, 0, 0) });
        }
        return BuildUsageShell("豆包", "手动记账", "#E0558A", "#FFEAF2", "doubao",
            "没有公开接口，用明细记账", stats, note, children);
    }

    private TextBox MakeUsageInput(string text, bool fixedWidth, string tooltip)
    {
        var tb = new TextBox
        {
            Text = text,
            FontSize = UiTokens.Body,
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

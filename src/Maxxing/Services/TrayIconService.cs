using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Maxxing.Services;

/// <summary>
/// 系统托盘图标（原生 Shell_NotifyIcon 实现，全程使用固定 guidItem）。
/// 开发版与正常版各用一个固定 GUID：无论从哪个目录（dist 或 staging）运行同一版本，
/// Windows 通知区域都复用同一个 GUID 对应的图标位，而不会为每个路径/进程各生成一个图标；
/// 退出时显式 NIM_DELETE 销毁图标，杜绝幽灵图标。
/// 右键菜单仍使用自绘 WPF <see cref="TrayMenuWindow"/>（圆角卡片），不依赖系统默认 ContextMenuStrip。
/// </summary>
public sealed class TrayIconService : IDisposable
{
    // 固定 GUID（一经发布永不改动，不要换成每次启动随机生成的 Guid.NewGuid()）
    public static Guid DevTrayGuid { get; } = new("7E3A9C41-2B5D-4F8A-9C1E-6D4B8A2F0E11");
    public static Guid StableTrayGuid { get; } = new("4F2B8D60-9A1C-4E7B-B3D5-8C6A1E9F2B04");

    public static Guid ResolveTrayGuid(bool isDev) => isDev ? DevTrayGuid : StableTrayGuid;
    public static Guid EditionTrayGuid => ResolveTrayGuid(Storage.IsDevEdition);

    /// <summary>消息窗口标题（供诊断命令定位同版本托盘消息窗口句柄，两个版本互不干扰）。</summary>
    public static string HostWindowTitleFor(bool isDev) => isDev ? "Maxxing.Tray.Host.Dev" : "Maxxing.Tray.Host.Stable";

    private const uint NIM_ADD = 0;
    private const uint NIM_MODIFY = 1;
    private const uint NIM_DELETE = 2;
    private const uint NIM_SETVERSION = 4;
    private const uint NOTIFYICON_VERSION_4 = 4;
    private const int WM_DPICHANGED = 0x02E0;
    private const uint NIF_MESSAGE = 0x0001;
    private const uint NIF_ICON = 0x0002;
    private const uint NIF_TIP = 0x0004;
    private const uint NIF_INFO = 0x0010;
    private const uint NIF_GUID = 0x0020;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_CONTEXTMENU = 0x007B;
    private const int WmTrayCallback = 0x8000 + 1234; // WM_APP + 1234，仅供本消息窗口接收托盘回调
    private const uint IconUid = 1;

    private readonly Guid _guid;
    private readonly bool _registerNativeIcon;
    private readonly Dispatcher _dispatcher;
    private Icon? _iconImage;
    private HwndSource? _source;
    private IntPtr _hwnd;
    private uint _taskbarCreatedMsg;
    private bool _added;
    private bool _disposed;
    private bool _batteryPaused;
    private string _tooltip;
    private bool _isFallbackIcon;
    private string _iconLoadSource = "";
    private bool _sessionEventsAttached;
    private readonly TrayMenuWindow _menu;
    private DateTime _lastMenuRequestUtc = DateTime.MinValue;

    public event Action? OpenRequested;
    public event Action? TodoRequested;
    public event Action? ExitRequested;
    public event Action? CheckUpdateRequested;
    public event Action? SettingsRequested;
    public event Action? ToggleBatteryRequested;

    public TrayIconService(string tooltip) : this(tooltip, true) { }

    /// <param name="registerTrayIcon">测试模式传 false：只保留消息窗口与自绘菜单供测试使用，绝不往真系统托盘注册图标。</param>
    public TrayIconService(string tooltip, bool registerTrayIcon)
    {
        // 硬性防污染：测试进程即使误传 registerTrayIcon:true 也绝不往真系统托盘写图标、不做 NIM_DELETE
        _registerNativeIcon = registerTrayIcon && !Storage.IsTestMode;
        _tooltip = string.IsNullOrWhiteSpace(tooltip) ? "Maxxing" : tooltip;
        _guid = EditionTrayGuid;
        _dispatcher = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

        // 先创建消息窗口拿 hwnd，以便按当前显示器 DPI 从多尺寸 .ico 里精确取帧
        var ps = new HwndSourceParameters(HostWindowTitleFor(Storage.IsDevEdition))
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
        };
        _source = new HwndSource(ps);
        _hwnd = _source.Handle;
        _source.AddHook(WndProc);
        _taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");

        // 加载真实品牌图标（直接从嵌入式多尺寸 .ico 流构造，不再走 GetHicon+临时ico —— 旧法在 .NET 10 下会抛 ArgumentException 静默退化成默认窗口图标）
        _iconImage = LoadBrandIcon(Storage.IsDevEdition, out _isFallbackIcon, out _iconLoadSource, GetDpiForWindowSafe(_hwnd));

        _menu = new TrayMenuWindow { Owner = null };
        _menu.ExitRequested += () => ExitRequested?.Invoke();
        _menu.TodoRequested += () => TodoRequested?.Invoke();
        _menu.ToggleBatteryRequested += () => ToggleBatteryRequested?.Invoke();
        _menu.OpenRequested += () => OpenRequested?.Invoke();
        _menu.SettingsRequested += () => SettingsRequested?.Invoke();
        _menu.CheckUpdateRequested += () => CheckUpdateRequested?.Invoke();

        if (_registerNativeIcon)
        {
            // 清理本软件自己的陈旧/异路径托盘注册项与脏缓存，避免多路径残留或通用图标快照长期挂在溢出面板里
            try { CleanupOwnStaleShellRegistrations(); } catch (Exception ex) { AppLog.Warn("清理陈旧托盘注册项失败", ex); }
            AddOrRefreshNativeIcon(NIM_ADD);

            // 系统注销/关机或进程退出兜底清理托盘图标，杜绝异常退出留下幽灵图标
            try
            {
                var app = System.Windows.Application.Current;
                if (app != null)
                {
                    app.SessionEnding += OnSessionEnding;
                    AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
                    _sessionEventsAttached = true;
                }
            }
            catch { }
        }
    }

    private void OnSessionEnding(object sender, System.Windows.SessionEndingCancelEventArgs e)
    {
        try { Dispose(); } catch { }
    }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        try { Dispose(); } catch { }
    }

    private static uint GetDpiForWindowSafe(IntPtr hwnd)
    {
        try
        {
            if (hwnd != IntPtr.Zero)
            {
                uint dpi = GetDpiForWindow(hwnd);
                if (dpi >= 96) return dpi;
            }
        }
        catch { }
        return 96;
    }

    private static int PickTrayFrameSize(uint dpi)
    {
        // Windows 11 任务栏托盘图标基准约 24 逻辑像素，映射到 .ico 里已有的精确原始帧（避免把 512x512 PNG 转成无压缩大图标或缩放模糊）
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64 };
        double target = 24.0 * dpi / 96.0;
        int best = 32;
        double bestDiff = double.MaxValue;
        foreach (int s in sizes)
        {
            double d = Math.Abs(s - target);
            if (d < bestDiff) { bestDiff = d; best = s; }
        }
        return best;
    }

    /// <summary>
    /// 从嵌入式多分辨率 .ico 直接加载真实品牌图标（稳定版蓝色 app.ico、开发版红色 app_dev.ico）。
    /// 全程在内存流中完成：不写临时 .ico 文件、不调用 GetHicon/Icon.Save，避免 .NET 10 下 Icon(string) 格式校验抛异常。
    /// </summary>
    public static Icon LoadBrandIcon(bool isDev, out bool isFallback, out string sourceInfo, uint dpi = 96)
    {
        isFallback = false;
        sourceInfo = "";
        int px = PickTrayFrameSize(dpi);

        // 第 1 优先：嵌入式多尺寸 app.ico / app_dev.ico
        try
        {
            string packUri = isDev ? "pack://application:,,,/Assets/app_dev.ico" : "pack://application:,,,/Assets/app.ico";
            var sri = System.Windows.Application.GetResourceStream(new Uri(packUri, UriKind.Absolute));
            if (sri != null)
            {
                using var s = sri.Stream;
                var ic = new Icon(s, new System.Drawing.Size(px, px));
                if (ic.Width > 0 && MatchesBrandColors(ic, isDev))
                {
                    sourceInfo = $"embedded-ico:{px}x{px}";
                    return ic;
                }
                ic.Dispose();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"托盘图标从嵌入 .ico 加载失败（{isDev}），尝试 exe 内嵌图标", ex);
        }

        // 第 2 备选：可执行文件自身的 Win32 图标资源（csproj ApplicationIcon 编译进去的蓝/红图标）
        try
        {
            string? exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
            {
                ushort idx = 0;
                IntPtr hIcon = ExtractAssociatedIconW(IntPtr.Zero, exePath, ref idx);
                if (hIcon != IntPtr.Zero)
                {
                    try
                    {
                        using var raw = Icon.FromHandle(hIcon);
                        var ic = (Icon)raw.Clone();
                        if (ic.Width > 0 && MatchesBrandColors(ic, isDev))
                        {
                            sourceInfo = $"exe-associated-icon:{ic.Width}x{ic.Height}";
                            return ic;
                        }
                        ic.Dispose();
                    }
                    finally
                    {
                        DestroyIcon(hIcon);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("托盘图标从 exe 内嵌资源提取也失败", ex);
        }

        // 最后兜底才用系统默认图标，且必须写 WARN 日志并让自检接口识别出来（绝不静默）
        isFallback = true;
        sourceInfo = "fallback-SystemIcons.Application";
        AppLog.Warn($"托盘品牌图标全部加载失败（isDev={isDev}），已使用兜底默认图标并标记 fallback=true");
        return SystemIcons.Application;
    }

    /// <summary>品牌色签名验证：稳定版蓝色主导（B-R 显著为正）、开发版红色主导（R-B 显著为正）；系统默认窗口图标近似灰白，差值接近 0，可一秒识别被污染图标。</summary>
    public static bool MatchesBrandColors(Icon icon, bool isDev)
    {
        EvaluateBrandColors(icon, out int blueMinusRed, out int redMinusBlue);
        return isDev ? redMinusBlue > 20 : blueMinusRed > 20;
    }

    public static void EvaluateBrandColors(Icon icon, out int blueMinusRed, out int redMinusBlue)
    {
        blueMinusRed = 0;
        redMinusBlue = 0;
        if (icon == null) return;
        try
        {
            using var bmp = icon.ToBitmap();
            EvaluateBrandPixels(bmp, out blueMinusRed, out redMinusBlue);
        }
        catch { }
    }

    private static void EvaluateBrandPixels(Bitmap source, out int blueMinusRed, out int redMinusBlue)
    {
        blueMinusRed = 0;
        redMinusBlue = 0;
        try
        {
            using var b32 = new Bitmap(32, 32);
            using (var g = System.Drawing.Graphics.FromImage(b32))
            {
                g.Clear(System.Drawing.Color.Transparent);
                g.DrawImage(source, new System.Drawing.Rectangle(0, 0, 32, 32));
            }
            long sumR = 0, sumB = 0, count = 0;
            for (int y = 0; y < 32; y += 2)
            {
                for (int x = 0; x < 32; x += 2)
                {
                    var c = b32.GetPixel(x, y);
                    if (c.A < 64) continue; // 跳过透明像素，只看图标本体颜色
                    sumR += c.R;
                    sumB += c.B;
                    count++;
                }
            }
            if (count > 0)
            {
                blueMinusRed = (int)Math.Round((double)(sumB - sumR) / count);
                redMinusBlue = (int)Math.Round((double)(sumR - sumB) / count);
            }
        }
        catch { }
    }

    private static bool IsBrandSnapshotPng(byte[] png, bool isDev)
    {
        try
        {
            using var ms = new MemoryStream(png);
            using var bmp = new Bitmap(ms);
            EvaluateBrandPixels(bmp, out int bmr, out int rmb);
            return isDev ? rmb > 20 : bmr > 20;
        }
        catch { return true; } // 解析不出时不因解析异常误删正常项
    }

    private void ReloadBrandIconForDpi()
    {
        uint dpi = GetDpiForWindowSafe(_hwnd);
        var fresh = LoadBrandIcon(Storage.IsDevEdition, out bool fb, out string src, dpi);
        var old = _iconImage;
        _iconImage = fresh;
        _isFallbackIcon = fb;
        _iconLoadSource = src;
        if (_registerNativeIcon && _added && !_disposed)
        {
            var nid = BuildIconData(NIF_ICON);
            try { Shell_NotifyIcon(NIM_MODIFY, ref nid); } catch { }
        }
        try { old?.Dispose(); } catch { }
    }

    /// <summary>
    /// 只清理本软件自身的托盘注册表残留项（绝不碰其他软件）：
    /// 1) 同一固定 GUID 但 ExecutablePath 是旧路径（如 staging / bin / Temp 目录下旧副本）的条目 —— 否则 Windows 会按「路径+GUID」各留一个图标；
    /// 2) 当前路径但 InitialTooltip 缺失/不匹配的旧缓存条目（常见于曾被污染的 IconSnapshot 条目）—— 删除后由紧接着的 NIM_ADD 重建干净条目；
    /// 3) 早期未启用 NIF_GUID 时代留下的 UID=1 残留条目（仅限 InitialTooltip 为 Maxxing / Maxxing 开发版且路径位于本项目或临时测试目录内的 Maxxing.exe）。
    /// </summary>
    private void CleanupOwnStaleShellRegistrations()
    {
        string? curExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(curExe)) return;
        string curFull = Path.GetFullPath(curExe);
        string guidText = _guid.ToString("B").ToUpperInvariant();
        int removed = 0;

        using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings", writable: true);
        if (root == null) return;

        var names = root.GetSubKeyNames().ToList();
        foreach (string name in names)
        {
            try
            {
                using var sk = root.OpenSubKey(name, writable: false);
                if (sk == null) continue;
                string? iconGuid = sk.GetValue("IconGuid") as string;
                string? exePathRaw = sk.GetValue("ExecutablePath") as string;
                string? initTip = sk.GetValue("InitialTooltip") as string;
                string exePath = string.IsNullOrWhiteSpace(exePathRaw) ? "" : Path.GetFullPath(Environment.ExpandEnvironmentVariables(exePathRaw));

                bool delete = false;
                if (!string.IsNullOrWhiteSpace(iconGuid) && string.Equals(iconGuid.Trim('{', '}'), _guid.ToString("D"), StringComparison.OrdinalIgnoreCase))
                {
                    // 是本固定 GUID 的条目
                    if (!string.Equals(exePath, curFull, StringComparison.OrdinalIgnoreCase))
                    {
                        delete = true; // 旧路径（不同目录下的副本）残留的同 GUID 条目
                    }
                    else if (sk.GetValue("IconSnapshot") is byte[] snapBytes && snapBytes.Length > 0 && !IsBrandSnapshotPng(snapBytes, Storage.IsDevEdition))
                    {
                        delete = true; // 当前路径但缓存的 IconSnapshot 是通用灰白图标而非品牌图标：删掉重建干净快照（Win11 的 IconGuid 项本来不写 InitialTooltip，不能拿它当依据）
                    }
                }
                else if (iconGuid == null)
                {
                    // 旧版非 GUID 注册（UID=1）：本实例使用固定 GUID，不依赖任何 UID=1 注册；清理我们自己项目/staging/bin/Temp 路径下的所有旧非 GUID 残留
                    bool tipIsOurs = initTip != null && (initTip.StartsWith("Maxxing", StringComparison.Ordinal) || initTip.StartsWith("清镜", StringComparison.Ordinal));
                    bool nameIsOurs = exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        Path.GetFileName(exePath).StartsWith("Maxxing", StringComparison.OrdinalIgnoreCase);
                    if (tipIsOurs && !string.IsNullOrWhiteSpace(exePath) && nameIsOurs)
                    {
                        string low = exePath.ToLowerInvariant();
                        if (low.Contains(@"\doubao\chats\") || low.Contains(@"\temp\mx-") || low.StartsWith(Path.GetTempPath().ToLowerInvariant()))
                        {
                            delete = true;
                        }
                    }
                }

                if (delete)
                {
                    try
                    {
                        root.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
                        removed++;
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("删除单个陈旧托盘注册子键失败", ex);
                    }
                }
            }
            catch { }
        }

        if (removed > 0) AppLog.Info($"托盘启动自检：已清理 {removed} 条本软件陈旧/异常托盘注册项（仅本软件，未触碰其他软件）");
    }

    private NOTIFYICONDATA BuildIconData(uint flags) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = IconUid,
        uFlags = flags,
        uCallbackMessage = (uint)WmTrayCallback,
        hIcon = _iconImage?.Handle ?? IntPtr.Zero,
        szTip = Truncate(_tooltip, 127),
        szInfo = "",
        szInfoTitle = "",
        guidItem = _guid,
    };

    private static string Truncate(string? s, int max)
    {
        s ??= "";
        return s.Length <= max ? s : s[..max];
    }

    private void AddOrRefreshNativeIcon(uint command)
    {
        if (_disposed || !_registerNativeIcon || _hwnd == IntPtr.Zero) return;
        try
        {
            var full = BuildIconData(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_GUID);
            if (command == NIM_ADD)
            {
                // 先按固定 GUID 清理一次可能存在的旧槽位，再重新添加并立即 MODIFY，强制 Explorer 刷新 IconSnapshot 与 InitialTooltip（不再把旧的通用图标快照留在缓存里）
                var del = BuildIconData(NIF_GUID);
                try { Shell_NotifyIcon(NIM_DELETE, ref del); } catch { }

                _added = Shell_NotifyIcon(NIM_ADD, ref full);
                if (!_added)
                {
                    // Explorer 刚启动/忙时偶发返回 false，短暂重试一次
                    System.Threading.Thread.Sleep(150);
                    _added = Shell_NotifyIcon(NIM_ADD, ref full);
                }

                if (_added)
                {
                    var ver = BuildIconData(0);
                    ver.uTimeoutOrVersion = NOTIFYICON_VERSION_4;
                    try { Shell_NotifyIcon(NIM_SETVERSION, ref ver); } catch { }

                    var mod = BuildIconData(NIF_ICON | NIF_TIP | NIF_MESSAGE);
                    try { Shell_NotifyIcon(NIM_MODIFY, ref mod); } catch { }
                    AppLog.Info($"托盘图标已注册（{_iconLoadSource}，fallback={_isFallbackIcon}，size={_iconImage?.Width}x{_iconImage?.Height}）");
                }
                else
                {
                    AppLog.Warn("Shell_NotifyIcon(NIM_ADD) 返回 false，托盘图标本次未能添加");
                }
            }
            else
            {
                Shell_NotifyIcon(command, ref full);
                _added = true;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("添加/刷新托盘图标异常", ex);
        }
    }

    /// <summary>查询当前固定 GUID 图标是否存在于系统通知区域（供诊断命令与测试验证，跨进程可用）。</summary>
    public static bool IsGuidIconPresentInShell(Guid guid, IntPtr windowHandle)
    {
        var id = new NOTIFYICONIDENTIFIER
        {
            cbSize = Marshal.SizeOf<NOTIFYICONIDENTIFIER>(),
            hWnd = windowHandle,
            uID = windowHandle == IntPtr.Zero ? 0u : IconUid,
            guidItem = guid,
        };
        if (windowHandle != IntPtr.Zero)
        {
            int hr = Shell_NotifyIconGetRect(ref id, out _);
            if (hr == 0) return true;
        }
        // 部分系统版本对 hWnd 的匹配较宽松，再按纯 GUID 查询一次兜底
        id.hWnd = IntPtr.Zero;
        id.uID = 0;
        return Shell_NotifyIconGetRect(ref id, out _) == 0;
    }

    public void ShowBalloon(string title, string text)
    {
        if (_disposed || !_registerNativeIcon || !_added || _hwnd == IntPtr.Zero) return;
        try
        {
            var nid = BuildIconData(NIF_INFO | NIF_GUID);
            nid.szInfoTitle = Truncate(title, 63);
            nid.szInfo = Truncate(text, 255);
            nid.dwInfoFlags = 0; // NIIF_NONE（沿用原先不弹系统提示图标角的样式）
            nid.uTimeoutOrVersion = 2600;
            Shell_NotifyIcon(NIM_MODIFY, ref nid);
        }
        catch { }
    }

    public void UpdateBatteryPauseLabel(bool paused)
    {
        _batteryPaused = paused;
        if (_menu != null) _menu.UpdateBatteryPause(paused);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_disposed) return IntPtr.Zero;
        if (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg)
        {
            // 资源管理器重启后自动把同一个固定 GUID 图标挂回托盘
            _added = false;
            AddOrRefreshNativeIcon(NIM_ADD);
            return IntPtr.Zero;
        }
        if (msg == WM_DPICHANGED)
        {
            try { ReloadBrandIconForDpi(); } catch (Exception ex) { AppLog.Warn("DPI 变化重载托盘图标失败", ex); }
            return IntPtr.Zero;
        }
        if (msg == WmTrayCallback)
        {
            uint mouseMsg = unchecked((uint)((long)lParam & 0xFFFF));
            if (mouseMsg == WM_LBUTTONUP)
            {
                _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                {
                    if (!_disposed) OpenRequested?.Invoke();
                }));
                handled = true;
                return IntPtr.Zero;
            }
            if (mouseMsg == WM_RBUTTONUP || mouseMsg == WM_CONTEXTMENU)
            {
                RequestTrayMenu();
                handled = true;
                return IntPtr.Zero;
            }
        }
        return IntPtr.Zero;
    }

    private void RequestTrayMenu()
    {
        // 部分触摸板/驱动会在一次右键同时发 WM_RBUTTONUP 和 WM_CONTEXTMENU，250ms 内合并为一次
        var now = DateTime.UtcNow;
        if ((now - _lastMenuRequestUtc).TotalMilliseconds < 250) return;
        _lastMenuRequestUtc = now;

        _menu.Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            if (_menu.IsVisible) { _menu.HideMenu(); return; }
            NativePoint p;
            GetCursorPos(out p);
            _menu.UpdateBatteryPause(_batteryPaused);
            _menu.ShowAt(p.X, p.Y);
        });
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONIDENTIFIER
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public Guid guidItem;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER identifier, out RECT iconLocation);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint lpPoint);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("shell32.dll", EntryPoint = "ExtractAssociatedIconW", CharSet = CharSet.Unicode)]
    private static extern IntPtr ExtractAssociatedIconW(IntPtr hInst, string lpIconPath, ref ushort lpiIcon);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string lpWindowName);

    internal Guid GuidForTest => _guid;
    internal bool IsRegisteredNativeIconForTest => _registerNativeIcon && _added && !_disposed;
    internal bool IsFallbackIconForTest => _isFallbackIcon;
    internal string IconLoadSourceForTest => _iconLoadSource;
    internal Icon? IconForTest => _iconImage;

    /// <summary>读取注册表里指定托盘 GUID 缓存的 IconSnapshot PNG，判断 Explorer 缓存的图标是否为本软件品牌色（而非通用窗口图标）。</summary>
    public static bool TryReadShellIconSnapshotColor(Guid guid, out int blueMinusRed, out int redMinusBlue, out string detail)
    {
        blueMinusRed = 0;
        redMinusBlue = 0;
        detail = "not-found";
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings", writable: false);
            if (root == null) { detail = "no-registry-root"; return false; }
            foreach (string name in root.GetSubKeyNames())
            {
                using var sk = root.OpenSubKey(name, writable: false);
                if (sk == null) continue;
                if (!string.Equals(sk.GetValue("IconGuid") as string, guid.ToString("B"), StringComparison.OrdinalIgnoreCase)) continue;
                if (sk.GetValue("IconSnapshot") is byte[] png && png.Length > 0)
                {
                    using var ms = new MemoryStream(png);
                    using var bmp = new Bitmap(ms);
                    EvaluateBrandPixels(bmp, out blueMinusRed, out redMinusBlue);
                    detail = $"key={name},pngBytes={png.Length}";
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            detail = "err:" + ex.GetType().Name;
        }
        return false;
    }

    /// <summary>供 --tray-check 诊断命令使用：找到本版本消息窗口句柄并验证固定 GUID 图标是否在托盘中。</summary>
    public static bool QueryEditionTrayIconInShell(out IntPtr hostHwnd)
    {
        bool isDev = Storage.IsDevEdition;
        hostHwnd = FindWindow(null, HostWindowTitleFor(isDev));
        return IsGuidIconPresentInShell(ResolveTrayGuid(isDev), hostHwnd);
    }

    internal TrayMenuWindow MenuForTest => _menu;

    internal void ShowMenuAt(int x, int y) => _menu.ShowAt(x, y);

    internal void HideMenu() => _menu.HideMenu();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            // 只有真正注册过图标的实例才执行 NIM_DELETE，避免测试/预览实例把正在运行的正式图标误删
            if (_registerNativeIcon && _added && _hwnd != IntPtr.Zero)
            {
                var nid = BuildIconData(NIF_GUID);
                Shell_NotifyIcon(NIM_DELETE, ref nid);
                _added = false;
            }
        }
        catch { }
        if (_sessionEventsAttached)
        {
            try { if (System.Windows.Application.Current != null) System.Windows.Application.Current.SessionEnding -= OnSessionEnding; } catch { }
            try { AppDomain.CurrentDomain.ProcessExit -= OnProcessExit; } catch { }
            _sessionEventsAttached = false;
        }
        try { if (_source != null) { _source.RemoveHook(WndProc); _source.Dispose(); _source = null; } } catch { }
        try { _menu?.ForceClose(); } catch { }
        try { if (_iconImage != null && _isFallbackIcon) { /* SystemIcons.Application 是共享对象，不可 Dispose */ } else { _iconImage?.Dispose(); } } catch { }
        _iconImage = null;
    }
}

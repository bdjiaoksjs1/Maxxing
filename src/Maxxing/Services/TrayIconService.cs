using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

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
        _registerNativeIcon = registerTrayIcon;
        _tooltip = string.IsNullOrWhiteSpace(tooltip) ? "Maxxing" : tooltip;
        _guid = EditionTrayGuid;
        _dispatcher = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

        string packUri = Storage.IsDevEdition
            ? "pack://application:,,,/Assets/app_dev.png"
            : "pack://application:,,,/Assets/app.png";
        string tempIco = Path.Combine(Path.GetTempPath(), $"maxxing-tray-{Guid.NewGuid():N}.ico");
        try
        {
            var uri = new Uri(packUri);
            using (var s = System.Windows.Application.GetResourceStream(uri)?.Stream)
            {
                if (s != null) BitmapToIcon(s, tempIco);
            }
            _iconImage = File.Exists(tempIco) ? new Icon(tempIco) : SystemIcons.Application;
            _ = _iconImage.Handle;
            // new Icon(tempIco) 持有文件句柄直到 Icon 释放；复制一份脱离临时文件的独立图标，并立即删除临时文件
            var standalone = (Icon)_iconImage.Clone();
            _iconImage.Dispose();
            _iconImage = standalone;
        }
        catch
        {
            _iconImage = SystemIcons.Application;
        }
        finally
        {
            try { if (File.Exists(tempIco)) File.Delete(tempIco); } catch { }
        }

        // 创建隐藏的原生消息窗口（HWND）用于接收 Shell_NotifyIcon 的鼠标消息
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

        _menu = new TrayMenuWindow { Owner = null };
        _menu.ExitRequested += () => ExitRequested?.Invoke();
        _menu.TodoRequested += () => TodoRequested?.Invoke();
        _menu.ToggleBatteryRequested += () => ToggleBatteryRequested?.Invoke();
        _menu.OpenRequested += () => OpenRequested?.Invoke();
        _menu.SettingsRequested += () => SettingsRequested?.Invoke();
        _menu.CheckUpdateRequested += () => CheckUpdateRequested?.Invoke();

        if (_registerNativeIcon) AddOrRefreshNativeIcon(NIM_ADD);
    }

    private static void BitmapToIcon(Stream stream, string outIcoPath)
    {
        using var bmp = new Bitmap(stream);
        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var icon = Icon.FromHandle(hIcon);
            using var fs = new FileStream(outIcoPath, FileMode.Create, FileAccess.Write);
            icon.Save(fs);
        }
        finally
        {
            DestroyIcon(hIcon);
        }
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
            var nid = BuildIconData(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_GUID);
            if (command == NIM_ADD)
            {
                // 若旧进程异常退出残留了同 GUID 的图标，Windows 会按 NIF_GUID 复用该图标项而不是新建一个
                _added = Shell_NotifyIcon(NIM_ADD, ref nid);
            }
            else
            {
                Shell_NotifyIcon(command, ref nid);
                _added = true;
            }
        }
        catch { }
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
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string lpWindowName);

    internal Guid GuidForTest => _guid;
    internal bool IsRegisteredNativeIconForTest => _registerNativeIcon && _added && !_disposed;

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
        try { if (_source != null) { _source.RemoveHook(WndProc); _source.Dispose(); _source = null; } } catch { }
        try { _menu?.ForceClose(); } catch { }
        try { _iconImage?.Dispose(); } catch { }
    }
}

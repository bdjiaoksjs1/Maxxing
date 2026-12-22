using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Interop;

namespace Maxxing;

/// <summary>
/// 任务栏胶囊的统一排版器：支持 Win10 / Win11 的底部、顶部、左侧、右侧任务栏与多 DPI，
/// 多个胶囊（电量在右、AI 额度在左）并排贴在通知区域左侧，互不遮挡。
/// </summary>
public static class TaskbarCapsuleHost
{
    private sealed record Entry(Window Window, int Order);
    private static readonly List<Entry> Entries = new();

    public static void Register(Window window, int order)
    {
        Unregister(window);
        Entries.Add(new Entry(window, order));
        window.Closed += (_, _) => Unregister(window);
    }

    public static void Unregister(Window window) => Entries.RemoveAll(e => ReferenceEquals(e.Window, window));

    /// <summary>当前 Windows 任务栏是否为浅色主题（决定透明胶囊应该用深色墨还是浅色墨）。</summary>
    public static bool IsLightTaskbar()
    {
        try
        {
            object? value = Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "SystemUsesLightTheme", null);
            return value is int i ? i != 0 : true;
        }
        catch { return true; }
    }

    /// <summary>透明胶囊叠在任务栏上时，是否需要改用深色前景（浅色任务栏 + 透明底）。</summary>
    public static bool UseDarkInk(bool transparent) => transparent && IsLightTaskbar();

    public static void RepositionAll()
    {
        if (Entries.Count == 0) return;
        IntPtr tray = FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero || !GetWindowRect(tray, out RECT trayRect)) return;
        IntPtr notify = FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
        RECT notifyRect = default;
        bool hasNotify = notify != IntPtr.Zero && GetWindowRect(notify, out notifyRect) && notifyRect.Right > notifyRect.Left && notifyRect.Bottom > notifyRect.Top;

        int trayW = trayRect.Right - trayRect.Left, trayH = trayRect.Bottom - trayRect.Top;
        bool horizontal = trayW >= trayH;

        int used = 0; // 已占用像素（水平方向为从右往左的累计宽度，垂直方向为从下往上的累计高度）
        foreach (var entry in Entries.OrderBy(e => e.Order).ToList())
        {
            var w = entry.Window;
            if (!w.IsVisible) continue;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(w).Handle;
                if (hwnd == IntPtr.Zero || w.ActualWidth <= 0 || w.ActualHeight <= 0) continue;
                var dpi = VisualTreeHelper.GetDpi(w);
                int wpx = (int)Math.Ceiling(w.ActualWidth * dpi.DpiScaleX);
                int hpx = (int)Math.Ceiling(w.ActualHeight * dpi.DpiScaleY);
                int gap = (int)Math.Round(6 * dpi.DpiScaleX);
                int x, y;
                if (horizontal)
                {
                    int right = hasNotify ? notifyRect.Left - 4 : trayRect.Right - 8;
                    x = right - used - wpx;
                    y = trayRect.Top + Math.Max(0, (trayH - hpx) / 2);
                    if (x < trayRect.Left + 4) x = trayRect.Left + 4; // 空间不足时贴左，避免跑出屏幕
                    used += wpx + gap;
                }
                else
                {
                    int bottom = hasNotify ? notifyRect.Top - 4 : trayRect.Bottom - 8;
                    y = bottom - used - hpx;
                    x = trayRect.Left + Math.Max(0, (trayW - wpx) / 2);
                    if (y < trayRect.Top + 4) y = trayRect.Top + 4;
                    used += hpx + gap;
                }
                SetWindowPos(hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
            catch { }
        }
    }

    /// <summary>鼠标当前是否位于任务栏上半屏（决定右键菜单向上还是向下弹出）。</summary>
    public static bool ShouldOpenMenuUp(Window window)
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out RECT r)) return true;
            IntPtr monitor = MonitorFromWindow(hwnd, 2);
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
            {
                double centerY = (r.Top + r.Bottom) / 2.0;
                double top = info.rcWork.Top, height = info.rcWork.Bottom - info.rcWork.Top;
                return centerY > top + height * 0.45;
            }
            return (r.Top + r.Bottom) / 2.0 > SystemParameters.PrimaryScreenHeight * 0.5;
        }
        catch { return true; }
    }

    public static ContextMenu BuildContextMenu(IEnumerable<(string Text, string Glyph, bool Danger, Action OnClick)> items)
    {
        var menu = new ContextMenu
        {
            Style = Application.Current?.TryFindResource("CapsuleContextMenu") as Style,
            StaysOpen = false,
        };
        var itemStyle = Application.Current?.TryFindResource("CapsuleMenuItem") as Style;
        var sepStyle = Application.Current?.TryFindResource("CapsuleMenuSeparator") as Style;
        bool first = true;
        foreach (var it in items)
        {
            if (it.Text == "-")
            {
                menu.Items.Add(new Separator { Style = sepStyle });
                first = true;
                continue;
            }
            if (!first && it.Danger)
            {
                // 危险项前留一条视觉分隔
                if (!(menu.Items.Cast<object>().LastOrDefault() is Separator)) menu.Items.Add(new Separator { Style = sepStyle });
            }
            first = false;
            var header = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            header.Children.Add(new TextBlock
            {
                Text = it.Glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 13.5,
                Width = 22,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = it.Danger ? new SolidColorBrush(Color.FromRgb(0xC9, 0x3B, 0x48)) : new SolidColorBrush(Color.FromRgb(0x4E, 0x5D, 0x7A)),
            });
            header.Children.Add(new TextBlock
            {
                Text = it.Text, VerticalAlignment = VerticalAlignment.Center,
                Foreground = it.Danger ? new SolidColorBrush(Color.FromRgb(0xC9, 0x3B, 0x48)) : new SolidColorBrush(Color.FromRgb(0x24, 0x32, 0x52)),
            });
            var mi = new MenuItem { Header = header, Style = itemStyle };
            var act = it.OnClick;
            mi.Click += (_, _) => { try { act(); } catch { } };
            menu.Items.Add(mi);
        }
        return menu;
    }

    // ==================== Win32 ====================

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
}
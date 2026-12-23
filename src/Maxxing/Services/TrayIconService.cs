using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Maxxing.Services;

/// <summary>
/// 系统托盘图标：主窗口点 X 隐藏后，靠它重新打开或真正退出。
/// 右键菜单用 WPF 自绘的 <see cref="TrayMenuWindow"/>，外观与主界面统一。
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ContextMenuStrip _menuRequestProxy;
    private readonly TrayMenuWindow _menu;
    private readonly Drawing.Icon _iconImage;
    private readonly bool _ownsIcon;
    private long _lastMenuRequestTick;

    public event Action? OpenRequested;
    public event Action? TodoRequested;
    public event Action? ExitRequested;
    public event Action? CheckUpdateRequested;
    public event Action? SettingsRequested;
    public event Action? ToggleBatteryRequested;

    public TrayIconService(string tooltip)
    {
        var loaded = LoadAppIcon();
        _ownsIcon = loaded != null;
        _iconImage = loaded ?? Drawing.SystemIcons.Application;

        _menu = new TrayMenuWindow();
        _menu.OpenRequested += () => OpenRequested?.Invoke();
        _menu.TodoRequested += () => TodoRequested?.Invoke();
        _menu.CheckUpdateRequested += () => CheckUpdateRequested?.Invoke();
        _menu.SettingsRequested += () => SettingsRequested?.Invoke();
        _menu.ToggleBatteryRequested += () => ToggleBatteryRequested?.Invoke();
        _menu.ExitRequested += () => ExitRequested?.Invoke();

        // Win11 托盘图标右键时系统发来的是「请求上下文菜单」消息，WinForms 只有挂了 ContextMenuStrip 才会处理它；
        // 这里挂一个空菜单，在 Opening 里取消掉原生菜单，换成自绘的 WPF 菜单。
        _menuRequestProxy = new Forms.ContextMenuStrip();
        _menuRequestProxy.Opening += (_, e) =>
        {
            e.Cancel = true;
            RequestTrayMenu();
        };

        _icon = new Forms.NotifyIcon
        {
            Text = tooltip.Length > 60 ? tooltip[..60] : tooltip,
            Icon = _iconImage,
            ContextMenuStrip = _menuRequestProxy,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) OpenRequested?.Invoke();
        };
        _icon.MouseUp += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Right) RequestTrayMenu();
        };
    }

    /// <summary>同一次右键可能同时触发 MouseUp 和上下文菜单请求，短时间内的重复请求只响应一次。</summary>
    private void RequestTrayMenu()
    {
        long now = Environment.TickCount64;
        if (now - _lastMenuRequestTick < 250) return;
        _lastMenuRequestTick = now;
        ShowMenuAt(Forms.Cursor.Position);
    }

    private static Drawing.Icon? LoadAppIcon()
    {
        try
        {
            var res = System.Windows.Application.GetResourceStream(new Uri(
#if DEV_EDITION
                "pack://application:,,,/Assets/app_dev.ico"
#else
                "pack://application:,,,/Assets/app.ico"
#endif
            ));
            if (res?.Stream != null)
            {
                using var s = res.Stream;
                return new Drawing.Icon(s);
            }
        }
        catch { }
        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe)) return Drawing.Icon.ExtractAssociatedIcon(exe);
        }
        catch { }
        return null;
    }

    public void ShowBalloon(string title, string text)
    {
        try { _icon.ShowBalloonTip(2600, title, text, Forms.ToolTipIcon.None); } catch { }
    }

    /// <summary>托盘菜单里的电量监控开关文案随状态切换。</summary>
    public void UpdateBatteryPauseLabel(bool paused)
    {
        try { _menu.UpdateBatteryPause(paused); } catch { }
    }

    private void ShowMenuAt(Drawing.Point screenPx)
    {
        try
        {
            if (_menu.IsVisible) { _menu.HideMenu(); return; }
            _menu.ShowAt(screenPx.X, screenPx.Y);
        }
        catch { }
    }

    internal TrayMenuWindow MenuForTest => _menu;

    internal void ShowMenuAt(int screenPxX, int screenPxY) => _menu.ShowAt(screenPxX, screenPxY);

    internal void HideMenu() => _menu.HideMenu();

    public void Dispose()
    {
        try { _icon.Visible = false; } catch { }
        try { _icon.Dispose(); } catch { }
        try { _menuRequestProxy.Dispose(); } catch { }
        try { _menu.ForceClose(); } catch { }
        if (_ownsIcon)
        {
            try { _iconImage.Dispose(); } catch { }
        }
    }
}
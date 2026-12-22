using System.Windows;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Maxxing.Services;

/// <summary>
/// 系统托盘图标：主窗口点 X 隐藏后，靠它重新打开或真正退出。
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Drawing.Icon _iconImage;
    private readonly bool _ownsIcon;
    private readonly Forms.ToolStripMenuItem _pauseBattery;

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

        _menu = new Forms.ContextMenuStrip { ShowImageMargin = false };
        var open = new Forms.ToolStripMenuItem("打开 Maxxing")
        {
            Font = new Drawing.Font(_menu.Font, Drawing.FontStyle.Bold),
        };
        open.Click += (_, _) => OpenRequested?.Invoke();
        var todo = new Forms.ToolStripMenuItem("待办记事");
        todo.Click += (_, _) => TodoRequested?.Invoke();
        var checkUpdate = new Forms.ToolStripMenuItem("检查更新");
        checkUpdate.Click += (_, _) => CheckUpdateRequested?.Invoke();
        var settings = new Forms.ToolStripMenuItem("打开设置");
        settings.Click += (_, _) => SettingsRequested?.Invoke();
        _pauseBattery = new Forms.ToolStripMenuItem("暂停电量监控");
        _pauseBattery.Click += (_, _) => ToggleBatteryRequested?.Invoke();
        var exit = new Forms.ToolStripMenuItem("退出 Maxxing");
        exit.Click += (_, _) => ExitRequested?.Invoke();
        _menu.Items.Add(open);
        _menu.Items.Add(todo);
        _menu.Items.Add(checkUpdate);
        _menu.Items.Add(settings);
        _menu.Items.Add(_pauseBattery);
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(exit);

        _icon = new Forms.NotifyIcon
        {
            Text = tooltip.Length > 60 ? tooltip[..60] : tooltip,
            Icon = _iconImage,
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) OpenRequested?.Invoke();
        };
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
        try { _pauseBattery.Text = paused ? "继续电量监控" : "暂停电量监控"; } catch { }
    }

    public void Dispose()
    {
        try { _icon.Visible = false; } catch { }
        try { _icon.Dispose(); } catch { }
        try { _menu.Dispose(); } catch { }
        if (_ownsIcon)
        {
            try { _iconImage.Dispose(); } catch { }
        }
    }
}
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Maxxing.Services;

/// <summary>
/// 托盘右键菜单：WPF 自绘弹层。圆角、四周留白、悬停胶囊渐显、线性图标，字体与字号跟主界面同一套观感。
/// 右键托盘图标时贴着光标弹出，点到别处 / Esc / 选中某一项后收起。
/// </summary>
internal sealed class TrayMenuWindow : Window
{
    private const double ShadowMargin = 18;
    private const double MenuWidth = 232;
    private const double MenuPadding = 8;
    private const double ItemHeight = 40;
    private const double ItemGap = 2;
    private const double SeparatorBlock = 11;

    private static readonly SolidColorBrush BrushText = Frozen(0x17, 0x21, 0x3A);
    private static readonly SolidColorBrush BrushTextDanger = Frozen(0xC9, 0x3B, 0x48);
    private static readonly SolidColorBrush BrushIconNormal = Frozen(0x66, 0x75, 0x8C);
    private static readonly SolidColorBrush BrushIconBrand = Frozen(0x2F, 0x6B, 0xFF);
    private static readonly SolidColorBrush BrushPillHover = Frozen(0xE8, 0xF1, 0xFF);
    private static readonly SolidColorBrush BrushPillDanger = Frozen(0xFD, 0xEC, 0xEE);

    private static readonly FontFamily UiFont = new("Noto Sans SC, Microsoft YaHei UI, Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private sealed class Entry
    {
        public required string Key { get; init; }
        public required Border HoverLayer { get; init; }
        public required TextBlock Glyph { get; init; }
        public required TextBlock Label { get; init; }
        public bool IsTitle { get; init; }
        public bool IsDanger { get; init; }
    }

    private readonly List<Entry> _entries = new();
    private int _keyboardIndex = -1;
    private bool _allowClose;

    public event Action? OpenRequested;
    public event Action? TodoRequested;
    public event Action? CheckUpdateRequested;
    public event Action? SettingsRequested;
    public event Action? ToggleBatteryRequested;
    public event Action? ExitRequested;

    public TrayMenuWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        SizeToContent = SizeToContent.Manual;
        WindowStartupLocation = WindowStartupLocation.Manual;
        FontFamily = UiFont;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        ShowActivated = true;

        var stack = new StackPanel { Margin = new Thickness(MenuPadding) };
        AddEntry(stack, "open", "打开 Maxxing", "\uE80F", title: true, danger: false, () => OpenRequested?.Invoke());
        AddEntry(stack, "todo", "待办记事", "\uE70F", title: false, danger: false, () => TodoRequested?.Invoke());
        AddEntry(stack, "update", "检查更新", "\uE72C", title: false, danger: false, () => CheckUpdateRequested?.Invoke());
        AddEntry(stack, "settings", "打开设置", "\uE713", title: false, danger: false, () => SettingsRequested?.Invoke());
        AddEntry(stack, "battery", "暂停电量监控", "\uE769", title: false, danger: false, () => ToggleBatteryRequested?.Invoke());
        stack.Children.Add(BuildSeparator());
        AddEntry(stack, "exit", "退出 Maxxing", "\uE7E8", title: false, danger: true, () => ExitRequested?.Invoke());

        var shell = new Border
        {
            Width = MenuWidth,
            CornerRadius = new CornerRadius(14),
            Background = new LinearGradientBrush(
                Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xF5, 0xF8, 0xFF), 90),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD3, 0xDC, 0xEC)),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect
            {
                BlurRadius = 26,
                ShadowDepth = 6,
                Direction = 270,
                Opacity = 0.22,
                Color = Color.FromRgb(0x12, 0x25, 0x48),
            },
            Child = stack,
        };

        double contentHeight = MenuPadding * 2 + _entries.Count * (ItemHeight + ItemGap) + SeparatorBlock;
        Width = MenuWidth + ShadowMargin * 2;
        Height = contentHeight + 2 + ShadowMargin * 2;
        Content = new Grid { Margin = new Thickness(ShadowMargin), Children = { shell } };

        Deactivated += (_, _) => HideMenu();
        PreviewKeyDown += OnPreviewKeyDown;
        Closing += (_, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            HideMenu();
        };
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private void AddEntry(StackPanel stack, string key, string text, string glyph, bool title, bool danger, Action clicked)
    {
        var hoverLayer = new Border
        {
            CornerRadius = new CornerRadius(9),
            Background = danger ? BrushPillDanger : BrushPillHover,
            Opacity = 0,
        };

        var icon = new TextBlock
        {
            Text = glyph,
            FontFamily = IconFont,
            FontSize = 15,
            Width = 22,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = title ? BrushIconBrand : BrushIconNormal,
        };

        var label = new TextBlock
        {
            Text = text,
            FontSize = 14,
            FontWeight = title ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            Foreground = BrushText,
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(icon);
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);

        var body = new Grid { Margin = new Thickness(12, 0, 12, 0) };
        body.Children.Add(grid);

        var host = new Border
        {
            Height = ItemHeight,
            Margin = new Thickness(0, 0, 0, ItemGap),
            CornerRadius = new CornerRadius(9),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Child = new Grid { Children = { hoverLayer, body } },
        };

        var entry = new Entry
        {
            Key = key,
            HoverLayer = hoverLayer,
            Glyph = icon,
            Label = label,
            IsTitle = title,
            IsDanger = danger,
        };

        host.MouseEnter += (_, _) => SetHot(entry, true, animate: true);
        host.MouseLeave += (_, _) => SetHot(entry, false, animate: true);
        host.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            InvokeEntry(clicked);
        };

        _entries.Add(entry);
        stack.Children.Add(host);
    }

    private static Border BuildSeparator() => new()
    {
        Height = 1,
        Margin = new Thickness(10, 5, 10, 5),
        Background = new SolidColorBrush(Color.FromRgb(0xE3, 0xE9, 0xF3)),
    };

    /// <summary>切换某项的选中外观：胶囊底色渐显 + 图标/文字变色。</summary>
    private void SetHot(Entry entry, bool hot, bool animate)
    {
        double target = hot ? 1 : 0;
        if (animate && IsVisible)
        {
            var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(hot ? 90 : 140))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            entry.HoverLayer.BeginAnimation(OpacityProperty, anim);
        }
        else
        {
            entry.HoverLayer.BeginAnimation(OpacityProperty, null);
            entry.HoverLayer.Opacity = target;
        }

        entry.Glyph.Foreground = entry.IsDanger && hot
            ? BrushTextDanger
            : ((entry.IsTitle || hot) ? BrushIconBrand : BrushIconNormal);
        entry.Label.Foreground = entry.IsDanger && hot ? BrushTextDanger : BrushText;

        if (hot) _keyboardIndex = _entries.IndexOf(entry);
    }

    private void InvokeEntry(Action clicked)
    {
        HideMenu();
        Dispatcher.BeginInvoke(clicked, DispatcherPriority.Normal);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            HideMenu();
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            MoveHot(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            MoveHot(-1);
            e.Handled = true;
        }
        else if (e.Key is Key.Enter or Key.Space)
        {
            if (_keyboardIndex >= 0 && _keyboardIndex < _entries.Count)
            {
                var idx = _keyboardIndex;
                HideMenu();
                Dispatcher.BeginInvoke(new Action(() => RaiseByIndex(idx)), DispatcherPriority.Normal);
            }
            e.Handled = true;
        }
    }

    private void RaiseByIndex(int index)
    {
        var key = _entries[index].Key;
        switch (key)
        {
            case "open": OpenRequested?.Invoke(); break;
            case "todo": TodoRequested?.Invoke(); break;
            case "update": CheckUpdateRequested?.Invoke(); break;
            case "settings": SettingsRequested?.Invoke(); break;
            case "battery": ToggleBatteryRequested?.Invoke(); break;
            case "exit": ExitRequested?.Invoke(); break;
        }
    }

    private void MoveHot(int delta)
    {
        int n = _entries.Count;
        int next = _keyboardIndex < 0
            ? (delta > 0 ? 0 : n - 1)
            : (_keyboardIndex + delta + n) % n;
        for (int i = 0; i < n; i++) SetHot(_entries[i], i == next, animate: true);
        _keyboardIndex = next;
    }

    /// <summary>托盘菜单里的电量监控开关文案与图标随暂停状态切换。</summary>
    public void UpdateBatteryPause(bool paused)
    {
        var entry = _entries.FirstOrDefault(e => e.Key == "battery");
        if (entry == null) return;
        entry.Label.Text = paused ? "继续电量监控" : "暂停电量监控";
        entry.Glyph.Text = paused ? "\uE768" : "\uE769";
    }

    /// <summary>在屏幕坐标（物理像素）处弹出：菜单左上角贴着光标，贴近屏幕边缘时往左/往上翻。</summary>
    public void ShowAt(int screenPxX, int screenPxY)
    {
        _keyboardIndex = -1;
        foreach (var entry in _entries) SetHot(entry, false, animate: false);

        double scale = 1.0;
        try
        {
            using var g = Drawing.Graphics.FromHwnd(IntPtr.Zero);
            if (g.DpiX > 0) scale = 96.0 / g.DpiX;
        }
        catch { }

        double x = screenPxX * scale;
        double y = screenPxY * scale;
        double menuHeight = Height - ShadowMargin * 2;
        var work = SystemParameters.WorkArea;

        double menuLeft = Math.Min(x, Math.Max(work.Left, work.Right - MenuWidth));
        double menuTop = y;
        if (menuTop + menuHeight > work.Bottom) menuTop = y - menuHeight;
        menuTop = Math.Max(work.Top, Math.Min(menuTop, work.Bottom - menuHeight));

        Left = menuLeft - ShadowMargin;
        Top = menuTop - ShadowMargin;

        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        });
        Show();
        Activate();
    }

    public void HideMenu()
    {
        if (!IsVisible) return;
        foreach (var entry in _entries) SetHot(entry, false, animate: false);
        _keyboardIndex = -1;
        Hide();
    }

    /// <summary>测试用：不移动鼠标，直接把某一项置为悬停外观。</summary>
    internal void PreviewHover(int index)
    {
        if (index < 0 || index >= _entries.Count) return;
        _keyboardIndex = index;
        SetHot(_entries[index], true, animate: false);
    }

    /// <summary>测试用：真正关闭窗口（正常关闭会被拦下来改成隐藏）。</summary>
    internal void ForceClose()
    {
        _allowClose = true;
        try { Close(); } catch { }
    }

    /// <summary>入口文案，测试与排查时用。</summary>
    internal string DumpLayout()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"window={Left:0.#},{Top:0.#} size={ActualWidth:0.#}x{ActualHeight:0.#} dpi={VisualTreeHelper.GetDpi(this).PixelsPerInchX:0.#}");
        foreach (var e in _entries)
            sb.AppendLine($"{e.Key}: '{e.Label.Text}' glyph='{e.Glyph.Text}'");
        return sb.ToString();
    }
}
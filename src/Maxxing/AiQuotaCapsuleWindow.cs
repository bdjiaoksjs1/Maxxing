using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Maxxing.Models;
using Maxxing.Services;

namespace Maxxing;

/// <summary>
/// 任务栏 AI 额度胶囊：把 WorkBuddy / DeepSeek / 豆包 / Codex / Gemini 的实时额度压缩成一排小标记，
/// 贴在任务栏通知区域左侧、电量胶囊的左边。左键打开「AI 额度」页，右键弹出刷新 / 隐藏菜单。
/// </summary>
public sealed class AiQuotaCapsuleWindow : Window
{
    public event Action? OpenRequested;
    public event Action? RefreshRequested;
    public event Action? HideRequested;
    public event Action? ExitRequested;
    public event Action? BackgroundToggleRequested;

    private readonly StackPanel _panel = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _shell;
    private readonly SolidColorBrush _opaqueFill = new(Color.FromArgb(232, 26, 31, 46));
    private readonly SolidColorBrush _opaqueStroke = new(Color.FromArgb(66, 255, 255, 255));
    private readonly DispatcherTimer _positionTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private ContextMenu? _menu;
    private bool _transparent;
    private List<ProviderQuota> _quotas = new();

    public AiQuotaCapsuleWindow(bool transparent = true)
    {
        _transparent = transparent;
        Title = "Maxxing AI 额度胶囊";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Focusable = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -10000;
        Top = -10000;

        _shell = new Border
        {
            CornerRadius = UiTokens.RadiusLg,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(11, 6, 13, 6),
            Cursor = Cursors.Hand,
            Child = _panel,
        };
        ApplySurface();
        _shell.MouseLeftButtonUp += (_, _) => OpenRequested?.Invoke();
        _shell.MouseRightButtonUp += (_, e) => { ShowMenu(); e.Handled = true; };
        _shell.ToolTip = new ToolTip
        {
            Style = Application.Current?.TryFindResource("CapsuleToolTip") as Style,
            Content = "AI 额度",
        };
        ToolTipService.SetInitialShowDelay(_shell, 350);
        ToolTipService.SetShowDuration(_shell, 20000);
        Content = _shell;

        SourceInitialized += (_, _) =>
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
                ex |= WS_EX_TOOLWINDOW;
                SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
            }
            catch { }
        };
        Loaded += (_, _) =>
        {
            TaskbarCapsuleHost.Register(this, 1);
            TaskbarCapsuleHost.RepositionAll();
            _positionTimer.Start();
        };
        SizeChanged += (_, _) => TaskbarCapsuleHost.RepositionAll();
        Closed += (_, _) =>
        {
            _positionTimer.Stop();
            TaskbarCapsuleHost.Unregister(this);
            TaskbarCapsuleHost.RepositionAll();
        };
        _positionTimer.Tick += (_, _) => { if (IsVisible) TaskbarCapsuleHost.RepositionAll(); };
    }

    private ContextMenu BuildMenu()
    {
        var menu = TaskbarCapsuleHost.BuildContextMenu(new (string, string, bool, Action)[]
        {
            ("打开 AI 额度", "\uE80F", false, () => OpenRequested?.Invoke()),
            ("立即刷新额度", "\uE72C", false, () => RefreshRequested?.Invoke()),
            (_transparent ? "切换为原色底色" : "切换为透明底色", "\uE790", false, () => BackgroundToggleRequested?.Invoke()),
            ("隐藏任务栏胶囊", "\uE7B3", false, () => HideRequested?.Invoke()),
            ("-", "", false, () => { }),
            ("退出 Maxxing", "\uE7E8", true, () => ExitRequested?.Invoke()),
        });
        menu.PlacementTarget = _shell;
        return menu;
    }

    private void ShowMenu()
    {
        try
        {
            Activate();
            _menu = BuildMenu();
            _menu.PlacementTarget = _shell;
            _menu.Placement = TaskbarCapsuleHost.ShouldOpenMenuUp(this) ? PlacementMode.Top : PlacementMode.Bottom;
            _menu.HorizontalOffset = 0;
            _menu.VerticalOffset = -4;
            _menu.IsOpen = true;
        }
        catch { }
    }

    private void ApplySurface()
    {
        _shell.Background = _transparent ? Brushes.Transparent : _opaqueFill;
        _shell.BorderBrush = _transparent ? Brushes.Transparent : _opaqueStroke;
        // 同外设胶囊：透明底不再对整棵子树施加 DropShadowEffect，避免内容被预栅格化后发虚。
        _shell.Effect = null;
    }

    public void SetTransparentBackground(bool transparent)
    {
        if (_transparent == transparent) return;
        _transparent = transparent;
        ApplySurface();
        UpdateQuotas(_quotas);
    }

    public void UpdateQuotas(List<ProviderQuota> quotas)
    {
        _quotas = quotas ?? new List<ProviderQuota>();
        var liveAll = _quotas.Where(q => q.IsLive).ToList();
        var live = liveAll.Take(5).ToList();
        if (live.Count == 0)
        {
            if (IsVisible) Hide();
            return;
        }
        _panel.Children.Clear();
        bool darkInk = TaskbarCapsuleHost.UseDarkInk(_transparent);
        for (int i = 0; i < live.Count; i++)
        {
            var q = live[i];
            var chip = new StackPanel
            {
                Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(i == 0 ? 0 : 11, 0, 0, 0),
            };
            var logo = ProviderLogos.Create(q.Id, 18);
            logo.VerticalAlignment = VerticalAlignment.Center;
            logo.Margin = new Thickness(0, 0, 6, 0);
            chip.Children.Add(logo);
            bool low = q.Percent.HasValue && q.Percent.Value <= 20;
            var headline = new TextBlock
            {
                Text = q.Headline, FontSize = 13.5, FontWeight = FontWeights.SemiBold,
                Foreground = q.IsStaleCache
                    ? new SolidColorBrush(darkInk ? Color.FromRgb(71, 85, 105) : Color.FromRgb(168, 180, 202))
                    : low ? new SolidColorBrush(darkInk ? Color.FromRgb(180, 83, 9) : Color.FromRgb(255, 180, 84))
                    : new SolidColorBrush(darkInk ? Color.FromRgb(15, 23, 42) : Colors.White),
                VerticalAlignment = VerticalAlignment.Center,
            };
            TextOptions.SetTextFormattingMode(headline, TextFormattingMode.Display);
            chip.Children.Add(headline);
            if (q.IsStaleCache || !q.NetworkLive)
            {
                var tag = new TextBlock
                {
                    Text = q.IsStaleCache ? " 缓存" : " 本机", FontSize = 10.5,
                    Foreground = new SolidColorBrush(darkInk ? Color.FromRgb(71, 85, 105) : Color.FromRgb(150, 162, 184)),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                TextOptions.SetTextFormattingMode(tag, TextFormattingMode.Display);
                chip.Children.Add(tag);
            }
            _panel.Children.Add(chip);
        }
        if (liveAll.Count > live.Count)
        {
            var more = new TextBlock
            {
                Text = $"+{liveAll.Count - live.Count}", FontSize = 12.5, FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(darkInk ? Color.FromRgb(51, 65, 85) : Color.FromRgb(180, 192, 214)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0), ToolTip = "其余平台见悬停列表或打开 AI 额度页",
            };
            TextOptions.SetTextFormattingMode(more, TextFormattingMode.Display);
            _panel.Children.Add(more);
        }
        UpdateTooltip();
        if (!IsVisible) Show();
        Dispatcher.BeginInvoke(new Action(TaskbarCapsuleHost.RepositionAll), DispatcherPriority.Loaded);
    }

    private void UpdateTooltip()
    {
        var sp = new StackPanel();
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new TextBlock { Text = "AI 额度", FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(0x17, 0x21, 0x3A)) });
        var shown = AiQuotaService.VisibleInTooltip(_quotas);
        if (shown.Any(q => q.UpdatedAt.HasValue))
        {
            var latest = shown.Where(q => q.UpdatedAt.HasValue).Max(q => q.UpdatedAt!.Value);
            head.Children.Add(new TextBlock
            {
                Text = $"  {latest:HH:mm} 读取", FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x97, 0xB0)), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(4, 0, 0, 1),
            });
        }
        sp.Children.Add(head);
        foreach (var q in shown)
        {
            var row = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            var accent = BrandGlyph.Hex(q.AccentHex);
            line.Children.Add(new TextBlock
            {
                Text = q.Name, FontSize = 13, FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(q.IsLive ? Color.FromRgb(0x22, 0x30, 0x50) : Color.FromRgb(0x7F, 0x8C, 0xA6)),
                VerticalAlignment = VerticalAlignment.Center,
            });
            line.Children.Add(new TextBlock
            {
                Text = q.IsLive
                    ? $"  {q.Headline}" + (q.IsStaleCache ? "  · 上次缓存" : (q.NetworkLive ? "" : "  · 本机数据"))
                    : $"  {q.StatusText}", FontSize = 13, FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(q.IsLive ? accent : Color.FromRgb(0x9A, 0xA6, 0xBC)),
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (q.Plan.Length > 0)
            {
                line.Children.Add(new TextBlock
                {
                    Text = "  " + q.Plan, FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x97, 0xB0)),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            row.Children.Add(line);
            foreach (var w in q.Windows.Take(3))
                row.Children.Add(new TextBlock
                {
                    Text = $"{w.Label}  {w.ValueText}" + (w.MetaText.Length > 0 ? $" · {w.MetaText}" : ""),
                    FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(0x5E, 0x6D, 0x8A)), Margin = new Thickness(0, 2, 0, 0),
                });
            if (!q.IsLive && q.Hint.Length > 0)
                row.Children.Add(new TextBlock
                {
                    Text = q.Hint, FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x97, 0xB0)),
                    Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 300,
                });
            sp.Children.Add(row);
        }
        sp.Children.Add(new TextBlock
        {
            Text = "左键打开 · 右键更多", FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x97, 0xB0)), Margin = new Thickness(0, 9, 0, 0),
        });
        if (_shell.ToolTip is ToolTip tip) tip.Content = sp;
        else _shell.ToolTip = sp;
    }

    // ==================== Win32 ====================

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
}

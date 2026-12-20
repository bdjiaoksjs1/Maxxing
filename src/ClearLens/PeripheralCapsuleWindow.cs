using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using ClearLens.Models;

namespace ClearLens;

/// <summary>
/// 迈新原生任务栏电量胶囊（纯 WPF 独立实现）。
/// 悬浮在任务栏通知区域左侧，显示品牌图标、设备类型与真实电量；左键打开「外设电量」页，右键弹出菜单。
/// </summary>
public sealed class PeripheralCapsuleWindow : Window
{
    public event Action? Clicked;
    public event Action? RefreshRequested;
    public event Action? HideRequested;
    public event Action? ExitRequested;
    public event Action? BackgroundToggleRequested;

    private readonly StackPanel _panel = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _shell;
    private readonly SolidColorBrush _opaqueFill = new(Color.FromArgb(232, 26, 31, 46));
    private readonly SolidColorBrush _opaqueStroke = new(Color.FromArgb(66, 255, 255, 255));
    private readonly DropShadowEffect _transparentShadow = new()
    {
        Color = Colors.Black, BlurRadius = 4, ShadowDepth = 0, Opacity = 0.72, RenderingBias = RenderingBias.Quality,
    };
    private readonly DispatcherTimer _positionTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private ContextMenu? _menu;
    private bool _transparent;
    private int _lowThreshold = 20;
    private IReadOnlyList<PeripheralDevice> _devices = Array.Empty<PeripheralDevice>();

    public PeripheralCapsuleWindow(bool transparent = true)
    {
        _transparent = transparent;
        Title = "Maxxing 外设电量胶囊";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Focusable = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -10000;
        Top = -10000;

        _shell = new Border
        {
            CornerRadius = new CornerRadius(18),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(13, 6, 13, 6),
            Cursor = Cursors.Hand,
            Child = _panel,
        };
        ApplySurface();
        _shell.MouseLeftButtonUp += (_, _) => Clicked?.Invoke();
        _shell.MouseRightButtonUp += (_, e) => { ShowMenu(); e.Handled = true; };
        _shell.ToolTip = new ToolTip
        {
            Style = Application.Current?.TryFindResource("CapsuleToolTip") as Style,
            Content = "点击打开 Maxxing · 外设电量",
        };
        ToolTipService.SetInitialShowDelay(_shell, 350);
        ToolTipService.SetShowDuration(_shell, 15000);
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
            TaskbarCapsuleHost.Register(this, 0);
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
            ("打开外设电量", "\uE80F", false, () => Clicked?.Invoke()),
            ("立即刷新电量", "\uE72C", false, () => RefreshRequested?.Invoke()),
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
        _shell.Effect = _transparent ? _transparentShadow : null;
    }

    public void SetTransparentBackground(bool transparent)
    {
        if (_transparent == transparent) return;
        _transparent = transparent;
        ApplySurface();
    }

    public void UpdateDevices(IReadOnlyList<PeripheralDevice> devices, int lowThreshold)
    {
        _lowThreshold = lowThreshold;
        _devices = devices;
        _panel.Children.Clear();
        // 胶囊不再只显示“有实时百分比”的设备：已连接但休眠、有线无电池或协议未适配的设备也要露面，
        // 百分比位置如实显示 “—”，避免用户插上新设备后胶囊像什么都没发生。
        var visible = devices
            .Where(d => d.Connected || d.Percent.HasValue)
            .OrderByDescending(d => d.Connected && d.Percent.HasValue)
            .ThenByDescending(d => d.Connected)
            .ToList(); // 不再只截前 4 台：接了多少台外设就显示多少台，避免第 5 台以后被悄悄藏掉
        if (visible.Count == 0)
        {
            _panel.Children.Add(new TextBlock { Text = "外设电量", FontSize = 12.5, Foreground = Brushes.White });
            UpdateTooltip(visible);
            Dispatcher.BeginInvoke(new Action(TaskbarCapsuleHost.RepositionAll), DispatcherPriority.Loaded);
            return;
        }

        // 品牌图标每个品牌只画一次：同品牌多台设备共用开头的一个图标；不同品牌各自一组，互不重复。
        // 没有官方 logo 的品牌不再画首字母方块，只保留设备类型图标（品牌信息在悬浮提示里）。
        var groups = PeripheralBrands.BuildGroups(visible);
        int shown = 0;
        foreach (var group in groups)
        {
            bool onlyBrand = groups.Count == 1;
            bool groupHasLogo = !string.IsNullOrEmpty(group.Logo);
            bool firstInGroup = true;
            foreach (var d in group.Devices)
            {
                bool logoHere = firstInGroup && groupHasLogo;
                if (logoHere)
                {
                    var brandIcon = BrandGlyph.Capsule(group.Logo, group.Mark, group.Color,
                        onlyBrand ? 17 : 14, group.LogoWidth, group.LogoHeight);
                    brandIcon.VerticalAlignment = VerticalAlignment.Center;
                    brandIcon.Margin = new Thickness(shown == 0 ? 2 : 9, 0, onlyBrand ? 7 : 5, 0);
                    _panel.Children.Add(brandIcon);
                }
                firstInGroup = false;

                var item = new StackPanel
                {
                    Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(logoHere ? 0 : (shown == 0 ? 2 : 9), 0, 2, 0),
                };
                var glyph = MainWindow.KindGlyph(d.Kind, Color.FromRgb(184, 196, 218));
                glyph.Width = 14;
                glyph.Height = 14;
                glyph.VerticalAlignment = VerticalAlignment.Center;
                glyph.ToolTip = d.KindLabel;
                item.Children.Add(glyph);
                bool low = _lowThreshold > 0 && d.Connected && !d.Charging && d.Percent is int p && p <= _lowThreshold;
                var pctColor = !d.Connected ? Color.FromRgb(140, 150, 170)
                    : d.Charging ? Color.FromRgb(110, 231, 183)
                    : low ? Color.FromRgb(255, 180, 84)
                    : d.Asleep || !d.Percent.HasValue ? Color.FromRgb(168, 180, 202)
                    : Colors.White;
                item.Children.Add(new TextBlock
                {
                    Text = d.PercentText, FontSize = 14, FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(pctColor), VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 0, 0)
                });
                _panel.Children.Add(item);
                shown++;
            }
        }
        UpdateTooltip(visible);
        Dispatcher.BeginInvoke(new Action(TaskbarCapsuleHost.RepositionAll), DispatcherPriority.Loaded);
    }

    private void UpdateTooltip(List<PeripheralDevice> devices)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = "外设电量", FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(0x17, 0x21, 0x3A)) });
        foreach (var d in devices)
        {
            string extra = d.Charging ? " · 充电中" : (d.Connected ? " · " + d.PercentCaption : " · 未连接");
            sp.Children.Add(new TextBlock
            {
                Text = $"{d.Title}  {d.PercentText} · {d.StatusLabel}{extra}", FontSize = 12.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0x4E, 0x5D, 0x7A)), Margin = new Thickness(0, 4, 0, 0),
            });
        }
        sp.Children.Add(new TextBlock
        {
            Text = "左键打开 · 右键更多", FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x97, 0xB0)), Margin = new Thickness(0, 7, 0, 0),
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
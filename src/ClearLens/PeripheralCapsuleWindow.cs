using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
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

    private readonly StackPanel _panel = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _shell;
    private readonly DispatcherTimer _positionTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly ContextMenu _menu;
    private int _lowThreshold = 20;
    private IReadOnlyList<PeripheralDevice> _devices = Array.Empty<PeripheralDevice>();

    public PeripheralCapsuleWindow()
    {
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

        var fill = new SolidColorBrush(Color.FromArgb(232, 26, 31, 46));
        var stroke = new SolidColorBrush(Color.FromArgb(66, 255, 255, 255));
        _shell = new Border
        {
            CornerRadius = new CornerRadius(18),
            Background = fill,
            BorderBrush = stroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(13, 6, 13, 6),
            Cursor = Cursors.Hand,
            Child = _panel,
        };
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

        _menu = TaskbarCapsuleHost.BuildContextMenu(new (string, string, bool, Action)[]
        {
            ("打开外设电量", "\uE80F", false, () => Clicked?.Invoke()),
            ("立即刷新电量", "\uE72C", false, () => RefreshRequested?.Invoke()),
            ("隐藏任务栏胶囊", "\uE7B3", false, () => HideRequested?.Invoke()),
            ("-", "", false, () => { }),
            ("退出 Maxxing", "\uE7E8", true, () => ExitRequested?.Invoke()),
        });
        _menu.PlacementTarget = _shell;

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

    private void ShowMenu()
    {
        try
        {
            Activate();
            _menu.PlacementTarget = _shell;
            _menu.Placement = TaskbarCapsuleHost.ShouldOpenMenuUp(this) ? PlacementMode.Top : PlacementMode.Bottom;
            _menu.HorizontalOffset = 0;
            _menu.VerticalOffset = -4;
            _menu.IsOpen = true;
        }
        catch { }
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
            .Take(4)
            .ToList();
        if (visible.Count == 0)
        {
            _panel.Children.Add(new TextBlock { Text = "外设电量", FontSize = 12.5, Foreground = Brushes.White });
            UpdateTooltip(visible);
            Dispatcher.BeginInvoke(new Action(TaskbarCapsuleHost.RepositionAll), DispatcherPriority.Loaded);
            return;
        }

        // 同一品牌只在开头画一次品牌图标，后面跟各自的设备类型与电量；跨品牌时每台设备前画各自的品牌图标。
        // 没有官方 logo 的品牌不再画首字母方块，只保留设备类型图标（品牌信息在悬浮提示里）。
        var groups = PeripheralBrands.BuildGroups(visible);
        var singleBrand = groups.Count == 1 ? groups[0] : null;
        int shown = 0;
        foreach (var d in visible)
        {
            if (shown == 0 && singleBrand != null && !string.IsNullOrEmpty(singleBrand.Logo))
            {
                var brandIcon = BrandGlyph.Capsule(singleBrand.Logo, singleBrand.Mark, singleBrand.Color, 17, singleBrand.LogoWidth, singleBrand.LogoHeight);
                brandIcon.VerticalAlignment = VerticalAlignment.Center;
                brandIcon.Margin = new Thickness(0, 0, 7, 0);
                _panel.Children.Add(brandIcon);
            }
            var item = new StackPanel
            {
                Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(shown == 0 ? 2 : 9, 0, 2, 0),
            };
            if (singleBrand == null)
            {
                var brand = PeripheralBrands.Match(d.Key, d.Name);
                if (brand != null && !string.IsNullOrEmpty(brand.Logo))
                {
                    var brandIcon = BrandGlyph.Capsule(brand.Logo, brand.Mark, brand.Color, 14, brand.LogoSize.Width, brand.LogoSize.Height);
                    brandIcon.VerticalAlignment = VerticalAlignment.Center;
                    brandIcon.Margin = new Thickness(0, 0, 5, 0);
                    item.Children.Add(brandIcon);
                }
            }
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
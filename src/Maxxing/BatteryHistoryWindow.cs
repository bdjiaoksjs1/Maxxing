using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Maxxing.Models;
using Maxxing.Services.Battery;

namespace Maxxing;

/// <summary>单台设备的电量历史窗口：24 小时 / 7 天 / 30 天曲线、统计、充电记录。</summary>
public sealed class BatteryHistoryWindow : Window
{
    private readonly PeripheralDevice _device;
    private readonly Action? _cleared;
    private int _alertOverride;
    private readonly Action<int>? _alertChanged;
    private readonly Button _alertBtn = new();
    private Popup? _alertPopup;
    private double _rangeHours = 24;
    private string _rangeLabel = "24 小时";

    private readonly TextBlock _statLine = new();
    private readonly Canvas _chart = new();
    private readonly TextBlock _chartEmpty = new();
    private readonly StackPanel _sessionPanel = new();
    private readonly StackPanel _metricsPanel = new();
    private readonly Border _chartHost;
    private readonly List<Button> _rangeButtons = new();

    private static readonly Color LineColor = Color.FromRgb(47, 107, 255);
    private static readonly Color ChargeColor = Color.FromRgb(14, 143, 99);

    public BatteryHistoryWindow(PeripheralDevice device, Action? cleared = null, int alertOverride = -2, Action<int>? alertChanged = null)
    {
        _device = device;
        _cleared = cleared;
        _alertOverride = alertOverride;
        _alertChanged = alertChanged;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        Width = 880;
        Height = 660;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");

        var root = new Border
        {
            Margin = new Thickness(16),
            CornerRadius = UiTokens.RadiusXl,
            Background = UiTokens.Rgb(246, 248, 253),
            BorderBrush = new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 0, Opacity = 0.28, Color = Color.FromRgb(10, 20, 40) },
        };
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // header
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // ranges
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // body
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // footer

        // ---------- 头部 ----------
        var head = new Grid { Margin = new Thickness(24, 18, 18, 10), Background = Brushes.Transparent };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var brand = PeripheralBrands.Match(device.Key, device.Name);
        var look = MainWindow.KindLookFor(device.Kind);
        var badge = new Border
        {
            Width = 46, Height = 46, CornerRadius = UiTokens.RadiusMd,
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(look.Tint)),
            Child = MainWindow.KindGlyph(device.Kind, (Color)ColorConverter.ConvertFromString(look.Ink)),
        };
        head.Children.Add(badge);
        var titles = new StackPanel { Margin = new Thickness(13, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = device.Title, FontSize = UiTokens.Title, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1B2438") });
        string sub = $"{device.KindLabel} · {device.StatusLabel}" + (device.SourceLine.Length > 0 ? " · " + device.SourceLine : "") + (brand != null && brand.Key != "other" ? " · " + brand.Name : "");
        titles.Children.Add(new TextBlock { Text = sub, FontSize = UiTokens.Caption, Foreground = Hex("#7F8CA6"), Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(titles, 1);
        head.Children.Add(titles);
        var close = new Button
        {
            Content = "\uE8BB", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = UiTokens.Caption, Width = 34, Height = 34,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Hex("#5F6E8C"), Cursor = Cursors.Hand,
            ToolTip = "关闭",
        };
        close.Click += (_, _) => Close();
        Grid.SetColumn(close, 2);
        head.Children.Add(close);
        Grid.SetRow(head, 0);
        grid.Children.Add(head);
        head.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) { try { DragMove(); } catch { } } };

        // ---------- 时间范围 ----------
        var rangeBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(26, 2, 24, 12) };
        AddRangeButton(rangeBar, "24 小时", 24);
        AddRangeButton(rangeBar, "3 天", 72);
        AddRangeButton(rangeBar, "7 天", 24 * 7);
        AddRangeButton(rangeBar, "30 天", 24 * 30);
        var hint = new TextBlock
        {
            Text = "浅绿色底为充电时段 · 虚线是按当前速度推算的剩余续航 · 暂停/休眠超过 12 小时断开不连线 · 悬停圆点看单点数值",
            FontSize = UiTokens.Caption, Foreground = Hex("#8A97AD"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 640,
        };
        rangeBar.Children.Add(hint);
        Grid.SetRow(rangeBar, 1);
        grid.Children.Add(rangeBar);

        // ---------- 主体 ----------
        var body = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(24, 0, 24, 0) };
        var bodyStack = new StackPanel();

        _chartHost = new Border
        {
            CornerRadius = UiTokens.RadiusLg, Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromArgb(22, 30, 50, 90)),
            BorderThickness = new Thickness(1), Padding = new Thickness(14, 12, 14, 8),
        };
        var chartGrid = new Grid { Height = 228 };
        _chart.ClipToBounds = true;
        chartGrid.Children.Add(_chart);
        _chartEmpty.FontSize = UiTokens.Caption; _chartEmpty.Foreground = Hex("#8A97AD");
        _chartEmpty.HorizontalAlignment = HorizontalAlignment.Center; _chartEmpty.VerticalAlignment = VerticalAlignment.Center;
        _chartEmpty.TextAlignment = TextAlignment.Center;
        chartGrid.Children.Add(_chartEmpty);
        _chartHost.Child = chartGrid;
        _chart.SizeChanged += (_, _) => RedrawChart();
        bodyStack.Children.Add(_chartHost);

        _statLine.FontSize = UiTokens.Caption; _statLine.Foreground = Hex("#4E5D7A"); _statLine.Margin = new Thickness(4, 10, 0, 0);
        _statLine.TextWrapping = TextWrapping.Wrap;
        bodyStack.Children.Add(_statLine);

        _metricsPanel.Orientation = Orientation.Horizontal;
        _metricsPanel.Margin = new Thickness(0, 12, 0, 0);
        bodyStack.Children.Add(_metricsPanel);

        // 充电记录
        var sessTitle = new TextBlock { Text = "充电记录", FontSize = UiTokens.Subtitle, FontWeight = FontWeights.SemiBold, Foreground = Hex("#1B2438"), Margin = new Thickness(2, 18, 0, 8) };
        bodyStack.Children.Add(sessTitle);
        _sessionPanel.Margin = new Thickness(0, 0, 0, 8);
        bodyStack.Children.Add(_sessionPanel);

        body.Content = bodyStack;
        Grid.SetRow(body, 2);
        grid.Children.Add(body);

        // ---------- 底部 ----------
        var foot = new Grid { Margin = new Thickness(24, 10, 24, 18) };
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var clear = new Button { Content = "清除这台设备的历史", Padding = new Thickness(14, 8, 14, 8), FontSize = UiTokens.Caption, Cursor = Cursors.Hand };
        StyleGhost(clear, "#C93B48", "#FDECEE");
        clear.Click += (_, _) =>
        {
            if (!Dialogs.AppDialog.Confirm(this, "清除历史", $"清除「{device.Title}」在本机记录的电量采样和充电记录？这一步不可撤销。", "清除", "取消", Dialogs.DialogTone.Warn)) return;
            BatteryStore.ClearDevice(device.Key);
            BatteryCharges.Clear(device.Key);
            BatteryAlerts.Reset(device.Key);
            _cleared?.Invoke();
            Close();
        };
        foot.Children.Add(clear);
        // 每设备低电提醒（按设备单独覆盖）：跟随全局 / 关闭 / 5–40%。
        StyleGhost(_alertBtn, "#1E52D6", "#E8F0FF");
        _alertBtn.Padding = new Thickness(12, 8, 12, 8);
        _alertBtn.FontSize = UiTokens.Caption;
        _alertBtn.Cursor = Cursors.Hand;
        _alertBtn.Margin = new Thickness(14, 0, 0, 0);
        _alertBtn.HorizontalAlignment = HorizontalAlignment.Left;
        _alertBtn.Click += (_, _) => OpenAlertPopup();
        UpdateAlertButtonText();
        Grid.SetColumn(_alertBtn, 1);
        foot.Children.Add(_alertBtn);
        var ok = new Button { Content = "关闭", Padding = new Thickness(22, 8, 22, 8), FontSize = UiTokens.Caption, Cursor = Cursors.Hand, Foreground = Brushes.White, Background = new SolidColorBrush(LineColor), BorderThickness = new Thickness(0) };
        StylePrimary(ok);
        ok.Click += (_, _) => Close();
        Grid.SetColumn(ok, 2);
        foot.Children.Add(ok);
        Grid.SetRow(foot, 3);
        grid.Children.Add(foot);

        root.Child = grid;
        Content = root;
        Render();
    }

    private static SolidColorBrush Hex(string hex) => UiTokens.Hex(hex);

    private void UpdateAlertButtonText()
    {
        _alertBtn.Content = _alertOverride == -2 ? "本设备低电提醒：跟随全局"
            : _alertOverride == -1 ? "本设备低电提醒：已关闭"
            : $"本设备低电提醒：低于 {_alertOverride}%";
    }

    private void OpenAlertPopup()
    {
        if (_alertPopup != null) { _alertPopup.IsOpen = false; return; }
        var panel = new StackPanel();
        var choices = new List<(int Val, string Text)> { (-2, "跟随全局设置"), (-1, "关闭本设备提醒") };
        for (int v = 5; v <= 40; v += 5) choices.Add((v, $"低于 {v}% 提醒"));
        foreach (var (val, text) in choices)
        {
            bool on = val == _alertOverride;
            var btn = new Button
            {
                Content = text, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(14, 8, 24, 8),
                FontSize = UiTokens.Body, Cursor = Cursors.Hand, BorderThickness = new Thickness(0),
                Background = on ? UiTokens.Rgb(232, 240, 255) : Brushes.Transparent,
                Foreground = on ? UiTokens.Rgb(30, 82, 214) : UiTokens.Rgb(51, 65, 94),
                FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal,
            };
            int picked = val;
            btn.Click += (_, _) =>
            {
                if (_alertPopup != null) _alertPopup.IsOpen = false;
                _alertOverride = picked;
                UpdateAlertButtonText();
                _alertChanged?.Invoke(picked);
            };
            panel.Children.Add(btn);
        }
        var popup = new Popup
        {
            PlacementTarget = _alertBtn, Placement = PlacementMode.Top, StaysOpen = false,
            AllowsTransparency = true, VerticalOffset = -6,
            Child = new Border
            {
                Background = Brushes.White, CornerRadius = UiTokens.RadiusMd, Padding = new Thickness(6),
                BorderBrush = new SolidColorBrush(Color.FromArgb(30, 30, 50, 90)), BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Opacity = 0.18, Color = Color.FromRgb(20, 30, 60) },
                Child = new ScrollViewer { MaxHeight = 350, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel },
            }
        };
        popup.Closed += (_, _) => { if (ReferenceEquals(_alertPopup, popup)) _alertPopup = null; };
        _alertPopup = popup;
        popup.IsOpen = true;
    }

    private void AddRangeButton(Panel host, string text, double hours)
    {
        var btn = new Button
        {
            Content = text, FontSize = UiTokens.Caption, FontWeight = FontWeights.SemiBold, Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand, Tag = hours,
        };
        btn.Click += (_, _) =>
        {
            _rangeHours = hours;
            _rangeLabel = text;
            Render();
        };
        _rangeButtons.Add(btn);
        host.Children.Add(btn);
    }

    private static void StylePrimary(Button b)
    {
        var tpl = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, UiTokens.RadiusMd);
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        tpl.VisualTree = border;
        b.Template = tpl;
    }

    private static void StyleGhost(Button b, string fg, string hoverBg)
    {
        b.Foreground = Hex(fg);
        b.Background = Brushes.Transparent;
        b.BorderThickness = new Thickness(0);
        var tpl = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border)) { Name = "bd" };
        border.SetValue(Border.CornerRadiusProperty, UiTokens.RadiusMd);
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        tpl.VisualTree = border;
        // hoverBg 之前只传进来没用上，悬停没有反馈；这里补上悬停底色
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, Hex(hoverBg)) { TargetName = "bd" });
        tpl.Triggers.Add(hover);
        b.Template = tpl;
    }
    private void StyleRangeButtons()
    {
        foreach (var b in _rangeButtons)
        {
            bool on = Math.Abs((double)b.Tag - _rangeHours) < 0.01;
            b.Background = on ? new SolidColorBrush(LineColor) : Brushes.White;
            b.Foreground = on ? Brushes.White : Hex("#4E5D7A");
            b.BorderBrush = on ? new SolidColorBrush(LineColor) : new SolidColorBrush(Color.FromArgb(34, 30, 50, 90));
            b.BorderThickness = new Thickness(1);
            StylePrimary(b);
        }
    }

    private void Render()
    {
        StyleRangeButtons();
        var since = DateTime.Now.AddHours(-_rangeHours);
        var samples = _device.History.Where(s => s.Time >= since).OrderBy(s => s.Time).ToList();
        RedrawChart();
        if (samples.Count == 0)
        {
            _statLine.Text = $"{_rangeLabel}内没有采样记录。Maxxing 运行时每 30 秒查一次设备；同一设备一般每 30 分钟记一条，充电状态变化或电量变化时会提前记。";
        }
        else if (samples.Count == 1)
        {
            _statLine.Text = $"{_rangeLabel}内只有 1 条记录：{samples[0].Percent}%（{samples[0].Time:MM-dd HH:mm}）。多查几次后就会有曲线。";
        }
        else
        {
            int min = samples.Min(s => s.Percent), max = samples.Max(s => s.Percent);
            double avg = samples.Average(s => s.Percent);
            int change = samples[^1].Percent - samples[0].Percent;
            string changeText = change > 0 ? $"+{change}%" : $"{change}%";
            _statLine.Text = $"最新 {samples[^1].Percent}% · 最高 {max}% · 最低 {min}% · 平均 {avg:0.#}% · 区间变化 {changeText} · 共 {samples.Count} 个采样点";
        }

        _metricsPanel.Children.Clear();
        AddMetric("掉电速率", _device.DrainText.Length > 0 ? _device.DrainText : (_device.Charging ? "正在充电" : "暂无足够数据"));
        if (_device.EstimateText.Length > 0) AddMetric("预计可用", _device.EstimateText);
// FullChargeRuntime：把每次完整放电折合成满电续航，给出最近一次与历史均值。
        try
        {
            long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var points = _device.History.Select(s => new BatteryPoint(_device.Key, new DateTimeOffset(s.Time).ToUnixTimeSeconds(), s.Percent, s.Charging)).ToList();
            var full = BatteryInsights.FullChargeRuntime(points, nowUnix);
            if (full.HasEstimate)
                AddMetric("满电续航", $"{BatteryInsights.FormatHours(full.MostRecentHours)}（最近）· {BatteryInsights.FormatHours(full.AverageHours)}（历史均值，{full.HistoricalSessions} 段）");
        }
        catch { }
        if (_device.HealthText.Length > 0) AddMetric("电池健康", _device.HealthText);
        AddMetric("计数", $"本机共保存 {_device.History.Count} 条采样（30 天内）");

        _sessionPanel.Children.Clear();
        if (_device.ChargeSessions.Count == 0)
        {
            _sessionPanel.Children.Add(new TextBlock { Text = "还没有充电记录。设备连着、醒着并从充电开始充到拔线，时间满 1 分钟后会记一条。", FontSize = UiTokens.Caption, Foreground = Hex("#8A97AD"), TextWrapping = TextWrapping.Wrap });
        }
        else
        {
            foreach (var s in _device.ChargeSessions)
            {
                var row = new Border
                {
                    CornerRadius = UiTokens.RadiusMd, Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromArgb(20, 30, 50, 90)),
                    BorderThickness = new Thickness(1), Padding = new Thickness(14, 9, 14, 9), Margin = new Thickness(0, 0, 0, 6),
                };
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.Children.Add(new TextBlock
                {
                    Text = $"{s.StartPercent}% → {s.EndPercent}% · {BatteryInsights.ChargeOutcomeLabel(s)} · {s.StartLocal:MM-dd HH:mm} 开始",
                    FontSize = UiTokens.Caption, Foreground = Hex("#33415E"), VerticalAlignment = VerticalAlignment.Center,
                });
                var dur = new TextBlock
                {
                    Text = s.DurationMinutes >= 60 ? $"{(s.DurationMinutes / 60)} 小时 {s.DurationMinutes % 60} 分钟" : $"{Math.Max(1, s.DurationMinutes)} 分钟",
                    FontSize = UiTokens.Caption, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(ChargeColor), VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(dur, 1);
                g.Children.Add(dur);
                row.Child = g;
                _sessionPanel.Children.Add(row);
            }
        }
    }

    private void AddMetric(string label, string value)
    {
        var b = new Border
        {
            CornerRadius = UiTokens.RadiusMd, Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromArgb(20, 30, 50, 90)),
            BorderThickness = new Thickness(1), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 8, 0), MaxWidth = 250,
        };
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = label, FontSize = UiTokens.Micro, Foreground = Hex("#8A97AD") });
        sp.Children.Add(new TextBlock { Text = value, FontSize = UiTokens.Caption, Foreground = Hex("#33415E"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        b.Child = sp;
        _metricsPanel.Children.Add(b);
    }

    private void RedrawChart()
    {
        _chart.Children.Clear();
        DateTime now = DateTime.Now;
        var since = now.AddHours(-_rangeHours);
        var samples = _device.History.Where(s => s.Time >= since && s.Time <= now.AddMinutes(5)).OrderBy(s => s.Time).ToList();
        double w = _chart.ActualWidth, h = _chart.ActualHeight;
        if (w < 60 || h < 40) return;
        if (samples.Count < 2)
        {
            _chartEmpty.Visibility = Visibility.Visible;
            _chartEmpty.Text = samples.Count == 0 ? $"{_rangeLabel}内还没有采样" : "只有 1 个采样点，再记几次就有曲线了";
            return;
        }
        _chartEmpty.Visibility = Visibility.Collapsed;

        const double left = 42, right = 14, top = 10, bottom = 24;
        double pw = w - left - right, ph = h - top - bottom;
        var guide = new SolidColorBrush(Color.FromArgb(24, 30, 50, 90));
        var labelBrush = UiTokens.Rgb(138, 151, 173);

        // 纵轴 0/25/50/75/100
        for (int i = 0; i <= 4; i++)
        {
            double y = top + ph * (1 - i / 4.0);
            _chart.Children.Add(new Line { X1 = left, Y1 = y, X2 = w - right, Y2 = y, Stroke = guide, StrokeThickness = 1 });
            var tb = new TextBlock { Text = (i * 25) + "%", FontSize = UiTokens.Micro, Foreground = labelBrush };
            tb.Measure(new Size(100, 40));
            Canvas.SetLeft(tb, left - tb.DesiredSize.Width - 6);
            Canvas.SetTop(tb, y - tb.DesiredSize.Height / 2);
            _chart.Children.Add(tb);
        }
        DateTime start = since;
        // 24 小时档：有新鲜读数且算得出剩余续航时，右侧留出“未来”区域画虚线预测（按完整电量曲线的展示方式，
        // 过去 24 小时占 45% 宽度，防止“现在”被预测段挤到角落）。
        double forecastHours = _rangeHours <= 24 && _device.Live && !_device.Charging && _device.RuntimeHours > 0
            && _device.Percent is int livePct && livePct > 0 ? Math.Min(_device.RuntimeHours, 90.0 * 24.0) : 0;
        bool forecast = forecastHours > 0;
        const double pastFrac = 0.45;
        double PastSpan(DateTime t) => Math.Clamp((t - start).TotalMilliseconds / Math.Max(1, (now - start).TotalMilliseconds), 0, 1);
        double X(DateTime t)
        {
            if (!forecast) return left + PastSpan(t) * pw;
            if (t <= now) return left + PastSpan(t) * pw * pastFrac;
            double frac = Math.Clamp((t - now).TotalSeconds / (forecastHours * 3600.0), 0, 1);
            return left + pw * pastFrac + frac * pw * (1 - pastFrac);
        }
        double Y(int pct) => top + ph * (1 - Math.Clamp(pct, 0, 100) / 100.0);

        if (forecast)
        {
            double xNow = left + pw * pastFrac;
            var future = new Rectangle
            {
                Width = Math.Max(0, w - right - xNow), Height = ph,
                Fill = new SolidColorBrush(Color.FromArgb(12, 47, 107, 255)),
            };
            Canvas.SetLeft(future, xNow); Canvas.SetTop(future, top);
            _chart.Children.Add(future);
            _chart.Children.Add(new Line
            {
                X1 = xNow, Y1 = top, X2 = xNow, Y2 = top + ph,
                Stroke = new SolidColorBrush(Color.FromArgb(54, 47, 107, 255)), StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 2, 4 },
            });
            if (w - right - xNow > 100)
            {
                var tag = new TextBlock { Text = "按当前耗电速度推算", FontSize = UiTokens.Micro, Foreground = labelBrush };
                Canvas.SetLeft(tag, xNow + 8); Canvas.SetTop(tag, top + 3);
                _chart.Children.Add(tag);
            }
        }

        // 充电时段底色（相邻样本间隔超过 12 小时就不把底色拉过去）
        for (int i = 0; i < samples.Count; i++)
        {
            if (!samples[i].Charging) continue;
            double x1 = X(samples[i].Time);
            bool nextNear = i + 1 < samples.Count && (samples[i + 1].Time - samples[i].Time).TotalHours <= 12;
            double x2 = nextNear ? X(samples[i + 1].Time) : X(samples[i].Time.AddMinutes(30));
            var band = new Rectangle
            {
                Width = Math.Max(1.5, x2 - x1), Height = ph, Fill = new SolidColorBrush(Color.FromArgb(34, 14, 143, 99)),
            };
            Canvas.SetLeft(band, x1);
            Canvas.SetTop(band, top);
            _chart.Children.Add(band);
        }

        // 只连接间隔小于 12 小时的相邻点：鼠标/键盘休眠一夜或电脑关机不画成一条直线（历史记录规则）。
        var segments = new List<List<BatterySample>>();
        var current = new List<BatterySample>();
        foreach (var s in samples)
        {
            if (current.Count > 0 && (s.Time - current[^1].Time).TotalHours > 12)
            {
                segments.Add(current);
                current = new List<BatterySample>();
            }
            current.Add(s);
        }
        if (current.Count > 0) segments.Add(current);

        foreach (var seg in segments)
        {
            if (seg.Count < 2) continue;
            var linePts = new PointCollection();
            foreach (var s in seg) linePts.Add(new Point(X(s.Time), Y(s.Percent)));
            var areaPts = new PointCollection(linePts);
            areaPts.Add(new Point(linePts[^1].X, top + ph));
            areaPts.Add(new Point(linePts[0].X, top + ph));
            _chart.Children.Add(new Polygon { Points = areaPts, Fill = new SolidColorBrush(Color.FromArgb(26, LineColor.R, LineColor.G, LineColor.B)) });
            _chart.Children.Add(new Polyline
            {
                Points = linePts, Stroke = new SolidColorBrush(LineColor), StrokeThickness = 2.4,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            });
        }

        // 预测线：从现在电量按当前放电速度虚线画到 0%。
        if (forecast && _device.Percent is int curPct && curPct > 0)
        {
            double xNow = left + pw * pastFrac;
            var fcPts = new PointCollection { new Point(xNow, Y(curPct)), new Point(left + pw, Y(0)) };
            _chart.Children.Add(new Polyline
            {
                Points = fcPts, Stroke = new SolidColorBrush(Color.FromArgb(200, LineColor.R, LineColor.G, LineColor.B)),
                StrokeThickness = 2.2, StrokeDashArray = new DoubleCollection { 5, 4 },
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                ToolTip = $"按最近掉电速度推算，预计还能用 {BatteryInsights.FormatHours(forecastHours)}",
            });
            var nowDot = new Ellipse
            {
                Width = 9, Height = 9, Fill = Brushes.White, Stroke = new SolidColorBrush(LineColor), StrokeThickness = 2,
                ToolTip = $"现在 · {curPct}%",
            };
            Canvas.SetLeft(nowDot, xNow - 4.5);
            Canvas.SetTop(nowDot, Y(curPct) - 4.5);
            _chart.Children.Add(nowDot);
        }

        // 数据点，悬停显示数值
        for (int i = 0; i < samples.Count; i++)
        {
            var s = samples[i];
            var dot = new Ellipse
            {
                Width = 7, Height = 7, Fill = new SolidColorBrush(s.Charging ? ChargeColor : LineColor),
                Stroke = Brushes.White, StrokeThickness = 1.5,
                ToolTip = $"{s.Time:MM-dd HH:mm} · {s.Percent}%" + (s.Charging ? " · 充电中" : ""),
            };
            Canvas.SetLeft(dot, X(s.Time) - 3.5);
            Canvas.SetTop(dot, Y(s.Percent) - 3.5);
            _chart.Children.Add(dot);
        }

        // 横轴时间标签
        string DayTag(DateTime t) => t.Date == now.Date ? "今天" : t.Date == now.Date.AddDays(-1) ? "昨天" : t.ToString("MM-dd");
        string Fmt(DateTime t)
        {
            if (_rangeHours <= 24) return $"{DayTag(t)} {t:HH:mm}";
            if (_rangeHours <= 24 * 7) return t.ToString("MM-dd HH:mm");
            return t.ToString("MM-dd");
        }
        var ticks = new List<(double Frac, string Text)>();
        if (forecast)
        {
            ticks.Add((0, Fmt(start)));
            ticks.Add((pastFrac, $"现在 {now:HH:mm}"));
            ticks.Add((1, $"{BatteryInsights.FormatHours(forecastHours)}后"));
        }
        else
        {
            ticks.Add((0, Fmt(start)));
            ticks.Add((0.5, Fmt(start.AddMilliseconds((now - start).TotalMilliseconds / 2))));
            ticks.Add((1, _rangeHours <= 24 ? $"现在 {now:HH:mm}" : Fmt(now)));
        }
        foreach (var (frac, text) in ticks)
        {
            var tb = new TextBlock { Text = text, FontSize = UiTokens.Micro, Foreground = labelBrush };
            tb.Measure(new Size(200, 40));
            double x = left + frac * pw;
            double tx = frac <= 0.001 ? x : frac >= 0.999 ? x - tb.DesiredSize.Width : x - tb.DesiredSize.Width / 2;
            Canvas.SetLeft(tb, Math.Clamp(tx, left - 10, w - tb.DesiredSize.Width - 2));
            Canvas.SetTop(tb, top + ph + 5);
            _chart.Children.Add(tb);
        }
    }
}

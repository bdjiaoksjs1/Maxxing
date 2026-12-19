using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using ClearLens.Models;
using ClearLens.Services;

namespace ClearLens.Dialogs;

/// <summary>「配置更多平台」弹窗：集中展示全部 AI Agent 平台，点任意平台打开配置窗口。</summary>
public sealed class ProviderPickerDialog : Window
{
    private static readonly FontFamily UiFont = new("Microsoft YaHei UI, Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly SolidColorBrush TextMain = new(Color.FromRgb(0x17, 0x21, 0x3A));
    private static readonly SolidColorBrush TextSub = new(Color.FromRgb(0x7F, 0x8C, 0xA6));
    private static readonly SolidColorBrush TextMuted = new(Color.FromRgb(0x8A, 0x97, 0xAD));
    private static readonly SolidColorBrush Green = new(Color.FromRgb(0x0E, 0x8F, 0x63));
    private static readonly SolidColorBrush Blue = new(Color.FromRgb(0x2F, 0x6B, 0xFF));

    private readonly UniformGrid _grid = new() { Columns = 4 };
    private readonly TextBlock _subtitle = new() { FontSize = 12.5, Foreground = TextSub, Margin = new Thickness(0, 5, 0, 0) };
    private readonly TextBlock _statusLine = new() { Text = "凭据只保存在本机，不会上传或随安装包分发", FontSize = 11.5, Foreground = TextMuted, VerticalAlignment = VerticalAlignment.Center };
    private readonly Func<string, ProviderConfigAction, Task>? _changed;
    private List<ProviderQuota> _quotas;

    public ProviderPickerDialog(Window owner, IEnumerable<ProviderQuota> quotas, Func<string, ProviderConfigAction, Task>? changed = null)
    {
        _changed = changed;
        _quotas = quotas?.ToList() ?? new List<ProviderQuota>();

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Width = 930;
        Height = 650;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Owner = owner;
        FontFamily = UiFont;
        Opacity = 0;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };

        var shell = new Border
        {
            CornerRadius = new CornerRadius(22),
            Background = new SolidColorBrush(Color.FromArgb(0xFC, 0xFB, 0xFD, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0x2F, 0x6B, 0xFF)),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect
            {
                BlurRadius = 36, ShadowDepth = 8, Direction = 270, Opacity = 0.20,
                Color = Color.FromRgb(0x12, 0x25, 0x48),
            },
        };
        var slide = new TranslateTransform(0, 10);
        shell.RenderTransform = slide;

        var body = new Grid { Margin = new Thickness(26, 22, 26, 20) };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.Child = body;

        // 标题栏
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) { try { DragMove(); } catch { } }
        };

        var iconBox = new Border
        {
            Width = 42, Height = 42, CornerRadius = new CornerRadius(13),
            Background = new SolidColorBrush(Color.FromRgb(0xEE, 0xF3, 0xFF)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "\uE710", FontFamily = IconFont, FontSize = 18, Foreground = Blue,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        Grid.SetColumn(iconBox, 0);
        head.Children.Add(iconBox);

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 10, 0) };
        titleStack.Children.Add(new TextBlock
        {
            Text = "配置更多平台", FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = TextMain,
        });
        titleStack.Children.Add(_subtitle);
        Grid.SetColumn(titleStack, 1);
        head.Children.Add(titleStack);

        var btnClose = new Button
        {
            Content = "\uE711", FontFamily = IconFont, FontSize = 12, Width = 30, Height = 30,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = new SolidColorBrush(Color.FromRgb(0x6F, 0x7E, 0x99)),
            Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Top, ToolTip = "关闭",
        };
        btnClose.Click += (_, _) => Close();
        Grid.SetColumn(btnClose, 2);
        head.Children.Add(btnClose);
        Grid.SetRow(head, 0);
        body.Children.Add(head);

        // 平台网格
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 16, 0, 8),
            Padding = new Thickness(0, 0, 4, 0),
            Content = _grid,
        };
        Grid.SetRow(scroll, 1);
        body.Children.Add(scroll);

        // 底部状态
        var footer = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.Children.Add(_statusLine);
        var hint = new TextBlock
        {
            Text = "Esc 关闭", FontSize = 11.5, Foreground = TextMuted, VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(hint, 1);
        footer.Children.Add(hint);
        Grid.SetRow(footer, 2);
        body.Children.Add(footer);

        Content = shell;
        RenderCards();

        Loaded += (_, _) =>
        {
            BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
            slide.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(180)));
        };
    }

    public void UpdateQuotas(IEnumerable<ProviderQuota> quotas)
    {
        _quotas = quotas?.ToList() ?? new List<ProviderQuota>();
        RenderCards();
    }

    private static SolidColorBrush Brush(string hex) =>
        new((Color)ColorConverter.ConvertFromString(hex)!);

    private void RenderCards()
    {
        int active = _quotas.Count(q => q.IsLive || q.State == QuotaState.Error || AiQuotaConfig.IsConfigured(q.Id));
        _subtitle.Text = $"共 {_quotas.Count} 个平台 · 已配置 {active} 个 · 点击任意平台填写 API Key、登录令牌或数据目录";
        _grid.Children.Clear();

        foreach (var q in _quotas)
        {
            string qid = q.Id;
            var card = new Border
            {
                Height = 62, Margin = new Thickness(0, 0, 10, 10), CornerRadius = new CornerRadius(13),
                Background = Brushes.White, BorderBrush = Brush("#E3EAF6"), BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 7, 10, 7), Cursor = Cursors.Hand,
            };
            card.MouseEnter += (_, _) => { card.Background = Brush("#F5F9FF"); card.BorderBrush = Brush("#A9C1F5"); };
            card.MouseLeave += (_, _) => { card.Background = Brushes.White; card.BorderBrush = Brush("#E3EAF6"); };
            card.MouseLeftButtonUp += async (_, e) => { e.Handled = true; await ConfigureAsync(qid); };

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var logo = ProviderLogos.Create(q.Id, 26);
            FrameworkElement mark;
            if (logo != null)
            {
                logo.VerticalAlignment = VerticalAlignment.Center;
                mark = logo;
            }
            else
            {
                mark = new Border
                {
                    Width = 26, Height = 26, CornerRadius = new CornerRadius(8), Background = Brush(q.AccentHex),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = string.IsNullOrEmpty(q.Badge) ? q.ShortName[..Math.Min(1, q.ShortName.Length)] : q.Badge,
                        FontSize = 11.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    },
                };
            }
            Grid.SetColumn(mark, 0);
            row.Children.Add(mark);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
            info.Children.Add(new TextBlock
            {
                Text = q.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = TextMain,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            bool savedOnly = !q.IsLive && q.State != QuotaState.Error && AiQuotaConfig.IsConfigured(q.Id);
            string status = q.IsLive
                ? $"{(q.Headline.Length > 0 ? q.Headline + " · " : "")}{q.StatusText}"
                : (q.StatusText.Length > 0 ? q.StatusText : "未配置");
            info.Children.Add(new TextBlock
            {
                Text = status, FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0),
                Foreground = q.IsLive ? Green : (savedOnly ? Blue : TextMuted),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            Grid.SetColumn(info, 1);
            row.Children.Add(info);

            var gear = new TextBlock
            {
                Text = "\uE713", FontFamily = IconFont, FontSize = 11, Foreground = Brush("#9AA7BC"),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0),
            };
            Grid.SetColumn(gear, 2);
            row.Children.Add(gear);
            card.Child = row;

            string tip = q.TooltipText + (AiQuotaConfig.IsConfigured(q.Id) || q.IsLive ? "\n\n点击可修改或清除配置" : "\n\n点击配置这个平台");
            card.ToolTip = new ToolTip
            {
                Style = Application.Current?.TryFindResource("CapsuleToolTip") as Style,
                Content = new TextBlock { Text = tip, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, LineHeight = 19 },
            };
            _grid.Children.Add(card);
        }
    }

    private async Task ConfigureAsync(string id)
    {
        var guide = AiQuotaConfig.Guide(id);
        if (guide == null) return;
        var dlg = new ProviderConfigDialog(this, guide);
        dlg.ShowDialog();
        if (dlg.Action is not (ProviderConfigAction.Saved or ProviderConfigAction.Cleared)) return;

        bool saved = dlg.Action == ProviderConfigAction.Saved;
        _statusLine.Text = saved ? $"已保存 {guide.Name}，正在刷新额度…" : $"已清除 {guide.Name} 的配置，正在刷新…";
        try
        {
            if (_changed != null) await _changed(id, dlg.Action);
        }
        catch { }
        finally
        {
            _statusLine.Text = "凭据只保存在本机，不会上传或随安装包分发";
        }
    }
}
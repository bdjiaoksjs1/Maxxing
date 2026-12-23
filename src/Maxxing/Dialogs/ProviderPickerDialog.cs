using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Maxxing.Models;
using Maxxing.Services;

namespace Maxxing.Dialogs;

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
    private readonly TextBlock _subtitle = new() { FontSize = UiTokens.Caption, Foreground = TextSub, Margin = new Thickness(0, 5, 0, 0) };
    private readonly TextBlock _statusLine = new() { Text = "凭据经 Windows 加密后只保存在本机，不会上传或随安装包分发", FontSize = UiTokens.Micro, Foreground = TextMuted, VerticalAlignment = VerticalAlignment.Center };
    private readonly Func<string, ProviderConfigAction, Task<string?>>? _changed;
    private readonly TextBox _searchBox = new();
    private readonly TextBlock _emptyText = new() { Text = "没有符合条件的平台，换个关键词或切回「全部」试试。", FontSize = UiTokens.Caption, Foreground = TextMuted, Margin = new Thickness(4, 18, 0, 0), Visibility = Visibility.Collapsed };
    private string _filter = "all";
    private readonly List<(string Key, string Label, Button Btn)> _filterButtons = new();
    private List<ProviderQuota> _quotas;

    public ProviderPickerDialog(Window owner, IEnumerable<ProviderQuota> quotas, Func<string, ProviderConfigAction, Task<string?>>? changed = null)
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
            CornerRadius = UiTokens.RadiusXl,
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
            Width = 42, Height = 42, CornerRadius = UiTokens.RadiusMd,
            Background = UiTokens.Rgb(0xEE, 0xF3, 0xFF),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "\uE710", FontFamily = IconFont, FontSize = UiTokens.Title, Foreground = Blue,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        Grid.SetColumn(iconBox, 0);
        head.Children.Add(iconBox);

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 10, 0) };
        titleStack.Children.Add(new TextBlock
        {
            Text = "配置更多平台", FontSize = UiTokens.Title, FontWeight = FontWeights.SemiBold, Foreground = TextMain,
        });
        titleStack.Children.Add(_subtitle);
        Grid.SetColumn(titleStack, 1);
        head.Children.Add(titleStack);

        var btnClose = new Button
        {
            Content = "\uE711", FontFamily = IconFont, FontSize = UiTokens.Caption, Width = 30, Height = 30,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = UiTokens.Rgb(0x6F, 0x7E, 0x99),
            Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Top, ToolTip = "关闭",
        };
        btnClose.Click += (_, _) => Close();
        Grid.SetColumn(btnClose, 2);
        head.Children.Add(btnClose);
        Grid.SetRow(head, 0);
        body.Children.Add(head);

        // 搜索 + 筛选工具栏（P2-1：20 个平台不再一眼平铺）
        var toolbar = new Grid { Margin = new Thickness(0, 14, 0, 4) };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var searchWrap = new Grid { Height = 36 };
        _searchBox.FontSize = UiTokens.Caption;
        _searchBox.Padding = new Thickness(30, 7, 10, 7);
        _searchBox.Background = Brushes.White;
        _searchBox.Foreground = TextMain;
        _searchBox.BorderBrush = Brush("#D7E2F3");
        _searchBox.BorderThickness = new Thickness(1);
        _searchBox.ToolTip = "按平台名称或 ID 搜索";
        _searchBox.TextChanged += (_, _) => RenderCards();
        var searchIcon = new TextBlock
        {
            Text = "\uE721", FontFamily = IconFont, FontSize = UiTokens.Caption, Foreground = TextMuted, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(10, 0, 0, 0), IsHitTestVisible = false,
        };
        var searchHint = new TextBlock
        {
            Text = "搜索平台名称 / ID", FontSize = UiTokens.Caption, Foreground = TextMuted, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(32, 0, 0, 0), IsHitTestVisible = false,
        };
        searchWrap.Children.Add(_searchBox);
        searchWrap.Children.Add(searchIcon);
        searchWrap.Children.Add(searchHint);
        _searchBox.TextChanged += (_, _) => searchHint.Visibility = _searchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        toolbar.Children.Add(searchWrap);

        var filters = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (key, label) in new[] { ("all", "全部"), ("configured", "已配置"), ("unconfigured", "未配置") })
        {
            string k = key;
            var b = new Button
            {
                Content = label, FontSize = UiTokens.Caption, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(6, 0, 0, 0),
                BorderThickness = new Thickness(1), Cursor = Cursors.Hand,
            };
            b.Click += (_, _) => { _filter = k; RenderCards(); };
            _filterButtons.Add((k, label, b));
            filters.Children.Add(b);
        }
        toolbar.Children.Add(filters);
        Grid.SetColumn(filters, 1);
        Grid.SetRow(toolbar, 1);
        body.Children.Add(toolbar);

        // 平台网格
        var gridHost = new StackPanel();
        gridHost.Children.Add(_grid);
        gridHost.Children.Add(_emptyText);
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 10, 0, 8),
            Padding = new Thickness(0, 0, 4, 0),
            Content = gridHost,
        };
        Grid.SetRow(scroll, 2);
        body.Children.Add(scroll);

        // 底部状态
        var footer = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.Children.Add(_statusLine);
        var hint = new TextBlock
        {
            Text = "Esc 关闭", FontSize = UiTokens.Micro, Foreground = TextMuted, VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(hint, 1);
        footer.Children.Add(hint);
        Grid.SetRow(footer, 3);
        body.Children.Add(footer);

        Content = shell;
        RenderCards();

        Loaded += (_, _) =>
        {
            BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
            slide.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(180)));
        };
        Motion.AttachCloseFade(this);
    }

    public void UpdateQuotas(IEnumerable<ProviderQuota> quotas)
    {
        _quotas = quotas?.ToList() ?? new List<ProviderQuota>();
        RenderCards();
    }

    private static SolidColorBrush Brush(string hex) => UiTokens.Hex(hex);

    private static bool IsConfigured(ProviderQuota q) => q.IsLive || q.State == QuotaState.Error || AiQuotaConfig.IsConfigured(q.Id);

    private static string NeedHint(string id)
    {
        var kind = AiQuotaConfig.Guide(id)?.Kind ?? "";
        return kind switch
        {
            "apikey" => "需要 API Key",
            "ark" => "需要方舟 API Key",
            "token" => "需要登录令牌",
            "local_data" => "需要本机数据目录",
            "deepseek" => "需要 DeepSeek API Key 或数据目录",
            "presence" => "需要本机客户端或备注",
            _ => "未配置",
        };
    }

    /// <summary>统一卡片状态口径：已配置·实时 / 已配置·上次缓存 / 已配置·本机数据 / 已配置·刷新失败 / 已配置 / 未配置（需要…）。</summary>
    private static string UnifiedStatus(ProviderQuota q)
    {
        if (q.IsLive)
        {
            bool hasHeadline = !string.IsNullOrEmpty(q.Headline) && q.Headline != "—";
            if (q.IsStaleCache) return "已配置 · 上次缓存" + (hasHeadline ? " " + q.Headline : "");
            if (!q.NetworkLive) return "已配置 · 本机数据" + (hasHeadline ? " " + q.Headline : "");
            return hasHeadline ? $"已配置 · {q.Headline}" : "已配置 · 实时";
        }
        if (q.State == QuotaState.Error) return "已配置 · 刷新失败" + (q.StatusText.Length > 0 && q.StatusText != "未配置" ? "（" + q.StatusText + "）" : "");
        if (AiQuotaConfig.IsConfigured(q.Id))
            return AiQuotaConfig.Guide(q.Id)?.IsNoteOnly == true ? "已记录 · 仅备注（不联网）" : "已配置 · 待刷新";
        return "未配置（" + NeedHint(q.Id) + "）";
    }

    private void RenderCards()
    {
        int active = _quotas.Count(IsConfigured);
        _subtitle.Text = $"共 {_quotas.Count} 个平台 · 已配置 {active} 个 · 已配置的排在前面；点任意平台填写凭据、数据目录或备注";

        foreach (var (key, _, btn) in _filterButtons)
        {
            bool on = key == _filter;
            btn.Background = on ? Brush("#E8F0FF") : Brushes.White;
            btn.BorderBrush = on ? Brush("#A9C1F5") : Brush("#D7E2F3");
            btn.Foreground = on ? Blue : TextSub;
            btn.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }

        string keyword = _searchBox.Text.Trim();
        var items = _quotas.Where(q =>
        {
            bool configured = IsConfigured(q);
            if (_filter == "configured" && !configured) return false;
            if (_filter == "unconfigured" && configured) return false;
            if (keyword.Length == 0) return true;
            var guide = AiQuotaConfig.Guide(q.Id);
            return q.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || q.ShortName.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || q.Id.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || (guide?.KeyLabel ?? "").Contains(keyword, StringComparison.OrdinalIgnoreCase);
        }).OrderByDescending(IsConfigured).ThenBy(q => _quotas.IndexOf(q)).ToList();

        _grid.Children.Clear();
        _emptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var q in items)
        {
            string qid = q.Id;
            var card = new Border
            {
                Height = 62, Margin = new Thickness(0, 0, 10, 10), CornerRadius = UiTokens.RadiusMd,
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

            var mark = ProviderLogos.Create(q.Id, 26);
            mark.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(mark, 0);
            row.Children.Add(mark);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
            info.Children.Add(new TextBlock
            {
                Text = q.Name, FontSize = UiTokens.Caption, FontWeight = FontWeights.SemiBold, Foreground = TextMain,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            bool configured = IsConfigured(q);
            string status = UnifiedStatus(q);
            info.Children.Add(new TextBlock
            {
                Text = status, FontSize = UiTokens.Micro, Margin = new Thickness(0, 2, 0, 0),
                Foreground = q.IsStaleCache ? Brush("#B86E00") : (q.IsLive ? Green : (q.State == QuotaState.Error ? Brush("#C93B48") : (configured ? Blue : TextMuted))),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            Grid.SetColumn(info, 1);
            row.Children.Add(info);

            var gear = new TextBlock
            {
                Text = "\uE713", FontFamily = IconFont, FontSize = UiTokens.Micro, Foreground = Brush("#9AA7BC"),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0),
            };
            Grid.SetColumn(gear, 2);
            row.Children.Add(gear);
            card.Child = row;

            string tip = q.TooltipText + (AiQuotaConfig.IsConfigured(q.Id) || q.IsLive ? "\n\n点击可修改或清除配置" : "\n\n点击配置这个平台");
            card.ToolTip = new ToolTip
            {
                Style = Application.Current?.TryFindResource("CapsuleToolTip") as Style,
                Content = new TextBlock { Text = tip, FontSize = UiTokens.Caption, TextWrapping = TextWrapping.Wrap, LineHeight = 19 },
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
        _statusLine.Text = saved ? $"正在检测 {guide.Name}…" : $"正在清除 {guide.Name} 的配置…";
        string? result = null;
        try
        {
            if (_changed != null) result = await _changed(id, dlg.Action);
        }
        catch (Exception ex)
        {
            result = "检测失败：" + ex.Message;
        }
        finally
        {
            _statusLine.Text = string.IsNullOrWhiteSpace(result)
                ? "凭据经 Windows 加密后只保存在本机，不会上传或随安装包分发"
                : result!;
        }
    }
}

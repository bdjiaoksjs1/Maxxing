using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Maxxing.Models;
using Maxxing.Services;

namespace Maxxing;

/// <summary>AI 额度页里的「国内 AI Agent · 可白嫖度榜」：榜单、筛选排序、展开详情、截图校验。</summary>
public partial class MainWindow
{
    private string _freeTierFilter = "all";
    private string _freeTierSort = "score";
    private string? _freeTierExpandedId;
    private string? _freeTierJustExpandedId;
    private FrameworkElement? _freeTierDetailEl;
    private int _freeTierToggleToken;
    private StackPanel? _freeTierListHost;
    private StackPanel? _freeTierFilterHost;
    private StackPanel? _freeTierSortHost;
    private Border? _freeTierBoardRoot;

    private static readonly (string Key, string Label)[] FreeTierFilterDefs =
    {
        ("all", "全部"),
        ("agent", "编程 Agent"),
        ("api", "API 平台"),
        ("chat", "通用助手"),
    };

    private static readonly (string Key, string Label)[] FreeTierSortDefs =
    {
        ("score", "白嫖指数"),
        ("value", "月价值"),
        ("daily", "每日 / 签到"),
    };

    private static readonly Dictionary<string, int> FreeTierRank = AiFreeTierCatalog.Platforms
        .OrderByDescending(p => p.Score).ThenByDescending(p => p.ValueScore)
        .Select((p, i) => (p.Id, Rank: i + 1))
        .ToDictionary(x => x.Id, x => x.Rank);

    // ==================== 板块入口 ====================

    private Border BuildFreeTierBoard()
    {
        var platforms = AiFreeTierCatalog.Platforms;
        var card = new Border { Margin = new Thickness(0, 0, 0, 16), Padding = new Thickness(24, 20, 24, 22) };
        card.SetResourceReference(Border.StyleProperty, "GlassCard");
        _freeTierBoardRoot = card;

        var root = new StackPanel();

        // 标题
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock
        {
            Text = "国内 AI Agent · 可白嫖度榜", FontSize = UiTokens.Title, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        titleRow.Children.Add(new Border
        {
            Background = Brush("#143D6FE8"), CornerRadius = UiTokens.RadiusSm, Padding = new Thickness(8, 2, 8, 3),
            Margin = new Thickness(10, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = $"核对 {AiFreeTierCatalog.UpdatedAt}", FontSize = UiTokens.Micro, FontWeight = FontWeights.SemiBold, Foreground = Brush("#2F6BFF") },
        });
        root.Children.Add(titleRow);

        root.Children.Add(new TextBlock
        {
            Text = "各平台官网公开的免费额度，折算成同一把尺子。点任意一行展开免费账本、模型倍率、付费档和避坑提示。",
            FontSize = UiTokens.Caption, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap,
        });

        // 速览胶囊
        int sCount = platforms.Count(p => p.Grade == "S");
        var topScore = platforms.OrderByDescending(p => p.Score).First();
        var topValue = platforms.OrderByDescending(p => p.ValueScore).ThenByDescending(p => p.Score).First();
        var pills = new WrapPanel { Margin = new Thickness(0, 11, 0, 0) };
        pills.Children.Add(FreeTierStatPill($"{platforms.Count} 家", "平台在榜"));
        pills.Children.Add(FreeTierStatPill($"{sCount} 家", "S 级闭眼薅"));
        pills.Children.Add(FreeTierStatPill($"{topScore.ScoreText} 分", $"指数最高 · {topScore.Name}"));
        pills.Children.Add(FreeTierStatPill($"月价值 {topValue.MonthlyValueText}", $"{topValue.Name}"));
        root.Children.Add(pills);

        // 计分口径
        var formula = new Border
        {
            CornerRadius = UiTokens.RadiusMd, Padding = new Thickness(12, 7, 12, 8),
            Margin = new Thickness(0, 11, 0, 0),
        };
        Glass(formula, "GlassSoftBrush", null);
        formula.Child = new TextBlock
        {
            Text = AiFreeTierCatalog.FormulaNote + "；月白嫖价值按官方定价或套餐价折算，仅供横向比较。",
            FontSize = UiTokens.Caption, Foreground = Brush("#6B7A94"), TextWrapping = TextWrapping.Wrap,
        };
        root.Children.Add(formula);

        // 前三领奖台
        root.Children.Add(BuildFreeTierPodium());

        // 筛选 + 排序
        root.Children.Add(BuildFreeTierToolbar());

        // 榜单
        _freeTierListHost = new StackPanel { Margin = new Thickness(0, 2, 0, 0) };
        root.Children.Add(_freeTierListHost);
        PopulateFreeTierList();

        card.Child = root;
        return card;
    }

    private static Border FreeTierStatPill(string bold, string rest)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = bold, FontSize = UiTokens.Caption, FontWeight = FontWeights.SemiBold, Foreground = Brush("#243654") });
        sp.Children.Add(new TextBlock { Text = " " + rest, FontSize = UiTokens.Caption, Foreground = Brush("#7F8CA6") });
        var pill = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = UiTokens.RadiusSm, Padding = new Thickness(9, 4, 9, 5), Margin = new Thickness(0, 0, 7, 6),
            Child = sp,
        };
        Glass(pill, "GlassSoftBrush", "GlassBorderBrush");
        return pill;
    }

    // ==================== 前三领奖台 ====================

    private FrameworkElement BuildFreeTierPodium()
    {
        var top = AiFreeTierCatalog.Platforms.OrderByDescending(p => p.Score).ThenByDescending(p => p.ValueScore).Take(3).ToList();
        var grid = new UniformGrid { Columns = 3, Margin = new Thickness(0, 14, 0, 0) };
        foreach (int idx in new[] { 1, 0, 2 })
        {
            if (idx < top.Count) grid.Children.Add(BuildPodiumCard(top[idx], idx + 1));
        }
        return grid;
    }

    private Border BuildPodiumCard(AiFreeTierPlatform p, int rank)
    {
        bool first = rank == 1;
        var accent = Brush(p.Accent);
        var card = new Border
        {
            Margin = new Thickness(first ? 5 : 8, first ? 0 : 10, first ? 5 : 8, 0),
            Padding = new Thickness(15, first ? 14 : 12, 15, 12),
            CornerRadius = UiTokens.RadiusLg,
            BorderThickness = new Thickness(first ? 1.4 : 1),
            Cursor = Cursors.Hand,
        };
        if (first) { card.Background = Brush("#F4F8FF"); card.BorderBrush = Brush("#A9C1F5"); }
        else Glass(card, "GlassSoftBrush", "GlassBorderBrush");
        var sp = new StackPanel();

        // 名次 + 等级
        var topRow = new Grid();
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var rankText = new TextBlock
        {
            Text = "#" + rank, FontSize = UiTokens.TitleLarge, FontWeight = FontWeights.Bold,
            Foreground = first ? accent : Brush("#9AA7BC"), VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(rankText, 0);
        topRow.Children.Add(rankText);
        var grade = BuildFreeTierGradePill(p);
        Grid.SetColumn(grade, 1);
        topRow.Children.Add(grade);
        sp.Children.Add(topRow);

        // 品牌
        var brandRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 9, 0, 0) };
        var logo = ProviderLogos.Create(p.LogoId, 38);
        logo.VerticalAlignment = VerticalAlignment.Center;
        brandRow.Children.Add(logo);
        var nameStack = new StackPanel { Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        nameStack.Children.Add(new TextBlock { Text = p.Name, FontSize = UiTokens.Body, FontWeight = FontWeights.SemiBold, Foreground = Brush("#1B2A44") });
        nameStack.Children.Add(new TextBlock { Text = $"{p.Vendor} · {p.Category}", FontSize = UiTokens.Micro, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 2, 0, 0) });
        brandRow.Children.Add(nameStack);
        sp.Children.Add(brandRow);

        // 分数
        var scoreRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        scoreRow.Children.Add(new TextBlock { Text = p.ScoreText, FontSize = UiTokens.Display, FontWeight = FontWeights.Bold, Foreground = first ? Brush("#2459D6") : Brush("#1B2A44"), VerticalAlignment = VerticalAlignment.Bottom });
        scoreRow.Children.Add(new TextBlock { Text = " / 100 白嫖指数", FontSize = UiTokens.Caption, Foreground = Brush("#8A97AD"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(2, 0, 0, 4) });
        sp.Children.Add(scoreRow);

        sp.Children.Add(new TextBlock
        {
            Text = p.Verdict, FontSize = UiTokens.Caption, Foreground = Brush("#5F6E8C"), TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0), LineHeight = 18,
        });

        var foot = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var valText = new TextBlock
        {
            Text = p.MonthlyValueText == "—" ? "无免费 API" : $"月价值 {p.MonthlyValueText}",
            FontSize = UiTokens.Caption, FontWeight = FontWeights.SemiBold, Foreground = Brush("#33415E"), VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(valText, 0);
        foot.Children.Add(valText);
        var more = new TextBlock { Text = "看详情 ›", FontSize = UiTokens.Caption, FontWeight = FontWeights.SemiBold, Foreground = Brush("#2F6BFF"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(more, 1);
        foot.Children.Add(more);
        sp.Children.Add(foot);

        card.Child = sp;
        string pid = p.Id;
        card.MouseLeftButtonUp += (_, e) => { OpenFreeTierRow(pid); e.Handled = true; };
        card.MouseEnter += (_, _) => { card.BorderBrush = Brush("#8FB0F2"); };
        card.MouseLeave += (_, _) => { if (first) card.BorderBrush = Brush("#A9C1F5"); else Glass(card, null, "GlassBorderBrush"); };
        Motion.AttachLift(card);
        return card;
    }

    private static Border BuildFreeTierGradePill(AiFreeTierPlatform p)
    {
        var (bg, fg) = p.Grade switch
        {
            "S" => ("#E8F0FF", "#2459D6"),
            "A" => ("#E6F7EF", "#0E8F63"),
            "B" => ("#FFF4E0", "#B86E00"),
            _ => ("#FDECEC", "#C93B48"),
        };
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = p.Grade, FontSize = UiTokens.Caption, FontWeight = FontWeights.Bold, Foreground = Brush(fg), VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = " " + p.GradeLabel, FontSize = UiTokens.Micro, Foreground = Brush(fg), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 0, 0) });
        return new Border
        {
            Background = Brush(bg), CornerRadius = UiTokens.RadiusSm, Padding = new Thickness(8, 2, 8, 3),
            VerticalAlignment = VerticalAlignment.Center, Child = sp,
        };
    }

    // ==================== 筛选 + 排序 ====================

    private FrameworkElement BuildFreeTierToolbar()
    {
        var bar = new Grid { Margin = new Thickness(0, 16, 0, 10) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _freeTierFilterHost = new StackPanel { Orientation = Orientation.Horizontal };
        Grid.SetColumn(_freeTierFilterHost, 0);
        bar.Children.Add(_freeTierFilterHost);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(new TextBlock { Text = "排序", FontSize = UiTokens.Caption, Foreground = Brush("#8A97AD"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        _freeTierSortHost = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(_freeTierSortHost);
        Grid.SetColumn(right, 1);
        bar.Children.Add(right);

        RefreshFreeTierToolbar();
        return bar;
    }

    private void RefreshFreeTierToolbar()
    {
        if (_freeTierFilterHost != null)
        {
            _freeTierFilterHost.Children.Clear();
            foreach (var (key, label) in FreeTierFilterDefs)
            {
                string k = key;
                _freeTierFilterHost.Children.Add(FreeTierChip(label, _freeTierFilter == k, () =>
                {
                    if (_freeTierFilter == k) return;
                    _freeTierFilter = k;
                    RefreshFreeTierToolbar();
                    PopulateFreeTierList();
                }));
            }
        }
        if (_freeTierSortHost != null)
        {
            _freeTierSortHost.Children.Clear();
            foreach (var (key, label) in FreeTierSortDefs)
            {
                string k = key;
                _freeTierSortHost.Children.Add(FreeTierChip(label, _freeTierSort == k, () =>
                {
                    if (_freeTierSort == k) return;
                    _freeTierSort = k;
                    RefreshFreeTierToolbar();
                    PopulateFreeTierList();
                }));
            }
        }
    }

    private static Border FreeTierChip(string text, bool active, Action onClick)
    {
        var chip = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = UiTokens.RadiusSm,
            Padding = new Thickness(11, 5, 11, 6), Margin = new Thickness(0, 0, 7, 0), Cursor = Cursors.Hand,
            Child = new TextBlock
            {
                Text = text, FontSize = UiTokens.Caption,
                FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = active ? Brushes.White : Brush("#52627F"),
            },
        };
        if (active) { chip.Background = Brush("#2F6BFF"); chip.BorderBrush = Brush("#2F6BFF"); }
        else Glass(chip, "GlassSoftBrush", "GlassBorderBrush");
        chip.MouseLeftButtonUp += (_, e) => { onClick(); e.Handled = true; };
        if (!active)
        {
            chip.MouseEnter += (_, _) => { chip.Background = Brush("#F2F7FF"); chip.BorderBrush = Brush("#A9C1F5"); };
            chip.MouseLeave += (_, _) => Glass(chip, "GlassSoftBrush", "GlassBorderBrush");
        }
        return chip;
    }

    // ==================== 榜单 ====================

    private void PopulateFreeTierList()
    {
        if (_freeTierListHost == null) return;
        _freeTierListHost.Children.Clear();
        _freeTierDetailEl = null;

        IEnumerable<AiFreeTierPlatform> items = AiFreeTierCatalog.Platforms;
        string cat = _freeTierFilter switch
        {
            "agent" => "编程 Agent",
            "api" => "API 平台",
            "chat" => "通用助手",
            _ => "",
        };
        if (cat.Length > 0) items = items.Where(p => p.Category == cat);
        items = _freeTierSort switch
        {
            "value" => items.OrderByDescending(p => p.ValueScore).ThenByDescending(p => p.Score),
            "daily" => items.OrderByDescending(FreeTierDailyKey).ThenByDescending(p => p.Score),
            _ => items.OrderByDescending(p => p.Score).ThenByDescending(p => p.ValueScore),
        };

        int count = 0;
        foreach (var p in items)
        {
            count++;
            int rank = FreeTierRank.TryGetValue(p.Id, out int r) ? r : 0;
            _freeTierListHost.Children.Add(BuildFreeTierRow(p, rank));
        }
        if (count == 0)
        {
            _freeTierListHost.Children.Add(new TextBlock
            {
                Text = "这个分类下暂时没有平台。", FontSize = UiTokens.Caption, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 8, 0, 8),
            });
        }
    }

    private static int FreeTierDailyKey(AiFreeTierPlatform p)
    {
        if (!p.SignIn.Contains("无") && (p.SignIn.Contains("签到") || p.SignIn.Contains("登录"))) return 3;
        if (p.Daily.Contains("每日") || p.Daily.Contains("/天") || p.Daily.Contains("每天")) return 2;
        if (p.Monthly.Contains("每周") || p.Monthly.Contains("每月 1 日")) return 1;
        return 0;
    }

    private void ToggleFreeTierRow(string id)
    {
        bool collapsing = _freeTierExpandedId == id;
        _freeTierExpandedId = collapsing ? null : id;
        int token = ++_freeTierToggleToken;
        if (collapsing && _freeTierDetailEl != null)
        {
            // 收起：详情先淡出，再重建列表
            var detail = _freeTierDetailEl;
            _freeTierDetailEl = null;
            Motion.FadeOut(detail, Motion.Fast, () => { if (token == _freeTierToggleToken) PopulateFreeTierList(); });
            return;
        }
        _freeTierJustExpandedId = collapsing ? null : id;
        PopulateFreeTierList();
        _freeTierJustExpandedId = null;
    }

    private void OpenFreeTierRow(string id)
    {
        if (_freeTierFilter != "all")
        {
            string cat = _freeTierFilter switch { "agent" => "编程 Agent", "api" => "API 平台", "chat" => "通用助手", _ => "" };
            var p = AiFreeTierCatalog.Platforms.FirstOrDefault(x => x.Id == id);
            if (p != null && p.Category != cat)
            {
                _freeTierFilter = "all";
                RefreshFreeTierToolbar();
            }
        }
        _freeTierExpandedId = id;
        _freeTierToggleToken++;
        _freeTierJustExpandedId = id;
        PopulateFreeTierList();
        _freeTierJustExpandedId = null;
        var row = _freeTierListHost?.Children.OfType<FrameworkElement>().FirstOrDefault(x => (x.Tag as string) == id);
        if (row != null)
        {
            row.Dispatcher.BeginInvoke(new Action(() => row.BringIntoView()), System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    private Border BuildFreeTierRow(AiFreeTierPlatform p, int rank)
    {
        bool expanded = _freeTierExpandedId == p.Id;
        var accent = Brush(p.Accent);

        var body = new StackPanel();
        var header = new Border
        {
            CornerRadius = UiTokens.RadiusMd,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9, 12, 9),
            Cursor = Cursors.Hand,
        };
        Glass(header, expanded ? "GlassStrongBrush" : "GlassSoftBrush", expanded ? null : "GlassBorderBrush");
        if (expanded) header.BorderBrush = Brush("#A9C1F5");

        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });

        // 名次
        var rankText = new TextBlock
        {
            Text = rank.ToString(CultureInfo.InvariantCulture),
            FontSize = rank <= 3 ? 18 : 14,
            FontWeight = rank <= 3 ? FontWeights.Bold : FontWeights.SemiBold,
            Foreground = rank <= 3 ? accent : Brush("#9AA7BC"),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0),
        };
        Grid.SetColumn(rankText, 0);
        g.Children.Add(rankText);

        // Logo
        var logo = ProviderLogos.Create(p.LogoId, 32);
        logo.VerticalAlignment = VerticalAlignment.Center;
        logo.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(logo, 1);
        g.Children.Add(logo);

        // 名称 + 分类 + 一句话
        var nameStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 10, 0) };
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal };
        nameRow.Children.Add(new TextBlock
        {
            Text = p.Name, FontSize = UiTokens.Body, FontWeight = FontWeights.SemiBold, Foreground = Brush("#1B2A44"),
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        nameRow.Children.Add(new Border
        {
            Background = Brush("#0F3D6FE8"), CornerRadius = UiTokens.RadiusSm, Padding = new Thickness(6, 1, 6, 2),
            Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = p.Category, FontSize = UiTokens.Micro, Foreground = Brush("#2F6BFF") },
        });
        nameStack.Children.Add(nameRow);
        nameStack.Children.Add(new TextBlock
        {
            Text = $"{p.Vendor} · {p.Tagline}", FontSize = UiTokens.Micro, Foreground = Brush("#7F8CA6"),
            Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(nameStack, 2);
        g.Children.Add(nameStack);

        // 月价值
        var valueText = new TextBlock
        {
            Text = p.MonthlyValueText == "—" ? "无免费 API" : $"月价值 {p.MonthlyValueText}",
            FontSize = UiTokens.Caption, FontWeight = FontWeights.SemiBold, Foreground = Brush("#33415E"),
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right,
        };
        Grid.SetColumn(valueText, 3);
        g.Children.Add(valueText);

        // 指数 + 迷你条
        var scoreStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 8, 0) };
        var scoreNum = new TextBlock
        {
            Text = p.ScoreText + " 分", FontSize = UiTokens.Body, FontWeight = FontWeights.Bold, Foreground = Brush("#1B2A44"),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        scoreStack.Children.Add(scoreNum);
        var barHost = new Grid { Width = 62, Height = 4, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 5, 0, 0) };
        barHost.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = Brush("#DCE4F2") });
        barHost.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(2), Background = accent, HorizontalAlignment = HorizontalAlignment.Left,
            Width = Math.Max(3, 62 * Math.Clamp(p.Score, 0, 100) / 100.0),
        });
        scoreStack.Children.Add(barHost);
        Grid.SetColumn(scoreStack, 4);
        g.Children.Add(scoreStack);

        // 等级
        var grade = BuildFreeTierGradePill(p);
        grade.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(grade, 5);
        g.Children.Add(grade);

        // 折叠箭头
        var chevron = new TextBlock
        {
            Text = expanded ? "\uE70E" : "\uE70D", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = UiTokens.Micro, Foreground = Brush("#8A97AD"), VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        Grid.SetColumn(chevron, 6);
        g.Children.Add(chevron);

        header.Child = g;
        string pid = p.Id;
        header.MouseLeftButtonUp += (_, e) => { ToggleFreeTierRow(pid); e.Handled = true; };
        header.MouseEnter += (_, _) =>
        {
            if (_freeTierExpandedId != pid) { Glass(header, "GlassStrongBrush", null); header.BorderBrush = Brush("#B9CEF8"); }
        };
        header.MouseLeave += (_, _) =>
        {
            if (_freeTierExpandedId != pid) Glass(header, "GlassSoftBrush", "GlassBorderBrush");
        };
        Motion.AttachLift(header, 1.5);
        body.Children.Add(header);

        if (expanded)
        {
            var detail = BuildFreeTierDetail(p);
            body.Children.Add(detail);
            _freeTierDetailEl = detail;
            if (_freeTierJustExpandedId == pid) Motion.FadeSlideIn(detail, 8, Motion.Base);
        }

        return new Border { Child = body, Margin = new Thickness(0, 0, 0, 8), Tag = p.Id };
    }

    // ==================== 展开详情 ====================

    private FrameworkElement BuildFreeTierDetail(AiFreeTierPlatform p)
    {
        var wrap = new Border
        {
            Margin = new Thickness(0, 6, 0, 2), Padding = new Thickness(18, 14, 18, 15),
            CornerRadius = UiTokens.RadiusMd,
            BorderThickness = new Thickness(1),
        };
        Glass(wrap, "GlassBrush", "GlassBorderBrush");
        var s = new StackPanel();

        // 一句话结论
        s.Children.Add(new TextBlock
        {
            Text = p.Verdict, FontSize = UiTokens.Body, FontWeight = FontWeights.SemiBold, Foreground = Brush("#1F3355"),
            TextWrapping = TextWrapping.Wrap,
        });

        // 评分构成
        var scoreWrap = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        scoreWrap.Children.Add(FreeTierScoreChip("月白嫖价值", p.ValueScore, 45, p.ValueBasis));
        scoreWrap.Children.Add(FreeTierScoreChip("持续性", p.ContinuityScore, 25, "额度是每日 / 每周 / 每月循环，还是一次性。"));
        scoreWrap.Children.Add(FreeTierScoreChip("免费模型成色", p.ModelScore, 20, "免费可调模型的档次与数量。"));
        scoreWrap.Children.Add(FreeTierScoreChip("领取门槛", p.EaseScore, 10, "注册即得，还是需要实名、绑卡或授权数据。"));
        scoreWrap.Children.Add(FreeTierScoreChip("总分", p.Score, 100, null, highlight: true));
        s.Children.Add(scoreWrap);

        // 免费账本
        s.Children.Add(FreeTierSectionTitle("免费账本"));
        var ledger = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        ledger.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
        ledger.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int rowIdx = 0;
        void AddLedger(string k, string v)
        {
            ledger.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var kt = new TextBlock { Text = k, FontSize = UiTokens.Caption, Foreground = Brush("#8A97AD"), Margin = new Thickness(0, 4, 0, 4) };
            Grid.SetRow(kt, rowIdx);
            Grid.SetColumn(kt, 0);
            ledger.Children.Add(kt);
            var vt = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(v) || v == "—" ? "—" : v, FontSize = UiTokens.Caption, Foreground = Brush("#2A3A57"),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 4, 0, 4), LineHeight = 19,
            };
            Grid.SetRow(vt, rowIdx);
            Grid.SetColumn(vt, 1);
            ledger.Children.Add(vt);
            rowIdx++;
        }
        AddLedger("每日可领", p.Daily);
        AddLedger("每月基础", p.Monthly);
        AddLedger("过期规则", p.Expiry);
        AddLedger("签到一月", p.SignIn);
        AddLedger("新用户礼", p.NewGift);
        AddLedger("免费模型", p.FreeModelsSummary);
        s.Children.Add(ledger);

        // 免费模型与倍率
        s.Children.Add(FreeTierSectionTitle("免费模型与消耗倍率"));
        s.Children.Add(FreeTierTable(
            new[] { "模型", "倍率 / 价格", "备注" },
            p.FreeModels.Select(m => new[] { m.Name, m.Rate, m.Note }).ToList(),
            new[] { new GridLength(1.3, GridUnitType.Star), new GridLength(1.0, GridUnitType.Star), new GridLength(1.3, GridUnitType.Star) }));

        // 付费版（小块）
        s.Children.Add(FreeTierSectionTitle("付费版（参考）"));
        if (!string.IsNullOrWhiteSpace(p.PaidSummary))
        {
            s.Children.Add(new TextBlock
            {
                Text = p.PaidSummary, FontSize = UiTokens.Caption, Foreground = Brush("#5F6E8C"), TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 2), LineHeight = 19,
            });
        }
        s.Children.Add(FreeTierTable(
            new[] { "档位", "价格", "每月额度 / 说明" },
            p.PaidPlans.Select(m => new[] { m.Name, m.Price, string.IsNullOrWhiteSpace(m.Note) || m.Note == "—" ? m.Quota : m.Quota + " · " + m.Note }).ToList(),
            new[] { new GridLength(1.15, GridUnitType.Star), new GridLength(1.0, GridUnitType.Star), new GridLength(1.6, GridUnitType.Star) }));

        // 避坑
        if (!string.IsNullOrWhiteSpace(p.Caveat))
        {
            var warn = new Border
            {
                Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(12, 8, 12, 9), CornerRadius = UiTokens.RadiusMd,
                Background = Brush("#FFFFF4E0"), BorderBrush = Brush("#FFE2B3"), BorderThickness = new Thickness(1),
            };
            warn.Child = new TextBlock
            {
                Text = "避坑：" + p.Caveat, FontSize = UiTokens.Caption, Foreground = Brush("#9A5B00"),
                TextWrapping = TextWrapping.Wrap, LineHeight = 19,
            };
            s.Children.Add(warn);
        }

        // 来源
        var srcRow = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        srcRow.Children.Add(new TextBlock
        {
            Text = $"数据来源：{p.SourceName} · 核对 {AiFreeTierCatalog.UpdatedAt} · 估值口径：{p.ValueBasis}",
            FontSize = UiTokens.Micro, Foreground = Brush("#8A97AD"), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 2),
        });
        if (!string.IsNullOrWhiteSpace(p.SourceUrl))
        {
            string url = p.SourceUrl;
            var link = new TextBlock
            {
                Text = "打开官网 ↗", FontSize = UiTokens.Micro, FontWeight = FontWeights.SemiBold, Foreground = Brush("#2F6BFF"),
                Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
            };
            link.MouseEnter += (_, _) => link.TextDecorations = TextDecorations.Underline;
            link.MouseLeave += (_, _) => link.TextDecorations = null;
            link.MouseLeftButtonUp += (_, e) => { OpenFreeTierUrl(url); e.Handled = true; };
            srcRow.Children.Add(link);
        }
        s.Children.Add(srcRow);

        wrap.Child = s;
        return wrap;
    }

    private static TextBlock FreeTierSectionTitle(string text) => new()
    {
        Text = text, FontSize = UiTokens.Caption, FontWeight = FontWeights.SemiBold, Foreground = Brush("#33415E"),
        Margin = new Thickness(0, 15, 0, 0),
    };

    private static Border FreeTierScoreChip(string label, double val, double max, string? tip, bool highlight = false)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new TextBlock
        {
            Text = label + " ", FontSize = UiTokens.Micro, Foreground = highlight ? Brush("#2F6BFF") : Brush("#7F8CA6"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        sp.Children.Add(new TextBlock
        {
            Text = $"{val.ToString("0.#", CultureInfo.InvariantCulture)} / {max.ToString("0", CultureInfo.InvariantCulture)}",
            FontSize = UiTokens.Caption, FontWeight = FontWeights.SemiBold,
            Foreground = highlight ? Brush("#2F5FD0") : Brush("#33415E"), VerticalAlignment = VerticalAlignment.Center,
        });
        var chip = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = UiTokens.RadiusSm,
            Padding = new Thickness(10, 5, 10, 6), Margin = new Thickness(0, 0, 7, 7),
            Child = sp,
        };
        if (highlight) { chip.Background = Brush("#143D6FE8"); chip.BorderBrush = Brush("#80A9C1F5"); }
        else Glass(chip, "GlassSoftBrush", "GlassBorderBrush");
        if (!string.IsNullOrWhiteSpace(tip))
        {
            chip.ToolTip = new ToolTip
            {
                Style = Application.Current?.TryFindResource("CapsuleToolTip") as Style,
                Content = new TextBlock { Text = tip, FontSize = UiTokens.Caption, TextWrapping = TextWrapping.Wrap, MaxWidth = 320, LineHeight = 19 },
            };
        }
        return chip;
    }

    private static FrameworkElement FreeTierTable(string[] headers, IReadOnlyList<string[]> rows, GridLength[] widths)
    {
        var grid = new Grid { Margin = new Thickness(0, 6, 0, 2) };
        foreach (var w in widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        int r = 0;
        void AddRow(string[] cells, bool header)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int c = 0; c < cells.Length && c < widths.Length; c++)
            {
                var tb = new TextBlock
                {
                    Text = cells[c], FontSize = header ? 11 : 12.5,
                    FontWeight = header ? FontWeights.SemiBold : (c <= 1 ? FontWeights.SemiBold : FontWeights.Normal),
                    Foreground = header ? Brush("#8A97AD") : (c == 0 ? Brush("#243654") : c == 1 ? Brush("#2F6BFF") : Brush("#44546F")),
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 8, 4), LineHeight = 18,
                };
                Grid.SetRow(tb, r);
                Grid.SetColumn(tb, c);
                grid.Children.Add(tb);
            }
            r++;
        }
        AddRow(headers, true);
        if (rows.Count > 0)
        {
            var line = new Border
            {
                Height = 1, Background = Brush("#1A2B4C73"), VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 1), IsHitTestVisible = false,
            };
            Grid.SetRow(line, 0);
            Grid.SetColumn(line, 0);
            Grid.SetColumnSpan(line, widths.Length);
            grid.Children.Add(line);
        }
        foreach (var row in rows) AddRow(row, false);
        return grid;
    }

    private static void OpenFreeTierUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    // ==================== 截图校验钩子（--quota-ui-test） ====================

    internal async Task<bool> CaptureQuotaUiAsync(string outBase)
    {
        await WaitForAutoScanAsync();
        ShowPage(PageUsage);
        if (NavUsage != null) NavUsage.IsChecked = true;
        ApplyCaptureSize();
        _freeTierFilter = "all";
        _freeTierSort = "score";
        _freeTierExpandedId = null;

        AiUsageSnapshot snap;
        try
        {
            snap = await Task.Run(() => AiUsageService.Load());
            snap.NetworkQuotas = AiQuotaService.LoadCache();
            AiQuotaService.ApplyToSnapshot(snap);
        }
        catch
        {
            if (_usageSnap == null) return false;
            snap = _usageSnap;
        }
        _usageSnap = snap;
        RenderUsage(snap);
        await Task.Delay(450);
        UpdateLayout();
        CaptureRootTo(outBase);

        string dir = System.IO.Path.GetDirectoryName(outBase) ?? "";
        string stem = System.IO.Path.GetFileNameWithoutExtension(outBase);
        string ext = System.IO.Path.GetExtension(outBase);
        var sv = FindVisualChild<ScrollViewer>(PageUsage);
        if (sv == null || _freeTierBoardRoot == null) return true;

        double BoardTop()
        {
            var pt = _freeTierBoardRoot.TransformToAncestor(sv).Transform(new Point(0, 0));
            return Math.Max(0, sv.VerticalOffset + pt.Y - 16);
        }

        sv.ScrollToVerticalOffset(Math.Min(sv.ScrollableHeight, BoardTop()));
        await Task.Delay(350);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-board" + ext));

        var first = AiFreeTierCatalog.Platforms.OrderByDescending(p => p.Score).First();
        _freeTierExpandedId = first.Id;
        PopulateFreeTierList();
        await Task.Delay(250);
        UpdateLayout();
        sv.ScrollToVerticalOffset(Math.Min(sv.ScrollableHeight, BoardTop() + 170));
        await Task.Delay(350);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-detail1" + ext));

        sv.ScrollToVerticalOffset(Math.Min(sv.ScrollableHeight, BoardTop() + 700));
        await Task.Delay(350);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-detail2" + ext));

        // 展开/收起动效路径：先收起（详情淡出后重建列表），再展开（详情淡入上浮）
        ToggleFreeTierRow(first.Id);
        await Task.Delay(420);
        UpdateLayout();
        sv.ScrollToVerticalOffset(Math.Min(sv.ScrollableHeight, BoardTop() + 170));
        await Task.Delay(350);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-collapsed" + ext));

        ToggleFreeTierRow(first.Id);
        await Task.Delay(420);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-reexpanded" + ext));

        _freeTierFilter = "agent";
        _freeTierSort = "value";
        _freeTierExpandedId = null;
        RefreshFreeTierToolbar();
        PopulateFreeTierList();
        await Task.Delay(250);
        UpdateLayout();
        sv.ScrollToVerticalOffset(Math.Min(sv.ScrollableHeight, BoardTop() + 90));
        await Task.Delay(350);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-filter" + ext));
        return true;
    }
}

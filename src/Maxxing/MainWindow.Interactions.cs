using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Maxxing.Services;

namespace Maxxing;

public partial class MainWindow
{
    // ==================== 交互层统一入口（v3.3.15） ====================

    private bool _interactionReady;
    private readonly Dictionary<TextBlock, DispatcherTimer> _counterTimers = new();

    private void InitInteractionLayer()
    {
        if (_interactionReady) return;
        _interactionReady = true;
        BuildPaletteCommands();
        UpdateTimeRangePill(animate: false);
        ShowVerifyStep(0, animate: false);
        UpdateTodoProgressCard(animate: false);
    }

    // ==================== 快速指令面板（Ctrl+K） ====================

    private sealed class CommandRowRefs
    {
        public Border Row = null!;
        public Border Accent = null!;
        public Border IconHost = null!;
        public TextBlock Icon = null!;
        public TextBlock Title = null!;
        public TextBlock Subtitle = null!;
    }

    private List<PaletteCommand> _paletteCommands = new();
    private List<PaletteCommand> _commandFiltered = new();
    private readonly List<CommandRowRefs> _commandRows = new();
    private int _commandSelected;
    private bool _paletteOpen;
    private bool _paletteRendering;
    private int _paletteToken;
    private IInputElement? _palettePreviousFocus;

    private void BuildPaletteCommands()
    {
        _paletteCommands = new List<PaletteCommand>
        {
            new("nav:overview", "总览", "查看可更新数量与核验流程", "\uE80F", "overview home summary 总览 首页 概览", "Ctrl+1"),
            new("nav:verified", "可更新", "查看已核验、确认有更新的软件", "\uE896", "update verified upgrades apps 可更新 更新", "Ctrl+2"),
            new("nav:uncertain", "待确认", "查看需要人工判断的条目", "\uE7BA", "uncertain pending review 待确认 人工", "Ctrl+3"),
            new("nav:intercepted", "已拦截误报", "查看被拦下的误报和原因", "\uE733", "intercepted false positive blocked 已拦截 误报 拦截", "Ctrl+4"),
            new("nav:history", "更新记录", "查看本机更新历史", "\uE81C", "history log records 更新记录 历史", "Ctrl+5"),
            new("nav:green", "绿色版", "识别独立目录与便携软件", "\uE7B8", "portable green standalone 绿色版 便携", "Ctrl+6"),
            new("nav:picks", "软件推荐", "挑选好用的小工具", "\uE734", "picks recommend apps 软件推荐 推荐 应用", "Ctrl+7"),
            new("nav:battery", "外设电量", "查看键盘、鼠标、耳机剩余电量", "\uE83F", "battery peripherals mouse keyboard headset 外设 电量 鼠标 键盘 耳机", "Ctrl+8"),
            new("nav:todo", "待办记事", "快速记下今天要做的事", "\uE9D5", "todo tasks notes 待办 记事 任务 清单", "Ctrl+T"),
            new("nav:release", "解除占用", "查找并结束占用文件的进程", "\uE72E", "release unlock file lock 解除占用 占用 解锁", "Ctrl+9"),
            new("nav:layout", "桌面布局", "保存和恢复桌面图标位置", "\uE8FD", "layout desktop icons 桌面布局 图标 位置", ""),
            new("nav:usage", "AI 额度", "查看豆包、DeepSeek 等平台额度", "\uE9D2", "ai quota token usage 额度 token 豆包 deepseek codex gemini", ""),
            new("nav:timeuse", "使用时长", "查看前台应用使用时间", "\uE823", "time usage screen time 使用时长 时长 统计 应用", ""),
            new("nav:settings", "设置", "外观、启动、胶囊与自动化选项", "\uE713", "settings preferences appearance 设置 外观 启动 选项", "Ctrl+0"),
            new("nav:about", "关于", "版本信息与项目说明", "\uE946", "about version info 关于 版本 信息", ""),
        };
        AddAction("act:rescan", "重新扫描本机软件", "重新核对已安装版本与 winget 清单", "\uE72C", "rescan scan refresh update 重新扫描 扫描 刷新 检查 更新", "F5");
        AddAction("act:new-todo", "写一条待办", "跳到待办页并聚焦快速输入框", "\uE710", "new todo add task write 新建 添加 写 待办 记事", "");
        AddAction("act:battery-refresh", "刷新外设电量", "重新读取鼠标、键盘和耳机电量", "\uE895", "battery refresh peripheral 刷新 电量 外设 鼠标 键盘 耳机", "");
        AddAction("act:usage-refresh", "刷新 AI 额度", "重新拉取各平台额度数据", "\uE72C", "quota refresh ai 刷新 额度 平台", "");
        AddAction("act:shortcuts", "查看快捷键说明", "查看窗口内可用的快捷键", "\uE765", "shortcut keyboard help 快捷键 帮助 说明", "F1");
    }

    private void AddAction(string id, string title, string subtitle, string glyph, string keywords, string shortcut)
        => _paletteCommands.Add(new PaletteCommand(id, title, subtitle, glyph, keywords, shortcut));

    private void CommandPaletteChip_Click(object sender, RoutedEventArgs e) => OpenCommandPalette();

    private void OpenCommandPalette()
    {
        if (CommandPaletteOverlay == null || _paletteOpen) return;
        if (UpdateOverlay?.Visibility == Visibility.Visible || ReleaseOverlay?.Visibility == Visibility.Visible) return;
        if (ScanOverlay?.Visibility == Visibility.Visible) return;
        _paletteOpen = true;
        _paletteToken++;
        _palettePreviousFocus = Keyboard.FocusedElement;
        BuildPaletteCommands();
        _paletteRendering = true;
        TxtCommandSearch.Text = "";
        if (CommandSearchPlaceholder != null) CommandSearchPlaceholder.Visibility = Visibility.Visible;
        _paletteRendering = false;
        _commandSelected = 0;
        CommandPaletteOverlay.Visibility = Visibility.Visible;
        CommandPaletteOverlay.Opacity = 0;
        CommandPaletteOverlay.IsHitTestVisible = true;
        RefreshCommandList();
        int token = _paletteToken;
        CommandPaletteOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        if (CommandPaletteScale != null)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            CommandPaletteScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease });
            CommandPaletteScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease });
        }
        if (CommandPaletteShift != null)
            CommandPaletteShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(170)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_paletteOpen || token != _paletteToken || TxtCommandSearch == null) return;
            TxtCommandSearch.Focus();
            TxtCommandSearch.SelectAll();
        }), DispatcherPriority.Input);
    }

    private void CloseCommandPalette()
    {
        if (!_paletteOpen || CommandPaletteOverlay == null) return;
        _paletteOpen = false;
        int token = ++_paletteToken;
        CommandPaletteOverlay.IsHitTestVisible = false;
        var fade = new DoubleAnimation(CommandPaletteOverlay.Opacity, 0, TimeSpan.FromMilliseconds(95));
        fade.Completed += (_, _) =>
        {
            if (token == _paletteToken && !_paletteOpen && CommandPaletteOverlay != null)
                CommandPaletteOverlay.Visibility = Visibility.Collapsed;
        };
        CommandPaletteOverlay.BeginAnimation(OpacityProperty, fade);
        if (CommandPaletteScale != null)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            CommandPaletteScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 0.98, TimeSpan.FromMilliseconds(95)) { EasingFunction = ease });
            CommandPaletteScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 0.98, TimeSpan.FromMilliseconds(95)) { EasingFunction = ease });
        }
        if (CommandPaletteShift != null)
            CommandPaletteShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, 5, TimeSpan.FromMilliseconds(95)));
        var previous = _palettePreviousFocus;
        _palettePreviousFocus = null;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_paletteOpen && previous is UIElement ue && ue.IsVisible && ue.IsEnabled)
            {
                try { ue.Focus(); } catch { }
            }
        }), DispatcherPriority.Input);
    }

    private void ToggleCommandPalette()
    {
        if (_paletteOpen) CloseCommandPalette();
        else OpenCommandPalette();
    }

    private void CommandPaletteBackdrop_MouseDown(object sender, MouseButtonEventArgs e) => CloseCommandPalette();

    private void CommandPaletteCard_MouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void TxtCommandSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (CommandSearchPlaceholder != null)
            CommandSearchPlaceholder.Visibility = string.IsNullOrEmpty(TxtCommandSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (_paletteRendering) return;
        RefreshCommandList();
    }

    private void RefreshCommandList()
    {
        if (CommandListPanel == null) return;
        string query = TxtCommandSearch?.Text ?? "";
        _commandFiltered = CommandSearch.Filter(_paletteCommands, query, c => c.Title, c => c.Keywords + " " + c.Subtitle);
        _commandSelected = _commandFiltered.Count == 0 ? -1 : Math.Clamp(_commandSelected, 0, _commandFiltered.Count - 1);
        _commandRows.Clear();
        CommandListPanel.Children.Clear();

        if (_commandFiltered.Count == 0)
        {
            CommandListPanel.Children.Add(new TextBlock
            {
                Text = "没有匹配的页面或操作，换个词试试。",
                FontSize = UiTokens.Body,
                Foreground = Brush("#7F8CA6"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 30, 0, 30),
            });
            if (TxtCommandCount != null) TxtCommandCount.Text = $"0 / {_paletteCommands.Count}";
            return;
        }

        for (int i = 0; i < _commandFiltered.Count; i++)
        {
            var cmd = _commandFiltered[i];
            var row = new Border
            {
                CornerRadius = UiTokens.RadiusMd,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 2, 0, 2),
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                Tag = i,
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var accent = new Border { Width = 3, Height = 24, CornerRadius = new CornerRadius(1.5), Background = Brush("#2F6BFF"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(-9, 0, 0, 0), Opacity = 0 };
            grid.Children.Add(accent);

            var iconHost = new Border { Width = 32, Height = 32, CornerRadius = UiTokens.RadiusMd, Background = Brush("#EEF3FC"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            var icon = new TextBlock { Text = cmd.Glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = UiTokens.Body, Foreground = Brush("#5F6E8C"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            iconHost.Child = icon;
            Grid.SetColumn(iconHost, 0);
            grid.Children.Add(iconHost);

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 10, 0) };
            var title = new TextBlock { Text = cmd.Title, FontSize = UiTokens.Body, FontWeight = FontWeights.SemiBold, Foreground = Brush("#1B2740"), TextTrimming = TextTrimming.CharacterEllipsis };
            var subtitle = new TextBlock { Text = cmd.Subtitle, FontSize = UiTokens.Micro, Foreground = Brush("#7F8CA6"), Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            textStack.Children.Add(title);
            textStack.Children.Add(subtitle);
            Grid.SetColumn(textStack, 1);
            grid.Children.Add(textStack);

            if (!string.IsNullOrEmpty(cmd.Shortcut))
            {
                var keyBadge = new Border { Background = Brush("#EEF3FC"), CornerRadius = UiTokens.RadiusSm, Padding = new Thickness(8, 3, 8, 3), VerticalAlignment = VerticalAlignment.Center };
                keyBadge.Child = new TextBlock { Text = cmd.Shortcut, FontSize = UiTokens.Micro, FontWeight = FontWeights.SemiBold, Foreground = Brush("#6F7E9A"), FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI") };
                Grid.SetColumn(keyBadge, 2);
                grid.Children.Add(keyBadge);
            }

            row.Child = grid;
            int rowIndex = i;
            row.MouseEnter += (_, _) =>
            {
                if (_paletteOpen && rowIndex >= 0 && rowIndex < _commandFiltered.Count)
                {
                    _commandSelected = rowIndex;
                    ApplyCommandSelectionVisuals();
                }
            };
            row.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                if (rowIndex >= 0 && rowIndex < _commandFiltered.Count)
                {
                    _commandSelected = rowIndex;
                    ExecuteSelectedCommand();
                }
            };
            _commandRows.Add(new CommandRowRefs { Row = row, Accent = accent, IconHost = iconHost, Icon = icon, Title = title, Subtitle = subtitle });
            CommandListPanel.Children.Add(row);
        }
        if (TxtCommandCount != null) TxtCommandCount.Text = $"{_commandFiltered.Count} / {_paletteCommands.Count}";
        ApplyCommandSelectionVisuals();
        ScrollSelectedCommandIntoView();
    }

    private void ApplyCommandSelectionVisuals()
    {
        for (int i = 0; i < _commandRows.Count; i++)
        {
            var r = _commandRows[i];
            bool sel = i == _commandSelected;
            r.Row.Background = sel ? Brush("#EAF1FF") : Brushes.Transparent;
            r.Row.BorderBrush = sel ? Brush("#B9CFFA") : Brushes.Transparent;
            r.Accent.Opacity = sel ? 1 : 0;
            r.IconHost.Background = sel ? Brush("#DCE9FF") : Brush("#EEF3FC");
            r.Icon.Foreground = sel ? Brush("#1E52D6") : Brush("#5F6E8C");
            r.Title.Foreground = sel ? Brush("#1E52D6") : Brush("#1B2740");
            r.Subtitle.Foreground = sel ? Brush("#476596") : Brush("#7F8CA6");
        }
    }

    private void ScrollSelectedCommandIntoView()
    {
        if (_commandSelected < 0 || _commandSelected >= _commandRows.Count) return;
        try { _commandRows[_commandSelected].Row.BringIntoView(); } catch { }
    }

    private void MoveCommandSelection(int delta)
    {
        if (_commandFiltered.Count == 0) return;
        int n = _commandFiltered.Count;
        _commandSelected = ((_commandSelected < 0 ? 0 : _commandSelected) + delta + n) % n;
        ApplyCommandSelectionVisuals();
        ScrollSelectedCommandIntoView();
    }

    private bool HandleCommandPaletteKey(Key key)
    {
        if (!_paletteOpen) return false;
        if (key == Key.Escape) { CloseCommandPalette(); return true; }
        if (key == Key.Down) { MoveCommandSelection(1); return true; }
        if (key == Key.Up) { MoveCommandSelection(-1); return true; }
        if (key == Key.Enter) { ExecuteSelectedCommand(); return true; }
        return false;
    }

    private void ExecuteSelectedCommand()
    {
        if (_commandSelected < 0 || _commandSelected >= _commandFiltered.Count) return;
        var cmd = _commandFiltered[_commandSelected];
        CloseCommandPalette();
        ExecutePaletteCommand(cmd.Id);
    }

    private void ExecutePaletteCommand(string id)
    {
        if (id.StartsWith("nav:", StringComparison.Ordinal))
        {
            RadioButton? target = id switch
            {
                "nav:overview" => NavOverview,
                "nav:verified" => NavVerified,
                "nav:uncertain" => NavUncertain,
                "nav:intercepted" => NavIntercepted,
                "nav:history" => NavHistory,
                "nav:green" => NavGreen,
                "nav:picks" => NavPicks,
                "nav:battery" => NavBattery,
                "nav:todo" => NavTodo,
                "nav:release" => NavRelease,
                "nav:layout" => NavLayout,
                "nav:usage" => NavUsage,
                "nav:timeuse" => NavTimeUse,
                "nav:settings" => NavSettings,
                "nav:about" => NavAbout,
                _ => null,
            };
            if (target != null) target.IsChecked = true;
            return;
        }
        switch (id)
        {
            case "act:rescan":
                if (!_isScanning && !_isUpdating) _ = RescanAsync(notifyCompletion: true);
                break;
            case "act:new-todo":
                NavTodo.IsChecked = true;
                Dispatcher.BeginInvoke(new Action(FocusTodoQuickAdd), DispatcherPriority.Input);
                break;
            case "act:battery-refresh":
                NavBattery.IsChecked = true;
                BatteryRefresh_Click(this, new RoutedEventArgs());
                break;
            case "act:usage-refresh":
                NavUsage.IsChecked = true;
                RefreshUsageData(silent: false);
                break;
            case "act:shortcuts":
                ShowShortcutHelp();
                break;
        }
    }

    // ==================== 使用时长：滑动选项指示器 ====================

    private void UpdateTimeRangePill(bool animate)
    {
        if (TimeRangePillShift == null) return;
        int index = TimeRangeWeek?.IsChecked == true ? 1 : (TimeRangeAll?.IsChecked == true ? 2 : 0);
        double target = index * 64;
        if (!animate || !IsLoaded)
        {
            TimeRangePillShift.BeginAnimation(TranslateTransform.XProperty, null);
            TimeRangePillShift.X = target;
            return;
        }
        double from = TimeRangePillShift.X;
        if (Math.Abs(from - target) < 0.5) return;
        TimeRangePillShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(190))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
    }

    // ==================== 总览：核验流程演示（灵感：REA / Craft Anything） ====================

    private static readonly (string Title, string Desc, string Example, string Glyph, string Accent, string Soft)[] VerifySteps =
    {
        ("第一步 · 先读两份清单，取并集",
            "同时读取 winget upgrade 和 winget list，把 upgrade 里没列出的已安装软件也补进来，避免漏掉可更新项。",
            "upgrade ∪ list → 待比对条目",
            "\uE8A5", "#2F6BFF", "#E8F0FF"),
        ("第二步 · 再查本机真实版本",
            "先查应用自己的版本信息（热更新状态、应用清单、版本目录），再查主程序文件和注册表——以本机实际安装的版本为准。",
            "应用自己的版本信息 → 1.21.1",
            "\uE721", "#6B5CE7", "#EEEAFE"),
        ("第三步 · 回查仓库，拦截误报",
            "查 winget 仓库里的最新版本、发布日期和安装包 SHA256。版本相同或本机更高就标成误报并拦截；绿色版单独识别，不交给 winget 自动更新。",
            "1.21.2 > 1.21.1 → 已核验 · 可更新",
            "\uE930", "#0E8F63", "#E2F6EE"),
    };

    private int _verifyStepIndex;
    private bool _verifyAutoOn;
    private DispatcherTimer? _verifyAutoTimer;
    private bool _verifyAutoAdvancing;

    private void VerifyStep_Checked(object sender, RoutedEventArgs e)
    {
        if (!_interactionReady) return;
        int idx = ReferenceEquals(sender, VerifyStepLocal) ? 1 : (ReferenceEquals(sender, VerifyStepRepo) ? 2 : 0);
        ShowVerifyStep(idx, animate: !_verifyAutoAdvancing && IsLoaded);
    }

    private void VerifyStep_Click(object sender, RoutedEventArgs e)
    {
        if (_verifyAutoOn)
        {
            _verifyAutoOn = false;
            StopVerifyAutoTimer();
            UpdateVerifyAutoUi();
        }
    }

    private void ShowVerifyStep(int index, bool animate)
    {
        index = Math.Clamp(index, 0, VerifySteps.Length - 1);
        _verifyStepIndex = index;
        var step = VerifySteps[index];
        if (TxtVerifyStepTitle != null) TxtVerifyStepTitle.Text = step.Title;
        if (TxtVerifyStepDesc != null) TxtVerifyStepDesc.Text = step.Desc;
        if (TxtVerifyStepExample != null) TxtVerifyStepExample.Text = step.Example;
        if (TxtVerifyStepIndex != null) TxtVerifyStepIndex.Text = $"0{index + 1} / 0{VerifySteps.Length}";
        if (VerifyDetailIcon != null)
        {
            VerifyDetailIcon.Text = step.Glyph;
            VerifyDetailIcon.Foreground = Brush(step.Accent);
        }
        if (VerifyDetailIconHost != null) VerifyDetailIconHost.Background = Brush(step.Soft);
        if (TxtVerifyStepExample != null)
        {
            // 让示例文字像代码片段一样出现在浅色胶囊里
            if (TxtVerifyStepExample.Parent is Border chip)
            {
                chip.Background = Brush(step.Soft);
                chip.BorderBrush = Brush(step.Accent);
            }
        }
        if (VerifyDetailCard == null) return;
        if (!animate || !IsLoaded)
        {
            VerifyDetailCard.BeginAnimation(OpacityProperty, null);
            VerifyDetailCard.Opacity = 1;
            VerifyDetailShift?.BeginAnimation(TranslateTransform.YProperty, null);
            if (VerifyDetailShift != null) VerifyDetailShift.Y = 0;
            return;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        VerifyDetailCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0.3, 1, TimeSpan.FromMilliseconds(170)));
        if (VerifyDetailShift != null)
            VerifyDetailShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(7, 0, TimeSpan.FromMilliseconds(190)) { EasingFunction = ease });
        if (VerifyDetailIconHost != null)
        {
            var scale = VerifyDetailIconHost.RenderTransform as ScaleTransform;
            if (scale != null)
            {
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.88, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.88, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            }
        }
    }

    private void BtnVerifyAuto_Click(object sender, RoutedEventArgs e)
    {
        _verifyAutoOn = !_verifyAutoOn;
        if (_verifyAutoOn)
        {
            _verifyAutoTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(3000) };
            _verifyAutoTimer.Tick -= VerifyAutoTimer_Tick;
            _verifyAutoTimer.Tick += VerifyAutoTimer_Tick;
            _verifyAutoTimer.Start();
            AdvanceVerifyAutoStep();
        }
        else StopVerifyAutoTimer();
        UpdateVerifyAutoUi();
    }

    private void StopVerifyAutoTimer()
    {
        if (_verifyAutoTimer != null) _verifyAutoTimer.Stop();
        UpdateVerifyAutoUi();
    }

    private void UpdateVerifyAutoUi()
    {
        if (TxtVerifyAutoLabel != null) TxtVerifyAutoLabel.Text = _verifyAutoOn ? "停止演示" : "自动演示";
        if (BtnVerifyAuto != null)
        {
            BtnVerifyAuto.Background = _verifyAutoOn ? Brush("#E8F0FF") : Brush("#F5F8FE");
            BtnVerifyAuto.BorderBrush = _verifyAutoOn ? Brush("#B9CFFA") : Brush("#DCE5F4");
        }
    }

    private void VerifyAutoTimer_Tick(object? sender, EventArgs e)
    {
        if (!_verifyAutoOn) { StopVerifyAutoTimer(); return; }
        if (PageOverview?.Visibility != Visibility.Visible) return;
        AdvanceVerifyAutoStep();
    }

    private void AdvanceVerifyAutoStep()
    {
        int next = (_verifyStepIndex + 1) % VerifySteps.Length;
        _verifyAutoAdvancing = true;
        if (next == 0) VerifyStepRead.IsChecked = true;
        else if (next == 1) VerifyStepLocal.IsChecked = true;
        else VerifyStepRepo.IsChecked = true;
        _verifyAutoAdvancing = false;
        ShowVerifyStep(next, animate: true);
    }

    // ==================== 总览：扫描完成动效与数字滚动 ====================

    private int _shownVerified = -1;
    private int _shownUncertain = -1;
    private int _shownIntercepted = -1;
    private int _shownPortable = -1;
    private int _shownInstalled = -1;

    private void UpdateOverviewStatsAnimated(int verified, int uncertain, int intercepted, int portable, int installed)
    {
        bool changed = verified != _shownVerified || uncertain != _shownUncertain || intercepted != _shownIntercepted
                       || portable != _shownPortable || installed != _shownInstalled;
        bool animate = _interactionReady && changed && IsLoaded;
        int oldVerified = _shownVerified;
        int oldUncertain = _shownUncertain;
        int oldIntercepted = _shownIntercepted;
        int oldPortable = _shownPortable;
        int oldInstalled = _shownInstalled;
        if (TxtHeroNumber != null)
        {
            if (!animate) TxtHeroNumber.Text = verified.ToString(CultureInfo.InvariantCulture);
            else AnimateCounterText(TxtHeroNumber, oldVerified < 0 ? 0 : oldVerified, verified, 560);
        }
        _shownVerified = verified;
        SetCounterText(TxtStatVerified, oldVerified, verified, animate);
        SetCounterText(TxtStatUncertain, oldUncertain, uncertain, animate);
        SetCounterText(TxtStatIntercepted, oldIntercepted, intercepted, animate);
        SetCounterText(TxtStatPortable, oldPortable, portable, animate);
        if (TxtStatInstalled != null)
        {
            if (!animate) TxtStatInstalled.Text = installed.ToString(CultureInfo.InvariantCulture);
            else AnimateCounterText(TxtStatInstalled, oldInstalled < 0 ? 0 : oldInstalled, installed, 500);
        }
        _shownUncertain = uncertain;
        _shownIntercepted = intercepted;
        _shownPortable = portable;
        _shownInstalled = installed;
    }

    private void SetCounterText(TextBlock? tb, int fromValue, int target, bool animate)
    {
        if (tb == null) return;
        if (!animate)
        {
            StopCounterTimer(tb);
            tb.Text = target.ToString(CultureInfo.InvariantCulture);
            return;
        }
        AnimateCounterText(tb, fromValue < 0 ? 0 : fromValue, target, 520);
    }

    private void AnimateCounterText(TextBlock tb, int from, int to, int durationMs)
    {
        StopCounterTimer(tb);
        if (from == to)
        {
            tb.Text = to.ToString(CultureInfo.InvariantCulture);
            return;
        }
        var sw = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            double p = Math.Clamp(sw.Elapsed.TotalMilliseconds / durationMs, 0, 1);
            double eased = 1 - Math.Pow(1 - p, 3);
            int val = (int)Math.Round(from + (to - from) * eased);
            tb.Text = val.ToString(CultureInfo.InvariantCulture);
            if (p >= 1)
            {
                tb.Text = to.ToString(CultureInfo.InvariantCulture);
                timer.Stop();
                _counterTimers.Remove(tb);
            }
        };
        _counterTimers[tb] = timer;
        timer.Start();
    }

    private void StopCounterTimer(TextBlock tb)
    {
        if (_counterTimers.TryGetValue(tb, out var existing))
        {
            existing.Stop();
            _counterTimers.Remove(tb);
        }
    }

    private void PlayOverviewScanCelebration()
    {
        if (PageOverview?.Visibility != Visibility.Visible || WindowState == WindowState.Minimized) return;
        if (HeroPulseRing == null || HeroPulseScale == null) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        HeroPulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.72, 1.18, TimeSpan.FromMilliseconds(620)) { EasingFunction = ease });
        HeroPulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.72, 1.18, TimeSpan.FromMilliseconds(620)) { EasingFunction = ease });
        var keys = new DoubleAnimationUsingKeyFrames();
        keys.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(0))));
        keys.KeyFrames.Add(new EasingDoubleKeyFrame(0.55, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(70))));
        keys.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(680))));
        HeroPulseRing.BeginAnimation(OpacityProperty, keys);
        // 四张统计卡依次弹一下，像流水线逐项确认
        var cards = new[] { TxtStatVerified, TxtStatUncertain, TxtStatIntercepted, TxtStatPortable };
        for (int i = 0; i < cards.Length; i++)
        {
            if (cards[i]?.Parent is not FrameworkElement parent) continue;
            if (parent.RenderTransform is not ScaleTransform st)
            {
                st = new ScaleTransform(1, 1);
                parent.RenderTransform = st;
                parent.RenderTransformOrigin = new Point(0.5, 0.5);
            }
            var delay = TimeSpan.FromMilliseconds(60 + i * 55);
            var pop = new DoubleAnimationUsingKeyFrames { BeginTime = delay };
            pop.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.045, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(110))));
            pop.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(280))));
            st.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, pop.Clone());
        }
    }

    // ==================== 待办：今日进度环与完成粒子 ====================

    private double _todoProgressShown = -1;
    private double _todoProgressTarget;
    private double _todoProgressAnimFrom;
    private DispatcherTimer? _todoProgressAnimTimer;

    /// <summary>由 RenderTodoAll 调用；也会在首次加载时把进度环从 0 滚到当前值。</summary>
    private void UpdateTodoProgressCard(bool animate = true)
    {
        if (TxtTodoProgressLine == null || TodoProgressArc == null || PageTodo == null) return;
        var snap = TodoRhythm.TodayProgress(_todoData, DateTime.Now);
        if (TxtTodoProgressTitle != null)
            TxtTodoProgressTitle.Text = snap.Total == 0 ? "今天还没有任务" : (snap.AllDone ? "今日清单清零" : (snap.Done == 0 ? "今天慢慢来" : "今天进行中"));
        TxtTodoProgressLine.Text = snap.Total == 0 ? "0 / 0" : $"{snap.Done} / {snap.Total} 已完成";
        if (TxtTodoProgressSub != null)
            TxtTodoProgressSub.Text = snap.Total == 0 ? "记一笔，给今天一点节奏"
                : (snap.AllDone ? "漂亮，剩下的时间留给自己"
                : (snap.Done == 0 ? "先挑一件最小的事开始" : $"还剩 {snap.Total - snap.Done} 项，按自己的节奏来"));
        var accent = snap.AllDone ? Brush("#0E8F63") : Brush("#2F6BFF");
        TodoProgressArc.Stroke = accent;
        if (TxtTodoProgressPct != null) TxtTodoProgressPct.Foreground = accent;

        double from = _todoProgressShown < 0 ? 0 : GetCurrentTodoProgressFraction();
        _todoProgressTarget = snap.Fraction;
        _todoProgressShown = snap.Fraction;
        if (!animate || !IsLoaded || Math.Abs(from - snap.Fraction) < 0.002)
        {
            StopTodoProgressAnimation();
            UpdateTodoProgressArc(snap.Fraction);
            return;
        }
        _todoProgressAnimFrom = from;
        _todoProgressAnimTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _todoProgressAnimTimer.Stop();
        _todoProgressAnimTimer.Tick -= TodoProgressAnimTimer_Tick;
        _todoProgressAnimTimer.Tick += TodoProgressAnimTimer_Tick;
        _todoProgressAnimTimer.Tag = Stopwatch.StartNew();
        _todoProgressAnimTimer.Start();
    }

    private void StopTodoProgressAnimation()
    {
        if (_todoProgressAnimTimer != null) _todoProgressAnimTimer.Stop();
    }

    private double GetCurrentTodoProgressFraction()
    {
        if (_todoProgressAnimTimer == null || !_todoProgressAnimTimer.IsEnabled || _todoProgressAnimTimer.Tag is not Stopwatch sw)
            return _todoProgressShown;
        double p = Math.Clamp(sw.Elapsed.TotalMilliseconds / 460.0, 0, 1);
        double eased = 1 - Math.Pow(1 - p, 3);
        return _todoProgressAnimFrom + (_todoProgressTarget - _todoProgressAnimFrom) * eased;
    }

    private void TodoProgressAnimTimer_Tick(object? sender, EventArgs e)
    {
        if (_todoProgressAnimTimer?.Tag is not Stopwatch sw)
        {
            StopTodoProgressAnimation();
            UpdateTodoProgressArc(_todoProgressTarget);
            return;
        }
        double p = Math.Clamp(sw.Elapsed.TotalMilliseconds / 460.0, 0, 1);
        double eased = 1 - Math.Pow(1 - p, 3);
        double cur = _todoProgressAnimFrom + (_todoProgressTarget - _todoProgressAnimFrom) * eased;
        UpdateTodoProgressArc(cur);
        if (p >= 1)
        {
            StopTodoProgressAnimation();
            UpdateTodoProgressArc(_todoProgressTarget);
        }
    }

    private void UpdateTodoProgressArc(double fraction)
    {
        if (TodoProgressArc == null) return;
        fraction = Math.Clamp(fraction, 0, 1);
        if (TxtTodoProgressPct != null)
            TxtTodoProgressPct.Text = fraction <= 0.0005 ? "0%" : $"{Math.Round(fraction * 100)}%";
        if (fraction <= 0.0005)
        {
            TodoProgressArc.Data = Geometry.Empty;
            return;
        }
        const double cx = 28, cy = 28, r = 21;
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            var start = new Point(cx, cy - r);
            ctx.BeginFigure(start, isFilled: false, isClosed: false);
            if (fraction >= 0.999)
            {
                var bottom = new Point(cx, cy + r);
                ctx.ArcTo(bottom, new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
                ctx.ArcTo(start, new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
            }
            else
            {
                double angle = -Math.PI / 2 + fraction * Math.PI * 2;
                var end = new Point(cx + r * Math.Cos(angle), cy + r * Math.Sin(angle));
                ctx.ArcTo(end, new Size(r, r), 0, fraction > 0.5, SweepDirection.Clockwise, true, false);
            }
        }
        geo.Freeze();
        TodoProgressArc.Data = geo;
    }

    /// <summary>勾选完成待办时在勾选位置撒一小簇粒子；全部清空时再落一层彩纸。</summary>
    private void PlayTodoCompletionFx(Point? origin, bool celebrateAllDone)
    {
        if (TodoFxLayer == null || PageTodo?.Visibility != Visibility.Visible) return;
        double w = TodoFxLayer.ActualWidth;
        double h = TodoFxLayer.ActualHeight;
        if (w < 20 || h < 20) return;

        Point center = origin ?? new Point(w * 0.55, h * 0.32);
        center = new Point(Math.Clamp(center.X, 18, w - 18), Math.Clamp(center.Y, 18, h - 18));

        // 中心扩散环
        var ring = new Ellipse
        {
            Width = 22,
            Height = 22,
            Stroke = Brush("#2F6BFF"),
            StrokeThickness = 2.2,
            Opacity = 0.8,
            IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(0.5, 0.5),
        };
        Canvas.SetLeft(ring, center.X - 11);
        Canvas.SetTop(ring, center.Y - 11);
        TodoFxLayer.Children.Add(ring);
        var ringScale = (ScaleTransform)ring.RenderTransform;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ringScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.5, 2.6, TimeSpan.FromMilliseconds(560)) { EasingFunction = ease });
        ringScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.5, 2.6, TimeSpan.FromMilliseconds(560)) { EasingFunction = ease });
        var ringFade = new DoubleAnimation(0.8, 0, TimeSpan.FromMilliseconds(520)) { BeginTime = TimeSpan.FromMilliseconds(60) };
        ringFade.Completed += (_, _) => { try { TodoFxLayer.Children.Remove(ring); } catch { } };
        ring.BeginAnimation(OpacityProperty, ringFade);

        // 小粒子
        string[] colors = { "#2F6BFF", "#6B5CE7", "#18A47A", "#F0A03C", "#E0567A", "#3BA7D8" };
        int count = 12;
        for (int i = 0; i < count; i++)
        {
            double size = 4.5 + (i % 4) * 1.1;
            var dot = new Ellipse
            {
                Width = size,
                Height = size,
                Fill = Brush(colors[i % colors.Length]),
                Opacity = 1,
                IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(1, 1),
            };
            Canvas.SetLeft(dot, center.X - size / 2);
            Canvas.SetTop(dot, center.Y - size / 2);
            TodoFxLayer.Children.Add(dot);
            double angle = (Math.PI * 2 * i / count) + (i % 3) * 0.14 - 0.2;
            double dist = 34 + (i % 5) * 7;
            double dx = Math.Cos(angle) * dist;
            double dy = Math.Sin(angle) * dist - 10;
            var dur = TimeSpan.FromMilliseconds(460 + (i % 3) * 70);
            dot.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(center.X - size / 2, center.X - size / 2 + dx, dur) { EasingFunction = ease });
            dot.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(center.Y - size / 2, center.Y - size / 2 + dy, dur) { EasingFunction = ease });
            var sc = (ScaleTransform)dot.RenderTransform;
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 0.25, dur));
            sc.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 0.25, dur));
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(300)) { BeginTime = TimeSpan.FromMilliseconds(180) };
            fade.Completed += (_, _) => { try { TodoFxLayer.Children.Remove(dot); } catch { } };
            dot.BeginAnimation(OpacityProperty, fade);
        }

        if (celebrateAllDone)
        {
            // 顶部落下的彩纸，给「今日清零」一点仪式感
            string[] paperColors = { "#2F6BFF", "#6B5CE7", "#18A47A", "#F3B33D", "#E0567A", "#45B6E8", "#FF8A65" };
            var rnd = new Random();
            for (int i = 0; i < 30; i++)
            {
                double pw = 5 + rnd.NextDouble() * 4;
                double ph = 8 + rnd.NextDouble() * 7;
                var paper = new Border
                {
                    Width = pw,
                    Height = ph,
                    CornerRadius = new CornerRadius(1.5),
                    Background = Brush(paperColors[i % paperColors.Length]),
                    Opacity = 0,
                    IsHitTestVisible = false,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = new RotateTransform(rnd.Next(-30, 30)),
                };
                double startX = w * (0.12 + rnd.NextDouble() * 0.76);
                double startY = -18 - rnd.NextDouble() * 30;
                double endY = h * (0.45 + rnd.NextDouble() * 0.42);
                double driftX = rnd.Next(-45, 46);
                Canvas.SetLeft(paper, startX);
                Canvas.SetTop(paper, startY);
                TodoFxLayer.Children.Add(paper);
                var delay = TimeSpan.FromMilliseconds(rnd.Next(0, 160));
                var dur = TimeSpan.FromMilliseconds(1000 + rnd.Next(0, 420));
                var fall = new DoubleAnimation(startY, endY, dur)
                {
                    BeginTime = delay,
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
                };
                fall.Completed += (_, _) => { try { TodoFxLayer.Children.Remove(paper); } catch { } };
                paper.BeginAnimation(Canvas.TopProperty, fall);
                paper.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(startX, startX + driftX, dur) { BeginTime = delay });
                var rot = (RotateTransform)paper.RenderTransform;
                double spin = (i % 2 == 0 ? 1 : -1) * (360 + rnd.Next(0, 300));
                rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(rot.Angle, rot.Angle + spin, dur) { BeginTime = delay });
                var paperFade = new DoubleAnimationUsingKeyFrames { BeginTime = delay };
                paperFade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                paperFade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(70))));
                paperFade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(dur - TimeSpan.FromMilliseconds(220))));
                paperFade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(dur)));
                paper.BeginAnimation(OpacityProperty, paperFade);
            }
        }
    }

    internal async Task<bool> CaptureInteractionsUiAsync(string outBase)
    {
        await WaitForAutoScanAsync();
        ApplyCaptureSize();
        if (NavOverview != null) NavOverview.IsChecked = true;
        ShowPage(PageOverview);
        await Task.Delay(600);
        UpdateLayout();
        CaptureRootTo(outBase);
        string dir = System.IO.Path.GetDirectoryName(outBase) ?? "";
        string stem = System.IO.Path.GetFileNameWithoutExtension(outBase);
        string ext = System.IO.Path.GetExtension(outBase);
        await RescanAsync();
        await Task.Delay(700);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-scanned" + ext));
        if (VerifyStepLocal != null) VerifyStepLocal.IsChecked = true;
        await Task.Delay(380);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-verify-local" + ext));
        OpenCommandPalette();
        await Task.Delay(320);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-palette" + ext));
        bool paletteExecuted = false;
        if (TxtCommandSearch != null)
        {
            TxtCommandSearch.Text = "todo";
            RefreshCommandList();
        }
        await Task.Delay(220);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-palette-search" + ext));
        if (_commandFiltered.Count > 0 && _commandFiltered[0].Id == "nav:todo")
        {
            ExecuteSelectedCommand();
            await Task.Delay(220);
            paletteExecuted = CommandPaletteOverlay.Visibility != Visibility.Visible && NavTodo?.IsChecked == true;
        }
        if (!paletteExecuted) CloseCommandPalette();
        if (NavTodo != null) NavTodo.IsChecked = true;
        ShowPage(PageTodo);
        await Task.Delay(500);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-todo" + ext));
        if (NavTimeUse != null) NavTimeUse.IsChecked = true;
        ShowPage(PageTimeUse);
        await Task.Delay(420);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-timeuse" + ext));
        if (TimeRangeWeek != null) TimeRangeWeek.IsChecked = true;
        await Task.Delay(300);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-timeuse-week" + ext));
        if (NavSettings != null) NavSettings.IsChecked = true;
        ShowPage(PageSettings);
        await Task.Delay(380);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-settings" + ext));
        // 解除占用与关于没有独立的 UI 测试入口，这里并入现有入口一起取证（不新增命令行参数）
        if (NavRelease != null) NavRelease.IsChecked = true;
        ShowPage(PageRelease);
        await Task.Delay(380);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-release" + ext));
        if (NavAbout != null) NavAbout.IsChecked = true;
        ShowPage(PageAbout);
        await Task.Delay(380);
        UpdateLayout();
        CaptureRootTo(System.IO.Path.Combine(dir, stem + "-about" + ext));
        return paletteExecuted;
    }
}

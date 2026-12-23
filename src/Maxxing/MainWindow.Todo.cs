using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Maxxing.Dialogs;
using Maxxing.Services;
using Shapes = System.Windows.Shapes;

namespace Maxxing;

public partial class MainWindow
{
    private const int TodoHotkeyId = 0x4D00;
    private static readonly string[] TodoListPalette =
    {
        "#2F6BFF", "#0E8F63", "#B86E00", "#7A5AF8", "#D24A8A", "#0A8C99", "#C93B48", "#5C6BC0",
    };

    private TodoData _todoData = TodoData.CreateDefault();
    private bool _todoUiReady;
    private bool _todoSyncing;
    private string _todoViewKey = TodoRules.ViewInbox;
    private string _todoQuickListId = TodoData.InboxListId;
    private TodoPriority _todoQuickPriority = TodoPriority.None;
    private List<string> _todoQuickListIds = new();
    private List<string> _todoCompactKeys = new();
    private string? _todoEditingId;
    private string _todoEditSnapshot = "";
    private string _todoListEditMode = "new";
    private string? _todoListEditTargetId;
    private string _todoEmptyActionMode = "add";
    private DispatcherTimer? _todoReminderTimer;
    private IntPtr _todoHotkeyHwnd;
    private bool _todoHotkeyRegistered;

    // ==================== 初始化与布局 ====================

    private void InitTodoPage()
    {
        if (_todoUiReady || PageTodo == null) return;
        _todoData = TodoStore.Load();
        _todoQuickPriority = TodoPriority.None;
        _todoSyncing = true;
        if (TodoQuickPriorityCombo != null) TodoQuickPriorityCombo.SelectedIndex = 0;
        _todoSyncing = false;

        string? saved = _settings?.TodoLastView;
        _todoViewKey = IsValidTodoViewKey(saved) ? saved! : TodoRules.ViewInbox;
        string? listId = TodoRules.ListIdFromViewKey(_todoViewKey);
        if (listId != null) _todoQuickListId = listId;
        else if (_todoViewKey == TodoRules.ViewInbox || _todoViewKey == TodoRules.ViewCompleted)
            _todoQuickListId = TodoData.InboxListId;

        if (TxtTodoQuickNote != null)
        {
            TxtTodoQuickNote.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
                {
                    e.Handled = true;
                    AddTodoFromQuick();
                }
            };
        }

        _todoUiReady = true;
        RenderTodoAll();
        UpdateTodoQuickPreview();

        _todoReminderTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _todoReminderTimer.Tick += (_, _) => CheckTodoReminders();
        _todoReminderTimer.Start();

        RegisterTodoHotkey();
        Dispatcher.BeginInvoke(new Action(CheckTodoReminders), DispatcherPriority.ApplicationIdle);
    }

    private void ApplyTodoResponsive(bool compact)
    {
        if (TodoSideCol == null || TodoSideCard == null) return;
        TodoSideCol.Width = new GridLength(compact ? 0 : 208);
        TodoSideGap.Width = new GridLength(compact ? 0 : 16);
        TodoSideCard.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        TodoCompactViewCombo.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        TxtTodoViewTitle.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        TodoViewCountPill.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        BtnTodoNewListHeader.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;

        TodoQuickCard.Padding = compact ? new Thickness(14, 12, 14, 10) : new Thickness(18, 14, 18, 12);
        if (compact)
        {
            Grid.SetRow(TodoQuickControls, 1);
            Grid.SetColumn(TodoQuickControls, 0);
            Grid.SetColumnSpan(TodoQuickControls, 2);
            TodoQuickControls.Margin = new Thickness(0, 8, 0, 0);
            TodoQuickControls.HorizontalAlignment = HorizontalAlignment.Left;
            TodoQuickNotePanel.Margin = new Thickness(0, 8, 0, 0);
            TodoQuickOptionsGrid.Margin = new Thickness(0, 8, 0, 0);
            TxtTodoQuickHint.Margin = new Thickness(0, 7, 0, 0);
        }
        else
        {
            Grid.SetRow(TodoQuickControls, 0);
            Grid.SetColumn(TodoQuickControls, 1);
            Grid.SetColumnSpan(TodoQuickControls, 1);
            TodoQuickControls.Margin = new Thickness(0);
            TodoQuickControls.HorizontalAlignment = HorizontalAlignment.Right;
            TodoQuickNotePanel.Margin = new Thickness(44, 8, 0, 0);
            TodoQuickOptionsGrid.Margin = new Thickness(44, 8, 0, 0);
            TxtTodoQuickHint.Margin = new Thickness(44, 7, 0, 0);
        }
    }

    private void RefreshTodoPageOnShow()
    {
        if (!_todoUiReady) return;
        RenderTodoAll();
    }

    // ==================== 数据保存与视图状态 ====================

    private bool SaveTodoData(bool showError = true)
    {
        try
        {
            TodoStore.Save(_todoData);
            return true;
        }
        catch (Exception ex)
        {
            try { AppLog.Info("保存待办失败：" + ex.Message); } catch { }
            if (showError) ShowSnack("待办保存失败：" + ex.Message, false, 4200);
            return false;
        }
    }

    private bool IsValidTodoViewKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        string k = key.Trim();
        if (k.Equals(TodoRules.ViewInbox, StringComparison.OrdinalIgnoreCase)
            || k.Equals(TodoRules.ViewToday, StringComparison.OrdinalIgnoreCase)
            || k.Equals(TodoRules.ViewNext7, StringComparison.OrdinalIgnoreCase)
            || k.Equals(TodoRules.ViewAll, StringComparison.OrdinalIgnoreCase)
            || k.Equals(TodoRules.ViewCompleted, StringComparison.OrdinalIgnoreCase))
            return true;
        string? listId = TodoRules.ListIdFromViewKey(k);
        return listId != null && TodoRules.FindList(_todoData, listId) != null;
    }

    private string TodoViewTitle(string key)
        => key switch
        {
            TodoRules.ViewInbox => "收集箱",
            TodoRules.ViewToday => "今天",
            TodoRules.ViewNext7 => "最近 7 天",
            TodoRules.ViewAll => "全部待办",
            TodoRules.ViewCompleted => "已完成",
            _ => TodoRules.ListName(_todoData, TodoRules.ListIdFromViewKey(key)),
        };

    private void SetTodoView(string key, bool saveSetting)
    {
        if (!_todoUiReady) return;
        if (!IsValidTodoViewKey(key)) key = TodoRules.ViewInbox;
        _todoViewKey = key;
        string? listId = TodoRules.ListIdFromViewKey(key);
        _todoQuickListId = listId ?? TodoData.InboxListId;

        if (saveSetting && _settings != null)
        {
            _settings.TodoLastView = key;
            try { Storage.SaveSettings(_settings); } catch { }
        }
        RenderTodoAll();
    }

    private void RefreshTodoQuickListOptions()
    {
        if (TodoQuickListCombo == null) return;
        bool prev = _todoSyncing;
        _todoSyncing = true;
        _todoQuickListIds = _todoData.Lists.Select(l => l.Id).ToList();
        TodoQuickListCombo.Items.Clear();
        foreach (var list in _todoData.Lists) TodoQuickListCombo.Items.Add(list.Name);
        int idx = _todoQuickListIds.FindIndex(id => string.Equals(id, _todoQuickListId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
        {
            _todoQuickListId = TodoData.InboxListId;
            idx = _todoQuickListIds.FindIndex(id => string.Equals(id, TodoData.InboxListId, StringComparison.OrdinalIgnoreCase));
        }
        if (idx < 0) idx = 0;
        TodoQuickListCombo.SelectedIndex = idx;
        _todoSyncing = prev;
    }

    private void RefreshTodoSidebarAndCounts()
    {
        if (TodoSmartViewsPanel == null || TodoListsPanel == null) return;
        var now = DateTime.Now;
        bool prev = _todoSyncing;
        _todoSyncing = true;

        TodoSmartViewsPanel.Children.Clear();
        AddTodoSideRadio(TodoSmartViewsPanel, TodoRules.ViewInbox, "\uE8FD", "收集箱", TodoRules.CountForView(_todoData, TodoRules.ViewInbox, now));
        AddTodoSideRadio(TodoSmartViewsPanel, TodoRules.ViewToday, "\uE787", "今天", TodoRules.CountForView(_todoData, TodoRules.ViewToday, now));
        AddTodoSideRadio(TodoSmartViewsPanel, TodoRules.ViewNext7, "\uE823", "最近 7 天", TodoRules.CountForView(_todoData, TodoRules.ViewNext7, now));
        AddTodoSideRadio(TodoSmartViewsPanel, TodoRules.ViewAll, "\uE8A5", "全部", TodoRules.CountForView(_todoData, TodoRules.ViewAll, now));
        AddTodoSideRadio(TodoSmartViewsPanel, TodoRules.ViewCompleted, "\uE930", "已完成", TodoRules.CountForView(_todoData, TodoRules.ViewCompleted, now));

        TodoListsPanel.Children.Clear();
        var customLists = _todoData.Lists.Where(l => !string.Equals(l.Id, TodoData.InboxListId, StringComparison.OrdinalIgnoreCase)).ToList();
        if (customLists.Count == 0)
        {
            TodoListsPanel.Children.Add(new TextBlock
            {
                Text = "还没有自定义清单\n点右上角「新建」建一个",
                FontSize = UiTokens.Micro,
                Foreground = Brush("#97A4BC"),
                LineHeight = 17,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(10, 3, 8, 4),
            });
        }
        else
        {
            foreach (var list in customLists)
            {
                string key = TodoRules.ListViewKey(list.Id);
                int count = TodoRules.CountForView(_todoData, key, now);
                AddTodoSideRadio(TodoListsPanel, key, null, list.Name, count, list.Color);
            }
        }

        int todayCount = TodoRules.CountForView(_todoData, TodoRules.ViewToday, now);
        if (NavTodoBadge != null && NavTodoCount != null)
        {
            NavTodoCount.Text = todayCount.ToString(CultureInfo.InvariantCulture);
            NavTodoBadge.Visibility = todayCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        _todoSyncing = prev;
    }

    private void AddTodoSideRadio(StackPanel host, string key, string? glyph, string name, int count, string? dotColor = null)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(dotColor != null ? 20 : 24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (dotColor != null)
        {
            var dot = new Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = Brush(dotColor),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(3, 0, 0, 0),
            };
            Grid.SetColumn(dot, 0);
            grid.Children.Add(dot);
        }
        else
        {
            var icon = new TextBlock
            {
                Text = glyph ?? "\uE8FD",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = UiTokens.Body,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
                Opacity = 0.82,
            };
            Grid.SetColumn(icon, 0);
            grid.Children.Add(icon);
        }

        var label = new TextBlock
        {
            Text = name,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 6, 0),
        };
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);

        var badge = new Border
        {
            Background = count > 0 ? Brush("#E3EDFF") : Brush("#F0F3F9"),
            CornerRadius = UiTokens.RadiusSm,
            Padding = new Thickness(7, 1, 7, 1),
            VerticalAlignment = VerticalAlignment.Center,
        };
        badge.Child = new TextBlock
        {
            Text = count.ToString(CultureInfo.InvariantCulture),
            FontSize = UiTokens.Micro,
            FontWeight = FontWeights.SemiBold,
            Foreground = count > 0 ? Brush("#1E52D6") : Brush("#97A4BC"),
        };
        Grid.SetColumn(badge, 2);
        grid.Children.Add(badge);

        var rb = new RadioButton
        {
            Style = (Style)PageTodo.FindResource("TodoSideRadio"),
            Tag = key,
            Content = grid,
            IsChecked = string.Equals(key, _todoViewKey, StringComparison.OrdinalIgnoreCase),
            ToolTip = count > 0 ? $"{name}（{count} 项）" : name,
        };
        AutomationProperties.SetName(rb, count > 0 ? $"{name}（{count}）" : name);
        rb.Checked += TodoViewRadio_Checked;
        host.Children.Add(rb);
    }

    private void TodoViewRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_todoSyncing || !_todoUiReady) return;
        if (sender is RadioButton rb && rb.Tag is string key && !string.Equals(key, _todoViewKey, StringComparison.OrdinalIgnoreCase))
            SetTodoView(key, saveSetting: true);
    }

    private void RefreshTodoCompactViewOptions()
    {
        if (TodoCompactViewCombo == null) return;
        var options = new List<(string Key, string Label)>
        {
            (TodoRules.ViewInbox, "收集箱"),
            (TodoRules.ViewToday, "今天"),
            (TodoRules.ViewNext7, "最近 7 天"),
            (TodoRules.ViewAll, "全部待办"),
            (TodoRules.ViewCompleted, "已完成"),
        };
        foreach (var list in _todoData.Lists.Where(l => !string.Equals(l.Id, TodoData.InboxListId, StringComparison.OrdinalIgnoreCase)))
            options.Add((TodoRules.ListViewKey(list.Id), list.Name));

        _todoCompactKeys = options.Select(o => o.Key).ToList();
        bool prev = _todoSyncing;
        _todoSyncing = true;
        TodoCompactViewCombo.Items.Clear();
        foreach (var o in options) TodoCompactViewCombo.Items.Add(o.Label);
        int idx = _todoCompactKeys.FindIndex(k => string.Equals(k, _todoViewKey, StringComparison.OrdinalIgnoreCase));
        TodoCompactViewCombo.SelectedIndex = idx >= 0 ? idx : 0;
        _todoSyncing = prev;
    }

    private void TodoCompactView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_todoSyncing || !_todoUiReady) return;
        int idx = TodoCompactViewCombo.SelectedIndex;
        if (idx < 0 || idx >= _todoCompactKeys.Count) return;
        string key = _todoCompactKeys[idx];
        if (!string.Equals(key, _todoViewKey, StringComparison.OrdinalIgnoreCase))
            SetTodoView(key, saveSetting: true);
    }

    private void RenderTodoAll()
    {
        if (!_todoUiReady) return;
        RefreshTodoQuickListOptions();
        RefreshTodoSidebarAndCounts();
        RefreshTodoCompactViewOptions();
        UpdateTodoHeaderSummary();
        RenderTodoList();
        UpdateTodoProgressCard();
    }

    private void UpdateTodoHeaderSummary()
    {
        if (TxtTodoHeaderSub == null) return;
        var now = DateTime.Now;
        int active = _todoData.Items.Count(i => !i.IsCompleted);
        int today = TodoRules.CountForView(_todoData, TodoRules.ViewToday, now);
        int doneToday = _todoData.Items.Count(i => i.CompletedAt.HasValue && i.CompletedAt.Value.Date == now.Date);
        string sub = today > 0 ? $"今天 {today} 项待办" : "今天没有到期的待办";
        sub += active > 0 ? $" · 共 {active} 项进行中" : " · 还没有待办";
        if (doneToday > 0) sub += $" · 今天已完成 {doneToday} 项";
        sub += " · 数据只保存在本机";
        TxtTodoHeaderSub.Text = sub;
    }

    // ==================== 快捷录入 ====================

    private void TodoQuickAdd_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TodoQuickPlaceholder != null)
            TodoQuickPlaceholder.Visibility = string.IsNullOrEmpty(TxtTodoQuickAdd.Text) ? Visibility.Visible : Visibility.Collapsed;
        UpdateTodoQuickPreview();
    }

    private void TodoQuickNote_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TodoQuickNotePlaceholder != null)
            TodoQuickNotePlaceholder.Visibility = string.IsNullOrEmpty(TxtTodoQuickNote.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TodoQuickNoteToggle_Click(object sender, RoutedEventArgs e)
    {
        bool open = TodoQuickNotePanel.Visibility != Visibility.Visible;
        TodoQuickNotePanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (open)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                TxtTodoQuickNote.Focus();
                TxtTodoQuickNote.CaretIndex = TxtTodoQuickNote.Text.Length;
            }), DispatcherPriority.Input);
        }
    }

    private void TodoQuickOption_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_todoSyncing || !_todoUiReady) return;
        if (ReferenceEquals(sender, TodoQuickListCombo))
        {
            int idx = TodoQuickListCombo.SelectedIndex;
            if (idx >= 0 && idx < _todoQuickListIds.Count) _todoQuickListId = _todoQuickListIds[idx];
        }
        else if (ReferenceEquals(sender, TodoQuickPriorityCombo))
        {
            _todoQuickPriority = TodoQuickPriorityCombo.SelectedIndex switch
            {
                1 => TodoPriority.High,
                2 => TodoPriority.Medium,
                3 => TodoPriority.Low,
                _ => TodoPriority.None,
            };
        }
    }

    private void TodoQuickAdd_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            e.Handled = true;
            if (TodoQuickNotePanel.Visibility != Visibility.Visible)
                TodoQuickNotePanel.Visibility = Visibility.Visible;
            TxtTodoQuickNote.Focus();
        }
        else
        {
            e.Handled = true;
            AddTodoFromQuick();
        }
    }

    private void TodoAdd_Click(object sender, RoutedEventArgs e) => AddTodoFromQuick();

    private void AddTodoFromQuick()
    {
        if (!_todoUiReady) return;
        string raw = TxtTodoQuickAdd.Text;
        if (string.IsNullOrWhiteSpace(raw))
        {
            ShowSnack("先写点内容，再添加到待办", false);
            TxtTodoQuickAdd.Focus();
            return;
        }
        var now = DateTime.Now;
        var parsed = TodoSmartParser.Parse(raw, now, _todoData.Lists);
        string title = parsed.Title.Trim();
        if (title.Length == 0)
        {
            ShowSnack("先写点内容，再添加到待办", false);
            TxtTodoQuickAdd.Focus();
            return;
        }
        parsed.Title = title;
        string? selectedList = _todoQuickListId;
        if (TodoRules.FindList(_todoData, selectedList) == null) selectedList = TodoData.InboxListId;
        var item = TodoRules.BuildFromParse(parsed, selectedList, TxtTodoQuickNote.Text, _todoQuickPriority, now);
        if (TodoRules.FindList(_todoData, item.ListId) == null) item.ListId = TodoData.InboxListId;
        _todoData.Items.Add(item);
        if (!SaveTodoData()) { _todoData.Items.Remove(item); return; }

        TxtTodoQuickAdd.Text = "";
        TxtTodoQuickNote.Text = "";
        TodoQuickNotePanel.Visibility = Visibility.Collapsed;
        _todoSyncing = true;
        TodoQuickPriorityCombo.SelectedIndex = 0;
        _todoSyncing = false;
        _todoQuickPriority = TodoPriority.None;

        RenderTodoAll();
        UpdateTodoQuickPreview();

        string listName = TodoRules.ListName(_todoData, item.ListId);
        string summary = item.DueAt.HasValue
            ? $"{TodoRules.DueLabel(item, now, out _)} · {listName}"
            : listName;
        ShowSnack($"已添加：{summary}", true, 3200);
        TxtTodoQuickAdd.Focus();
    }

    private void UpdateTodoQuickHint()
    {
        if (TxtTodoQuickHint == null || TodoQuickPreviewPanel == null) return;
        try
        {
            if (!_todoUiReady) return;
            string raw = TxtTodoQuickAdd?.Text ?? "";
            if (raw.Trim().Length == 0)
            {
                TodoQuickPreviewPanel.Children.Add(new TextBlock
                {
                    Text = "可以识别：明天下午 3 点、周五、12 月 25 日、每天、#标签、!高、+清单",
                    // 这行在 1360 宽（默认窗口）下只差几个像素就会整行放不下：12.5 时末尾的「单」会被「备注」按钮盖住，
                    // 所以用 Micro（11.5）而不是 Caption，留出约 24px 余量
                    FontSize = UiTokens.Micro,
                    Foreground = Brush("#97A4BC"),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            else
            {
                var parsed = TodoSmartParser.Parse(raw, DateTime.Now, _todoData.Lists);
                bool any = parsed.DueAt.HasValue || parsed.Priority != TodoPriority.None || parsed.Tags.Count > 0
                           || parsed.Repeat != TodoRepeat.None || parsed.ListId != null;
                if (!any)
                {
                    TodoQuickPreviewPanel.Children.Add(new TextBlock
                    {
                        Text = "按 Enter 直接添加为待办",
                        FontSize = UiTokens.Caption,
                        Foreground = Brush("#97A4BC"),
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                }
                else
                {
                    var now = DateTime.Now;
                    if (parsed.DueAt.HasValue)
                    {
                        var tmp = new TodoItem { DueAt = parsed.DueAt, HasDueTime = parsed.HasDueTime };
                        string label = TodoRules.DueLabel(tmp, now, out _);
                        TodoQuickPreviewPanel.Children.Add(MakeTodoChip(label, "#E8F0FF", "#1E52D6", parsed.HasDueTime ? "\uE823" : "\uE787", new Thickness(0, 0, 6, 4)));
                        var rem = TodoRules.ComputeReminder(parsed.DueAt.Value, parsed.HasDueTime);
                        if (rem > now)
                        {
                            string rlabel = rem.Date == now.Date ? rem.ToString("HH:mm") : rem.ToString("M月d日 HH:mm");
                            TodoQuickPreviewPanel.Children.Add(MakeTodoChip("提醒 " + rlabel, "#E6F6EF", "#0B6B4B", "\uE7ED", new Thickness(0, 0, 6, 4)));
                        }
                    }
                    if (parsed.Repeat != TodoRepeat.None)
                        TodoQuickPreviewPanel.Children.Add(MakeTodoChip("重复 · " + TodoRules.RepeatLabel(parsed.Repeat), "#F1ECFF", "#6842D8", "\uE8EE", new Thickness(0, 0, 6, 4)));
                    if (parsed.Priority != TodoPriority.None)
                        TodoQuickPreviewPanel.Children.Add(MakeTodoPriorityChip(parsed.Priority, new Thickness(0, 0, 6, 4)));
                    foreach (var tag in parsed.Tags)
                        TodoQuickPreviewPanel.Children.Add(MakeTodoChip("#" + tag, "#EEF3FB", "#4E5D7A", "\uE8EC", new Thickness(0, 0, 6, 4)));
                    if (parsed.ListId != null)
                        TodoQuickPreviewPanel.Children.Add(MakeTodoChip(TodoRules.ListName(_todoData, parsed.ListId), "#EEF3FB", "#4E5D7A", "\uE8FD", new Thickness(0, 0, 6, 4)));
                }
            }
        }
        catch { }
    }

    private void UpdateTodoQuickPreview()
    {
        if (TodoQuickPreviewPanel == null) return;
        TodoQuickPreviewPanel.Children.Clear();
        if (!_todoUiReady) return;
        UpdateTodoQuickHint();
    }

    private Border MakeTodoChip(string text, string bg, string fg, string? glyph, Thickness margin)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        if (!string.IsNullOrEmpty(glyph))
        {
            sp.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = UiTokens.Micro,
                Foreground = Brush(fg),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0),
            });
        }
        sp.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = UiTokens.Micro,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush(fg),
            VerticalAlignment = VerticalAlignment.Center,
        });
        return new Border
        {
            Background = Brush(bg),
            CornerRadius = UiTokens.RadiusSm,
            Padding = new Thickness(7, 3, 7, 3),
            Margin = margin,
            Child = sp,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private Border MakeTodoPriorityChip(TodoPriority priority, Thickness margin)
    {
        return priority switch
        {
            TodoPriority.High => MakeTodoChip("高优先级", "#FDE8EA", "#C93B48", "\uE7C1", margin),
            TodoPriority.Medium => MakeTodoChip("中优先级", "#FFF1D9", "#A86200", "\uE7C1", margin),
            TodoPriority.Low => MakeTodoChip("低优先级", "#EAF1FF", "#3B6BD6", "\uE7C1", margin),
            _ => MakeTodoChip("无优先级", "#F1F4FA", "#7F8CA6", "\uE7C1", margin),
        };
    }

    // ==================== 列表渲染 ====================

    private void RenderTodoList()
    {
        if (!_todoUiReady || TodoListPanel == null) return;
        var now = DateTime.Now;
        string query = TxtTodoSearch?.Text ?? "";
        var items = TodoRules.Filter(_todoData, _todoViewKey, query, now).ToList();
        var sections = TodoRules.Group(_todoData, items, _todoViewKey, now);

        string? customListId = TodoRules.ListIdFromViewKey(_todoViewKey);
        bool isCustomList = customListId != null && !string.Equals(customListId, TodoData.InboxListId, StringComparison.OrdinalIgnoreCase);
        if (isCustomList && TodoRules.FindList(_todoData, customListId) == null)
        {
            _todoViewKey = TodoRules.ViewInbox;
            isCustomList = false;
            customListId = null;
            if (_settings != null)
            {
                _settings.TodoLastView = _todoViewKey;
                try { Storage.SaveSettings(_settings); } catch { }
            }
            RefreshTodoSidebarAndCounts();
            RefreshTodoCompactViewOptions();
            items = TodoRules.Filter(_todoData, _todoViewKey, query, now).ToList();
            sections = TodoRules.Group(_todoData, items, _todoViewKey, now);
        }

        string title = TodoViewTitle(_todoViewKey);
        if (TxtTodoViewTitle != null) TxtTodoViewTitle.Text = title;
        if (TxtTodoViewCount != null) TxtTodoViewCount.Text = items.Count.ToString(CultureInfo.InvariantCulture);
        if (BtnTodoListRename != null) BtnTodoListRename.Visibility = isCustomList ? Visibility.Visible : Visibility.Collapsed;
        if (BtnTodoListDelete != null) BtnTodoListDelete.Visibility = isCustomList ? Visibility.Visible : Visibility.Collapsed;

        TodoListPanel.Children.Clear();
        bool first = true;
        foreach (var section in sections)
        {
            if (section.Items.Count == 0) continue;
            var head = new Grid { Margin = new Thickness(2, first ? 0 : 10, 2, 7) };
            var headStack = new StackPanel { Orientation = Orientation.Horizontal };
            headStack.Children.Add(new TextBlock
            {
                Text = section.Title,
                FontSize = UiTokens.Caption,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brush(section.IsOverdue ? "#C93B48" : section.IsCompleted ? "#0B6B4B" : "#566784"),
            });
            headStack.Children.Add(new TextBlock
            {
                Text = section.Hint,
                FontSize = UiTokens.Micro,
                Foreground = Brush("#97A4BC"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
            });
            head.Children.Add(headStack);
            TodoListPanel.Children.Add(head);
            foreach (var item in section.Items)
                TodoListPanel.Children.Add(BuildTodoRow(item, now, section.IsCompleted));
            first = false;
        }

        bool empty = items.Count == 0;
        TodoScroll.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        TodoEmptyPanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (empty)
        {
            UpdateTodoEmptyState(now, query, title);
            AutomationProperties.SetName(BtnTodoEmptyAction, BtnTodoEmptyAction.Content?.ToString() ?? "操作");
        }
    }

    private void UpdateTodoEmptyState(DateTime now, string query, string viewTitle)
    {
        string q = (query ?? "").Trim();
        if (q.Length > 0)
        {
            TodoEmptyIcon.Text = "\uE721";
            TxtTodoEmptyTitle.Text = "没有找到匹配的待办";
            TxtTodoEmptySub.Text = $"「{viewTitle}」里没有包含「{q}」的待办，换个词试试。";
            BtnTodoEmptyAction.Content = "清空搜索";
            BtnTodoEmptyAction.Visibility = Visibility.Visible;
            _todoEmptyActionMode = "clear";
            return;
        }

        _todoEmptyActionMode = "add";
        BtnTodoEmptyAction.Visibility = Visibility.Visible;
        BtnTodoEmptyAction.Content = "写第一条待办";
        TodoEmptyIcon.Text = "\uE9D5";

        if (_todoViewKey == TodoRules.ViewCompleted)
        {
            TodoEmptyIcon.Text = "\uE930";
            TxtTodoEmptyTitle.Text = "还没有完成的事项";
            TxtTodoEmptySub.Text = "完成一条待办后，它会出现在这里，方便回顾。";
            BtnTodoEmptyAction.Content = "回到今天";
            _todoEmptyActionMode = "today";
        }
        else if (_todoViewKey == TodoRules.ViewToday)
        {
            TodoEmptyIcon.Text = "\uE930";
            TxtTodoEmptyTitle.Text = "今天清清爽爽";
            TxtTodoEmptySub.Text = "今天没有到期的待办。想到什么，也可以先记下来，之后再安排日期。";
        }
        else if (_todoViewKey == TodoRules.ViewNext7)
        {
            TxtTodoEmptyTitle.Text = "最近 7 天没有安排";
            TxtTodoEmptySub.Text = "给接下来一周安排几件事吧，例如「周五下午 2 点 组会 #工作」。";
        }
        else if (_todoViewKey == TodoRules.ViewAll)
        {
            TxtTodoEmptyTitle.Text = "还没有待办";
            TxtTodoEmptySub.Text = "在上方写一句，例如「明天下午 3 点 交报告 #工作 !高」，时间、标签和优先级会自动认出来。";
        }
        else if (TodoRules.ListIdFromViewKey(_todoViewKey) is string listId && !string.Equals(listId, TodoData.InboxListId, StringComparison.OrdinalIgnoreCase))
        {
            TxtTodoEmptyTitle.Text = $"「{viewTitle}」里还没有待办";
            TxtTodoEmptySub.Text = "在上方记一笔，会自动放进这个清单；也可以用 +清单名 指定。";
        }
        else
        {
            TxtTodoEmptyTitle.Text = "收集箱是空的";
            TxtTodoEmptySub.Text = "想到什么就先记下来，之后再安排日期或放进清单。";
        }
    }

    private void TodoEmptyAdd_Click(object sender, RoutedEventArgs e)
    {
        if (_todoEmptyActionMode == "clear") ClearTodoSearch();
        else if (_todoEmptyActionMode == "today") SetTodoView(TodoRules.ViewToday, saveSetting: true);
        else
        {
            string? listId = TodoRules.ListIdFromViewKey(_todoViewKey);
            if (listId != null && TodoRules.FindList(_todoData, listId) != null)
            {
                _todoQuickListId = listId;
                RefreshTodoQuickListOptions();
            }
            FocusTodoQuickAdd();
        }
    }

    private Button BuildTodoRow(TodoItem item, DateTime now, bool inCompletedSection)
    {
        string cardSummary = item.Title;
        if (item.DueAt.HasValue)
        {
            string dueSummary = TodoRules.DueLabel(item, now, out bool overdueSummary);
            cardSummary += overdueSummary ? "，" + dueSummary : "，" + dueSummary;
        }
        if (item.Priority != TodoPriority.None) cardSummary += "，" + TodoRules.PriorityLabel(item.Priority);
        cardSummary += item.IsCompleted ? "，已完成，点击查看或编辑" : "，点击查看或编辑";

        var card = new Button
        {
            Style = (Style)PageTodo.FindResource("TodoRowButton"),
            Uid = item.Id,
            ToolTip = "点击查看或编辑",
        };
        AutomationProperties.SetName(card, cardSummary);
        card.Click += TodoRow_Click;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var check = new Button
        {
            Style = (Style)PageTodo.FindResource("TodoCheckButton"),
            Uid = item.Id,
            Tag = item.IsCompleted ? "done" : "open",
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 0, 0),
            ToolTip = item.IsCompleted ? "恢复为未完成" : "标记完成",
        };
        AutomationProperties.SetName(check, item.IsCompleted ? "恢复为未完成：" + item.Title : "标记完成：" + item.Title);
        check.Click += TodoRowCheck_Click;
        Grid.SetColumn(check, 0);
        grid.Children.Add(check);

        var content = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        var title = new TextBlock
        {
            Text = item.Title,
            FontSize = UiTokens.Subtitle,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush(item.IsCompleted ? "#8A97AD" : "#17213A"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = item.Title,
        };
        if (item.IsCompleted) title.TextDecorations = TextDecorations.Strikethrough;
        content.Children.Add(title);

        string noteLine = (item.Note ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        if (noteLine.Length > 0)
        {
            if (noteLine.Length > 84) noteLine = noteLine[..84] + "…";
            var noteRow = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            noteRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(15) });
            noteRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            noteRow.Children.Add(new TextBlock
            {
                Text = "\uE70B",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = UiTokens.Micro,
                Foreground = Brush("#9AA7BE"),
                VerticalAlignment = VerticalAlignment.Center,
            });
            var noteText = new TextBlock
            {
                Text = noteLine,
                FontSize = UiTokens.Caption,
                Foreground = Brush("#7F8CA6"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = item.Note,
            };
            Grid.SetColumn(noteText, 1);
            noteRow.Children.Add(noteText);
            content.Children.Add(noteRow);
        }

        var meta = new WrapPanel { Margin = new Thickness(0, 7, 0, 0) };
        string? curListId = TodoRules.ListIdFromViewKey(_todoViewKey);
        bool hideListPill = curListId != null && string.Equals(curListId, item.ListId, StringComparison.OrdinalIgnoreCase);
        if (!hideListPill)
        {
            var list = TodoRules.FindList(_todoData, item.ListId);
            string lname = list?.Name ?? "收集箱";
            string lcolor = list?.Color ?? "#2F6BFF";
            var gridSp = new StackPanel { Orientation = Orientation.Horizontal };
            gridSp.Children.Add(new Shapes.Ellipse { Width = 7, Height = 7, Fill = Brush(lcolor), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
            gridSp.Children.Add(new TextBlock { Text = lname, FontSize = UiTokens.Micro, FontWeight = FontWeights.SemiBold, Foreground = Brush("#5B6B86"), VerticalAlignment = VerticalAlignment.Center });
            meta.Children.Add(new Border
            {
                Background = Brush("#F0F4FB"),
                CornerRadius = UiTokens.RadiusSm,
                Padding = new Thickness(7, 3, 7, 3),
                Margin = new Thickness(0, 0, 5, 4),
                Child = gridSp,
            });
        }
        foreach (var tag in item.Tags)
            meta.Children.Add(MakeTodoChip("#" + tag, "#EEF3FB", "#4E5D7A", null, new Thickness(0, 0, 5, 4)));
        if (item.Repeat != TodoRepeat.None)
            meta.Children.Add(MakeTodoChip(TodoRules.RepeatLabel(item.Repeat), "#F1ECFF", "#6842D8", "\uE8EE", new Thickness(0, 0, 5, 4)));
        if (item.IsCompleted && item.DueAt.HasValue)
        {
            var d = item.DueAt.Value;
            string datePart = d.Date == now.Date ? "今天" : d.Date == now.Date.AddDays(1) ? "明天" : TodoRules.FormatDate(d.Date, now, withWeekday: false);
            if (item.HasDueTime) datePart += " " + d.ToString("HH:mm");
            meta.Children.Add(MakeTodoChip("原定 " + datePart, "#F1F4FA", "#7F8CA6", "\uE787", new Thickness(0, 0, 5, 4)));
        }
        if (meta.Children.Count > 0) content.Children.Add(meta);
        Grid.SetColumn(content, 1);
        grid.Children.Add(content);

        var right = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(4, 0, 0, 0) };
        if (item.IsCompleted)
        {
            var doneAt = item.CompletedAt ?? now;
            string doneLabel = doneAt.Date == now.Date ? "完成于 " + doneAt.ToString("HH:mm") : "完成于 " + doneAt.ToString("M月d日 HH:mm");
            right.Children.Add(MakeTodoChip(doneLabel, "#E6F6EF", "#0B6B4B", "\uE930", new Thickness(0, 0, 0, 0)));
        }
        else if (item.DueAt.HasValue)
        {
            string dlabel = TodoRules.DueLabel(item, now, out bool overdue);
            bool isToday = item.DueAt.Value.Date == now.Date;
            string bg = overdue ? "#FDE8EA" : isToday ? "#E8F0FF" : "#EEF3FB";
            string fg = overdue ? "#C93B48" : isToday ? "#1E52D6" : "#4E5D7A";
            string tip = item.ReminderEnabled && item.ReminderAt.HasValue
                ? "到期提醒：" + item.ReminderAt.Value.ToString("M月d日 HH:mm")
                : "未开启到期提醒";
            var dueChip = MakeTodoChip(dlabel, bg, fg, item.HasDueTime ? "\uE823" : "\uE787", new Thickness(0, 0, 0, 0));
            dueChip.ToolTip = tip;
            right.Children.Add(dueChip);
        }
        else
        {
            right.Children.Add(MakeTodoChip("未安排", "#F1F4FA", "#8A97AD", null, new Thickness(0, 0, 0, 0)));
        }

        if (item.Priority != TodoPriority.None)
        {
            var pchip = MakeTodoPriorityChip(item.Priority, new Thickness(0, item.IsCompleted || item.DueAt.HasValue || item.Priority != TodoPriority.None ? 5 : 0, 0, 0));
            pchip.HorizontalAlignment = HorizontalAlignment.Right;
            right.Children.Add(pchip);
        }
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);

        card.Content = grid;
        return card;
    }

    private void TodoRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && !string.IsNullOrEmpty(btn.Uid)) OpenTodoDetail(btn.Uid);
    }

    private void TodoRowCheck_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button btn || string.IsNullOrEmpty(btn.Uid)) return;
        Point? origin = null;
        try
        {
            if (TodoFxLayer != null && PageTodo?.Visibility == Visibility.Visible)
                origin = btn.TranslatePoint(new Point(btn.ActualWidth / 2, btn.ActualHeight / 2), TodoFxLayer);
        }
        catch { }
        ToggleTodoItem(btn.Uid, origin);
    }

    private void ToggleTodoItem(string id, Point? burstOrigin = null)
    {
        var now = DateTime.Now;
        var beforeProgress = TodoRhythm.TodayProgress(_todoData, now);
        var item = TodoRules.ToggleComplete(_todoData, id, now, out var next);
        if (item == null) return;
        if (!SaveTodoData()) return;
        RenderTodoAll();
        bool justCompleted = item.CompletedAt.HasValue;
        bool allDoneNow = justCompleted && !beforeProgress.AllDone && TodoRhythm.TodayProgress(_todoData, now).AllDone;
        if (justCompleted) PlayTodoCompletionFx(burstOrigin, allDoneNow);
        if (justCompleted)
        {
            string shortTitle = item.Title.Length > 14 ? item.Title[..14] + "…" : item.Title;
            string undoId = item.Id;
            string? undoNextId = next?.Id;
            string suffix = allDoneNow ? "，今天的待办全部清零" : "";
            if (next != null)
            {
                string nextLabel = TodoRules.DueLabel(next, now, out _);
                ShowSnack($"已完成「{shortTitle}」{suffix}，下一次：{nextLabel}", true, 5600,
                    () => UndoTodoCompletion(undoId, undoNextId), "撤销");
            }
            else
            {
                ShowSnack($"已完成「{shortTitle}」{suffix}", true, 5200,
                    () => UndoTodoCompletion(undoId, null), "撤销");
            }
        }
        else ShowSnack("已恢复到待办", true);
    }

    private void UndoTodoCompletion(string id, string? generatedNextId)
    {
        if (!TodoRules.UndoComplete(_todoData, id, generatedNextId, DateTime.Now))
        {
            ShowSnack("无法撤销，这项待办可能已被修改", false);
            return;
        }
        if (!SaveTodoData()) return;
        RenderTodoAll();
        ShowSnack("已撤销完成", true);
    }

    // ==================== 搜索 ====================

    private void TodoSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TodoSearchPlaceholder != null)
            TodoSearchPlaceholder.Visibility = string.IsNullOrEmpty(TxtTodoSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (BtnTodoSearchClear != null)
            BtnTodoSearchClear.Visibility = string.IsNullOrEmpty(TxtTodoSearch.Text) ? Visibility.Collapsed : Visibility.Visible;
        if (!_todoUiReady) return;
        RenderTodoList();
    }

    private void TodoSearchClear_Click(object sender, RoutedEventArgs e) => ClearTodoSearch();

    private void ClearTodoSearch()
    {
        if (TxtTodoSearch == null) return;
        if (TxtTodoSearch.Text.Length > 0) TxtTodoSearch.Text = "";
        TodoSearchPlaceholder.Visibility = Visibility.Visible;
        BtnTodoSearchClear.Visibility = Visibility.Collapsed;
        TxtTodoSearch.Focus();
    }

    private void FocusTodoSearch()
    {
        if (NavTodo == null || TxtTodoSearch == null) return;
        if (NavTodo.IsChecked != true) NavTodo.IsChecked = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            TxtTodoSearch.Focus();
            TxtTodoSearch.SelectAll();
        }), DispatcherPriority.Input);
    }

    private void FocusTodoQuickAdd()
    {
        if (NavTodo == null || TxtTodoQuickAdd == null) return;
        if (NavTodo.IsChecked != true) NavTodo.IsChecked = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            TxtTodoQuickAdd.Focus();
            Keyboard.Focus(TxtTodoQuickAdd);
            TxtTodoQuickAdd.CaretIndex = TxtTodoQuickAdd.Text.Length;
        }), DispatcherPriority.Input);
    }

    // ==================== 详情 / 编辑 ====================

    private void OpenTodoDetail(string id)
    {
        var item = TodoRules.FindItem(_todoData, id);
        if (item == null) return;
        _todoEditingId = item.Id;
        TxtTodoDetailHeading.Text = item.IsCompleted ? "已完成的待办" : "编辑待办";
        TxtTodoDetailSub.Text = item.IsCompleted ? "可以恢复为待办，或修改内容后重新安排" : "把要做的事写清楚，剩下的交给时间";
        TxtTodoEditTitle.Text = item.Title;
        TxtTodoEditNote.Text = item.Note ?? "";
        TxtTodoEditDate.Text = item.DueAt.HasValue ? item.DueAt.Value.ToString("yyyy-MM-dd") : "";
        TxtTodoEditTime.Text = item.DueAt.HasValue && item.HasDueTime ? item.DueAt.Value.ToString("HH:mm") : "";
        ChkTodoEditReminder.IsChecked = item.ReminderEnabled;

        TodoEditListCombo.Items.Clear();
        foreach (var list in _todoData.Lists) TodoEditListCombo.Items.Add(list.Name);
        int listIdx = _todoData.Lists.FindIndex(l => string.Equals(l.Id, item.ListId, StringComparison.OrdinalIgnoreCase));
        TodoEditListCombo.SelectedIndex = listIdx >= 0 ? listIdx : 0;
        TodoEditPriorityCombo.SelectedIndex = Math.Clamp((int)item.Priority, 0, 3);
        TodoEditRepeatCombo.SelectedIndex = Math.Clamp((int)item.Repeat, 0, 5);
        TxtTodoEditTags.Text = string.Join(" ", item.Tags);

        string meta = $"创建于 {item.CreatedAt:yyyy-MM-dd HH:mm}";
        if (item.CompletedAt.HasValue) meta += $" · 完成于 {item.CompletedAt.Value:yyyy-MM-dd HH:mm}";
        if (item.Repeat != TodoRepeat.None) meta += " · 完成后会自动生成下一次";
        TxtTodoEditMeta.Text = meta;

        BtnTodoEditRestore.Visibility = item.CompletedAt.HasValue ? Visibility.Visible : Visibility.Collapsed;
        _todoEditSnapshot = CaptureTodoEditSnapshot();
        TodoDetailOverlay.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            TxtTodoEditTitle.Focus();
            TxtTodoEditTitle.CaretIndex = TxtTodoEditTitle.Text.Length;
        }), DispatcherPriority.Input);
    }

    private string CaptureTodoEditSnapshot()
    {
        string Norm(string? s) => (s ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        return string.Join("\u001F", new[]
        {
            Norm(TxtTodoEditTitle?.Text).Trim(),
            Norm(TxtTodoEditNote?.Text).Trim(),
            Norm(TxtTodoEditDate?.Text).Trim(),
            Norm(TxtTodoEditTime?.Text).Trim(),
            ChkTodoEditReminder?.IsChecked == true ? "1" : "0",
            (TodoEditListCombo?.SelectedIndex ?? -1).ToString(CultureInfo.InvariantCulture),
            (TodoEditPriorityCombo?.SelectedIndex ?? -1).ToString(CultureInfo.InvariantCulture),
            (TodoEditRepeatCombo?.SelectedIndex ?? -1).ToString(CultureInfo.InvariantCulture),
            Norm(TxtTodoEditTags?.Text).Trim(),
        });
    }

    private bool IsTodoEditDirty()
        => _todoEditingId != null && TodoDetailOverlay?.Visibility == Visibility.Visible
           && !string.Equals(CaptureTodoEditSnapshot(), _todoEditSnapshot, StringComparison.Ordinal);

    private void CloseTodoDetail(bool force = false)
    {
        if (TodoDetailOverlay == null) return;
        if (!force && IsTodoEditDirty()
            && !AppDialog.Confirm(this, "放弃未保存的修改？",
                "这项待办的修改还没有保存。放弃后会恢复成原来的内容。",
                "放弃修改", "继续编辑", DialogTone.Warn)) return;
        TodoDetailOverlay.Visibility = Visibility.Collapsed;
        _todoEditingId = null;
        _todoEditSnapshot = "";
        RefreshTodoPageOnShow();
    }

    private void TodoDetailClose_Click(object sender, RoutedEventArgs e) => CloseTodoDetail();

    private void TodoDetailBackdrop_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src && TodoIsVisualInside(src, TodoDetailCard)) return;
        e.Handled = true;
        CloseTodoDetail();
    }

    private static bool TodoIsVisualInside(DependencyObject? node, DependencyObject ancestor)
    {
        while (node != null)
        {
            if (ReferenceEquals(node, ancestor)) return true;
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    private void TodoEditDateChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        var today = DateTime.Today;
        if (tag == "clear")
        {
            TxtTodoEditDate.Text = "";
            TxtTodoEditTime.Text = "";
            ChkTodoEditReminder.IsChecked = false;
            return;
        }
        DateTime date = today;
        if (tag == "tomorrow") date = today.AddDays(1);
        else if (tag == "nextmon")
        {
            int diff = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
            if (diff == 0) diff = 7;
            date = today.AddDays(diff);
        }
        TxtTodoEditDate.Text = date.ToString("yyyy-MM-dd");
        if (ChkTodoEditReminder.IsChecked != true) ChkTodoEditReminder.IsChecked = true;
    }

    private void TodoEditSave_Click(object sender, RoutedEventArgs e)
    {
        if (_todoEditingId == null) { CloseTodoDetail(); return; }
        var item = TodoRules.FindItem(_todoData, _todoEditingId);
        if (item == null) { CloseTodoDetail(); return; }

        string title = TxtTodoEditTitle.Text.Trim();
        if (title.Length == 0)
        {
            ShowSnack("标题不能为空", false);
            TxtTodoEditTitle.Focus();
            return;
        }
        string dateText = TxtTodoEditDate.Text.Trim();
        bool hasDate;
        DateTime date = default;
        if (dateText.Length == 0) hasDate = false;
        else
        {
            hasDate = TodoSmartParser.TryParseEditorDate(dateText, DateTime.Now, out date);
            if (!hasDate)
            {
                ShowSnack("日期格式没看懂，试试 2026-12-25、12月25日 或 明天", false, 3600);
                TxtTodoEditDate.Focus();
                return;
            }
        }
        string timeText = TxtTodoEditTime.Text.Trim();
        if (!TodoSmartParser.TryParseEditorTime(timeText, out int hour, out int minute, out bool hasTime))
        {
            ShowSnack("时间格式没看懂，试试 15:30 或 下午3点半", false, 3400);
            TxtTodoEditTime.Focus();
            return;
        }
        if (hasTime && !hasDate)
        {
            ShowSnack("填写了时间，还需要先填一个日期", false);
            TxtTodoEditDate.Focus();
            return;
        }
        var repeat = (TodoRepeat)Math.Clamp(TodoEditRepeatCombo.SelectedIndex, 0, 5);
        if (repeat != TodoRepeat.None && !hasDate)
        {
            ShowSnack("重复任务需要先设置日期", false);
            TxtTodoEditDate.Focus();
            return;
        }

        var priority = (TodoPriority)Math.Clamp(TodoEditPriorityCombo.SelectedIndex, 0, 3);
        int listIdx = Math.Clamp(TodoEditListCombo.SelectedIndex, 0, Math.Max(0, _todoData.Lists.Count - 1));
        string listId = _todoData.Lists.Count > 0 ? _todoData.Lists[listIdx].Id : TodoData.InboxListId;
        var tags = TxtTodoEditTags.Text
            .Split(new[] { ' ', '\t', ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim().TrimStart('#').ToLowerInvariant())
            .Where(t => t.Length > 0)
            .Distinct()
            .Take(20)
            .ToList();

        var now = DateTime.Now;
        DateTime? oldDue = item.DueAt;
        DateTime? oldReminder = item.ReminderAt;
        bool oldReminderEnabled = item.ReminderEnabled;

        DateTime? due = null;
        if (hasDate)
        {
            due = hasTime ? date.Date.AddHours(hour).AddMinutes(minute) : date.Date;
        }

        item.Title = title;
        item.Note = TxtTodoEditNote.Text.Trim();
        item.ListId = listId;
        item.DueAt = due;
        item.HasDueTime = hasDate && hasTime;
        item.Priority = priority;
        item.Repeat = repeat;
        item.Tags = tags;
        item.UpdatedAt = now;

        bool reminderChecked = ChkTodoEditReminder.IsChecked == true;
        bool reminderSkippedPast = false;
        bool reminderSkippedNoDate = false;
        if (due.HasValue && reminderChecked)
        {
            var rem = TodoRules.ComputeReminder(due.Value, item.HasDueTime);
            if (rem > now)
            {
                item.ReminderEnabled = true;
                item.ReminderAt = rem;
                if (oldDue != due || oldReminder != rem || !oldReminderEnabled) item.ReminderNotified = false;
            }
            else
            {
                item.ReminderEnabled = false;
                item.ReminderAt = null;
                item.ReminderNotified = false;
                reminderSkippedPast = true;
            }
        }
        else
        {
            if (reminderChecked && !due.HasValue) reminderSkippedNoDate = true;
            item.ReminderEnabled = false;
            item.ReminderAt = null;
            item.ReminderNotified = false;
        }

        if (!SaveTodoData()) return;
        CloseTodoDetail(force: true);
        string msg = "已保存";
        if (reminderSkippedPast) msg = "已保存（到期时间已过，未开启提醒）";
        else if (reminderSkippedNoDate) msg = "已保存（未设置日期，不会提醒）";
        ShowSnack(msg, true, 3200);
    }

    private void TodoEditDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_todoEditingId == null) return;
        var item = TodoRules.FindItem(_todoData, _todoEditingId);
        if (item == null) { CloseTodoDetail(); return; }
        string shortTitle = item.Title.Length > 24 ? item.Title[..24] + "…" : item.Title;
        if (!AppDialog.Confirm(this, "删除待办", $"确定删除「{shortTitle}」吗？\n删除后无法撤销。", "删除", "取消", DialogTone.Error)) return;
        _todoData.Items.Remove(item);
        SaveTodoData();
        CloseTodoDetail(force: true);
        ShowSnack("已删除待办", true);
    }

    private void TodoEditRestore_Click(object sender, RoutedEventArgs e)
    {
        if (_todoEditingId == null) return;
        var item = TodoRules.FindItem(_todoData, _todoEditingId);
        if (item == null) { CloseTodoDetail(); return; }
        var now = DateTime.Now;
        item.CompletedAt = null;
        item.UpdatedAt = now;
        if (item.DueAt.HasValue && item.ReminderEnabled)
        {
            var rem = TodoRules.ComputeReminder(item.DueAt.Value, item.HasDueTime);
            item.ReminderAt = rem;
            item.ReminderNotified = rem <= now;
        }
        SaveTodoData();
        CloseTodoDetail(force: true);
        ShowSnack("已恢复到待办", true);
    }

    // ==================== 清单管理 ====================

    private void TodoNewList_Click(object sender, RoutedEventArgs e) => BeginTodoListEdit("new", null);

    private void TodoListRename_Click(object sender, RoutedEventArgs e)
    {
        string? listId = TodoRules.ListIdFromViewKey(_todoViewKey);
        var list = TodoRules.FindList(_todoData, listId);
        if (list == null || string.Equals(list.Id, TodoData.InboxListId, StringComparison.OrdinalIgnoreCase)) return;
        BeginTodoListEdit("rename", list);
    }

    private void BeginTodoListEdit(string mode, TodoList? list)
    {
        _todoListEditMode = mode;
        _todoListEditTargetId = list?.Id;
        TxtTodoListEditLabel.Text = mode == "rename" ? "重命名清单" : "新建清单";
        TxtTodoListEditName.Text = list?.Name ?? "";
        TodoListEditPanel.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            TxtTodoListEditName.Focus();
            TxtTodoListEditName.SelectAll();
        }), DispatcherPriority.Input);
    }

    private void TodoListEditCancel_Click(object sender, RoutedEventArgs e)
    {
        TodoListEditPanel.Visibility = Visibility.Collapsed;
        _todoListEditTargetId = null;
    }

    private void TodoListEditName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; SaveTodoListEdit(); }
        else if (e.Key == Key.Escape) { e.Handled = true; TodoListEditCancel_Click(sender, e); }
    }

    private void TodoListEditSave_Click(object sender, RoutedEventArgs e) => SaveTodoListEdit();

    private void SaveTodoListEdit()
    {
        string name = TxtTodoListEditName.Text.Trim();
        if (name.Length == 0)
        {
            ShowSnack("清单名称不能为空", false);
            TxtTodoListEditName.Focus();
            return;
        }
        if (name.Length > 20)
        {
            ShowSnack("清单名称最多 20 个字", false);
            TxtTodoListEditName.Focus();
            return;
        }
        if (_todoListEditMode == "rename")
        {
            var list = TodoRules.FindList(_todoData, _todoListEditTargetId);
            if (list == null) { TodoListEditPanel.Visibility = Visibility.Collapsed; return; }
            if (_todoData.Lists.Any(l => !ReferenceEquals(l, list) && string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                ShowSnack("已经有同名清单了", false);
                TxtTodoListEditName.Focus();
                return;
            }
            list.Name = name;
            SaveTodoData();
            TodoListEditPanel.Visibility = Visibility.Collapsed;
            _todoListEditTargetId = null;
            RenderTodoAll();
            ShowSnack($"已重命名为「{name}」", true);
        }
        else
        {
            if (_todoData.Lists.Any(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                ShowSnack("已经有同名清单了", false);
                TxtTodoListEditName.Focus();
                return;
            }
            int paletteIndex = Math.Max(0, _todoData.Lists.Count(l => !string.Equals(l.Id, TodoData.InboxListId, StringComparison.OrdinalIgnoreCase))) % TodoListPalette.Length;
            var list = new TodoList
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = name,
                Color = TodoListPalette[paletteIndex],
                SortOrder = _todoData.Lists.Count == 0 ? 1 : _todoData.Lists.Max(l => l.SortOrder) + 1,
            };
            _todoData.Lists.Add(list);
            SaveTodoData();
            TodoListEditPanel.Visibility = Visibility.Collapsed;
            _todoListEditTargetId = null;
            SetTodoView(TodoRules.ListViewKey(list.Id), saveSetting: true);
            ShowSnack($"已新建清单「{name}」", true);
        }
    }

    private void TodoListDelete_Click(object sender, RoutedEventArgs e)
    {
        string? listId = TodoRules.ListIdFromViewKey(_todoViewKey);
        var list = TodoRules.FindList(_todoData, listId);
        if (list == null || string.Equals(list.Id, TodoData.InboxListId, StringComparison.OrdinalIgnoreCase)) return;
        int count = _todoData.Items.Count(i => string.Equals(i.ListId, list.Id, StringComparison.OrdinalIgnoreCase));
        string msg = count > 0
            ? $"删除清单「{list.Name}」后，里面的 {count} 项待办会移到收集箱，不会被删除。"
            : $"确定删除清单「{list.Name}」吗？";
        if (!AppDialog.Confirm(this, "删除清单", msg, "删除清单", "取消", DialogTone.Warn)) return;
        foreach (var item in _todoData.Items.Where(i => string.Equals(i.ListId, list.Id, StringComparison.OrdinalIgnoreCase)))
            item.ListId = TodoData.InboxListId;
        _todoData.Lists.Remove(list);
        SaveTodoData();
        SetTodoView(TodoRules.ViewInbox, saveSetting: true);
        ShowSnack("已删除清单，待办已移到收集箱", true);
    }

    // ==================== 提醒与全局热键 ====================

    private void CheckTodoReminders()
    {
        if (!_todoUiReady) return;
        try
        {
            var now = DateTime.Now;
            var due = TodoRules.TakeDueReminders(_todoData, now);
            if (due.Count == 0) return;
            SaveTodoData(showError: false);
            var first = due.OrderBy(i => i.ReminderAt).First();
            string when = TodoRules.DueLabel(first, now, out bool overdue);
            if (overdue) when = "已逾期 · " + when.Replace("已逾期 · ", "");
            string msg = due.Count == 1 ? $"{first.Title}\n{when}" : $"{first.Title} 等 {due.Count} 项待办到期";
            if (msg.Length > 240) msg = msg[..240];
            _tray?.ShowBalloon("待办提醒 · Maxxing", msg);
            if (IsVisible && NavTodo?.IsChecked == true)
                ShowSnack(due.Count == 1 ? $"待办提醒：{first.Title}" : $"有 {due.Count} 项待办到期", true, 4200);
        }
        catch (Exception ex)
        {
            try { AppLog.Info("待办提醒检查失败：" + ex.Message); } catch { }
        }
    }

    private void RegisterTodoHotkey()
    {
        if (_todoHotkeyRegistered) return;
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            // Alt + Shift + A：和滴答清单一致的快速记事热键
            if (RegisterHotKey(hwnd, TodoHotkeyId, 0x0001 | 0x0004, 0x41))
            {
                _todoHotkeyHwnd = hwnd;
                _todoHotkeyRegistered = true;
            }
        }
        catch { }
    }

    private void UnregisterTodoHotkey()
    {
        if (!_todoHotkeyRegistered) return;
        try { UnregisterHotKey(_todoHotkeyHwnd, TodoHotkeyId); } catch { }
        _todoHotkeyRegistered = false;
        _todoHotkeyHwnd = IntPtr.Zero;
    }

    private void ShowTodoQuickCapture()
    {
        ShowMainWindow();
        if (NavTodo != null && NavTodo.IsChecked != true) NavTodo.IsChecked = true;
        try { Activate(); } catch { }
        FocusTodoQuickAdd();
    }

    private void StopTodoRuntime()
    {
        try { _todoReminderTimer?.Stop(); } catch { }
        UnregisterTodoHotkey();
    }
}

using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TodoApp.Models;
using TodoApp.Services;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Brush = System.Windows.Media.Brush;
using DataObject = System.Windows.DataObject;

namespace TodoApp;

public partial class MainWindow
{
    enum TodoFilter { All, Active, Done }

    static readonly (string Name, string Color)[] Priorities =
    {
        ("无", "#C9CEE0"),
        ("低", "#3DD598"),
        ("中", "#FFB627"),
        ("高", "#FF5A5F"),
    };

    readonly ObservableCollection<TodoViewModel> _all = new();   // 仅根任务
    readonly ObservableCollection<TodoViewModel> _view = new();

    // 完整创建卡：草稿附件目录 + 子任务草稿
    Guid _newDraftId = Guid.NewGuid();
    readonly ObservableCollection<TodoViewModel> _newSubs = new();
    bool _newPreviewOn;

    TodoFilter _filter = TodoFilter.All;
    int _newPriority;
    bool _ready;

    // 悬停 500ms 预览 + 移入弹窗的延迟关闭
    readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly DispatcherTimer _popupCloseTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    Border? _hoverCard;

    void InitTodo()
    {
        ListItems.ItemsSource = _view;
        _all.CollectionChanged += (_, _) => UpdateStats();
    }

    void InitTodoInputsAndTimers()
    {
        NewHourCombo.ItemsSource = HourCombo.ItemsSource;
        NewMinCombo.ItemsSource = MinCombo.ItemsSource;
        NewHourCombo.SelectedIndex = 9;
        NewMinCombo.SelectedIndex = 0;
        NewSubList.ItemsSource = _newSubs;

        DataObject.AddPastingHandler(NewDetailsBox, OnNotesPaste);

        _hoverTimer.Tick += (_, _) => OpenPreview();
        _popupCloseTimer.Tick += (_, _) =>
        {
            _popupCloseTimer.Stop();
            ClosePreview();
            _hoverCard = null;
        };
        // 窗口失活（点桌面/任务栏/Alt+Tab）时收起悬停预览，避免弹窗残留在最前
        Deactivated += (_, _) =>
        {
            _hoverTimer.Stop();
            _popupCloseTimer.Stop();
            ClosePreview();
        };
    }

    void LoadTodosOnInit()
    {
        foreach (var item in TodoStorage.Load())
        {
            var vm = new TodoViewModel(item);
            Attach(vm);
            _all.Add(vm);
        }

        MarkInitialOverdueReminders();

        _ready = true;
        ApplyFilter();
        StartReminderTimer();
        if (!TodoStorage.LastLoadFailed)
            Attachments.CleanupOrphans(_all.Select(v => v.Item));
    }

    bool TryHandleTodoKey(KeyEventArgs e) => false;

    void ApplyTodoLanguage()
    {
        HeaderTitleTb.Text = Loc.Get("HeaderTitle");
        InputHintTb.Text = Loc.Get("InputPlaceholder");
        NewDetailsHint.Text = Loc.Get("NewDetailsPlaceholder");
        AddBtn.Content = Loc.Get("Add");
        DetailsToggleBtn.Content = Loc.Get(NewDetailsPanel.Visibility == Visibility.Visible ? "Collapse" : "More");
        PriorityBtn.ToolTip = Loc.Get("PriorityTooltip");
        PriorityLabel.Text = Loc.PriorityName(_newPriority);

        // 创建卡
        NewDetailsLabelTb.Text = Loc.Get("DetailsLabel");
        NewInsertImageBtn.Content = Loc.Get("InsertImage");
        NewPreviewBtn.Content = Loc.Get(_newPreviewOn ? "Edit" : "Preview");
        NewDueLabelTb.Text = Loc.Get("DueLabel");
        NewNoDueBtn.Content = Loc.Get("NoDeadline");
        NewRemindTextTb.Text = Loc.Get("RemindText");
        NewPriorityLabelTb.Text = Loc.Get("PriorityLabel");
        NewP0.Content = Loc.PriorityName(0);
        NewP1.Content = Loc.PriorityName(1);
        NewP2.Content = Loc.PriorityName(2);
        NewP3.Content = Loc.PriorityName(3);
        NewSubHintTb.Text = Loc.Get("AddSubtaskPlaceholder");
        UpdateNewSubsLabel();
        EmptyTitleTb.Text = Loc.Get("EmptyTitle");
        EmptyHintTb.Text = Loc.Get("EmptyHint");
        EmptyHint2Tb.Text = Loc.Get("EmptyHint2");
        ClearDoneBtn.Content = Loc.Get("ClearDone");

        ApplyCalendarLanguage();
        ApplyRemindersLanguage();
        ApplyDetailLanguage();

        // 日期行（日期控件语言由 DateField 自行处理）
        if (Loc.Lang == "en")
            DateText.Text = DateTime.Now.ToString("dddd, MMM d", System.Globalization.CultureInfo.InvariantCulture);
        else
            DateText.Text = $"{DateTime.Now.Month}月{DateTime.Now.Day}日 · {DateTime.Now.ToString("dddd", new System.Globalization.CultureInfo("zh-CN"))}";
        NewDatePicker.RefreshLocale();

        foreach (var vm in _all)
            vm.RefreshLocale();

        UpdateStats();
        RefreshDetailOnLanguageChanged();
    }

    // ---------- 树订阅 / 事件 ----------

    void Attach(TodoViewModel vm)
    {
        foreach (var v in vm.Flatten())
        {
            v.PropertyChanged += Vm_PropertyChanged;
            v.Mutated += Vm_Mutated;
        }
    }

    void Detach(TodoViewModel vm)
    {
        foreach (var v in vm.Flatten())
        {
            v.PropertyChanged -= Vm_PropertyChanged;
            v.Mutated -= Vm_Mutated;
        }
    }

    void Vm_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not TodoViewModel vm) return;
        switch (e.PropertyName)
        {
            case nameof(TodoViewModel.IsDone):
                Save();
                ApplyFilter();
                break;
            case nameof(TodoViewModel.DueAt):
            case nameof(TodoViewModel.Remind):
                _notified.Remove(vm.Id); // 设置变化后允许将来再次提醒
                Save();
                break;
            case nameof(TodoViewModel.Text):
            case nameof(TodoViewModel.Details):
            case nameof(TodoViewModel.Priority):
                Save();
                break;
            // 其余（DueText/SubProgress/PreviewMeta 等派生属性）不落盘
        }
    }

    void Vm_Mutated() => Save();

    // ---------- 添加（一步创建：标题 + 详情/截止/提醒/优先级/子任务） ----------

    void AddTodo()
    {
        var text = InputBox.Text.Trim();
        if (text.Length == 0) return;

        var item = new TodoItem
        {
            Id = _newDraftId,   // 收编创建期间粘贴/插入的附件
            Text = text,
            Details = NewDetailsBox.Text.Trim(),
            Priority = _newPriority,
        };

        if (NewDatePicker.SelectedDate is DateTime dd)
        {
            int h = NewHourCombo.SelectedIndex >= 0 ? NewHourCombo.SelectedIndex : 9;
            int m = NewMinCombo.SelectedIndex >= 0 ? NewMinCombo.SelectedIndex * 5 : 0;
            item.DueAt = dd.Date.AddHours(h).AddMinutes(m);
        }
        item.Remind = NewRemindToggle.IsChecked == true;
        foreach (var s in _newSubs)
            item.Children.Add(new TodoItem { Text = s.Text.Trim(), IsDone = s.IsDone });

        var vm = new TodoViewModel(item);
        Attach(vm);
        _all.Insert(0, vm);
        ApplyFilter();
        Save();

        // 重置创建卡（保留已收编的附件），下次创建用全新草稿目录
        _newDraftId = Guid.NewGuid();
        InputBox.Clear();
        NewDetailsBox.Clear();
        NewSubBox.Clear();
        _newSubs.Clear();
        UpdateNewSubsLabel();
        NewDatePicker.SelectedDate = null;
        NewHourCombo.SelectedIndex = 9;
        NewMinCombo.SelectedIndex = 0;
        NewRemindToggle.IsChecked = false;
        SetNewPriorityRadios(_newPriority);
        SetNewPreview(false);
        NewDetailsPanel.Visibility = Visibility.Collapsed;
        DetailsToggleBtn.Content = Loc.Get("More");
        InputBox.Focus();
    }

    void AddBtn_Click(object sender, RoutedEventArgs e) => AddTodo();

    void InputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            AddTodo();
        }
    }

    void DetailsToggleBtn_Click(object sender, RoutedEventArgs e)
    {
        if (NewDetailsPanel.Visibility == Visibility.Visible)
        {
            // 收起只隐藏面板，保留已填内容（未提交的草稿附件由下次启动的孤儿清理兜底）
            NewDetailsPanel.Visibility = Visibility.Collapsed;
            DetailsToggleBtn.Content = Loc.Get("More");
            InputBox.Focus();
        }
        else
        {
            SetNewPriorityRadios(_newPriority);
            NewDetailsPanel.Visibility = Visibility.Visible;
            DetailsToggleBtn.Content = Loc.Get("Collapse");
            NewDetailsBox.Focus();
        }
    }

    void SetNewPriorityRadios(int p)
    {
        NewP0.IsChecked = p == 0;
        NewP1.IsChecked = p == 1;
        NewP2.IsChecked = p == 2;
        NewP3.IsChecked = p == 3;
    }

    void NewP_Checked(object sender, RoutedEventArgs e)
    {
        if (NewP0 == null) return; // 模板初始化期
        int p = NewP1.IsChecked == true ? 1 : NewP2.IsChecked == true ? 2 : NewP3.IsChecked == true ? 3 : 0;
        if (p == _newPriority) return;
        _newPriority = p;
        PriorityDot.Fill = BrushOf(Priorities[p].Color);
        PriorityLabel.Text = Loc.PriorityName(p);
    }

    void NewNoDueBtn_Click(object sender, RoutedEventArgs e)
    {
        NewDatePicker.SelectedDate = null;
        NewDatePicker.FocusField();
    }

    void NewInsertImageBtn_Click(object sender, RoutedEventArgs e)
        => InsertImageFor(NewDetailsBox, _newDraftId);

    void NewPreviewBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!_newPreviewOn)
        {
            MarkdownLite.Render(NewPreviewPanel, NewDetailsBox.Text, name => Attachments.GetPath(_newDraftId, name));
            SetNewPreview(true);
        }
        else
            SetNewPreview(false);
    }

    void SetNewPreview(bool on)
    {
        _newPreviewOn = on;
        NewEditArea.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        NewPreviewHost.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        NewPreviewBtn.Content = Loc.Get(on ? "Edit" : "Preview");
    }

    void NewSubBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var text = NewSubBox.Text.Trim();
        if (text.Length == 0) return;
        e.Handled = true;
        _newSubs.Add(new TodoViewModel(new TodoItem { Text = text }));
        NewSubBox.Clear();
        UpdateNewSubsLabel();
        NewSubBox.Focus();
    }

    void UpdateNewSubsLabel()
        => NewSubsLabelTb.Text = $"{Loc.Get("SubtasksLabel")} {_newSubs.Count}";

    void NewDetailsBox_KeyDown(object sender, KeyEventArgs e)
    {
        // Ctrl+Enter 在多行详情输入中直接提交整条任务
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            e.Handled = true;
            AddTodo();
        }
    }

    void PriorityBtn_Click(object sender, RoutedEventArgs e)
    {
        _newPriority = (_newPriority + 1) % Priorities.Length;
        PriorityDot.Fill = BrushOf(Priorities[_newPriority].Color);
        PriorityLabel.Text = Loc.PriorityName(_newPriority);
    }

    // ---------- 卡片：悬停预览 + 点击详情 + 子级展开 ----------

    void Card_MouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is Border card)
        {
            // 从一张卡片移到另一张时，先关掉上一张的弹窗并取消挂起的关闭，避免竞态
            _popupCloseTimer.Stop();
            if (_hoverCard != null && !ReferenceEquals(_hoverCard, card))
                ClosePreview();
            _hoverCard = card;
            _hoverTimer.Stop();
            _hoverTimer.Start();
        }
    }

    void Card_MouseLeave(object sender, MouseEventArgs e)
    {
        _hoverTimer.Stop();
        // 延迟关闭：给鼠标移入预览弹窗留时间
        _popupCloseTimer.Stop();
        _popupCloseTimer.Start();
    }

    void PreviewPopup_Enter(object sender, MouseEventArgs e) => _popupCloseTimer.Stop();

    void PreviewPopup_Leave(object sender, MouseEventArgs e)
    {
        _popupCloseTimer.Stop();
        ClosePreview();
        _hoverCard = null;
    }

    void Card_Click(object sender, MouseButtonEventArgs e)
    {
        _hoverTimer.Stop();
        ClosePreview();
        if (sender is Border { DataContext: TodoViewModel vm })
        {
            OpenDetail(vm);
            e.Handled = true;
        }
    }

    void ChevronBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TodoViewModel vm })
        {
            if (vm.HasSubs)
                vm.IsExpanded = !vm.IsExpanded;
            else
                OpenDetail(vm);
        }
    }

    void OpenPreview()
    {
        if (_hoverCard == null) return;
        if (FindChild<Popup>(_hoverCard) is { } popup)
            popup.IsOpen = true;
    }

    void ClosePreview()
    {
        if (_hoverCard == null) return;
        if (FindChild<Popup>(_hoverCard) is { } popup)
            popup.IsOpen = false;
    }

    /// <summary>预览弹窗不捕获鼠标；点击弹窗本身时放行给弹层的打开处理</summary>
    void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src && FindParent<Popup>(src) != null)
            return; // 点击的是悬停预览弹窗，交给它自己的处理
        _hoverTimer.Stop();
        ClosePreview();
    }

    /// <summary>点击悬停预览弹窗 = 打开对应待办的详情</summary>
    void PreviewPopup_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border b || b.DataContext is not TodoViewModel vm) return;
        _hoverTimer.Stop();
        _hoverCard = null;
        if (b.Parent is Popup pp) pp.IsOpen = false;
        OpenDetail(vm);
        e.Handled = true;
    }

    // ---------- 一键展开 / 收起 ----------

    void ToggleAllBtn_Click(object sender, RoutedEventArgs e)
    {
        var target = !AllExpanded();
        foreach (var v in _all.SelectMany(v => v.Flatten()))
            if (v.HasSubs)
                v.IsExpanded = target;
        UpdateToggleAllBtn();
    }

    bool AllExpanded() =>
        _all.SelectMany(v => v.Flatten()).All(v => !v.HasSubs || v.IsExpanded);

    void UpdateToggleAllBtn()
    {
        var anySubs = _all.SelectMany(v => v.Flatten()).Any(v => v.HasSubs);
        ToggleAllBtn.Visibility = anySubs ? Visibility.Visible : Visibility.Collapsed;
        ToggleAllBtn.Content = Loc.Get(AllExpanded() ? "CollapseAll" : "ExpandAll");
    }

    // ---------- 删除（树形：递归清附件与提醒状态） ----------

    void DeleteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TodoViewModel vm })
            RemoveVm(vm);
    }

    void RemoveVm(TodoViewModel vm)
    {
        foreach (var d in vm.Flatten())
        {
            Detach(d);
            Attachments.DeleteAll(d.Id);
            _notified.Remove(d.Id);
        }
        if (vm.Parent != null)
            vm.Parent.Children.Remove(vm);   // 触发父级 Mutated → 保存
        else
            _all.Remove(vm);
        Save();
        UpdateStats();
        if (vm.Parent == null) ApplyFilter();
    }

    void ClearDoneBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (var vm in _all.Where(v => v.IsDone).ToList())
            RemoveVm(vm);
        Save();
        ApplyFilter();
    }

    // ---------- 筛选（树内任一节点命中即显示该根） ----------

    void Filter_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _filter = sender == FilterActive ? TodoFilter.Active
                : sender == FilterDone ? TodoFilter.Done
                : TodoFilter.All;
        ApplyFilter();
    }

    void ApplyFilter()
    {
        _view.Clear();
        foreach (var vm in _all.Where(MatchesRoot))
            _view.Add(vm);
        UpdateStats();
    }

    bool MatchesRoot(TodoViewModel vm) => _filter switch
    {
        TodoFilter.Active => vm.TreeMatches(v => !v.IsDone),
        TodoFilter.Done => vm.TreeMatches(v => v.IsDone),
        _ => true,
    };

    // ---------- 状态刷新 ----------

    void UpdateStats()
    {
        var total = _all.Count;
        var done = _all.Count(v => v.IsDone);

        FilterAll.Content = $"{Loc.Get("FilterAll")} {total}";
        FilterActive.Content = $"{Loc.Get("FilterActive")} {total - done}";
        FilterDone.Content = $"{Loc.Get("FilterDone")} {done}";

        DoneText.Text = Loc.F("DoneFmt", done, total);
        DoneBar.Value = total == 0 ? 0 : done * 100.0 / total;
        ClearDoneBtn.Visibility = done > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = _view.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateToggleAllBtn();
    }

    void Save()
    {
        TodoStorage.Save(_all.Select(v => v.Item));
        if (_calMode) BuildCalendar(); // 增删/完成/改期即时反映到日历
    }

    static Brush BrushOf(string hex)
    {
        var brush = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    static T? FindChild<T>(DependencyObject? parent) where T : DependencyObject
    {
        if (parent == null) return null;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found) return found;
            if (FindChild<T>(child) is { } nested) return nested;
        }
        return null;
    }

    static T? FindParent<T>(DependencyObject? o) where T : DependencyObject
    {
        while (o != null)
        {
            if (o is T found) return found;
            o = VisualTreeHelper.GetParent(o) ??
                (o is FrameworkElement or FrameworkContentElement
                    ? LogicalTreeHelper.GetParent(o)
                    : null);
        }
        return null;
    }
}

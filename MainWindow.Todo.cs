using System.Collections.ObjectModel;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TodoApp.Models;
using TodoApp.Services;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Brush = System.Windows.Media.Brush;
using DataObject = System.Windows.DataObject;
using DragEventArgs = System.Windows.DragEventArgs;
using TextBox = System.Windows.Controls.TextBox;
using CheckBox = System.Windows.Controls.CheckBox;
using Button = System.Windows.Controls.Button;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using DragDropEffects = System.Windows.DragDropEffects;

namespace TodoApp;

public partial class MainWindow
{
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

    TodoStatusFilter _filter = TodoStatusFilter.All;
    TodoQuickFilter _quickFilter = TodoQuickFilter.None;
    TodoSortMode _sortMode = TodoSortMode.Manual;
    string _searchQuery = "";
    int _newPriority;
    TodoRecurrence _newRecurrence = TodoRecurrence.None;
    bool _ready;
    bool _combosReady;
    bool _suppressSave;

    // 悬停 500ms 预览 + 移入弹窗的延迟关闭 + 异步图片缓存
    readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly DispatcherTimer _popupCloseTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly TodoPreviewLoader _previewLoader = new(32);
    CancellationTokenSource? _previewCts;
    Border? _hoverCard;

    // 防抖保存（接入 Services.TodoStorage.ScheduleSave / Flush / CancelPendingSave）
    bool _saveSuppressedByRestore;

    // 删除后 5 秒撤销
    sealed record DeletedEntry(TodoViewModel Vm, TodoViewModel? Parent, int Index, List<Guid> TreeIds);
    readonly DispatcherTimer _undoTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    List<DeletedEntry>? _pendingUndo;

    // 同级拖拽调序
    System.Windows.Point _dragStartPoint;
    TodoViewModel? _dragCandidateVm;
    bool _isDraggingTodo;
    Border? _dragHoverCard;

    // 右键「移到…」目标选择器
    TodoViewModel? _moveSourceVm;
    bool _addingSubtaskPrompt;

    void InitTodo()
    {
        ListItems.ItemsSource = _view;
        _all.CollectionChanged += (_, _) => UpdateStats();
        _undoTimer.Tick += (_, _) => CommitPendingUndo();
        Services.Theme.Changed += _ =>
        {
            if (_ready && _calMode)
                BuildCalendar();
        };
    }

    void InitTodoInputsAndTimers()
    {
        // 直接赋数据源，不从 HourCombo/MinCombo 拷贝：它们的数据源在 InitDetail 里才赋值（此处还是 null），
        // 且 MinCombo 的数据源会被 SetMinuteCombo 整体替换
        NewHourCombo.ItemsSource = Enumerable.Range(0, 24).Select(i => $"{i:00}").ToList();
        NewMinCombo.ItemsSource = Enumerable.Range(0, 12).Select(i => $"{i * 5:00}").ToList();
        NewHourCombo.SelectedIndex = 9;
        NewMinCombo.SelectedIndex = 0;
        NewSubList.ItemsSource = _newSubs;
        NewDatePicker.DatePicked += NewDatePicker_DatePicked;
        UpdateNewRemindEnabled();

        DataObject.AddPastingHandler(NewDetailsBox, OnNotesPaste);

        _hoverTimer.Tick += (_, _) =>
        {
            _hoverTimer.Stop();
            OpenPreview();
        };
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
        RestoreTodoViewState();

        _ready = true;
        if (_settings.TodoCalendarView)
            SetCalendarMode(true, save: false);
        else
            ApplyFilter();
        StartReminderTimer();
        if (!TodoStorage.LastLoadFailed)
            Attachments.CleanupOrphans(_all.Select(v => v.Item));
    }

    void RestoreTodoViewState()
    {
        var (status, quick) = TodoQuery.ParseTodoFilter(_settings.TodoFilter);
        _filter = status;
        _quickFilter = quick;
        _sortMode = TodoQuery.ParseTodoSort(_settings.TodoSort);

        FilterAll.IsChecked = status == TodoStatusFilter.All;
        FilterActive.IsChecked = status == TodoStatusFilter.Active;
        FilterDone.IsChecked = status == TodoStatusFilter.Done;
        QuickTodayBtn.IsChecked = quick == TodoQuickFilter.Today;
        QuickOverdueBtn.IsChecked = quick == TodoQuickFilter.Overdue;

        var prevCombos = _combosReady;
        _combosReady = false;
        SortCombo.SelectedIndex = (int)_sortMode;
        _combosReady = prevCombos;
    }

    void SaveTodoFilterAndSort()
    {
        if (!_ready || _saveSuppressedByRestore) return;
        _settings.TodoFilter = TodoQuery.FormatTodoFilter(_filter, _quickFilter);
        _settings.TodoSort = TodoQuery.FormatTodoSort(_sortMode);
        _settings.Save();
    }

    /// <summary>供 shell OnClosed 调用：提交挂起删除的附件并同步刷出待办保存</summary>
    public void FlushTodoOnClose()
    {
        if (_saveSuppressedByRestore) return;
        CommitPendingUndo();
        TodoStorage.Flush();
    }

    // 兼容 MainWindow.xaml.cs OnClosed 既有调用，待 shell 切换为 FlushTodoOnClose()
    void Save() => FlushTodoOnClose();

    /// <summary>供 shell 备份恢复调用：取消挂起的写盘与撤销任务，防止覆盖刚恢复的备份</summary>
    public void CancelTodoPendingSave()
    {
        _saveSuppressedByRestore = true;
        // 挂起的删除按已提交处理：附件随任务一起删掉，不留无主文件（撤销提示条与计时器一并收起）
        CommitPendingUndo();
        TodoStorage.CancelPendingSave();
    }

    /// <summary>导入失败时撤销 <see cref="CancelTodoPendingSave"/> 留下的保存抑制，待办恢复可写</summary>
    public void ResetRestoreSuppression() => _saveSuppressedByRestore = false;

    void ScheduleTodoSave(bool refreshCalendar = true)
    {
        if (_suppressSave || _saveSuppressedByRestore) return;
        TodoStorage.ScheduleSave(() => _all.Select(v => v.Item).ToList());
        if (refreshCalendar && _calMode)
            BuildCalendar();
    }

    // 三存储写盘失败（磁盘满/只读/杀软长期占用）：界面看似一切正常、落盘全败，必须给用户一个可见信号。
    // 托盘警告 30 秒内合并为一次，避免持续故障期间反复弹气泡。
    const int SaveFailedNoticeThrottleMs = 30_000;
    long _saveFailedNoticeAt;

    /// <summary>上次弹出「保存失败」托盘警告的时刻（Environment.TickCount64，0=从未）；节流用，供测试观测</summary>
    internal long SaveFailedNoticeAt => Volatile.Read(ref _saveFailedNoticeAt);

    /// <summary>TodoStorage/AppSettings/LauncherStorage 的 SaveFailed 订阅入口：可能在后台写线程触发，切回 UI 线程再碰托盘</summary>
    void OnStorageSaveFailed(Exception ex)
    {
        if (Dispatcher.CheckAccess()) PresentStorageSaveFailure();
        else Dispatcher.BeginInvoke(() => PresentStorageSaveFailure());
    }

    void PresentStorageSaveFailure()
    {
        var now = Environment.TickCount64;
        var last = Volatile.Read(ref _saveFailedNoticeAt);
        if (last != 0 && now - last < SaveFailedNoticeThrottleMs) return;
        Volatile.Write(ref _saveFailedNoticeAt, now);
        ShowTrayWarning(Loc.Get("Shell.SaveFailedTitle"), Loc.Get("Shell.SaveFailedMsg"));
    }

    // ---------- 键盘工作流（通过 Window_PreviewKeyDown 调用） ----------

    bool TryHandleTodoKey(KeyEventArgs e)
    {
        if (_tab != ToolTab.Todo || TodoView.Visibility != Visibility.Visible)
            return false;
        if (DetailOverlay.Visibility == Visibility.Visible || SettingsOverlay.Visibility == Visibility.Visible)
            return false;

        if (MoveOverlay.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape)
            {
                CloseMoveOverlay();
                e.Handled = true;
                return true;
            }
            return false;
        }

        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.Control && e.Key == Key.F)
        {
            if (_calMode) ToggleCalendar();
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
            return true;
        }
        if (mods == ModifierKeys.Control && e.Key == Key.N)
        {
            if (_calMode) ToggleCalendar();
            InputBox.Focus();
            InputBox.SelectAll();
            e.Handled = true;
            return true;
        }

        if (ReferenceEquals(Keyboard.FocusedElement, SearchBox))
        {
            if (e.Key == Key.Escape)
            {
                if (!string.IsNullOrEmpty(SearchBox.Text))
                    SearchBox.Clear();
                else if (!TryCollapseOpenTodoDropdownOrNewDetails())
                    FocusTodoListOrInput();
                e.Handled = true;
                return true;
            }
            if ((e.Key == Key.Down || e.Key == Key.Enter) && _view.Count > 0 && !_calMode)
            {
                SelectAndFocusTodoIndex(ListItems.SelectedIndex >= 0 ? ListItems.SelectedIndex : 0);
                e.Handled = true;
                return true;
            }
            return false;
        }

        if (e.Key == Key.Escape && TryCollapseOpenTodoDropdownOrNewDetails())
        {
            e.Handled = true;
            return true;
        }

        if (ReferenceEquals(Keyboard.FocusedElement, InputBox) &&
            e.Key == Key.Down && !_calMode && _view.Count > 0)
        {
            SelectAndFocusTodoIndex(0);
            e.Handled = true;
            return true;
        }

        if (_calMode) return false;

        var focused = Keyboard.FocusedElement as DependencyObject;
        if (focused is System.Windows.Controls.Primitives.TextBoxBase ||
            FindParent<System.Windows.Controls.Primitives.TextBoxBase>(focused) != null)
            return false;

        if (e.Key == Key.Down && _view.Count > 0)
        {
            int cur = ListItems.SelectedIndex;
            int next = cur < 0 ? 0 : Math.Min(_view.Count - 1, cur + 1);
            SelectAndFocusTodoIndex(next);
            e.Handled = true;
            return true;
        }
        if (e.Key == Key.Up && _view.Count > 0)
        {
            int cur = ListItems.SelectedIndex;
            int prev = cur < 0 ? _view.Count - 1 : Math.Max(0, cur - 1);
            SelectAndFocusTodoIndex(prev);
            e.Handled = true;
            return true;
        }

        if (!IsFocusOnTodoList(focused))
            return false;

        if (ListItems.SelectedItem is not TodoViewModel selected)
            return false;

        if (e.Key == Key.Space)
        {
            if (focused is CheckBox || focused is ButtonBase)
                return false;
            selected.IsDone = !selected.IsDone;
            e.Handled = true;
            return true;
        }
        if (e.Key == Key.Enter)
        {
            if (focused is ButtonBase)
                return false;
            OpenDetail(selected);
            e.Handled = true;
            return true;
        }
        if (e.Key == Key.Delete)
        {
            DeleteWithUndo([selected]);
            e.Handled = true;
            return true;
        }

        return false;
    }

    bool IsFocusOnTodoList(DependencyObject? focused)
    {
        if (focused == null) return false;
        return ReferenceEquals(focused, ListItems) || FindParent<ListBoxItem>(focused) != null && IsDescendantOf(focused, ListItems);
    }

    void FocusTodoListOrInput()
    {
        if (_view.Count > 0 && !_calMode)
            SelectAndFocusTodoIndex(ListItems.SelectedIndex >= 0 ? ListItems.SelectedIndex : 0);
        else
            InputBox.Focus();
    }

    bool TryCollapseOpenTodoDropdownOrNewDetails()
    {
        if (SortCombo.IsDropDownOpen) { SortCombo.IsDropDownOpen = false; SortCombo.Focus(); return true; }
        if (NewHourCombo.IsDropDownOpen) { NewHourCombo.IsDropDownOpen = false; NewHourCombo.Focus(); return true; }
        if (NewMinCombo.IsDropDownOpen) { NewMinCombo.IsDropDownOpen = false; NewMinCombo.Focus(); return true; }
        if (NewRecurrenceCombo.IsDropDownOpen) { NewRecurrenceCombo.IsDropDownOpen = false; NewRecurrenceCombo.Focus(); return true; }
        if (NewDatePicker.FindName("CalPopup") is Popup { IsOpen: true } calPopup)
        {
            calPopup.IsOpen = false;
            NewDatePicker.FocusField();
            return true;
        }
        if (NewDetailsPanel.Visibility == Visibility.Visible)
        {
            CollapseNewDetailsPanel();
            return true;
        }
        return false;
    }

    void CollapseNewDetailsPanel()
    {
        NewDetailsPanel.Visibility = Visibility.Collapsed;
        DetailsToggleBtn.Content = Loc.Get("More");
        InputBox.Focus();
    }

    TodoViewModel? FindVmById(Guid id)
    {
        foreach (var root in _all)
            foreach (var node in root.Flatten())
                if (node.Id == id)
                    return node;
        return null;
    }

    void FocusTaskItem(Guid todoId)
    {
        if (_calMode)
        {
            foreach (var cb in FindChildren<CheckBox>(CalTaskList))
            {
                if (cb.Tag is Guid id && id == todoId)
                {
                    cb.Focus();
                    return;
                }
            }
            CalTodayBtn.Focus();
            return;
        }

        for (int i = 0; i < _view.Count; i++)
        {
            var root = _view[i];
            if (root.Id == todoId)
            {
                SelectAndFocusTodoIndex(i);
                return;
            }
            foreach (var node in root.Flatten())
            {
                if (node.Id == todoId)
                {
                    FocusSubtaskInRootContainer(i, root, todoId);
                    return;
                }
            }
        }
    }

    void FocusSubtaskInRootContainer(int rootIdx, TodoViewModel root, Guid todoId)
    {
        ListItems.SelectedIndex = rootIdx;
        ListItems.ScrollIntoView(root);
        if (ListItems.ItemContainerGenerator.ContainerFromIndex(rootIdx) is ListBoxItem lbi)
        {
            FocusTargetInsideContainer(lbi, todoId);
        }
        else
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (rootIdx >= 0 && rootIdx < _view.Count && ReferenceEquals(_view[rootIdx], root))
                {
                    ListItems.ScrollIntoView(root);
                    if (ListItems.ItemContainerGenerator.ContainerFromIndex(rootIdx) is ListBoxItem delayed)
                        FocusTargetInsideContainer(delayed, todoId);
                }
            }, DispatcherPriority.Loaded);
        }
    }

    static void FocusTargetInsideContainer(ListBoxItem lbi, Guid todoId)
    {
        foreach (var cb in FindChildren<CheckBox>(lbi))
        {
            if (cb.DataContext is TodoViewModel vm && vm.Id == todoId && cb.IsVisible && cb.Focusable)
            {
                cb.Focus();
                return;
            }
        }
        lbi.Focus();
    }

    void SelectAndFocusTodoIndex(int idx)
    {
        if (idx < 0 || idx >= _view.Count) return;
        ListItems.SelectedIndex = idx;
        var item = _view[idx];
        ListItems.ScrollIntoView(item);
        if (ListItems.ItemContainerGenerator.ContainerFromIndex(idx) is ListBoxItem lbi)
        {
            lbi.Focus();
        }
        else
        {
            Dispatcher.BeginInvoke(() =>
            {
                ListItems.ScrollIntoView(item);
                if (ListItems.ItemContainerGenerator.ContainerFromIndex(idx) is ListBoxItem delayed)
                    delayed.Focus();
            }, DispatcherPriority.Loaded);
        }
    }

    void ListItems_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 保留选择供键盘工作流使用
    }

    void ListItems_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (Math.Abs(e.VerticalChange) > 0.1 || Math.Abs(e.HorizontalChange) > 0.1)
        {
            _hoverTimer.Stop();
            ClosePreview();
            _hoverCard = null;
        }
    }

    // ---------- 本地化 ----------

    void ApplyTodoLanguage()
    {
        HeaderTitleTb.Text = Loc.Get("HeaderTitle");
        InputHintTb.Text = Loc.Get("InputPlaceholder");
        NewDetailsHint.Text = Loc.Get("NewDetailsPlaceholder");
        AddBtn.Content = Loc.Get("Add");
        DetailsToggleBtn.Content = Loc.Get(NewDetailsPanel.Visibility == Visibility.Visible ? "Collapse" : "More");
        PriorityBtn.ToolTip = Loc.Get("PriorityTooltip");
        PriorityLabel.Text = Loc.PriorityName(_newPriority);
        UpdatePriorityButtonAutomationName();

        SearchHintTb.Text = Loc.Get("Todo.SearchPlaceholder");
        QuickTodayBtn.Content = Loc.Get("Todo.QuickToday");
        QuickOverdueBtn.Content = Loc.Get("Todo.QuickOverdue");
        SortCombo.ToolTip = Loc.Get("Todo.SortTip");
        RebuildSortAndRecurrenceCombos();

        // 创建卡
        NewDetailsLabelTb.Text = Loc.Get("DetailsLabel");
        NewInsertImageBtn.Content = Loc.Get("InsertImage");
        NewPreviewBtn.Content = Loc.Get(_newPreviewOn ? "Edit" : "Preview");
        NewDueLabelTb.Text = Loc.Get("DueLabel");
        NewNoDueBtn.Content = Loc.Get("NoDeadline");
        NewRemindTextTb.Text = Loc.Get("RemindText");
        NewPriorityLabelTb.Text = Loc.Get("PriorityLabel");
        NewRecurrenceLabelTb.Text = Loc.Get("Todo.RecurrenceLabel");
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
        UndoBtn.Content = Loc.Get("Todo.Undo");
        MoveSearchHintTb.Text = Loc.Get("Todo.MoveSearchHint");
        MoveCancelBtn.Content = Loc.Get("Cancel");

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

    void RebuildSortAndRecurrenceCombos()
    {
        _combosReady = false;

        var sortSel = _sortMode;
        SortCombo.Items.Clear();
        SortCombo.Items.Add(new ComboBoxItem { Content = Loc.Get("Todo.SortDefault"), Tag = TodoSortMode.Manual });
        SortCombo.Items.Add(new ComboBoxItem { Content = Loc.Get("Todo.SortPriority"), Tag = TodoSortMode.Priority });
        SortCombo.Items.Add(new ComboBoxItem { Content = Loc.Get("Todo.SortDue"), Tag = TodoSortMode.DueAt });
        SortCombo.Items.Add(new ComboBoxItem { Content = Loc.Get("Todo.SortCreated"), Tag = TodoSortMode.CreatedAt });
        SortCombo.SelectedIndex = (int)sortSel;

        PopulateRecurrenceCombo(NewRecurrenceCombo, _newRecurrence);
        PopulateRecurrenceCombo(DetailRecurrenceCombo, _detailVm?.Recurrence ?? TodoRecurrence.None);

        _combosReady = true;
    }

    static void PopulateRecurrenceCombo(System.Windows.Controls.ComboBox combo, TodoRecurrence current)
    {
        combo.Items.Clear();
        foreach (TodoRecurrence r in Enum.GetValues<TodoRecurrence>())
            combo.Items.Add(new ComboBoxItem { Content = TodoQuery.RecurrenceLabel(r), Tag = r });
        combo.SelectedIndex = (int)current;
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
                if (vm.IsDone && vm.Recurrence != TodoRecurrence.None && !vm.Item.RecurrenceSpawned)
                    SpawnNextOccurrence(vm);
                else if (!vm.IsDone && vm.Item.RecurrenceSpawned)
                    RetractSpawnedOccurrence(vm);
                ScheduleTodoSave();
                ApplyFilter();
                RescheduleReminderTimer();
                break;
            case nameof(TodoViewModel.DueAt):
            case nameof(TodoViewModel.Remind):
                _notified.Remove(vm.Id); // 设置变化后允许将来再次提醒
                ScheduleTodoSave();
                ApplyFilter();
                RescheduleReminderTimer();
                break;
            case nameof(TodoViewModel.IsExpanded):
                ScheduleTodoSave(refreshCalendar: false);
                UpdateToggleAllBtn();
                break;
            case nameof(TodoViewModel.Text):
            case nameof(TodoViewModel.Details):
                ScheduleTodoSave(refreshCalendar: e.PropertyName == nameof(TodoViewModel.Text));
                if (!string.IsNullOrEmpty(_searchQuery))
                    ApplyFilter();
                break;
            case nameof(TodoViewModel.Priority):
                ScheduleTodoSave();
                // 截止时间排序下优先级是次键（TodoQuery.CompareItems），变化后同样要重算
                if (_sortMode is TodoSortMode.Priority or TodoSortMode.DueAt)
                    ApplyFilter();
                break;
            case nameof(TodoViewModel.Recurrence):
                ScheduleTodoSave();
                break;
            // 其余（DueText/SubProgress/PreviewMeta 等派生属性）不落盘
        }
    }

    void Vm_Mutated()
    {
        ScheduleTodoSave();
        RescheduleReminderTimer();
    }

    void SpawnNextOccurrence(TodoViewModel completedVm)
    {
        completedVm.Item.RecurrenceSpawned = true;
        var nextItem = TodoQuery.CreateNextOccurrence(completedVm.Item, DateTime.Today);
        completedVm.Item.SpawnedNextId = nextItem.Id;
        CopyTodoAttachments(completedVm.Item, nextItem);

        var nextVm = new TodoViewModel(nextItem, completedVm.Parent, completedVm.Level);
        Attach(nextVm);
        if (completedVm.Parent is { } parent)
        {
            int idx = parent.Children.IndexOf(completedVm);
            parent.Children.Insert(idx >= 0 ? idx : 0, nextVm);
        }
        else
        {
            int idx = _all.IndexOf(completedVm);
            _all.Insert(idx >= 0 ? idx : 0, nextVm);
        }
    }

    void RetractSpawnedOccurrence(TodoViewModel completedVm)
    {
        var spawnedId = completedVm.Item.SpawnedNextId;
        if (spawnedId is not Guid id || id == Guid.Empty)
            return; // 旧版数据只有 RecurrenceSpawned、没有下一期 Id：无从撤回，保持标记以免再次勾选生成重复的下一期
        var spawned = FindVmById(id);
        if (spawned == null && IsPendingUndo(id))
            return; // 下一期还在 5 秒撤销窗口里（可被撤销复活）：视作仍然存活、保留标记，避免复活后再勾选生成重复的下一期
        completedVm.Item.RecurrenceSpawned = false;
        completedVm.Item.SpawnedNextId = null;
        if (spawned == null) return;

        if (_detailVm != null && spawned.Flatten().Any(d => ReferenceEquals(d, _detailVm)))
            CloseDetail();

        _suppressSave = true;
        try
        {
            foreach (var node in spawned.Flatten().ToList())
            {
                Detach(node);
                _notified.Remove(node.Id);
                Attachments.DeleteAll(node.Id);
            }

            var list = spawned.Parent != null ? spawned.Parent.Children : _all;
            list.Remove(spawned);
        }
        finally
        {
            _suppressSave = false;
        }

        ApplyFilter();
        RescheduleReminderTimer();
        ForgetReminders(new[] { spawned }); // 被撤回的下一期同步退出提醒队列/横幅
    }

    // Markdown 图片语法：![替代文字](附件名)；第 2 组是附件名
    const string MdImagePattern = @"!\[([^\]]*)\]\(([^)\s]+)\)";

    static void CopyTodoAttachments(TodoItem src, TodoItem dst)
    {
        if (!string.IsNullOrEmpty(src.Details))
        {
            var details = src.Details;
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(details, MdImagePattern))
            {
                var oldName = m.Groups[2].Value;
                if (map.ContainsKey(oldName)) continue;
                var fullPath = Attachments.GetPath(src.Id, oldName);
                if (fullPath != null)
                {
                    var copied = Attachments.AddCopy(dst.Id, fullPath);
                    if (copied != null) map[oldName] = copied;
                }
            }
            // 只改写图片语法里的附件名，不做全文替换：详情里提到同一文件名的普通文字（如「旧稿见 (a.png)」）必须原样保留
            details = System.Text.RegularExpressions.Regex.Replace(details, MdImagePattern, m =>
                map.TryGetValue(m.Groups[2].Value, out var newName)
                    ? $"![{m.Groups[1].Value}]({newName})"
                    : m.Value);
            dst.Details = details;
        }
        for (int i = 0; i < src.Children.Count && i < dst.Children.Count; i++)
            CopyTodoAttachments(src.Children[i], dst.Children[i]);
    }

    // ---------- 添加（一步创建：标题 + 详情/截止/提醒/优先级/重复/子任务） ----------

    void AddTodo()
    {
        var text = InputBox.Text.Trim();
        if (text.Length == 0) return;

        foreach (var tb in FindChildren<TextBox>(NewSubList))
            tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();

        var item = new TodoItem
        {
            Id = _newDraftId,   // 收编创建期间粘贴/插入的附件
            Text = text,
            Details = NewDetailsBox.Text.Trim(),
            Priority = _newPriority,
            Recurrence = _newRecurrence,
        };

        if (NewDatePicker.SelectedDate is DateTime dd)
        {
            int h = NewHourCombo.SelectedIndex >= 0 ? NewHourCombo.SelectedIndex : 9;
            int m = NewMinCombo.SelectedIndex >= 0 ? NewMinCombo.SelectedIndex * 5 : 0;
            item.DueAt = dd.Date.AddHours(h).AddMinutes(m);
            item.Remind = NewRemindToggle.IsChecked == true;
        }
        TodoQuery.SyncMonthlyAnchorDay(item); // 每月重复：记下锚日（绕过了 VM 的属性 setter）
        foreach (var s in _newSubs)
            item.Children.Add(new TodoItem { Text = s.Text.Trim(), IsDone = s.IsDone });

        var vm = new TodoViewModel(item);
        Attach(vm);
        _all.Insert(0, vm);
        ApplyFilter();
        RevealNewlyCreated(vm);
        ScheduleTodoSave();
        RescheduleReminderTimer();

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
        UpdateNewRemindEnabled();
        _newRecurrence = TodoRecurrence.None;
        if (_combosReady) NewRecurrenceCombo.SelectedIndex = 0;
        SetNewPriorityRadios(_newPriority);
        SetNewPreview(false);
        NewDetailsPanel.Visibility = Visibility.Collapsed;
        DetailsToggleBtn.Content = Loc.Get("More");
        InputBox.Focus();
    }

    void AddBtn_Click(object sender, RoutedEventArgs e) => AddTodo();

    /// <summary>
    /// 新任务不符合当前筛选/搜索时，清空搜索并切回「全部」并选中它：
    /// 用户刚输入的任务必须看得到，否则输入框清空、列表照旧为空，会以为没创建成功而重复输入。
    /// 日历模式不按筛选隐藏任务，无需处理。
    /// </summary>
    void RevealNewlyCreated(TodoViewModel vm)
    {
        if (_calMode || _view.Contains(vm)) return;

        if (SearchBox.Text.Length > 0) SearchBox.Clear();                        // TextChanged → 清 _searchQuery 并重算
        if (QuickTodayBtn.IsChecked == true) QuickTodayBtn.IsChecked = false;    // Checked/Unchecked → 复位 _quickFilter
        if (QuickOverdueBtn.IsChecked == true) QuickOverdueBtn.IsChecked = false;
        if (FilterAll.IsChecked != true) FilterAll.IsChecked = true;            // Filter_Checked → _filter = All
        if (!_view.Contains(vm)) ApplyFilter();

        if (_view.Contains(vm))
        {
            ListItems.SelectedItem = vm;
            ListItems.ScrollIntoView(vm);
        }
    }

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
            CollapseNewDetailsPanel();
        }
        else
        {
            SetNewPriorityRadios(_newPriority);
            UpdateNewRemindEnabled();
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
        UpdatePriorityButtonAutomationName();
    }

    void NewDatePicker_DatePicked() => UpdateNewRemindEnabled();

    void NewNoDueBtn_Click(object sender, RoutedEventArgs e)
    {
        NewDatePicker.Clear();
        UpdateNewRemindEnabled();
        NewDatePicker.FocusField();
    }

    void UpdateNewRemindEnabled()
    {
        if (NewRemindToggle == null) return;
        bool hasDue = NewDatePicker.SelectedDate != null;
        NewRemindToggle.IsEnabled = hasDue;
        NewRemindToggle.Opacity = hasDue ? 1.0 : 0.45;
        if (!hasDue) NewRemindToggle.IsChecked = false;
    }

    void NewRecurrenceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_combosReady || NewRecurrenceCombo.SelectedItem is not ComboBoxItem { Tag: TodoRecurrence r }) return;
        _newRecurrence = r;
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
        UpdatePriorityButtonAutomationName();
    }

    void UpdatePriorityButtonAutomationName() =>
        System.Windows.Automation.AutomationProperties.SetName(
            PriorityBtn, $"{Loc.Get("PriorityLabel")}: {Loc.PriorityName(_newPriority)}");

    // ---------- 卡片：悬停预览 + 点击详情 + 子级展开 ----------

    void Card_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_isDraggingTodo) return;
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
        if (_isDraggingTodo) return;
        if (e.OriginalSource is DependencyObject src &&
            (FindParent<CheckBox>(src) != null || FindParent<ButtonBase>(src) != null))
            return;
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

    void ReplacePreviewCts(CancellationTokenSource? next)
    {
        var old = _previewCts;
        _previewCts = next;
        old?.Cancel();
        old?.Dispose();
    }

    void OpenPreview()
    {
        if (_hoverCard == null || !_hoverCard.IsVisible || _hoverCard.DataContext is not TodoViewModel vm)
            return;

        var cts = new CancellationTokenSource();
        ReplacePreviewCts(cts);
        var ct = cts.Token;

        PreviewPopupCard.DataContext = vm;
        PreviewPopup.PlacementTarget = _hoverCard;

        var imgName = vm.FirstImageName;
        if (!string.IsNullOrEmpty(imgName) && _previewLoader.TryGetCached(vm.Id, imgName, out var cached) && cached != null)
        {
            PreviewImage.Source = cached;
            PreviewImageWrap.Visibility = Visibility.Visible;
        }
        else
        {
            PreviewImage.Source = null;
            PreviewImageWrap.Visibility = Visibility.Collapsed;
            if (!string.IsNullOrEmpty(imgName))
                _ = LoadHoverPreviewImageAsync(vm, imgName, ct);
        }

        PreviewPopup.IsOpen = true;
    }

    async Task LoadHoverPreviewImageAsync(TodoViewModel vm, string imgName, CancellationToken ct)
    {
        try
        {
            var bmp = await _previewLoader.LoadAsync(vm.Id, imgName, ct);
            if (ct.IsCancellationRequested || bmp == null) return;
            await Dispatcher.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested || !PreviewPopup.IsOpen || !ReferenceEquals(PreviewPopupCard.DataContext, vm))
                    return;
                PreviewImage.Source = bmp;
                PreviewImageWrap.Visibility = Visibility.Visible;
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLog.Warn("Todo.Preview", "Failed loading hover preview image", ex);
        }
    }

    void ClosePreview()
    {
        ReplacePreviewCts(null);
        if (PreviewPopup != null)
            PreviewPopup.IsOpen = false;
    }

    /// <summary>预览弹窗不捕获鼠标；点击弹窗本身时放行给弹层的打开处理</summary>
    void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src &&
            (IsDescendantOf(src, PreviewPopupCard) || FindParent<Popup>(src) != null))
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
        ClosePreview();
        OpenDetail(vm);
        e.Handled = true;
    }

    // ---------- 同级拖拽调序 ----------

    void Card_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragCandidateVm = null;
        if (sender is not Border card || card.DataContext is not TodoViewModel vm) return;
        if (e.OriginalSource is DependencyObject src &&
            (FindParent<CheckBox>(src) != null || FindParent<ButtonBase>(src) != null || FindParent<TextBox>(src) != null))
            return;
        if (!ReferenceEquals(FindCardRoot(e.OriginalSource as DependencyObject), card))
            return;
        _dragStartPoint = e.GetPosition(card);
        _dragCandidateVm = vm;
    }

    void Card_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragCandidateVm == null || e.LeftButton != MouseButtonState.Pressed || sender is not Border card)
            return;
        if (!ReferenceEquals(card.DataContext, _dragCandidateVm))
            return;
        var pos = e.GetPosition(card);
        if (Math.Abs(pos.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        var dragVm = _dragCandidateVm;
        _dragCandidateVm = null;
        _hoverTimer.Stop();
        ClosePreview();
        _isDraggingTodo = true;
        try
        {
            var data = new DataObject(typeof(TodoViewModel), dragVm);
            DragDrop.DoDragDrop(card, data, DragDropEffects.Move);
        }
        finally
        {
            _isDraggingTodo = false;
            ClearDropIndicator();
        }
    }

    void Card_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
            return; // 放行 .md 文件拖入窗口
        if (sender is not Border card || card.DataContext is not TodoViewModel target)
            return;
        if (!ReferenceEquals(FindCardRoot(e.OriginalSource as DependencyObject), card))
            return;

        if (!e.Data.GetDataPresent(typeof(TodoViewModel)) ||
            e.Data.GetData(typeof(TodoViewModel)) is not TodoViewModel src ||
            !ReferenceEquals(src.Parent, target.Parent) ||
            ReferenceEquals(src, target))
        {
            e.Effects = DragDropEffects.None;
            ClearDropIndicator();
            e.Handled = true;
            return;
        }

        e.Effects = DragDropEffects.Move;
        var pt = e.GetPosition(card);
        bool top = pt.Y < card.ActualHeight / 2;
        ShowDropIndicator(card, top);
        e.Handled = true;
    }

    void Card_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is Border card && ReferenceEquals(_dragHoverCard, card))
            ClearDropIndicator();
    }

    void Card_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
            return;
        if (sender is not Border card || card.DataContext is not TodoViewModel target)
            return;
        if (!ReferenceEquals(FindCardRoot(e.OriginalSource as DependencyObject), card))
            return;

        ClearDropIndicator();
        if (!e.Data.GetDataPresent(typeof(TodoViewModel)) ||
            e.Data.GetData(typeof(TodoViewModel)) is not TodoViewModel src ||
            !ReferenceEquals(src.Parent, target.Parent) ||
            ReferenceEquals(src, target))
        {
            e.Handled = true;
            return;
        }

        bool insertBefore = e.GetPosition(card).Y < card.ActualHeight / 2;
        ReorderSibling(src, target, insertBefore);
        e.Handled = true;
    }

    void ShowDropIndicator(Border card, bool top)
    {
        if (_dragHoverCard != null && !ReferenceEquals(_dragHoverCard, card))
            SetDropLines(_dragHoverCard, false, false);
        _dragHoverCard = card;
        SetDropLines(card, top, !top);
    }

    void ClearDropIndicator()
    {
        if (_dragHoverCard != null)
        {
            SetDropLines(_dragHoverCard, false, false);
            _dragHoverCard = null;
        }
    }

    static void SetDropLines(Border card, bool top, bool bottom)
    {
        if (FindNamedChild<Border>(card, "DropLineTop") is { } topLine)
            topLine.Visibility = top ? Visibility.Visible : Visibility.Collapsed;
        if (FindNamedChild<Border>(card, "DropLineBottom") is { } botLine)
            botLine.Visibility = bottom ? Visibility.Visible : Visibility.Collapsed;
    }

    void ReorderSibling(TodoViewModel src, TodoViewModel target, bool insertBefore)
    {
        var list = src.Parent != null ? src.Parent.Children : _all;
        int oldIdx = list.IndexOf(src);
        int targetIdx = list.IndexOf(target);
        if (oldIdx < 0 || targetIdx < 0 || oldIdx == targetIdx) return;

        int destIdx = insertBefore ? targetIdx : targetIdx + 1;
        if (oldIdx < destIdx) destIdx--;
        destIdx = Math.Clamp(destIdx, 0, list.Count - 1);
        if (oldIdx == destIdx) return;

        _suppressSave = true;
        list.Move(oldIdx, destIdx);
        _suppressSave = false;

        if (src.Parent == null && _sortMode != TodoSortMode.Manual)
        {
            _sortMode = TodoSortMode.Manual;
            if (_combosReady) SortCombo.SelectedIndex = 0;
            SaveTodoFilterAndSort();
        }

        ApplyFilter();
        ScheduleTodoSave();
    }

    // ---------- 右键菜单 + 移到… / 提升为根任务 ----------

    void Card_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not Border card || card.DataContext is not TodoViewModel vm) return;
        if (!ReferenceEquals(FindCardRoot(e.OriginalSource as DependencyObject), card)) return;
        if (card.ContextMenu is not ContextMenu menu) return;

        menu.Items.Clear();

        var miDetail = new MenuItem { Header = Loc.Get("Todo.CtxOpenDetail") };
        miDetail.Click += (_, _) => OpenDetail(vm);
        menu.Items.Add(miDetail);

        var miToggle = new MenuItem { Header = Loc.Get(vm.IsDone ? "Todo.CtxMarkActive" : "Todo.CtxMarkDone") };
        miToggle.Click += (_, _) => vm.IsDone = !vm.IsDone;
        menu.Items.Add(miToggle);

        var miAddSub = new MenuItem { Header = Loc.Get("Todo.CtxAddSubtask") };
        miAddSub.Click += async (_, _) =>
        {
            try
            {
                await PromptAddSubtaskAsync(vm);
            }
            catch (Exception ex)
            {
                AppLog.Error("Todo.AddSubtask", ex);
            }
        };
        menu.Items.Add(miAddSub);

        menu.Items.Add(new Separator());

        var miPriority = new MenuItem { Header = Loc.Get("Todo.CtxPriority") };
        for (int p = 0; p < Priorities.Length; p++)
        {
            int val = p;
            var item = new MenuItem
            {
                Header = Loc.PriorityName(val),
                IsChecked = vm.Priority == val,
            };
            item.Click += (_, _) => vm.Priority = val;
            miPriority.Items.Add(item);
        }
        menu.Items.Add(miPriority);

        var miDue = new MenuItem { Header = Loc.Get("Todo.CtxDue") };
        var dueToday = new MenuItem { Header = Loc.Get("CalToday") };
        dueToday.Click += (_, _) => vm.DueAt = DateTime.Today.AddHours(9);
        var dueTomorrow = new MenuItem { Header = Loc.Get("QuickTomorrow") };
        dueTomorrow.Click += (_, _) => vm.DueAt = DateTime.Today.AddDays(1).AddHours(9);
        var dueWeek = new MenuItem { Header = Loc.Get("QuickNextWeek") };
        dueWeek.Click += (_, _) => vm.DueAt = DateTime.Today.AddDays(7).AddHours(9);
        var dueClear = new MenuItem { Header = Loc.Get("NoDeadline"), IsEnabled = vm.DueAt != null };
        dueClear.Click += (_, _) => { vm.DueAt = null; vm.Remind = false; };
        miDue.Items.Add(dueToday);
        miDue.Items.Add(dueTomorrow);
        miDue.Items.Add(dueWeek);
        miDue.Items.Add(new Separator());
        miDue.Items.Add(dueClear);
        menu.Items.Add(miDue);

        var miRecurrence = new MenuItem { Header = Loc.Get("Todo.CtxRecurrence") };
        foreach (TodoRecurrence r in Enum.GetValues<TodoRecurrence>())
        {
            var rec = r;
            var item = new MenuItem
            {
                Header = TodoQuery.RecurrenceLabel(rec),
                IsChecked = vm.Recurrence == rec,
            };
            item.Click += (_, _) => vm.Recurrence = rec;
            miRecurrence.Items.Add(item);
        }
        menu.Items.Add(miRecurrence);

        menu.Items.Add(new Separator());

        var miMoveTo = new MenuItem { Header = Loc.Get("Todo.CtxMoveTo") };
        miMoveTo.Click += (_, _) => OpenMoveOverlay(vm);
        menu.Items.Add(miMoveTo);

        var miPromote = new MenuItem
        {
            Header = Loc.Get("Todo.CtxPromoteRoot"),
            IsEnabled = vm.Parent != null,
        };
        miPromote.Click += (_, _) => MoveTaskTo(vm, null);
        menu.Items.Add(miPromote);

        menu.Items.Add(new Separator());

        var miDelete = new MenuItem { Header = Loc.Get("Delete") };
        miDelete.Click += (_, _) => DeleteWithUndo([vm]);
        menu.Items.Add(miDelete);
    }

    async Task PromptAddSubtaskAsync(TodoViewModel parent)
    {
        if (_addingSubtaskPrompt) return;
        _addingSubtaskPrompt = true;
        try
        {
            var parentId = parent.Id;
            var text = await Views.ThemeDialog.PromptAsync(
                Loc.Get("Todo.AddSubPromptTitle"),
                Loc.Get("Todo.AddSubPromptMsg"));
            if (string.IsNullOrWhiteSpace(text) || _saveSuppressedByRestore) return;

            var liveParent = FindVmById(parentId);
            if (liveParent == null) return;

            var child = liveParent.AddChild(new TodoItem { Text = text.Trim() });
            Attach(child);
            liveParent.IsExpanded = true;
            if (_detailVm != null && ReferenceEquals(_detailVm, liveParent))
                SubtasksLabelTb.Text = $"{Loc.Get("SubtasksLabel")} {liveParent.Children.Count}";
            ApplyFilter();
            ScheduleTodoSave();
        }
        finally
        {
            _addingSubtaskPrompt = false;
        }
    }

    void OpenMoveOverlay(TodoViewModel source)
    {
        _moveSourceVm = source;
        MoveTitleTb.Text = Loc.F("Todo.MovePickerTitle", source.Text);
        MoveSearchBox.Clear();
        RebuildMoveTargets("");
        MoveOverlay.Visibility = Visibility.Visible;
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160));
        var scale = new DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(200))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        MoveMask.BeginAnimation(UIElement.OpacityProperty, fade);
        MoveCard.BeginAnimation(UIElement.OpacityProperty, fade);
        MoveScale.BeginAnimation(ScaleTransform.ScaleXProperty, scale);
        MoveScale.BeginAnimation(ScaleTransform.ScaleYProperty, scale);
        MoveSearchBox.Focus();
    }

    void CloseMoveOverlay()
    {
        var sourceId = _moveSourceVm?.Id;
        MoveOverlay.Visibility = Visibility.Collapsed;
        _moveSourceVm = null;
        if (sourceId is Guid id)
            FocusTaskItem(id);
    }

    void MoveMask_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => CloseMoveOverlay();

    void MoveCancelBtn_Click(object sender, RoutedEventArgs e) => CloseMoveOverlay();

    void MoveSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_moveSourceVm != null)
            RebuildMoveTargets(MoveSearchBox.Text);
    }

    void RebuildMoveTargets(string query)
    {
        MoveTargetList.Children.Clear();
        if (_moveSourceVm == null) return;
        var source = _moveSourceVm;
        var excluded = source.Flatten().Select(v => v.Id).ToHashSet();
        var q = query.Trim();

        int count = 0;
        if (source.Parent != null &&
            (q.Length == 0 || Loc.Get("Todo.MoveRootOption").Contains(q, StringComparison.OrdinalIgnoreCase)))
        {
            MoveTargetList.Children.Add(MakeMoveTargetRow(Loc.Get("Todo.MoveRootOption"), null, 0));
            count++;
        }

        foreach (var candidate in _all.SelectMany(r => r.Flatten()))
        {
            if (excluded.Contains(candidate.Id)) continue;
            if (ReferenceEquals(candidate, source.Parent)) continue;
            if (q.Length > 0 && !candidate.Text.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;

            var prefix = candidate.Level > 0 ? new string(' ', candidate.Level * 2) + "└ " : "";
            MoveTargetList.Children.Add(MakeMoveTargetRow(prefix + candidate.Text, candidate, candidate.Level));
            count++;
        }

        if (count == 0)
        {
            MoveTargetList.Children.Add(new TextBlock
            {
                Text = Loc.Get("Todo.MoveNoTarget"),
                FontSize = 12,
                Foreground = Theme.Brush("TextFaint"),
                Margin = new Thickness(4, 8, 4, 8),
            });
        }
    }

    Button MakeMoveTargetRow(string label, TodoViewModel? targetParent, int level)
    {
        var btn = new Button
        {
            Style = (Style)FindResource("ChipBtn"),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch,
            HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 5),
            Padding = new Thickness(10, 7, 10, 7),
            Content = new TextBlock
            {
                Text = label,
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = targetParent == null ? FontWeights.SemiBold : FontWeights.Normal,
            },
        };
        btn.Click += (_, _) =>
        {
            var src = _moveSourceVm;
            MoveOverlay.Visibility = Visibility.Collapsed;
            _moveSourceVm = null;
            if (src != null)
            {
                MoveTaskTo(src, targetParent);
                FocusTaskItem(src.Id);
            }
        };
        return btn;
    }

    void MoveTaskTo(TodoViewModel source, TodoViewModel? newParent)
    {
        if (ReferenceEquals(source, newParent)) return;
        if (ReferenceEquals(source.Parent, newParent)) return;
        for (var p = newParent; p != null; p = p.Parent)
            if (ReferenceEquals(p, source)) return;

        if (_detailVm != null && source.Flatten().Any(v => ReferenceEquals(v, _detailVm)))
            CloseDetail();

        var expanded = source.Flatten().ToDictionary(v => v.Id, v => v.IsExpanded);
        Detach(source);

        _suppressSave = true;
        if (source.Parent != null)
            source.Parent.Children.Remove(source);
        else
            _all.Remove(source);

        var moved = new TodoViewModel(source.Item, newParent, newParent == null ? 0 : newParent.Level + 1);
        foreach (var node in moved.Flatten())
            if (expanded.TryGetValue(node.Id, out var exp))
                node.IsExpanded = exp;
        Attach(moved);

        if (newParent != null)
        {
            newParent.Children.Add(moved);
            newParent.IsExpanded = true;
        }
        else
        {
            _all.Insert(0, moved);
        }
        _suppressSave = false;
        RemapReminderVms(source, moved); // 队列与当前横幅里的旧 VM 同步换成重建后的新 VM

        if (_detailVm != null)
            SubtasksLabelTb.Text = $"{Loc.Get("SubtasksLabel")} {_detailVm.Children.Count}";

        ApplyFilter();
        ScheduleTodoSave();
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

    // ---------- 删除与 5 秒撤销 ----------

    void DeleteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TodoViewModel vm })
            DeleteWithUndo([vm]);
    }

    void ClearDoneBtn_Click(object sender, RoutedEventArgs e)
    {
        var doneRoots = _all.Where(v => v.IsDone).ToList();
        if (doneRoots.Count == 0) return;
        DeleteWithUndo(doneRoots);
    }

    void DeleteWithUndo(IReadOnlyList<TodoViewModel> targets)
    {
        if (targets.Count == 0) return;
        if (_pendingUndo != null) CommitPendingUndo();

        bool restoreListFocus = IsFocusOnTodoList(Keyboard.FocusedElement as DependencyObject);
        int preferredViewIdx = ListItems.SelectedIndex;

        var entries = new List<DeletedEntry>(targets.Count);
        foreach (var vm in targets)
        {
            var list = vm.Parent != null ? vm.Parent.Children : _all;
            int idx = list.IndexOf(vm);
            if (idx < 0) continue;
            var ids = vm.Flatten().Select(d => d.Id).ToList();
            entries.Add(new DeletedEntry(vm, vm.Parent, idx, ids));
        }
        if (entries.Count == 0) return;

        _suppressSave = true;
        foreach (var entry in entries)
        {
            if (_detailVm != null && entry.Vm.Flatten().Any(d => ReferenceEquals(d, _detailVm)))
                CloseDetail();
            foreach (var d in entry.Vm.Flatten())
            {
                Detach(d);
                _notified.Remove(d.Id);
            }
            if (entry.Parent != null)
                entry.Parent.Children.Remove(entry.Vm);
            else
                _all.Remove(entry.Vm);
        }
        _suppressSave = false;
        ForgetReminders(entries.Select(e => e.Vm)); // 被删子树同步退出提醒队列/横幅

        _pendingUndo = entries;
        ApplyFilter();
        ScheduleTodoSave();
        RescheduleReminderTimer();
        if (restoreListFocus && !_calMode)
        {
            if (_view.Count > 0)
                SelectAndFocusTodoIndex(Math.Clamp(preferredViewIdx, 0, _view.Count - 1));
            else
                InputBox.Focus();
        }

        UndoMsgTb.Text = entries.Count == 1
            ? Loc.F("Todo.DeletedFmt", entries[0].Vm.Text)
            : Loc.F("Todo.DeletedCountFmt", entries.Count);
        UndoToast.Visibility = Visibility.Visible;
        _undoTimer.Stop();
        _undoTimer.Start();
    }

    void UndoBtn_Click(object sender, RoutedEventArgs e) => UndoPendingDelete();

    void UndoDismissBtn_Click(object sender, RoutedEventArgs e) => CommitPendingUndo();

    void UndoPendingDelete()
    {
        _undoTimer.Stop();
        UndoToast.Visibility = Visibility.Collapsed;
        if (_pendingUndo is not { Count: > 0 } entries) return;
        _pendingUndo = null;

        _suppressSave = true;
        foreach (var entry in entries.OrderBy(x => x.Index))
        {
            // 删除时记下的父 VM 可能在撤销窗口内被移动（MoveTaskTo 为同一 Item 重建整套 VM）或被撤回：
            // 旧 VM 已脱离树，必须按 Id 找当前树上的活父对象再插回，否则数据靠共享 Item 保住、界面上却看不到
            var liveParent = entry.Parent != null ? FindLiveAncestor(entry.Parent) : null;
            if (FindVmById(entry.Vm.Id) != null) continue; // 树上已有同 Id 的活对象，不重复插回
            var vm = entry.Vm;
            if (!ReferenceEquals(liveParent, entry.Parent))
            {
                // 父对象已换人（或已不在树上）：旧 VM 的 Parent/Level 失效，按同一 Item 重建整棵子树
                vm = new TodoViewModel(entry.Vm.Item, liveParent, liveParent == null ? 0 : liveParent.Level + 1);
            }
            Attach(vm);
            if (liveParent != null)
            {
                int idx = Math.Clamp(entry.Index, 0, liveParent.Children.Count);
                liveParent.Children.Insert(idx, vm);
            }
            else
            {
                int idx = Math.Clamp(entry.Index, 0, _all.Count);
                _all.Insert(idx, vm);
            }
        }
        _suppressSave = false;

        if (_detailVm != null)
            SubtasksLabelTb.Text = $"{Loc.Get("SubtasksLabel")} {_detailVm.Children.Count}";

        ApplyFilter();
        ScheduleTodoSave();
        RescheduleReminderTimer();
    }

    /// <summary>撤销删除时定位活的父对象：先按记下的父 VM 的 Id 找，找不到（如被撤回）则沿祖先链上溯，都没有就返回 null（放回根级）</summary>
    TodoViewModel? FindLiveAncestor(TodoViewModel recordedParent)
    {
        for (var p = recordedParent; p != null; p = p.Parent)
        {
            var live = FindVmById(p.Id);
            if (live != null) return live;
        }
        return null;
    }

    void CommitPendingUndo()
    {
        _undoTimer.Stop();
        if (UndoToast != null) UndoToast.Visibility = Visibility.Collapsed;
        if (_pendingUndo is not { } entries) return;
        _pendingUndo = null;

        var committedIds = new HashSet<Guid>();
        foreach (var entry in entries)
        {
            foreach (var id in entry.TreeIds)
            {
                committedIds.Add(id);
                Attachments.DeleteAll(id);
                _previewLoader.InvalidateTodo(id);
            }
        }
        ReleaseSpawnedFlagsOf(committedIds);
    }

    /// <summary>某待办（或它的某个祖先）是否还在 5 秒撤销窗口里等待提交</summary>
    bool IsPendingUndo(Guid id) =>
        _pendingUndo != null && _pendingUndo.Any(e => e.TreeIds.Contains(id));

    /// <summary>
    /// 撤回下一期时若它仍在撤销窗口里会保留父任务的「已生成下一期」标记；窗口提交后下一期彻底消失，
    /// 标记失去依托，此时清掉，否则未完成的重复任务再次勾选时不会再生成下一期。
    /// </summary>
    void ReleaseSpawnedFlagsOf(HashSet<Guid> committedIds)
    {
        foreach (var node in _all.SelectMany(v => v.Flatten()))
        {
            if (node.IsDone || !node.Item.RecurrenceSpawned) continue;
            if (node.Item.SpawnedNextId is Guid sid && committedIds.Contains(sid))
            {
                node.Item.RecurrenceSpawned = false;
                node.Item.SpawnedNextId = null;
            }
        }
    }

    // ---------- 筛选 / 搜索 / 排序（纯逻辑委托 TodoQuery，增量更新 _view） ----------

    void Filter_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _filter = sender == FilterActive ? TodoStatusFilter.Active
                : sender == FilterDone ? TodoStatusFilter.Done
                : TodoStatusFilter.All;
        ApplyFilter();
        SaveTodoFilterAndSort();
    }

    void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchQuery = SearchBox.Text;
        if (SearchClearBtn != null)
            SearchClearBtn.Visibility = string.IsNullOrEmpty(_searchQuery) ? Visibility.Collapsed : Visibility.Visible;
        if (_ready) ApplyFilter();
    }

    void SearchClearBtn_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    void QuickTodayBtn_Changed(object sender, RoutedEventArgs e)
    {
        if (QuickTodayBtn.IsChecked == true)
        {
            _quickFilter = TodoQuickFilter.Today;
            if (QuickOverdueBtn.IsChecked == true)
                QuickOverdueBtn.IsChecked = false;
        }
        else
        {
            if (_quickFilter != TodoQuickFilter.Today) return;
            _quickFilter = TodoQuickFilter.None;
        }
        if (_ready)
        {
            ApplyFilter();
            SaveTodoFilterAndSort();
        }
    }

    void QuickOverdueBtn_Changed(object sender, RoutedEventArgs e)
    {
        if (QuickOverdueBtn.IsChecked == true)
        {
            _quickFilter = TodoQuickFilter.Overdue;
            if (QuickTodayBtn.IsChecked == true)
                QuickTodayBtn.IsChecked = false;
        }
        else
        {
            if (_quickFilter != TodoQuickFilter.Overdue) return;
            _quickFilter = TodoQuickFilter.None;
        }
        if (_ready)
        {
            ApplyFilter();
            SaveTodoFilterAndSort();
        }
    }

    void SortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_combosReady || SortCombo.SelectedItem is not ComboBoxItem { Tag: TodoSortMode mode }) return;
        if (_sortMode == mode) return;
        _sortMode = mode;
        if (_ready)
        {
            ApplyFilter();
            SaveTodoFilterAndSort();
        }
    }

    void ApplyFilter()
    {
        var options = new TodoQueryOptions(_filter, _quickFilter, _searchQuery, _sortMode);
        var desired = TodoQuery.Apply(_all, static vm => vm.Item, options, DateTime.Now);
        ReconcileView(desired);
        UpdateStats();
    }

    void ReconcileView(List<TodoViewModel> desired)
    {
        if (desired.Count == 0)
        {
            if (_view.Count > 0) _view.Clear();
            return;
        }
        if (_view.Count == desired.Count && _view.SequenceEqual(desired))
            return;

        var selected = ListItems.SelectedItem as TodoViewModel;
        var keepSet = desired.ToHashSet();

        for (int i = _view.Count - 1; i >= 0; i--)
        {
            if (!keepSet.Contains(_view[i]))
                _view.RemoveAt(i);
        }

        for (int i = 0; i < desired.Count; i++)
        {
            var want = desired[i];
            if (i < _view.Count && ReferenceEquals(_view[i], want))
                continue;

            int oldIdx = -1;
            for (int j = i + 1; j < _view.Count; j++)
            {
                if (ReferenceEquals(_view[j], want))
                {
                    oldIdx = j;
                    break;
                }
            }
            if (oldIdx >= 0)
                _view.Move(oldIdx, i);
            else
                _view.Insert(i, want);
        }

        if (selected != null && keepSet.Contains(selected) && !ReferenceEquals(ListItems.SelectedItem, selected))
            ListItems.SelectedItem = selected;
    }

    // ---------- 状态刷新 ----------

    void UpdateStats()
    {
        var counts = TodoQuery.CountStats(_all, static vm => vm.Item, _quickFilter, _searchQuery, DateTime.Now);

        FilterAll.Content = $"{Loc.Get("FilterAll")} {counts.All}";
        FilterActive.Content = $"{Loc.Get("FilterActive")} {counts.Active}";
        FilterDone.Content = $"{Loc.Get("FilterDone")} {counts.Done}";

        DoneText.Text = Loc.F("DoneFmt", counts.RootDone, counts.RootTotal);
        DoneBar.Value = counts.RootTotal == 0 ? 0 : counts.RootDone * 100.0 / counts.RootTotal;
        ClearDoneBtn.Visibility = counts.RootDone > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = !_calMode && _view.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateToggleAllBtn();
        NotifyShellPendingCount(counts.RootTotal - counts.RootDone);
    }

    void NotifyShellPendingCount(int pending) => UpdateTrayPendingCount(pending);

    static Brush BrushOf(string hex)
    {
        var brush = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    static Border? FindCardRoot(DependencyObject? o)
    {
        while (o != null)
        {
            if (o is Border { Name: "CardRoot" } card) return card;
            o = VisualTreeHelper.GetParent(o);
        }
        return null;
    }

    static T? FindNamedChild<T>(DependencyObject? parent, string name) where T : FrameworkElement
    {
        if (parent == null) return null;
        int n = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found && found.Name == name) return found;
            if (FindNamedChild<T>(child, name) is { } nested) return nested;
        }
        return null;
    }

    static IEnumerable<T> FindChildren<T>(DependencyObject? parent) where T : DependencyObject
    {
        if (parent == null) yield break;
        int n = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found) yield return found;
            foreach (var nested in FindChildren<T>(child))
                yield return nested;
        }
    }

    static bool IsDescendantOf(DependencyObject? node, DependencyObject ancestor)
    {
        while (node != null)
        {
            if (ReferenceEquals(node, ancestor)) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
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

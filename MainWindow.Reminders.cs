using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TodoApp.Models;
using TodoApp.Services;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace TodoApp;

public partial class MainWindow
{
    // 到期提醒（按下一个到期时间动态调度，避免固定轮询与整树分配）
    readonly DispatcherTimer _reminderTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    readonly DispatcherTimer _midnightTimer = new() { Interval = TimeSpan.FromMinutes(30) };
    readonly HashSet<Guid> _notified = new();
    readonly Queue<TodoViewModel> _pendingReminders = new();
    readonly DispatcherTimer _bannerTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    readonly DispatcherTimer _trayReminderTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    bool _reminderShowing;
    bool _bannerHovering; // 鼠标是否悬停在横幅上（悬停期间暂停自动关闭）
    TodoViewModel? _bannerVm;
    int _bannerGen;            // 横幅动画代际，防止旧动画 Completed 误关新横幅

    void InitReminders()
    {
        _reminderTimer.Tick += (_, _) => CheckReminders();
        _midnightTimer.Tick += (_, _) => OnMidnightTimerTick();
        _bannerTimer.Tick += (_, _) => HideBanner();
        _trayReminderTimer.Tick += (_, _) => OnTrayReminderFallback();
        StateChanged += (_, _) => OnTodoWindowVisibilityOrStateChanged();
        IsVisibleChanged += (_, _) => OnTodoWindowVisibilityOrStateChanged();
    }

    bool IsTodoWindowVisible() => IsVisible && WindowState != WindowState.Minimized;

    void OnSystemResumeOrTimeChanged()
    {
        ScheduleFocusClock();
        _dailyBackup?.Resume();
        if (!_ready) return;
        CheckReminders();
    }

    void OnMidnightTimerTick()
    {
        if (!_ready) return;
        if (IsTodoWindowVisible())
        {
            RefreshDueTree(_all);
            RefreshViewsIfDateOrOverdueChanged();
        }
        RescheduleMidnightTimer();
    }

    void RescheduleMidnightTimer()
    {
        if (!_ready || !IsTodoWindowVisible())
        {
            _midnightTimer.Stop();
            return;
        }
        var now = DateTime.Now;
        var midnight = now.Date < DateTime.MaxValue.Date
            ? now.Date.AddDays(1).AddSeconds(1)
            : DateTime.MaxValue;
        var delay = midnight - now;
        if (delay < TimeSpan.FromMilliseconds(50))
            delay = TimeSpan.FromMilliseconds(50);
        else if (delay > TimeSpan.FromHours(1))
            delay = TimeSpan.FromHours(1);

        _midnightTimer.Stop();
        _midnightTimer.Interval = delay;
        _midnightTimer.Start();
    }

    void OnTodoWindowVisibilityOrStateChanged()
    {
        if (!_ready) return;
        if (IsTodoWindowVisible())
        {
            RefreshDueTree(_all);
            // 隔夜挂在托盘后唤出：补做与定时 tick 相同的「日期翻页 / 逾期状态翻转」检查
            RefreshViewsIfDateOrOverdueChanged();
            PromoteTrayReminderToBanner();
        }
        RescheduleReminderTimer();
    }

    /// <summary>窗口重新可见时，把托盘里正在显示和排队的提醒改成窗口横幅。</summary>
    void PromoteTrayReminderToBanner()
    {
        if(Presenting)return;
        if (BannerHost.Visibility == Visibility.Visible) return;
        if (!_reminderShowing && _pendingReminders.Count == 0) return;
        _trayReminderTimer.Stop();
        if (_reminderShowing && _bannerVm != null)
        {
            var current = _bannerVm;
            _reminderShowing = false;
            ShowBanner(current);
            return;
        }
        PresentNextReminder();
    }

    void OnTrayReminderFallback()
    {
        _trayReminderTimer.Stop();
        if (BannerHost.Visibility == Visibility.Visible) return;
        if (!_reminderShowing) return;
        DismissCurrentReminder();
    }

    void MarkInitialOverdueReminders()
    {
        // 启动前就已过期的提醒不再弹横幅，只通过卡片红色胶囊提示
        var now = DateTime.Now;
        void MarkList(IList<TodoViewModel> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var vm = list[i];
                if (vm.Remind && vm.DueAt is DateTime d && (vm.Item.SnoozedUntil ?? d) <= now)
                    _notified.Add(vm.Id);
                if (vm.Children.Count > 0)
                    MarkList(vm.Children);
            }
        }
        MarkList(_all);
    }

    /// <summary>记录当前日期与各任务逾期状态的快照，作为下一次唤醒 / 窗口重新可见时对比的基准。</summary>
    void RecordWakeSnapshot()
    {
        _lastWakeToday = DateTime.Today;
        _lastWakeOverdue = SnapshotOverdueStates();
    }

    /// <summary>
    /// 启动完成时调用（视图刚按当前数据构建完毕）：先记下基准快照，窗口首次显示时不必再无谓地重建一次；
    /// 之后若隔夜才唤出，对比才会发现日期翻页 / 逾期翻转。
    /// </summary>
    void StartReminderTimer()
    {
        RecordWakeSnapshot();
        RescheduleReminderTimer();
    }

    bool HasAnyDueTask()
    {
        static bool Scan(IList<TodoViewModel> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].DueAt != null) return true;
                if (list[i].Children.Count > 0 && Scan(list[i].Children)) return true;
            }
            return false;
        }
        return Scan(_all);
    }

    internal DateTime? ComputeNextReminderWake(DateTime now, bool windowVisible)
    {
        if (!HasAnyDueTask()) return null;
        return TodoQuery.ComputeNextReminderWake(_all.Select(v => v.Item), _notified, now, windowVisible);
    }

    void RescheduleReminderTimer()
    {
        if (!_ready) return;
        RescheduleMidnightTimer();

        var now = DateTime.Now;
        var nextWake = ComputeNextReminderWake(now, IsTodoWindowVisible());
        if (nextWake is not DateTime wake)
        {
            _reminderTimer.Stop();
            return;
        }

        var delay = wake - now;
        if (delay < TimeSpan.FromMilliseconds(50))
            delay = TimeSpan.FromMilliseconds(50);
        else if (delay > TimeSpan.FromHours(1))
            delay = TimeSpan.FromHours(1);

        _reminderTimer.Stop();
        _reminderTimer.Interval = delay;
        _reminderTimer.Start();
    }

    /// <summary>供宿主退出时停止 Todo/提醒相关定时器并释放异步预览取消源</summary>
    internal void StopTodoTimers()
    {
        _reminderTimer.Stop();
        _midnightTimer.Stop();
        _bannerTimer.Stop();
        _trayReminderTimer.Stop();
        _pendingReminders.Clear();
        _reminderShowing = false;
        _hoverTimer.Stop();
        _popupCloseTimer.Stop();
        _undoTimer.Stop();
        var cts = _previewCts;
        _previewCts = null;
        cts?.Cancel();
        cts?.Dispose();
    }

    void ApplyRemindersLanguage()
    {
        BannerTitleTb.Text = Loc.Get("ReminderBannerTitle");
        BannerViewBtn.Content = Loc.Get("View");
        BannerSnooze15mBtn.Content = Loc.Get("Todo.Snooze15m");
        BannerSnooze1hBtn.Content = Loc.Get("Todo.Snooze1h");
        BannerSnoozeTomorrowBtn.Content = Loc.Get("Todo.SnoozeTomorrow");
    }

    // ---------- 到期提醒 ----------

    static void RefreshDueTree(IList<TodoViewModel> list)
    {
        for (int i = 0; i < list.Count; i++)
        {
            var vm = list[i];
            if (vm.DueAt != null)
                vm.RefreshDue();
            if (vm.Children.Count > 0)
                RefreshDueTree(vm.Children);
        }
    }

    DateTime? _lastWakeToday;
    Dictionary<Guid, bool>? _lastWakeOverdue;

    /// <summary>按 Id 快照整棵树的逾期状态，供下一次唤醒时对比。</summary>
    Dictionary<Guid, bool> SnapshotOverdueStates()
    {
        Dictionary<Guid, bool> map = new();
        foreach (var root in _all)
            foreach (var vm in root.Flatten())
                map[vm.Id] = vm.IsOverdue;
        return map;
    }

    bool OverdueChangedSinceLastWake(Dictionary<Guid, bool> before)
    {
        int seen = 0;
        foreach (var root in _all)
            foreach (var vm in root.Flatten())
            {
                seen++;
                if (!before.TryGetValue(vm.Id, out var prev) || prev != vm.IsOverdue)
                    return true;
            }
        return seen != before.Count;
    }

    /// <summary>
    /// 与上次唤醒的快照对比：日期翻页或任一任务逾期状态翻转时，重算筛选视图、日历模式下重建日历，
    /// 并刷新待办页顶部日期文案。定时 tick 与窗口重新可见共用这一套检查；没有变化时什么都不做。
    /// </summary>
    void RefreshViewsIfDateOrOverdueChanged()
    {
        bool changed = _lastWakeToday != DateTime.Today
            || _lastWakeOverdue == null
            || OverdueChangedSinceLastWake(_lastWakeOverdue);
        RecordWakeSnapshot();
        if (!changed) return;

        UpdateHeaderDateText();
        UpdateEntryPreview();
        ApplyFilter();
        if (_calMode)
            BuildCalendar();
    }

    /// <summary>待办页顶部日期文案（与 ApplyTodoLanguage 中的写法保持一致），跨零点唤醒时刷新。</summary>
    void UpdateHeaderDateText()
    {
        if (Loc.Lang == "en")
            DateText.Text = DateTime.Now.ToString("dddd, MMM d", System.Globalization.CultureInfo.InvariantCulture);
        else
            DateText.Text = $"{DateTime.Now.Month}月{DateTime.Now.Day}日 · {DateTime.Now.ToString("dddd", new System.Globalization.CultureInfo("zh-CN"))}";
    }

    void CheckReminders()
    {
        var now = DateTime.Now;
        bool visible = IsTodoWindowVisible();
        List<TodoViewModel>? dueNotify = null;

        void Scan(IList<TodoViewModel> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var vm = list[i];
                if (visible && vm.DueAt != null)
                    vm.RefreshDue();
                if (TodoQuery.IsReminderDue(vm.Item, now) && !_notified.Contains(vm.Id))
                {
                    _notified.Add(vm.Id);
                    (dueNotify ??= new List<TodoViewModel>()).Add(vm);
                }
                if (vm.Children.Count > 0)
                    Scan(vm.Children);
            }
        }

        Scan(_all);
        if (_detailVm?.Item.SnoozedUntil != null)
            UpdateDetailRemindEnabled(_detailVm.DueAt != null);

        // 到点/跨零点唤醒：与上次唤醒相比，若日期翻页或任一任务逾期状态翻转，
        // 则重算筛选视图、日历模式下重建日历，并刷新待办页顶部日期文案
        if (visible)
            RefreshViewsIfDateOrOverdueChanged();

        if (dueNotify != null)
        {
            foreach (var vm in dueNotify)
            {
                if (ReferenceEquals(vm, _bannerVm) && _reminderShowing) continue;
                if (_pendingReminders.Any(q => q.Id == vm.Id)) continue;
                _pendingReminders.Enqueue(vm);
            }
            PresentNextReminder();
        }
        RescheduleReminderTimer();
    }

    /// <summary>
    /// 任务被删除/撤回后，把它的子树从待提醒队列与当前横幅中清掉，
    /// 避免为已脱离任务树的"死任务"弹出幽灵横幅。
    /// </summary>
    internal void ForgetReminders(IEnumerable<TodoViewModel> gone)
    {
        HashSet<Guid> ids = new();
        foreach (var root in gone)
            foreach (var node in root.Flatten())
                ids.Add(node.Id);
        if (ids.Count == 0) return;

        if (_pendingReminders.Any(vm => ids.Contains(vm.Id)))
        {
            var kept = _pendingReminders.Where(vm => !ids.Contains(vm.Id)).ToList();
            _pendingReminders.Clear();
            foreach (var vm in kept)
                _pendingReminders.Enqueue(vm);
        }

        if (_bannerVm != null && ids.Contains(_bannerVm.Id))
        {
            if (_reminderShowing)
                HideBanner(); // 收起死任务横幅并推进队列里的下一条（下一条会重设 _bannerVm）
            else
                _bannerVm = null;
        }
    }

    /// <summary>
    /// MoveTaskTo 为被移子树重建 VM 后，把待提醒队列与当前横幅里按引用保存的旧对象按 Id 换成新对象，
    /// 否则对存活任务的「推迟」落在已 Detach 的旧 VM 上，提醒永远不再触发。
    /// </summary>
    internal void RemapReminderVms(TodoViewModel oldSubtree, TodoViewModel newSubtree)
    {
        Dictionary<Guid, TodoViewModel> map = new();
        foreach (var node in newSubtree.Flatten())
            map[node.Id] = node;

        if (_pendingReminders.Any(vm => map.ContainsKey(vm.Id)))
        {
            var remapped = _pendingReminders.Select(vm => map.TryGetValue(vm.Id, out var nw) ? nw : vm).ToList();
            _pendingReminders.Clear();
            foreach (var vm in remapped)
                _pendingReminders.Enqueue(vm);
        }

        if (_bannerVm != null && map.TryGetValue(_bannerVm.Id, out var newVm))
            _bannerVm = newVm;
    }

    void PresentNextReminder()
    {
        if (Presenting || _reminderShowing) return;
        while (_pendingReminders.Count > 0)
        {
            var vm = _pendingReminders.Dequeue();
            var live = FindVmById(vm.Id);
            if (live == null)
            {
                _notified.Remove(vm.Id);
                continue;
            }
            vm = live;
            if (!TodoQuery.IsReminderDue(vm.Item, DateTime.Now))
            {
                _notified.Remove(vm.Id);
                continue;
            }
            _reminderShowing = true;
            ShowBanner(vm);
            return;
        }
    }

    /// <summary>当前这条提醒已经结束（关掉横幅或托盘气泡），再显示队列里的下一条。</summary>
    void DismissCurrentReminder()
    {
        if (!_reminderShowing && _pendingReminders.Count == 0) return;
        _reminderShowing = false;
        PresentNextReminder();
    }

    void ShowBanner(TodoViewModel vm)
    {
        _reminderShowing = true;
        _bannerVm = vm;
        _bannerGen++;
        var msg = vm.DueAt is DateTime due && due > DateTime.Now
            ? Loc.F("Todo.AdvanceBannerFmt", vm.Text, vm.DueText)
            : Loc.F("OverdueBannerFmt", vm.Text);

        if (!IsTodoWindowVisible())
        {
            NotifyTrayReminder(Loc.Get("ReminderBannerTitle"), msg, vm);
            _trayReminderTimer.Stop();
            _trayReminderTimer.Start();
            return;
        }

        _trayReminderTimer.Stop();

        BannerMsg.Text = msg;
        BannerHost.Visibility = Visibility.Visible;

        BannerShift.Y = 0;
        BannerCard.Opacity = 1;
        BannerShift.BeginAnimation(TranslateTransform.YProperty, Motion.Enabled ? Motion.Transition(-24, 0, 180) : null);
        BannerCard.BeginAnimation(UIElement.OpacityProperty, Motion.Enabled ? Motion.Transition(0, 1) : null);
        _bannerTimer.Stop();
        if (!_bannerHovering)
            _bannerTimer.Start();
    }

    void NotifyTrayReminder(string title, string msg, TodoViewModel vm)
    {
        ShowTrayInfo(title, msg, () => OpenReminderTaskFromTray(vm.Id));
        _trayBalloonIsReminder = true; // 标记当前气泡为提醒气泡：只有它的关闭/超时才推进队列
    }

    internal void OpenReminderTaskFromTray(Guid todoId)
    {
        CloseOverlaysBeforeToolSwitch();
        if (_tab != ToolTab.Todo)
            SwitchTool(ToolTab.Todo);
        ShowFromTray();
        var vm = FindVmById(todoId);
        if (vm != null)
            OpenDetail(vm);
    }

    void HideBanner()
    {
        _bannerTimer.Stop();
        _bannerGen++;
        _reminderShowing = false;
        if (_pendingReminders.Count > 0)
        {
            PresentNextReminder();
            if (_reminderShowing)
                return;
        }

        var gen = _bannerGen;
        if (!Motion.Enabled)
        {
            BannerHost.Visibility = Visibility.Collapsed;
            return;
        }
        var fade = Motion.Transition(1, 0);
        fade.Completed += (_, _) =>
        {
            if (gen == _bannerGen)
                BannerHost.Visibility = Visibility.Collapsed;
        };
        BannerCard.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    void BannerCard_MouseEnter(object sender, MouseEventArgs e)
    {
        _bannerHovering = true;
        _bannerTimer.Stop();
    }

    void BannerCard_MouseLeave(object sender, MouseEventArgs e)
    {
        _bannerHovering = false;
        if (BannerHost.Visibility == Visibility.Visible)
            _bannerTimer.Start();
    }

    void BannerViewBtn_Click(object sender, RoutedEventArgs e)
    {
        var vm = _bannerVm != null ? FindVmById(_bannerVm.Id) : null;
        HideBanner();
        if (vm == null) return;
        CloseOverlaysBeforeToolSwitch();
        if (_tab != ToolTab.Todo)
            SwitchTool(ToolTab.Todo);
        OpenDetail(vm);
    }

    void BannerSnooze15m_Click(object sender, RoutedEventArgs e)
        => SnoozeBannerBy(DateTime.Now.AddMinutes(15));

    void BannerSnooze1h_Click(object sender, RoutedEventArgs e)
        => SnoozeBannerBy(DateTime.Now.AddHours(1));

    void BannerSnoozeTomorrow_Click(object sender, RoutedEventArgs e)
    {
        var time = _bannerVm?.DueAt is DateTime cur ? cur.TimeOfDay : TimeSpan.FromHours(9);
        SnoozeBannerBy(DateTime.Today.AddDays(1).Add(time));
    }

    void SnoozeBannerBy(DateTime newDue)
    {
        var vm = _bannerVm != null ? FindVmById(_bannerVm.Id) : null;
        HideBanner();
        if (vm != null)
            SnoozeTaskBy(vm, newDue);
    }

    internal void SnoozeTaskBy(TodoViewModel vm, DateTime newDue)
    {
        // 推迟一律落在树上的活未完成对象上；已删除或已完成历史任务严禁篡改 DueAt
        var live = FindVmById(vm.Id);
        if (live == null || live.IsDone)
        {
            _notified.Remove(vm.Id);
            return;
        }
        var normalizedDue = TodoItem.NormalizeWallClock(newDue);
        if (live.Remind && live.DueAt != null)
        {
            live.Snooze(normalizedDue);
            if (ReferenceEquals(_detailVm, live)) UpdateDetailRemindEnabled(true);
            _notified.Remove(live.Id);
            if (ReferenceEquals(live, _bannerVm) && _reminderShowing) HideBanner();
            ScheduleTodoSave(refreshCalendar: false);
            RescheduleReminderTimer();
            return;
        }
        // A task without a reminder retains the existing reschedule-only behavior.
        live.DueAt = normalizedDue;
        if (_detailVm != null && ReferenceEquals(_detailVm, live))
        {
            _populatingDetail = true;
            DueDatePicker.SelectedDate = normalizedDue.Date;
            HourCombo.SelectedIndex = normalizedDue.Hour;
            SetMinuteCombo(MinCombo, normalizedDue.Minute);
            PopulateRemindAdvanceCombo(DetailRemindAdvanceCombo, live.RemindAdvanceMinutes);
            UpdateDetailRemindEnabled(true);
            _populatingDetail = false;
        }
        RescheduleReminderTimer();
    }

    void BannerCloseBtn_Click(object sender, RoutedEventArgs e) => HideBanner();
}

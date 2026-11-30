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
    readonly HashSet<Guid> _notified = new();
    readonly Queue<TodoViewModel> _pendingReminders = new();
    readonly DispatcherTimer _bannerTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    readonly DispatcherTimer _trayReminderTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    bool _reminderShowing;
    bool _ignoreNextBalloonClose;
    bool _bannerHovering; // 鼠标是否悬停在横幅上（悬停期间暂停自动关闭）
    TodoViewModel? _bannerVm;
    int _bannerGen;            // 横幅动画代际，防止旧动画 Completed 误关新横幅

    void InitReminders()
    {
        _reminderTimer.Tick += (_, _) => CheckReminders();
        _bannerTimer.Tick += (_, _) => HideBanner();
        _trayReminderTimer.Tick += (_, _) => OnTrayReminderFallback();
        StateChanged += (_, _) => OnTodoWindowVisibilityOrStateChanged();
        IsVisibleChanged += (_, _) => OnTodoWindowVisibilityOrStateChanged();
    }

    bool IsTodoWindowVisible() => IsVisible && WindowState != WindowState.Minimized;

    void OnTodoWindowVisibilityOrStateChanged()
    {
        if (!_ready) return;
        if (IsTodoWindowVisible())
        {
            RefreshDueTree(_all);
            // 隔夜挂在托盘后唤出：补做与定时 tick 相同的「日期翻页 / 逾期状态翻转」检查——
            // 下一次 tick 最长要等 1 小时，没有带截止时间的提醒任务时定时器甚至是停着的
            RefreshViewsIfDateOrOverdueChanged();
            PromoteTrayReminderToBanner();
        }
        RescheduleReminderTimer();
    }

    /// <summary>窗口重新可见时，把托盘里正在显示和排队的提醒改成窗口横幅。</summary>
    void PromoteTrayReminderToBanner()
    {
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
                if (vm.Remind && vm.DueAt is DateTime d && d <= now)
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

    internal DateTime? ComputeNextReminderWake(DateTime now, bool windowVisible) =>
        TodoQuery.ComputeNextReminderWake(_all.Select(v => v.Item), _notified, now, windowVisible);

    void RescheduleReminderTimer()
    {
        if (!_ready) return;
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

    // 上次可见唤醒时的日期与各任务逾期状态（IsOverdue 是实时计算值，
    // 只能通过与上次唤醒的持久快照对比才能发现"到点翻转"）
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
                if (!vm.IsDone && vm.Remind && vm.DueAt is DateTime due && due <= now && !_notified.Contains(vm.Id))
                {
                    _notified.Add(vm.Id);
                    (dueNotify ??= new List<TodoViewModel>()).Add(vm);
                }
                if (vm.Children.Count > 0)
                    Scan(vm.Children);
            }
        }

        Scan(_all);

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
        if (_reminderShowing) return;
        while (_pendingReminders.Count > 0)
        {
            var vm = _pendingReminders.Dequeue();
            // 队列里可能残留已删除/已迁移的旧对象：一律按 Id 取树上活对象，取不到则跳过
            var live = FindVmById(vm.Id);
            if (live == null)
            {
                _notified.Remove(vm.Id);
                continue;
            }
            vm = live;
            if (vm.IsDone || !vm.Remind || vm.DueAt is not DateTime due || due > DateTime.Now)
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
        var msg = Loc.F("OverdueBannerFmt", vm.Text);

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

        var slide = new DoubleAnimation(-70, 0, TimeSpan.FromMilliseconds(300))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300));
        BannerShift.BeginAnimation(TranslateTransform.YProperty, slide);
        BannerCard.BeginAnimation(UIElement.OpacityProperty, fade);
        _bannerTimer.Stop();
        // 换条时鼠标可能仍停在横幅上（元素未重建不会重发 MouseEnter）：
        // 此时保持暂停，等 MouseLeave 再启动自动关闭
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
        ShowFromTray();
        if (SettingsOverlay.Visibility == Visibility.Visible)
            CloseSettings();
        if (MoveOverlay.Visibility == Visibility.Visible)
            CloseMoveOverlay();
        if (_tab != ToolTab.Todo)
            SwitchTool(ToolTab.Todo);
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
            // 队列剩余项全被跳过（已完成 / 已删 / 已推迟）时没有新横幅：继续走淡出，
            // 否则旧横幅会一直挂在屏幕上且没有任何自动关闭计时
            if (_reminderShowing)
                return;
        }

        var gen = _bannerGen;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220));
        fade.Completed += (_, _) =>
        {
            if (gen == _bannerGen) // 期间若弹出新横幅则不动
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
        // 先按 Id 取树上活对象：横幅引用的任务可能已被删除或迁移
        var vm = _bannerVm != null ? FindVmById(_bannerVm.Id) : null;
        HideBanner();
        if (vm != null) OpenDetail(vm);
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
        // 先按 Id 取树上活对象，再收横幅（HideBanner 推进队列会改写 _bannerVm）
        var vm = _bannerVm != null ? FindVmById(_bannerVm.Id) : null;
        HideBanner();
        if (vm != null)
            SnoozeTaskBy(vm, newDue);
    }

    internal void SnoozeTaskBy(TodoViewModel vm, DateTime newDue)
    {
        // 推迟一律落在树上的活对象上；取不到说明任务已被删除/撤回，跳过即可
        var live = FindVmById(vm.Id);
        if (live == null)
        {
            _notified.Remove(vm.Id);
            return;
        }
        // 保持任务原来的提醒开关：用户关闭「到点提醒我」的任务推迟后仍不开提醒
        live.DueAt = newDue;
        if (_detailVm != null && ReferenceEquals(_detailVm, live))
        {
            _populatingDetail = true;
            DueDatePicker.SelectedDate = newDue.Date;
            HourCombo.SelectedIndex = newDue.Hour;
            SetMinuteCombo(MinCombo, newDue.Minute);
            UpdateDetailRemindEnabled(true);
            _populatingDetail = false;
        }
        RescheduleReminderTimer();
    }

    void BannerCloseBtn_Click(object sender, RoutedEventArgs e) => HideBanner();
}

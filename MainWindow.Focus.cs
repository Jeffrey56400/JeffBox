using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TodoApp.Services;
using TodoApp.Views;

namespace TodoApp;

public partial class MainWindow
{
    readonly FocusSession _focusClock = new();
    DispatcherTimer? _focusTick;
    DailyFocus _daily;
    TodoViewModel? _timedTask;
    TodoViewModel? _lastCompleted;
    DateTime? _completionStamp;
    TodoQueryOptions? _completionScope;
    FocusBar? _focusBar;
    ActivityWindow? _activityWindow;
    TodoViewModel? CurrentFocus => _focusClock.Active ? _timedTask : _daily.Next;
    TodoQueryOptions? _displayScope;
    string _displayScopeName = "";
    bool OutsideScope(TodoViewModel? task) => task != null && _displayScope != null &&
        !TodoQuery.MatchesNode(task.Item, _displayScope, DateTime.Now);

    void InitFocus()
    {
        IsVisibleChanged += (_, _) => ScheduleFocusClock();
        StateChanged += (_, _) => ScheduleFocusClock();
        DailyStrip.Inspect+=()=>OpenToolbox("Week");
        FocusCard.IsVisibleChanged+=(_,_)=>{ScheduleFocusClock();UpdateStrip();};
        FocusTimerBtn.ContextMenuOpening += (_, _) => PopulateDurations();
        FocusTimerBtn.ContextMenu = new ContextMenu();
        PopulateDurations();
    }

    void PopulateDurations()
    {
        var menu = FocusTimerBtn.ContextMenu;
        menu.Items.Clear();
        foreach (int minutes in new[] { 5, 15, 25, 45, 60 })
        {
            var item = new MenuItem { Header = Loc.F("Focus.For", minutes), IsEnabled = !_focusClock.Active,
                IsCheckable = true, IsChecked = minutes == _settings.FocusMinutes };
            item.Click += (_, _) =>
            {
                _settings.FocusMinutes = minutes;
                _settings.Save();
                RenderFocus();
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(RuleCommand(Loc.Get("Kit.ToolWeek"),()=>OpenToolbox("Week")));
        menu.Items.Add(RuleCommand(Loc.Get("Hours.Title"), () => ShowWorkReview()));
    }

    void AgendaHeader_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateAgendaHeader();
        if ((e.PreviousSize.Width < 510) != (e.NewSize.Width < 510)) RenderFocus();
    }

    void UpdateAgendaHeader()
    {
        if (AgendaHeader == null || AgendaHeader.ActualWidth < 1) return;
        TimelineSwitchLabel.Visibility = AgendaHeader.ActualWidth < (Loc.Lang == "en" ? 510 : 450)
            ? Visibility.Collapsed : Visibility.Visible;
        WeekCapacity.Visibility=AgendaHeader.ActualWidth>610?Visibility.Visible:Visibility.Collapsed;
        var room = AgendaHeader.ActualWidth - AgendaActions.DesiredSize.Width;
        DateText.Visibility = room >= (Loc.Lang == "en" ? 290 : 228) ? Visibility.Visible : Visibility.Collapsed;
    }

    void NewDetailsVisibility_Changed(object sender, DependencyPropertyChangedEventArgs e) => UpdateFocusVisibility();

    void UpdateFocusVisibility()
    {
        if (FocusCard == null) return;
        bool show = !_calMode && NewDetailsPanel.Visibility != Visibility.Visible &&
            (!_timelineMode || _timelineDate == DateTime.Today || _focusClock.Active) &&
            (_focusClock.Active || _focusClock.Finished ||
                (!_settings.CompactTasks && (_displayScope == null || _daily.Total != 0)));
        TimelineWeek.Visibility = _timelineMode && NewDetailsPanel.Visibility != Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        FocusCard.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        UpdateStrip();
    }

    void RememberCompletion(TodoViewModel vm)
    {
        if (vm.IsDone)
        {
            _lastCompleted = vm;
            _completionScope = ActiveScope;
            _completionStamp = vm.CompletedAt;
            if (_focusClock.TaskId == vm.Id) StopFocusTimer();
        }
        else if (ReferenceEquals(vm, _lastCompleted)) _lastCompleted = null;
    }

    void RefreshFocus()
    {
        if (_batchingTodos || _suppressSave || FocusCard == null) return;
        _displayScope = ActiveScope;
        _displayScopeName = _displayScope == null ? "" : ScopeName(_displayScope);
        var now = DateTime.Now;
        _daily = DailyFocus.From(_all, now.Date, _displayScope, now);
        if (_lastCompleted is { } prior && (!prior.IsDone || prior.CompletedAt != _completionStamp ||
            !ReferenceEquals(FindVmById(prior.Id), prior))) _lastCompleted = null;
        if (_timedTask is { } task && !ReferenceEquals(FindVmById(task.Id), task))
        {
            EndFocusEntry(DateTimeOffset.UtcNow);
            _focusClock.Stop();
            _timedTask = null;
            _focusTick?.Stop();
        }
        UpdateFocusVisibility();
        UpdateAgendaHeader();
        RenderFocus();
        RequestTimelineRefresh();
        _activityWindow?.ScheduleRefresh();
    }

    void UpdateStrip()
    {
        if(DailyStrip==null || _settings==null)return;
        var look=_previewDensity ?? _settings.Appearance;
        bool compact=ActualHeight>0 && ActualHeight<615 && look.Adaptive;
        bool show=FocusCard.IsVisible && !compact && look.Scenery && !_settings.LowPowerMode &&
            !SystemParameters.HighContrast && !_shutdown.IsClosingCommitted;
        var blocks=show?CapacityPlanner.Blocks(_all.SelectMany(t=>t.Flatten()).Select(v=>v.Item)):[];
        var now=DateTime.Now;
        var load=show && blocks.Length>0?CapacityPlanner.Measure(now.Date,now,_settings.PlanningHours,blocks):null;
        bool has=load?.Planned>0;
        DailyStrip.Visibility=has?Visibility.Visible:Visibility.Collapsed;
        DailyStrip.SetPlan(has?load:null,_settings.PlanningHours);
        FocusWaves.Visibility=!has && show?Visibility.Visible:Visibility.Hidden;
        if(has)Panel.SetZIndex(DailyStrip,1);
    }

    void RenderFocus()
    {
        var now = DateTimeOffset.UtcNow;
        var row = CurrentFocus;
        var active = _focusClock.Active;
        var remaining = _focusClock.Remaining(now);
        int seconds = active ? (int)Math.Ceiling(remaining.TotalSeconds) : _settings.FocusMinutes * 60;
        var time = $"{seconds / 60:00}:{seconds % 60:00}";
        var meta = active ? Loc.Get(_focusClock.Paused ? "Focus.Paused" : "Focus.Title")
            : _focusClock.Finished ? Loc.Get("Focus.Complete") : Loc.Get("Focus.Next");
        if (row?.DueAt != null && !active && !_focusClock.Finished)
            meta += "  " + row.DueText;
        var count = Loc.F("Focus.Count", _daily.Completed, _daily.Total);
        if (AgendaHeader.ActualWidth < 510)
        {
            if (active) meta += $"  ·  {_daily.Completed}/{_daily.Total}";
            else if (!_focusClock.Finished)
                meta = row?.DueAt is DateTime due
                    ? (due.Date == DateTime.Today ? due.ToString("HH:mm") : due.ToString("MM/dd HH:mm")) +
                        $"  ·  {_daily.Completed}/{_daily.Total}"
                    : count;
        }
        else meta += "    ·    " + count;
        var title = row?.Text ?? Loc.Get(active ? "Focus.Timer" : "Focus.Empty");
        if (row == null)
        {
            meta = _focusClock.Finished ? Loc.Get("Focus.Complete") : active
                ? Loc.Get(_focusClock.Paused ? "Focus.Paused" : "Focus.Title")
                : _daily.Completed == 0 ? Loc.Get("Focus.Timer") : count;
            title = active ? Loc.F("Focus.Time", time) : Loc.F("Focus.For", _settings.FocusMinutes);
        }
        string hint = _focusClock.Running ? Loc.Get("Focus.Pause") : _focusClock.Paused
            ? Loc.Get("Focus.Resume") : Loc.F("Focus.For", _settings.FocusMinutes) + " · " + Loc.Get("Focus.Adjust");
        string glyph = _focusClock.Running ? "\uE769" : _focusClock.Paused ? "\uE768" : "\uE916";
        var fraction = active ? remaining.TotalSeconds / _focusClock.Duration.TotalSeconds : _daily.Fraction;
        bool outside = OutsideScope(row);
        bool slim = _density?.Small == true;
        if (!active && !_focusClock.Finished && row != null)
        {
            if (row.Item.PlanAt is DateTime block && DailyFocus.NextAt(row) == block)
            {
                var start = block < DateTime.Now ? Loc.Get("P.PlanPassed") : Loc.Get("P.PlanAt");
                meta = slim ? start + " " + block.ToString("HH:mm")
                    : block < DateTime.Now ? Loc.F("P.PassedSlot",block.ToString("MM/dd HH:mm"),row.Item.EstimatedMinutes)
                    : row.PlanText;
            }
            else if (slim && row.DueAt is DateTime deadline)
                meta = Loc.Get(row.IsOverdue ? "Timeline.Overdue" : "P.DueAtShort") + " " + deadline.ToString("HH:mm");
            else if (slim) meta = Loc.Get("Focus.Next");
        }
        if (_displayScope != null)
        {
            meta = outside ? Loc.Get(_focusClock.Paused ? "P.OutsidePaused" : "P.Outside") :
                active ? _displayScopeName + " · " + Loc.Get(_focusClock.Paused ? "Focus.Paused" : "Focus.Title") :
                row == null ? _displayScopeName : Loc.F("P.ScopedNext", _displayScopeName) +
                (row != null && DailyFocus.NextAt(row) is DateTime at ? " · " + at.ToString("MM/dd HH:mm") : "");
            if (!active && row == null) title = Loc.Get("P.ScopedEmpty");
        }
        var cardMeta = meta;
        if (_timelineMode)
        {
            cardMeta = active ? Loc.Get(_focusClock.Paused ? "Focus.Paused" : "Focus.Title")
                : _focusClock.Finished ? Loc.Get("Focus.Complete")
                : row == null ? Loc.Get("Focus.Timer") : Loc.Get("Focus.Next") +
                    (TaskSchedule.From(row.Item).On(_timelineDate) ? " · " + TaskSchedule.From(row.Item).Range(_timelineDate) :
                    row.DueAt == null ? " · " + Loc.Get("Timeline.Unscheduled") : " · " + row.DueText);
        }
        if (FocusTaskTitle.Text != title) FocusTaskTitle.Text = title;
        if (FocusMeta.Text != cardMeta) { FocusMeta.Text = cardMeta; FocusMeta.ToolTip = cardMeta; }
        FocusDetails.ToolTip = row == null ? hint : Loc.Get("Focus.Open");
        FocusDoneBtn.Visibility = row != null && !outside ? Visibility.Visible : Visibility.Collapsed;
        FocusDoneBtn.IsEnabled = row != null && !outside;
        var finishLabel=row==null ? Loc.Get("Focus.Done") : Loc.Get("Focus.Done") + " · " + row.Text;
        if (FocusDoneBtn.ToolTip as string != finishLabel)
        {
            FocusDoneBtn.ToolTip = finishLabel;
            AutomationProperties.SetName(FocusDoneBtn, finishLabel);
        }
        bool canUndo = _lastCompleted!=null && _completionScope==_displayScope;
        UndoFocusBtn.Visibility = canUndo ? Visibility.Visible : Visibility.Collapsed;
        EmptyUndoFocus.Visibility = canUndo && _displayScope!=null && _view.Count==0 ? Visibility.Visible : Visibility.Collapsed;
        if (canUndo)
        {
            var undoTitle=Loc.Get("Focus.Undo") + " · " + _lastCompleted!.Text;
            if (EmptyUndoFocus.ToolTip as string != undoTitle) EmptyUndoFocus.ToolTip = UndoFocusBtn.ToolTip = undoTitle;
        }
        StopFocusBtn.Visibility = active || _focusClock.Finished ? Visibility.Visible : Visibility.Collapsed;
        TimerIcon.Text = glyph;
        FocusTime.Text = time;
        FocusTimerBtn.ToolTip = hint;
        AutomationProperties.SetName(FocusTimerBtn, hint);
        int total = _timelineMode ? _scheduledCount : _daily.Total;
        double dial = _timelineMode && !active ? total == 0 ? 0 : (double)_scheduledDone / total : fraction;
        FocusDial.Fraction = dial;
        FocusRatio.Text = !active && total == 0 ? "—" : $"{dial:P0}".Replace(" ", "");
        _focusBar?.Refresh(new(title, meta, time, glyph, hint, row != null && !outside, canUndo, active, fraction));
    }

    internal void CompleteFocus()
    {
        if (CurrentFocus is { IsDone: false } task && !OutsideScope(task) &&
            ReferenceEquals(task, FindVmById(task.Id)))
            task.IsDone = true;
    }

    internal void UndoFocus()
    {
        var task = _lastCompleted;
        _lastCompleted = null;
        if (task is { IsDone: true } && task.CompletedAt == _completionStamp &&
            ReferenceEquals(task, FindVmById(task.Id)))
            task.IsDone = false;
        else RefreshFocus();
    }

    void FocusDone_Click(object sender, RoutedEventArgs e) => CompleteFocus();
    void FocusUndo_Click(object sender, RoutedEventArgs e) => UndoFocus();
    void FocusTimer_Click(object sender, RoutedEventArgs e) => ToggleFocusTimer();
    void StopFocus_Click(object sender, RoutedEventArgs e) => StopFocusTimer();
    void FocusDetails_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentFocus is { } row) RevealTask(row);
        else ToggleFocusTimer();
    }

    internal void ToggleFocusTimer()
    {
        var now = DateTimeOffset.UtcNow;
        if (_focusClock.Running)
        {
            EndFocusEntry(now);
            if (!_focusClock.Tick(now)) _focusClock.Pause(now);
            else NotifyFocusFinished();
        }
        else if (_focusClock.Paused)
        {
            _focusClock.Resume(now);
            BeginFocusEntry(now);
        }
        else { StartFocus(_daily.Next); return; }
        RequestTimelineRefresh();
        UpdateFocusVisibility();
        RenderFocus();
        ScheduleFocusClock();
    }

    void StartFocus(TodoViewModel? task)
    {
        if (_focusClock.Active || task?.IsDone == true) return;
        _timedTask = task;
        var now = DateTimeOffset.UtcNow;
        _focusClock.Start(task, _settings.FocusMinutes, now);
        BeginFocusEntry(now);
        RequestTimelineRefresh();
        UpdateFocusVisibility();
        RenderFocus();
        ScheduleFocusClock();
    }

    internal void StopFocusTimer()
    {
        _focusTick?.Stop();
        EndFocusEntry(DateTimeOffset.UtcNow);
        _focusClock.Stop();
        _timedTask = null;
        RequestTimelineRefresh();
        UpdateFocusVisibility();
        RenderFocus();
    }

    void NotifyFocusFinished()
    {
        EndFocusEntry(DateTimeOffset.UtcNow);
        RequestTimelineRefresh();
        UpdateFocusVisibility();
        if (!AppPaths.IsSandbox)
            ShowTrayInfo(Loc.Get("Focus.Complete"), string.IsNullOrWhiteSpace(_focusClock.Title)
                ? Loc.Get("Focus.Timer") : _focusClock.Title, ShowFromTray);
        _timedTask = null;
    }

    void ScheduleFocusClock()
    {
        _focusTick?.Stop();
        if (!_focusClock.Running || _shutdown.IsClosingCommitted) return;
        var now = DateTimeOffset.UtcNow;
        if (_focusClock.Tick(now))
        {
            NotifyFocusFinished();
            RenderFocus();
            return;
        }
        if (_focusTick == null)
        {
            _focusTick = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
            _focusTick.Tick += (_, _) => ScheduleFocusClock();
        }
        var seconds = _focusClock.Remaining(now).TotalSeconds;
        if (FocusCard.IsVisible && WindowState != WindowState.Minimized ||
            _focusBar is { IsVisible: true, WindowState: not WindowState.Minimized })
        {
            RenderFocus();
            seconds = Math.Min(1, seconds);
        }
        _focusTick.Interval = TimeSpan.FromSeconds(Math.Max(.05, seconds));
        _focusTick.Start();
    }

    void FocusMini_Click(object sender, RoutedEventArgs e) => ShowFocusBar();

    void ShowFocusBar()
    {
        if (Presenting) return;
        if (!IsEnabled || _shutdown.IsClosingCommitted || ThemeDialog.IsOpen) return;
        if (_focusBar != null) { _focusBar.Activate(); return; }
        CloseOverlaysBeforeToolSwitch();
        var bar = _focusBar = new FocusBar(this);
        bar.Closed += (_, _) =>
        {
            _focusBar = null;
            if (!bar.Dismissing && !_shutdown.IsClosingCommitted && !Dispatcher.HasShutdownStarted)
                ShowFromTray();
        };
        bar.StateChanged += (_, _) => ScheduleFocusClock();
        bar.Show();
        RenderFocus();
        HideToTray(false);
        ScheduleFocusClock();
    }

    void DismissFocusBar()
    {
        if (_focusBar is not { } bar) return;
        bar.Dismissing = true;
        bar.Close();
        ScheduleFocusClock();
    }

    void Activity_Click(object sender, RoutedEventArgs e) => ShowActivity();
    void ShowActivity()
    {
        if (_activityWindow != null) { _activityWindow.Activate(); return; }
        var window = _activityWindow = new ActivityWindow(_all) { Owner = this };
        window.Closed += (_, _) => _activityWindow = null;
        window.Review += () => ShowWorkReview(window);
        window.OpenTask += id =>
        {
            window.Close();
            if (FindVmById(id) is { } task) RevealTask(task);
        };
        window.Show();
    }
}

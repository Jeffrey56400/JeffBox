using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using TodoApp.Services;

namespace TodoApp;

public partial class MainWindow
{
    bool _timelineMode;
    int _scheduledCount;
    int _scheduledDone;
    bool _timelinePending;
    bool _timelineDirty;
    bool _showTimelineLate = true;
    bool _showTimelineUnscheduled = true;
    DateTime _timelineToday = DateTime.Today;
    DateTime _timelineDate = DateTime.Today;
    Guid? _timelineReveal;

    void TimelineView_Click(object sender, RoutedEventArgs e) =>
        SetTodoPresentation(calendar: false, timeline: !_timelineMode, save: true);

    void SyncTimelineMode()
    {
        _timelineDirty = _timelineMode;
        TimelinePanel.Visibility = _timelineMode ? Visibility.Visible : Visibility.Collapsed;
        DoneBar.Visibility = DoneText.Visibility = _timelineMode ? Visibility.Collapsed : Visibility.Visible;
        AllProgressHint.Visibility = TimelinePanel.Visibility;
        if (!_timelineMode)
        {
            TimelineDates.ItemsSource = null;
            TimelineList.ItemsSource = null;
            _timelineReveal = null;
        }
        ApplyTimelineLanguage();
    }

    void ApplyTimelineLanguage()
    {
        UpdateEntryPreview();
        DialHost.ToolTip = Loc.Get(_timelineMode ? "Timeline.Dial" : "Focus.Explain");
        TimelineSwitchLabel.Text = Loc.Get(_timelineMode ? "Timeline.List" : "Timeline.Title");
        TimelineSwitchIcon.Text = _timelineMode ? "\uE8FD" : "\uE823";
        AutomationProperties.SetName(TimelineViewBtn, TimelineSwitchLabel.Text);
        InputHintTb.Text = Loc.Get(_timelineMode ? "Timeline.Hint" : "InputPlaceholder");
        if (!_timelineMode)
        {
            HeaderTitleTb.Text = Loc.Get("HeaderTitle");
            InputBox.ClearValue(ToolTipProperty);
            UpdateHeaderDateText();
            return;
        }
        bool today = _timelineDate == DateTime.Today;
        HeaderTitleTb.Text = today ? Loc.Get("Timeline.Today") : _timelineDate.ToString(
            Loc.Lang == "en" ? "MMM d" : "M月d日", CultureInfo.InvariantCulture);
        if (today) UpdateHeaderDateText();
        else DateText.Text = _timelineDate.ToString(Loc.Lang == "en" ? "yyyy · dddd" : "yyyy年 · dddd",
            Loc.Lang == "en" ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo("zh-CN"));
        InputBox.ToolTip = Loc.F("Timeline.Target", _timelineDate.ToString("yyyy-MM-dd"));
    }

    // Coalesce a task's related property changes. The one-second focus ticker never rebuilds the list.
    void RequestTimelineRefresh()
    {
        if (!_timelineMode || _batchingTodos || _suppressSave) return;
        _timelineDirty = true;
        if (_timelinePending || !TimelinePanel.IsVisible) return;
        _timelinePending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _timelinePending = false;
            if (_timelineMode && _timelineDirty && TimelinePanel.IsVisible && !_shutdown.IsClosingCommitted) RefreshTimeline();
        });
    }

    void TimelineVisible_Changed(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && (_timelineDirty || _timelineToday != DateTime.Today)) RequestTimelineRefresh();
    }

    void RefreshTimeline()
    {
        if (!_timelineMode) return;
        _timelineDirty = false;
        if (_timelineToday != DateTime.Today)
        {
            if (_timelineDate == _timelineToday) _timelineDate = DateTime.Today;
            _timelineToday = DateTime.Today;
        }

        var plan = TimelineDay.Build(_all, _timelineDate, _timelineToday);
        var day = plan.Week.Single(d => d.Selected);
        ApplyTimelineLanguage();
        UpdateAgendaHeader();
        UpdateFocusVisibility();
        TimelinePrevWeek.IsEnabled = _timelineDate >= DateTime.MinValue.AddDays(7);
        TimelineNextWeek.IsEnabled = _timelineDate <= DateTime.MaxValue.AddDays(-7);
        TimelineToday.IsEnabled = !day.Today;
        _scheduledCount = day.Count;
        _scheduledDone = day.Done;
        TimelineCount.Text = Loc.F("Timeline.Progress", day.Done, day.Count);
        RenderFocus();
        TimelineDates.ItemsSource = plan.Week;

        var selected = (TimelineList.SelectedItem as TimelineRow)?.Task;
        var rows = new List<object>();
        TimelineRow Row(TodoViewModel task, bool late = false) => new(task, late,
            _focusClock.Active && _timedTask == task, !_focusClock.Active && !task.IsDone, _focusClock.Paused)
        { WorkStart = !late && TaskSchedule.From(task.Item).On(_timelineDate) ? task.Item.PlanAt : null, DisplayDay = _timelineDate };
        foreach (var task in plan.Scheduled) rows.Add(Row(task));
        if (day.Count == 0) rows.Add(Loc.Get("Timeline.NoDue"));
        void Group(string key, List<TodoViewModel> tasks, bool expanded, bool late)
        {
            if (tasks.Count == 0) return;
            rows.Add(new TimelineCaption(key, tasks.Count, expanded));
            if (expanded)
                foreach (var task in tasks) rows.Add(Row(task, late));
        }
        Group("Timeline.Late", plan.Overdue, _showTimelineLate, true);
        Group("Timeline.Unscheduled", plan.Unscheduled, _showTimelineUnscheduled, false);
        var animate = Motion.CaptureRows(TimelineList);
        TimelineList.ItemsSource = rows;
        animate?.Invoke();
        if (_timelineReveal is Guid id)
        {
            _timelineReveal = null;
            SelectTimelineRow(id, focus: false);
        }
        else if (selected != null)
            TimelineList.SelectedItem = rows.OfType<TimelineRow>().FirstOrDefault(r => ReferenceEquals(r.Task, selected));
    }

    void ShowTimelineDay(DateTime date)
    {
        _timelineDate = DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified);
        _timelineReveal = null;
        TimelineList.SelectedItem = null;
        RefreshTimeline();
        if (TimelineList.Items.Count > 0) TimelineList.ScrollIntoView(TimelineList.Items[0]);
    }

    void MoveTimelineDate(int delta)
    {
        int remaining = delta < 0 ? (_timelineDate - DateTime.MinValue).Days : (DateTime.MaxValue - _timelineDate).Days;
        if (remaining >= Math.Abs(delta)) ShowTimelineDay(_timelineDate.AddDays(delta));
    }

    void TimelineDay_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TimelineDate day }) ShowTimelineDay(day.Date);
    }

    void TimelinePrevWeek_Click(object sender, RoutedEventArgs e) => MoveTimelineDate(-7);
    void TimelineNextWeek_Click(object sender, RoutedEventArgs e) => MoveTimelineDate(7);
    void TimelineToday_Click(object sender, RoutedEventArgs e) => ShowTimelineDay(DateTime.Today);

    void TimelineAdd_Click(object sender, RoutedEventArgs e)
    {
        InputBox.Focus();
        if (!string.IsNullOrWhiteSpace(InputBox.Text) || NewDatePicker.SelectedDate != null) return;
        var now = DateTime.Now;
        int next = _timelineDate == now.Date ? Math.Min((now.Hour * 2 + now.Minute / 30 + 1) * 30, 1439) : 540;
        InputBox.Text = $"{next / 60:00}:{next % 60:00} ";
        InputBox.CaretIndex = InputBox.Text.Length;
    }

    void TimelineGroup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TimelineCaption group }) return;
        if (group.Key == "Timeline.Late") _showTimelineLate = !_showTimelineLate;
        else _showTimelineUnscheduled = !_showTimelineUnscheduled;
        RefreshTimeline();
        var current = TimelineList.Items.OfType<TimelineCaption>().FirstOrDefault(g => g.Key == group.Key);
        if (current != null) TimelineList.ScrollIntoView(current);
    }

    void TimelineOpen_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TimelineRow row } && ReferenceEquals(row.Task, FindVmById(row.Task.Id)))
            OpenDetail(row.Task);
    }

    void TimelineFocus_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TimelineRow row } && ReferenceEquals(row.Task, FindVmById(row.Task.Id)))
            StartFocus(row.Task);
    }

    void RevealTimelineTask(TodoViewModel task)
    {
        if ((task.Item.PlanAt ?? task.DueAt) is DateTime date) _timelineDate = date.Date;
        else _showTimelineUnscheduled = true;
        _timelineReveal = task.Id;
        RequestTimelineRefresh();
    }

    bool SelectTimelineRow(Guid? id, bool focus)
    {
        var item = TimelineList.Items.OfType<TimelineRow>().FirstOrDefault(r => id == null || r.Task.Id == id);
        if (item == null) return false;
        TimelineList.SelectedItem = item;
        TimelineList.ScrollIntoView(item);
        if (focus)
        {
            TimelineList.UpdateLayout();
            if (TimelineList.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem content)
                content.Focus();
        }
        return true;
    }

    void FocusTimelineTask(Guid? id)
    {
        if (!SelectTimelineRow(id, focus: true)) InputBox.Focus();
    }

    bool HandleTimelineKey(KeyEventArgs e)
    {
        if (e.KeyboardDevice.Modifiers != ModifierKeys.None) return false;
        if (InputBox.IsKeyboardFocused && e.Key == Key.Down) FocusTimelineTask(null);
        else if (TimelineWeek.IsKeyboardFocusWithin || TimelineList.IsKeyboardFocusWithin)
        {
            if (e.Key is Key.Left or Key.Right)
            {
                MoveTimelineDate(e.Key == Key.Left ? -1 : 1);
                FocusTimelineDate();
            }
            else if (TimelineWeek.IsKeyboardFocusWithin && e.Key is Key.PageUp or Key.PageDown or Key.Home)
            {
                if (e.Key == Key.Home) ShowTimelineDay(DateTime.Today);
                else MoveTimelineDate(e.Key == Key.PageUp ? -7 : 7);
                FocusTimelineDate();
            }
            else if (Keyboard.FocusedElement is ListBoxItem { DataContext: TimelineRow item } && e.Key is Key.Enter or Key.Space)
            {
                if (!e.IsRepeat)
                {
                    if (e.Key == Key.Enter) OpenDetail(item.Task);
                    else item.Task.IsDone = !item.Task.IsDone;
                }
            }
            else return false;
        }
        else return false;
        e.Handled = true;
        return true;
    }

    void FocusTimelineDate()
    {
        TimelineDates.UpdateLayout();
        var chosen = TimelineDates.Items.OfType<TimelineDate>().FirstOrDefault(d => d.Selected);
        if (chosen != null && TimelineDates.ItemContainerGenerator.ContainerFromItem(chosen) is ContentPresenter p)
            FindChildren<Button>(p).FirstOrDefault()?.Focus();
    }
}

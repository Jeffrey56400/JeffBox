using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TodoApp.Services;

namespace TodoApp;

public partial class MainWindow
{
    TodoViewModel? _dragSchedule;
    Button? _dragStart;
    Button? _dayHover;
    Point _downPoint;
    bool _movingSchedule;
    DateTime? _dragOriginal;
    int _dragPlanMinutes;
    Func<bool>? _undoSchedule;

    internal static TimeSpan TimelineTimeAt(double x, double width, bool precise)
    {
        if (!double.IsFinite(x) || !double.IsFinite(width) || width <= 0) return TimeSpan.Zero;
        int step = precise ? 5 : 15;
        return TimeSpan.FromMinutes(Math.Clamp(Math.Round(x / width * 1440 / step) * step, 0, 1439));
    }

    void TimelinePointerDown(object sender, MouseButtonEventArgs e)
    {
        CancelScheduleDrag();
        if (!_timelineMode || !CanCapture || sender is not Button { DataContext: TimelineRow row } button || row.Task.IsDone) return;
        _dragStart = button;
        _dragSchedule = row.Task;
        _dragOriginal = row.WorkStart ?? row.Task.DueAt;
        _dragPlanMinutes = row.WorkStart.HasValue ? row.Task.Item.EstimatedMinutes : 0;
        _downPoint = e.GetPosition(this);
    }

    void TimelinePointerMove(object sender, MouseEventArgs e)
    {
        if (_dragSchedule == null) return;
        if (e.LeftButton != MouseButtonState.Pressed || !_timelineMode) { CancelScheduleDrag(); return; }
        if (!_movingSchedule)
        {
            var delta = e.GetPosition(this) - _downPoint;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            if (_dragStart?.IsMouseCaptured != true) { CancelScheduleDrag(); return; }
            _movingSchedule = true;
            if (!Mouse.Capture(TimelineList)) { CancelScheduleDrag(); return; }
            TimelineToolbar.Visibility = Visibility.Collapsed;
            TimelineTimeDrop.Visibility = Visibility.Visible;
            TimelineList.Focus();
            TimelinePanel.UpdateLayout();
        }
        e.Handled = true;
        ShowTimeTarget(e.GetPosition(this),Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    internal DateTime? ShowTimeTarget(Point pointer, bool precise)
    {
        Button? dayButton = null;
        DateTime? candidate = null;
        TimeCursor.Visibility = Visibility.Hidden;
        var onDate = TranslatePoint(pointer,TimelineDates);
        if (new Rect(TimelineDates.RenderSize).Contains(onDate))
        {
            for (int i=0;i<TimelineDates.Items.Count;i++)
            {
                if (TimelineDates.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement tile ||
                    !new Rect(tile.RenderSize).Contains(TranslatePoint(pointer,tile))) continue;
                dayButton = FindChildren<Button>(tile).FirstOrDefault();
                if (dayButton?.DataContext is TimelineDate date)
                    candidate = date.Date + (_dragOriginal?.TimeOfDay ?? TimeSpan.FromHours(9));
                break;
            }
        }
        else if (new Rect(TimelineTimeDrop.RenderSize).Contains(TranslatePoint(pointer,TimelineTimeDrop)))
        {
            double width = TimeTrack.ActualWidth;
            var slot = TimelineTimeAt(TranslatePoint(pointer,TimeTrack).X,width,precise);
            candidate = _timelineDate.Date + slot;
            TimeCursor.Margin = new Thickness(Math.Max(0,(width - 3) * slot.TotalMinutes / 1439),0,0,0);
            TimeCursor.Visibility = Visibility.Visible;
        }
        if (_dayHover != dayButton)
        {
            if (_dayHover != null) _dayHover.Tag = null;
            _dayHover = dayButton;
            if (_dayHover != null) _dayHover.Tag = "DropTarget";
        }
        TimelineDropText.Text = candidate is { } time
            ? Loc.F("Drag.Target",time.ToString("MM/dd HH:mm")) + (time < DateTime.Now ? " · " + Loc.Get("Entry.Past") : "")
            : Loc.Get("Drag.Header");
        TimelineDropText.SetResourceReference(TextBlock.ForegroundProperty,candidate < DateTime.Now ? "Danger" : "Accent");
        return candidate;
    }

    async void TimelinePointerUp(object sender, MouseButtonEventArgs e)
    {
        if (!_movingSchedule || _dragSchedule == null) { CancelScheduleDrag(); return; }
        e.Handled = true;
        var target = ShowTimeTarget(e.GetPosition(this), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        var task = _dragSchedule;
        var prior = _dragOriginal;
        int minutes = _dragPlanMinutes;
        CancelScheduleDrag();
        if (!target.HasValue) return;
        var before = TaskSchedule.From(task.Item);
        var part = minutes > 0 ? MovePart.Plan : MovePart.Deadline;
        if (before.Move(target.Value, part, target.Value.TimeOfDay) is { Late: true } next &&
            (!await Views.ThemeDialog.ConfirmAsync(next.Summary(true) + Environment.NewLine +
                Loc.F("P.PlanLate",next.Due!.Value.ToString("g")), Loc.Get("Time.AskLate")) ||
                TaskSchedule.From(task.Item) != before)) return;
        if (minutes > 0)
        {
            if (task.Item.PlanAt == prior && task.Item.EstimatedMinutes == minutes) MovePlannedTask(task,target.Value);
        }
        else if (task.DueAt == prior) MoveScheduledTask(task,target.Value);
    }

    void TimelineCaptureLost(object sender, MouseEventArgs e)
    {
        if (e.OriginalSource == TimelineList || !_movingSchedule && e.OriginalSource == _dragStart) CancelScheduleDrag();
    }

    void TimelineDragKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _movingSchedule)
        {
            e.Handled = true;
            CancelScheduleDrag();
        }
    }

    void CancelScheduleDrag()
    {
        _dragStart = null;
        _dragSchedule = null;
        _dragOriginal = null;
        _dragPlanMinutes = 0;
        if (!_movingSchedule) return;
        _movingSchedule = false;
        if (_dayHover != null) _dayHover.Tag = null;
        _dayHover = null;
        TimelineToolbar.Visibility = Visibility.Visible;
        TimelineTimeDrop.Visibility = Visibility.Collapsed;
        if (TimelineList.IsMouseCaptured) TimelineList.ReleaseMouseCapture();
    }

    internal bool MoveScheduledTask(TodoViewModel task,DateTime target)
    {
        if (!_timelineMode || task.IsDone || task.DueAt == target || !CanCapture || FindVmById(task.Id) != task) return false;
        var row = new SearchResult(SearchKind.Todo,task.Id.ToString(),task.Text,"");
        var result = MoveSearchTask(row,target.Date,MovePart.Deadline,target.TimeOfDay,allowLate: true);
        if (result.Undo == null) { PresentStorageSaveFailure(); return false; }
        return RememberTimeMove(task,target,result,false);
    }

    internal bool MovePlannedTask(TodoViewModel task,DateTime target)
    {
        if (!_timelineMode || !CanCapture || task.IsDone || task.Item.PlanAt == null ||
            task.Item.PlanAt == target || FindVmById(task.Id) != task) return false;
        var block = new TimeBlock(target,task.Item.EstimatedMinutes);
        if (!block.Valid) return false;
        if (PlannerFor(task).Conflict(block) != null) { OpenTimePlan(task,target);return false; }
        var result = SetTimePlan(task,target,block.Minutes);
        if (result.Undo == null) { PresentStorageSaveFailure(); return false; }
        return RememberTimeMove(task,target,result,true);
    }

    bool RememberTimeMove(TodoViewModel task,DateTime target,QuickChange result,bool planned)
    {
        var previousDate = _timelineDate;
        _undoSchedule = () =>
        {
            if (result.Undo?.Invoke() != true) return false;
            ShowTimelineDay(previousDate);
            return true;
        };
        UndoTimeMove.ToolTip = Loc.F("Drag.Moved",target.ToString("MM/dd HH:mm"));
        UndoTimeMove.Visibility = Visibility.Visible;
        if (planned) RevealTimelineTask(task);
        else { _timelineDate = target.Date; _timelineReveal = task.Id; RequestTimelineRefresh(); }
        Motion.Pulse(UndoTimeMove);
        return true;
    }

    void UndoTimeMove_Click(object sender, RoutedEventArgs e)
    {
        var undo = _undoSchedule;
        _undoSchedule = null;
        UndoTimeMove.Visibility = Visibility.Collapsed;
        if (undo != null && !undo()) _ = Views.ThemeDialog.AlertAsync(Loc.Get("Drag.Change"),Loc.Get("Actions.Stale"));
    }
}

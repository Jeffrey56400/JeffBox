using System.Windows;
using TodoApp.Services;
using TodoApp.Views;

namespace TodoApp;

public partial class MainWindow
{
    TodoViewModel? EditableSchedule(SearchResult row)
    {
        if (!CanCapture || _suppressSave || TodoStorage.LastLoadFailed || row.Kind != SearchKind.Todo || row.Completed ||
            !Guid.TryParse(row.Key, out var id) || FindVmById(id) is not { IsDone: false } task ||
            task.Text != row.Title || row.Timing is { } snapshot && snapshot != TaskSchedule.From(task.Item))
            return null;
        return task;
    }

    internal QuickChange? PlanFromSearch(SearchResult row, Window owner)
    {
        if (EditableSchedule(row) is not { } task) return new(Loc.Get("Actions.Stale"));
        if (ReferenceEquals(_detailVm, task)) CloseDetail();
        if (EditableSchedule(row) != task) return new(Loc.Get("Actions.Stale"));
        var dialog = PlanDialog(task, owner, null);
        if (dialog.ShowDialog() != true) return null;
        if (EditableSchedule(row) != task) return new(Loc.Get("Actions.Stale"));
        var change = SetTimePlan(task, dialog.Start, dialog.Minutes);
        return change.Undo == null ? change : change with { Message = Loc.Get("Time.Done") + " · " + task.PlanText };
    }

    internal (TaskSchedule? Target, string Message) PreviewMove(SearchResult row, DateTime day, MovePart part, TimeSpan? time = null)
    {
        if (EditableSchedule(row) is not { } vm) return (null, Loc.Get("Actions.Stale"));
        var before = TaskSchedule.From(vm.Item);
        if (before.Move(day, part, time) is not { } after) return (null, Loc.Get("P.PlanBad"));
        if (after == before) return (null, Loc.Get("Time.Same"));
        if (after.Plan is DateTime start && before.Plan != start &&
            PlannerFor(vm).Conflict(new(start, after.Minutes)) is { } other)
            return (null, Loc.F("P.PlanConflict", other.Text));
        return (after, after.Summary() + (after.Late ? Environment.NewLine + Loc.F("P.PlanLate", after.Due!.Value.ToString("g")) : ""));
    }

    internal QuickChange MoveSearchTask(SearchResult row, DateTime day, MovePart part, TimeSpan? time = null, bool allowLate = false)
    {
        if (EditableSchedule(row) is not { } task) return new(Loc.Get("Actions.Stale"));
        if (ReferenceEquals(task, _detailVm)) CloseDetail();
        var (target, message) = PreviewMove(row, day, part, time);
        if (target is not { } after || after.Late && !allowLate) return new(message);

        var item = task.Item;
        var oldStart = item.PlannedStart;
        var oldDue = task.DueAt;
        var anchor = item.MonthlyAnchorDay;
        var snooze = item.SnoozedUntil;
        bool Save(bool restore)
        {
            if (part != MovePart.Deadline)
            {
                item.PlannedStart = restore ? oldStart : after.Plan;
                task.RefreshPlan();
            }
            if (part != MovePart.Plan)
            {
                task.DueAt = restore ? oldDue : after.Due;
                if (restore)
                {
                    item.MonthlyAnchorDay = anchor;
                    item.SnoozedUntil = snooze;
                }
            }
            ScheduleTodoSave();
            ApplyFilter();
            RescheduleReminderTimer();
            return TodoStorage.TryFlush().Success;
        }
        if (!Save(false))
        {
            Save(true);
            return new(Loc.Get("Actions.Failed"));
        }
        var signature = OccurrenceSignature(item);
        bool Reverse()
        {
            if (!CanCapture || _suppressSave || TodoStorage.LastLoadFailed || FindVmById(task.Id) != task ||
                OccurrenceSignature(item) != signature) return false;
            if (part != MovePart.Deadline && oldStart is DateTime prev && PlannerFor(task).Conflict(new(prev, after.Minutes)) != null)
                return false;
            if (Save(true)) return true;
            Save(false);
            return false;
        }
        string status = part == MovePart.Both ? Loc.Get("Time.SavedBoth") :
            part == MovePart.Plan ? Loc.F("Time.Plan", after.Plan!.Value.ToString("g")) :
            Loc.F("P.Deadline", after.Due!.Value.ToString("g"));
        return new(Loc.Get("Actions.Saved") + " · " + status, Reverse);
    }
}

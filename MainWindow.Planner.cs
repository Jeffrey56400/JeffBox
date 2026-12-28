using System.Windows;
using TodoApp.Services;
using TodoApp.Views;

namespace TodoApp;

public partial class MainWindow
{
    TimePlanner PlannerFor(TodoViewModel vm) => new(
        _all.SelectMany(t => t.Flatten()).Select(t => t.Item), vm.Id, _settings.PlanningHours);

    internal QuickChange SetTimePlan(TodoViewModel task, DateTime? at, int minutes)
    {
        if (!CanCapture || _suppressSave || TodoStorage.LastLoadFailed || FindVmById(task.Id) != task ||
            minutes is < 0 or > 480 || task.IsDone && minutes > 0) return new(Loc.Get("P.PlanEdited"));
        if (at.HasValue)
        {
            var block = new TimeBlock(at.Value, minutes);
            if (!block.Valid) return new(Loc.Get("P.PlanBad"));
            if (PlannerFor(task).Conflict(block) is { } conflict) return new(Loc.F("P.PlanConflict", conflict.Text));
        }
        var old = task.Item.PlannedStart;
        int previous = task.Item.EstimatedMinutes;
        bool Save(DateTime? start, int duration)
        {
            task.Item.PlannedStart = start;
            task.Item.EstimatedMinutes = duration;
            task.RefreshPlan();
            if (_detailVm == task) PlanStatus.Text = task.PlanText;
            ScheduleTodoSave();
            ApplyFilter();
            return TodoStorage.TryFlush().Success;
        }
        if (!Save(at, minutes))
        {
            Save(old, previous);
            return new(Loc.Get("Actions.Failed"));
        }
        bool Reverse()
        {
            if (!CanCapture || _suppressSave || FindVmById(task.Id) != task || task.IsDone ||
                task.Item.PlannedStart != at || task.Item.EstimatedMinutes != minutes) return false;
            if (old is DateTime prev && new TimeBlock(prev, previous) is { Valid: true } block &&
                PlannerFor(task).Conflict(block) != null) return false;
            if (Save(old, previous)) return true;
            Save(at, minutes);
            return false;
        }
        return new(Loc.Get("Actions.Saved"), Reverse);
    }

    void EditPlan_Click(object sender, RoutedEventArgs e)
    {
        if (_detailVm is not { } task) return;
        CommitDetailEdits();
        OpenTimePlan(task, null);
    }

    void OpenTimePlan(TodoViewModel task, DateTime? suggested)
    {
        if (!CanCapture || ThemeDialog.IsOpen) return;
        var signature = OccurrenceSignature(task.Item);
        var dialog = PlanDialog(task, this, suggested);
        if (dialog.ShowDialog() != true || !CanCapture) return;
        if (signature != OccurrenceSignature(task.Item))
        {
            _ = ThemeDialog.AlertAsync(Loc.Get("P.Plan"), Loc.Get("P.PlanEdited"));
            return;
        }
        var change = SetTimePlan(task, dialog.Start, dialog.Minutes);
        if (change.Undo == null) _ = ThemeDialog.AlertAsync(Loc.Get("P.Plan"), change.Message);
        else if (_timelineMode) RevealTimelineTask(task);
    }
}

using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class PlanningTests
{
    static readonly DateTime Day = new(2026, 12, 28, 0, 0, 0);
    static TodoItem Block(int hour, int minutes) => new() { Text = "block", PlannedStart = Day.AddHours(hour), EstimatedMinutes = minutes };

    [Fact]
    public void FindsAdjacentOpeningsAndIgnoresSelfAndDone()
    {
        var one = Block(10, 45);
        var two = Block(10, 75);
        var three = Block(11, 60);
        var closed = Block(9, 60); closed.IsDone = true;
        var excluded = Block(12, 120);
        var planner = new TimePlanner([one, two, three, closed, excluded], excluded.Id);
        Assert.Null(planner.Conflict(new(Day.AddHours(9), 60)));
        Assert.NotNull(planner.Conflict(new(Day.AddHours(9), 61)));
        Assert.Equal(Day.AddHours(12), planner.Suggest(Day.AddHours(9.5), 45)?.Start);
        Assert.Equal(Day.AddDays(1).AddHours(9), planner.Suggest(Day.AddHours(17.75), 25)?.Start);
        Assert.Null(planner.Suggest(DateTime.MaxValue, 45));
        Assert.Null(planner.Suggest(Day, 0));
        Assert.False(new TimeBlock(DateTime.MaxValue, 2).Valid);
    }

    [Fact]
    public void PlannedAndDueOnSeparateDaysAreVisibleOncePerDay()
    {
        var row = Block(10, 25);
        row.DueAt = Day.AddDays(1);
        var vm = new TodoViewModel(row);
        foreach (int n in new[] { 0, 1 })
        {
            var day = TimelineDay.Build([vm], Day.AddDays(n), Day);
            Assert.Same(vm, Assert.Single(day.Scheduled));
            Assert.Equal(1, day.Week.Single(d => d.Selected).Count);
            Assert.Empty(day.Unscheduled);
        }
        Assert.True(TodoQuery.MatchesNode(row, new(Quick: TodoQuickFilter.Today), Day));
        row.DueAt = Day.AddHours(14);
        var same = TimelineDay.Build([vm], Day, Day);
        Assert.Single(same.Scheduled);
        Assert.Equal(1, same.Week.First(d => d.Selected).Count);
        row.DueAt = null;
        Assert.False(TodoQuery.MatchesNode(row, new(Quick: TodoQuickFilter.Unscheduled), Day));
        Assert.Same(vm, DailyFocus.From([vm], Day).Next);
    }

    [Fact]
    public void DragMovesPlanOnlyAndUndoRestoresPreviousBlock()
    {
        using var sb = new SandboxScope();
        var task = Block(10, 25);
        task.DueAt = Day.AddDays(2); task.Remind = true; task.RemindAdvanceMinutes = 15;
        TodoStorage.Save([task, Block(9, 60)]);
        TestWindow.With((w, all) =>
        {
            w.Call("SetTodoPresentation", false, true, false);
            Assert.Null(w.SetTimePlan(all[0], Day.AddHours(9.5), 45).Undo);
            Assert.True(w.MovePlannedTask(all[0], Day.AddHours(13)));
            var saved = TodoStorage.Load()[0];
            Assert.Equal(Day.AddHours(13), saved.PlanAt);
            Assert.Equal(task.DueAt, saved.DueAt);
            Assert.True(saved.Remind);
            Assert.Equal(15, saved.RemindAdvanceMinutes);
            w.Call("UndoTimeMove_Click", w, new System.Windows.RoutedEventArgs());
            Assert.Equal(Day.AddHours(10), all[0].Item.PlanAt);
            Assert.NotNull(w.SetTimePlan(all[0], null, 35).Undo);
            Assert.Null(all[0].Item.PlanAt);
            Assert.Equal(35, all[0].Item.EstimatedMinutes);
        });
    }

    [Fact]
    public void TimeDialogBlocksConflictAndShowsAlternative()
    {
        using var sb = new SandboxScope();
        TestWindow.With((_, __) =>
        {
            var task = Block(10, 45);
            var other = Block(10, 60);
            var w = new TimePlanWindow(new TodoViewModel(task), new TimePlanner([other], task.Id)) { Opacity = 0, ShowActivated = false };
            try
            {
                w.Show(); WpfStaHost.Pump();
                Assert.False(w.ApplyPlan.IsEnabled);
                w.Call("Suggest_Click", w, new System.Windows.RoutedEventArgs());
                Assert.True(w.ApplyPlan.IsEnabled);
                w.Duration.Text = "481"; Assert.False(w.ApplyPlan.IsEnabled);
            }
            finally { w.Close(); }
        });
    }
}

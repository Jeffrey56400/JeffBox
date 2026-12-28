using System.IO;
using System.Windows;
using System.Windows.Controls;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;
using static JeffBox.Tests.ActionRegressionTests;

namespace JeffBox.Tests;

public class ScheduleMoveTests
{
    static TodoItem Plan(DateTime at) => new() { Text = "Review", PlannedStart = at, EstimatedMinutes = 75 };
    static readonly DateTime Start = new(2027, 1, 31, 23, 30, 0);

    [Fact]
    public void OvernightUsesHalfOpenIntervalsAcrossWeeksMonthsAndYearEnds()
    {
        foreach (var date in new[] { Start, new DateTime(2026, 12, 31, 23, 30, 0), new DateTime(2028, 2, 29, 23, 30, 0) })
        {
            var day = date.Date.AddDays(1);
            var item = Plan(date);
            var task = new TodoViewModel(item);
            Assert.True(TodoQuery.MatchesNode(item, new(Quick: TodoQuickFilter.Tomorrow), date));
            Assert.True(TodoQuery.MatchesNode(item, new(Quick: TodoQuickFilter.Upcoming), date));
            Assert.True(TodoQuery.MatchesNode(item, new(Quick: TodoQuickFilter.Today), day));
            Assert.True(TaskSchedule.From(item).On(day));
            Assert.Equal(45, TaskSchedule.From(item).MinutesOn(day));
            Assert.Equal(30, TaskSchedule.From(item).MinutesOn(date));
            Assert.Contains("00:00–00:45", TaskSchedule.From(item).Range(day));
            Assert.Single(TimelineDay.Build([task], day, day).Scheduled);
            task.DueAt = day.AddHours(1);
            task.IsDone = true;
            var occupied = TimelineDay.Build([task], day, day);
            Assert.Single(occupied.Scheduled);
            var cell = occupied.Week.Single(w => w.Selected);
            Assert.Equal(1, cell.Count);
            Assert.Equal(1, cell.Done);
            task.DueAt = null;
            item.EstimatedMinutes = 30;
            Assert.Empty(TimelineDay.Build([task], day, day).Scheduled);
            Assert.Null(TaskSchedule.From(item).CarryDay);
            Assert.False(TodoQuery.MatchesNode(item, new(Quick: TodoQuickFilter.Tomorrow), date));
        }
    }

    [Fact]
    public void CalendarCountsTasksOnceAndRespectsDeadlinesOnly()
    {
        using var sb = new SandboxScope();
        var day = Start.Date.AddDays(1);
        var a = Plan(Start);
        var b = Plan(day.AddHours(3)); b.DueAt = day.AddHours(7);
        TodoStorage.Save([a, b, new TodoItem { Text = "Due", DueAt = day.AddHours(1) }]);
        TestWindow.With((w, tasks) =>
        {
            w.Call("SetTodoPresentation", true, false, false);
            w.Call("ShowTimelineDay", day);
            w.Call("SetTodoPresentation", false, true, false);
            w.Call("ShowTimelineDay", day);
            w.Call("SetTodoPresentation", true, false, false);
            w.SetCalendarOptions(false, true);
            List<TodoViewModel> On(DateTime d) => (List<TodoViewModel>)w.Call("TasksOn", d)!;
            Assert.Equal(new[] { "Review", "Due", "Review" }, On(day).Select(x => x.Text));
            Assert.Single(On(Start.Date));
            w.SetCalendarOptions(true, false);
            Assert.Equal(2, On(day).Count);
            Assert.Empty(On(Start.Date));
            Assert.True(AppSettings.Load().CalendarDueOnly);
        });
    }

    [Fact]
    public void PairedShiftIsOneDurableEditWithStaleAndConflictProtection()
    {
        using var sb = new SandboxScope();
        var a = Plan(Start);
        a.DueAt = Start.AddDays(1);
        a.Remind = true; a.RemindAdvanceMinutes = 15; a.SnoozedUntil = Start.AddHours(3);
        var b = Plan(Start.AddDays(3)); b.Text = "Booked";
        TodoStorage.Save([a, b]);
        TestWindow.With((w, tasks) =>
        {
            var row = w.SearchSnapshot(new()).Query("t:Review").First();
            Assert.Contains("23:30", row.Preview);
            Assert.Contains(Environment.NewLine, row.Preview);
            Assert.Null(w.MoveSearchTask(row, Start, MovePart.Both).Undo);
            Assert.Null(w.MoveSearchTask(row, Start.AddDays(3), MovePart.Both).Undo);
            Assert.Null(w.MoveSearchTask(row, Start.AddDays(2), MovePart.Plan).Undo);
            using (File.Open(sb.PathInData("todos.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.Null(w.MoveSearchTask(row, Start.AddDays(2), MovePart.Both).Undo);
            Assert.True(TodoStorage.TryFlush().Success);
            Assert.Equal(a.PlanAt, TodoStorage.Load()[0].PlanAt);
            var change = w.MoveSearchTask(row, Start.AddDays(2), MovePart.Both);
            var stored = TodoStorage.Load()[0];
            Assert.Equal(Start.AddDays(2), stored.PlanAt);
            Assert.Equal(a.DueAt!.Value.AddDays(2), stored.DueAt);
            Assert.Equal(15, stored.RemindAdvanceMinutes);
            Assert.True(stored.Remind);
            Assert.Null(w.MoveSearchTask(row, Start, MovePart.Both).Undo);
            Assert.True(change.Undo!());
            stored = TodoStorage.Load()[0];
            Assert.Equal(a.PlanAt, stored.PlanAt);
            Assert.Equal(a.DueAt, stored.DueAt);
            Assert.Equal(a.SnoozedUntil, stored.SnoozedUntil);
            var next = w.MoveSearchTask(row, Start.AddDays(2), MovePart.Both);
            tasks[0].Text = "Manual revision";
            Assert.False(next.Undo!());
        });
    }

    [Fact]
    public void ActualPaletteTomorrowOnPlanNeverCreatesDeadline()
    {
        using var sb = new SandboxScope();
        var start = DateTime.Today.AddHours(15);
        TodoStorage.Save([Plan(start)]);
        TestWindow.With((host, tasks) =>
        {
            host.Show();
            var index = new MdFolderIndex();
            var window = new PaletteWindow(host.SearchSnapshot(index), index, host) { ShowActivated = false, Opacity = 0 };
            try
            {
                window.Show();
                window.Query.Text = "t:Review";
                void Wait() => Until(() => !window.Field<bool>("_updating") && window.TomorrowQuick.IsVisible);
                Wait();
                window.TomorrowQuick.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Wait();
                var saved = TodoStorage.Load()[0];
                Assert.Null(saved.DueAt);
                Assert.Equal(start.AddDays(1), saved.PlanAt);
                Assert.Equal(75, saved.EstimatedMinutes);
                window.UndoAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Wait();
                Assert.Equal(start, TodoStorage.Load()[0].PlanAt);
            }
            finally { window.Close(); }
        });
    }
}

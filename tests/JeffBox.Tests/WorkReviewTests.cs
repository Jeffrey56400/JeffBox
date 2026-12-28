using System.IO;
using System.Windows;
using System.Windows.Controls;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class WorkReviewTests
{
    static readonly DateTime Monday = new(2027, 2, 1);
    static readonly DateTimeOffset Noon = new(2027, 2, 1, 12, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void SuggestionsRespectSplitShiftsBufferAndManualOverrides()
    {
        var other = new TodoItem { PlannedStart = Monday.AddHours(10), EstimatedMinutes = 60 };
        var hours = WorkHours.Weekdays;
        var planner = new TimePlanner([other], Guid.Empty, hours);
        Assert.Equal(Monday.AddHours(9), planner.Suggest(Monday.AddDays(-2), 55)?.Start);
        Assert.Equal(Monday.AddHours(13), planner.Suggest(Monday.AddHours(9), 56)?.Start);
        Assert.Equal(Monday.AddHours(11).AddMinutes(5), planner.Suggest(Monday.AddHours(10), 30)?.Start);
        Assert.Equal(Monday.AddHours(13), planner.Suggest(Monday.AddHours(12), 30)?.Start);
        Assert.Equal(Monday.AddDays(7).AddHours(9), planner.Suggest(Monday.AddDays(4).AddHours(17.5), 60)?.Start);
        Assert.Null(planner.Suggest(Monday, 301));
        Assert.Null(planner.Conflict(new(Monday.AddHours(12), 25)));
        Assert.Null(planner.Suggest(DateTime.MaxValue, 5));
        Assert.False((hours with { Pause = hours.Open }).Valid);
        Assert.False((hours with { Days = 0 }).Valid);
        Assert.False((hours with { Buffer = 121 }).Valid);
    }

    [Fact]
    public void SplitAcrossWeeksAndClearOnlyTheReviewedSnapshot()
    {
        using var sandbox = new SandboxScope();
        var id = Guid.NewGuid();
        var midnight = Noon.AddHours(-12);
        FocusHistory.Append(new(midnight.AddMinutes(-15), midnight.AddMinutes(25), id, "work"));
        var prev = FocusHistory.Get(Monday.AddDays(-1));
        var now = FocusHistory.Get(Monday);
        Assert.Equal(TimeSpan.FromMinutes(15), prev.Single().End - prev.Single().Start);
        Assert.Equal(TimeSpan.FromMinutes(25), now.Single().End - now.Single().Start);
        var rows = FocusHistory.Summarize(Monday,
            [new TodoItem { Id = id, PlannedStart = Monday.AddMinutes(-10), EstimatedMinutes = 45 }], now,
            [new LaunchWorkspace { Id = "work", Name = "Notes" }], [], null);
        Assert.Equal("Notes", rows[1].Name);
        Assert.Equal(TimeSpan.FromMinutes(35), rows[0].Plan);
        Assert.Equal(TimeSpan.FromMinutes(25), rows[0].Actual);
        FocusHistory.Append(new(Noon, Noon.AddMinutes(20), id, "work"));
        Assert.Throws<IOException>(() => FocusHistory.Clear(Monday, now));
        FocusHistory.Clear(Monday, FocusHistory.Get(Monday));
        Assert.Empty(FocusHistory.Get(Monday));
        Assert.Single(FocusHistory.Get(Monday.AddDays(-1)));
    }

    [Fact]
    public void PreferencesAndTimerOnlyLogActiveOptedInSegments()
    {
        using var sandbox = new SandboxScope();
        TestWindow.With((host, tasks) =>
        {
            var settings = host.Field<AppSettings>("_settings");
            Assert.False(settings.FocusLogEnabled);
            host.ToggleFocusTimer();
            host.StopFocusTimer();
            Assert.False(Directory.Exists(sandbox.PathInData("journal")));
            Assert.True(host.SaveHours(WorkHours.Weekdays, true));
            Assert.Equal(WorkHours.Weekdays, AppSettings.Load().PlanningHours);
            host.ToggleFocusTimer();
            host.ToggleFocusTimer();
            Assert.Single(FocusHistory.Get(DateTime.Today));
            host.ToggleFocusTimer();
            host.StopFocusTimer();
            Assert.Equal(2, FocusHistory.Get(DateTime.Today).Count);
            Assert.True(host.SaveHours(new(), false));
            var window = new WorkReviewWindow(host, settings) { ShowActivated = false, Opacity = 0 };
            try
            {
                window.Show();
                Assert.NotEmpty(window.Totals.Items);
                window.Weekdays.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(WorkHours.Weekdays, window.ReadHours());
                window.Resume.Text = "09:00";
                Assert.Null(window.ReadHours());
                window.Clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.NotEmpty(FocusHistory.Get(DateTime.Today));
                window.Clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Empty(FocusHistory.Get(DateTime.Today));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void ProjectMatchingUsesTheActiveMatchingProjectThenPinned()
    {
        var task = new TodoItem { Text = "#build" };
        var rule = new SmartList { Query = "#build" };
        var a = new LaunchWorkspace { SmartListId = rule.Id };
        var b = new LaunchWorkspace { SmartListId = rule.Id, Pinned = true };
        Assert.Equal(b.Id, FocusHistory.WorkspaceFor(task, [a, b], [rule], null));
        Assert.Equal(a.Id, FocusHistory.WorkspaceFor(task, [a, b], [rule], a.Id));
        task.Text = "personal";
        Assert.Empty(FocusHistory.WorkspaceFor(task, [a, b], [rule], a.Id));
    }
}

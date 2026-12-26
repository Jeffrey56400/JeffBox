using TodoApp;
using TodoApp.Models;
using TodoApp.Services;

namespace JeffBox.Tests;

public class LayoutModelTests
{
    static LaunchItem Shortcut(string id, int count, bool pin = false, string? path = null) =>
        new() { Id = id, Name = id, LaunchCount = count, DockPinned = pin, Path = path ?? $"https://example.org/{id}" };

    [Fact]
    public void Focus_PrioritizesPinsThenUsage_AndDoesNotChangeTheLibrary()
    {
        var a = new LaunchCategory { Items = [Shortcut("popular", 25), Shortcut("b", 1), Shortcut("c", 2)] };
        var b = new LaunchCategory { Items = [Shortcut("pin", 0, true), Shortcut("d", 15),
            Shortcut("e", 10), Shortcut("z", 3), Shortcut("also", 4, true, "https://example.org/popular")] };
        var data = new LauncherData { Categories = [a, b] };
        var picks = LaunchCatalog.Focus(data);
        Assert.Equal(["also", "pin", "d", "e", "z", "c"], picks.Select(x => x.Item.Id));
        Assert.Same(b, picks[0].Category);
        Assert.Equal(["popular", "b", "c"], a.Items.Select(i => i.Id));
        Assert.Equal(5, b.Items.Count);
        Assert.Empty(LaunchCatalog.Focus(new LauncherData()));
        a.Items[0].Arguments = "--other-profile";
        Assert.Contains(LaunchCatalog.Focus(data), p => p.Item.Id == "popular");
    }

    [Fact]
    public void Recents_KeepOnlyKnownReferencesAndNeverCopyPathsOrArguments()
    {
        using var sb = new SandboxScope();
        var s = new AppSettings { LauncherLayout = "focus", RecentLaunchesEnabled = true };
        string file = sb.PathInData("private-work.md");
        s.RecentFiles.Add(file);
        var app = Shortcut("ref", 1);
        app.Arguments = "--private";
        var data = new LauncherData
        {
            Categories = [new LaunchCategory { Items = [app] }],
            Workspaces = [new LaunchWorkspace { Id = "workspace", Name = "Work" }]
        };
        LaunchHistory.Record(s, LaunchHistory.App, "ref");
        LaunchHistory.Record(s, LaunchHistory.Plan, "workspace");
        LaunchHistory.RecordNote(s, file);
        LaunchHistory.Record(s, LaunchHistory.App, "ref");
        Assert.Equal(3, s.LaunchVisits.Count);
        Assert.DoesNotContain(s.LaunchVisits, r => r.Key.Contains("private"));
        s.Save();
        var loaded = AppSettings.Load();
        Assert.Equal("focus", loaded.LauncherLayout);
        var rows = LaunchHistory.Resolve(loaded, data);
        Assert.Equal(["app", "note", "workspace"], rows.Select(x => x.Kind));
        Assert.Equal(file, rows[1].Key);
        data.Categories[0].Items.Clear();
        data.Workspaces.Clear();
        Assert.Single(LaunchHistory.Resolve(loaded, data));
        loaded.RecentFiles.Clear();
        Assert.Empty(LaunchHistory.Resolve(loaded, data));
        loaded.RecentLaunchesEnabled = false;
        loaded.LaunchVisits.Clear();
        LaunchHistory.Record(loaded, LaunchHistory.App, "hidden");
        Assert.Empty(loaded.LaunchVisits);
        Assert.Empty(LaunchHistory.Resolve(loaded, data));
    }

    [Fact]
    public void Settings_RejectStaleOrBadChoicesAndBoundHistory()
    {
        using var sb = new SandboxScope();
        var settings = new AppSettings { LauncherLayout = " SIDEBAR ", TodoTimelineView = true, RecentLaunchesEnabled = true };
        for (int i = 0; i < 100; i++) LaunchHistory.Record(settings, LaunchHistory.App, i.ToString());
        Assert.Equal(LaunchHistory.Capacity, settings.LaunchVisits.Count);
        settings.LaunchVisits.InsertRange(0, [null!, new LaunchVisit("invalid", "x", DateTime.UtcNow),
            new LaunchVisit("app", "", DateTime.UtcNow)]);
        settings.Normalize();
        Assert.Equal("sidebar", settings.LauncherLayout);
        Assert.Equal("99", settings.LaunchVisits[0].Key);
        settings.LauncherLayout = "missing";
        settings.TodoCalendarView = true;
        settings.Normalize();
        Assert.Equal("tabs", settings.LauncherLayout);
        Assert.False(settings.TodoTimelineView);
        Assert.True(settings.TodoCalendarView);
        Assert.Equal("tabs", new AppSettings().LauncherLayout);
    }

    [Fact]
    public void Timeline_PlacesSubtasksOnce_AndSeparatesUnscheduledAndOverdue()
    {
        var day = new DateTime(2027, 1, 1);
        TodoViewModel Row(string text, DateTime? when, int priority = 0) =>
            new(new TodoItem { Text = text, DueAt = when, Priority = priority });
        var root = Row("root", null);
        var child = root.AddChild(new TodoItem { Text = "sub", DueAt = day.AddHours(10), Priority = 2 });
        var complete = Row("finished", day.AddHours(9));
        complete.Item.IsDone = true;
        complete.Item.CompletedAt = day.AddHours(8);
        var old = Row("old done", null);
        old.Item.IsDone = true;
        old.Item.CompletedAt = day.AddDays(-2);
        var tasks = new[] { root, Row("later", day.AddHours(10)), complete,
            Row("overdue", day.AddDays(-2)), Row("other", day.AddDays(1)), old };
        var model = TimelineDay.Build(tasks, day, day);
        Assert.Equal(["finished", "sub", "later"], model.Scheduled.Select(t => t.Text));
        Assert.Same(child, model.Scheduled[1]);
        Assert.Equal("overdue", Assert.Single(model.Overdue).Text);
        Assert.Same(root, Assert.Single(model.Unscheduled));
        Assert.Equal(day.AddDays(-4), model.Week[0].Date);
        Assert.Equal(7, model.Week.Count);
        Assert.Equal(3, model.Week[4].Count);
        Assert.Equal(1, model.Week[4].Done);
        var next = TimelineDay.Build(tasks, day.AddDays(1), day);
        Assert.Empty(next.Overdue);
        Assert.Equal("other", Assert.Single(next.Scheduled).Text);
        Assert.Single(next.Unscheduled);
    }

    [Theory]
    [InlineData("14:35 Project review !p3", "Project review", 14, 35, 3)]
    [InlineData("09：05 预约", "预约", 9, 5, 0)]
    public void Timeline_ClockPrefixUsesTheSelectedDay(string input, string title, int hour, int minute, int priority)
    {
        var now = new DateTime(2026, 12, 30, 16, 0, 0);
        var picked = new DateTime(2027, 1, 3);
        var result = TimelineDay.Parse(input, now, picked);
        Assert.Equal(title, result.Title);
        Assert.Equal(picked.AddHours(hour).AddMinutes(minute), result.DueAt);
        Assert.Equal(priority, result.Priority ?? 0);
        Assert.False(result.ReminderEnabled);
        Assert.Null(TimelineDay.Parse("Nothing scheduled", now, picked).DueAt);
        Assert.Null(TimelineDay.Parse("11:33", now, picked).DueAt);
        Assert.Equal(now.Date.AddDays(1).AddHours(11), TimelineDay.Parse("tomorrow 11:00 Call", now, picked).DueAt);
    }
}

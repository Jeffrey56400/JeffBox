using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;
using static JeffBox.Tests.ActionRegressionTests;

namespace JeffBox.Tests;

public class ProjectsIntegrationTests
{
    [Fact]
    public void LockedTaskFileLeavesNoImportedRowsOrChangesToPlannedTime()
    {
        using var sb = new SandboxScope();
        var date = DateTime.Today.AddHours(13);
        TodoStorage.Save([new() { Text = "already here", PlannedStart = date, EstimatedMinutes = 20 }]);
        TestWindow.With((w, tasks) =>
        {
            var original = Assert.Single(tasks);
            var rows = NoteChecklist.Extract("notes.md", "- [ ] one\n- [ ] two", 0, 2, [], DateTime.Now);
            using (File.Open(sb.PathInData("todos.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.Null(w.ImportChecklist(rows, false, out var id).Undo);
                Assert.Null(id);
                Assert.Same(original, Assert.Single(tasks));
                Assert.Null(w.SetTimePlan(original, date.AddHours(1), 45).Undo);
                Assert.Equal(date, original.Item.PlanAt);
            }
            Assert.True(TodoStorage.TryFlush().Success);
            var disk = Assert.Single(TodoStorage.Load());
            Assert.Equal(original.Id, disk.Id);
            Assert.Equal(date, disk.PlanAt);
            Assert.Equal(20, disk.EstimatedMinutes);
        });
    }

    [Fact]
    public void LockedLauncherFilePreventsBulkAndProjectMutation()
    {
        using var sb = new SandboxScope();
        LauncherStorage.Save(new()
        {
            Categories = [new() { Name = "old", Items = [new() { Name = "app", Aliases = "code", Path = "https://example.org" }] }],
            Workspaces = [new() { Name = "prior", Pinned = true, SmartListId = "original" }]
        });
        TestWindow.With((host, _) =>
        {
            var view = (LaunchToolView)host.Call("EnsureLaunchView")!;
            var replacement = LauncherStorage.CloneData(view.Data);
            replacement.Categories[0].Items.Clear();
            using (File.Open(sb.PathInData("tools.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.False(view.ApplyOrganization(replacement));
                Assert.False(view.TrySaveWorkspaces([new() { Name = "updated", Pinned = true }]));
                Assert.Equal("prior", Assert.Single(view.Data.Workspaces).Name);
                Assert.Single(view.Data.Categories[0].Items);
            }
            Assert.True(LauncherStorage.TryFlush().Success);
            var disk = LauncherStorage.Load();
            Assert.Equal("code", Assert.Single(disk.Categories[0].Items).Aliases);
            Assert.Equal("original", Assert.Single(disk.Workspaces).SmartListId);
        });
    }

    [Fact]
    public void ProjectResumesEditorLineButFallsBackToHeadingAfterExternalRevision()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("memo.md");
        File.WriteAllText(path, "# Agenda\n## Item\nNotes\nContinue here\nDone");
        var plan = new LaunchWorkspace { Name = "work", Pinned = true, Note = NoteLink.Create(path, 1, "## Item") };
        LauncherStorage.Save(new() { Categories = [new()], Workspaces = [plan] });
        new AppSettings { Language = "zh", FirstRunGuideShown = true }.Save();
        TestWindow.With((host, _) =>
        {
            host.Show(); host.SwitchLaunchCommand.Execute(null); WpfStaHost.Pump();
            var open = host.OpenProjectAsync(plan, "note");
            Until(() => open.IsCompleted);
            open.GetAwaiter().GetResult();
            var md = host.Field<MdToolView>("_mdView");
            var editor = md.Field<TextBox>("Editor");
            WpfStaHost.Pump();
            editor.CaretIndex = MdToolView.OffsetForLine(editor.Text, 3);
            host.SwitchLaunchCommand.Execute(null); WpfStaHost.Pump();
            var bookmark = Assert.Single(AppSettings.Current.ProjectPlaces);
            Assert.True(bookmark.InNote);
            Assert.Equal(3, bookmark.Line);
            Assert.NotNull(bookmark.Revision);
            open = host.OpenProjectAsync(plan, "resume"); Until(() => open.IsCompleted);
            WpfStaHost.Pump();
            Assert.Equal(MdToolView.OffsetForLine(editor.Text, 3), editor.CaretIndex);
            var reset = md.OpenAtAsync(path, 3, plan.Note, "different-file-version");
            Until(() => reset.IsCompleted);
            WpfStaHost.Pump();
            Assert.Equal(MdToolView.OffsetForLine(editor.Text, 1), editor.CaretIndex);
            AppSettings.Current.ProjectPlaces.Clear();
            host.SwitchLaunchCommand.Execute(null);
            Assert.Empty(AppSettings.Current.ProjectPlaces);
        });
    }

    [Fact]
    public void LastMatchingTaskHasVisibleUndoAndCannotAffectAnotherItem()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new() { Text = "General" }, new() { Text = "Target" }]);
        TestWindow.With((host, all) =>
        {
            host.Width = 480; host.Height = 540; host.Show();
            host.UseSmartList(new(TodoStatusFilter.Active, Search: "Target"));
            host.CompleteFocus(); WpfStaHost.Pump();
            var button = host.Field<Button>("EmptyUndoFocus");
            Assert.True(button.IsVisible);
            Assert.False(host.Field<Button>("FocusDoneBtn").IsVisible);
            Assert.False(all[0].IsDone);
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            WpfStaHost.Pump();
            Assert.All(all, t => Assert.False(t.IsDone));
            Assert.Equal("Target", host.Field<TextBlock>("FocusTaskTitle").Text);
        });
    }

    [Fact]
    public void ScopedClearKeepsHiddenGroupsAfterConfirmationAndUndo()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new() { Text = "visible", IsDone = true }, new() { Text = "unrelated", IsDone = true }]);
        TestWindow.With((host, all) =>
        {
            host.Show(); WpfStaHost.Pump();
            host.UseSmartList(new(Search: "visible"));
            var target = all[0]; var unrelated = all[1];
            host.Call("ClearDoneBtn_Click", host, new RoutedEventArgs());
            Until(() => ThemeDialog.IsOpen);
            Assert.Equal(2, all.Count);
            var overlay = Assert.IsType<Grid>(((Grid)host.Content).Children.Cast<UIElement>().Last());
            var button = FindButton(overlay, Loc.Get("ClearDone"));
            Assert.NotNull(button);
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Until(() => all.Count == 1);
            Assert.Same(unrelated, Assert.Single(all));
            host.UndoPendingDelete();
            Assert.Contains(target, all);
        });
        static Button? FindButton(DependencyObject root, string label)
        {
            if (root is Button b && Equals(b.Content, label)) return b;
            foreach (var o in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                if (FindButton(o, label) is { } child) return child;
            return null;
        }
    }

    [Fact]
    public void GroupStatsCountMixedParentsOnce()
    {
        var data = new[] { new TodoItem { Text = "context", Children = [new() { Text = "red green" }, new() { Text = "green red", IsDone = true }] } };
        var counts = TodoQuery.CountStats(data, TodoQuickFilter.None, "red green", DateTime.Now);
        Assert.Equal(new TodoStatusCounts(1, 1, 1, 1, 0), counts);
        Assert.Empty(TodoQuery.Apply(data, new(Search: "red green missing"), DateTime.Now));
    }

    [Fact]
    public void SameLineInDifferentSectionsKeepsIndependentLinksAfterAnInsertion()
    {
        const string original = "# Sales\n- [ ] Confirm\n# Tech\n- [ ] Confirm";
        var list = NoteChecklist.Extract("meet.md", original, 0, 10, [], DateTime.Now);
        var moved = NoteChecklist.Extract("meet.md", "first\n\n" + original, 0, 10, [list[0].Source], DateTime.Now);
        Assert.True(moved[0].Linked);
        Assert.False(moved[1].Linked);
        Assert.False(moved[1].Selected);
        Assert.Equal(5, list[1].Source.Locate("first\n\n" + original));
    }

    [Fact]
    public void ListAndToolActionsStayDisabledForAmbiguousAliasUntilUserChooses()
    {
        using var sb = new SandboxScope();
        var data = new LauncherData
        {
            Categories = [new(){Items=[
            new(){Name="Browser",Path="https://sample.invalid",Aliases="site"},
            new(){Name="Web",Path="https://example.org",Aliases="site"}]}]
        };
        LauncherStorage.Save(data);
        TestWindow.With((host, _) =>
        {
            var idx = new MdFolderIndex();
            var window = new PaletteWindow(host.SearchSnapshot(idx), idx, host) { Opacity = 0, ShowActivated = false };
            try
            {
                window.Show();
                window.Query.Text = "a:site";
                Until(() => window.Results.Items.Count == 2 && !window.Field<bool>("_updating"));
                Assert.Equal(-1, window.Results.SelectedIndex);
                window.Call("Accept");
                Assert.Null(window.Selection);
                window.Results.SelectedIndex = 1; WpfStaHost.Pump();
                Assert.True(window.Field<bool>("_explicitChoice"));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void PlanIncludesNeighboringDaysAndFreesCompletedReservations()
    {
        var today = DateTime.Today;
        var night = new TodoItem { PlannedStart = today.AddHours(23.5), EstimatedMinutes = 75 };
        var crossing = new TimeBlock(today.AddDays(1), 25);
        Assert.Same(night, new TimePlanner([night], Guid.Empty).Conflict(crossing));
        night.IsDone = true;
        Assert.Null(new TimePlanner([night], Guid.Empty).Conflict(crossing));
        var next = TodoQuery.CreateNextOccurrence(new TodoItem { EstimatedMinutes = 45, PlannedStart = today, Recurrence = TodoRecurrence.Daily, DueAt = today }, today);
        Assert.Equal(45, next.EstimatedMinutes);
        Assert.Null(next.PlanAt);
    }

    [Fact]
    public void RestoredCopiesKeepNewFieldsWithoutStealingThePinnedProject()
    {
        using var sb = new SandboxScope();
        var at = DateTime.Today.AddHours(17);
        TodoStorage.Save([new() { Text = "draft", PlannedStart = at, EstimatedMinutes = 35 }]);
        var note = new NoteLink(Path.Combine(sb.DataDir, "memo.md"), 4, "## Item");
        LauncherStorage.Save(new()
        {
            Categories = [new() { Name = "Tools", Items = [new() { Id = "app", Name = "Tools", Path = "https://example.com", Aliases = "abc" }] }],
            Workspaces = [new() { Name = "Basic", SmartListId = "rule", Note = note, Pinned = true, Steps = [new("app", 4)] }]
        });
        string zip = Path.Combine(sb.TempDir, "full.zip");
        DataBackup.Export(zip);
        using var archive = new DataBackup.Selection(zip);
        var group = archive.CopyCategory(archive.Items.Single(c => c.Kind == BackupPart.Category), new());
        var copied = Assert.Single(group.Group.Items);
        Assert.Equal("abc", copied.Aliases);
        var project = Assert.Single(group.Plans);
        Assert.False(project.Pinned);
        Assert.Equal(copied.Id, Assert.Single(project.Steps).ItemId);
        Assert.Equal(note, project.Note);
        Assert.Equal("rule", project.SmartListId);
        var todo = archive.CopyTask(archive.Items.Single(c => c.Title == "draft"));
        Assert.Equal(at, todo.PlanAt);
        Assert.Equal(35, todo.EstimatedMinutes);
    }
}

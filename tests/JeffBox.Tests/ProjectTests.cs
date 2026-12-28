using System.IO;
using System.Windows;
using System.Windows.Controls;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class ProjectTests
{
    [Fact]
    public void PinnedLinksPersistAndOnlyOneProjectStaysPinned()
    {
        using var sb = new SandboxScope();
        var link = NoteLink.Create(Path.Combine(sb.DataDir, "test.md"), 3, "## Section");
        var plan = new LaunchWorkspace { Name = "alpha", Pinned = true, SmartListId = "stable", Note = link };
        var data = new LauncherData { Categories = [new()], Workspaces = [plan, new() { Name = "beta", Pinned = true }] };
        LauncherStorage.ScheduleSave(data);
        Assert.True(LauncherStorage.TryFlush().Success);
        var copy = LauncherStorage.Load();
        var pinned = Assert.Single(copy.Workspaces, p => p.Pinned);
        Assert.Equal(link, pinned.Note);
        Assert.Equal(plan.SmartListId, pinned.SmartListId);
        Assert.NotSame(plan, pinned);
        var other = pinned.Copy(); other.Pinned = false;
        Assert.True(pinned.Pinned);
        Assert.Equal(pinned.Note, other.Note);
    }

    [Fact]
    public void PlacesDoNotFollowAReboundDocumentOrDisabledHistory()
    {
        using var sb = new SandboxScope();
        var settings = new AppSettings { RecentLaunchesEnabled = true };
        var project = new LaunchWorkspace { Name = "project", Note = NoteLink.Create("private.md", 3, "First section") };
        ProjectPlace.Remember(settings, project, true, 9, null);
        settings.Save();
        var restored = AppSettings.Load();
        var place = ProjectPlace.Find(restored, project)!;
        Assert.Equal(9, place.Line);
        Assert.DoesNotContain("private", place.DocumentKey);
        project.Note = NoteLink.Create("other.md", 3, "Second section");
        Assert.Null(ProjectPlace.Find(restored, project));
        settings.RecentLaunchesEnabled = false;
        LaunchHistory.Normalize(settings);
        Assert.Empty(settings.ProjectPlaces);
        ProjectPlace.Remember(settings, project, true, 5, null);
        Assert.Empty(settings.ProjectPlaces);
    }

    [Fact]
    public void SectionChoicesIgnoreFencedSamplesAndRelocateHeading()
    {
        const string source = "# First\n~~~\n## Example\n~~~\n## Target\npart";
        var entries = ProjectLinksWindow.Sections("test.md", source).ToList();
        Assert.Equal(2, entries.Count);
        Assert.Equal(4, entries[1].Line);
        Assert.Equal(5, entries[1].Locate("extra\n" + source));
    }

    [Fact]
    public void RibbonOpensCurrentListByIdAndCollapsesOnNarrowScreens()
    {
        using var sb = new SandboxScope();
        var rule = new SmartList { Name = "Renamed", Id = "smart", Query = "report" };
        new AppSettings { FirstRunGuideShown = true, Language = "en", SmartLists = [rule] }.Save();
        var project = new LaunchWorkspace { Name = "release", SmartListId = rule.Id, Pinned = true };
        LauncherStorage.Save(new() { Categories = [new()], Workspaces = [project] });
        TodoStorage.Save([new() { Text = "report editor" }, new() { Text = "something else" }]);
        TestWindow.With((w, tasks) =>
        {
            w.Width = 1044; w.Height = 690; w.Show(); w.SwitchLaunchCommand.Execute(null); WpfStaHost.Pump();
            var view = w.Field<LaunchToolView>("_launchView");
            var card = view.Field<Grid>("ProjectRibbon");
            Assert.True(card.IsVisible);
            Assert.Equal(88, card.ActualHeight, 1);
            Assert.Equal("Renamed", view.Field<Button>("ProjectTasks").ToolTip);
            w.Width = 480; w.Height = 540; WpfStaHost.Pump();
            Assert.Equal(45, card.ActualHeight, 1);
            var open = w.OpenProjectAsync(project, "resume");
            Assert.True(open.IsCompletedSuccessfully);
            WpfStaHost.Pump();
            var list = w.Field<ListBox>("ListItems");
            Assert.Same(tasks[0], Assert.Single(list.Items.OfType<TodoViewModel>()));
            Assert.False(Assert.Single(AppSettings.Current.ProjectPlaces).InNote);
            w.SwitchLaunchCommand.Execute(null); WpfStaHost.Pump();
            var window = new ProjectLinksWindow(project.Copy(), null) { Opacity = 0, ShowActivated = false };
            window.Show(); WpfStaHost.Pump();
            Assert.True(window.Pinned.IsChecked);
            window.Close();
        });
    }
}

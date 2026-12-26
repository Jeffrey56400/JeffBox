using System.IO;
using System.Windows;
using System.Windows.Controls;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class ActionRegressionTests
{
    internal static void Until(Func<bool> predicate)
    {
        long end = Environment.TickCount64 + 8000;
        do
        {
            WpfStaHost.Pump();
            if (predicate()) return;
            Thread.Sleep(5);
        } while (Environment.TickCount64 < end);
        Assert.True(predicate());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PaletteLateHitsRespectOnlyExplicitSelection(bool manuallySelected)
    {
        using var sb = new SandboxScope();
        string notes = Directory.CreateDirectory(sb.PathInData("notes")).FullName;
        File.WriteAllText(Path.Combine(notes, "Review.md"), "summary");
        new AppSettings { FirstRunGuideShown = true, MdSearchFolder = notes }.Save();
        using var gate = new ManualResetEventSlim();
        TestWindow.With((host, _) =>
        {
            host.Show();
            var index = new MdFolderIndex();
            MdFolderIndex.EnumerateFilesOverride = dir =>
            {
                gate.Wait(7000);
                return Directory.EnumerateFiles(dir);
            };
            var win = new PaletteWindow(new QuickSearch([], new(), [], index), index)
                { Owner = host, ShowActivated = false, Opacity = 0 };
            try
            {
                win.Show();
                var list = (ListBox)win.FindName("Results");
                ((TextBox)win.FindName("Query")).Text = "Review";
                Until(() => list.SelectedItem is SearchResult { Kind: SearchKind.CreateTask });
                if (manuallySelected) list.SelectedIndex = 1;
                gate.Set();
                Until(() => list.Items.OfType<SearchResult>().Any(x => x.Kind == SearchKind.Note));
                Assert.Equal(manuallySelected ? SearchKind.CreateNote : SearchKind.Note, ((SearchResult)list.SelectedItem).Kind);
            }
            finally { gate.Set(); win.Close(); MdFolderIndex.EnumerateFilesOverride = null; }
        });
    }

    [Theory]
    [InlineData("tabs", true)]
    [InlineData("sidebar", true)]
    [InlineData("recent", false)]
    public void RankedGroupsKeepNumbersUntilPageReentry(string scope, bool ranked)
    {
        using var sb = new SandboxScope();
        var settings = new AppSettings { FirstRunGuideShown = true, HideAfterLaunch = false, LauncherLayout = scope == "tabs" ? "tabs" : "sidebar" };
        LaunchHistory.Record(settings,"app","b");
        LaunchHistory.Record(settings,"app","a");
        settings.Save();
        LauncherStorage.Save(new LauncherData { SortByCount = ranked, Categories = [
            new LaunchCategory { Items = [
                new LaunchItem { Id = "a", Name = "A", Path = "https://example.org/A", LaunchCount = 7 },
                new LaunchItem { Id = "b", Name = "B", Path = "https://example.org/B", LaunchCount = 7 }] }] });
        TestWindow.With((host, _) =>
        {
            host.Show();
            host.SwitchLaunchCommand.Execute(null);
            var view = host.Field<LaunchToolView>("_launchView");
            if (scope != "tabs") view.Call("SelectScope", scope == "recent" ? "recent" : "all");
            var tiles = (ListBox)view.FindName("Tiles");
            var seen = new List<string>();
            LaunchToolView.StartProcessForTests = p => seen.Add(p.FileName);
            try
            {
                Assert.True(view.TryQuickLaunchByIndex(1));
                Assert.True(view.TryQuickLaunchByIndex(1));
                Assert.Equal(["https://example.org/B", "https://example.org/B"], seen);
                host.SwitchTodoCommand.Execute(null);
                host.SwitchLaunchCommand.Execute(null);
                Assert.Equal("b", ((LaunchToolView.TileVm)tiles.Items[0]).Item.Id);
            }
            finally { LaunchToolView.StartProcessForTests = null; }
        });
    }

    [Theory]
    [InlineData("https://example.org/A", "https://example.org/a", false)]
    [InlineData("https://example.org/a/", "https://example.org/a", false)]
    [InlineData("https://example.org/?q=A", "https://example.org/?q=a", false)]
    [InlineData("https://example.org/#Field", "https://example.org/#field", false)]
    [InlineData("https://EXAMPLE.ORG", "HTTPS://example.org/", true)]
    [InlineData("app:Open/A", "APP:open/a", false)]
    [InlineData(@"D:\Work\", @"d:\work", true)]
    public void TargetIdentityPreservesOpaqueUriComponents(string first, string second, bool same)
    {
        var a = new LaunchItem { Name = "First", Path = first };
        var b = new LaunchItem { Name = "Second", Path = second };
        Assert.Equal(same, LaunchCatalog.SameTarget(a, second, "", ""));
        var data = new LauncherData { Categories = [new LaunchCategory { Items = [a, b] }] };
        Assert.Equal(same ? 1 : 2, LaunchCatalog.Focus(data).Count);
    }

    [Fact]
    public void PaletteIndexReusesUnchangedDataAndDropsOldDirectoriesAndLowPowerCaches()
    {
        using var sb = new SandboxScope();
        string folder = Directory.CreateDirectory(sb.PathInData("one")).FullName;
        string file = Path.Combine(folder, "one.md");
        File.WriteAllText(file,"first");
        TestWindow.With((host, _) =>
        {
            var s = host.Field<AppSettings>("_settings");
            s.MdSearchFolder = folder;
            var first = host.TakeSearchIndex();
            Assert.Equal(1, first.BuildOrRefreshAsync(folder).GetAwaiter().GetResult());
            host.ReleaseSearchIndex();
            Assert.Same(first, host.TakeSearchIndex());
            File.AppendAllText(file," second");
            first.BuildOrRefreshAsync(folder).GetAwaiter().GetResult();
            Assert.Single(first.Search("second"));
            File.Delete(file);
            first.BuildOrRefreshAsync(folder).GetAwaiter().GetResult();
            Assert.Empty(first.Search("second"));
            s.MdSearchFolder = Directory.CreateDirectory(sb.PathInData("two")).FullName;
            File.WriteAllText(Path.Combine(s.MdSearchFolder,"second.md"),"only two");
            var second = host.TakeSearchIndex();
            Assert.NotSame(first,second);
            second.BuildOrRefreshAsync(s.MdSearchFolder).GetAwaiter().GetResult();
            s.LowPowerMode = true;
            host.ReleaseSearchIndex();
            Assert.Equal(0, second.DocumentCount);
            Assert.NotSame(second, host.TakeSearchIndex());
        });
    }

    [Fact]
    public void MiniSearchFromTrayClosesWithoutShowingTheHiddenOwner()
    {
        using var sb = new SandboxScope();
        new AppSettings { FirstRunGuideShown = true, CompactGlobalSearch = true }.Save();
        TestWindow.With((host, _) =>
        {
            bool? ownerVisible = null;
            bool? separate = null;
            host.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
            {
                var window = host.Field<PaletteWindow?>("_activePalette");
                ownerVisible = host.IsVisible;
                separate = window is { ShowInTaskbar: false, Owner: null, Width: <= 690 };
                window?.Close();
            });
            host.Call("OpenGlobalPalette");
            Assert.True(separate);
            Assert.False(ownerVisible);
            Assert.False(host.IsVisible);
            Assert.Null(host.Field<PaletteWindow?>("_activePalette"));
        });
    }

    [Fact]
    public void LiteralNoteSelectionKeepsMarkersAndClockTime()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host,tasks) =>
        {
            const string input = "- [ ] 16:30 Sprint !p2";
            Assert.Equal("16:30 Sprint !p2",EntryPlan.SelectionTitle(input));
            Assert.True(host.CreateLinkedTaskAsync(input,null,EntryChoice.Literal).GetAwaiter().GetResult());
            Assert.Equal(input, tasks[0].Text);
            Assert.Null(tasks[0].DueAt);
            Assert.True(host.CreateLinkedTaskAsync(input,null).GetAwaiter().GetResult());
            Assert.Equal("Sprint",tasks[0].Text);
            Assert.Equal(DateTime.Today.AddHours(16.5),tasks[0].DueAt);
        });
    }

    [Fact]
    public void BareClockViaPaletteAndNoteSelectionMatchesCapture()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, tasks) =>
        {
            const string input = "21:35 Review";
            host.ActivateSearchResultAsync(new(SearchKind.CreateTask, input, "New", input)).GetAwaiter().GetResult();
            var source = NoteLink.Create(sb.PathInData("Note.md"), 2, input);
            Assert.True(host.CreateLinkedTaskAsync(input,source).GetAwaiter().GetResult());
            Assert.Equal(2, tasks.Count);
            Assert.Equal(source, tasks[0].Item.SourceNote);
            Assert.All(tasks, w =>
            {
                Assert.Equal("Review", w.Text);
                Assert.Equal(DateTime.Today.AddHours(21).AddMinutes(35), w.DueAt);
                Assert.False(w.Item.Remind);
            });
        });
    }
}

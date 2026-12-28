using System.IO;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;
using static JeffBox.Tests.ActionRegressionTests;

namespace JeffBox.Tests;

public class CaptureSearchTests
{
    [Fact]
    public async Task SearchesQuickNotesWithNoDuplicatesAndIgnoresNonNotes()
    {
        using var sb = new SandboxScope();
        var root = QuickCapture.EnsureFolder();
        string path = QuickCapture.SaveNote("First local title\nmeeting quartz");
        File.WriteAllText(Path.Combine(root, "private.txt"), "quartz other");
        var nested = Directory.CreateDirectory(Path.Combine(root, "nested")).FullName;
        File.WriteAllText(Path.Combine(nested, "unrelated.md"), "quartz");
        var idx = new MdFolderIndex { CapturesOnly = true };
        Assert.Equal(1, await idx.BuildOrRefreshAsync(root));
        var search = new QuickSearch([], new(), [path], idx, captures: idx);
        Assert.Equal("First local title", Assert.Single(search.Query("q:")).Title);
        Assert.Equal(1, Assert.Single(search.Query("Q:quartz")).Line);
        Assert.Single(search.Query("n:quartz"), r => r.Kind == SearchKind.Note);
        Assert.Empty(search.Query("q:nothing"));
        File.AppendAllText(path, "\ncreated next");
        await idx.BuildOrRefreshAsync(root);
        Assert.Equal(2, Assert.Single(search.Query("q:created next")).Line);
        Assert.Throws<OperationCanceledException>(() => search.Query("q:", new CancellationToken(true)));
    }

    [Fact]
    public void RealPaletteSearchesBothFoldersAfterTwelveCapturesAndReleasesCache()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var settings = host.Field<AppSettings>("_settings");
            var folder = Directory.CreateDirectory(sb.PathInData("outside")).FullName;
            var external = Path.Combine(folder, "agenda.md");
            File.WriteAllText(external, "unique test body token");
            settings.MdSearchFolder = folder;
            var first = QuickCapture.SaveNote("# Read this first\nunique test body token");
            for (int n = 1; n < 12; n++) QuickCapture.SaveNote("note " + n);
            Assert.DoesNotContain(first, settings.RecentFiles);
            var index = host.TakeSearchIndex();
            var search = host.SearchSnapshot(index);
            var win = new PaletteWindow(search, index, host) { ShowActivated = false, Opacity = 0 };
            try
            {
                win.Show();
                win.Query.Text = "n:unique test body token";
                void Loaded(int count) => Until(() => !win.Field<bool>("_updating") && !win.Field<bool>("_quickLoading")
                    && win.Results.Items.OfType<SearchResult>().Count(r => r.Kind == SearchKind.Note) == count);
                Loaded(2);
                Assert.Contains(win.Results.Items.OfType<SearchResult>(), r => r.Key == external);
                win.Query.Text = "q:unique test body token";
                Loaded(1);
                var only = Assert.Single(win.Results.Items.OfType<SearchResult>());
                Assert.Equal(first, only.Key);
                Assert.Equal("Read this first", only.Title);
                Assert.True(win.OpenInbox.IsVisible);
                Assert.Equal(folder, settings.MdSearchFolder);
                win.Query.Text = "q:";
                Loaded(12);
            }
            finally { win.Close(); host.ReleaseSearchIndex(); }
            Assert.Same(search.CaptureIndex, host.SearchSnapshot(host.TakeSearchIndex()).CaptureIndex);
            settings.LowPowerMode = true;
            host.ReleaseSearchIndex();
            Assert.Equal(0, search.CaptureIndex!.DocumentCount);
        });
    }
}

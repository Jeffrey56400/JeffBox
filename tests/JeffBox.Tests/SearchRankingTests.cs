using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class SearchRankingTests
{
    static List<TodoItem> History(int count) => Enumerable.Range(1, count).Select(i =>
        new TodoItem { Text = $"Review expenses {i}", IsDone = true, CompletedAt = DateTime.Today.AddDays(-i) }).ToList();

    [Fact]
    public void LaterExactTaskAndAppBeatEarlyCompletedPartialMatches()
    {
        var tasks = History(25);
        var exact = new TodoItem { Text = "Expenses", Details = "#team", Priority = 3 };
        tasks.Add(exact);
        var data = new LauncherData
        {
            Categories = [new LaunchCategory { Items = [new LaunchItem { Name = "Expenses", Path = "https://example.org" }] }]
        };
        var service = new QuickSearch(tasks, data, [], new MdFolderIndex());
        var hits = service.Query("expenses");
        Assert.Equal(exact.Id.ToString(), hits[0].Key);
        Assert.Equal(SearchKind.Shortcut, hits[1].Kind);
        Assert.Equal(25, hits.Count(x => x.Kind == SearchKind.Todo));
        Assert.Equal(exact.Id.ToString(), service.Query("t:expenses")[0].Key);
        Assert.Equal(exact.Id.ToString(), service.Query("t:expenses #team !p3")[0].Key);
        Assert.Equal(SearchKind.CreateTask, hits[^2].Kind);
        Assert.Equal(SearchKind.CreateNote, hits[^1].Kind);
    }

    [Fact]
    public void ActiveItemsAndLiteralTitlesWinTiesAndEqualScoresKeepTreeOrder()
    {
        var first = new TodoItem { Text = "Alpha release" };
        var second = new TodoItem { Text = "Alpha release" };
        var service = new QuickSearch([
            new() { Text = "Unrelated", Details = "Alpha" },
            new() { Text = "Alpha release", IsDone = true },
            first, second,
            new() { Text = "Alpha", Children = [new() { Text = "Alpha item" }] }
        ], new(), [], new MdFolderIndex());
        var results = service.Query("t:alpha");
        Assert.Equal("Alpha", results[0].Title);
        Assert.Equal(first.Id.ToString(), results[1].Key);
        Assert.Equal(second.Id.ToString(), results[2].Key);
        Assert.Equal("Alpha item", results[3].Title);
        Assert.Equal("Alpha", Assert.Single(service.Query("t:alpha has:sub"), x => x.Kind == SearchKind.Todo).Title);
    }

    [Fact]
    public async Task Palette_IndexesFileNamesAndOneMatchingLinePerDocumentWhileNotesRetainAllLines()
    {
        using var sb = new SandboxScope();
        System.IO.File.WriteAllText(sb.PathInData("a.md"), string.Join("\n", Enumerable.Repeat("budget copy", 55)));
        System.IO.File.WriteAllText(sb.PathInData("b.md"), "First line\nBudget draft");
        System.IO.File.WriteAllText(sb.PathInData("budget.md"), "Fall plan");
        var index = new MdFolderIndex();
        await index.BuildOrRefreshAsync(sb.DataDir);
        var engine = new QuickSearch([], new(), [], index);
        var hits = engine.Query("n:budget").Where(x => x.Kind == SearchKind.Note).ToArray();
        Assert.Equal(3, hits.Length);
        Assert.Equal("budget.md", hits[0].Title);
        Assert.Equal("Fall plan", hits[0].Detail);
        Assert.Equal(1, Assert.Single(hits, x => x.Title == "b.md").Line);
        Assert.Equal(56, index.Search("budget").Count);
    }

    [Fact]
    public async Task FilenameOnlyPreview_SkipsFrontMatterUsesIndexAndKeepsUnicodeIntact()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("Summary.md");
        string line = new string('a', 95) + "📝" + new string('b', 120);
        System.IO.File.WriteAllText(path, "---\r\nkey: internal\r\n---\r\n\r\n" + line);
        System.IO.File.WriteAllText(sb.PathInData("Summary second.md"), "---\nkey: internal\n---\n# Read this\nBody");
        System.IO.File.WriteAllText(sb.PathInData("Summary blank.md"), "  \n\t");
        var index = new MdFolderIndex();
        await index.BuildOrRefreshAsync(sb.DataDir);
        System.IO.File.WriteAllText(path, "Updated after indexing");
        var results = new QuickSearch([], new(), [], index).Query("n:summary")
            .Where(x => x.Kind == SearchKind.Note).ToArray();
        Assert.Equal(3, results.Length);
        Assert.Equal(new string('a', 95) + "…", results[0].Detail);
        Assert.Equal("Read this", Assert.Single(results, r => r.Title == "Summary second.md").Detail);
        Assert.Empty(Assert.Single(results, r => r.Title == "Summary blank.md").Detail);
        Assert.All(results, r => Assert.Equal(0, r.Line));
    }

    [Fact]
    public void StructuredSearch_RanksOnTheTitleWordsAndShowsTheActualHit()
    {
        var tasks = Enumerable.Range(1, 50).Select(i => new TodoItem
        {
            Text = $"Review series {i}", Details = "#work", Priority = 3
        }).ToList();
        var match = new TodoItem { Text = "Review", Details = new string('x', 300) + " receipt #work", Priority = 3 };
        tasks.Add(match);
        var engine = new QuickSearch(tasks, new(), [], new MdFolderIndex());
        Assert.Equal("Review", engine.Query("t: review !p3 #work")[0].Title);
        var row = Assert.Single(engine.Query("t:receipt !p3"), x => x.Kind == SearchKind.Todo);
        Assert.Contains("receipt", row.Detail);
        Assert.True(row.Detail.Length <= 135);
        Assert.NotEqual(row.Glyph, (row with { Completed = true }).Glyph);
    }

    [Fact]
    public void MixedPages_ExtendApplicationAndDocumentResultsAndKeepTheSameOrdering()
    {
        var apps = Enumerable.Range(0, 48).Select(i => new LaunchItem { Id = $"app{i}", Name = $"Editor {i}", Path = "notepad" }).ToList();
        var data = new LauncherData { Categories = [new LaunchCategory { Items = apps }] };
        var engine = new QuickSearch([], data, [], new MdFolderIndex());
        var one = engine.QueryPage("a:Editor", 0, default);
        var two = engine.QueryPage("a:Editor", 25, default);
        var three = engine.QueryPage("a:Editor", 50, default);
        Assert.Equal(20, one.Items.Count);
        Assert.Equal(45, two.Items.Count);
        Assert.Equal(48, three.Items.Count);
        Assert.True(one.HasMore && two.HasMore);
        Assert.False(three.HasMore);
        Assert.Equal(one.Items, two.Items.Take(20));
        Assert.Equal(two.Items, three.Items.Take(45));
    }

    static void Until(Func<bool> ready)
    {
        long end = Environment.TickCount64 + 6000;
        while (Environment.TickCount64 < end)
        {
            WpfStaHost.Pump();
            if (ready()) return;
            Thread.Sleep(5);
        }
        Assert.True(ready());
    }

    [Fact]
    public void Palette_RecycledRowsKeepTheRightTitleAndCompletionWithoutMovingTheList()
    {
        using var sb = new SandboxScope();
        TestWindow.With((_, _) =>
        {
            var index = new MdFolderIndex();
            var tasks = History(30);
            tasks.Add(new TodoItem { Text = "Review expenses" });
            var win = new PaletteWindow(new QuickSearch(tasks, new(), [], index), index) { Opacity = 0, ShowActivated = false };
            static TextBlock? Title(DependencyObject row)
            {
                if (row is TextBlock { Name: "ResultTitle" } title) return title;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(row); i++)
                    if (Title(VisualTreeHelper.GetChild(row, i)) is { } child) return child;
                return null;
            }
            try
            {
                win.Show();
                var input = (TextBox)win.FindName("Query");
                var list = (ListBox)win.FindName("Results");
                var more = (Button)win.FindName("MoreResults");
                input.Text = "t:expenses";
                Until(() => more.IsVisible && list.Items.Count >= 25);
                win.UpdateLayout();
                var height = list.ActualHeight;
                foreach (int i in new[] { 0, 23, 0 })
                {
                    list.ScrollIntoView(list.Items[i]);
                    Until(() => list.ItemContainerGenerator.ContainerFromIndex(i) != null);
                    win.UpdateLayout();
                    var title = Title(list.ItemContainerGenerator.ContainerFromIndex(i));
                    var result = (SearchResult)list.Items[i];
                    Assert.NotNull(title);
                    Assert.Equal(result.Title, title.Text);
                    Assert.Equal(result.Completed, title.TextDecorations?.Count > 0);
                }
                input.Text = "t:expenses 28";
                Until(() => !more.IsVisible && list.Items.OfType<SearchResult>().Any(x => x.Title == "Review expenses 28"));
                win.UpdateLayout();
                Assert.Equal(height, list.ActualHeight);
            }
            finally { win.Close(); }
        });
    }

    [Fact]
    public void Palette_MoreLoadsTheTailAndNewInputResetsThePage()
    {
        using var sb = new SandboxScope();
        TestWindow.With((_, _) =>
        {
            var index = new MdFolderIndex();
            var win = new PaletteWindow(new QuickSearch(History(31), new(), [], index), index) { Opacity = 0, ShowActivated = false };
            try
            {
                win.Show();
                var input = (TextBox)win.FindName("Query");
                var list = (ListBox)win.FindName("Results");
                var more = Assert.IsType<Button>(win.FindName("MoreResults"));
                var status = Assert.IsType<TextBlock>(win.FindName("IndexStatus"));
                input.Text = "t:expenses";
                int Count() => list.Items.OfType<SearchResult>().Count(r => r.Kind == SearchKind.Todo);
                Until(() => Count() == 25 && more.IsVisible);
                Assert.False(status.IsVisible);
                list.SelectedIndex = 7;
                var key = ((SearchResult)list.SelectedItem).Key;
                more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Until(() => Count() == 31 && !more.IsVisible);
                Assert.Equal(key, ((SearchResult)list.SelectedItem).Key);
                input.Text = "t:review";
                Until(() => Count() == 25 && more.IsVisible);
                input.Text = "n:missing";
                Until(() => Count() == 0 && !more.IsVisible);
                Assert.True(status.IsVisible);
                Assert.Equal(Loc.Get("Palette.NoFolder"), status.Text);
            }
            finally { win.Close(); }
        });
    }
}

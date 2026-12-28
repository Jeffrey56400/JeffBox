using System.Collections.Specialized;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;

namespace JeffBox.Tests;

public sealed class RefineScaleTests
{
    [Fact]
    public void BoundedResultsMatchCompleteStableOrderingForMixedNamesAliasesAndPaths()
    {
        using var sb = new SandboxScope();
        string[] names = ["Desk", "DESK launch", "Big Desk", "Desk Projects", "财务工具", "工单", "收件箱", "Other", "会议记录"];
        var rng = new Random(2094);
        var records = Enumerable.Range(0, 2800).Select(i => new LaunchItem
        {
            Name = names[rng.Next(names.Length)],
            LaunchCount = rng.Next(15),
            Aliases = i % 31 == 0 ? "desk, gJ" : "",
            Path = i % 3 == 0 ? @"D:\Desk\doc.txt" : @"D:\Links\project.url",
            Arguments = i % 9 == 0 ? "-test" : ""
        }).ToList();
        var service = new QuickSearch([], new LauncherData { Categories = [new LaunchCategory { Items = records }] }, [], new());
        foreach (string keyword in new[] { "", "Desk", "dsk", "project", "工", "gj", "财务", "Desk launch", "xxyyzz", "test", "HYJL" })
        {
            var parts = keyword.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            int Rank(LaunchItem app) => app.FindAlias(keyword) != null ? 3 : keyword.Length == 0 ? 0 :
                app.Name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) switch { -1 => 0, 0 => app.Name.Length == keyword.Length ? 3 : 2, _ => 1 };
            var expected = records.Select(x => (App: x, Score: Pinyin.ScoreTerms(parts, x.Name, Pinyin.GetInitials(x.Name), x.Path,
                Pinyin.ExtractPathLeaf(x.Path), x.Arguments, x))).Where(x => x.Score.HasValue)
                .OrderByDescending(x => Rank(x.App)).ThenByDescending(x => x.Score).ThenByDescending(x => x.App.LaunchCount)
                .Select(x => x.App.Id).ToList();
            var result = service.QueryPage("a: " + keyword, 32, default);
            Assert.Equal(expected.Take(52), result.Items.Select(x => x.Key));
            Assert.Equal(expected.Count > 52, result.HasMore);
        }
    }
    [Fact]
    public void SearchRetainsLateAliasesPaginationAndStableTies()
    {
        using var sb = new SandboxScope();
        var entries = Enumerable.Range(1, 2400).Select(i => new LaunchItem { Name = "Budget desk", Path = "sample" + i }).ToList();
        var aliased = new LaunchItem { Name = "Archive", Path = "sample", Aliases = "Budget" };
        entries.Add(aliased);
        var search = new QuickSearch([], new LauncherData { Categories = [new LaunchCategory { Items = entries }] }, [], new());
        var first = search.QueryPage("a: budget", 0, default);
        Assert.True(first.HasMore);
        Assert.Equal(20, first.Items.Count);
        Assert.Equal(aliased.Id, first.Items[0].Key);
        Assert.Equal(entries[0].Id, first.Items[1].Key);
        var second = search.QueryPage("a: budget", 40, default);
        Assert.Equal(first.Items.Select(x => x.Key), second.Items.Take(20).Select(x => x.Key));
        var all = search.QueryPage("a: budget", 3000, default);
        Assert.Equal(2401, all.Items.Count);
        Assert.False(all.HasMore);
        Assert.Equal(entries.Take(2400).Select(x => x.Id), all.Items.Skip(1).Select(x => x.Key));
        Assert.Throws<OperationCanceledException>(() => search.QueryPage("a: budget", 0, new(true)));
    }

    [Fact]
    public void BigReordersUseOneRefreshButSmallEditsAreIncremental()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var view = host.Field<VisibleRows<TodoViewModel>>("_view");
            var sample = Enumerable.Range(0, 2000).Select(n => new TodoViewModel(new TodoItem { Text = $"Entry {n}" })).ToList();
            var log = new List<NotifyCollectionChangedAction>();
            view.CollectionChanged += (_, change) => log.Add(change.Action);
            void Display(List<TodoViewModel> rows) => host.Call("ReconcileView", rows);
            Display(sample);
            Assert.Equal(NotifyCollectionChangedAction.Reset, Assert.Single(log));
            host.ListItems.SelectedItem = sample[38];
            log.Clear();
            sample.Reverse();
            Display(sample);
            Assert.Equal(NotifyCollectionChangedAction.Reset, Assert.Single(log));
            Assert.Same(sample[^39], host.ListItems.SelectedItem);
            log.Clear();
            sample.Insert(0, new(new TodoItem { Text = "Urgent" }));
            Display(sample);
            Assert.Equal(NotifyCollectionChangedAction.Add, Assert.Single(log));
            Assert.Equal(sample, view.ToList());
            Display(sample);
            Assert.Single(log);
            Display(sample.Take(100).ToList());
            Assert.Null(host.ListItems.SelectedItem);
            host.ListItems.SelectedItem = sample[76];
            log.Clear();
            Display(sample);
            Assert.Same(sample[76], host.ListItems.SelectedItem);
            Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, log);
            Assert.Equal(sample, view.ToList());
        });
    }
}

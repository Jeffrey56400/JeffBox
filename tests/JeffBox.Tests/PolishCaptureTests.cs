using System.Windows;
using System.Windows.Controls;
using TodoApp.Services;
using TodoApp.Views;
using static JeffBox.Tests.ActionRegressionTests;

namespace JeffBox.Tests;

public sealed class PolishCaptureTests
{
    [Fact]
    public void LauncherReusesStableTilesAndRestoresTheSelectionOnClearingSearch()
    {
        using var sb = new SandboxScope();
        var group = new LaunchCategory
        {
            Name = "Examples",
            Items = [
            new LaunchItem{ Name="Alpha beta",Path="https://example.org/alpha" },
            new LaunchItem{ Name="Gamma",Path="https://example.org/gamma" }
        ]
        };
        LauncherStorage.Save(new LauncherData { Categories = [group], SelectedCategory = group.Id });
        TestWindow.With((host, _) =>
        {
            host.Show();
            host.SwitchLaunchCommand.Execute(null);
            WpfStaHost.Pump();
            var view = host.Field<LaunchToolView>("_launchView");
            Assert.Equal(2, view.Tiles.Items.Count);
            view.Tiles.SelectedIndex = 1;
            var old = view.Tiles.Items[0];
            view.SearchBox.Text = "Alpha";
            Assert.Same(old, Assert.Single(view.Tiles.Items.Cast<object>()));
            view.SearchBox.Text = "Alpha b";
            Assert.Same(old, Assert.Single(view.Tiles.Items.Cast<object>()));
            view.SearchBox.Clear();
            Assert.Equal("Gamma", Assert.IsType<LaunchToolView.TileVm>(view.Tiles.SelectedItem).Name);
            Assert.Equal("Alt+2", Assert.IsType<LaunchToolView.TileVm>(view.Tiles.SelectedItem).ShortcutBadge);
        });
    }

    [Fact]
    public void InboxTypeAndKeywordFilteringUsesOnlyTheExistingIndex()
    {
        var row = new InboxRow("key", InboxKind.Link, "https://example.org/project/archive", "Example", DateTime.Now, true, null);
        Assert.True(row.Matches(1, ["Example", "archive"]));
        Assert.True(row.Matches(5, ["project"]));
        Assert.False(row.Matches(4, ["project"]));
        Assert.False((row with { Kind = InboxKind.Note }).Matches(0, ["archive"]));
        Assert.False((row with { Pinned = false }).Matches(1, []));
    }

    [Fact]
    public void SelectionTitleIsRestoredOnlyForTheExactSourcesAndPreviewCanExpand()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            QuickCapture.SaveNote("# Train\nFirst note");
            QuickCapture.SaveNote("# Flight\nSecond note");
            var window = new InboxWindow(host) { ShowActivated = false, Opacity = 0, Width = 546, Height = 448 };
            try
            {
                window.Show();
                Until(() => window.Body.IsEnabled && window.Sources.Items.Count == 2);
                window.Sources.SelectAll();
                Until(() => window.Commit.IsEnabled);
                window.ResultTitle.Text = "Business travel";
                window.Filter.Text = "Train";
                Until(() => window.Commit.IsEnabled && window.Sources.SelectedItems.Count == 1);
                Assert.NotEqual("Business travel", window.ResultTitle.Text);
                window.ResultTitle.Text = "Train ticket";
                window.Filter.Text = "Tra";
                Assert.Equal("Train ticket", window.ResultTitle.Text);
                window.Filter.Clear();
                Assert.Single(window.Sources.SelectedItems.Cast<object>());
                window.Sources.SelectAll();
                Until(() => window.Commit.IsEnabled);
                Assert.Equal("Business travel", window.ResultTitle.Text);
                window.ExpandPreview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(3, Grid.GetColumnSpan(window.PreviewCard));
                window.TypeFilter.SelectedIndex = 4;
                Assert.Empty(window.Sources.Items.Cast<object>());
                Assert.False(window.Commit.IsEnabled);
                Assert.Equal(1, Grid.GetColumnSpan(window.PreviewCard));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void CompactSearchPreservesWordsAcrossScopeChangesAndClearsSafely()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var index = new MdFolderIndex();
            var win = new PaletteWindow(host.SearchSnapshot(index), index, host) { ShowActivated = false, Opacity = 0 };
            try
            {
                win.UseCompactLayout();
                win.Show();
                win.Query.Text = "  > OCR";
                win.SelectWords();
                Assert.Equal("OCR", win.Query.SelectedText);
                win.ChangeScope("t");
                Assert.Equal("t: OCR", win.Query.Text);
                win.ChangeScope(">");
                Until(() => !win.Field<bool>("_updating") && win.Results.SelectedIndex >= 0);
                Assert.StartsWith("1 /", win.MatchPosition.Text);
                win.ChangeScope("");
                Assert.Equal("OCR", win.Query.Text);
                win.ClearWords.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Empty(win.Query.Text);
                Assert.Equal(Visibility.Collapsed, win.ClearWords.Visibility);
                Assert.Null(win.Selection);
            }
            finally { win.Close(); }
        });
    }
}

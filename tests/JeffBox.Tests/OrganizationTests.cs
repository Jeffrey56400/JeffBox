using System.Windows;
using System.Windows.Controls;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class OrganizationTests
{
    static LaunchItem Item(string name, string path, string alias = "") => new() { Name = name, Path = path, Aliases = alias };
    static LauncherData Sample()
    {
        var editor = Item("Editor", "https://example.org/edit", "编辑器，代码,IDE;ide");
        var other = Item("Viewer", "https://example.org/report", "报表");
        return new LauncherData
        {
            Categories = [
            new() { Name="Tools",Items=[editor,other] },
            new() { Name="Browsers",Items=[Item("Home","https://example.org/")] }
        ],
            Workspaces = [new() { Name = "dev", Steps = [new(editor.Id, 2), new(other.Id, 5)] }]
        };
    }

    [Fact]
    public void AliasesRoundTripAndPinActionsKeepOriginalPath()
    {
        using var sb = new SandboxScope();
        var data = Sample();
        LauncherStorage.ScheduleSave(data);
        Assert.True(LauncherStorage.TryFlush().Success);
        var copy = LauncherStorage.Load();
        var item = copy.Categories[0].Items[0];
        Assert.Equal(3, item.AliasList.Length);
        var search = new QuickSearch([], copy, [], new MdFolderIndex());
        var exact = search.Query("a:代码")[0];
        Assert.Equal(item.Path, exact.Detail);
        Assert.Equal(item.Name, exact.Title);
        Assert.Equal(item.Id, exact.Key);
        Assert.Equal("代码", exact.Alias);
        Assert.Contains("代码", exact.DisplayDetail);
        Assert.Equal(item.Id, search.Query("a:bjq")[0].Key);
    }

    [Fact]
    public void DraftMovesAndUndoPreserveWorkspaceReferencesAndPinOrder()
    {
        var data = Sample();
        var model = new ShortcutOrganizer(data);
        var plan = Assert.Single(model.Data.Workspaces);
        var group = model.Data.Categories[0];
        var items = group.Items.ToArray();
        model.Pin(items, true);
        Assert.Equal([1, 2], items.Select(i => i.PinOrder));
        model.Move(items, model.Data.Categories[1]);
        Assert.Empty(group.Items);
        Assert.Equal(2, data.Categories[0].Items.Count);
        Assert.Equal(items[0].Id, plan.Steps[0].ItemId);
        model.RemoveSteps([items[0]], plan);
        Assert.Equal(5, Assert.Single(plan.Steps).DelaySeconds);
        Assert.True(model.Undo());
        Assert.Equal(2, model.Data.Workspaces[0].Steps.Count);
        Assert.Equal(3, model.Data.Categories[1].Items.Count);
        Assert.Equal(2, LaunchCatalog.Pinned(model.Data).Count());
        Assert.Empty(LaunchCatalog.Pinned(data));
    }

    [Fact]
    public void DuplicateMoveAndPinOverflowNeverPartiallyApply()
    {
        var data = Sample();
        data.Categories[1].Items.Add(Item("Copy", "https://EXAMPLE.org/edit"));
        for (int i = 0; i < 9; i++) data.Categories[0].Items.Add(Item("app" + i, "https://example.org/" + i));
        var model = new ShortcutOrganizer(data);
        Assert.Equal(2, model.Duplicates().Count);
        var first = model.Data.Categories[0];
        model.Move(first.Items, model.Data.Categories[1]);
        Assert.Equal(11, first.Items.Count);
        model.Pin(first.Items, true);
        Assert.False(model.Dirty);
        Assert.Empty(LaunchCatalog.Pinned(model.Data));
        first.Items[0].Arguments = "--incognito";
        Assert.Empty(model.Duplicates());
        model.Move(first.Items, model.Data.Categories[1]);
        Assert.Empty(first.Items);
        Assert.True(model.Undo());
        Assert.False(model.Dirty);
    }

    [Fact]
    public void AmbiguousAliasesRequireExplicitChoiceAndOrganizerCancelDiscardsChanges()
    {
        using var sb = new SandboxScope();
        var data = Sample();
        data.Categories[1].Items[0].Aliases = "代码";
        LauncherStorage.Save(data);
        TestWindow.With((host, _) =>
        {
            var view = (LaunchToolView)host.Call("EnsureLaunchView")!;
            var box = (TextBox)view.FindName("SearchBox");
            box.Text = "代码";
            var tiles = (ListBox)view.FindName("Tiles");
            Assert.Equal(2, tiles.Items.Count);
            Assert.Null(tiles.SelectedItem);
            var win = new OrganizerWindow(view, null) { Opacity = 0, ShowActivated = false };
            win.Show(); WpfStaHost.Pump();
            win.Call("SelectAll_Click", win, new RoutedEventArgs());
            win.Target.SelectedIndex = 1;
            win.Call("Move_Click", win, new RoutedEventArgs());
            Assert.Equal(3, win.Draft.Categories[1].Items.Count);
            win.Close();
            Assert.Equal(2, view.Data.Categories[0].Items.Count);
        });
    }
}

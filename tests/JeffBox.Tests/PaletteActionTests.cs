using System.IO;
using System.Windows;
using System.Windows.Controls;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;
using static JeffBox.Tests.ActionRegressionTests;

namespace JeffBox.Tests;

public class PaletteActionTests
{
    static void Click(FrameworkElement window, string name)
    {
        var button = (Button)window.FindName(name);
        Assert.True(button.IsVisible && button.IsEnabled, name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WpfStaHost.Pump();
    }

    [Fact]
    public void TaskAction_ReschedulesCompletesAndUndoesFromPalette()
    {
        using var sb = new SandboxScope();
        var due = DateTime.Today.AddDays(2).AddHours(15).AddMinutes(37);
        TodoStorage.Save([new TodoItem { Text="Project check",DueAt=due,Remind=true }]);
        TestWindow.With((host,tasks) =>
        {
            host.Show();
            var index = new MdFolderIndex();
            var win = new PaletteWindow(host.SearchSnapshot(index), index, host) { ShowActivated=false,Opacity=0 };
            try
            {
                win.Show();
                var q = (TextBox)win.FindName("Query");
                q.Text = "t:Project";
                bool Ready() => !win.Field<bool>("_updating") && ((Button)win.FindName("PrimaryQuick")).IsVisible;
                Until(Ready);
                Click(win,"TomorrowQuick");
                Until(Ready);
                Assert.Equal(DateTime.Today.AddDays(1) + due.TimeOfDay, tasks[0].DueAt);
                Assert.True(tasks[0].Item.Remind);
                Click(win,"UndoAction");
                Until(Ready);
                Assert.Equal(due, TodoStorage.Load().Single().DueAt);
                Click(win,"PrimaryQuick");
                Until(Ready);
                Assert.True(TodoStorage.Load().Single().IsDone);
                Click(win,"UndoAction");
                Until(Ready);
                Assert.False(tasks[0].IsDone);
                Click(win,"DateQuick");
                var field = (DateField)((ContentControl)win.FindName("ActionDateHost")).Content;
                field.SelectedDate = DateTime.Today.AddDays(8);
                Click(win,"ConfirmAction");
                Until(Ready);
                Assert.Equal(field.SelectedDate + due.TimeOfDay, tasks[0].DueAt);
                Click(win,"SaveQuery");
                ((TextBox)win.FindName("ActionValue")).Text = "Priority review";
                Click(win,"ConfirmAction");
                Until(Ready);
                Assert.Equal("Project",Assert.Single(host.Field<AppSettings>("_settings").SmartLists).Query);
                Click(win,"UndoAction");
                Assert.Empty(host.Field<AppSettings>("_settings").SmartLists);
            }
            finally { win.Close(); }
        });
    }

    [Fact]
    public void LockedStorageAndStaleUndoNeverClobberNewerTaskChanges()
    {
        using var sb = new SandboxScope();
        var due=DateTime.Today.AddDays(3);
        TodoStorage.Save([new TodoItem { Text="Report",DueAt=due,Remind=true }]);
        TestWindow.With((host,tasks) =>
        {
            var row=host.SearchSnapshot(new()).Query("t:Report").First();
            using(File.Open(sb.PathInData("todos.json"),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                Assert.Null(host.ChangeSearchTask(row).Undo);
                Assert.False(tasks[0].IsDone);
            }
            Assert.True(TodoStorage.TryFlush().Success);
            Assert.False(TodoStorage.Load()[0].IsDone);
            var change=host.ChangeSearchTask(row,due.AddDays(1));
            Assert.NotNull(change.Undo);
            var newSnooze=due.AddMinutes(12);
            tasks[0].Snooze(newSnooze);
            Assert.False(change.Undo());
            Assert.Equal(newSnooze,tasks[0].Item.SnoozedUntil);
            Assert.Equal(due.AddDays(1),tasks[0].DueAt);
        });
    }

    [Fact]
    public void PinAndUnpinPreservePinPositionAndIgnoreStaleResults()
    {
        using var sb = new SandboxScope();
        LauncherStorage.Save(new LauncherData { Categories = [new LaunchCategory { Items = [
            new() { Name="Editor", Path="https://example.org/A", DockPinned=true,PinOrder=1 },
            new() { Name="Other", Path="https://example.org/B", DockPinned=true,PinOrder=2 }
        ] }] });
        TestWindow.With((host,_) =>
        {
            var result = host.SearchSnapshot(new()).Query("a:Editor").First();
            Assert.True(result.Pinned);
            var change = host.PinSearchShortcut(result);
            Assert.NotNull(change.Undo);
            Assert.False(LauncherStorage.Load().Categories[0].Items[0].DockPinned);
            Assert.Null(host.PinSearchShortcut(result).Undo);
            Assert.True(change.Undo());
            Assert.Equal("Editor", LaunchCatalog.Pinned(LauncherStorage.Load()).First().Item.Name);
        });
    }

    [Fact]
    public async Task LinkedNoteActionChecksContentAndKeepsTheSourceIntact()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("plan.md");
        File.WriteAllText(path,"# Heading\n- [ ] 14:35 Arrange demo");
        var index = new MdFolderIndex();
        await index.BuildOrRefreshAsync(sb.DataDir);
        TestWindow.With((host,tasks) =>
        {
            host.Show();
            var win = new PaletteWindow(host.SearchSnapshot(index), index, host) {ShowActivated=false,Opacity=0};
            try
            {
                win.Show();
                ((TextBox)win.FindName("Query")).Text = "n:Arrange";
                Until(()=>((Button)win.FindName("PrimaryQuick")).IsVisible);
                Click(win,"PrimaryQuick");
                Until(()=>((TextBox)win.FindName("ActionValue")).IsVisible);
                Assert.Equal("14:35 Arrange demo",((TextBox)win.FindName("ActionValue")).Text);
                File.AppendAllText(path," changed");
                Click(win,"ConfirmAction");
                Until(()=>!win.Field<bool>("_actionBusy"));
                Assert.Empty(tasks);
                File.WriteAllText(path,"# Heading\n- [ ] 14:35 Arrange demo");
                Click(win,"ConfirmAction");
                Until(()=>tasks.Count==1 && !win.Field<bool>("_updating"));
                Assert.Equal(1,tasks[0].Item.SourceNote!.Line);
                Assert.Equal("Arrange demo",tasks[0].Text);
                Click(win,"UndoAction");
                Assert.Empty(tasks);
                Assert.Equal("# Heading\n- [ ] 14:35 Arrange demo",File.ReadAllText(path));
            }
            finally {win.Close();}
        });
    }

    [Fact]
    public void SavedViewsPersistRulesAndFollowCompletionAndDate()
    {
        using var sb = new SandboxScope();
        var today=DateTime.Today;
        var first=new TodoItem {Text="Check #work",Priority=3,DueAt=today.AddDays(1)};
        var plain=new TodoItem {Text="Other #work",Priority=3};
        TodoStorage.Save([first,plain]);
        var rule = new SmartList {Name="Plan",Query="#work !p3",Filter="active+tomorrow",Sort="priority",Pinned=true};
        TestWindow.With((host,tasks) =>
        {
            Assert.True(host.ChangeList(rule));
            Assert.False(host.ChangeList(new SmartList { Name="Plan" }));
            host.UseSmartList(rule.Options);
            Assert.Equal(first.Id,Assert.Single(host.Field<System.Collections.ObjectModel.ObservableCollection<TodoViewModel>>("_view")).Id);
            tasks[0].IsDone = true;
            Assert.Empty(host.Field<System.Collections.ObjectModel.ObservableCollection<TodoViewModel>>("_view"));
            Assert.True(host.ChangeList(rule with {Name="Renamed"}));
            Assert.False(TodoQuery.MatchesNode(first,rule.Options,today.AddDays(1)));
            Assert.True(TodoQuery.MatchesNode(plain,rule.Options with {Quick=TodoQuickFilter.Unscheduled},today));
        });
        var saved = Assert.Single(AppSettings.Load().SmartLists);
        Assert.Equal("Renamed",saved.Name);
        Assert.True(saved.Pinned);
        Assert.Equal(rule.Options,saved.Options);
        TestWindow.With((host,_) =>
        {
            Assert.Contains(host.SearchSnapshot(new()).Query("> Renamed"), x=>x.Kind==SearchKind.SmartList);
            Assert.True(host.ChangeList(saved,true));
            Assert.Empty(AppSettings.Load().SmartLists);
        });
    }
}

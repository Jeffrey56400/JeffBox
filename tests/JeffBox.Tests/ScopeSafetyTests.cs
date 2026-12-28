using System.Windows;
using System.Windows.Controls;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class ScopeSafetyTests
{
    static void Seed()
    {
        new AppSettings { Language = "zh", FirstRunGuideShown = true }.Save();
        TodoStorage.Save([
            new TodoItem { Text = "other", DueAt = DateTime.Today.AddHours(8) },
            new TodoItem { Text = "travel", DueAt = DateTime.Today.AddHours(10) },
            new TodoItem { Text = "hidden", IsDone=true },
            new TodoItem { Text = "travel nested", IsDone=true, Children=[new(){ Text="other",IsDone=true }] }
        ]);
    }

    [Fact]
    public void EmptyQueryCannotClearOrCompleteHiddenTasks()
    {
        using var sandbox = new SandboxScope(); Seed();
        TestWindow.With((host, tasks) =>
        {
            host.UseSmartList(new(Search: "none-such-item"));
            Assert.Empty(host.ClearCandidates());
            Assert.False(host.Field<Button>("ClearDoneBtn").IsEnabled);
            Assert.Equal(Visibility.Visible, host.Field<Button>("EmptyClearFilter").Visibility);
            host.Call("ClearDoneBtn_Click", host, new RoutedEventArgs());
            host.CompleteFocus();
            Assert.False(tasks[0].IsDone);
            Assert.Equal(4, tasks.Count);
            host.Call("ClearSmart_Click", host, new RoutedEventArgs());
            Assert.Equal(2, host.ClearCandidates().Count);
        });
    }

    [Fact]
    public void ListScopedCompletionSkipsAncestorAndMixedGroups()
    {
        using var sandbox = new SandboxScope(); Seed();
        TestWindow.With((host, tasks) =>
        {
            host.UseSmartList(new(Search: "travel"));
            Assert.Empty(host.ClearCandidates());
            Assert.Equal("travel", host.Field<TextBlock>("FocusTaskTitle").Text);
            host.CompleteFocus();
            Assert.False(tasks[0].IsDone);
            Assert.True(tasks[1].IsDone);
            Assert.Same(tasks[1], Assert.Single(host.ClearCandidates()));
            host.UndoFocus();
            Assert.False(tasks[1].IsDone);
            host.UseSmartList(new(TodoStatusFilter.Active, Search: "travel"));
            Assert.Empty(host.ClearCandidates());
        });
    }

    [Fact]
    public void RunningFocusIsPreservedButCannotCompleteOutsideNewScope()
    {
        using var sandbox = new SandboxScope(); Seed();
        TestWindow.With((host, tasks) =>
        {
            host.ToggleFocusTimer();
            host.UseSmartList(new(Search: "travel"));
            Assert.Equal("other", host.Field<TextBlock>("FocusTaskTitle").Text);
            Assert.Contains("清单外", host.Field<TextBlock>("FocusMeta").Text);
            Assert.False(host.Field<Button>("FocusDoneBtn").IsEnabled);
            host.CompleteFocus();
            Assert.False(tasks[0].IsDone);
            host.StopFocusTimer();
            Assert.Equal("travel", host.Field<TextBlock>("FocusTaskTitle").Text);
        });
    }

    [Fact]
    public void QueryScopesMatchNodesIncludingTomorrow()
    {
        using var sandbox = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "ancestor", Children = [new() { Text = "next day", DueAt = DateTime.Today.AddDays(1) }] }]);
        TestWindow.With((host, tasks) =>
        {
            host.UseSmartList(new(Quick: TodoQuickFilter.Tomorrow));
            host.CompleteFocus();
            Assert.False(tasks[0].IsDone);
            Assert.True(tasks[0].Children[0].IsDone);
        });
    }
}

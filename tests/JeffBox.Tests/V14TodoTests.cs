using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

internal static class TestWindow
{
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    internal static T Field<T>(this object target, string field) =>
        (T)target.GetType().GetField(field, Flags)!.GetValue(target)!;
    internal static void Set(this object target, string field, object? value) =>
        target.GetType().GetField(field, Flags)!.SetValue(target, value);
    internal static object? Call(this object target, string method, params object?[] args) =>
        target.GetType().GetMethod(method, Flags)!.Invoke(target, args);

    internal static void With(Action<MainWindow, ObservableCollection<TodoViewModel>> test)
    {
        WpfStaHost.Run(() =>
        {
            var w = new MainWindow { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
            Application.Current.MainWindow = w;
            new WindowInteropHelper(w).EnsureHandle();
            try { test(w, w.Field<ObservableCollection<TodoViewModel>>("_all")); }
            finally
            {
                while (ThemeDialog.TryHandleEscape()) { }
                w.Set("_suppressSaveOnClose", true);
                w.Set("_forceExit", true);
                w.Set("_mdCloseConfirmed", true);
                w.Close();
                WpfStaHost.Pump();
            }
        });
    }
}

public class V14TodoTests
{
    [Fact]
    public void ClearDone_PreservesMixedSubtreesAndReviewIncludesPendingDescendant()
    {
        using var sb = new SandboxScope();
        var task = new TodoItem { Text = "root", IsDone = true, Children =
            [new() { Text = "child", DueAt = DateTime.Today.AddDays(1), Remind = true }] };
        TodoStorage.Save([task, new TodoItem { Text = "complete", IsDone = true }]);
        TestWindow.With((w, all) =>
        {
            w.Call("ClearDoneBtn_Click", w, new RoutedEventArgs());
            w.CommitPendingUndo();
            Assert.Equal(task.Id, Assert.Single(all).Id);
            var saved = Assert.Single(TodoStorage.Load());
            Assert.True(Assert.Single(saved.Children).Remind);
            Assert.Contains("child", TodoQuery.BuildReviewMarkdown([saved], DateTime.Now, false));
            Assert.Equal("complete", Assert.Single(w.DeletedTasks()).Task.Text);
        });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(15)]
    [InlineData(30)]
    [InlineData(60)]
    public void Snooze_IsIndependentOfAdvanceDueAndNextCycle(int minutes)
    {
        using var sb = new SandboxScope();
        var now = DateTime.Today.AddHours(9);
        var due = now.AddMinutes(minutes);
        TodoStorage.Save([new TodoItem { Text = "reminder", Remind = true, DueAt = due,
            RemindAdvanceMinutes = minutes, Recurrence = TodoRecurrence.Daily }]);
        TestWindow.With((w, all) =>
        {
            var current = all.Single();
            w.SnoozeTaskBy(current, now.AddMinutes(15));
            w.FlushTodoOnClose();
            var reloaded = Assert.Single(TodoStorage.Load());
            Assert.False(TodoQuery.IsReminderDue(reloaded, now.AddMinutes(14)));
            Assert.True(TodoQuery.IsReminderDue(reloaded, now.AddMinutes(15)));
            Assert.Equal(due, reloaded.DueAt);
            Assert.Equal(now.AddMinutes(15), TodoQuery.ComputeNextReminderWake([reloaded], new HashSet<Guid>(), now, false));
            var next = TodoQuery.CreateNextOccurrence(reloaded, now.Date);
            Assert.Null(next.SnoozedUntil);
            Assert.Equal(minutes, next.RemindAdvanceMinutes);
            Assert.Equal(due.TimeOfDay, next.DueAt!.Value.TimeOfDay);
        });
    }

    [Fact]
    public void MetadataOnlyEdit_CanBeUndoneWithoutDuplicatingTheNextCycle()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "daily", Recurrence = TodoRecurrence.Daily, DueAt = DateTime.Today }]);
        TestWindow.With((w, all) =>
        {
            var first = all.Single();
            first.IsDone = true;
            var next = all.Single(t => !t.IsDone);
            next.Priority = 3;
            first.IsDone = false;
            Assert.Single(all);
            w.UndoPendingDelete();
            first.IsDone = true;
            Assert.Equal(2, all.Count);
            Assert.Equal(next.Id, first.Item.SpawnedNextId);
            Assert.Equal(3, all.Single(t => !t.IsDone).Priority);
        });
    }

    [Fact]
    public void FailedDeletionCommit_KeepsImages_AndTrashCanRestoreAfterRestart()
    {
        using var sb = new SandboxScope();
        var item = new TodoItem { Text = "photo" };
        var photo = Attachments.AddCopyBytes(item.Id, [3, 4], ".png")!;
        item.Details = $"![]({photo})";
        TodoStorage.Save([item]);
        TestWindow.With((w, all) =>
        {
            using (File.Open(sb.PathInData("todos.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                w.DeleteWithUndo([all.Single()]);
                w.CommitPendingUndo();
                Assert.NotNull(Attachments.GetPath(item.Id, photo));
                Assert.False(w.TryHandleExternalQuitRequest(false));
            }
            w.CommitPendingUndo();
            Assert.Empty(TodoStorage.Load());
            Assert.Null(Attachments.GetPath(item.Id, photo));
            Assert.Single(w.DeletedTasks());
        });
        TestWindow.With((w, all) =>
        {
            var record = Assert.Single(w.DeletedTasks());
            Assert.True(w.RestoreDeletedTask(record));
            Assert.Equal(item.Id, Assert.Single(all).Id);
            Assert.Equal(item.Id, Assert.Single(TodoStorage.Load()).Id);
            Assert.NotNull(Attachments.GetPath(item.Id, photo));
            Assert.Empty(w.DeletedTasks());
        });
    }

    [Fact]
    public void UndoAfterReparenting_DoesNotExceedDepthLimit()
    {
        using var sb = new SandboxScope();
        var root = new TodoItem { Text = "parent", Children = [new() { Text = "child" }] };
        var chain = new TodoItem { Text = "chain" };
        var node = chain;
        for (int i = 1; i < 15; i++)
        {
            node.Children.Add(new TodoItem { Text = $"item {i}" });
            node = node.Children[0];
        }
        TodoStorage.Save([root, chain]);
        TestWindow.With((w, all) =>
        {
            w.DeleteWithUndo([all[0].Children[0]]);
            w.MoveTaskTo(all[0], all[1].Flatten().Last());
            w.UndoPendingDelete();
            var nodes = all.SelectMany(t => t.Flatten()).ToList();
            Assert.Equal(17, nodes.Count);
            Assert.True(nodes.All(t => t.Level < MainWindow.MaxTodoDepth));
        });
    }

    [Fact]
    public void CheckedSubtaskCreatedWithParentHasCompletionTimestamp()
    {
        using var sb = new SandboxScope();
        TestWindow.With((w, all) =>
        {
            var draft = new TodoViewModel(new TodoItem { Text = "finished child" }) { IsDone = true };
            w.Field<ObservableCollection<TodoViewModel>>("_newSubs").Add(draft);
            ((TextBox)w.FindName("InputBox")).Text = "parent";
            w.Call("AddTodo");
            var child = Assert.Single(Assert.Single(all).Children);
            Assert.Equal(draft.CompletedAt, child.CompletedAt);
            Assert.Contains("finished child", TodoQuery.BuildReviewMarkdown([all.Single().Item], DateTime.Now, false));
        });
    }
}

using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;

namespace JeffBox.Tests;

public class TodoQueryTests
{
    static readonly DateTime Now = new(2026, 11, 26, 14, 0, 0); // Thursday

    static TodoItem Make(
        string text,
        string details = "",
        bool isDone = false,
        int priority = 0,
        DateTime? dueAt = null,
        DateTime? createdAt = null,
        params TodoItem[] children)
    {
        return new TodoItem
        {
            Text = text,
            Details = details,
            IsDone = isDone,
            Priority = priority,
            DueAt = dueAt,
            CreatedAt = createdAt ?? Now.AddHours(-1),
            Children = children.ToList(),
        };
    }

    [Fact]
    public void StatusAndTreeMatching_IncludesRootWhenDescendantMatches()
    {
        var activeWithDoneSub = Make("Parent active", isDone: false, children:
            Make("Child done", isDone: true));
        var doneWithActiveSub = Make("Parent done", isDone: true, children:
            Make("Child active", isDone: false));
        var pureDone = Make("Pure done", isDone: true);

        var all = new[] { activeWithDoneSub, doneWithActiveSub, pureDone };

        var activeRes = TodoQuery.Apply(all, new TodoQueryOptions(TodoStatusFilter.Active), Now);
        Assert.Equal(2, activeRes.Count);
        Assert.Contains(activeWithDoneSub, activeRes);
        Assert.Contains(doneWithActiveSub, activeRes);

        var doneRes = TodoQuery.Apply(all, new TodoQueryOptions(TodoStatusFilter.Done), Now);
        Assert.Equal(3, doneRes.Count);

        var stats = TodoQuery.CountStats(all, TodoQuickFilter.None, null, Now);
        Assert.Equal(3, stats.All);
        Assert.Equal(activeRes.Count, stats.Active);
        Assert.Equal(doneRes.Count, stats.Done);
        Assert.Equal(3, stats.RootTotal);
        Assert.Equal(2, stats.RootDone);
    }

    [Fact]
    public void Search_MatchesTitleAndDetails_CaseInsensitiveAcrossTree()
    {
        var hitTitle = Make("Buy Milk", details: "store");
        var hitDetails = Make("Weekly review", details: "Prepare Q4 BUDGET slides");
        var hitChild = Make("Project", children: Make("Fix crash", details: "stack trace"));
        var miss = Make("Walk dog", details: "park");

        var items = new[] { hitTitle, hitDetails, hitChild, miss };

        var byTitle = TodoQuery.Apply(items, new TodoQueryOptions(Search: "milk"), Now);
        Assert.Equal(new[] { hitTitle }, byTitle);

        var byDetails = TodoQuery.Apply(items, new TodoQueryOptions(Search: "budget"), Now);
        Assert.Equal(new[] { hitDetails }, byDetails);

        var byChild = TodoQuery.Apply(items, new TodoQueryOptions(Search: "CRASH"), Now);
        Assert.Equal(new[] { hitChild }, byChild);
    }

    [Fact]
    public void QuickFilters_TodayAndOverdue_RespectStatusAndTime()
    {
        var dueEarlierToday = Make("Earlier today", dueAt: Now.AddHours(-2)); // today AND overdue
        var dueLaterToday = Make("Later today", dueAt: Now.AddHours(3));     // today, not overdue
        var dueYesterday = Make("Yesterday", dueAt: Now.AddDays(-1));        // overdue, not today
        var doneOverdue = Make("Done overdue", isDone: true, dueAt: Now.AddDays(-2));
        var dueTomorrow = Make("Tomorrow", dueAt: Now.AddDays(1));

        var items = new[] { dueEarlierToday, dueLaterToday, dueYesterday, doneOverdue, dueTomorrow };

        var todayRes = TodoQuery.Apply(items, new TodoQueryOptions(TodoStatusFilter.All, TodoQuickFilter.Today), Now);
        Assert.Equal(new[] { dueEarlierToday, dueLaterToday }, todayRes);

        var overdueRes = TodoQuery.Apply(items, new TodoQueryOptions(TodoStatusFilter.All, TodoQuickFilter.Overdue), Now);
        Assert.Equal(new[] { dueEarlierToday, dueYesterday }, overdueRes);

        var doneToday = TodoQuery.Apply(items, new TodoQueryOptions(TodoStatusFilter.Done, TodoQuickFilter.Today), Now);
        Assert.Empty(doneToday);
    }

    [Fact]
    public void CombinedFilters_RequireSameNodeToMatchAllPredicates()
    {
        // Parent matches search ("report") but is done; child is active & due today without "report".
        var mismatch = Make("Annual report", isDone: true, children:
            Make("Subtask", isDone: false, dueAt: Now.AddHours(1)));

        var match = Make("Wrapper", isDone: true, children:
            Make("Write report", isDone: false, dueAt: Now.AddHours(1)));

        var res = TodoQuery.Apply(
            new[] { mismatch, match },
            new TodoQueryOptions(TodoStatusFilter.Active, TodoQuickFilter.Today, "report"),
            Now);

        Assert.Equal(new[] { match }, res);
    }

    [Fact]
    public void Sorting_SupportsManualPriorityDueAtAndCreatedAt()
    {
        var a = Make("A", priority: 1, dueAt: Now.AddDays(3), createdAt: Now.AddDays(-3));
        var b = Make("B", priority: 3, dueAt: null, createdAt: Now.AddDays(-1));
        var c = Make("C", priority: 3, dueAt: Now.AddDays(1), createdAt: Now.AddDays(-2));
        var d = Make("D", priority: 0, dueAt: Now.AddDays(2), createdAt: Now);

        var items = new[] { a, b, c, d };

        Assert.Equal(new[] { a, b, c, d }, TodoQuery.Apply(items, new TodoQueryOptions(Sort: TodoSortMode.Manual), Now));
        Assert.Equal(new[] { c, b, a, d }, TodoQuery.Apply(items, new TodoQueryOptions(Sort: TodoSortMode.Priority), Now));
        Assert.Equal(new[] { c, d, a, b }, TodoQuery.Apply(items, new TodoQueryOptions(Sort: TodoSortMode.DueAt), Now));
        Assert.Equal(new[] { d, b, c, a }, TodoQuery.Apply(items, new TodoQueryOptions(Sort: TodoSortMode.CreatedAt), Now));
    }

    [Fact]
    public void Recurrence_ComputesNextDueAcrossAllPatterns()
    {
        var thu = new DateTime(2026, 11, 26, 9, 30, 0); // Thursday
        var fri = new DateTime(2026, 11, 27, 9, 30, 0); // Friday
        var jan31 = new DateTime(2026, 1, 31, 8, 0, 0);

        Assert.Equal(thu.AddDays(1), TodoQuery.ComputeNextDue(thu, TodoRecurrence.Daily, thu.Date));
        Assert.Equal(new DateTime(2026, 11, 30, 9, 30, 0), TodoQuery.ComputeNextDue(fri, TodoRecurrence.Workdays, fri.Date));
        Assert.Equal(thu.AddDays(7), TodoQuery.ComputeNextDue(thu, TodoRecurrence.Weekly, thu.Date));
        Assert.Equal(new DateTime(2026, 2, 28, 8, 0, 0), TodoQuery.ComputeNextDue(jan31, TodoRecurrence.Monthly, jan31.Date));

        // Past-due daily task completed today advances to tomorrow with same time of day
        var oldDaily = new DateTime(2026, 11, 20, 18, 15, 0);
        Assert.Equal(new DateTime(2026, 11, 27, 18, 15, 0), TodoQuery.ComputeNextDue(oldDaily, TodoRecurrence.Daily, thu.Date));
    }

    [Fact]
    public void CreateNextOccurrence_ResetsDoneStateAndChildren()
    {
        var completed = new TodoItem
        {
            Text = "Standup",
            Details = "Notes",
            IsDone = true,
            CompletedAt = Now,
            Priority = 2,
            DueAt = Now,
            Remind = true,
            Recurrence = TodoRecurrence.Workdays,
            RecurrenceSpawned = true,
            Children = new List<TodoItem>
            {
                new() { Text = "Check PRs", IsDone = true, CompletedAt = Now },
            },
        };

        var next = TodoQuery.CreateNextOccurrence(completed, Now.Date);
        Assert.NotEqual(completed.Id, next.Id);
        Assert.Equal("Standup", next.Text);
        Assert.Equal("Notes", next.Details);
        Assert.False(next.IsDone);
        Assert.Null(next.CompletedAt);
        Assert.Equal(2, next.Priority);
        Assert.True(next.Remind);
        Assert.Equal(TodoRecurrence.Workdays, next.Recurrence);
        Assert.False(next.RecurrenceSpawned);
        Assert.Equal(new DateTime(2026, 11, 27, 14, 0, 0), next.DueAt);
        Assert.Single(next.Children);
        Assert.False(next.Children[0].IsDone);
        Assert.Null(next.Children[0].CompletedAt);
    }

    [Fact]
    public void TodoItemJson_BackwardCompatibleWithLegacyJsonWithoutRecurrence()
    {
        const string legacyJson = """
            [
              {
                "Id": "11111111-1111-1111-1111-111111111111",
                "Text": "Old Task",
                "Details": "",
                "IsDone": false,
                "Priority": 1
              }
            ]
            """;

        var items = JsonSerializer.Deserialize(legacyJson, TodoJsonContext.Default.ListTodoItem);
        Assert.NotNull(items);
        Assert.Single(items!);
        Assert.Equal(TodoRecurrence.None, items![0].Recurrence);
        Assert.False(items[0].RecurrenceSpawned);

        var roundTrip = JsonSerializer.Serialize(items, TodoJsonContext.Default.ListTodoItem);
        Assert.DoesNotContain("Recurrence", roundTrip);

        items[0].Recurrence = TodoRecurrence.Weekly;
        var withRec = JsonSerializer.Serialize(items, TodoJsonContext.Default.ListTodoItem);
        var loaded = JsonSerializer.Deserialize(withRec, TodoJsonContext.Default.ListTodoItem);
        Assert.Equal(TodoRecurrence.Weekly, loaded![0].Recurrence);
    }

    [Fact]
    public void TodoViewModel_EmptyTextNotifiesUi_AndResetUnhooksChildren_AndRefreshLocaleKeepsImageName()
    {
        var childItem = new TodoItem { Text = "Child" };
        var rootItem = new TodoItem
        {
            Text = "Root",
            Details = "Look ![img](pic.png)",
            Children = new List<TodoItem> { childItem },
        };
        var vm = new TodoViewModel(rootItem);

        var changedProps = new List<string?>();
        vm.PropertyChanged += (_, e) => changedProps.Add(e.PropertyName);

        vm.Text = "   ";
        Assert.Equal("Root", vm.Text);
        Assert.Contains(nameof(TodoViewModel.Text), changedProps);

        // FirstImageName stays cached across RefreshLocale
        Assert.Equal("pic.png", vm.FirstImageName);
        vm.RefreshLocale();
        Assert.Equal("pic.png", vm.FirstImageName);

        // Children.Clear (Reset) unhooks child PropertyChanged
        var childVm = vm.Children[0];
        int mutatedCount = 0;
        vm.Mutated += () => mutatedCount++;
        vm.Children.Clear();
        Assert.Equal(1, mutatedCount);
        childVm.IsDone = true;
        Assert.Equal(1, mutatedCount);
    }

    [Fact]
    public void Converters_HandleUnsetValueAndNullSafely()
    {
        var indent = new LevelIndentConverter();
        var scale = new LevelScaleConverter();
        var nullVis = new NullToCollapsedConverter();

        Assert.Equal(new Thickness(0), indent.Convert(DependencyProperty.UnsetValue, typeof(Thickness), null!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(new Thickness(0), indent.Convert(null!, typeof(Thickness), null!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(1.0, scale.Convert(DependencyProperty.UnsetValue, typeof(double), null!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Collapsed, nullVis.Convert(DependencyProperty.UnsetValue, typeof(Visibility), null!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Collapsed, nullVis.Convert(null!, typeof(Visibility), null!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Visible, nullVis.Convert("ok", typeof(Visibility), null!, System.Globalization.CultureInfo.InvariantCulture));
    }
}

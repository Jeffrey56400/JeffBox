using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;

namespace JeffBox.Tests;

public class TimelineWindowTests
{
    static T Part<T>(MainWindow win, string name) where T : FrameworkElement => Assert.IsAssignableFrom<T>(win.FindName(name));

    static void Press(MainWindow win, string name)
    {
        var b = Part<Button>(win, name);
        Assert.True(b.IsVisible, name);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WpfStaHost.Pump();
    }

    static void WithTimeline(Action<MainWindow, ListBox> check, string language = "zh", bool small = false)
    {
        using var sb = new SandboxScope();
        new AppSettings { FirstRunGuideShown = true, TodoTimelineView = true, Language = language }.Save();
        TodoStorage.Save([
            new TodoItem { Text = "Today", DueAt = DateTime.Today.AddHours(13), Details = "description" },
            new TodoItem { Text = "Later", DueAt = DateTime.Today.AddDays(7).AddHours(11) },
            new TodoItem { Text = "No date" }
        ]);
        TestWindow.With((host, _) =>
        {
            host.Width = small ? host.MinWidth : 800;
            host.Height = small ? host.MinHeight : 680;
            host.Show();
            WpfStaHost.Pump();
            check(host, Part<ListBox>(host, "TimelineList"));
        });
    }

    [Fact]
    public void Views_RestoreNavigationAndLeaveOnlyOneVisible()
    {
        WithTimeline((host, list) =>
        {
            Assert.True(list.IsVisible);
            Assert.False(Part<ListBox>(host, "ListItems").IsVisible);
            Assert.False(Part<Grid>(host, "CalendarPanel").IsVisible);
            Press(host, "TimelineNextWeek");
            Assert.Equal(DateTime.Today.AddDays(7), host.Field<DateTime>("_timelineDate"));
            Assert.Equal("Later", list.Items.OfType<TimelineRow>().First().Task.Text);
            Press(host, "CalendarViewBtn");
            Assert.False(list.IsVisible);
            Assert.True(Part<Grid>(host, "CalendarPanel").IsVisible);
            Assert.Equal(DateTime.Today.AddDays(7), host.Field<DateTime?>("_calSelected"));
            Assert.True(AppSettings.Load().TodoCalendarView);
            Assert.False(AppSettings.Load().TodoTimelineView);
            Press(host, "TimelineViewBtn");
            Assert.True(list.IsVisible);
            Assert.Equal(DateTime.Today.AddDays(7), host.Field<DateTime>("_timelineDate"));
            Assert.True(AppSettings.Load().TodoTimelineView);
            Assert.False(AppSettings.Load().TodoCalendarView);
            Press(host, "TimelineToday");
            Assert.Equal(DateTime.Today, host.Field<DateTime>("_timelineDate"));
            Press(host, "TimelineViewBtn");
            Assert.False(list.IsVisible);
            Assert.True(Part<ListBox>(host, "ListItems").IsVisible);
            Assert.True(Part<Grid>(host, "ListToolbar").IsVisible);
            Assert.False(AppSettings.Load().TodoTimelineView);
        });
    }

    [Fact]
    public void QuickAdd_SchedulesSelectedDateWithoutMovingUnscheduledTasksOrLosingDrafts()
    {
        WithTimeline((host, list) =>
        {
            var input = Part<TextBox>(host, "InputBox");
            input.Text = "14:35 Check the slides";
            Press(host, "TimelineNextWeek");
            Press(host, "TimelineAdd");
            Assert.Equal("14:35 Check the slides", input.Text);
            Press(host, "AddBtn");
            var row = list.Items.OfType<TimelineRow>().Single(r => r.Task.Text == "Check the slides");
            Assert.Equal(DateTime.Today.AddDays(7).AddHours(14).AddMinutes(35), row.Task.DueAt);
            Assert.False(row.Task.Remind);
            input.Text = "Backlog";
            Press(host, "AddBtn");
            Assert.Null(list.Items.OfType<TimelineRow>().Single(r => r.Task.Text == "Backlog").Task.DueAt);
            input.Text = "tomorrow 11:45 Command";
            Press(host, "AddBtn");
            Assert.Equal(DateTime.Today.AddDays(1), host.Field<DateTime>("_timelineDate"));
            Assert.True(list.Items.OfType<TimelineRow>().Single(r => r.Task.Text == "Command").Task.Remind);
        });
    }

    [Fact]
    public void Timeline_EditingCompletionFocusTimerAndUndoAllUseTheOriginalTask()
    {
        WithTimeline((host, list) =>
        {
            var task = list.Items.OfType<TimelineRow>().First().Task;
            var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            var open = Descendant<Button>(item, "OpenTimelineTask");
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WpfStaHost.Pump();
            Assert.Same(task, host.Field<TodoViewModel>("_detailVm"));
            host.Call("CloseDetail");
            WpfStaHost.Pump();
            host.Call("StartFocus", task);
            WpfStaHost.Pump();
            Assert.True(list.Items.OfType<TimelineRow>().Single(r => r.Task == task).Timing);
            var refreshed = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            Descendant<CheckBox>(refreshed, "TimelineCheck").IsChecked = true;
            WpfStaHost.Pump();
            Assert.True(task.IsDone);
            Assert.False(list.Items.OfType<TimelineRow>().Single(r => r.Task == task).Timing);
            host.UndoFocus();
            WpfStaHost.Pump();
            Assert.False(task.IsDone);
            task.DueAt = DateTime.Today.AddDays(2);
            WpfStaHost.Pump();
            Assert.DoesNotContain(list.Items.OfType<TimelineRow>(), r => r.Task == task);
            Assert.Contains(list.Items.OfType<TimelineRow>(), r => r.Task.Text == "No date");
        });
    }

    [Theory]
    [InlineData("zh")]
    [InlineData("en")]
    public void BothLanguages_FitAtMinimumWindowAndTodayFollowsMidnight(string language)
    {
        WithTimeline((host, list) =>
        {
            var days = Part<ItemsControl>(host, "TimelineDates");
            Assert.Equal(7, days.Items.Count);
            Assert.True(list.ActualHeight >= 96, $"Usable day list height {list.ActualHeight}");
            var actions = Part<StackPanel>(host, "AgendaActions");
            var title = Part<TextBlock>(host, "HeaderTitleTb");
            Assert.True(title.TranslatePoint(new Point(), host).X + title.ActualWidth <= actions.TranslatePoint(new Point(), host).X + 1);
            host.Set("_timelineDate", DateTime.Today.AddDays(-1));
            host.Set("_timelineToday", DateTime.Today.AddDays(-1));
            host.Call("RefreshViewsIfDateOrOverdueChanged");
            host.Call("RefreshTimeline");
            WpfStaHost.Pump();
            Assert.Equal(DateTime.Today, host.Field<DateTime>("_timelineDate"));
            Press(host, "TimelineNextWeek");
            host.Set("_timelineToday", DateTime.Today.AddDays(-1));
            host.Call("RefreshTimeline");
            Assert.Equal(DateTime.Today.AddDays(7), host.Field<DateTime>("_timelineDate"));
        }, language, small: true);
    }

    [Fact]
    public void LongTimeline_UsesVirtualizationAndKeepsTheSelectedRowAfterChecking()
    {
        using var sandbox = new SandboxScope();
        new AppSettings { FirstRunGuideShown = true, TodoTimelineView = true }.Save();
        TodoStorage.Save(Enumerable.Range(0, 400).Select(i => new TodoItem
        {
            Text = $"Task {i}", DueAt = DateTime.Today.AddMinutes(i)
        }).ToList());
        TestWindow.With((host, _) =>
        {
            host.Show();
            WpfStaHost.Pump();
            var list = Part<ListBox>(host, "TimelineList");
            Assert.Equal(400, list.Items.Count);
            Assert.Null(list.ItemContainerGenerator.ContainerFromIndex(370));
            list.SelectedIndex = 220;
            list.ScrollIntoView(list.SelectedItem);
            WpfStaHost.Pump();
            var row = Assert.IsType<TimelineRow>(list.SelectedItem);
            var first = list.ItemsSource;
            host.Call("RenderFocus");
            WpfStaHost.Pump();
            Assert.Same(first, list.ItemsSource);
            row.Task.IsDone = true;
            WpfStaHost.Pump();
            Assert.Same(row.Task, Assert.IsType<TimelineRow>(list.SelectedItem).Task);
            var visible = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(220));
            double y = visible.TranslatePoint(new Point(), list).Y;
            Assert.True(y + visible.ActualHeight > 0 && y < list.ActualHeight, $"Row moved offscreen to {y}");
            Assert.True(Enumerable.Range(0, 400).Count(i => list.ItemContainerGenerator.ContainerFromIndex(i) != null) < 50);
        });
    }

    [Fact]
    public void Timeline_WhenHiddenDefersRefreshUntilShownAgain()
    {
        WithTimeline((host, list) =>
        {
            var row = list.Items.OfType<TimelineRow>().First();
            host.SwitchLaunchCommand.Execute(null);
            WpfStaHost.Pump();
            var source = list.ItemsSource;
            host.SwitchTodoCommand.Execute(null);
            WpfStaHost.Pump();
            Assert.Same(source, list.ItemsSource);
            host.SwitchLaunchCommand.Execute(null);
            WpfStaHost.Pump();
            row.Task.DueAt = DateTime.Today.AddDays(20);
            WpfStaHost.Pump();
            Assert.Same(source, list.ItemsSource);
            host.SwitchTodoCommand.Execute(null);
            WpfStaHost.Pump();
            Assert.DoesNotContain(list.Items.OfType<TimelineRow>(), r => r.Task == row.Task);
        });
    }

    [Fact]
    public void FromSearch_ScheduledSubtaskRevealsItsOwnDateAndOriginalParent()
    {
        WithTimeline((host, list) =>
        {
            var parent = list.Items.OfType<TimelineRow>().Single(r => r.Task.Text == "No date").Task;
            var child = parent.AddChild(new TodoItem { Text = "Subtask", DueAt = DateTime.Today.AddDays(3).AddHours(15) });
            host.Call("RevealTask", child);
            WpfStaHost.Pump();
            Assert.Same(child, host.Field<TodoViewModel>("_detailVm"));
            Assert.Equal(DateTime.Today.AddDays(3), host.Field<DateTime>("_timelineDate"));
            var row = list.Items.OfType<TimelineRow>().Single(r => r.Task == child);
            Assert.Contains("No date", row.Description);
            host.Call("CloseDetail");
        });
    }

    static T Descendant<T>(DependencyObject obj, string name) where T : FrameworkElement
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(obj);
        while (queue.TryDequeue(out var child))
        {
            if (child is T found && found.Name == name) return found;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(child); i++) queue.Enqueue(VisualTreeHelper.GetChild(child, i));
        }
        throw new InvalidOperationException(name);
    }
}

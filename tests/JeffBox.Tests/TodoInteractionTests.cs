using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBox = System.Windows.Controls.TextBox;

namespace JeffBox.Tests;

public class TodoInteractionTests
{
    static readonly byte[] MinimalPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    static void RunWpfAsync(Func<Task> work)
    {
        Dispatcher? d = null;
        WpfStaHost.Run(() => d = Dispatcher.CurrentDispatcher);
        d!.InvokeAsync(work).Task.Unwrap().GetAwaiter().GetResult();
    }

    static MainWindow CreateShownTodoWindow()
    {
        var win = new MainWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
        };
        Application.Current.MainWindow = win;
        win.Show();
        WpfStaHost.Pump();
        return win;
    }

    static void CleanupWindow(MainWindow win)
    {
        while (ThemeDialog.TryHandleEscape()) { }
        SetField(win, "_suppressSaveOnClose", true);
        SetField(win, "_forceExit", true);
        SetField(win, "_mdCloseConfirmed", true);
        win.StopTodoTimers();
        if (win.IsLoaded)
            win.Close();
        TodoStorage.ResetForTests();
        AppSettings.ResetCurrentForTests();
        WpfStaHost.Pump();
    }

    static T GetField<T>(object target, string name)
    {
        var f = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (T)f.GetValue(target)!;
    }

    static T? GetFieldOrNull<T>(object target, string name) where T : class
    {
        var f = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
        return f.GetValue(target) as T;
    }

    static void SetField(object target, string name, object? value)
    {
        var f = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
        f.SetValue(target, value);
    }

    static object? Invoke(object target, string method, params object?[] args)
    {
        var m = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!;
        return m.Invoke(target, args);
    }

    static KeyEventArgs MakeKeyArgs(Key key, UIElement source, RoutedEvent? routedEvent = null)
    {
        var presentationSource = PresentationSource.FromVisual(source)
            ?? throw new InvalidOperationException("Element has no PresentationSource");
        return new KeyEventArgs(Keyboard.PrimaryDevice, presentationSource, 0, key)
        {
            RoutedEvent = routedEvent ?? UIElement.PreviewKeyDownEvent,
            Source = source,
        };
    }

    static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed) yield return typed;
            foreach (var nested in FindVisualChildren<T>(child))
                yield return nested;
        }
    }

    static double RelativeLuminance(System.Windows.Media.Color c)
    {
        static double Lin(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    [Fact]
    public void AddTodo_CapturesDraftAttachmentsAndSubtasks_AndPersists()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var draftId = GetField<Guid>(win, "_newDraftId");
                var storedImg = Attachments.AddCopyBytes(draftId, MinimalPng, ".png");
                Assert.NotNull(storedImg);

                var inputBox = (TextBox)win.FindName("InputBox");
                var detailsBox = (TextBox)win.FindName("NewDetailsBox");
                var newSubs = GetField<System.Collections.ObjectModel.ObservableCollection<TodoViewModel>>(win, "_newSubs");
                var newDatePicker = (DateField)win.FindName("NewDatePicker");
                var newRemind = (CheckBox)win.FindName("NewRemindToggle");
                var addBtn = (Button)win.FindName("AddBtn");

                SetField(win, "_newPriority", 2);
                SetField(win, "_newRecurrence", TodoRecurrence.Daily);
                inputBox.Text = "Ship release";
                detailsBox.Text = $"Check ![shot]({storedImg})";
                newDatePicker.SelectedDate = DateTime.Today.AddDays(1);
                Invoke(win, "UpdateNewRemindEnabled");
                newRemind.IsChecked = true;
                newSubs.Add(new TodoViewModel(new TodoItem { Text = "Verify notes" }));

                addBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();

                var all = GetField<System.Collections.ObjectModel.ObservableCollection<TodoViewModel>>(win, "_all");
                Assert.Single(all);
                var created = all[0];
                Assert.Equal(draftId, created.Id);
                Assert.Equal("Ship release", created.Text);
                Assert.Equal(2, created.Priority);
                Assert.True(created.Remind);
                Assert.Equal(TodoRecurrence.Daily, created.Recurrence);
                Assert.Single(created.Children);
                Assert.Equal("Verify notes", created.Children[0].Text);
                Assert.NotNull(Attachments.GetPath(created.Id, storedImg!));

                Assert.NotEqual(draftId, GetField<Guid>(win, "_newDraftId"));
                Assert.Equal("", inputBox.Text);
                Assert.Empty(newSubs);

                win.FlushTodoOnClose();
                var loaded = TodoStorage.Load();
                Assert.Single(loaded);
                Assert.Equal("Ship release", loaded[0].Text);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void DeleteWithUndo_RollbackPreservesAttachments_CommitDeletesThem()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var item = new TodoItem { Text = "Task to delete" };
                var img = Attachments.AddCopyBytes(item.Id, MinimalPng, ".png")!;
                item.Details = $"![img]({img})";
                var vm = new TodoViewModel(item);
                Invoke(win, "Attach", vm);
                var all = GetField<System.Collections.ObjectModel.ObservableCollection<TodoViewModel>>(win, "_all");
                all.Add(vm);
                Invoke(win, "ApplyFilter");

                Invoke(win, "DeleteWithUndo", new object[] { new[] { vm } });
                WpfStaHost.Pump();

                Assert.Empty(all);
                var undoToast = (Border)win.FindName("UndoToast");
                var undoTimer = GetField<DispatcherTimer>(win, "_undoTimer");
                Assert.Equal(Visibility.Visible, undoToast.Visibility);
                Assert.True(undoTimer.IsEnabled);
                Assert.NotNull(Attachments.GetPath(item.Id, img));

                // Rollback within 5s window
                var undoBtn = (Button)win.FindName("UndoBtn");
                undoBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();

                Assert.Single(all);
                Assert.Equal(Visibility.Collapsed, undoToast.Visibility);
                Assert.False(undoTimer.IsEnabled);
                Assert.NotNull(Attachments.GetPath(item.Id, img));

                // Delete again and commit
                Invoke(win, "DeleteWithUndo", new object[] { new[] { vm } });
                var dismissBtn = (Button)win.FindName("UndoDismissBtn");
                dismissBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();

                Assert.Empty(all);
                Assert.Equal(Visibility.Collapsed, undoToast.Visibility);
                Assert.False(undoTimer.IsEnabled);
                Assert.Null(Attachments.GetPath(item.Id, img));
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void Recurrence_CompletingSpawnsNextOccurrenceAndCopiesAttachments()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var parentItem = new TodoItem
                {
                    Text = "Daily Standup",
                    DueAt = DateTime.Today.AddHours(9),
                    Remind = true,
                    Recurrence = TodoRecurrence.Daily,
                };
                var parentImg = Attachments.AddCopyBytes(parentItem.Id, MinimalPng, ".png")!;
                parentItem.Details = $"Board ![b]({parentImg})";

                var childItem = new TodoItem { Text = "Check metrics", IsDone = true };
                var childImg = Attachments.AddCopyBytes(childItem.Id, MinimalPng, ".png")!;
                childItem.Details = $"Chart ![c]({childImg})";
                parentItem.Children.Add(childItem);

                var vm = new TodoViewModel(parentItem);
                Invoke(win, "Attach", vm);
                var all = GetField<System.Collections.ObjectModel.ObservableCollection<TodoViewModel>>(win, "_all");
                all.Add(vm);
                Invoke(win, "ApplyFilter");

                vm.IsDone = true;
                WpfStaHost.Pump();

                Assert.Equal(2, all.Count);
                Assert.True(vm.Item.RecurrenceSpawned);
                var next = all.First(v => v.Id != vm.Id);
                Assert.False(next.IsDone);
                Assert.False(next.Item.RecurrenceSpawned);
                Assert.Equal(DateTime.Today.AddDays(1).AddHours(9), next.DueAt);
                Assert.NotNull(next.FirstImageName);
                Assert.NotNull(Attachments.GetPath(next.Id, next.FirstImageName!));

                Assert.Single(next.Children);
                var nextChild = next.Children[0];
                Assert.False(nextChild.IsDone);
                Assert.NotNull(nextChild.FirstImageName);
                Assert.NotNull(Attachments.GetPath(nextChild.Id, nextChild.FirstImageName!));

                // Toggling back and forth should not leave a duplicate next to the original
                vm.IsDone = false;
                vm.IsDone = true;
                Assert.Equal(2, all.Count);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void Recurrence_UncheckRemovesSpawnedNext_AndAllowsSpawnAfterItWasDeleted()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var item = new TodoItem
                {
                    Text = "Daily Standup",
                    DueAt = DateTime.Today.AddHours(9),
                    Recurrence = TodoRecurrence.Daily,
                };
                var vm = new TodoViewModel(item);
                Invoke(win, "Attach", vm);
                var all = GetField<System.Collections.ObjectModel.ObservableCollection<TodoViewModel>>(win, "_all");
                all.Add(vm);

                vm.IsDone = true;
                var spawned = all.Single(v => v.Id != vm.Id);
                Assert.True(vm.Item.RecurrenceSpawned);

                vm.IsDone = false;
                Assert.False(vm.Item.RecurrenceSpawned);
                Assert.DoesNotContain(all, v => v.Id == spawned.Id);
                Assert.Single(all);

                vm.IsDone = true;
                Assert.Equal(2, all.Count);
                var respawned = all.Single(v => v.Id != vm.Id);
                Assert.NotEqual(spawned.Id, respawned.Id);

                Invoke(win, "DeleteWithUndo", new object[] { new[] { respawned } });
                var dismissBtn = (Button)win.FindName("UndoDismissBtn");
                dismissBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                Assert.Single(all);

                vm.IsDone = false;
                vm.IsDone = true;
                Assert.Equal(2, all.Count);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void MoveTaskTo_And_ReorderSibling_UpdateHierarchyAndResetSort()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var a = new TodoViewModel(new TodoItem { Text = "A", Priority = 1 });
                var b = new TodoViewModel(new TodoItem { Text = "B", Priority = 2 });
                var c = new TodoViewModel(new TodoItem { Text = "C", Priority = 3 });
                var all = GetField<System.Collections.ObjectModel.ObservableCollection<TodoViewModel>>(win, "_all");
                foreach (var v in new[] { a, b, c })
                {
                    Invoke(win, "Attach", v);
                    all.Add(v);
                }
                Invoke(win, "ApplyFilter");

                // Move B under A
                Invoke(win, "MoveTaskTo", b, a);
                Assert.Equal(2, all.Count);
                Assert.Single(a.Children);
                var movedB = a.Children[0];
                Assert.Equal(b.Id, movedB.Id);
                Assert.Equal(1, movedB.Level);
                Assert.Same(a, movedB.Parent);

                // Moving A into its own child must be ignored
                Invoke(win, "MoveTaskTo", a, movedB);
                Assert.Equal(2, all.Count);

                // Promote back to root
                Invoke(win, "MoveTaskTo", movedB, null);
                Assert.Equal(3, all.Count);
                Assert.Empty(a.Children);
                var rootB = all.First(x => x.Id == b.Id);
                Assert.Equal(0, rootB.Level);

                // Switch sort to Priority then drag-reorder siblings -> resets to Manual
                var sortCombo = (ComboBox)win.FindName("SortCombo");
                sortCombo.SelectedIndex = 1; // Priority
                WpfStaHost.Pump();
                Assert.Equal(TodoSortMode.Priority, GetField<TodoSortMode>(win, "_sortMode"));

                Invoke(win, "ReorderSibling", all[0], all[2], false);
                Assert.Equal(TodoSortMode.Manual, GetField<TodoSortMode>(win, "_sortMode"));
                Assert.Equal(0, sortCombo.SelectedIndex);
                Assert.Equal("manual", AppSettings.Current.TodoSort);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void CloseDetail_CommitsEdits_DropdownEscPreservesDetail_AndFocusReturnsToTask()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var task1 = new TodoViewModel(new TodoItem { Text = "First Task", Details = "Old" });
                var task2 = new TodoViewModel(new TodoItem { Text = "Second Task" });
                var all = GetField<System.Collections.ObjectModel.ObservableCollection<TodoViewModel>>(win, "_all");
                Invoke(win, "Attach", task1);
                Invoke(win, "Attach", task2);
                all.Add(task1);
                all.Add(task2);
                Invoke(win, "ApplyFilter");
                WpfStaHost.Pump();

                // InputBox Down arrow moves focus to first list item
                var inputBox = (TextBox)win.FindName("InputBox");
                var listItems = (System.Windows.Controls.ListBox)win.FindName("ListItems");
                inputBox.Focus();
                WpfStaHost.Pump();
                var downArgs = MakeKeyArgs(Key.Down, inputBox);
                Assert.True((bool)Invoke(win, "TryHandleTodoKey", downArgs)!);
                Assert.Equal(0, listItems.SelectedIndex);

                // Expanding NewDetailsPanel then Esc collapses it first
                var detailsToggleBtn = (Button)win.FindName("DetailsToggleBtn");
                var newDetailsPanel = (Border)win.FindName("NewDetailsPanel");
                detailsToggleBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(Visibility.Visible, newDetailsPanel.Visibility);
                var newDetailsBox = (TextBox)win.FindName("NewDetailsBox");
                newDetailsBox.Focus();
                WpfStaHost.Pump();
                var escNewArgs = MakeKeyArgs(Key.Escape, newDetailsBox);
                Assert.True((bool)Invoke(win, "TryHandleTodoKey", escNewArgs)!);
                Assert.Equal(Visibility.Collapsed, newDetailsPanel.Visibility);
                Assert.True(inputBox.IsKeyboardFocusWithin);

                // Open detail for task1 and edit without moving focus
                Invoke(win, "OpenDetail", task1);
                WpfStaHost.Pump();
                var detailOverlay = (Grid)win.FindName("DetailOverlay");
                var detailTitle = (TextBox)win.FindName("DetailTitleBox");
                var detailNotes = (TextBox)win.FindName("DetailNotesBox");
                var hourCombo = (ComboBox)win.FindName("HourCombo");
                var dueDatePicker = (DateField)win.FindName("DueDatePicker");
                Assert.Equal(Visibility.Visible, detailOverlay.Visibility);

                detailTitle.Text = "Committed Title";
                detailNotes.Text = "Committed Notes";

                // Open ComboBox dropdown -> Esc closes dropdown without closing DetailOverlay
                hourCombo.IsDropDownOpen = true;
                var escDropArgs = MakeKeyArgs(Key.Escape, hourCombo);
                Assert.True((bool)Invoke(win, "TryHandleDetailKey", escDropArgs)!);
                Assert.False(hourCombo.IsDropDownOpen);
                Assert.Equal(Visibility.Visible, detailOverlay.Visibility);

                // Open DateField popup -> Esc closes popup without closing DetailOverlay
                var calPopup = (Popup)dueDatePicker.FindName("CalPopup");
                calPopup.IsOpen = true;
                var escCalArgs = MakeKeyArgs(Key.Escape, dueDatePicker);
                Assert.True((bool)Invoke(win, "TryHandleDetailKey", escCalArgs)!);
                Assert.False(calPopup.IsOpen);
                Assert.Equal(Visibility.Visible, detailOverlay.Visibility);

                // Esc with no dropdown open closes DetailOverlay, commits LostFocus bindings, and restores focus to task1
                var escDetailArgs = MakeKeyArgs(Key.Escape, detailTitle);
                Assert.True((bool)Invoke(win, "TryHandleDetailKey", escDetailArgs)!);
                Assert.Equal(Visibility.Collapsed, detailOverlay.Visibility);
                Assert.Equal("Committed Title", task1.Text);
                Assert.Equal("Committed Notes", task1.Details);
                var container = (ListBoxItem)listItems.ItemContainerGenerator.ContainerFromItem(task1);
                Assert.True(container.IsKeyboardFocusWithin);

                // OpenMoveOverlay -> Esc closes and returns focus to task1
                Invoke(win, "OpenMoveOverlay", task1);
                WpfStaHost.Pump();
                var moveSearch = (TextBox)win.FindName("MoveSearchBox");
                var escMoveArgs = MakeKeyArgs(Key.Escape, moveSearch);
                Assert.True((bool)Invoke(win, "TryHandleDetailKey", escMoveArgs)!);
                Assert.Equal(Visibility.Collapsed, ((Grid)win.FindName("MoveOverlay")).Visibility);
                Assert.True(container.IsKeyboardFocusWithin);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void Calendar_InlineCreateAndCheck_AndTaskDayBrighterInBothThemes()
    {
        using var sb = new SandboxScope();
        var prevTheme = Theme.Current;
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var calBtn = (Button)win.FindName("CalendarViewBtn");
                calBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();

                Assert.True(GetField<bool>(win, "_calMode"));
                Assert.True(AppSettings.Current.TodoCalendarView);

                var calTaskList = (StackPanel)win.FindName("CalTaskList");
                var newOnDayBtn = FindVisualChildren<Button>(calTaskList).First();
                Assert.True(newOnDayBtn.Focusable);
                newOnDayBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();

                var quickBox = FindVisualChildren<TextBox>(calTaskList).First();
                quickBox.Text = "Calendar Item";
                quickBox.RaiseEvent(MakeKeyArgs(Key.Enter, quickBox, UIElement.KeyDownEvent));
                WpfStaHost.Pump();

                var all = GetField<System.Collections.ObjectModel.ObservableCollection<TodoViewModel>>(win, "_all");
                Assert.Single(all);
                Assert.Equal("Calendar Item", all[0].Text);
                Assert.Equal(DateTime.Today.AddHours(9), all[0].DueAt);

                var miniCheck = FindVisualChildren<CheckBox>(calTaskList).First();
                Assert.True(miniCheck.Focusable);
                miniCheck.IsChecked = true;
                WpfStaHost.Pump();
                Assert.True(all[0].IsDone);

                // Verify calendar visual hierarchy in both Light and Dark themes
                var calCells = GetField<Dictionary<DateTime, Border>>(win, "_calCells");
                var emptyDay = calCells.Keys.First(d => d != DateTime.Today);
                foreach (var mode in new[] { Theme.Light, Theme.Dark })
                {
                    Theme.Apply(mode);
                    WpfStaHost.Pump();
                    var taskLum = RelativeLuminance(((SolidColorBrush)calCells[DateTime.Today].Background).Color);
                    var emptyLum = RelativeLuminance(((SolidColorBrush)calCells[emptyDay].Background).Color);
                    Assert.True(taskLum > emptyLum, $"Expected task day luminance ({taskLum:F4}) > empty day ({emptyLum:F4}) in {mode} theme");
                }
            }
            finally
            {
                Theme.Apply(prevTheme);
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void Reminders_Scheduling_MinimizedFallback_AndSnooze()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var timer = GetField<DispatcherTimer>(win, "_reminderTimer");
                var notified = GetField<HashSet<Guid>>(win, "_notified");
                Assert.False(timer.IsEnabled);
                Assert.Null(win.ComputeNextReminderWake(DateTime.Now, windowVisible: true));

                // Task with DueAt but Remind=false stops timer when hidden/minimized
                var passive = new TodoViewModel(new TodoItem
                {
                    Text = "Passive due",
                    DueAt = DateTime.Today.AddDays(1).AddHours(9),
                    Remind = false,
                });
                Invoke(win, "Attach", passive);
                var all = GetField<System.Collections.ObjectModel.ObservableCollection<TodoViewModel>>(win, "_all");
                all.Add(passive);
                Invoke(win, "RescheduleReminderTimer");
                Assert.True(timer.IsEnabled);

                win.WindowState = WindowState.Minimized;
                WpfStaHost.Pump();
                Assert.False(timer.IsEnabled);

                // Due reminder while Minimized must NOT show in-app banner (must treat as invisible -> tray)
                var dueTask = new TodoViewModel(new TodoItem
                {
                    Text = "Minimized Reminder",
                    DueAt = DateTime.Now.AddMinutes(-2),
                    Remind = true,
                });
                Invoke(win, "Attach", dueTask);
                all.Add(dueTask);
                Invoke(win, "CheckReminders");
                var bannerHost = (Grid)win.FindName("BannerHost");
                Assert.NotEqual(Visibility.Visible, bannerHost.Visibility);
                Assert.Contains(dueTask.Id, notified);
                Assert.NotNull(GetFieldOrNull<Action>(win, "_trayBalloonClick"));

                // Clicking tray balloon restores window, opens detail for that task, and allows snoozing
                Invoke(win, "OnTrayBalloonClicked");
                WpfStaHost.Pump();
                Assert.Equal(WindowState.Normal, win.WindowState);
                var detailOverlay = (Grid)win.FindName("DetailOverlay");
                Assert.Equal(Visibility.Visible, detailOverlay.Visibility);
                Assert.Same(dueTask, GetFieldOrNull<TodoViewModel>(win, "_detailVm"));
                var snoozePanel = (StackPanel)win.FindName("DetailSnoozePanel");
                Assert.Equal(Visibility.Visible, snoozePanel.Visibility);
                var snooze15 = (Button)win.FindName("DetailSnooze15mBtn");
                snooze15.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(dueTask.Item.SnoozedUntil > DateTime.Now.AddMinutes(10));
                Assert.DoesNotContain(dueTask.Id, notified);
                Assert.True(timer.IsEnabled);
                Invoke(win, "CloseDetail");

                // Banner trigger when visible & snooze via banner
                dueTask.DueAt = DateTime.Now.AddSeconds(-5);
                Invoke(win, "CheckReminders");
                Assert.Equal(Visibility.Visible, bannerHost.Visibility);
                Assert.Contains(dueTask.Id, notified);

                var bannerSnooze1h = (Button)win.FindName("BannerSnooze1hBtn");
                bannerSnooze1h.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(dueTask.Item.SnoozedUntil > DateTime.Now.AddMinutes(50));
                Assert.DoesNotContain(dueTask.Id, notified);

                // Two reminders due together: show the first, keep the second, reveal it after dismiss
                var alpha = new TodoViewModel(new TodoItem
                {
                    Text = "Alpha due",
                    DueAt = DateTime.Now.AddMinutes(-3),
                    Remind = true,
                });
                var beta = new TodoViewModel(new TodoItem
                {
                    Text = "Beta due",
                    DueAt = DateTime.Now.AddMinutes(-1),
                    Remind = true,
                });
                Invoke(win, "Attach", alpha);
                Invoke(win, "Attach", beta);
                all.Add(alpha);
                all.Add(beta);
                Invoke(win, "CheckReminders");

                var bannerMsg = (TextBlock)win.FindName("BannerMsg");
                Assert.Equal(Visibility.Visible, bannerHost.Visibility);
                Assert.Contains("Alpha due", bannerMsg.Text);
                Assert.Contains(alpha.Id, notified);
                Assert.Contains(beta.Id, notified);

                Invoke(win, "HideBanner");
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Visible, bannerHost.Visibility);
                Assert.Contains("Beta due", bannerMsg.Text);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void Reminders_OpeningWindow_ShowsQueuedTrayReminders()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var all = GetField<System.Collections.ObjectModel.ObservableCollection<TodoViewModel>>(win, "_all");
                var alpha = new TodoViewModel(new TodoItem
                {
                    Text = "Alpha due",
                    DueAt = DateTime.Now.AddMinutes(-3),
                    Remind = true,
                });
                var beta = new TodoViewModel(new TodoItem
                {
                    Text = "Beta due",
                    DueAt = DateTime.Now.AddMinutes(-1),
                    Remind = true,
                });
                Invoke(win, "Attach", alpha);
                Invoke(win, "Attach", beta);
                all.Add(alpha);
                all.Add(beta);

                win.WindowState = WindowState.Minimized;
                WpfStaHost.Pump();
                Invoke(win, "CheckReminders");

                var bannerHost = (Grid)win.FindName("BannerHost");
                Assert.NotEqual(Visibility.Visible, bannerHost.Visibility);

                win.WindowState = WindowState.Normal;
                WpfStaHost.Pump();

                var bannerMsg = (TextBlock)win.FindName("BannerMsg");
                Assert.Equal(Visibility.Visible, bannerHost.Visibility);
                Assert.Contains("Alpha due", bannerMsg.Text);

                Invoke(win, "HideBanner");
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Visible, bannerHost.Visibility);
                Assert.Contains("Beta due", bannerMsg.Text);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void Reminders_ViewButton_OpensTheBannerTask_NotTheQueuedOne()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var all = GetField<System.Collections.ObjectModel.ObservableCollection<TodoViewModel>>(win, "_all");
                var alpha = new TodoViewModel(new TodoItem
                {
                    Text = "Alpha due",
                    DueAt = DateTime.Now.AddMinutes(-3),
                    Remind = true,
                });
                var beta = new TodoViewModel(new TodoItem
                {
                    Text = "Beta due",
                    DueAt = DateTime.Now.AddMinutes(-1),
                    Remind = true,
                });
                Invoke(win, "Attach", alpha);
                Invoke(win, "Attach", beta);
                all.Add(alpha);
                all.Add(beta);
                Invoke(win, "CheckReminders");

                var viewBtn = (Button)win.FindName("BannerViewBtn");
                viewBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();

                var detail = (Grid)win.FindName("DetailOverlay");
                Assert.Equal(Visibility.Visible, detail.Visibility);
                Assert.Same(alpha, GetFieldOrNull<TodoViewModel>(win, "_detailVm"));

                var bannerMsg = (TextBlock)win.FindName("BannerMsg");
                var bannerHost = (Grid)win.FindName("BannerHost");
                Assert.Equal(Visibility.Visible, bannerHost.Visibility);
                Assert.Contains("Beta due", bannerMsg.Text);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void Detail_OffGridMinute_StaysExactWhenHourChanges()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var due = DateTime.Today.AddHours(10).AddMinutes(17);
                var vm = new TodoViewModel(new TodoItem
                {
                    Text = "Off grid",
                    DueAt = due,
                    Remind = true,
                });
                Invoke(win, "Attach", vm);
                var all = GetField<System.Collections.ObjectModel.ObservableCollection<TodoViewModel>>(win, "_all");
                all.Add(vm);
                Invoke(win, "OpenDetail", vm);

                var minCombo = (ComboBox)win.FindName("MinCombo");
                Assert.Equal("17", minCombo.SelectedItem as string);

                var hourCombo = (ComboBox)win.FindName("HourCombo");
                hourCombo.SelectedIndex = 11;

                Assert.NotNull(vm.DueAt);
                Assert.Equal(11, vm.DueAt!.Value.Hour);
                Assert.Equal(17, vm.DueAt.Value.Minute);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void SaveBitmapTo_DetectsBlankAndRecoversFakeTransparentRgb()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var id = Guid.NewGuid();

                // 1) All-white image -> blank=true
                var whiteBytes = new byte[4 * 4 * 3];
                Array.Fill<byte>(whiteBytes, 255);
                var whiteBmp = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Rgb24, null, whiteBytes, 4 * 3);
                var (wName, wBlank) = ((string? Name, bool Blank))Invoke(win, "SaveBitmapTo", id, whiteBmp)!;
                Assert.NotNull(wName);
                Assert.True(wBlank);

                // 2) All-transparent image -> blank=true
                var zeroBmp = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, new byte[4 * 4 * 4], 4 * 4);
                var (zName, zBlank) = ((string? Name, bool Blank))Invoke(win, "SaveBitmapTo", id, zeroBmp)!;
                Assert.NotNull(zName);
                Assert.True(zBlank);

                // 3) Fake-transparent DIB (alpha=0 everywhere, RGB non-zero) -> recovered & blank=false
                var fakeBuf = new byte[4 * 4 * 4];
                for (int i = 0; i < fakeBuf.Length; i += 4)
                {
                    fakeBuf[i] = 200;     // B
                    fakeBuf[i + 1] = 40;  // G
                    fakeBuf[i + 2] = 20;  // R
                    fakeBuf[i + 3] = 0;   // A=0
                }
                var fakeBmp = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, fakeBuf, 4 * 4);
                var (fName, fBlank) = ((string? Name, bool Blank))Invoke(win, "SaveBitmapTo", id, fakeBmp)!;
                Assert.NotNull(fName);
                Assert.False(fBlank);

                // 4) Normal opaque colored image -> blank=false
                var okBuf = new byte[4 * 4 * 4];
                for (int i = 0; i < okBuf.Length; i += 4)
                {
                    okBuf[i] = 50; okBuf[i + 1] = 120; okBuf[i + 2] = 10; okBuf[i + 3] = 255;
                }
                var okBmp = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, okBuf, 4 * 4);
                var (oName, oBlank) = ((string? Name, bool Blank))Invoke(win, "SaveBitmapTo", id, okBmp)!;
                Assert.NotNull(oName);
                Assert.False(oBlank);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void ViewStatePersistence_SubtaskCollapseCompat_Accessibility_PromptGuard_AndStopTimers()
    {
        using var sb = new SandboxScope();

        // Backward compatibility for TodoItem.IsCollapsed
        const string legacyJson = """[{"Id":"11111111-1111-1111-1111-111111111111","Text":"Legacy","Children":[{"Id":"22222222-2222-2222-2222-222222222222","Text":"Sub"}]}]""";
        var legacyItems = JsonSerializer.Deserialize(legacyJson, TodoJsonContext.Default.ListTodoItem)!;
        Assert.False(legacyItems[0].IsCollapsed);
        Assert.True(new TodoViewModel(legacyItems[0]).IsExpanded);

        RunWpfAsync(async () =>
        {
            var win1 = CreateShownTodoWindow();
            try
            {
                // Accessibility checks
                var todoCheckStyle = (Style)win1.FindResource("TodoCheck");
                var miniCheckStyle = (Style)win1.FindResource("MiniCheck");
                var filterChipStyle = (Style)win1.FindResource("FilterChipToggle");
                Assert.DoesNotContain(todoCheckStyle.Setters.OfType<Setter>(), s => s.Property == UIElement.FocusableProperty && Equals(s.Value, false));
                Assert.DoesNotContain(filterChipStyle.Setters.OfType<Setter>(), s => s.Property == UIElement.FocusableProperty && Equals(s.Value, false));
                Assert.True(((Control)win1.FindName("QuickTodayBtn")).Focusable);
                Assert.NotNull(((Control)win1.FindName("QuickTodayBtn")).FocusVisualStyle);
                Assert.NotNull(todoCheckStyle.Setters.OfType<Setter>().FirstOrDefault(s => s.Property == FrameworkElement.FocusVisualStyleProperty));
                Assert.NotNull(miniCheckStyle.BasedOn);

                Assert.Equal(KeyboardNavigationMode.Cycle,
                    KeyboardNavigation.GetTabNavigation((Grid)win1.FindName("DetailOverlay")));
                Assert.Equal(KeyboardNavigationMode.Cycle,
                    KeyboardNavigation.GetTabNavigation((Grid)win1.FindName("MoveOverlay")));

                // Visual theme checks in Dark mode: themed Popup/Toast + border, light image wrap, readable done text
                var prevTheme = Theme.Current;
                try
                {
                    Theme.Apply(Theme.Dark);
                    WpfStaHost.Pump();
                    var previewCard = (Border)win1.FindName("PreviewPopupCard");
                    var undoToast = (Border)win1.FindName("UndoToast");
                    var imageWrap = (Border)win1.FindName("PreviewImageWrap");
                    Assert.True(previewCard.BorderThickness.Left > 0);
                    Assert.True(undoToast.BorderThickness.Left > 0);
                    Assert.Equal(Theme.Color("Card", Theme.Dark), ((SolidColorBrush)previewCard.Background).Color);
                    Assert.Equal(Theme.Color("Card", Theme.Dark), ((SolidColorBrush)undoToast.Background).Color);
                    Assert.True(RelativeLuminance(((SolidColorBrush)imageWrap.Background).Color) > 0.8);
                }
                finally
                {
                    Theme.Apply(prevTheme);
                }

                // Persist filter, sort, calendar, and subtask collapse state
                ((System.Windows.Controls.RadioButton)win1.FindName("FilterActive")).IsChecked = true;
                ((ToggleButton)win1.FindName("QuickTodayBtn")).IsChecked = true;
                ((ComboBox)win1.FindName("SortCombo")).SelectedIndex = 2; // DueAt
                ((Button)win1.FindName("CalendarViewBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                var parentItem = new TodoItem
                {
                    Text = "Parent",
                    Children = [new TodoItem { Text = "Child" }],
                };
                var parentVm = new TodoViewModel(parentItem);
                Invoke(win1, "Attach", parentVm);
                GetField<System.Collections.ObjectModel.ObservableCollection<TodoViewModel>>(win1, "_all").Add(parentVm);
                parentVm.IsExpanded = false;
                win1.FlushTodoOnClose();
                WpfStaHost.Pump();

                // PromptAddSubtaskAsync reentrancy + safe handling when parent deleted while dialog is open
                var promptTask1 = (Task)Invoke(win1, "PromptAddSubtaskAsync", parentVm)!;
                Assert.True(ThemeDialog.IsOpen);
                var promptTask2 = (Task)Invoke(win1, "PromptAddSubtaskAsync", parentVm)!;
                await promptTask2;

                // Delete parent while prompt1 is open and simulate confirming the prompt
                GetField<System.Collections.ObjectModel.ObservableCollection<TodoViewModel>>(win1, "_all").Remove(parentVm);
                var rootGrid = (Grid)win1.Content;
                var promptOverlay = rootGrid.Children.OfType<Grid>().Last();
                var promptBox = FindVisualChildren<TextBox>(promptOverlay).First();
                promptBox.Text = "Ghost Sub";
                var okBtn = FindVisualChildren<Button>(promptOverlay).First(b => b.IsEnabled && Equals(b.Content, Loc.Get("Ok")));
                okBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await promptTask1;
                Assert.Single(parentVm.Children); // no crash & no ghost child added to deleted node
            }
            finally
            {
                CleanupWindow(win1);
            }

            // Reopen MainWindow and verify persisted view state & collapse state
            var win2 = CreateShownTodoWindow();
            try
            {
                Assert.True(((System.Windows.Controls.RadioButton)win2.FindName("FilterActive")).IsChecked);
                Assert.True(((ToggleButton)win2.FindName("QuickTodayBtn")).IsChecked);
                Assert.Equal(2, ((ComboBox)win2.FindName("SortCombo")).SelectedIndex);
                Assert.True(GetField<bool>(win2, "_calMode"));

                var all2 = GetField<System.Collections.ObjectModel.ObservableCollection<TodoViewModel>>(win2, "_all");
                Assert.Single(all2);
                Assert.False(all2[0].IsExpanded);

                // StopTodoTimers stops all 5 timers and disposes _previewCts
                GetField<DispatcherTimer>(win2, "_reminderTimer").Start();
                GetField<DispatcherTimer>(win2, "_bannerTimer").Start();
                GetField<DispatcherTimer>(win2, "_hoverTimer").Start();
                GetField<DispatcherTimer>(win2, "_popupCloseTimer").Start();
                GetField<DispatcherTimer>(win2, "_undoTimer").Start();
                SetField(win2, "_previewCts", new CancellationTokenSource());

                win2.StopTodoTimers();

                Assert.False(GetField<DispatcherTimer>(win2, "_reminderTimer").IsEnabled);
                Assert.False(GetField<DispatcherTimer>(win2, "_bannerTimer").IsEnabled);
                Assert.False(GetField<DispatcherTimer>(win2, "_hoverTimer").IsEnabled);
                Assert.False(GetField<DispatcherTimer>(win2, "_popupCloseTimer").IsEnabled);
                Assert.False(GetField<DispatcherTimer>(win2, "_undoTimer").IsEnabled);
                Assert.Null(GetFieldOrNull<CancellationTokenSource>(win2, "_previewCts"));
            }
            finally
            {
                CleanupWindow(win2);
            }
        });
    }
}

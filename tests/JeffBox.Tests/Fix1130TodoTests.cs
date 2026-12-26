using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

using Clipboard = JeffBox.Tests.TestClipboard;

namespace JeffBox.Tests;

/// <summary>
/// 发布前审计（20261130）第三轮待办核心逻辑的回归测试。
/// 沿用 TodoInteractionTests 的写法：WpfStaHost.Run + Pump、SandboxScope 隔离、反射调用私有成员。
/// </summary>
public class Fix1130TodoTests
{
    static readonly byte[] MinimalPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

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

    static ObservableCollection<TodoViewModel> AllOf(MainWindow win) =>
        GetField<ObservableCollection<TodoViewModel>>(win, "_all");

    static ObservableCollection<TodoViewModel> ViewOf(MainWindow win) =>
        GetField<ObservableCollection<TodoViewModel>>(win, "_view");

    static void AddTask(MainWindow win, TodoViewModel vm)
    {
        Invoke(win, "Attach", vm);
        AllOf(win).Add(vm);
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

    // ---------- 修复项 1：创建卡时/分下拉的数据源 ----------

    [Fact]
    public void NewCard_TimeCombos_ArePopulatedAndDefaultToNineOClock()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var hourCombo = (ComboBox)win.FindName("NewHourCombo");
                var minCombo = (ComboBox)win.FindName("NewMinCombo");

                Assert.Equal(24, hourCombo.Items.Count);
                Assert.Equal(12, minCombo.Items.Count);
                Assert.Equal(9, hourCombo.SelectedIndex);
                Assert.Equal("09", hourCombo.SelectedItem);
                Assert.Equal(0, minCombo.SelectedIndex);
                Assert.Equal("00", minCombo.SelectedItem);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void AddTodo_UsesTimeChosenInNewCardCombos_AndResetsToNineOClock()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var hourCombo = (ComboBox)win.FindName("NewHourCombo");
                var minCombo = (ComboBox)win.FindName("NewMinCombo");
                var newDatePicker = (DateField)win.FindName("NewDatePicker");
                var inputBox = (TextBox)win.FindName("InputBox");
                var addBtn = (Button)win.FindName("AddBtn");

                newDatePicker.SelectedDate = new DateTime(2026, 12, 24);
                hourCombo.SelectedIndex = 14; // 14
                minCombo.SelectedIndex = 7;    // 35
                inputBox.Text = "Dentist appointment";

                addBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();

                var created = Assert.Single(AllOf(win));
                Assert.Equal(new DateTime(2026, 12, 24, 14, 35, 0), created.DueAt);

                // 创建卡复位后仍默认 09:00，而不是空选中
                Assert.Equal(9, hourCombo.SelectedIndex);
                Assert.Equal(0, minCombo.SelectedIndex);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    // ---------- 修复项 10：日历模式下优先级/重复周期变化后刷新日历明细 ----------

    [Fact]
    public void CalendarDetail_ShowsUpdatedPriority_AfterChange()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var task = new TodoViewModel(new TodoItem { Text = "Rent", DueAt = DateTime.Today.AddHours(9) });
                AddTask(win, task);
                Invoke(win, "SetCalendarMode", true, false);
                Invoke(win, "SelectCalendarDay", DateTime.Today);
                WpfStaHost.Pump();

                var calList = (StackPanel)win.FindName("CalTaskList");
                string PriorityMeta(int p) => Loc.F("MetaPriorityFmt", Loc.PriorityName(p));
                Assert.Contains(CalMetaTexts(calList), t => t.EndsWith(PriorityMeta(0)));

                task.Priority = 3;
                Assert.Contains(CalMetaTexts(calList), t => t.EndsWith(PriorityMeta(3)));
                Assert.DoesNotContain(CalMetaTexts(calList), t => t.EndsWith(PriorityMeta(0)));
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    static IEnumerable<string> CalMetaTexts(StackPanel calList) =>
        calList.Children.OfType<Border>()
            .SelectMany(row => FindVisualChildren<System.Windows.Controls.TextBlock>(row))
            .Select(tb => tb.Text);

    // ---------- 修复项 3：撤回下一期时若下一期仍在 5 秒撤销窗口里，保留父任务标记 ----------

    [Fact]
    public void Retract_WhileNextOccurrenceIsPendingUndo_UndoesWithoutDuplicating()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var recurring = new TodoViewModel(new TodoItem
                {
                    Text = "Daily standup",
                    DueAt = DateTime.Today.AddHours(9),
                    Recurrence = TodoRecurrence.Daily,
                });
                AddTask(win, recurring);
                var all = AllOf(win);

                recurring.IsDone = true;
                var spawned = all.Single(v => v != recurring);

                // 删除下一期（撤销 toast 出现，仍在 5 秒窗口内）
                Invoke(win, "DeleteWithUndo", new object[] { new[] { spawned } });
                Assert.Single(all);

                // 窗口内取消勾选：下一期视作仍然存活
                recurring.IsDone = false;
                Assert.Single(all);

                // 点撤销：下一期原样复活
                ((Button)win.FindName("UndoBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                Assert.Equal(2, all.Count);
                Assert.Contains(all, v => v.Id == spawned.Id);

                // 再次勾选：不得再生成第二份
                recurring.IsDone = true;
                Assert.Equal(2, all.Count);
                Assert.Single(all, v => v.Id != recurring.Id);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void Retract_WhileNextOccurrenceIsPendingUndo_ThenCommit_AllowsRespawnOnNextCheck()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var recurring = new TodoViewModel(new TodoItem
                {
                    Text = "Daily standup",
                    DueAt = DateTime.Today.AddHours(9),
                    Recurrence = TodoRecurrence.Daily,
                });
                AddTask(win, recurring);
                var all = AllOf(win);

                recurring.IsDone = true;
                var spawned = all.Single(v => v != recurring);
                Invoke(win, "DeleteWithUndo", new object[] { new[] { spawned } });
                recurring.IsDone = false;

                // 撤销窗口过期提交：下一期彻底删除，父任务标记随之释放，再次勾选要能重新生成
                ((Button)win.FindName("UndoDismissBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                Assert.Single(all);

                recurring.IsDone = true;
                Assert.Equal(2, all.Count);
                var respawned = all.Single(v => v != recurring);
                Assert.NotEqual(spawned.Id, respawned.Id);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    // ---------- 修复项 4：旧版数据只有 RecurrenceSpawned 没有 SpawnedNextId 时，取消勾选不清标记 ----------

    [Fact]
    public void Retract_LegacySpawnedFlagWithoutNextId_KeepsFlag_AndNextCheckDoesNotDuplicate()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                // v1.0.x 勾选完成的重复任务：只有 RecurrenceSpawned=true、没有下一期 Id，旧版生成的下一期仍在列表里
                var legacy = new TodoViewModel(new TodoItem
                {
                    Text = "Monthly report",
                    DueAt = DateTime.Today.AddMonths(-1).AddHours(9),
                    Recurrence = TodoRecurrence.Monthly,
                    RecurrenceSpawned = true,
                    IsDone = true,
                });
                var oldNext = new TodoViewModel(new TodoItem
                {
                    Text = "Monthly report",
                    DueAt = DateTime.Today.AddHours(9),
                });
                AddTask(win, legacy);
                AddTask(win, oldNext);
                var all = AllOf(win);
                Assert.Equal(2, all.Count);

                // 升级后取消勾选再勾选：无从撤回的旧下一期保留，也不得再多生成一条
                legacy.IsDone = false;
                legacy.IsDone = true;
                Assert.Equal(2, all.Count);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    // ---------- 修复项 2：撤销删除时父任务已被移动，子任务要插回活的父对象 ----------

    [Fact]
    public void UndoDelete_AfterParentMovedUnderAnotherRoot_ReinsertsUnderLiveParent()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                // 通过 Item.Children 构造，VM 的 Parent/Level 才是正确的
                var parent = new TodoViewModel(new TodoItem
                {
                    Text = "P",
                    Children = { new TodoItem { Text = "C" } },
                });
                var child = parent.Children[0];
                var other = new TodoViewModel(new TodoItem { Text = "R" });
                AddTask(win, parent);
                AddTask(win, other);
                Invoke(win, "ApplyFilter");

                // 删除子任务（撤销 toast 出现），窗口内把父任务移到 R 下：P 的整棵子树 VM 被重建
                Invoke(win, "DeleteWithUndo", new object[] { new[] { child } });
                Assert.Empty(parent.Children);
                Invoke(win, "MoveTaskTo", parent, other);
                var liveParent = Assert.Single(other.Children);
                Assert.Equal(parent.Id, liveParent.Id);
                Assert.NotSame(parent, liveParent);

                ((Button)win.FindName("UndoBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();

                // 撤销后子任务必须挂在当前树上的活父对象，层级与界面都正确
                var liveChild = (TodoViewModel?)Invoke(win, "FindVmById", child.Id);
                Assert.NotNull(liveChild);
                Assert.Same(liveParent, liveChild!.Parent);
                Assert.Equal(2, liveChild.Level);
                Assert.Contains(liveParent.Children, x => x.Id == child.Id);
                Assert.Empty(parent.Children); // 不再插进已脱离树的旧 VM

                win.FlushTodoOnClose();
                var loadedR = TodoStorage.Load().Single(i => i.Id == other.Id);
                var loadedP = Assert.Single(loadedR.Children);
                Assert.Contains(loadedP.Children, i => i.Id == child.Id);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void UndoDelete_AfterParentPromotedToRoot_ReinsertsUnderLiveParentAtNewLevel()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var root = new TodoViewModel(new TodoItem
                {
                    Text = "R",
                    Children =
                    {
                        new TodoItem { Text = "P", Children = { new TodoItem { Text = "C" } } },
                    },
                });
                var parent = root.Children[0];
                var child = parent.Children[0];
                AddTask(win, root);

                Invoke(win, "DeleteWithUndo", new object[] { new[] { child } });
                Invoke(win, "MoveTaskTo", parent, null); // 提升为根任务
                var liveParent = Assert.Single(AllOf(win), v => v.Id == parent.Id);
                Assert.Equal(0, liveParent.Level);

                ((Button)win.FindName("UndoBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();

                var liveChild = (TodoViewModel?)Invoke(win, "FindVmById", child.Id);
                Assert.NotNull(liveChild);
                Assert.Same(liveParent, liveChild!.Parent);
                Assert.Equal(1, liveChild.Level);
                Assert.Contains(liveParent.Children, x => x.Id == child.Id);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    // ---------- 修复项 5：筛选/搜索状态下新建任务必须可见并被选中 ----------

    [Fact]
    public void AddTodo_WhileSearching_ClearsSearchSoNewTaskIsVisibleAndSelected()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var searchBox = (TextBox)win.FindName("SearchBox");
                searchBox.Text = "foo";
                WpfStaHost.Pump();
                Assert.Equal("foo", GetField<string>(win, "_searchQuery"));

                ((TextBox)win.FindName("InputBox")).Text = "bar 采购";
                ((Button)win.FindName("AddBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();

                var created = Assert.Single(AllOf(win));
                Assert.Equal("", searchBox.Text);
                Assert.Equal("", GetField<string>(win, "_searchQuery"));
                Assert.Contains(created, ViewOf(win));
                Assert.Same(created, ((ListBox)win.FindName("ListItems")).SelectedItem);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void AddTodo_UnderDoneAndTodayFilters_ResetsToAllSoNewTaskIsVisibleAndSelected()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                ((RadioButton)win.FindName("FilterDone")).IsChecked = true;
                var todayBtn = (System.Windows.Controls.Primitives.ToggleButton)win.FindName("QuickTodayBtn");
                todayBtn.IsChecked = true;
                WpfStaHost.Pump();
                Assert.Equal(TodoStatusFilter.Done, GetField<TodoStatusFilter>(win, "_filter"));
                Assert.Equal(TodoQuickFilter.Today, GetField<TodoQuickFilter>(win, "_quickFilter"));

                // 新任务未完成且没有截止日期：不命中「已完成」也不命中「今日」
                ((TextBox)win.FindName("InputBox")).Text = "zzz fresh";
                ((Button)win.FindName("AddBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();

                var created = Assert.Single(AllOf(win));
                Assert.Equal(TodoStatusFilter.All, GetField<TodoStatusFilter>(win, "_filter"));
                Assert.Equal(TodoQuickFilter.None, GetField<TodoQuickFilter>(win, "_quickFilter"));
                Assert.True(((RadioButton)win.FindName("FilterAll")).IsChecked);
                Assert.False(todayBtn.IsChecked);
                Assert.Contains(created, ViewOf(win));
                Assert.Same(created, ((ListBox)win.FindName("ListItems")).SelectedItem);
                Assert.Equal("all", AppSettings.Current.TodoFilter);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    // ---------- 修复项 9：生成下一期时只改写 Markdown 图片语法里的附件引用 ----------

    [Fact]
    public void SpawnNextOccurrence_RewritesOnlyImageReferences_NotPlainParenthesizedText()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var item = new TodoItem
                {
                    Text = "Weekly report",
                    DueAt = DateTime.Today.AddHours(9),
                    Recurrence = TodoRecurrence.Daily,
                };
                var img = Attachments.AddCopyBytes(item.Id, MinimalPng, ".png")!;
                // 既有图片语法，也有提到同一文件名的普通说明文字，还有一处指向不存在附件的图片语法
                item.Details = $"![shot]({img})\n\n旧稿见 ({img})，另见 ![alt]({img}) 与 ![missing](nope.png)";

                var vm = new TodoViewModel(item);
                AddTask(win, vm);
                vm.IsDone = true;
                var next = AllOf(win).Single(v => v != vm);

                var newImg = next.FirstImageName;
                Assert.NotNull(newImg);
                Assert.NotEqual(img, newImg);
                Assert.Equal(
                    $"![shot]({newImg})\n\n旧稿见 ({img})，另见 ![alt]({newImg}) 与 ![missing](nope.png)",
                    next.Details);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    // ---------- 修复项 6：每月重复任务保留原始锚日 ----------

    [Fact]
    public void MonthlyTask_CreatedOn31St_StaysOnAnchorDayAfterShortMonth()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var newDatePicker = (DateField)win.FindName("NewDatePicker");
                var newRecurrenceCombo = (ComboBox)win.FindName("NewRecurrenceCombo");
                Assert.Equal((int)TodoRecurrence.Monthly, newRecurrenceCombo.Items.Count - 1);
                newRecurrenceCombo.SelectedIndex = (int)TodoRecurrence.Monthly;
                newDatePicker.SelectedDate = new DateTime(2026, 1, 31);
                ((TextBox)win.FindName("InputBox")).Text = "Pay rent";
                ((Button)win.FindName("AddBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();

                var created = Assert.Single(AllOf(win));
                Assert.Equal(TodoRecurrence.Monthly, created.Recurrence);
                Assert.Equal(new DateTime(2026, 1, 31, 9, 0, 0), created.DueAt);

                // 1 月 31 日 → 2 月 28 日（钳制正确）→ 3 月 31 日（要回到锚日，而不是永久退化为 28 日）
                var feb = TodoQuery.CreateNextOccurrence(created.Item, new DateTime(2026, 1, 31));
                Assert.Equal(new DateTime(2026, 2, 28, 9, 0, 0), feb.DueAt);
                var mar = TodoQuery.CreateNextOccurrence(feb, new DateTime(2026, 2, 28));
                Assert.Equal(new DateTime(2026, 3, 31, 9, 0, 0), mar.DueAt);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void MonthlyTask_SetToMonthlyOnExistingDueDate_StaysOnAnchorDayAfterShortMonth()
    {
        var item = new TodoItem { Text = "Report", DueAt = new DateTime(2026, 1, 31, 9, 0, 0) };
        var vm = new TodoViewModel(item);

        vm.Recurrence = TodoRecurrence.Monthly; // 详情下拉/右键菜单设置重复周期

        var feb = TodoQuery.CreateNextOccurrence(item, new DateTime(2026, 1, 31));
        Assert.Equal(new DateTime(2026, 2, 28, 9, 0, 0), feb.DueAt);
        var mar = TodoQuery.CreateNextOccurrence(feb, new DateTime(2026, 2, 28));
        Assert.Equal(new DateTime(2026, 3, 31, 9, 0, 0), mar.DueAt);
    }

    static DateTime D(string iso) => DateTime.Parse(iso, System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("2026-01-31T09:00:00", 31, "2026-01-31", "2026-02-28T09:00:00")] // 短月钳制到月末
    [InlineData("2026-02-28T09:00:00", 31, "2026-02-28", "2026-03-31T09:00:00")] // 下一期回到锚日
    [InlineData("2026-01-29T09:00:00", 29, "2026-01-29", "2026-02-28T09:00:00")]
    [InlineData("2028-01-29T09:00:00", 29, "2028-01-29", "2028-02-29T09:00:00")] // 闰年
    [InlineData("2026-01-15T10:30:00", 15, "2026-03-20", "2026-04-15T10:30:00")] // 拖了两个月才完成
    [InlineData("2026-02-28T09:00:00", 0, "2026-02-28", "2026-03-28T09:00:00")]  // 旧数据无锚日：保持既有行为
    public void ComputeNextDue_Monthly_ByAnchorDay(string due, int anchorDay, string today, string expected)
    {
        Assert.Equal(D(expected), TodoQuery.ComputeNextDue(D(due), TodoRecurrence.Monthly, D(today), anchorDay));
    }

    [Fact]
    public void CreateNextOccurrence_InheritsMonthlyAnchor_AndDefaultAnchorIsNotSerialized()
    {
        var completed = new TodoItem
        {
            Text = "Rent",
            DueAt = new DateTime(2026, 1, 31, 9, 0, 0),
            Recurrence = TodoRecurrence.Monthly,
            MonthlyAnchorDay = 31,
            IsDone = true,
        };
        var feb = TodoQuery.CreateNextOccurrence(completed, new DateTime(2026, 1, 31));
        Assert.Equal(31, feb.MonthlyAnchorDay);
        Assert.Equal(new DateTime(2026, 3, 31, 9, 0, 0), TodoQuery.CreateNextOccurrence(feb, new DateTime(2026, 2, 28)).DueAt);

        // 锚日为默认值 0 时不写入 JSON，旧数据自然兼容
        var legacy = new TodoItem { Text = "legacy", Recurrence = TodoRecurrence.Monthly };
        Assert.DoesNotContain("MonthlyAnchorDay", JsonSerializer.Serialize(legacy, TodoJsonContext.Default.TodoItem));
        Assert.Contains("MonthlyAnchorDay", JsonSerializer.Serialize(completed, TodoJsonContext.Default.TodoItem));
    }

    // ---------- 修复项 11：日期时间显示格式显式传 IFormatProvider，不随系统区域变化 ----------

    [Fact]
    public void DueText_And_CreatedText_IgnoreCurrentCultureTimeSeparator()
    {
        var prevLang = Loc.Lang;
        var prevCulture = System.Globalization.CultureInfo.CurrentCulture;
        // 系统区域的时间分隔符为「.」（如 fi-FI），应用语言保持中/英
        var dotCulture = (System.Globalization.CultureInfo)System.Globalization.CultureInfo.InvariantCulture.Clone();
        dotCulture.DateTimeFormat.TimeSeparator = ".";
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = dotCulture;
            var later = new TodoViewModel(new TodoItem
            {
                Text = "later",
                DueAt = DateTime.Today.AddDays(2).AddHours(9).AddMinutes(5),
                CreatedAt = new DateTime(2026, 1, 2, 8, 7, 0),
            });
            var today = new TodoViewModel(new TodoItem { Text = "today", DueAt = DateTime.Today.AddHours(9) });
            var tomorrow = new TodoViewModel(new TodoItem { Text = "tomorrow", DueAt = DateTime.Today.AddDays(1).AddHours(10).AddMinutes(30) });

            foreach (var lang in new[] { "en", "zh" })
            {
                Loc.Init(lang);
                Assert.Contains("09:05", later.DueText);
                Assert.Contains("08:07", later.CreatedText);
                Assert.Contains("09:00", today.DueText);
                Assert.Contains("10:30", tomorrow.DueText);
            }
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = prevCulture;
            Loc.Init(prevLang);
        }
    }

    // ---------- 修复项 8：剪贴板图片写盘失败时不吞掉整个粘贴 ----------

    /// <summary>在附件根目录的位置放一个同名文件，让 Attachments 的写盘必然失败（模拟磁盘满/只读）</summary>
    static void BlockAttachmentsDir(SandboxScope sb)
    {
        CleanupAttachmentsDir(sb);
        File.WriteAllText(sb.PathInData("attachments"), "block");
    }

    static void CleanupAttachmentsDir(SandboxScope sb)
    {
        var p = sb.PathInData("attachments");
        if (File.Exists(p)) File.Delete(p);
        else if (Directory.Exists(p)) Directory.Delete(p, recursive: true);
    }

    [Fact]
    public void ClipboardPng_InsertsWhenWritable_ButAllowsDefaultPasteWhenSaveFails()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            var png = new MemoryStream(MinimalPng);
            try
            {
                Clipboard.SetData("PNG", png);
                WpfStaHost.Pump();
                var draftId = GetField<Guid>(win, "_newDraftId");

                // 对照：可写时正常插入
                var box = new TextBox { Text = "note" };
                Assert.True((bool)Invoke(win, "TryPasteClipboardImage", box, draftId)!);
                Assert.Contains("![", box.Text);
                Assert.Contains(".png)", box.Text);

                // 写盘失败：不吞掉粘贴（返回 false 放行默认行为），文本框原样
                BlockAttachmentsDir(sb);
                var blocked = new TextBox { Text = "note" };
                Assert.False((bool)Invoke(win, "TryPasteClipboardImage", blocked, draftId)!);
                Assert.Equal("note", blocked.Text);
            }
            finally
            {
                try { Clipboard.Clear(); } catch { }
                CleanupAttachmentsDir(sb);
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void ClipboardBitmap_AllowsDefaultPasteWhenSaveFails()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                Clipboard.SetImage(System.Windows.Media.Imaging.BitmapSource.Create(2, 2, 96, 96,
                    System.Windows.Media.PixelFormats.Bgra32, null, new byte[16], 8));
                WpfStaHost.Pump();
                var draftId = GetField<Guid>(win, "_newDraftId");

                var box = new TextBox { Text = "note" };
                Assert.True((bool)Invoke(win, "TryPasteClipboardImage", box, draftId)!);
                Assert.Contains(".png)", box.Text);

                BlockAttachmentsDir(sb);
                var blocked = new TextBox { Text = "note" };
                Assert.False((bool)Invoke(win, "TryPasteClipboardImage", blocked, draftId)!);
                Assert.Equal("note", blocked.Text);
            }
            finally
            {
                try { Clipboard.Clear(); } catch { }
                CleanupAttachmentsDir(sb);
                CleanupWindow(win);
            }
        });
    }

    // ---------- 修复项 12：三存储写盘失败时托盘警告一次（节流） ----------

    static void RaiseSaveFailed(Type storage, Exception ex)
    {
        var raise = storage.GetMethod("RaiseSaveFailed", BindingFlags.Static | BindingFlags.NonPublic)!;
        raise.Invoke(null, new object[] { ex });
    }

    static bool AnySubscriberTargets(MainWindow win, params Type[] storages) =>
        storages.SelectMany(s => (s.GetField("SaveFailed", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null) as Delegate)
            ?.GetInvocationList() ?? [])
        .Any(d => ReferenceEquals(d.Target, win));

    [Fact]
    public void StorageSaveFailed_NotifiesOnce_AndThrottlesAcrossStorages_AndUnsubscribesOnClose()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            var cleaned = false;
            try
            {
                LauncherStorage.ResetForTests(); // 清掉其它测试留下的 30 秒节流
                Assert.True(AnySubscriberTargets(win, typeof(TodoStorage), typeof(AppSettings), typeof(LauncherStorage)));
                Assert.Equal(0, win.SaveFailedNoticeAt);

                // 任一存储写盘失败 → 提示一次
                RaiseSaveFailed(typeof(TodoStorage), new IOException("disk full"));
                var first = win.SaveFailedNoticeAt;
                Assert.True(first > 0);

                // 持续故障期间另外两个存储也失败、同一存储再次失败：30 秒内合并为一次
                RaiseSaveFailed(typeof(AppSettings), new IOException("disk full"));
                RaiseSaveFailed(typeof(LauncherStorage), new IOException("disk full"));
                RaiseSaveFailed(typeof(TodoStorage), new IOException("disk full"));
                Assert.Equal(first, win.SaveFailedNoticeAt);

                // 节流窗口过后再次失败 → 再次提示（先复位存储层自身的 30 秒节流，否则事件根本不会触发）
                SetField(win, "_saveFailedNoticeAt", 1L);
                TodoStorage.ResetForTests();
                RaiseSaveFailed(typeof(TodoStorage), new IOException("disk full"));
                Assert.True(win.SaveFailedNoticeAt > 1);

                CleanupWindow(win);
                cleaned = true;
                Assert.False(AnySubscriberTargets(win, typeof(TodoStorage), typeof(AppSettings), typeof(LauncherStorage)));
            }
            finally
            {
                if (!cleaned) CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void StorageSaveFailed_RaisedOnBackgroundThread_IsMarshalledToUiThread()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                LauncherStorage.ResetForTests();
                // 写线程触发：处理器只排到 UI 线程，未推帧前不应在后台线程碰托盘
                Task.Run(() => RaiseSaveFailed(typeof(TodoStorage), new IOException("disk full"))).Wait();
                Assert.Equal(0, win.SaveFailedNoticeAt);

                WpfStaHost.Pump();
                Assert.True(win.SaveFailedNoticeAt > 0);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    // ---------- 修复项 7：截止时间排序下，优先级作为次键变化时要重算视图 ----------

    [Fact]
    public void PriorityChange_ReordersView_WhenSortedByDueDate()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var sortCombo = (ComboBox)win.FindName("SortCombo");
                sortCombo.SelectedIndex = 2; // 按截止时间
                WpfStaHost.Pump();
                Assert.Equal(TodoSortMode.DueAt, GetField<TodoSortMode>(win, "_sortMode"));

                // 两条都没有截止时间：先后顺序完全由次键「优先级」决定
                var low = new TodoViewModel(new TodoItem { Text = "Low", Priority = 0 });
                var high = new TodoViewModel(new TodoItem { Text = "High", Priority = 3 });
                AddTask(win, low);
                AddTask(win, high);
                Invoke(win, "ApplyFilter");
                Assert.Equal(new[] { high, low }, ViewOf(win));

                low.Priority = 3; // 追平后同优先级、同截止：回到手动序
                Assert.Equal(new[] { low, high }, ViewOf(win));
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }
}

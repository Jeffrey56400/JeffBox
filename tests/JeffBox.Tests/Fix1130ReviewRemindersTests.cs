using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;
using Button = System.Windows.Controls.Button;

namespace JeffBox.Tests;

/// <summary>
/// 独立评审对 fix/audit-2026-11-30 的提醒与日历修复提出的回归用例（任务书 brief-review-reminders 的 Q4–Q7）。
/// 沿用 Fix1130ReminderTests 的写法：WpfStaHost.Run + Pump、SandboxScope 隔离、反射调用私有成员。
/// </summary>
public class Fix1130ReviewRemindersTests
{
    static MainWindow CreateShownTodoWindow()
    {
        // 固定语言：全新沙箱没有 settings.json 时 AppSettings 跟随系统 UI 语言（CI 的 windows-latest 是 en-US）
        File.WriteAllText(Path.Combine(AppPaths.DataDir, "settings.json"), """{"Language":"zh"}""");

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

    static void AddTask(MainWindow win, ObservableCollection<TodoViewModel> all, TodoViewModel vm)
    {
        Invoke(win, "Attach", vm);
        all.Add(vm);
    }

    static TodoViewModel DueTask(string text, double minutesAgo) => new(new TodoItem
    {
        Text = text,
        DueAt = DateTime.Now.AddMinutes(-minutesAgo),
        Remind = true,
    });

    /// <summary>在调度循环里等待条件成立（上限 timeoutMs）：不靠固定 sleep 碰运气。</summary>
    static void WaitFor(Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            WpfStaHost.Pump();
    }

    /// <summary>日历详情区里的行内新建输入框（「+ 在该日新建」展开后的 TextBox）。</summary>
    static TextBox FindCalendarQuickBox(MainWindow win)
    {
        var list = (StackPanel)win.FindName("CalTaskList");
        return list.Children.OfType<Grid>()
            .SelectMany(g => g.Children.OfType<TextBox>())
            .Single();
    }

    // ---------- Q4：到点 / 跨零点重建日历不得清掉正在输入的行内新建框 ----------

    [Fact]
    public void CalendarQuickAdd_TextSurvivesReminderWakeRebuild()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                Invoke(win, "SetCalendarMode", true, false);
                var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                // 触发器任务：不开提醒（不走横幅），到点后逾期状态翻转即可让唤醒分支重建日历
                var trigger = new TodoViewModel(new TodoItem
                {
                    Text = "Trigger",
                    DueAt = DateTime.Now.AddMinutes(30),
                    Remind = false,
                });
                AddTask(win, all, trigger);
                Invoke(win, "CheckReminders"); // 基线唤醒：记录当前日期与逾期状态

                // 展开「在该日新建」并开始输入
                var newOnDayBtn = ((StackPanel)win.FindName("CalTaskList")).Children.OfType<Grid>().First()
                    .Children.OfType<Button>().Single();
                newOnDayBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                var box = FindCalendarQuickBox(win);
                Assert.Equal(Visibility.Visible, ((Grid)box.Parent).Visibility);
                // 合成 Click 不会像真实鼠标那样在布局后把焦点落进输入框：这里显式聚焦，复现「正在输入」的状态
                Assert.True(box.Focus());
                WpfStaHost.Pump();
                Assert.True(box.IsKeyboardFocused);
                box.Text = "正在输入的新任务";

                // 任一任务到点：定时器 → CheckReminders → BuildCalendar → UpdateCalDetail 重建详情区
                trigger.Item.DueAt = DateTime.Now.AddMinutes(-1);
                Invoke(win, "CheckReminders");

                // 选中日没变：行内新建框必须还在、文字没丢、焦点仍在，用户可以继续敲字
                var boxAfter = FindCalendarQuickBox(win);
                Assert.Equal(Visibility.Visible, ((Grid)boxAfter.Parent).Visibility);
                Assert.Equal("正在输入的新任务", boxAfter.Text);
                Assert.True(boxAfter.IsKeyboardFocused);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    /// <summary>行内框改为复用后，「回车添加」仍须收起并清空输入框（原来靠重建详情区顺带折叠）。</summary>
    [Fact]
    public void CalendarQuickAdd_EnterAddsTask_AndCollapsesBox()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                Invoke(win, "SetCalendarMode", true, false);
                var selected = GetField<DateTime?>(win, "_calSelected")!.Value.Date;
                var newOnDayBtn = ((StackPanel)win.FindName("CalTaskList")).Children.OfType<Grid>().First()
                    .Children.OfType<Button>().Single();
                newOnDayBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                var box = FindCalendarQuickBox(win);
                box.Text = "回车添加的新任务";
                Assert.Equal(Visibility.Visible, ((Grid)box.Parent).Visibility);

                box.RaiseEvent(new System.Windows.Input.KeyEventArgs(
                    System.Windows.Input.Keyboard.PrimaryDevice,
                    System.Windows.PresentationSource.FromVisual(box)!, 0, System.Windows.Input.Key.Enter)
                {
                    RoutedEvent = UIElement.KeyDownEvent,
                });
                WpfStaHost.Pump();

                var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                var created = Assert.Single(all, v => v.Text == "回车添加的新任务");
                Assert.Equal(selected.AddHours(9), created.DueAt);
                var boxAfter = FindCalendarQuickBox(win);
                Assert.Equal(Visibility.Collapsed, ((Grid)boxAfter.Parent).Visibility);
                Assert.Equal("", boxAfter.Text);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    // ---------- Q5：横幅队列剩余项全被跳过时，旧横幅要照常淡出收起 ----------

    [Fact]
    public void HideBanner_AllRemainingSkipped_StillFadesOutOldBanner()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                var beta = DueTask("Beta due", 1);
                AddTask(win, all, DueTask("Alpha due", 3));
                AddTask(win, all, beta);
                Invoke(win, "CheckReminders"); // Alpha 的横幅显示中，Beta 在队列里等待
                var bannerHost = (Grid)win.FindName("BannerHost");
                var bannerMsg = (TextBlock)win.FindName("BannerMsg");
                Assert.Equal(Visibility.Visible, bannerHost.Visibility);
                Assert.Contains("Alpha due", bannerMsg.Text);
                Assert.Single(GetField<Queue<TodoViewModel>>(win, "_pendingReminders"));

                // Alpha 展示期间勾掉 Beta（绕过 VM 通知，只改状态）：队列里的 Beta 不该再提醒
                beta.Item.IsDone = true;

                // Alpha 的 8 秒计时到 → HideBanner：Beta 被跳过，Alpha 的横幅必须照常淡出收起
                // （修复前：队列非空就早退，旧横幅一直挂着且没有任何自动关闭计时）
                Invoke(win, "HideBanner");
                Assert.False(GetField<bool>(win, "_reminderShowing"));
                Assert.Empty(GetField<Queue<TodoViewModel>>(win, "_pendingReminders"));
                WaitFor(() => bannerHost.Visibility == Visibility.Collapsed);
                Assert.Equal(Visibility.Collapsed, bannerHost.Visibility);
                Assert.False(GetField<DispatcherTimer>(win, "_bannerTimer").IsEnabled);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    // ---------- Q6：窗口从隐藏变为可见时补做跨零点 / 逾期翻转检查 ----------

    [Fact]
    public void WindowReshownAfterOvernight_RefreshesDateFilterAndCalendar_OnlyWhenChanged()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                Invoke(win, "SetCalendarMode", true, false);
                var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                var view = GetField<ObservableCollection<TodoViewModel>>(win, "_view");
                SetField(win, "_quickFilter", TodoQuickFilter.Overdue);
                Invoke(win, "ApplyFilter");
                var task = new TodoViewModel(new TodoItem
                {
                    Text = "Overnight",
                    DueAt = DateTime.Today.AddDays(1).AddHours(9), // 明早到期：未逾期，不在「今天」的格子里
                    Remind = false,
                });
                AddTask(win, all, task);
                Invoke(win, "ApplyFilter");
                Invoke(win, "CheckReminders"); // 前一天最后一次唤醒：记下日期与逾期状态
                Assert.DoesNotContain(task, view);
                var calTasks = GetField<Dictionary<DateTime, List<TodoViewModel>>>(win, "_calMonthTasks");
                Assert.False(calTasks.TryGetValue(DateTime.Today, out var before) && before.Contains(task));

                // 挂在托盘过夜：隐藏之后任务到期变逾期，日期也已翻页
                win.Hide();
                task.Item.DueAt = DateTime.Today; // 已过期（当月内，不随今天几号漂移）
                SetField(win, "_lastWakeToday", (DateTime?)DateTime.Today.AddDays(-1));
                var dateText = (TextBlock)win.FindName("DateText");
                dateText.Text = "__stale__";

                // 早上用热键 / 托盘唤出：必须在唤出时就补做检查——下一个 tick 最长要等 1 小时，
                // 没有带截止时间的提醒任务时定时器甚至是停着的
                win.Show();
                WpfStaHost.Pump();

                Assert.Contains(task, view);                       // 「逾期」筛选已重算
                Assert.DoesNotContain("__stale__", dateText.Text); // 顶部日期已刷新
                Assert.Contains(task, calTasks[DateTime.Today]);   // 日历已重建

                // 没有变化的再次唤出不得多做无谓的重建
                dateText.Text = "__marker__";
                win.Hide();
                win.Show();
                WpfStaHost.Pump();
                Assert.Equal("__marker__", dateText.Text);
                Assert.Contains(task, view);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    // ---------- Q7：托盘气泡关闭事件没有身份，替换后紧接着到达的旧关闭不得推进提醒队列 ----------

    /// <summary>窗口最小化：提醒走托盘气泡。返回 Alpha / Beta 与队列。</summary>
    static (TodoViewModel Alpha, TodoViewModel Beta, Queue<TodoViewModel> Queue) SetupMinimizedDueTasks(MainWindow win)
    {
        var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
        var alpha = DueTask("Alpha due", 3);
        var beta = DueTask("Beta due", 1);
        AddTask(win, all, alpha);
        AddTask(win, all, beta);
        win.WindowState = WindowState.Minimized;
        // These cases inject CheckReminders explicitly after positioning the balloon.
        GetField<DispatcherTimer>(win, "_reminderTimer").Stop();
        WpfStaHost.Pump();
        return (alpha, beta, GetField<Queue<TodoViewModel>>(win, "_pendingReminders"));
    }

    [Fact]
    public void WarningReplacedByReminder_OldWarningClose_DoesNotAdvanceQueue()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var (alpha, beta, queue) = SetupMinimizedDueTasks(win);

                // 热键冲突等警告气泡正在显示（此时还没有提醒在展示）
                win.ShowTrayWarning("Hotkey conflict");
                Assert.False(GetField<bool>(win, "_reminderShowing"));

                // 任务到点：提醒气泡替换了警告
                Invoke(win, "CheckReminders");
                Assert.True(GetField<bool>(win, "_reminderShowing"));
                Assert.Same(alpha, GetFieldOrNull<TodoViewModel>(win, "_bannerVm"));
                Assert.Single(queue);

                // 系统补发旧警告气泡的关闭（紧接着替换之后到达）：不得推进，Alpha 仍在展示
                // （修复前：关闭事件没有身份，按最新标志当作提醒气泡的关闭 → Alpha 立刻被 Beta 顶掉）
                Invoke(win, "OnTrayBalloonClosed");
                Assert.True(GetField<bool>(win, "_reminderShowing"));
                Assert.Same(alpha, GetFieldOrNull<TodoViewModel>(win, "_bannerVm"));
                Assert.Single(queue);

                // 当前提醒气泡自己的关闭（早已过了替换窗口）：照常推进到 Beta
                SetField(win, "_trayBalloonShownAt", Environment.TickCount64 - 60_000);
                Invoke(win, "OnTrayBalloonClosed");
                Assert.True(GetField<bool>(win, "_reminderShowing"));
                Assert.Same(beta, GetFieldOrNull<TodoViewModel>(win, "_bannerVm"));
                Assert.Empty(queue);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void ReminderReplacedByWarning_CloseAfterGrace_DoesNotAdvanceQueue()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var (alpha, _, queue) = SetupMinimizedDueTasks(win);
                Invoke(win, "CheckReminders"); // Alpha 走托盘气泡，Beta 在队列等待
                Assert.True(GetField<bool>(win, "_reminderShowing"));

                // 警告气泡替换了提醒气泡，且替换窗口早已过去：之后到达的关闭属于警告气泡，不得推进提醒队列
                win.ShowTrayWarning("Hotkey conflict");
                SetField(win, "_trayBalloonShownAt", Environment.TickCount64 - 60_000);
                Invoke(win, "OnTrayBalloonClosed");

                Assert.True(GetField<bool>(win, "_reminderShowing"));
                Assert.Same(alpha, GetFieldOrNull<TodoViewModel>(win, "_bannerVm"));
                Assert.Single(queue);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }
}

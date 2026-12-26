using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;
using Button = System.Windows.Controls.Button;

namespace JeffBox.Tests;

/// <summary>
/// 发布前审计（20261130）修复组的回归测试：提醒队列、托盘气泡状态机与日历表头。
/// 沿用 TodoInteractionTests 的写法：WpfStaHost.Run + Pump、SandboxScope 隔离、反射调用私有成员。
/// </summary>
public class Fix1130ReminderTests
{
    static MainWindow CreateShownTodoWindow()
    {
        // 固定语言：全新沙箱没有 settings.json 时 AppSettings 跟随系统 UI 语言（CI 的 windows-latest 是 en-US），
        // 与同批 shell 测试一致，先写入 Language=zh 的设置再构造窗口，断言文案的用例不随机器漂移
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

    // ---------- 修复项 3：到点/跨零点唤醒后重算筛选、日历与顶部日期 ----------

    [Fact]
    public void WakeWithOverdueFlip_RerunsQuickFilterAndRefreshesHeaderDate()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                var view = GetField<ObservableCollection<TodoViewModel>>(win, "_view");
                SetField(win, "_quickFilter", TodoQuickFilter.Overdue);
                Invoke(win, "ApplyFilter");

                var task = new TodoViewModel(new TodoItem
                {
                    Text = "SoonOverdue",
                    DueAt = DateTime.Now.AddMinutes(30),
                    Remind = false, // 不走横幅，纯靠筛选视图体现
                });
                AddTask(win, all, task);
                Invoke(win, "ApplyFilter");
                Assert.DoesNotContain(task, view); // 未到期，不在「逾期」列表
                Invoke(win, "CheckReminders"); // 基线唤醒：记录当前日期与逾期状态

                var dateText = (System.Windows.Controls.TextBlock)win.FindName("DateText");
                dateText.Text = "__stale__";

                // 模拟时间流逝：直接改 Item（绕过 VM 属性通知，与到点唤醒前的真实状态一致）
                task.Item.DueAt = DateTime.Now.AddMinutes(-1);
                Invoke(win, "CheckReminders"); // 到点唤醒

                Assert.Contains(task, view); // 修复前：卡片变红但「逾期」列表不重算
                Assert.DoesNotContain("__stale__", dateText.Text); // 唤醒时刷新顶部日期

                // 无变化的唤醒不得重算（条件触发而非每拍全刷）
                dateText.Text = "__marker__";
                Invoke(win, "CheckReminders");
                Assert.Equal("__marker__", dateText.Text);
                Assert.Contains(task, view);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void WakeWithOverdueFlip_RebuildsCalendarMonthMap()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                Invoke(win, "SetCalendarMode", true, false);
                // 显式把日历翻到上个月，两个键都直接取自 _calMonth：该月每一天都在过去，
                // 用例不依赖今天几号、几点（原用例用「今天 +30 分钟」「昨天」做键，每月 1 号与月末 23:30 后会落到日历月之外抛 KeyNotFound）
                var month = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1).AddMonths(-1);
                SetField(win, "_calMonth", month);
                var dayA = month.AddDays(9);
                var dayB = month.AddDays(19);
                var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                var task = new TodoViewModel(new TodoItem
                {
                    Text = "CalDueTask",
                    DueAt = dayA.AddHours(9),
                    IsDone = true, // 已完成的任务不算逾期：作为「未逾期」的初始状态，同样不依赖真实时钟
                    Remind = false,
                });
                AddTask(win, all, task);
                Invoke(win, "BuildCalendar");
                Invoke(win, "CheckReminders"); // 基线唤醒：记录当前日期与逾期状态

                var calTasks = GetField<Dictionary<DateTime, List<TodoViewModel>>>(win, "_calMonthTasks");
                Assert.False(task.IsOverdue);
                Assert.Contains(task, calTasks[dayA]);

                // 任务变为逾期任务（取消完成并挪到另一天）：唤醒后日历必须重建（任务格挪到那一天）
                task.Item.IsDone = false;
                task.Item.DueAt = dayB.AddHours(9);
                Assert.True(task.IsOverdue);
                Invoke(win, "CheckReminders");

                Assert.Contains(task, calTasks[dayB]); // 修复前：仍留在原来的格子里
                Assert.False(calTasks.TryGetValue(dayA, out var old) && old.Contains(task));
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    // ---------- 修复项 2：MoveTaskTo 重建 VM 后同步横幅/队列 ----------

    [Fact]
    public void Snooze_AfterMoveTaskTo_RearmsReminderOnTheNewVm()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                var notified = GetField<HashSet<Guid>>(win, "_notified");
                var task = DueTask("Movable due", 3);
                AddTask(win, all, task);
                Invoke(win, "CheckReminders");
                var bannerHost = (Grid)win.FindName("BannerHost");
                Assert.Equal(Visibility.Visible, bannerHost.Visibility);

                // 移动到新父任务下 → VM 重建，旧 VM 失联
                var parent = new TodoViewModel(new TodoItem { Text = "Parent" });
                AddTask(win, all, parent);
                Invoke(win, "MoveTaskTo", task, parent);
                var moved = parent.Children.Single();
                Assert.NotSame(task, moved);

                // 横幅必须换成新对象
                Assert.Same(moved, GetFieldOrNull<TodoViewModel>(win, "_bannerVm"));

                // 点横幅「推迟1小时」：须对新 VM 生效并解除已通知标记，让提醒能再次触发
                var snooze1h = (Button)win.FindName("BannerSnooze1hBtn");
                snooze1h.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(moved.Item.SnoozedUntil > DateTime.Now.AddMinutes(50));
                Assert.True(moved.DueAt <= DateTime.Now);
                Assert.DoesNotContain(moved.Id, notified);
                Assert.False(GetField<bool>(win, "_reminderShowing"));
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void MoveTaskTo_ReplacesStaleVmInPendingReminderQueue()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                var queue = GetField<Queue<TodoViewModel>>(win, "_pendingReminders");
                AddTask(win, all, DueTask("Alpha due", 3));
                var beta = DueTask("Beta due", 1);
                AddTask(win, all, beta);
                Invoke(win, "CheckReminders"); // 横幅 Alpha，队列里是 Beta
                Assert.Single(queue);

                var parent = new TodoViewModel(new TodoItem { Text = "Parent" });
                AddTask(win, all, parent);
                Invoke(win, "MoveTaskTo", beta, parent);
                var moved = parent.Children.Single();

                // 队列里的旧对象要换成新对象，保证后续出队/推迟操作的是活 VM
                Assert.Single(queue);
                Assert.Same(moved, queue.Peek());
                Invoke(win, "HideBanner"); // 推进后仍能正常显示该任务
                var bannerMsg = (TextBlock)win.FindName("BannerMsg");
                Assert.Contains("Beta due", bannerMsg.Text);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    // ---------- 修复项 4：托盘气泡状态机 ----------

    static void SetupMinimizedTrayReminder(out MainWindow win, out TodoViewModel alpha, out TodoViewModel beta,
        out ObservableCollection<TodoViewModel> all, out Queue<TodoViewModel> queue)
    {
        win = CreateShownTodoWindow();
        all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
        queue = GetField<Queue<TodoViewModel>>(win, "_pendingReminders");
        alpha = DueTask("Alpha due", 3);
        beta = DueTask("Beta due", 1);
        AddTask(win, all, alpha);
        AddTask(win, all, beta);
        win.WindowState = WindowState.Minimized;
        WpfStaHost.Pump();
        Invoke(win, "CheckReminders"); // Alpha 走托盘气泡，Beta 在队列等待
    }

    [Fact]
    public void NonReminderBalloonClose_DoesNotAdvanceReminderQueue()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            SetupMinimizedTrayReminder(out var win, out var alpha, out var beta, out var all, out var queue);
            try
            {
                Assert.True(GetField<bool>(win, "_reminderShowing"));
                Assert.Single(queue);

                // 热键冲突等警告气泡替换了提醒气泡，随后旧提醒气泡的关闭消息到达
                win.ShowTrayWarning("Hotkey conflict");
                Invoke(win, "OnTrayBalloonClosed");

                // 非提醒气泡的关闭不得推进提醒队列：仍是 Alpha 在展示，Beta 仍在队列
                Assert.Same(alpha, GetFieldOrNull<TodoViewModel>(win, "_bannerVm"));
                Assert.Single(queue);
                Assert.True(GetField<bool>(win, "_reminderShowing"));

                // 8 秒兜底（OnTrayReminderFallback）仍会推进到 Beta
                Invoke(win, "OnTrayReminderFallback");
                Assert.Empty(queue);
                Assert.Same(beta, GetFieldOrNull<TodoViewModel>(win, "_bannerVm"));
                Assert.NotNull(GetFieldOrNull<Action>(win, "_trayBalloonClick"));
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void ReminderBalloonClick_PromotedToBanner_StaysForInteraction()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            SetupMinimizedTrayReminder(out var win, out var alpha, out _, out _, out var queue);
            try
            {
                // 点击提醒气泡 → 窗口恢复、当前提醒提升为横幅，不得被立即结束
                Invoke(win, "OnTrayBalloonClicked");
                WpfStaHost.Pump();

                var bannerHost = (Grid)win.FindName("BannerHost");
                var bannerMsg = (TextBlock)win.FindName("BannerMsg");
                Assert.Equal(WindowState.Normal, win.WindowState);
                Assert.Equal(Visibility.Visible, bannerHost.Visibility);
                Assert.Contains("Alpha due", bannerMsg.Text); // 修复前：横幅立刻被下一条顶掉
                Assert.Single(queue); // Beta 仍在队列，等 Alpha 的横幅结束再显示

                // Alpha 的横幅结束后照常推进
                Invoke(win, "HideBanner");
                WpfStaHost.Pump();
                Assert.Contains("Beta due", bannerMsg.Text);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void TrayIcon_SuppressNextLButtonUp_ResetsOnTaskbarCreatedAndDispose()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var wndProc = typeof(TrayIcon).GetMethod("WndProc", BindingFlags.Instance | BindingFlags.NonPublic)!;
            object[] Up() => new object[] { IntPtr.Zero, 0x8001, IntPtr.Zero, (IntPtr)0x0202, false };
            object[] Dbl() => new object[] { IntPtr.Zero, 0x8001, IntPtr.Zero, (IntPtr)0x0203, false };

            var tray = new TrayIcon { Visible = true };
            try
            {
                int ups = 0;
                tray.LeftClick += () => ups++;
                wndProc.Invoke(tray, Up());
                Assert.Equal(1, ups);
                wndProc.Invoke(tray, Dbl()); // 双击置吞键标志
                wndProc.Invoke(tray, Up());  // 第二个 UP 被吞
                Assert.Equal(1, ups);

                // 模拟 Explorer 重启（TaskbarCreated）：吞键标志必须复位
                var taskbarMsg = GetField<uint>(tray, "_taskbarCreatedMsg");
                Assert.NotEqual(0u, taskbarMsg);
                wndProc.Invoke(tray, new object[] { IntPtr.Zero, (int)taskbarMsg, IntPtr.Zero, IntPtr.Zero, false });
                wndProc.Invoke(tray, Up());
                Assert.Equal(2, ups); // 修复前：标志残留吞掉这次单击

                // Dispose 也复位
                wndProc.Invoke(tray, Dbl());
                tray.Dispose();
                Assert.False(GetField<bool>(tray, "_suppressNextLButtonUp"));
            }
            finally
            {
                if (!GetField<bool>(tray, "_disposed"))
                    tray.Dispose();
            }
        });
    }

    // ---------- 修复项 5：横幅换条后保持悬停暂停 ----------

    [Fact]
    public void BannerSwapWhileHovered_KeepsAutoClosePausedUntilMouseLeaves()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                AddTask(win, all, DueTask("Alpha due", 3));
                AddTask(win, all, DueTask("Beta due", 1));
                Invoke(win, "CheckReminders");

                var bannerCard = (Border)win.FindName("BannerCard");
                var bannerTimer = GetField<DispatcherTimer>(win, "_bannerTimer");
                var bannerMsg = (TextBlock)win.FindName("BannerMsg");
                Assert.True(bannerTimer.IsEnabled); // 自动关闭计时已启动

                // 鼠标悬停在横幅上（MouseEnter 为直接事件，合成事件即可验证处理器）
                bannerCard.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
                {
                    RoutedEvent = Mouse.MouseEnterEvent,
                });
                Assert.False(bannerTimer.IsEnabled); // 悬停暂停

                // 悬停期间关闭当前条 → 队列非空立即换条，不得启动自动关闭
                Invoke(win, "HideBanner");
                Assert.Contains("Beta due", bannerMsg.Text);
                Assert.False(bannerTimer.IsEnabled); // 修复前：换条后计时立即启动，正在阅读的横幅 8 秒后被强行关掉

                // 移开后恢复自动关闭
                bannerCard.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
                {
                    RoutedEvent = Mouse.MouseLeaveEvent,
                });
                Assert.True(bannerTimer.IsEnabled);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    // ---------- 修复项 6：日历星期表头随语言/主题重建 ----------

    /// <summary>在指定系统 UI 语言下执行（模拟 en-US 的 CI runner）：只改当前 STA 线程，用完复位。</summary>
    static void WithUiCulture(string name, Action action)
    {
        var prev = System.Globalization.CultureInfo.CurrentUICulture;
        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(name);
        try { action(); }
        finally { System.Globalization.CultureInfo.CurrentUICulture = prev; }
    }

    [Fact]
    public void CalendarWeekHeader_RebuiltOnEveryBuildCalendar_AndUsesThemeResource()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            // 模拟英文系统：全新沙箱没有 settings.json 时语言跟随系统 UI 文化，
            // 用例断言的是中文表头，语言必须由沙箱设置固定，不能随 CI 机器漂移
            WithUiCulture("en-US", () =>
            {
                var win = CreateShownTodoWindow();
                try
                {
                    Invoke(win, "SetCalendarMode", true, false);
                    var header = (System.Windows.Controls.Primitives.UniformGrid)win.FindName("CalWeekHeader");
                    Assert.Equal(7, header.Children.Count);
                    Assert.Equal("日", ((TextBlock)header.Children[0]).Text);
                    Assert.Equal("六", ((TextBlock)header.Children[6]).Text);

                    // 前景色必须是主题资源引用（跟随换肤），而非冻结画刷实例
                    var fgValue = header.Children[0].ReadLocalValue(TextBlock.ForegroundProperty);
                    Assert.False(fgValue is System.Windows.Media.Brush,
                        "表头前景应为 SetResourceReference 动态资源而非静态捕获的画刷");

                    // 人为破坏表头后再重建：每次 BuildCalendar 都要完整重建（修复前守卫只建一次）
                    header.Children.Clear();
                    header.Children.Add(new TextBlock { Text = "X" });
                    Invoke(win, "BuildCalendar");
                    Assert.Equal(7, header.Children.Count);
                    Assert.Equal("日", ((TextBlock)header.Children[0]).Text);

                    // 语言切换（日历开着）后表头立即跟随
                    var prevLang = Loc.Lang;
                    try
                    {
                        Loc.SetLang("en");
                        Invoke(win, "ApplyCalendarLanguage");
                        Assert.Equal("Su", ((TextBlock)header.Children[0]).Text);
                        Assert.Equal("Sa", ((TextBlock)header.Children[6]).Text);
                    }
                    finally
                    {
                        Loc.SetLang(prevLang);
                    }
                }
                finally
                {
                    CleanupWindow(win);
                }
            });
        });
    }

    // ---------- 修复项 7：详情推迟不再强制开启提醒 ----------

    [Fact]
    public void DetailSnooze_KeepsTheOriginalRemindSwitch()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                var vm = new TodoViewModel(new TodoItem
                {
                    Text = "NoRemindDue",
                    DueAt = DateTime.Now.AddMinutes(-5),
                    Remind = false, // 用户明确关闭提醒
                });
                AddTask(win, all, vm);
                Invoke(win, "OpenDetail", vm);

                var snooze15 = (Button)win.FindName("DetailSnooze15mBtn");
                snooze15.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.False(vm.Remind); // 修复前被静默改为 true 并落盘
                Assert.True(vm.DueAt > DateTime.Now.AddMinutes(10)); // 截止时间照常推迟
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    // ---------- 修复项 1：删除/撤回后清理提醒队列与横幅 ----------

    [Fact]
    public void DeletedQueuedTask_DoesNotGhostBannerAfterCurrentBannerCloses()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                var queue = GetField<Queue<TodoViewModel>>(win, "_pendingReminders");
                AddTask(win, all, DueTask("Alpha due", 3));
                AddTask(win, all, DueTask("Beta due", 1));
                Invoke(win, "CheckReminders");

                var bannerMsg = (TextBlock)win.FindName("BannerMsg");
                var bannerHost = (Grid)win.FindName("BannerHost");
                Assert.Equal(Visibility.Visible, bannerHost.Visibility);
                Assert.Contains("Alpha due", bannerMsg.Text);
                Assert.Single(queue); // Beta 在队列里等待

                // Alpha 展示期间删除 Beta：队列必须同步清掉它
                Invoke(win, "DeleteWithUndo", new object[] { new[] { all.First(v => v.Text == "Beta due") } });
                Assert.Empty(queue);

                // Alpha 的横幅结束后不得弹出已删除的 Beta
                Invoke(win, "HideBanner");
                WpfStaHost.Pump();
                Assert.DoesNotContain("Beta due", bannerMsg.Text);
                Assert.False(GetField<bool>(win, "_reminderShowing"));
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void PresentNextReminder_SkipsVmsNoLongerInTheTree_AndForgetsTheirNotifiedMark()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                var queue = GetField<Queue<TodoViewModel>>(win, "_pendingReminders");
                var notified = GetField<HashSet<Guid>>(win, "_notified");
                var ghost = DueTask("Ghost due", 2);
                AddTask(win, all, ghost);

                // 模拟 stale 队列项：任务已从树上摘除但队列/已通知集合还留着
                Invoke(win, "Detach", ghost);
                all.Remove(ghost);
                queue.Enqueue(ghost);
                notified.Add(ghost.Id);

                Invoke(win, "PresentNextReminder");

                Assert.False(GetField<bool>(win, "_reminderShowing"));
                Assert.DoesNotContain(ghost.Id, notified);
                var bannerHost = (Grid)win.FindName("BannerHost");
                Assert.NotEqual(Visibility.Visible, bannerHost.Visibility);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void RetractedSpawned_DoesNotStayInReminderQueueOrBanner()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateShownTodoWindow();
            try
            {
                var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                var queue = GetField<Queue<TodoViewModel>>(win, "_pendingReminders");
                var recur = new TodoViewModel(new TodoItem
                {
                    Text = "Daily recur",
                    DueAt = DateTime.Today.AddDays(1).AddHours(9), // 未来，父任务本身不提醒
                    Remind = true,
                    Recurrence = TodoRecurrence.Daily,
                });
                AddTask(win, all, recur);

                recur.IsDone = true; // 生成下一期
                var spawned = all.Single(v => !ReferenceEquals(v, recur));
                spawned.DueAt = DateTime.Now.AddMinutes(-2); // 让下一期到期
                Invoke(win, "CheckReminders");
                var bannerMsg = (TextBlock)win.FindName("BannerMsg");
                Assert.Contains("Daily recur", bannerMsg.Text);

                // 取消勾选 → 撤回下一期：横幅/队列不得残留已撤回任务
                recur.IsDone = false;
                WpfStaHost.Pump();
                Assert.DoesNotContain(all, v => v.Id == spawned.Id);
                Assert.Empty(queue);
                Assert.False(GetField<bool>(win, "_reminderShowing"));
                Assert.False(recur.Item.RecurrenceSpawned);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }
}

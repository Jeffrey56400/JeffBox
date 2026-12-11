using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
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

public class V12TodoWindowUpgradeTests
{
    static readonly DateTime BaseNow = new(2026, 12, 11, 10, 30, 0, DateTimeKind.Unspecified); // Friday

    static byte[] CreateSolidPng(int width, int height, byte r = 40, byte g = 120, byte b = 220)
    {
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }
        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    static MainWindow CreateShownWindow()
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
        if (GetFieldOrNull<MdToolView>(win, "_mdView") is { } md)
            Invoke(md, "SetDirty", false);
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
        var m = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
        return m.Invoke(target, args);
    }

    // ---------- Upgrade 1.1: Upcoming Filter + Pinyin & Search Operators ----------

    [Fact]
    public void UpcomingFilter_MatchesStrictlyNextSevenDays_AndRoundTripsFilterFormat()
    {
        var past = new TodoItem { Text = "Past", DueAt = BaseNow.Date.AddDays(-1).AddHours(9) };
        var today = new TodoItem { Text = "Today", DueAt = BaseNow.Date.AddHours(18) };
        var day1 = new TodoItem { Text = "Tomorrow", DueAt = BaseNow.Date.AddDays(1).AddHours(9) };
        var day7 = new TodoItem { Text = "Day 7", DueAt = BaseNow.Date.AddDays(7).AddHours(23) };
        var day8 = new TodoItem { Text = "Day 8", DueAt = BaseNow.Date.AddDays(8).AddHours(9) };
        var noDue = new TodoItem { Text = "No Due" };

        var items = new[] { past, today, day1, day7, day8, noDue };
        var res = TodoQuery.Apply(items, new TodoQueryOptions(TodoStatusFilter.All, TodoQuickFilter.Upcoming), BaseNow);
        Assert.Equal([day1, day7], res);

        Assert.Equal("upcoming", TodoQuery.FormatTodoFilter(TodoStatusFilter.All, TodoQuickFilter.Upcoming));
        Assert.Equal("active+upcoming", TodoQuery.FormatTodoFilter(TodoStatusFilter.Active, TodoQuickFilter.Upcoming));
        Assert.Equal((TodoStatusFilter.All, TodoQuickFilter.Upcoming), TodoQuery.ParseTodoFilter("upcoming"));
        Assert.Equal((TodoStatusFilter.Active, TodoQuickFilter.Upcoming), TodoQuery.ParseTodoFilter("active+upcoming"));
    }

    [Fact]
    public void Search_SupportsPinyinInitials_Tags_Priority_HasImg_AndHasSubOperators()
    {
        var target = new TodoItem
        {
            Text = "报销发票 #财务",
            Details = "附上餐费凭据 ![发票](img1.png) #Q4",
            Priority = 3,
            Children = [new TodoItem { Text = "打印行程单" }],
        };
        var lowNoImg = new TodoItem
        {
            Text = "报销差旅 #财务",
            Details = "普通说明",
            Priority = 1,
        };
        var englishTask = new TodoItem
        {
            Text = "Weekly Architecture Sync",
            Details = "Design review #arch",
            Priority = 2,
        };
        var all = new[] { target, lowNoImg, englishTask };

        // 拼音首字母与子序列
        Assert.Equal([target], TodoQuery.Apply(all, new TodoQueryOptions(Search: "bxfp"), BaseNow));
        Assert.Equal([target], TodoQuery.Apply(all, new TodoQueryOptions(Search: "bfp"), BaseNow));
        Assert.Equal([target, lowNoImg], TodoQuery.Apply(all, new TodoQueryOptions(Search: "bx"), BaseNow));

        // 英文词首缩写（不误伤普通长句随机散落字母）
        Assert.Equal([englishTask], TodoQuery.Apply(all, new TodoQueryOptions(Search: "was"), BaseNow));

        // #tag 算子（匹配标题或备注）
        Assert.Equal([target, lowNoImg], TodoQuery.Apply(all, new TodoQueryOptions(Search: "#财务"), BaseNow));
        Assert.Equal([target], TodoQuery.Apply(all, new TodoQueryOptions(Search: "#q4"), BaseNow));

        // 优先级算子（!高/!中/!低/!p3/!p2/!p1/!p0）
        Assert.Equal([target], TodoQuery.Apply(all, new TodoQueryOptions(Search: "!高"), BaseNow));
        Assert.Equal([target], TodoQuery.Apply(all, new TodoQueryOptions(Search: "!p3"), BaseNow));
        Assert.Equal([englishTask], TodoQuery.Apply(all, new TodoQueryOptions(Search: "!中"), BaseNow));
        Assert.Equal([lowNoImg], TodoQuery.Apply(all, new TodoQueryOptions(Search: "!p1"), BaseNow));

        // has:img 与 has:sub
        Assert.Equal([target], TodoQuery.Apply(all, new TodoQueryOptions(Search: "has:img"), BaseNow));
        Assert.Equal([target], TodoQuery.Apply(all, new TodoQueryOptions(Search: "has:sub"), BaseNow));

        // 复合空格分词 AND 检索
        Assert.Equal([target], TodoQuery.Apply(all, new TodoQueryOptions(Search: "bx #财务 !高 has:img has:sub"), BaseNow));
        Assert.Empty(TodoQuery.Apply(all, new TodoQueryOptions(Search: "bx !中"), BaseNow));
    }

    // ---------- Upgrade 2.1b: Quick-Input Natural Language Token Parser ----------

    [Fact]
    public void TodoQuickParse_ParsesRelativeDates_Times_Priority_Recurrence_AndPreservesNonEmptyTitle()
    {
        // Friday 2026-12-11 -> 下周一 = 2026-12-14, 下周日 = 2026-12-20
        var r1 = TodoQuickParse.Parse("明天 15:00 提交架构评审 !高 #研发 每周", BaseNow);
        Assert.Equal("提交架构评审 #研发", r1.Title);
        Assert.Equal(new DateTime(2026, 12, 12, 15, 0, 0, DateTimeKind.Unspecified), r1.DueAt);
        Assert.True(r1.HasExplicitTime);
        Assert.True(r1.ReminderEnabled);
        Assert.Equal(3, r1.Priority);
        Assert.Equal(TodoRecurrence.Weekly, r1.Recurrence);

        // 无空格紧凑时间 + 下周一 + 每个工作日 + !p2
        var r2 = TodoQuickParse.Parse("下周一09:30 晨会同步 !p2 每个工作日", BaseNow);
        Assert.Equal("晨会同步", r2.Title);
        Assert.Equal(new DateTime(2026, 12, 14, 9, 30, 0, DateTimeKind.Unspecified), r2.DueAt);
        Assert.True(r2.HasExplicitTime);
        Assert.Equal(2, r2.Priority);
        Assert.Equal(TodoRecurrence.Workdays, r2.Recurrence);

        // 后天（无显式时间默认 09:00）+ 下周日
        var r3 = TodoQuickParse.Parse("整理发票 后天 !低", BaseNow);
        Assert.Equal("整理发票", r3.Title);
        Assert.Equal(new DateTime(2026, 12, 13, 9, 0, 0, DateTimeKind.Unspecified), r3.DueAt);
        Assert.False(r3.HasExplicitTime);
        Assert.True(r3.ReminderEnabled);
        Assert.Equal(1, r3.Priority);

        var rSun = TodoQuickParse.Parse("下周日 20:00 周末复盘 每月", BaseNow);
        Assert.Equal("周末复盘", rSun.Title);
        Assert.Equal(new DateTime(2026, 12, 20, 20, 0, 0, DateTimeKind.Unspecified), rSun.DueAt);
        Assert.Equal(TodoRecurrence.Monthly, rSun.Recurrence);

        // 仅含令牌无剩余标题时绝不剥离，保持原始字面量标题
        var onlyToken = TodoQuickParse.Parse("每天", BaseNow);
        Assert.Equal("每天", onlyToken.Title);
        Assert.Null(onlyToken.DueAt);
        Assert.Null(onlyToken.Recurrence);

        var onlyTokens2 = TodoQuickParse.Parse("明天 15:00 !高", BaseNow);
        Assert.Equal("明天 15:00 !高", onlyTokens2.Title);
        Assert.Null(onlyTokens2.DueAt);
        Assert.Null(onlyTokens2.Priority);
    }

    // ---------- Upgrade 1.4b & BUG-M15: Advance Reminders & Midnight Wake ----------

    [Fact]
    public void AdvanceReminder_JsonSerialization_WakeCalculation_AndMidnightWakeWithoutDueTasks()
    {
        var defaultItem = new TodoItem { Text = "On time" };
        var jsonDefault = JsonSerializer.Serialize(defaultItem, TodoJsonContext.Default.TodoItem);
        Assert.DoesNotContain("RemindAdvanceMinutes", jsonDefault);

        var advItem = new TodoItem
        {
            Text = "Meeting",
            DueAt = new DateTime(2026, 12, 11, 15, 0, 0),
            Remind = true,
            RemindAdvanceMinutes = 15,
            Recurrence = TodoRecurrence.Daily,
        };
        var jsonAdv = JsonSerializer.Serialize(advItem, TodoJsonContext.Default.TodoItem);
        Assert.Contains("\"RemindAdvanceMinutes\"", jsonAdv);
        Assert.Contains("15", jsonAdv);

        var next = TodoQuery.CreateNextOccurrence(advItem, new DateTime(2026, 12, 11));
        Assert.Equal(15, next.RemindAdvanceMinutes);

        var notified = new HashSet<Guid>();
        var wake = TodoQuery.ComputeNextReminderWake([advItem], notified, new DateTime(2026, 12, 11, 14, 0, 0), windowVisible: false);
        Assert.Equal(new DateTime(2026, 12, 11, 14, 45, 0), wake);

        // BUG-M15：无任何带 DueAt 的待办时，windowVisible=true 仍返回跨零点唤醒时间，隐藏态返回 null
        var noDueList = new[] { new TodoItem { Text = "Unscheduled" } };
        Assert.Equal(
            new DateTime(2026, 12, 12, 0, 0, 1),
            TodoQuery.ComputeNextReminderWake(noDueList, notified, BaseNow, windowVisible: true));
        Assert.Null(TodoQuery.ComputeNextReminderWake(noDueList, notified, BaseNow, windowVisible: false));
    }

    // ---------- BUG-M04, BUG-M05 & BUG-L01: MonthlyAnchorDay, Wall-Clock DueAt & 9999-12-31 Clamping ----------

    [Fact]
    public void MonthlyAnchor_UpdatesOnUserDateEdit_ClearsOnNull_PreservesShortMonth_AndNormalizesDueAtKind()
    {
        var item = new TodoItem
        {
            Text = "Pay bill",
            Recurrence = TodoRecurrence.Monthly,
            DueAt = new DateTime(2026, 1, 10, 9, 0, 0, DateTimeKind.Local),
        };
        Assert.Equal(DateTimeKind.Unspecified, item.DueAt!.Value.Kind);
        TodoQuery.SyncMonthlyAnchorDay(item);
        Assert.Equal(10, item.MonthlyAnchorDay);

        var vm = new TodoViewModel(item);
        // 用户在 UI 主动将日期从 1月10日 改到 1月25日：锚日必须同步更新为 25
        vm.DueAt = new DateTime(2026, 1, 25, 9, 0, 0, DateTimeKind.Local);
        Assert.Equal(25, item.MonthlyAnchorDay);
        Assert.Equal(DateTimeKind.Unspecified, vm.DueAt!.Value.Kind);

        var nextFeb = TodoQuery.CreateNextOccurrence(item, new DateTime(2026, 1, 25));
        Assert.Equal(new DateTime(2026, 2, 25, 9, 0, 0), nextFeb.DueAt);

        // 先清期限再重设到 31 日：清空时重置 0，重设后更新为 31，跨 2 月短月仅改时间仍保留锚日 31
        vm.DueAt = null;
        Assert.Equal(0, item.MonthlyAnchorDay);
        vm.DueAt = new DateTime(2026, 1, 31, 9, 0, 0);
        Assert.Equal(31, item.MonthlyAnchorDay);

        var febClamped = TodoQuery.CreateNextOccurrence(item, new DateTime(2026, 1, 31));
        Assert.Equal(new DateTime(2026, 2, 28, 9, 0, 0), febClamped.DueAt);
        Assert.Equal(31, febClamped.MonthlyAnchorDay);
        var febVm = new TodoViewModel(febClamped);
        febVm.DueAt = new DateTime(2026, 2, 28, 14, 30, 0); // 仅改同一天的时分，保留短月锚日 31
        Assert.Equal(31, febClamped.MonthlyAnchorDay);

        // Utc 输入自动转为本地钟面 Unspecified
        var utcSample = new DateTime(2026, 5, 1, 1, 0, 0, DateTimeKind.Utc);
        vm.DueAt = utcSample;
        Assert.Equal(DateTimeKind.Unspecified, vm.DueAt!.Value.Kind);
        Assert.Equal(utcSample.ToLocalTime().Ticks, vm.DueAt!.Value.Ticks);

        // BUG-L01：9999-12-31 重复推算安全钳制不抛异常
        var maxDue = new DateTime(9999, 12, 31, 9, 30, 0);
        foreach (var rec in new[] { TodoRecurrence.Daily, TodoRecurrence.Workdays, TodoRecurrence.Weekly, TodoRecurrence.Monthly })
        {
            var clamped = TodoQuery.ComputeNextDue(maxDue, rec, new DateTime(9999, 12, 31), monthlyAnchorDay: 31);
            Assert.Equal(new DateTime(9999, 12, 31, 9, 30, 0), clamped);
        }
    }

    // ---------- Upgrade 2.5: BuildReviewMarkdown ----------

    [Fact]
    public void BuildReviewMarkdown_AggregatesDailyAndWeeklyCompletedAndPendingTasks()
    {
        var prevLang = Loc.Lang;
        try
        {
            Loc.Init("zh");
            var doneToday = new TodoItem
            {
                Text = "修复详情丢稿缺陷",
                IsDone = true,
                Priority = 3,
                CompletedAt = new DateTime(2026, 12, 11, 16, 20, 0),
            };
            var doneMonday = new TodoItem
            {
                Text = "完成架构盘点",
                IsDone = true,
                Priority = 2,
                CompletedAt = new DateTime(2026, 12, 7, 11, 0, 0), // 同周周一
            };
            var doneLastWeek = new TodoItem
            {
                Text = "上周旧任务",
                IsDone = true,
                CompletedAt = new DateTime(2026, 12, 6, 18, 0, 0), // 上周日
            };
            var activeWithDoneSub = new TodoItem
            {
                Text = "v1.2 发布准备",
                IsDone = false,
                DueAt = new DateTime(2026, 12, 14, 10, 0, 0),
                Children =
                [
                    new TodoItem
                    {
                        Text = "编写回归测试",
                        IsDone = true,
                        CompletedAt = new DateTime(2026, 12, 11, 17, 5, 0),
                    },
                    new TodoItem
                    {
                        Text = "整理更新日志",
                        IsDone = false,
                    },
                ],
            };

            var roots = new[] { doneToday, doneMonday, doneLastWeek, activeWithDoneSub };

            var daily = TodoQuery.BuildReviewMarkdown(roots, BaseNow, weekly: false);
            Assert.Contains("2026-12-11", daily);
            Assert.Contains("修复详情丢稿缺陷", daily);
            Assert.Contains("编写回归测试", daily);
            Assert.DoesNotContain("完成架构盘点", daily);
            Assert.DoesNotContain("上周旧任务", daily);
            Assert.Contains("v1.2 发布准备", daily);
            Assert.Contains("整理更新日志", daily);

            var weekly = TodoQuery.BuildReviewMarkdown(roots, BaseNow, weekly: true);
            Assert.Contains("2026-12-07 ~ 2026-12-13", weekly);
            Assert.Contains("修复详情丢稿缺陷", weekly);
            Assert.Contains("完成架构盘点", weekly);
            Assert.DoesNotContain("上周旧任务", weekly);

            Loc.Init("en");
            var enDaily = TodoQuery.BuildReviewMarkdown(roots, BaseNow, weekly: false);
            Assert.Contains("# Daily Review · 2026-12-11", enDaily);
            Assert.Contains("## Completed", enDaily);
            Assert.Contains("## Pending & Upcoming", enDaily);
        }
        finally
        {
            Loc.Init(prevLang);
        }
    }

    // ---------- BUG-H13 & BUG-H14: Mixed-DPI RestoreWindowBounds & Monitor Visibility Pure Logic ----------

    [Fact]
    public void ResolveMixedDpiRestoreBounds_PreservesSecondaryLowDpiMonitorAcrossHighDpiPrimary()
    {
        // 主屏 200% DPI [0..3840, 0..2160] + 副屏 100% DPI [3840..5760, 0..1080]
        var primary200 = (new Native.RECT { left = 0, top = 0, right = 3840, bottom = 2160 }, true, 192u);
        var secondary100 = (new Native.RECT { left = 3840, top = 0, right = 5760, bottom = 1080 }, false, 96u);
        var monitors = new[] { primary200, secondary100 };

        // 窗口保存在 100% 副屏物理坐标 (4000, 100)，逻辑尺寸 620x680：即使从 200% 主屏启动也不得误判越界重置
        var restored = MainWindow.ResolveMixedDpiRestoreBounds(
            winX: 4000, winY: 100, winW: 620, winH: 680,
            minW: 440, minH: 520, defaultW: 620, defaultH: 680,
            monitors, fallbackMonitor: (primary200.Item1, primary200.Item3));

        Assert.True(restored.Restored);
        Assert.Equal(4000, restored.PhysicalBounds.Left);
        Assert.Equal(100, restored.PhysicalBounds.Top);
        Assert.Equal(620, restored.PhysicalBounds.Width);
        Assert.Equal(680, restored.PhysicalBounds.Height);

        // 拔掉副屏后（仅剩 primary200）：自动回退到 fallback 屏工作区物理居中（620*2=1240, 680*2=1360）
        var unplugged = MainWindow.ResolveMixedDpiRestoreBounds(
            winX: 4000, winY: 100, winW: 620, winH: 680,
            minW: 440, minH: 520, defaultW: 620, defaultH: 680,
            [primary200], fallbackMonitor: (primary200.Item1, primary200.Item3));

        Assert.False(unplugged.Restored);
        Assert.Equal((3840 - 1240) / 2, unplugged.PhysicalBounds.Left);
        Assert.Equal((2160 - 1360) / 2, unplugged.PhysicalBounds.Top);
        Assert.False(MainWindow.IsPhysicalWindowVisibleOnMonitors(new Rect(4000, 100, 620, 680), [primary200]));
        Assert.True(MainWindow.IsPhysicalWindowVisibleOnMonitors(new Rect(4000, 100, 620, 680), monitors));
    }

    // ---------- BUG-M09: TodoPreviewLoader Small Image Width & Cache Invalidation on Overwrite ----------

    [Fact]
    public async Task TodoPreviewLoader_DoesNotUpscaleSmallImages_AndRefreshesWhenFileOverwritten()
    {
        using var sb = new SandboxScope();
        var todoId = Guid.NewGuid();
        var smallPng = CreateSolidPng(48, 32, r: 20, g: 180, b: 90);
        var stored = Attachments.AddCopyBytes(todoId, smallPng, ".png")!;
        var fullPath = Attachments.GetPath(todoId, stored)!;

        var loader = new TodoPreviewLoader(8);
        var img1 = await loader.LoadAsync(todoId, stored, CancellationToken.None) as BitmapSource;
        Assert.NotNull(img1);
        Assert.Equal(48, img1!.PixelWidth); // 小图保持 48px 原生宽度，不被强拉到 300px

        // 同路径覆盖为 600x400 大图并推进 LastWriteTimeUtc：缓存键变化应重新解码并按 300px 缩略
        var largePng = CreateSolidPng(600, 400, r: 220, g: 50, b: 50);
        File.WriteAllBytes(fullPath, largePng);
        File.SetLastWriteTimeUtc(fullPath, DateTime.UtcNow.AddSeconds(10));

        var img2 = await loader.LoadAsync(todoId, stored, CancellationToken.None) as BitmapSource;
        Assert.NotNull(img2);
        Assert.Equal(300, img2!.PixelWidth);
        Assert.NotSame(img1, img2);
    }

    // ---------- WPF STA Integration: Detail Flush, Depth Guard, Recurrence Retract, Pin, Ctrl+Z, QuickParse, Review ----------

    [Fact]
    public void MainWindow_V12Workflows_AndBugfixes_EndToEndOnSta()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"),
            """{"Language":"zh","MinimizeToTray":false,"LastTool":"todo","FirstRunGuideShown":true}""");

        WpfStaHost.Run(() =>
        {
            var win = CreateShownWindow();
            try
            {
                using var keySrc = new HwndSource(0, 0, 0, 0, 0, "v12key", IntPtr.Zero);
                var previewKeyDown = typeof(MainWindow).GetMethod("Window_PreviewKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var previewTextInput = typeof(MainWindow).GetMethod("Window_PreviewTextInput", BindingFlags.Instance | BindingFlags.NonPublic)!;

                // 1) BUG-H12 & BUG-M03：创建卡限高 320，UndoToast 位于 RootGrid 顶层且排在 DetailOverlay 之后
                var newDetailsPanel = (Border)win.FindName("NewDetailsPanel");
                Assert.Equal(320.0, newDetailsPanel.MaxHeight);
                var rootGrid = (Grid)win.FindName("RootGrid");
                var detailOverlay = (Grid)win.FindName("DetailOverlay");
                var undoToast = (Border)win.FindName("UndoToast");
                Assert.True(rootGrid.Children.IndexOf(undoToast) > rootGrid.Children.IndexOf(detailOverlay));

                // 2) Upgrade 1.3a：标题栏 PinBtn 切换置顶 + AutomationProperties.Name
                var pinBtn = (ToggleButton)win.FindName("PinBtn");
                Assert.False(win.Topmost);
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(pinBtn)));
                win.SetAlwaysOnTop(true);
                Assert.True(win.Topmost);
                Assert.True(pinBtn.IsChecked);
                win.ToggleAlwaysOnTop();
                Assert.False(win.Topmost);
                Assert.False(pinBtn.IsChecked);

                // 3) Upgrade 2.1b：快速输入自然语言解析落库（无冲突时自动赋截止/提醒/优先级/重复）
                var inputBox = (TextBox)win.FindName("InputBox");
                var addBtn = (Button)win.FindName("AddBtn");
                inputBox.Text = "明天 16:30 提交发版清单 !高 #发布 每天";
                addBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                var created = Assert.Single(all);
                Assert.Equal("提交发版清单 #发布", created.Text);
                Assert.Equal(3, created.Priority);
                Assert.Equal(TodoRecurrence.Daily, created.Recurrence);
                Assert.Equal(DateTime.Today.AddDays(1).AddHours(16).AddMinutes(30), created.DueAt);
                Assert.True(created.Remind);

                // 4) Upgrade 1.1：QuickUpcomingBtn 筛选命中明天到期的任务
                var quickUpcoming = (ToggleButton)win.FindName("QuickUpcomingBtn");
                quickUpcoming.IsChecked = true;
                var view = GetField<ObservableCollection<TodoViewModel>>(win, "_view");
                Assert.Single(view);
                quickUpcoming.IsChecked = false;

                // 5) BUG-H01 & BUG-M01：详情浮层未失焦编辑在重入切换与 FlushTodoOnClose 时均不丢失
                Invoke(win, "OpenDetail", created);
                var detailTitleBox = (TextBox)win.FindName("DetailTitleBox");
                var detailNotesBox = (TextBox)win.FindName("DetailNotesBox");
                detailTitleBox.Text = "提交发版清单 v2 #发布";
                detailNotesBox.Text = "第一行备注";
                // 未失焦直接 FlushTodoOnClose：修改必须写入 VM 与磁盘
                win.FlushTodoOnClose();
                Assert.Equal("提交发版清单 v2 #发布", created.Text);
                Assert.Equal("第一行备注", created.Details);
                Assert.Equal("提交发版清单 v2 #发布", Assert.Single(TodoStorage.Load()).Text);

                // BUG-M06：InsertMdImage 替换选区并保持 TextBox 撤销栈
                detailNotesBox.Focus();
                detailNotesBox.Select(0, 3); // 选中「第一行」
                win.InsertMdImage(detailNotesBox, "shot.png");
                Assert.DoesNotContain("第一行", detailNotesBox.Text);
                Assert.Contains("(shot.png)", detailNotesBox.Text);
                Assert.True(detailNotesBox.CanUndo);

                // 6) Upgrade 1.4b & Upgrade 2.5：详情提前提醒下拉 + 完成时间展示
                var advCombo = (ComboBox)win.FindName("DetailRemindAdvanceCombo");
                advCombo.SelectedIndex = 2; // 0, 5, 15 -> 15 分钟
                Assert.Equal(15, created.RemindAdvanceMinutes);
                created.IsDone = true;
                var detailMeta = (TextBlock)win.FindName("DetailMetaText");
                Assert.Contains(Loc.F("Todo.CompletedAtFmt", created.CompletedText), detailMeta.Text);
                Invoke(win, "CloseDetail");

                // 7) BUG-H08 & BUG-M02：重复任务派生下一期 -> 编辑下一期后取消完成走可撤销删除（不直接物理毁数据）
                Assert.Equal(2, all.Count); // spawned + completed
                var spawned = all.First(v => !v.IsDone);
                spawned.Details = "用户在下一期新写的宝贵笔记";
                created.IsDone = false; // 取消完成 T1 -> 因 spawned 被编辑，应进入 _pendingUndo 而非永久销毁
                Assert.Equal(Visibility.Visible, undoToast.Visibility);
                Assert.Single(all);

                // 8) Upgrade 1.4a：按 Ctrl+Z 撤销刚才的删除，被编辑的下一期完整复活
                win.UndoPendingDelete();
                Assert.Equal(2, all.Count);
                Assert.Contains(all, v => v.Details == "用户在下一期新写的宝贵笔记");

                // 若下一期自身已完成，取消完成上一期仅解绑而不删已完成的下一期
                var t1 = new TodoViewModel(new TodoItem
                {
                    Text = "周期巡检",
                    Recurrence = TodoRecurrence.Daily,
                    DueAt = DateTime.Today.AddHours(9),
                });
                Invoke(win, "Attach", t1);
                all.Insert(0, t1);
                t1.IsDone = true;
                var t2 = all.First(v => v.Id == t1.Item.SpawnedNextId);
                t2.IsDone = true; // T2 也完成了
                var countBeforeUncheck = all.Count;
                t1.IsDone = false;
                Assert.Equal(countBeforeUncheck, all.Count);
                Assert.Null(t1.Item.SpawnedNextId);
                Assert.False(t1.Item.RecurrenceSpawned);

                // 9) BUG-H02：树深上限 MaxTodoDepth=16 拦截超深子树合并
                TodoViewModel BuildChain(int depthNodes)
                {
                    var rootItem = new TodoItem { Text = "D0" };
                    var cur = rootItem;
                    for (int i = 1; i < depthNodes; i++)
                    {
                        var child = new TodoItem { Text = "D" + i };
                        cur.Children.Add(child);
                        cur = child;
                    }
                    return new TodoViewModel(rootItem);
                }

                var treeA = BuildChain(10); // Level 0..9，最深叶子 Level=9
                var treeB = BuildChain(10); // 相对高度 9
                Invoke(win, "Attach", treeA);
                Invoke(win, "Attach", treeB);
                all.Add(treeA);
                all.Add(treeB);
                var leafA = treeA.Flatten().Last();
                Assert.Equal(9, leafA.Level);
                Assert.False(MainWindow.CanMoveSubtreeTo(treeB, leafA)); // 9 + 1 + 9 = 19 >= 16
                win.MoveTaskTo(treeB, leafA);
                Assert.Null(treeB.Parent); // 被深度守卫拦截，未合并成 20 层

                // 10) BUG-H11：DetailOverlay 打开且焦点意外落到后台 InputBox 时，后台文本输入与按键被拦截
                Invoke(win, "OpenDetail", t1);
                WpfStaHost.Pump();
                inputBox.Focus();
                var textBefore = inputBox.Text;
                var tiArgs = new TextCompositionEventArgs(Keyboard.PrimaryDevice,
                    new TextComposition(InputManager.Current, inputBox, "X"))
                {
                    RoutedEvent = UIElement.PreviewTextInputEvent,
                };
                previewTextInput.Invoke(win, [win, tiArgs]);
                Assert.True(tiArgs.Handled);
                Assert.Equal(textBefore, inputBox.Text);
                Invoke(win, "CloseDetail");

                // 11) BUG-M14：提醒横幅显示期间任务完成自动收起横幅，且 SnoozeTaskBy 拒绝篡改已完成任务
                var remTask = new TodoViewModel(new TodoItem
                {
                    Text = "即将开会",
                    DueAt = DateTime.Now.AddMinutes(10),
                    Remind = true,
                    RemindAdvanceMinutes = 15,
                });
                Invoke(win, "Attach", remTask);
                all.Insert(0, remTask);
                Invoke(win, "CheckReminders");
                var bannerHost = (Grid)win.FindName("BannerHost");
                Assert.Equal(Visibility.Visible, bannerHost.Visibility);
                var dueBeforeDone = remTask.DueAt;
                remTask.IsDone = true;
                Assert.False(GetField<bool>(win, "_reminderShowing"));
                win.SnoozeTaskBy(remTask, DateTime.Now.AddHours(2));
                Assert.Equal(dueBeforeDone, remTask.DueAt); // 已完成任务绝不被推迟篡改

                // 12) BUG-H09：WM_POWERBROADCAST (PBT_APMRESUMEAUTOMATIC) 调度唤醒立即检查到期提醒
                var wakeTask = new TodoViewModel(new TodoItem
                {
                    Text = "休眠唤醒提醒",
                    DueAt = DateTime.Now.AddMinutes(-1),
                    Remind = true,
                });
                Invoke(win, "Attach", wakeTask);
                all.Insert(0, wakeTask);
                var wndProc = typeof(MainWindow).GetMethod("WndProc", BindingFlags.Instance | BindingFlags.NonPublic)!;
                object[] powerArgs = [IntPtr.Zero, 0x0218, (IntPtr)0x0012, IntPtr.Zero, false];
                wndProc.Invoke(win, powerArgs);
                WpfStaHost.Pump();
                Assert.Contains(wakeTask.Id, GetField<HashSet<Guid>>(win, "_notified"));

                // 13) Upgrade 2.5：点击底部 ReviewBtn 一键切换到笔记页并载入复盘 Markdown
                var reviewTask = win.OpenReviewInNotesAsync(weekly: false);
                WpfStaHost.Pump();
                Assert.True(reviewTask.Result);
                var mdView = GetField<MdToolView>(win, "_mdView");
                Assert.NotNull(mdView);
                var mdEditor = (TextBox)mdView!.FindName("Editor")!;
                Assert.Contains("今日复盘", mdEditor.Text);
                Assert.Contains("提交发版清单 v2 #发布", mdEditor.Text);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    // ---------- BUG-H07 & BUG-M13a: Backup Pre-import Flush & Single-Instance Mutex Retention on Restart Failure ----------

    [Fact]
    public void Backup_ExportAndPreimportPackUnfocusedDetailAndDirtyDraft_AndKeepUndoAttachmentInSafetyCopy()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"),
            """{"Language":"zh","MinimizeToTray":false,"LastTool":"todo","FirstRunGuideShown":true}""");
        var t1 = new TodoItem { Text = "原始标题" };
        var t2 = new TodoItem { Text = "待删带图任务" };
        var att = Attachments.AddCopyBytes(t2.Id, CreateSolidPng(10, 10), ".png")!;
        TodoStorage.Save([t1, t2]);

        var tempDir = Path.Combine(Path.GetTempPath(), "jb-v12-bak-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var preimportRoot = DataBackup.TempRoot;
        var preimportsBefore = Directory.GetFiles(preimportRoot, "JeffBox-preimport-*.zip").ToHashSet(StringComparer.OrdinalIgnoreCase);

        try
        {
            WpfStaHost.Run(() =>
            {
                var win = CreateShownWindow();
                try
                {
                    var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                    var vm1 = all.First(x => x.Id == t1.Id);
                    var vm2 = all.First(x => x.Id == t2.Id);

                    // 笔记写入未到 1.5s 防抖期的脏内容
                    var md = (MdToolView)Invoke(win, "EnsureMdView")!;
                    ((TextBox)md.FindName("Editor")!).Text = "未满1.5秒的笔记草稿";
                    Assert.True(md.IsDirty);

                    // vm2 进入 5s 删除撤销期（磁盘附件仍在）
                    win.DeleteWithUndo([vm2]);

                    // 打开 vm1 详情修改标题但不失焦
                    Invoke(win, "OpenDetail", vm1);
                    ((TextBox)win.FindName("DetailTitleBox")).Text = "未失焦的新标题";

                    // 导出备份：必须同时包含未失焦新标题与未落盘笔记草稿（反序列化校验中文内容）
                    var exportZip = Path.Combine(tempDir, "export.zip");
                    win.ExportBackup(exportZip);
                    using (var z = ZipFile.OpenRead(exportZip))
                    {
                        using var ts = new StreamReader(z.GetEntry("todos.json")!.Open(), Encoding.UTF8);
                        var exportedTodos = JsonSerializer.Deserialize(ts.ReadToEnd(), TodoJsonContext.Default.ListTodoItem)!;
                        Assert.Equal("未失焦的新标题", Assert.Single(exportedTodos).Text);

                        using var ds = new StreamReader(z.GetEntry("md-drafts/draft.json")!.Open(), Encoding.UTF8);
                        using var draftDoc = JsonDocument.Parse(ds.ReadToEnd());
                        Assert.Equal("未满1.5秒的笔记草稿", draftDoc.RootElement.GetProperty("Content").GetString());

                        // 5s 撤销期内附件尚未物理删除，安全打包在内可救援
                        Assert.NotNull(z.GetEntry($"attachments/{t2.Id:N}/{att}"));
                    }

                    // 再次修改详情标题（未失焦）与笔记草稿（未满 1.5s），并测试导入前安全副本 ExportToTemp 先打包再清理撤销期附件
                    ((TextBox)win.FindName("DetailTitleBox")).Text = "导入前未失焦标题v2";
                    ((TextBox)md.FindName("Editor")!).Text = "导入前未满1.5秒草稿v2";
                    DataBackup.OnRemovingExtra = _ => throw new IOException("injected restore failure");
                    File.WriteAllText(sb.PathInData("extra.txt"), "trigger");
                    try
                    {
                        var incomingZip = Path.Combine(tempDir, "incoming.zip");
                        using (var iz = ZipFile.Open(incomingZip, ZipArchiveMode.Create))
                        {
                            using var s = new StreamWriter(iz.CreateEntry("todos.json").Open(), new UTF8Encoding(false));
                            s.Write(JsonSerializer.Serialize(new List<TodoItem> { new() { Text = "FromBackup" } }, TodoJsonContext.Default.ListTodoItem));
                        }

                        var importTask = win.ImportBackupFromPathAsync(incomingZip, skipConfirm: true, shutdownApp: false);
                        while (ThemeDialog.TryHandleEscape()) { }
                        for (int i = 0; i < 40 && !importTask.IsCompleted; i++) WpfStaHost.Pump();
                        Assert.False(importTask.Result);

                        var newPreimport = Directory.GetFiles(preimportRoot, "JeffBox-preimport-*.zip")
                            .First(f => !preimportsBefore.Contains(f));
                        using var pz = ZipFile.OpenRead(newPreimport);
                        using var pts = new StreamReader(pz.GetEntry("todos.json")!.Open(), Encoding.UTF8);
                        var preTodos = JsonSerializer.Deserialize(pts.ReadToEnd(), TodoJsonContext.Default.ListTodoItem)!;
                        Assert.Equal("导入前未失焦标题v2", Assert.Single(preTodos).Text);
                        using var pds = new StreamReader(pz.GetEntry("md-drafts/draft.json")!.Open(), Encoding.UTF8);
                        using var pDraftDoc = JsonDocument.Parse(pds.ReadToEnd());
                        Assert.Equal("导入前未满1.5秒草稿v2", pDraftDoc.RootElement.GetProperty("Content").GetString());
                        // 导入前安全副本打完之后才执行 CancelTodoPendingSave，故安全副本里完好保留了 5s 撤销期附件！
                        Assert.NotNull(pz.GetEntry($"attachments/{t2.Id:N}/{att}"));
                    }
                    finally
                    {
                        DataBackup.OnRemovingExtra = null;
                    }
                }
                finally
                {
                    CleanupWindow(win);
                }
            });
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            if (Directory.Exists(preimportRoot))
            {
                foreach (var f in Directory.GetFiles(preimportRoot, "JeffBox-preimport-*.zip"))
                {
                    if (!preimportsBefore.Contains(f))
                    {
                        try { File.Delete(f); } catch { }
                    }
                }
            }
        }
    }
}

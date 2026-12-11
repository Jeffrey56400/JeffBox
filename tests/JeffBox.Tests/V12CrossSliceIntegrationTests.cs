using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace JeffBox.Tests;

/// <summary>
/// v1.2 跨模块集成回归测试：
/// 1) 标题栏 Pin 置顶开关与 AppSettings.AlwaysOnTop 启动加载及持久化联动；
/// 2) 设置页「跟随系统 (system)」主题单选按钮与 WM_SETTINGCHANGE (ImmersiveColorSet) 实时刷新联动；
/// 3) 单实例 IPC QUIT 请求与 MainWindow.HandleExternalQuitRequest 优雅刷盘（未失焦详情、脏笔记草稿、防抖待办/启动器）且不弹阻塞框退出；
/// 4) 备份恢复期间 AppSettings / TodoStorage / LauncherStorage 三重写盘抑制（BUG-M13）及启动延迟静默自动备份（Upgrade 1.5）；
/// 5) 待办详情预览（NotesPreviewPanel）与新建预览（NewPreviewPanel）交互式任务复选框点击回写 Notes 并保留 Undo 历史。
/// </summary>
public class V12CrossSliceIntegrationTests
{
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
        LauncherStorage.ResetForTests();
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

    [Fact]
    public void AlwaysOnTop_LoadsFromAppSettingsOnStartup_AndPersistsOnToggle()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"),
            """{"Language":"zh","AlwaysOnTop":true,"MinimizeToTray":false,"FirstRunGuideShown":true}""");

        WpfStaHost.Run(() =>
        {
            var win = CreateShownWindow();
            try
            {
                var pinBtn = (ToggleButton)win.FindName("PinBtn");
                Assert.True(win.IsAlwaysOnTop);
                Assert.True(win.Topmost);
                Assert.True(pinBtn.IsChecked);

                // 点击标题栏 Pin 按钮取消置顶 -> 立即落盘 AlwaysOnTop = false
                pinBtn.IsChecked = false;
                pinBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(win.IsAlwaysOnTop);
                Assert.False(win.Topmost);
                Assert.False(AppSettings.Load().AlwaysOnTop);

                // 再次切换置顶 -> 立即落盘 AlwaysOnTop = true
                win.ToggleAlwaysOnTop();
                Assert.True(win.IsAlwaysOnTop);
                Assert.True(win.Topmost);
                Assert.True(pinBtn.IsChecked);
                Assert.True(AppSettings.Load().AlwaysOnTop);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void FollowSystemTheme_SettingsRadio_And_WmSettingChange_ImmersiveColorSet_RefreshThemeDynamically()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"),
            """{"Language":"zh","Theme":"light","MinimizeToTray":false,"FirstRunGuideShown":true}""");

        bool systemDark = true;
        Theme.SystemUsesDarkOverride = () => systemDark;
        try
        {
            WpfStaHost.Run(() =>
            {
                var win = CreateShownWindow();
                try
                {
                    Invoke(win, "ShowSettings");
                    var setThemeSystem = (RadioButton)win.FindName("SetThemeSystem");
                    var setThemeLight = (RadioButton)win.FindName("SetThemeLight");
                    var setThemeDark = (RadioButton)win.FindName("SetThemeDark");
                    Assert.Equal(Loc.Get("Shell.ThemeSystem"), setThemeSystem.Content);

                    setThemeSystem.IsChecked = true;
                    WpfStaHost.Pump();

                    Assert.Equal(Theme.System, AppSettings.Current.Theme);
                    Assert.Equal(Theme.System, AppSettings.Load().Theme);
                    Assert.Equal(Theme.System, Theme.RequestedMode);
                    Assert.Equal(Theme.Dark, Theme.Current);
                    Assert.True(setThemeSystem.IsChecked);
                    Assert.False(setThemeLight.IsChecked);
                    Assert.False(setThemeDark.IsChecked);

                    var wndProc = typeof(MainWindow).GetMethod("WndProc", BindingFlags.Instance | BindingFlags.NonPublic)!;

                    // Windows 切回浅色：无关的 WM_SETTINGCHANGE ("Environment") 不应误刷新，ImmersiveColorSet 则立即切换为浅色
                    systemDark = false;
                    IntPtr envPtr = Marshal.StringToHGlobalUni("Environment");
                    try
                    {
                        object[] envArgs = [IntPtr.Zero, 0x001A, IntPtr.Zero, envPtr, false];
                        wndProc.Invoke(win, envArgs);
                        WpfStaHost.Pump();
                        Assert.Equal(Theme.Dark, Theme.Current);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(envPtr);
                    }

                    IntPtr immersivePtr = Marshal.StringToHGlobalUni("ImmersiveColorSet");
                    try
                    {
                        object[] themeArgs = [IntPtr.Zero, 0x001A, IntPtr.Zero, immersivePtr, false];
                        wndProc.Invoke(win, themeArgs);
                        WpfStaHost.Pump();
                        Assert.Equal(Theme.Light, Theme.Current);

                        // Windows 再次切到深色
                        systemDark = true;
                        object[] themeArgs2 = [IntPtr.Zero, 0x001A, IntPtr.Zero, immersivePtr, false];
                        wndProc.Invoke(win, themeArgs2);
                        WpfStaHost.Pump();
                        Assert.Equal(Theme.Dark, Theme.Current);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(immersivePtr);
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
            Theme.SystemUsesDarkOverride = null;
            Theme.Apply(Theme.Light);
        }
    }

    [Fact]
    public void SingleInstanceIpcQuit_FlushesUnfocusedDetail_DirtyDraft_TodoAndLauncher_WithoutBlockingDialog()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"),
            """{"Language":"zh","MinimizeToTray":true,"FirstRunGuideShown":true}""");
        var initTodo = new TodoItem { Text = "初始任务", Details = "旧备注" };
        TodoStorage.Save([initTodo]);

        var pipeSuffix = ".quit-" + Guid.NewGuid().ToString("N")[..8];
        bool shutdownInvoked = false;

        WpfStaHost.Run(() =>
        {
            var win = CreateShownWindow();
            MainWindow.ShutdownAppForTests = () => shutdownInvoked = true;
            using var ipc = SingleInstanceIpc.StartServer(pipeSuffix, _ => { });
            ipc.QuitRequested += () => win.Dispatcher.BeginInvoke(() => win.HandleExternalQuitRequest(shutdownApplication: true));

            try
            {
                // 1) 打开详情修改标题与备注但故意不失焦
                var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                var vm = Assert.Single(all);
                Invoke(win, "OpenDetail", vm);
                ((TextBox)win.FindName("DetailTitleBox")).Text = "安装器退出前未失焦新标题";
                ((TextBox)win.FindName("DetailNotesBox")).Text = "安装器退出前未失焦新备注";

                // 2) 笔记页产生脏草稿（尚未到 1.5s 防抖保存，且常规关窗会弹确认弹窗并因 MinimizeToTray 拒绝退出）
                var mdView = (MdToolView)Invoke(win, "EnsureMdView")!;
                ((TextBox)mdView.FindName("Editor")!).Text = "升级安装前未保存的重要草稿内容";
                Assert.True(mdView.IsDirty);

                // 3) 启动器产生 300ms 防抖挂起保存
                var launcherData = new LauncherData
                {
                    Categories =
                    {
                        new LaunchCategory
                        {
                            Id = "dev",
                            Name = "开发",
                            Items = { new LaunchItem { Name = "PowerShell", Path = "powershell.exe" } },
                        },
                    },
                };
                LauncherStorage.ScheduleSave(launcherData);

                // 4) 通过命名管道发送真实 QUIT 指令（模拟 JeffBox.exe --quit）
                Assert.True(SingleInstanceIpc.SendQuitToRunningInstance(pipeSuffix));
                for (int i = 0; i < 40 && !shutdownInvoked; i++)
                {
                    Thread.Sleep(15);
                    WpfStaHost.Pump();
                }

                Assert.True(shutdownInvoked);
                Assert.False(ThemeDialog.IsOpen); // 绝不卡在未保存确认模态框

                var savedTodo = Assert.Single(TodoStorage.Load());
                Assert.Equal("安装器退出前未失焦新标题", savedTodo.Text);
                Assert.Equal("安装器退出前未失焦新备注", savedTodo.Details);

                Assert.True(MdDraftStore.HasPendingDraft());
                var draft = MdDraftStore.TryLoad();
                Assert.NotNull(draft);
                Assert.Equal("升级安装前未保存的重要草稿内容", draft!.Content);

                var savedLauncher = LauncherStorage.Load();
                Assert.Contains(savedLauncher.Categories.SelectMany(c => c.Items), i => i.Name == "PowerShell");
            }
            finally
            {
                MainWindow.ShutdownAppForTests = null;
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void BackupRestore_EngagesSuppressSaveForRestoreAcrossAllStorages_AndScheduledAutoBackupRespectsLifecycle()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"),
            """{"Language":"zh","Theme":"light","MinimizeToTray":false,"FirstRunGuideShown":true}""");
        TodoStorage.Save([new TodoItem { Text = "旧待办" }]);
        LauncherStorage.Save(new LauncherData
        {
            Categories = { new LaunchCategory { Name = "旧分类", Items = { new LaunchItem { Name = "OldTool", Path = "cmd.exe" } } } },
        });

        var workDir = Path.Combine(sb.TempDir, "backup-src");
        Directory.CreateDirectory(workDir);
        var backupZip = Path.Combine(workDir, "restore.zip");
        using (var zip = ZipFile.Open(backupZip, ZipArchiveMode.Create))
        {
            void WriteJsonEntry(string entryName, string content)
            {
                using var s = new StreamWriter(zip.CreateEntry(entryName).Open(), new UTF8Encoding(false));
                s.Write(content);
            }

            WriteJsonEntry("settings.json", """{"Language":"en","Theme":"dark","AlwaysOnTop":true,"MinimizeToTray":false,"FirstRunGuideShown":true}""");
            WriteJsonEntry("todos.json", JsonSerializer.Serialize(new List<TodoItem> { new() { Text = "备份恢复的待办" } }, TodoJsonContext.Default.ListTodoItem));
            WriteJsonEntry("tools.json", JsonSerializer.Serialize(new LauncherData
            {
                Categories = { new LaunchCategory { Name = "恢复分类", Items = { new LaunchItem { Name = "RestoredTool", Path = "notepad.exe" } } } },
            }, LauncherJsonContext.Default.LauncherData));
        }

        WpfStaHost.Run(() =>
        {
            var win = CreateShownWindow();
            try
            {
                // 1) 验证启动后异步自动备份调度：取消令牌触发时不产出，正常到期时生成 auto-yyyyMMdd.zip
                using (var cancelledCts = new CancellationTokenSource())
                {
                    cancelledCts.Cancel();
                    var cancelledRes = win.RunScheduledAutoBackupAsync(TimeSpan.FromMilliseconds(50), sb.DataDir, cancelledCts.Token).GetAwaiter().GetResult();
                    Assert.False(cancelledRes);
                    Assert.Empty(DataBackup.ListAutoBackups());
                }

                using (var activeCts = new CancellationTokenSource())
                {
                    var autoRes = win.RunScheduledAutoBackupAsync(TimeSpan.FromMilliseconds(10), sb.DataDir, activeCts.Token).GetAwaiter().GetResult();
                    Assert.True(autoRes);
                    Assert.Single(DataBackup.ListAutoBackups());
                }

                // 2) 执行全量恢复（shutdownApp: false 模拟新进程拉起前/旧进程收尾窗口期）
                var restoreTask = win.ImportBackupFromPathAsync(backupZip, skipConfirm: true, shutdownApp: false);
                for (int i = 0; i < 40 && !restoreTask.IsCompleted; i++) WpfStaHost.Pump();
                Assert.True(restoreTask.Result);

                Assert.True(TodoStorage.SuppressSaveForRestore);
                Assert.True(AppSettings.SuppressSaveForRestore);
                Assert.True(LauncherStorage.SuppressSaveForRestore);

                // 恢复完成后的旧实例若试图把旧内存设置/待办/启动器写回磁盘，必须全部被拦截，绝不覆盖刚恢复的数据！
                AppSettings.Current.Theme = Theme.Light;
                AppSettings.Current.Save();
                TodoStorage.Save([new TodoItem { Text = "企图篡改的旧待办" }]);
                LauncherStorage.Save(new LauncherData
                {
                    Categories = { new LaunchCategory { Name = "企图篡改", Items = { new LaunchItem { Name = "StaleTool", Path = "calc.exe" } } } },
                });

                using var settingsDoc = JsonDocument.Parse(File.ReadAllText(sb.PathInData("settings.json")));
                Assert.Equal("dark", settingsDoc.RootElement.GetProperty("Theme").GetString());
                Assert.True(settingsDoc.RootElement.GetProperty("AlwaysOnTop").GetBoolean());

                using var todosDoc = JsonDocument.Parse(File.ReadAllText(sb.PathInData("todos.json")));
                Assert.Equal("备份恢复的待办", todosDoc.RootElement[0].GetProperty("Text").GetString());

                using var toolsDoc = JsonDocument.Parse(File.ReadAllText(sb.PathInData("tools.json")));
                Assert.Equal("RestoredTool",
                    toolsDoc.RootElement.GetProperty("Categories")[0].GetProperty("Items")[0].GetProperty("Name").GetString());
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void TodoDetailPreview_InteractiveTaskCheckbox_TogglesNotesPreservesUndoAndPersists()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"),
            """{"Language":"zh","MinimizeToTray":false,"FirstRunGuideShown":true}""");
        var initialNotes = "发版检查单：\n- [ ] 构建单文件产物\n- [x] 运行全量回归测试";
        var item = new TodoItem { Text = "v1.2 发布检查", Details = initialNotes };
        TodoStorage.Save([item]);

        WpfStaHost.Run(() =>
        {
            var win = CreateShownWindow();
            try
            {
                var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                var vm = Assert.Single(all);
                Invoke(win, "OpenDetail", vm);
                WpfStaHost.Pump();

                var previewBtn = (Button)win.FindName("PreviewBtn");
                var notesPreviewPanel = (StackPanel)win.FindName("NotesPreviewPanel");
                var detailNotesBox = (TextBox)win.FindName("DetailNotesBox");

                // 切到详情 Markdown 预览模式
                previewBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();

                Border GetTaskCheckbox(int childIndex)
                {
                    var row = Assert.IsType<StackPanel>(notesPreviewPanel.Children[childIndex]);
                    return Assert.IsType<Border>(row.Children[0]);
                }

                // 点击第 1 项未完成任务复选框：- [ ] -> - [x]
                var cb1 = GetTaskCheckbox(1);
                Assert.Equal(Cursors.Hand, cb1.Cursor);
                Assert.Null(cb1.Child);
                cb1.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonDownEvent,
                    Source = cb1,
                });
                WpfStaHost.Pump();

                Assert.Equal("发版检查单：\n- [x] 构建单文件产物\n- [x] 运行全量回归测试", vm.Details);
                Assert.Equal(vm.Details, detailNotesBox.Text);
                Assert.NotNull(GetTaskCheckbox(1).Child); // 预览即时重绘显示 ✓
                Assert.True(detailNotesBox.CanUndo);

                // 点击第 2 项已完成任务复选框：- [x] -> - [ ]
                var cb2 = GetTaskCheckbox(2);
                Assert.NotNull(cb2.Child);
                cb2.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonDownEvent,
                    Source = cb2,
                });
                WpfStaHost.Pump();

                Assert.Equal("发版检查单：\n- [x] 构建单文件产物\n- [ ] 运行全量回归测试", vm.Details);
                Assert.Null(GetTaskCheckbox(2).Child);

                // 刷盘校验持久化
                win.FlushTodoOnClose();
                Assert.Equal("发版检查单：\n- [x] 构建单文件产物\n- [ ] 运行全量回归测试", Assert.Single(TodoStorage.Load()).Details);

                // 切回编辑态仍可逐步 Ctrl+Z 撤销回初始文本
                previewBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                detailNotesBox.Undo();
                detailNotesBox.Undo();
                Assert.Equal(initialNotes, detailNotesBox.Text);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }
}

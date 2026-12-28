using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;

namespace JeffBox.Tests;

public class ShellTests
{
    static Dispatcher? _wpfDispatcher;
    static readonly object WpfLock = new();

    static Dispatcher EnsureWpfDispatcher()
    {
        lock (WpfLock)
        {
            if (_wpfDispatcher != null) return _wpfDispatcher;
            Exception? initErr = null;
            using var ready = new ManualResetEventSlim();
            var t = new Thread(() =>
            {
                try
                {
                    if (Application.Current == null)
                    {
                        TodoApp.App.SkipStartupForTests = true;
                        var app = new TodoApp.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                        app.InitializeComponent();
                        Theme.EnsureRegistered();
                    }
                    _wpfDispatcher = Dispatcher.CurrentDispatcher;
                }
                catch (Exception ex)
                {
                    initErr = ex;
                }
                finally
                {
                    ready.Set();
                }
                if (initErr == null)
                    Dispatcher.Run();
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            ready.Wait();
            if (initErr != null)
                throw new TargetInvocationException(initErr);
            return _wpfDispatcher!;
        }
    }

    static T RunOnWpf<T>(Func<Task<T>> work)
    {
        var d = EnsureWpfDispatcher();
        return d.InvokeAsync(work).Task.Unwrap().GetAwaiter().GetResult();
    }

    static void RunOnWpf(Action work)
    {
        var d = EnsureWpfDispatcher();
        d.Invoke(work);
    }

    static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null)
            throw new TargetInvocationException(failure);
    }

    [Fact]
    public void ImportBackup_DoesNotRewriteDirtyDraftOnClose()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "Keep" }]);
        MdDraftStore.Save(null, MdFileIo.Utf8NoBom, "draft-in-backup");
        var exportDir = Path.Combine(Path.GetTempPath(), "jb-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(exportDir);
        var zipPath = Path.Combine(exportDir, "backup.zip");
        try
        {
            DataBackup.Export(zipPath);
            RunOnWpf(async () =>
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
                try
                {
                    var ensure = typeof(MainWindow).GetMethod("EnsureMdView", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    var md = (MdToolView)ensure.Invoke(win, null)!;
                    var editor = (TextBox)md.FindName("Editor")!;
                    editor.Text = "editor-now";
                    var imported = await win.ImportBackupFromPathAsync(zipPath, skipConfirm: true, shutdownApp: false);
                    Assert.True(imported);

                    var closed = typeof(MdToolView).GetMethod("HostWindow_Closed", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    closed.Invoke(md, [win, EventArgs.Empty]);
                    var draft = MdDraftStore.TryLoad();
                    Assert.NotNull(draft);
                    Assert.Equal("draft-in-backup", draft!.Content);
                }
                finally
                {
                    while (ThemeDialog.TryHandleEscape()) { }
                    typeof(MainWindow).GetField("_forceExit", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .SetValue(win, true);
                    typeof(MainWindow).GetField("_mdCloseConfirmed", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .SetValue(win, true);
                    if (typeof(MainWindow).GetField("_mdView", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(win) is MdToolView mv)
                        typeof(MdToolView).GetMethod("SetDirty", BindingFlags.Instance | BindingFlags.NonPublic)!
                            .Invoke(mv, [false]);
                    if (win.IsLoaded) win.Close();
                }
                return true;
            });
        }
        finally
        {
            if (Directory.Exists(exportDir)) Directory.Delete(exportDir, true);
        }
    }

    [Fact]
    public void OpenExternalFiles_CancelStopsTheRestOfTheQueue()
    {
        using var sb = new SandboxScope();
        var first = sb.PathInData("a.md");
        var second = sb.PathInData("b.md");
        File.WriteAllText(first, "FILE-A", MdFileIo.Utf8NoBom);
        File.WriteAllText(second, "FILE-B", MdFileIo.Utf8NoBom);
        RunOnWpf(() =>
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
            try
            {
                var ensure = typeof(MainWindow).GetMethod("EnsureMdView", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var md = (MdToolView)ensure.Invoke(win, null)!;
                var editor = (TextBox)md.FindName("Editor")!;
                editor.Text = "local edit";

                win.OpenExternalFiles([first, second]);
                Assert.True(ThemeDialog.IsOpen);

                var cancel = FindVisualButtons(win).Last(b => Equals(b.Content, Loc.Get("Cancel")));
                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var waited = System.Diagnostics.Stopwatch.StartNew();
                while (ThemeDialog.IsOpen && waited.ElapsedMilliseconds < 2000)
                    PumpDispatcher();

                Assert.False(ThemeDialog.IsOpen);
                Assert.Equal("local edit", editor.Text);
            }
            finally
            {
                while (ThemeDialog.TryHandleEscape()) { }
                typeof(MainWindow).GetField("_forceExit", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(win, true);
                typeof(MainWindow).GetField("_mdCloseConfirmed", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(win, true);
                if (typeof(MainWindow).GetField("_mdView", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(win) is MdToolView mv)
                    typeof(MdToolView).GetMethod("SetDirty", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(mv, [false]);
                if (win.IsLoaded) win.Close();
            }
        });
    }

    static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    static IEnumerable<Button> FindVisualButtons(DependencyObject root)
    {
        int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is Button b) yield return b;
            foreach (var sub in FindVisualButtons(child)) yield return sub;
        }
    }

    [Fact]
    public void SessionEnding_FlushesPendingTodoSaveBeforePrompt()
    {
        using var sb = new SandboxScope();
        RunOnWpf(() =>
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
            try
            {
                var ensure = typeof(MainWindow).GetMethod("EnsureMdView", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var md = (MdToolView)ensure.Invoke(win, null)!;
                ((TextBox)md.FindName("Editor")!).Text = "dirty note";

                TodoStorage.ScheduleSave(() => [new TodoItem { Text = "flush-on-logoff" }]);
                var settings = (AppSettings)typeof(MainWindow)
                    .GetField("_settings", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(win)!;
                settings.Language = "en";

                var handler = typeof(MainWindow).GetMethod("App_SessionEnding", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var argsType = typeof(SessionEndingCancelEventArgs);
                var ctor = argsType.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .First(c => c.GetParameters().Length == 1);
                var args = (SessionEndingCancelEventArgs)ctor.Invoke([ReasonSessionEnding.Logoff]);
                handler.Invoke(win, [Application.Current, args]);

                Assert.Contains(TodoStorage.Load(), item => item.Text == "flush-on-logoff");
                Assert.Equal("en", AppSettings.Load().Language);
            }
            finally
            {
                while (ThemeDialog.TryHandleEscape()) { }
                if (typeof(MainWindow).GetField("_mdView", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(win) is MdToolView mv)
                    typeof(MdToolView).GetMethod("SetDirty", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(mv, [false]);
                typeof(MainWindow).GetField("_forceExit", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(win, true);
                typeof(MainWindow).GetField("_mdCloseConfirmed", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(win, true);
                if (win.IsLoaded) win.Close();
            }
        });
    }

    [Fact]
    public void SessionEnding_WritesDirtyMarkdownDraftImmediately()
    {
        using var sb = new SandboxScope();
        RunOnWpf(() =>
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
            try
            {
                var ensure = typeof(MainWindow).GetMethod("EnsureMdView", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var md = (MdToolView)ensure.Invoke(win, null)!;
                var editor = (TextBox)md.FindName("Editor")!;
                editor.Text = "unsaved session note";
                MdDraftStore.Clear();

                var handler = typeof(MainWindow).GetMethod("App_SessionEnding", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var argsType = typeof(SessionEndingCancelEventArgs);
                var ctor = argsType.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .First(c => c.GetParameters().Length == 1);
                var args = (SessionEndingCancelEventArgs)ctor.Invoke([ReasonSessionEnding.Logoff]);
                handler.Invoke(win, [Application.Current, args]);

                var draft = MdDraftStore.TryLoad();
                Assert.NotNull(draft);
                Assert.Equal("unsaved session note", draft!.Content);
                Assert.True(args.Cancel);

                var closed = typeof(MdToolView).GetMethod("HostWindow_Closed", BindingFlags.Instance | BindingFlags.NonPublic)!;
                closed.Invoke(md, [win, EventArgs.Empty]);
                draft = MdDraftStore.TryLoad();
                Assert.NotNull(draft);
                Assert.Equal("unsaved session note", draft!.Content);
            }
            finally
            {
                while (ThemeDialog.TryHandleEscape()) { }
                var mdField = typeof(MainWindow).GetField("_mdView", BindingFlags.Instance | BindingFlags.NonPublic);
                if (mdField?.GetValue(win) is MdToolView mv)
                    typeof(MdToolView).GetMethod("SetDirty", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(mv, [false]);
                typeof(MainWindow).GetField("_forceExit", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(win, true);
                typeof(MainWindow).GetField("_mdCloseConfirmed", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(win, true);
                if (win.IsLoaded) win.Close();
            }
        });
    }

    [Fact]
    public void AssemblyVersion_MatchesReleaseVersion()
    {
        var ver = typeof(MainWindow).Assembly.GetName().Version;
        Assert.NotNull(ver);
        Assert.Equal("1.5.0", App.ProductVersion);
        Assert.Equal(App.ProductVersion + ".0", ver.ToString());
    }

    [Fact]
    public async Task SingleInstanceIpc_DeliversConcurrentMultiFilePayloadsWithoutLoss()
    {
        var suffix = ".test." + Guid.NewGuid().ToString("N")[..8];
        var received = new List<string>();
        using var allDone = new CountdownEvent(5);

        using var server = SingleInstanceIpc.StartServer(suffix, files =>
        {
            lock (received)
                received.AddRange(files);
            allDone.Signal();
        });

        var tasks = Enumerable.Range(0, 5)
            .Select(i => Task.Run(() =>
            {
                var ok = SingleInstanceIpc.SendToRunningInstance(suffix, [$"note-{i}a.md", $"note-{i}b.md"], timeoutMs: 4000);
                Assert.True(ok, $"Client {i} failed to send via SingleInstanceIpc");
            }))
            .ToArray();

        await Task.WhenAll(tasks);
        Assert.True(allDone.Wait(TimeSpan.FromSeconds(5)), "Timed out waiting for all IPC messages");

        lock (received)
        {
            Assert.Equal(10, received.Count);
            for (int i = 0; i < 5; i++)
            {
                Assert.Contains($"note-{i}a.md", received);
                Assert.Contains($"note-{i}b.md", received);
            }
        }
    }

    [Fact]
    public void TrayIcon_ExtractsExeIcon_ClampsText_AndDisposesCleanly()
    {
        RunOnSta(() =>
        {
            using var tray = new TrayIcon();
            var menu = new ContextMenu();
            menu.Items.Add(new MenuItem { Header = "Open" });
            tray.ContextMenu = menu;

            var longTip = new string('A', 200);
            tray.Text = longTip;
            Assert.Equal(127, tray.Text.Length);

            tray.Visible = true;
            tray.ShowBalloonTip(1500, "Title", "Body", TrayBalloonIcon.Info);
            tray.Visible = false;
        });
    }

    [Fact]
    public void AppLogCrash_WritesToSandboxCrashLog()
    {
        using var sb = new SandboxScope();
        var ex = new InvalidOperationException("test-ui-exception");
        App.LogCrash("UI", ex);

        Assert.True(File.Exists(AppLog.LogPath));
        var content = File.ReadAllText(AppLog.LogPath);
        Assert.Contains("test-ui-exception", content);
    }

    [Fact]
    public void MainWindow_TrayPendingCount_ThemeDialogEscPriority_And_ForceExitReset()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), "{\"Language\":\"zh\",\"MinimizeToTray\":true,\"LastTool\":\"todo\"}");

        RunOnWpf(async () =>
        {
            var win = new MainWindow();
            Application.Current.MainWindow = win;
            new WindowInteropHelper(win).EnsureHandle();
            try
            {
                // 1) UpdateTrayPendingCount 刷新托盘提示
                win.UpdateTrayPendingCount(4);
                var trayField = typeof(MainWindow).GetField("_tray", BindingFlags.Instance | BindingFlags.NonPublic);
                var tray = trayField?.GetValue(win) as TrayIcon;
                Assert.NotNull(tray);
                Assert.Contains("4", tray!.Text);

                win.UpdateTrayPendingCount(0);
                Assert.DoesNotContain("待办 0", tray.Text);

                // 2) ThemeDialog 打开时 Esc 优先关闭弹窗而不关设置浮层
                var showSettings = typeof(MainWindow).GetMethod("ShowSettings", BindingFlags.Instance | BindingFlags.NonPublic);
                showSettings!.Invoke(win, null);
                var settingsOverlay = win.FindName("SettingsOverlay") as FrameworkElement;
                Assert.Equal(Visibility.Visible, settingsOverlay!.Visibility);

                var alertTask = ThemeDialog.AlertAsync("T", "M");
                Assert.True(ThemeDialog.IsOpen);

                var previewKeyDown = typeof(MainWindow).GetMethod("Window_PreviewKeyDown", BindingFlags.Instance | BindingFlags.NonPublic);
                using var dummySource = new HwndSource(0, 0, 0, 0, 0, "dummy", IntPtr.Zero);
                var escArgs = new KeyEventArgs(
                    Keyboard.PrimaryDevice,
                    dummySource,
                    0,
                    Key.Escape)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent,
                };
                previewKeyDown!.Invoke(win, [win, escArgs]);
                Assert.True(escArgs.Handled);
                await alertTask;
                Assert.False(ThemeDialog.IsOpen);
                Assert.Equal(Visibility.Visible, settingsOverlay.Visibility);

                // 3) 取消退出时复位 _forceExit（模拟托盘退出时 MdView 未保存被用户点取消）
                var ensureMd = typeof(MainWindow).GetMethod("EnsureMdView", BindingFlags.Instance | BindingFlags.NonPublic);
                var mdView = ensureMd!.Invoke(win, null) as MdToolView;
                var editor = mdView!.FindName("Editor") as System.Windows.Controls.TextBox;
                editor!.Text = "unsaved note";
                Assert.True(mdView.IsDirty);

                var forceExitField = typeof(MainWindow).GetField("_forceExit", BindingFlags.Instance | BindingFlags.NonPublic);
                forceExitField!.SetValue(win, true);

                // 触发关闭并模拟立即取消 ThemeDialog（代表点“取消”放弃退出）
                win.Close();
                await Task.Delay(50);
                Assert.True(ThemeDialog.IsOpen);
                Assert.True(ThemeDialog.TryHandleEscape());
                await Task.Delay(50);
                Assert.False((bool)forceExitField.GetValue(win)!);

                // 清理 dirty 状态以便关闭窗口
                var setDirty = typeof(MdToolView).GetMethod("SetDirty", BindingFlags.Instance | BindingFlags.NonPublic);
                setDirty!.Invoke(mdView, [false]);
                forceExitField.SetValue(win, true);
                win.Close();
            }
            finally
            {
                while (ThemeDialog.TryHandleEscape()) { }
                if (win.IsLoaded)
                {
                    var forceExitField = typeof(MainWindow).GetField("_forceExit", BindingFlags.Instance | BindingFlags.NonPublic);
                    var mdConfField = typeof(MainWindow).GetField("_mdCloseConfirmed", BindingFlags.Instance | BindingFlags.NonPublic);
                    forceExitField?.SetValue(win, true);
                    mdConfField?.SetValue(win, true);
                    win.Close();
                }
            }
            return true;
        });
    }

    [Fact]
    public void MainWindow_BackupImport_PrevalidatesAndSuppressesOldDataOverwriteOnClose()
    {
        using var sb = new SandboxScope();
        var tempWork = Path.Combine(Path.GetTempPath(), "jb-bktest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempWork);
        try
        {
            var srcDir = Path.Combine(tempWork, "src");
            var badDir = Path.Combine(tempWork, "bad");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(badDir);
            File.WriteAllText(Path.Combine(srcDir, "todos.json"), "[{\"Id\":\"11111111-1111-1111-1111-111111111111\",\"Text\":\"RestoredBackupItem\"}]");
            File.WriteAllText(Path.Combine(srcDir, "settings.json"), "{\"Language\":\"en\",\"MinimizeToTray\":false,\"LastTool\":\"todo\"}");
            File.WriteAllText(Path.Combine(badDir, "todos.json"), "{broken json");

            var goodZip = Path.Combine(tempWork, "good.zip");
            var badZip = Path.Combine(tempWork, "bad.zip");
            ZipFile.CreateFromDirectory(srcDir, goodZip);
            ZipFile.CreateFromDirectory(badDir, badZip);

            File.WriteAllText(sb.PathInData("todos.json"), "[{\"Id\":\"22222222-2222-2222-2222-222222222222\",\"Text\":\"OldInMemoryItem\"}]");
            File.WriteAllText(sb.PathInData("settings.json"), "{\"Language\":\"zh\",\"MinimizeToTray\":false,\"LastTool\":\"todo\"}");

            RunOnWpf(async () =>
            {
                var win = new MainWindow();
                Application.Current.MainWindow = win;
                new WindowInteropHelper(win).EnsureHandle();

                // 损坏 zip 预校验拦截并弹窗提示
                var badTask = win.ImportBackupFromPathAsync(badZip, skipConfirm: true, shutdownApp: false);
                await Task.Delay(50);
                Assert.True(ThemeDialog.IsOpen);
                ThemeDialog.TryHandleEscape();
                var badResult = await badTask;
                Assert.False(badResult);
                Assert.Contains("OldInMemoryItem", File.ReadAllText(sb.PathInData("todos.json")));

                // 合法 zip 恢复并在关闭旧窗口时不覆盖备份数据
                var ok = await win.ImportBackupFromPathAsync(goodZip, skipConfirm: true, shutdownApp: false);
                Assert.True(ok);
                win.Close();

                var restoredTodos = File.ReadAllText(sb.PathInData("todos.json"));
                Assert.Contains("RestoredBackupItem", restoredTodos);
                Assert.DoesNotContain("OldInMemoryItem", restoredTodos);
                while (ThemeDialog.TryHandleEscape()) { }
                return true;
            });
        }
        finally
        {
            if (Directory.Exists(tempWork))
                Directory.Delete(tempWork, recursive: true);
        }
    }
}

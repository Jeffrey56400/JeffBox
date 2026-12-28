using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace TodoApp;

public partial class App : System.Windows.Application
{
    internal static string ProductVersion { get; } = typeof(App).Assembly.GetName().Version!.ToString(3);

    void ToggleMotion_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.CheckBox toggle || !Services.Motion.Enabled ||
            !toggle.IsVisible || toggle.Template.FindName("Knob", toggle) is not UIElement knob) return;
        var shift = new System.Windows.Media.TranslateTransform();
        knob.RenderTransform = shift;
        shift.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty,
            Services.Motion.Transition(toggle.IsChecked == true ? -20 : 20, 0));
    }

    static string SandboxSuffix
    {
        get
        {
            if (!Services.AppPaths.IsSandbox) return "";
            var norm = Path.GetFullPath(Services.AppPaths.DataDir)
                .TrimEnd('\\', '/').ToLowerInvariant();
            var hash = System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(norm));
            return "." + Convert.ToHexString(hash)[..8];
        }
    }

    static string MutexName => @"Local\JeffBox.SingleInstance" + SandboxSuffix;

    public static bool StartMinimized;
    public static List<string> PendingOpenFiles { get; } = new();

    static long _lastBurstWindowStart;
    static int _uiBurstCount;
    static long _lastCrashNoticeAt;
    static bool _handlingCrash;

    internal static void LogCrash(string source, Exception? ex) =>
        Services.AppLog.Error(source, ex);

    static bool IsFatalException(Exception ex) =>
        ex is OutOfMemoryException or StackOverflowException or AccessViolationException
            or AppDomainUnloadedException or BadImageFormatException or InvalidProgramException;

    Mutex? _mutex;
    Services.SingleInstanceIpc? _ipcServer;
    bool _ownsMutex;

    internal static bool SkipStartupForTests;

    // 测试注入点：以回调替代真实系统消息框（自动化环境无法点掉系统对话框）；正常流程为 null
    internal static Action<string, string>? ShowSystemMessageBoxForTests;

    internal sealed record StartupOptions(
        bool StartMinimized,
        bool Unregister,
        int WaitPid,
        IReadOnlyList<string> OpenFiles,
        bool Quit = false);

    internal static StartupOptions ParseStartupArgs(string[] args, Func<string, bool>? fileExists = null)
    {
        var exists = fileExists ?? File.Exists;
        bool startMinimized = false;
        bool unregister = false;
        bool quit = false;
        int waitPid = 0;
        var files = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a.Equals("--minimized", StringComparison.OrdinalIgnoreCase))
            {
                startMinimized = true;
                continue;
            }
            if (a.Equals("--unregister", StringComparison.OrdinalIgnoreCase))
            {
                unregister = true;
                continue;
            }
            if (a.Equals("--quit", StringComparison.OrdinalIgnoreCase))
            {
                quit = true;
                continue;
            }
            if (a.Equals("--wait-pid", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length && int.TryParse(args[i + 1], out var parsed))
                {
                    waitPid = parsed;
                    i++;
                }
                continue;
            }
            if (a.StartsWith("-")) continue;
            var ext = Path.GetExtension(a).ToLowerInvariant();
            if (exists(a) && ext is ".md" or ".markdown" or ".txt")
                files.Add(Path.GetFullPath(a));
        }

        return new StartupOptions(startMinimized, unregister, waitPid, files, quit);
    }

    /// <summary>
    /// 若已有单实例持有互斥体则向其发送 QUIT 并等待其优雅退出释放互斥体；无实例运行时直接返回 false。
    /// </summary>
    internal enum QuitResult { Exited, NotRunning, Unreachable, Timeout, SaveFailed }

    internal static bool QuitRunningInstanceIfPresent(string mutexName, string sandboxSuffix, int waitExitMs = 5000) =>
        RequestQuit(mutexName, sandboxSuffix, waitExitMs) == QuitResult.Exited;

    internal static QuitResult RequestQuit(string mutexName, string sandboxSuffix, int waitExitMs = 5000)
    {
        using var probe = new Mutex(true, mutexName, out bool createdNew);
        if (createdNew)
        {
            probe.ReleaseMutex();
            return QuitResult.NotRunning;
        }
        using var failed = new EventWaitHandle(false, EventResetMode.ManualReset, mutexName + ".QuitFailed");
        if (!Services.SingleInstanceIpc.SendQuitToRunningInstance(sandboxSuffix))
            return QuitResult.Unreachable;

        var deadline = Environment.TickCount64 + Math.Max(0, waitExitMs);
        do
        {
            if (failed.WaitOne(0)) return QuitResult.SaveFailed;
            bool acquired;
            try { acquired = probe.WaitOne((int)Math.Clamp(deadline - Environment.TickCount64, 0, 100)); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) continue;
            probe.ReleaseMutex();
            return QuitResult.Exited;
        } while (Environment.TickCount64 < deadline);
        return QuitResult.Timeout;
    }

    static void SignalQuitFailure()
    {
        if (EventWaitHandle.TryOpenExisting(MutexName + ".QuitFailed", out var signal))
            using (signal) signal.Set();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (SkipStartupForTests)
        {
            base.OnStartup(e);
            return;
        }

        var opts = ParseStartupArgs(e.Args);
        if (opts.Quit)
        {
            QuitResult result;
            try { result = RequestQuit(MutexName, SandboxSuffix); }
            catch (Exception ex) { LogCrash("Quit", ex); result = QuitResult.Unreachable; }
            int code = result is QuitResult.Exited or QuitResult.NotRunning ? 0 : (int)result;
            if (code != 0 || !opts.Unregister)
            {
                Shutdown(code);
                return;
            }
        }
        if (opts.Unregister)
        {
            try { Services.SystemIntegration.RemoveAllIntegration(); }
            catch (Exception ex) { LogCrash("Unregister", ex); }
            Shutdown(0);
            return;
        }

        Services.AppPaths.EnsureMigrated(); // v1.0 更名 JeffBox：首启迁移旧 TodoApp 数据

        Current.DispatcherUnhandledException += (_, ex) =>
        {
            if (_handlingCrash) return;
            _handlingCrash = true;
            try
            {
                var now = Environment.TickCount64;
                if (now - _lastBurstWindowStart > 3000)
                {
                    _lastBurstWindowStart = now;
                    _uiBurstCount = 0;
                }
                _uiBurstCount++;

                var winReady = MainWindow is MainWindow w && w.IsLoaded;
                var fatal = IsFatalException(ex.Exception) || !winReady || _uiBurstCount >= 5;
                LogCrash(fatal ? "UI-Fatal" : "UI", ex.Exception);

                if (fatal)
                {
                    ex.Handled = false;
                    if (Environment.UserInteractive)
                    {
                        try
                        {
                            System.Windows.MessageBox.Show(
                                Services.Loc.Get("Shell.CrashFatal"),
                                Services.Loc.Get("Shell.CrashTitle"),
                                MessageBoxButton.OK,
                                MessageBoxImage.Error);
                        }
                        catch { }
                    }
                    return;
                }

                ex.Handled = true;
                if (now - _lastCrashNoticeAt > 10_000 && MainWindow is MainWindow mainWin)
                {
                    _lastCrashNoticeAt = now;
                    if (mainWin.IsVisible)
                        _ = Views.ThemeDialog.AlertAsync(
                            Services.Loc.Get("Shell.CrashTitle"),
                            Services.Loc.Get("Shell.CrashRecovered"));
                    else
                        mainWin.ShowTrayWarning(
                            Services.Loc.Get("Shell.CrashTitle"),
                            Services.Loc.Get("Shell.CrashRecovered"));
                }
            }
            finally
            {
                _handlingCrash = false;
            }
        };

        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
            LogCrash("Domain", ex.ExceptionObject as Exception);
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); }
        catch (Exception ex) { Services.AppLog.Warn("App.Encoding", "Failed registering code pages provider", ex); }

        StartMinimized = opts.StartMinimized;
        PendingOpenFiles.Clear();
        PendingOpenFiles.AddRange(opts.OpenFiles);
        int waitPid = opts.WaitPid;

        if (waitPid > 0)
        {
            try
            {
                using var oldProc = Process.GetProcessById(waitPid);
                if (!oldProc.HasExited)
                    oldProc.WaitForExit(5000);
            }
            catch { }
        }

        // 单实例：重复启动时通过命名管道唤醒已有窗口并投递全部文件，避免丢请求
        bool createdNew = false;
        int attempts = waitPid > 0 ? 20 : 1;
        for (int i = 0; i < attempts; i++)
        {
            _mutex?.Dispose();
            _mutex = new Mutex(true, MutexName, out createdNew);
            if (createdNew) break;
            if (i + 1 < attempts) Thread.Sleep(50);
        }

        if (!createdNew)
        {
            switch (Services.SingleInstanceIpc.TrySendToRunningInstance(SandboxSuffix, PendingOpenFiles))
            {
                case Services.IpcSendResult.TooManyFiles:
                    NotifyOpenFilesOverflow(Services.SingleInstanceIpc.MaxOpenFilesPerClient);
                    break;
                case Services.IpcSendResult.Unreachable:
                    NotifySendToRunningInstanceFailed();
                    break;
            }
            _mutex?.Dispose();
            _mutex = null;
            Shutdown();
            return;
        }
        _ownsMutex = true;

        Services.Theme.EnsureRegistered(); // 主题画刷必须先于窗口创建注册

        Services.SystemIntegration.ApplyInstallerChoice(Services.AppSettings.Current);

        _ipcServer = Services.SingleInstanceIpc.StartServer(SandboxSuffix, files =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (MainWindow is not MainWindow win) return;
                win.ShowFromTray();
                if (files.Count > 0)
                    win.OpenExternalFiles(files);
            });
        });
        _ipcServer.QuitRequested += () =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (MainWindow is MainWindow win)
                {
                    if (!win.TryHandleExternalQuitRequest(true)) SignalQuitFailure();
                    return;
                }
                try
                {
                    if (!Services.TodoStorage.TryFlush().Success || !Services.LauncherStorage.TryFlush().Success)
                    {
                        SignalQuitFailure();
                        return;
                    }
                }
                catch (Exception ex)
                {
                    LogCrash("QuitRequested", ex);
                    SignalQuitFailure();
                    return;
                }
                Shutdown(0);
            });
        };

        base.OnStartup(e);

        var main = new MainWindow();
        MainWindow = main;
        if (StartMinimized)
        {
            // 仅创建 HWND 以初始化托盘/热键/IPC，不显示也不触发布局渲染
            new WindowInteropHelper(main).EnsureHandle();
        }
        else
        {
            main.Show();
        }
    }

    internal static void SetRegistryValueIfChanged(RegistryKey root, string subKeyPath, string? name, string value) =>
        Services.SystemIntegration.SetValueIfChanged(root, subKeyPath, name, value);

    /// <summary>
    /// 单实例落败方向主实例投递唤醒/打开请求失败：留痕并给用户可见提示后再退出。
    /// 主实例可能已僵死（监听线程退出、管道耗尽），静默退出会让用户要打开的文件无声丢失。
    /// </summary>
    internal static void NotifySendToRunningInstanceFailed()
    {
        Services.AppLog.Warn("App.SingleInstance",
            "Failed to send open request to the running instance; this instance will exit without opening files");
        // 裸 SHOW 唤醒（快捷方式二次启动等）时没有要打开的文件：不要说「文件未被打开」
        var messageKey = PendingOpenFiles.Count > 0 ? "Shell.IpcWakeFailed" : "Shell.IpcWakeFailedNoFiles";
        ShowSystemWarning(Services.Loc.Get(messageKey), Services.Loc.Get("Shell.IpcWakeFailedTitle"));
    }

    /// <summary>
    /// 本次要打开的文件超过单连接投递上限：整个批次没有投递（不是截断后少开），
    /// 单实例落败方在退出前明确告知，而不是静默丢掉多出来的文件。
    /// </summary>
    internal static void NotifyOpenFilesOverflow(int maxFiles)
    {
        Services.AppLog.Warn("App.SingleInstance",
            $"Open request carries more than {maxFiles} files; nothing was sent to the running instance");
        ShowSystemWarning(Services.Loc.F("Shell.IpcTooManyFilesFmt", maxFiles), Services.Loc.Get("Shell.IpcWakeFailedTitle"));
    }

    // This warning is also used when no WPF window remains during shutdown.
    static void ShowSystemWarning(string message, string title)
    {
        // 测试注入点生效时直接走回调（自动化环境非交互会话，也不该弹真实对话框）
        if (ShowSystemMessageBoxForTests is { } shower)
        {
            shower(message, title);
            return;
        }
        if (!Environment.UserInteractive) return;
        try
        {
            // 同步模态框：用户点掉之后才返回，调用方随后才 Dispose 互斥体并 Shutdown，提示一定在退出之前显示完毕
            System.Windows.MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch { /* 提示失败不阻塞退出 */ }
    }

    /// <summary>备份导入重启前主动停掉 IPC 与释放单实例互斥体，确保新实例立刻接管主实例身份</summary>
    public void ReleaseSingleInstanceForRestart()
    {
        _ipcServer?.Dispose();
        _ipcServer = null;
        if (_ownsMutex && _mutex != null)
        {
            try { _mutex.ReleaseMutex(); } catch { }
            _ownsMutex = false;
        }
        _mutex?.Dispose();
        _mutex = null;
    }

    Services.UpdateInstaller.PendingInstall? _installOnExit;

    internal void ShutdownForUpdate(Services.UpdateInstaller.PendingInstall pending)
    {
        Dispatcher.VerifyAccess();
        if (_installOnExit != null || Dispatcher.HasShutdownStarted)
            throw new InvalidOperationException("Shutdown already started.");
        _installOnExit = pending;
        try { Shutdown(0); }
        catch { _installOnExit = null; throw; }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        using var pending = _installOnExit;
        _installOnExit = null;
        try
        {
            // Keep the original single-file image and mutex until every Exit subscriber is done.
            base.OnExit(e);
            if (pending == null) return;
            try { pending.Complete(e.ApplicationExitCode); }
            catch (Exception ex)
            {
                e.ApplicationExitCode = 1;
                Services.AppLog.Error("Update.Install", ex, pending.Download);
                ShowSystemWarning(Services.Loc.F("Update.ApplyFailed", pending.Download), Services.Loc.Get("Shell.UpdateTitle"));
            }
        }
        finally { ReleaseSingleInstanceForRestart(); }
    }
}

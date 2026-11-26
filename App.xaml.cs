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

    internal sealed record StartupOptions(
        bool StartMinimized,
        bool Unregister,
        int WaitPid,
        IReadOnlyList<string> OpenFiles);

    internal static StartupOptions ParseStartupArgs(string[] args, Func<string, bool>? fileExists = null)
    {
        var exists = fileExists ?? File.Exists;
        bool startMinimized = false;
        bool unregister = false;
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

        return new StartupOptions(startMinimized, unregister, waitPid, files);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (SkipStartupForTests)
        {
            base.OnStartup(e);
            return;
        }

        var opts = ParseStartupArgs(e.Args);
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
            Services.SingleInstanceIpc.SendToRunningInstance(SandboxSuffix, PendingOpenFiles);
            _mutex?.Dispose();
            _mutex = null;
            Shutdown();
            return;
        }
        _ownsMutex = true;

        Services.Theme.EnsureRegistered(); // 主题画刷必须先于窗口创建注册

        // 把本应用注册进系统"打开方式"列表（仅值变化时写入，沙箱下跳过）
        Services.SystemIntegration.RegisterOpenWith();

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

    protected override void OnExit(ExitEventArgs e)
    {
        ReleaseSingleInstanceForRestart();
        base.OnExit(e);
    }
}

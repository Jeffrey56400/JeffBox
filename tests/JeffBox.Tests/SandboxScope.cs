using System.IO;
using System.Runtime.CompilerServices;
using TodoApp.Services;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace JeffBox.Tests;

internal static class TestModuleInit
{
    static string? _guardDir;

    [ModuleInitializer]
    internal static void InitSandboxGuard()
    {
        TestClipboard.Initialize();
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("JEFFBOX_DATA")))
        {
            _guardDir = Path.Combine(Path.GetTempPath(), $"jb-test-guard-{Environment.ProcessId}");
            Environment.SetEnvironmentVariable("JEFFBOX_DATA", _guardDir);
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                try
                {
                    AppLog.ResetForTests();
                    if (_guardDir != null && Directory.Exists(_guardDir))
                        Directory.Delete(_guardDir, recursive: true);
                }
                catch
                {
                }
            };
        }
    }
}

/// <summary>
/// 测试沙箱作用域：为每个测试创建独立的临时根目录（含 data 与 temp 子目录）并在结束时清理，
/// 确保绝不读写宿主 %APPDATA%\JeffBox，也绝不在宿主机共享 %TEMP% 通配删除 jb-restore-*。
/// </summary>
public sealed class SandboxScope : IDisposable
{
    readonly string? _prevEnv;
    readonly string? _prevTempOverride;
    readonly string _sandboxRoot;

    public string DataDir { get; }
    public string TempDir { get; }

    public SandboxScope()
    {
        _prevEnv = Environment.GetEnvironmentVariable("JEFFBOX_DATA");
        _prevTempOverride = DataBackup.TempRootOverride;

        _sandboxRoot = Path.Combine(Path.GetTempPath(), "jb-test-" + Guid.NewGuid().ToString("N"));
        DataDir = Path.Combine(_sandboxRoot, "data");
        TempDir = Path.Combine(_sandboxRoot, "temp");
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(TempDir);

        Environment.SetEnvironmentVariable("JEFFBOX_DATA", DataDir);
        DataBackup.TempRootOverride = TempDir;

        TodoStorage.ResetForTests();
        LauncherStorage.ResetForTests();
        AppSettings.ResetCurrentForTests();
        AppLog.ResetForTests();
    }

    public string PathInData(string relativePath) => Path.Combine(DataDir, relativePath);

    public string[] GetStagingDirectories() =>
        Directory.Exists(_sandboxRoot)
            ? Directory.GetDirectories(_sandboxRoot, "jb-staging-*")
            : Array.Empty<string>();

    public string[] GetQuarantineDirectories() =>
        Directory.Exists(TempDir)
            ? Directory.GetDirectories(TempDir, "jb-restore-*")
            : Array.Empty<string>();

    public void Dispose()
    {
        TodoStorage.ResetForTests();
        LauncherStorage.ResetForTests();
        AppSettings.ResetCurrentForTests();
        AppLog.ResetForTests();
        DataBackup.TempRootOverride = _prevTempOverride;
        Environment.SetEnvironmentVariable("JEFFBOX_DATA", _prevEnv);

        for (var i = 0; i < 3; i++)
        {
            try
            {
                if (Directory.Exists(_sandboxRoot))
                    Directory.Delete(_sandboxRoot, recursive: true);
                break;
            }
            catch
            {
                Thread.Sleep(30);
            }
        }
    }
}

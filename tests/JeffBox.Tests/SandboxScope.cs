using System.IO;
using System.Runtime.CompilerServices;
using TodoApp.Services;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace JeffBox.Tests;

internal static class TestModuleInit
{
    [ModuleInitializer]
    internal static void InitSandboxGuard()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("JEFFBOX_DATA")))
        {
            var guardDir = Path.Combine(Path.GetTempPath(), "jb-test-guard");
            Environment.SetEnvironmentVariable("JEFFBOX_DATA", guardDir);
        }
    }
}

/// <summary>
/// 测试沙箱作用域：为每个测试创建独立的临时 JEFFBOX_DATA 目录并在结束时清理，
/// 确保绝不读写宿主 %APPDATA%\JeffBox。
/// </summary>
public sealed class SandboxScope : IDisposable
{
    readonly string? _prevEnv;
    public string DataDir { get; }

    public SandboxScope()
    {
        _prevEnv = Environment.GetEnvironmentVariable("JEFFBOX_DATA");
        DataDir = Path.Combine(Path.GetTempPath(), "jb-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DataDir);
        Environment.SetEnvironmentVariable("JEFFBOX_DATA", DataDir);

        TodoStorage.ResetForTests();
        AppSettings.ResetCurrentForTests();
        AppLog.ResetForTests();
    }

    public string PathInData(string relativePath) => Path.Combine(DataDir, relativePath);

    public void Dispose()
    {
        TodoStorage.ResetForTests();
        AppSettings.ResetCurrentForTests();
        AppLog.ResetForTests();
        Environment.SetEnvironmentVariable("JEFFBOX_DATA", _prevEnv);

        for (var i = 0; i < 3; i++)
        {
            try
            {
                if (Directory.Exists(DataDir))
                    Directory.Delete(DataDir, recursive: true);
                break;
            }
            catch
            {
                Thread.Sleep(30);
            }
        }

        // 导入中断标记文件在沙箱数据目录的父目录（%TEMP%）下，测试结束必须清掉，不留在共享临时目录里
        try
        {
            var marker = DataBackup.GetImportInProgressMarkerPath(DataDir);
            if (File.Exists(marker)) File.Delete(marker);
        }
        catch
        {
        }
    }
}

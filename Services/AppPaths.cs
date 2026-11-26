using System.IO;

namespace TodoApp.Services;

/// <summary>
/// 数据目录统一入口：
/// 1) 环境变量 JEFFBOX_DATA（沙箱测试优先级最高）；
/// 2) 便携模式（exe 同目录存在 JeffBox.portable 文件或 data\ 目录）→ &lt;exe目录&gt;\data；
/// 3) 默认模式：%APPDATA%\JeffBox（首次启动从旧版 TodoApp 迁移，原目录保留）。
/// </summary>
public static class AppPaths
{
    const string MigratedMarkerName = ".migrated";
    const string PortableMarkerFile = "JeffBox.portable";
    const string PortableDataFolder = "data";

    public static bool IsSandbox =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("JEFFBOX_DATA"));

    public static bool IsPortable
    {
        get
        {
            _ = ResolveDataDir(Environment.GetEnvironmentVariable("JEFFBOX_DATA"), GetExeDirectory(), out var portable);
            return portable;
        }
    }

    public static string DataDir =>
        ResolveDataDir(Environment.GetEnvironmentVariable("JEFFBOX_DATA"), GetExeDirectory(), out _);

    static string? GetExeDirectory()
    {
        var proc = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(proc))
        {
            var dir = Path.GetDirectoryName(proc);
            if (!string.IsNullOrEmpty(dir)) return dir;
        }
        return string.IsNullOrWhiteSpace(AppContext.BaseDirectory) ? null : AppContext.BaseDirectory;
    }

    internal static bool HasPortableMarker(string exeDir)
    {
        if (string.IsNullOrWhiteSpace(exeDir)) return false;
        return File.Exists(Path.Combine(exeDir, PortableMarkerFile)) ||
               Directory.Exists(Path.Combine(exeDir, PortableDataFolder));
    }

    internal static string ResolveDataDir(string? sandboxEnv, string? exeDir, out bool isPortable)
    {
        if (!string.IsNullOrWhiteSpace(sandboxEnv))
        {
            isPortable = false;
            return sandboxEnv;
        }

        if (!string.IsNullOrWhiteSpace(exeDir) && HasPortableMarker(exeDir))
        {
            isPortable = true;
            return Path.Combine(exeDir, PortableDataFolder);
        }

        isPortable = false;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "JeffBox");
    }

    static string LegacyDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TodoApp");

    /// <summary>确保首次运行时从旧版目录整体迁移（沙箱与便携模式不迁移），并清理过期临时文件</summary>
    public static void EnsureMigrated()
    {
        if (!IsSandbox && !IsPortable)
            MigrateDirectory(LegacyDir, DataDir);
        AtomicFile.CleanupStaleTempFiles(DataDir);
    }

    /// <summary>
    /// 从 legacyDir 迁移到 dataDir。
    /// 即使 dataDir 已被提前创建（例如空目录或仅含 crash.log / open_request.txt），
    /// 只要尚未出现用户数据文件且无迁移完成标记，仍会执行迁移而不覆盖已存在文件。
    /// </summary>
    internal static bool MigrateDirectory(string legacyDir, string dataDir)
    {
        try
        {
            if (!Directory.Exists(legacyDir)) return false;
            if (!Directory.EnumerateFileSystemEntries(legacyDir).Any()) return false;
            if (HasUserDataOrMarker(dataDir)) return false;

            Directory.CreateDirectory(dataDir);
            foreach (var entry in Directory.GetFileSystemEntries(legacyDir))
            {
                var name = Path.GetFileName(entry);
                var target = Path.Combine(dataDir, name);
                if (Directory.Exists(entry))
                    CopyDirMerge(entry, target);
                else if (!File.Exists(target))
                    File.Copy(entry, target, overwrite: false);
            }

            WriteMigratedMarker(dataDir);
            return true;
        }
        catch (Exception ex)
        {
            // 迁移失败不致命：记录日志并以现有/空数据继续启动
            AppLog.Error("AppPaths.EnsureMigrated", ex, $"Failed migrating {legacyDir} -> {dataDir}");
            return false;
        }
    }

    static bool HasUserDataOrMarker(string dataDir)
    {
        if (!Directory.Exists(dataDir)) return false;
        if (File.Exists(Path.Combine(dataDir, MigratedMarkerName))) return true;
        if (File.Exists(Path.Combine(dataDir, "todos.json"))) return true;
        if (File.Exists(Path.Combine(dataDir, "tools.json"))) return true;
        if (File.Exists(Path.Combine(dataDir, "settings.json"))) return true;
        var attDir = Path.Combine(dataDir, "attachments");
        if (Directory.Exists(attDir) && Directory.EnumerateFileSystemEntries(attDir).Any()) return true;
        return false;
    }

    static void WriteMigratedMarker(string dataDir)
    {
        try
        {
            AtomicFile.WriteAllText(
                Path.Combine(dataDir, MigratedMarkerName),
                DateTime.UtcNow.ToString("O"));
        }
        catch (Exception ex)
        {
            AppLog.Warn("AppPaths.Marker", "Failed to write migration marker", ex);
        }
    }

    static void CopyDirMerge(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src))
        {
            var target = Path.Combine(dst, Path.GetFileName(f));
            if (!File.Exists(target))
                File.Copy(f, target, overwrite: false);
        }
        foreach (var d in Directory.GetDirectories(src))
            CopyDirMerge(d, Path.Combine(dst, Path.GetFileName(d)));
    }
}

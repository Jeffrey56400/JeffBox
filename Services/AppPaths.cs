using System.IO;

namespace TodoApp.Services;

/// <summary>
/// 数据目录统一入口：%APPDATA%\JeffBox。
/// v1.0 起名 JeffBox，首次启动时从旧版 TodoApp 目录迁移（原目录保留，可回退旧版）。
/// 设置环境变量 JEFFBOX_DATA 可重定向数据目录（自动化测试专用沙箱，避免碰真实数据）。
/// </summary>
public static class AppPaths
{
    const string MigratedMarkerName = ".migrated";

    public static bool IsSandbox =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("JEFFBOX_DATA"));

    public static string DataDir
    {
        get
        {
            var sandbox = Environment.GetEnvironmentVariable("JEFFBOX_DATA");
            if (!string.IsNullOrWhiteSpace(sandbox))
                return sandbox;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "JeffBox");
        }
    }

    static string LegacyDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TodoApp");

    /// <summary>确保首次运行时从旧版目录整体迁移。测试沙箱（JEFFBOX_DATA）不迁移，保持纯净</summary>
    public static void EnsureMigrated()
    {
        if (IsSandbox) return;
        MigrateDirectory(LegacyDir, DataDir);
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

using System.IO;

namespace TodoApp.Services;

/// <summary>
/// 损坏数据文件备份工具：复制为 &lt;path&gt;.corrupt-&lt;时间戳&gt; 并按源文件保留最新 keep 份，防止损坏备份无限堆积。
/// </summary>
public static class CorruptBackups
{
    static readonly object SyncLock = new();
    static int _seq;

    /// <summary>
    /// 为损坏文件创建 .corrupt-时间戳 备份，并按源文件名仅保留最新 <paramref name="keep"/> 份。
    /// </summary>
    public static string? Backup(string path, int keep = 5)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        lock (SyncLock)
        {
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
                if (!File.Exists(fullPath))
                    return null;
            }
            catch (Exception ex)
            {
                AppLog.Warn("CorruptBackups.Backup", $"Invalid path {path}", ex);
                return null;
            }

            string backup;
            try
            {
                do
                {
                    var seq = Interlocked.Increment(ref _seq);
                    backup = $"{path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{seq:D4}";
                }
                while (File.Exists(backup));

                File.Copy(fullPath, backup, overwrite: false);
                try
                {
                    File.SetLastWriteTimeUtc(backup, DateTime.UtcNow);
                }
                catch
                {
                    // 时间戳更新失败不影响备份有效性
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("CorruptBackups.Backup", $"Failed creating corrupt backup for {path}", ex);
                return null;
            }

            if (keep > 0)
                PruneOldBackups(fullPath, Path.GetFullPath(backup), keep);

            return backup;
        }
    }

    static void PruneOldBackups(string fullSourcePath, string fullNewBackupPath, int keep)
    {
        try
        {
            var dir = Path.GetDirectoryName(fullSourcePath);
            var fileName = Path.GetFileName(fullSourcePath);
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(fileName) || !Directory.Exists(dir))
                return;

            var prefix = fileName + ".corrupt-";
            var others = Directory.GetFiles(dir, prefix + "*")
                .Where(p =>
                {
                    var name = Path.GetFileName(p);
                    if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        return false;
                    return !string.Equals(Path.GetFullPath(p), fullNewBackupPath, StringComparison.OrdinalIgnoreCase);
                })
                .Select(p =>
                {
                    DateTime mtime;
                    try { mtime = File.GetLastWriteTimeUtc(p); }
                    catch { mtime = DateTime.MinValue; }
                    return (Path: p, LastWriteUtc: mtime, Name: Path.GetFileName(p));
                })
                .OrderByDescending(x => x.LastWriteUtc)
                .ThenByDescending(x => x.Name, StringComparer.Ordinal)
                .ToList();

            var keepOthers = Math.Max(0, keep - 1);
            for (var i = keepOthers; i < others.Count; i++)
            {
                try
                {
                    File.Delete(others[i].Path);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("CorruptBackups.Prune", $"Failed deleting old backup {others[i].Path}", ex);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("CorruptBackups.Prune", $"Failed pruning corrupt backups for {fullSourcePath}", ex);
        }
    }
}

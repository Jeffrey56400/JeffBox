using System.IO;

namespace TodoApp.Services;

/// <summary>待办附件（图片）统一存放在 %APPDATA%\JeffBox\attachments\{todoId}\，随待办删除清理</summary>
public static class Attachments
{
    static string Root =>
        Path.Combine(AppPaths.DataDir, "attachments");

    /// <summary>校验附件文件名是否为合法的单层文件名（允许诸如 a..b.png 的双点文件名，拒绝路径分隔符与目录穿越）</summary>
    public static bool IsValidFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        if (fileName is "." or "..") return false;
        if (fileName.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, ':']) >= 0)
            return false;
        if (fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return false;
        return string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal);
    }

    /// <summary>把源图片复制进待办的附件目录，返回存储文件名</summary>
    public static string? AddCopy(Guid todoId, string sourcePath)
    {
        try
        {
            var dir = Path.Combine(Root, todoId.ToString("N"));
            Directory.CreateDirectory(dir);
            var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
            var name = Guid.NewGuid().ToString("N")[..8] + ext;
            File.Copy(sourcePath, Path.Combine(dir, name), true);
            return name;
        }
        catch (Exception ex)
        {
            AppLog.Error("Attachments.AddCopy", ex, $"todoId={todoId}, source={sourcePath}");
            return null;
        }
    }

    /// <summary>把内存中的图片字节（如剪贴板 PNG）写入附件目录</summary>
    public static string? AddCopyBytes(Guid todoId, byte[] data, string ext)
    {
        try
        {
            var dir = Path.Combine(Root, todoId.ToString("N"));
            Directory.CreateDirectory(dir);
            var safeExt = Path.GetFileName(ext);
            var name = Guid.NewGuid().ToString("N")[..8] + safeExt;
            AtomicFile.WriteAllBytes(Path.Combine(dir, name), data);
            return name;
        }
        catch (Exception ex)
        {
            AppLog.Error("Attachments.AddCopyBytes", ex, $"todoId={todoId}, ext={ext}");
            return null;
        }
    }

    public static string? GetPath(Guid todoId, string fileName)
    {
        if (!IsValidFileName(fileName)) return null;
        try
        {
            var dir = Path.Combine(Root, todoId.ToString("N"));
            var dirFull = Path.GetFullPath(dir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var p = Path.GetFullPath(Path.Combine(dirFull, fileName));
            // 防绝对路径/符号穿越：解析后必须仍位于该待办的附件目录内
            if (p.Length <= dirFull.Length || !p.StartsWith(dirFull, StringComparison.OrdinalIgnoreCase))
                return null;
            return File.Exists(p) ? p : null;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Attachments.GetPath", $"Failed resolving attachment {fileName} for {todoId}", ex);
            return null;
        }
    }

    public static void DeleteAll(Guid todoId)
    {
        try
        {
            var dir = Path.Combine(Root, todoId.ToString("N"));
            if (Directory.Exists(dir) && !FsWalk.IsExistingLink(Root) && !FsWalk.IsLink(dir))
                Directory.Delete(dir, true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Attachments.DeleteAll", $"Failed deleting attachments for {todoId}", ex);
        }
    }

    static readonly TimeSpan EmptyListOrphanMinAge = TimeSpan.FromHours(24);

    /// <summary>
    /// 启动时清理不属于任何任务的孤儿附件目录：
    /// 1) 数据加载失败（LastLoadFailed == true）时绝不删除，防止误删；
    /// 2) 合法清空所有待办（列表为空）时，仅清理超过 24 小时的孤儿目录，保护新建面板未保存的草稿附件。
    /// </summary>
    public static void CleanupOrphans(IEnumerable<Models.TodoItem> roots) =>
        CleanupOrphans(roots, EmptyListOrphanMinAge);

    internal static void CleanupOrphans(IEnumerable<Models.TodoItem> roots, TimeSpan emptyListMinAge)
    {
        try
        {
            if (TodoStorage.LastLoadFailed || !TodoStorage.CanCleanAttachments) return;
            if (roots == null) return;
            if (!Directory.Exists(Root) || FsWalk.IsExistingLink(Root)) return;

            static IEnumerable<Models.TodoItem> Walk(IEnumerable<Models.TodoItem> items)
            {
                foreach (var i in items)
                {
                    if (i == null) continue;
                    yield return i;
                    if (i.Children == null) continue;
                    foreach (var c in Walk(i.Children)) yield return c;
                }
            }

            var keep = Walk(roots)
                .Select(i => i.Id.ToString("N"))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var emptyList = keep.Count == 0;
            var cutoffUtc = DateTime.UtcNow - (emptyListMinAge < TimeSpan.Zero ? TimeSpan.Zero : emptyListMinAge);

            foreach (var d in Directory.GetDirectories(Root))
            {
                if (!Guid.TryParseExact(Path.GetFileName(d), "N", out _) || FsWalk.IsLink(d)) continue;
                if (keep.Contains(Path.GetFileName(d))) continue;
                if (emptyList && Directory.GetLastWriteTimeUtc(d) >= cutoffUtc) continue;
                Directory.Delete(d, true);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Attachments.CleanupOrphans", "Failed cleaning orphan attachments", ex);
        }
    }
}

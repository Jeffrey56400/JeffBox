using System.IO;

namespace TodoApp.Services;

/// <summary>
/// 遍历选项。默认与 Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories) 的兼容语义一致：
/// 含隐藏/系统属性项，不可访问的子目录抛异常而不是静默略过。
/// </summary>
internal sealed record FsWalkOptions
{
    /// <summary>跳过隐藏/系统属性的目录与文件</summary>
    public bool SkipHiddenAndSystem { get; init; }

    /// <summary>不可访问的子目录静默跳过而不是抛异常</summary>
    public bool IgnoreInaccessible { get; init; }

    public static FsWalkOptions Default { get; } = new();
}

/// <summary>
/// 文件系统遍历与链接判定的共享辅助。
/// 「链接」指 junction / 符号链接：条目带 ReparsePoint 位且 LinkTarget 非 null（.NET 只对这两种名字代理重解析点返回 LinkTarget）。
/// 云同步占位符（OneDrive 按需文件、Dropbox、Google Drive）、NTFS 去重等也带 ReparsePoint 位但不是链接，照常下钻、打包、移动。
/// 链接目录不下钻、不返回其内容，链接文件不返回：指向数据目录之外的内容绝不打包、绝不移走、绝不删除、绝不递归。
/// </summary>
internal static class FsWalk
{
    /// <summary>
    /// 测试注入点：自定义「是否为链接」判定（true = 链接；false = 带 ReparsePoint 位但不是链接），返回 null 用默认判定。
    /// 测试里造不出「带 ReparsePoint 位但不是链接」的真实条目，只能用它模拟云同步占位符。正常流程为 null。
    /// </summary>
    internal static Func<string, bool?>? IsLinkOverride;

    /// <summary>测试注入点：替换子目录枚举（模拟 ACL 损坏、不可访问的子目录）。正常流程为 null。</summary>
    internal static Func<string, IEnumerable<string>>? EnumerateDirectoriesOverride;

    /// <summary>路径是否为 junction / 符号链接。探测抛异常（条目刚被删等）按链接处理：保守跳过，不让整个操作失败。</summary>
    internal static bool IsLink(string fullPath)
    {
        if (IsLinkOverride?.Invoke(fullPath) is { } forced) return forced;
        try
        {
            var attrs = File.GetAttributes(fullPath);
            if ((attrs & FileAttributes.ReparsePoint) == 0) return false;
            return (attrs & FileAttributes.Directory) != 0
                ? new DirectoryInfo(fullPath).LinkTarget != null
                : new FileInfo(fullPath).LinkTarget != null;
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>
    /// 不跟随链接的递归目录枚举：返回根目录下所有非链接子目录（不含根本身）。
    /// 链接目录不下钻、不返回；descendInto 返回 false 的目录同样整棵跳过。
    /// </summary>
    internal static IEnumerable<string> EnumerateDirectories(string root, FsWalkOptions? options = null, Func<string, bool>? descendInto = null) =>
        Walk(root, options ?? FsWalkOptions.Default, descendInto, dirsOnly: true);

    /// <summary>不跟随链接的递归文件枚举：链接文件与链接目录下的内容都不返回。</summary>
    internal static IEnumerable<string> EnumerateFiles(string root, FsWalkOptions? options = null, Func<string, bool>? descendInto = null) =>
        Walk(root, options ?? FsWalkOptions.Default, descendInto, dirsOnly: false);

    /// <summary>
    /// 入口根目录或已存在条目的链接判定：
    /// 若条目确实存在（或为悬空符号链接/junction，GetAttributes 仍返回 ReparsePoint）且 LinkTarget 非 null 则返回 true；
    /// 若目录本身不存在或无权限读取属性，返回 false 交给后续枚举按 IgnoreInaccessible 策略抛错或跳过。
    /// </summary>
    internal static bool IsExistingLink(string fullPath)
    {
        if (IsLinkOverride?.Invoke(fullPath) is { } forced) return forced;
        try
        {
            var attrs = File.GetAttributes(fullPath);
            if ((attrs & FileAttributes.ReparsePoint) == 0) return false;
            return (attrs & FileAttributes.Directory) != 0
                ? new DirectoryInfo(fullPath).LinkTarget != null
                : new FileInfo(fullPath).LinkTarget != null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
        {
            return false;
        }
        catch (Exception)
        {
            return true;
        }
    }

    static IEnumerable<string> Walk(string root, FsWalkOptions options, Func<string, bool>? descendInto, bool dirsOnly)
    {
        if (IsExistingLink(root)) yield break;

        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            string[] subs;
            string[] files;
            try
            {
                // 单参重载沿用 SearchOption 重载的兼容语义：含隐藏/系统项，不可访问的子目录抛异常
                var subDirs = EnumerateDirectoriesOverride?.Invoke(dir) ?? Directory.GetDirectories(dir);
                subs = subDirs.ToArray(); // 在 try 内物化：注入的枚举在这里抛出，不可访问的子目录不会被静默略过
                files = dirsOnly ? [] : Directory.GetFiles(dir);
            }
            catch (Exception ex) when (options.IgnoreInaccessible && (ex is UnauthorizedAccessException or DirectoryNotFoundException))
            {
                continue;
            }

            foreach (var sub in subs)
            {
                if (descendInto?.Invoke(sub) == false) continue;
                if (IsLink(sub)) continue;
                if (options.SkipHiddenAndSystem && IsHiddenOrSystem(sub)) continue;
                stack.Push(sub);
                if (dirsOnly) yield return sub;
            }

            foreach (var file in files)
            {
                if (IsLink(file)) continue;
                if (options.SkipHiddenAndSystem && IsHiddenOrSystem(file)) continue;
                yield return file;
            }
        }
    }

    static bool IsHiddenOrSystem(string path)
    {
        try
        {
            return (File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System)) != 0;
        }
        catch (Exception)
        {
            return true; // 取不到属性（刚被删等）按跳过处理
        }
    }
}

using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace TodoApp.Services;

public sealed record MdOrphanScanResult(
    string AssetsDir,
    IReadOnlyList<string> OrphanFiles,
    bool HadReadErrors);

public sealed record MdRecycleResult(
    int MovedCount,
    int FailedCount,
    IReadOnlyList<string> FailedFiles);

/// <summary>
/// Markdown 文档同级 assets/ 孤儿图片扫描与回收站清理：
/// 扫描文档目录下递归的全部 .md / .markdown / .txt 文件的引用（子目录文档与 .txt 同样受保护），
/// 结合未保存编辑区文本进行保护性比对；
/// 用户确认后通过 Win32 SHFileOperation (FOF_ALLOWUNDO) 安全移入回收站。
/// </summary>
public static partial class MdAssetCleaner
{
    static readonly string[] ImageExtensions =
    [
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".svg", ".ico",
    ];

    [GeneratedRegex(@"!?\[[^\]]*\]\(([^)\r\n]+)\)")]
    private static partial Regex MdLinkOrImageRegex();

    [GeneratedRegex(@"(?:src|href)\s*=\s*[""']([^""'\r\n]+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlAttrRegex();

    [GeneratedRegex(@"^\s*\[[^\]]+\]:\s*(\S+)", RegexOptions.Multiline)]
    private static partial Regex RefDefRegex();

    public static bool IsImageFile(string path)
    {
        var ext = Path.GetExtension(path);
        return ImageExtensions.Any(e => ext.Equals(e, StringComparison.OrdinalIgnoreCase));
    }

    public static MdOrphanScanResult FindOrphanImages(
        string docDir,
        IReadOnlyDictionary<string, string>? unsavedContentsByFullPath = null)
    {
        var fullDocDir = Path.GetFullPath(docDir).TrimEnd('\\', '/');
        var assetsDir = Path.Combine(fullDocDir, "assets");
        if (!Directory.Exists(assetsDir))
            return new MdOrphanScanResult(assetsDir, Array.Empty<string>(), false);

        List<string> assetFiles;
        try
        {
            // 不跟随链接（FsWalk 只对 junction/symlink 判为链接，云同步占位目录照常扫描）
            assetFiles = FsWalk.EnumerateFiles(assetsDir)
                .Where(IsImageFile)
                .Select(Path.GetFullPath)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            AppLog.Error("MdOrphanScanAssets", ex, assetsDir);
            return new MdOrphanScanResult(assetsDir, Array.Empty<string>(), true);
        }

        if (assetFiles.Count == 0)
            return new MdOrphanScanResult(assetsDir, Array.Empty<string>(), false);

        var mdPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            // 引用来源扩大到文档目录下递归的全部 .md / .markdown / .txt：
            // 子目录文档（可经 ../assets/ 引用上级 assets）与 .txt 文档同样受保护。
            // 不跟随链接，并沿用搜索索引的目录排除规则（node_modules、.git、bin、obj、点开头目录等），
            // 含代码工程的笔记目录不会把 node_modules 下的 README 逐个读入；保持同步执行（后台扫描会把刚粘贴的图片当成孤儿）
            foreach (var f in FsWalk.EnumerateFiles(fullDocDir,
                         descendInto: sub => !MdFolderIndex.IsSkippedSearchDirName(Path.GetFileName(sub))))
            {
                var ext = Path.GetExtension(f);
                if (ext.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".markdown", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".txt", StringComparison.OrdinalIgnoreCase))
                    mdPaths.Add(Path.GetFullPath(f));
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("MdOrphanScanDir", ex, fullDocDir);
            return new MdOrphanScanResult(assetsDir, Array.Empty<string>(), true);
        }

        if (unsavedContentsByFullPath != null)
        {
            foreach (var kv in unsavedContentsByFullPath)
            {
                var full = Path.GetFullPath(kv.Key);
                var parent = Path.GetDirectoryName(full)?.TrimEnd('\\', '/');
                if (string.Equals(parent, fullDocDir, StringComparison.OrdinalIgnoreCase))
                    mdPaths.Add(full);
            }
        }

        var docs = new List<(string Dir, string Text)>(mdPaths.Count);
        foreach (var mdPath in mdPaths)
        {
            if (unsavedContentsByFullPath != null &&
                TryGetOverride(unsavedContentsByFullPath, mdPath, out var overrideText))
            {
                docs.Add((Path.GetDirectoryName(mdPath) ?? fullDocDir, overrideText));
                continue;
            }
            try
            {
                var (text, _) = MdFileIo.ReadSmart(mdPath);
                docs.Add((Path.GetDirectoryName(mdPath) ?? fullDocDir, text));
            }
            catch (Exception ex)
            {
                // 任一引用来源文档读取失败都中止清理，避免带着不完整引用信息误删图片
                AppLog.Error("MdOrphanScanRead", ex, mdPath);
                return new MdOrphanScanResult(assetsDir, Array.Empty<string>(), true);
            }
        }

        var orphans = new List<string>();
        foreach (var asset in assetFiles)
        {
            var isReferenced = false;
            foreach (var (refDir, text) in docs)
            {
                // 按引用文档自身所在目录解析相对路径，子目录文档的 ../assets/ 指向本目录 assets
                if (IsAssetReferenced(text, refDir, asset))
                {
                    isReferenced = true;
                    break;
                }
            }
            if (!isReferenced)
                orphans.Add(asset);
        }
        return new MdOrphanScanResult(assetsDir, orphans, false);
    }

    static bool TryGetOverride(
        IReadOnlyDictionary<string, string> map,
        string fullPath,
        out string text)
    {
        if (map.TryGetValue(fullPath, out text!))
            return true;
        foreach (var kv in map)
        {
            if (string.Equals(Path.GetFullPath(kv.Key), fullPath, StringComparison.OrdinalIgnoreCase))
            {
                text = kv.Value;
                return true;
            }
        }
        text = "";
        return false;
    }

    public static bool IsAssetReferencedInAny(
        IEnumerable<string> markdownTexts,
        string docDirFull,
        string assetFullPath)
    {
        var normalizedDocDir = Path.GetFullPath(docDirFull).TrimEnd('\\', '/');
        var normalizedAsset = Path.GetFullPath(assetFullPath);
        foreach (var text in markdownTexts)
        {
            if (IsAssetReferenced(text, normalizedDocDir, normalizedAsset))
                return true;
        }
        return false;
    }

    public static bool IsAssetReferenced(string? markdownText, string docDirFull, string assetFullPath)
    {
        if (string.IsNullOrEmpty(markdownText)) return false;

        var normalizedDocDir = Path.GetFullPath(docDirFull).TrimEnd('\\', '/');
        var normalizedAsset = Path.GetFullPath(assetFullPath);

        if (MatchesExtractedTargets(markdownText, normalizedDocDir, normalizedAsset))
            return true;

        var relSlash = Path.GetRelativePath(normalizedDocDir, normalizedAsset).Replace('\\', '/');
        var relBack = relSlash.Replace('/', '\\');
        var escapedSlash = string.Join('/', relSlash.Split('/').Select(Uri.EscapeDataString));

        return ContainsBoundedPath(markdownText, relSlash)
            || ContainsBoundedPath(markdownText, relBack)
            || (!string.Equals(escapedSlash, relSlash, StringComparison.Ordinal) &&
                ContainsBoundedPath(markdownText, escapedSlash));
    }

    static bool MatchesExtractedTargets(string text, string docDirFull, string assetFullPath)
    {
        foreach (Match m in MdLinkOrImageRegex().Matches(text))
        {
            if (TargetResolvesTo(m.Groups[1].Value, docDirFull, assetFullPath))
                return true;
        }
        foreach (Match m in HtmlAttrRegex().Matches(text))
        {
            if (TargetResolvesTo(m.Groups[1].Value, docDirFull, assetFullPath))
                return true;
        }
        foreach (Match m in RefDefRegex().Matches(text))
        {
            if (TargetResolvesTo(m.Groups[1].Value, docDirFull, assetFullPath))
                return true;
        }
        return false;
    }

    static bool TargetResolvesTo(string rawTarget, string docDirFull, string assetFullPath)
    {
        var clean = CleanTarget(rawTarget);
        if (string.IsNullOrEmpty(clean)) return false;
        if (clean.Contains("://", StringComparison.Ordinal)) return false;

        try
        {
            var resolved = Path.IsPathRooted(clean)
                ? Path.GetFullPath(clean)
                : Path.GetFullPath(Path.Combine(docDirFull, clean.Replace('/', Path.DirectorySeparatorChar)));
            return string.Equals(resolved, assetFullPath, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    static string CleanTarget(string raw)
    {
        var s = raw.Trim();
        if (s.Length == 0) return "";
        if (s.StartsWith('<'))
        {
            int close = s.IndexOf('>');
            if (close > 1) s = s[1..close].Trim();
        }
        else
        {
            int q1 = s.IndexOf(" \"", StringComparison.Ordinal);
            int q2 = s.IndexOf(" '", StringComparison.Ordinal);
            int cut = q1 >= 0 && q2 >= 0 ? Math.Min(q1, q2) : Math.Max(q1, q2);
            if (cut > 0) s = s[..cut].Trim();
        }

        int hash = s.IndexOf('#');
        if (hash >= 0) s = s[..hash];
        int query = s.IndexOf('?');
        if (query >= 0) s = s[..query];

        try { s = Uri.UnescapeDataString(s); }
        catch { }

        return s.Trim();
    }

    static bool ContainsBoundedPath(string text, string pattern)
    {
        int start = 0;
        while (start < text.Length)
        {
            int idx = text.IndexOf(pattern, start, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return false;

            int end = idx + pattern.Length;
            bool leftOk = idx == 0 || !IsIdentChar(text[idx - 1]);
            if (leftOk && idx >= 3 && (text[idx - 1] == '/' || text[idx - 1] == '\\') &&
                text[idx - 2] == '.' && text[idx - 3] == '.')
            {
                leftOk = false; // ../assets/ 指向父目录，不代表同级 assets/
            }
            bool rightOk = end == text.Length || !IsTrailingPathIdentChar(text[end]);
            if (leftOk && rightOk)
                return true;

            start = idx + 1;
        }
        return false;
    }

    static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '-';
    static bool IsTrailingPathIdentChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '-' or '.';

    public static MdRecycleResult MoveToRecycleBin(IEnumerable<string> filePaths, IntPtr ownerHwnd = default)
    {
        var targets = new List<string>();
        foreach (var raw in filePaths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            try
            {
                var full = Path.GetFullPath(raw);
                if (full.StartsWith(@"\\?\", StringComparison.Ordinal))
                    full = full[4..];
                if (File.Exists(full))
                    targets.Add(full);
            }
            catch (Exception ex)
            {
                AppLog.Warn("MdRecyclePath", $"Invalid path {raw}", ex);
            }
        }

        if (targets.Count == 0)
            return new MdRecycleResult(0, 0, Array.Empty<string>());

        if (TryDeleteBatchToRecycleBin(targets, ownerHwnd, out var batchErr))
            return new MdRecycleResult(targets.Count, 0, Array.Empty<string>());

        AppLog.Warn("MdRecycleBatch", $"Batch SHFileOperation returned {batchErr}, falling back per-file");

        int moved = 0;
        var failed = new List<string>();
        foreach (var path in targets)
        {
            if (!File.Exists(path))
            {
                moved++;
                continue;
            }
            if (TryDeleteBatchToRecycleBin([path], ownerHwnd, out var err))
            {
                moved++;
            }
            else
            {
                AppLog.Error("MdRecycleFile", $"SHFileOperation failed (code={err}) for {path}");
                failed.Add(path);
            }
        }
        return new MdRecycleResult(moved, failed.Count, failed);
    }

    const uint FO_DELETE = 0x0003;
    const ushort FOF_SILENT = 0x0004;
    const ushort FOF_NOCONFIRMATION = 0x0010;
    const ushort FOF_ALLOWUNDO = 0x0040;
    const ushort FOF_NOERRORUI = 0x0400;

    static bool TryDeleteBatchToRecycleBin(IReadOnlyList<string> paths, IntPtr ownerHwnd, out int errorCode)
    {
        var joined = string.Join('\0', paths) + "\0";
        IntPtr pFrom = Marshal.StringToHGlobalUni(joined);
        try
        {
            const ushort flags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI;
            bool aborted;
            if (IntPtr.Size == 8)
            {
                var op = new SHFILEOPSTRUCT64
                {
                    hwnd = ownerHwnd,
                    wFunc = FO_DELETE,
                    pFrom = pFrom,
                    pTo = IntPtr.Zero,
                    fFlags = flags,
                };
                errorCode = SHFileOperation64(ref op);
                aborted = op.fAnyOperationsAborted;
            }
            else
            {
                var op = new SHFILEOPSTRUCT32
                {
                    hwnd = ownerHwnd,
                    wFunc = FO_DELETE,
                    pFrom = pFrom,
                    pTo = IntPtr.Zero,
                    fFlags = flags,
                };
                errorCode = SHFileOperation32(ref op);
                aborted = op.fAnyOperationsAborted;
            }
            return errorCode == 0 && !aborted && paths.All(p => !File.Exists(p));
        }
        finally
        {
            Marshal.FreeHGlobal(pFrom);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT64
    {
        public IntPtr hwnd;
        public uint wFunc;
        public IntPtr pFrom;
        public IntPtr pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public IntPtr lpszProgressTitle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    struct SHFILEOPSTRUCT32
    {
        public IntPtr hwnd;
        public uint wFunc;
        public IntPtr pFrom;
        public IntPtr pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public IntPtr lpszProgressTitle;
    }

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode)]
    static extern int SHFileOperation64(ref SHFILEOPSTRUCT64 lpFileOp);

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode)]
    static extern int SHFileOperation32(ref SHFILEOPSTRUCT32 lpFileOp);
}

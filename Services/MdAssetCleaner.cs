using System.IO;
using System.Runtime.InteropServices;
using System.Text;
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

    [GeneratedRegex(@"!?\[(?:[^\[\]\r\n]|\[[^\[\]\r\n]*\])*\]\((<[^>\r\n]+>(?:[ \t]+[""'][^""'\r\n]*[""'])?|(?:[^()\r\n]|\([^()\r\n]*\))+)\)")]
    private static partial Regex MdLinkOrImageRegex();

    [GeneratedRegex(@"(?:src|href)\s*=\s*(?:""([^""\r\n]+)""|'([^'\r\n]+)'|([^\s>""'\r\n]+))", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlAttrRegex();

    [GeneratedRegex(@"<(?:img|a|source)\b[^>]*?\b(?:src|href)\s*=\s*([^""'>\r\n]+)", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlUnquotedAttrRegex();

    [GeneratedRegex(@"^\s*\[(?:[^\[\]\r\n]|\[[^\[\]\r\n]*\])+\]:\s*(<[^>\r\n]+>|\S+)", RegexOptions.Multiline)]
    private static partial Regex RefDefRegex();

    /// <summary>
    /// 孤儿扫描仅跳过版本控制、构建产物、依赖包与同级 assets 目录，
    /// 不一刀切跳过所有点开头目录（保护 .github / .vitepress / .obsidian 等文档目录中的 ../assets 引用）。
    /// </summary>
    internal static bool IsSkippedOrphanScanDirName(string name) =>
        name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
        name.Equals(".hg", StringComparison.OrdinalIgnoreCase) ||
        name.Equals(".svn", StringComparison.OrdinalIgnoreCase) ||
        name.Equals(".vs", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("node_modules", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("assets", StringComparison.OrdinalIgnoreCase);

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
                         descendInto: sub => !IsSkippedOrphanScanDirName(Path.GetFileName(sub))))
            {
                if (IsNoteDocExtension(Path.GetExtension(f)))
                    mdPaths.Add(Path.GetFullPath(f));
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("MdOrphanScanDir", ex, fullDocDir);
            return new MdOrphanScanResult(assetsDir, Array.Empty<string>(), true);
        }

        var onDisk = new HashSet<string>(mdPaths, StringComparer.OrdinalIgnoreCase);
        if (unsavedContentsByFullPath != null)
        {
            var docDirPrefix = fullDocDir.EndsWith(Path.DirectorySeparatorChar)
                ? fullDocDir
                : fullDocDir + Path.DirectorySeparatorChar;
            foreach (var kv in unsavedContentsByFullPath)
            {
                if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                var full = Path.GetFullPath(kv.Key);
                if (full.StartsWith(docDirPrefix, StringComparison.OrdinalIgnoreCase) &&
                    IsNoteDocExtension(Path.GetExtension(full)))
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
                if (!onDisk.Contains(mdPath)) continue;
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

        try
        {
            foreach (var draft in MdDraftStore.RecoverySources())
                if (draft.FilePath is { } file && Path.IsPathFullyQualified(file) &&
                    mdPaths.Contains(Path.GetFullPath(file)))
                    docs.Add((Path.GetDirectoryName(file) ?? fullDocDir, draft.Content));
        }
        catch (Exception ex)
        {
            AppLog.Warn("MdOrphanScanDrafts", "Cannot inspect saved drafts.", ex);
            return new MdOrphanScanResult(assetsDir, Array.Empty<string>(), true);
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

    static bool IsNoteDocExtension(string ext) =>
        ext.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".markdown", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".txt", StringComparison.OrdinalIgnoreCase);

    public static bool IsAssetReferenced(string? markdownText, string docDirFull, string assetFullPath)
    {
        if (string.IsNullOrEmpty(markdownText)) return false;

        var normalizedDocDir = Path.GetFullPath(docDirFull).TrimEnd('\\', '/');
        var normalizedAsset = Path.GetFullPath(assetFullPath);

        if (MatchesExtractedTargets(markdownText, normalizedDocDir, normalizedAsset))
            return true;

        var relSlash = Path.GetRelativePath(normalizedDocDir, normalizedAsset).Replace('\\', '/');
        var relBack = relSlash.Replace('/', '\\');
        var spaceEscapedSlash = relSlash.Replace(" ", "%20");
        var escapedSlash = string.Join('/', relSlash.Split('/').Select(Uri.EscapeDataString));

        if (ContainsBoundedPath(markdownText, relSlash)
            || ContainsBoundedPath(markdownText, relBack)
            || (!string.Equals(spaceEscapedSlash, relSlash, StringComparison.Ordinal) &&
                ContainsBoundedPath(markdownText, spaceEscapedSlash))
            || (!string.Equals(escapedSlash, relSlash, StringComparison.Ordinal) &&
                !string.Equals(escapedSlash, spaceEscapedSlash, StringComparison.Ordinal) &&
                ContainsBoundedPath(markdownText, escapedSlash)))
        {
            return true;
        }

        if (markdownText.Contains('%'))
        {
            var decoded = UnescapePercentSafe(markdownText);
            if (!string.Equals(decoded, markdownText, StringComparison.Ordinal))
            {
                if (ContainsBoundedPath(decoded, relSlash) || ContainsBoundedPath(decoded, relBack))
                    return true;
            }
        }

        return false;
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
            var val = m.Groups[1].Success ? m.Groups[1].Value
                : m.Groups[2].Success ? m.Groups[2].Value
                : m.Groups[3].Value;
            if (TargetResolvesTo(val, docDirFull, assetFullPath))
                return true;
        }
        foreach (Match m in HtmlUnquotedAttrRegex().Matches(text))
        {
            var rawVal = m.Groups[1].Value.Trim();
            if (rawVal.EndsWith('/')) rawVal = rawVal[..^1].TrimEnd();
            if (TargetResolvesTo(rawVal, docDirFull, assetFullPath))
                return true;
            // 处理 <img src=assets/架构 1.png width=200> 中后续属性分隔
            var attrCut = TrailingHtmlAttrRegex().Match(rawVal);
            if (attrCut.Success && attrCut.Index > 0 &&
                TargetResolvesTo(rawVal[..attrCut.Index].TrimEnd(), docDirFull, assetFullPath))
                return true;
        }
        foreach (Match m in RefDefRegex().Matches(text))
        {
            if (TargetResolvesTo(m.Groups[1].Value, docDirFull, assetFullPath))
                return true;
        }
        return false;
    }

    [GeneratedRegex(@"\s+[a-zA-Z_:][\w:.-]*\s*=")]
    private static partial Regex TrailingHtmlAttrRegex();

    static bool TargetResolvesTo(string rawTarget, string docDirFull, string assetFullPath)
    {
        var core = StripAngleAndTitle(rawTarget);
        if (string.IsNullOrEmpty(core)) return false;
        if (core.Contains("://", StringComparison.Ordinal)) return false;

        // 1) 先不剥离 '#' / '?' 直接比对（含原样与 %20 URL 解码后）：保护 "assets/C# 架构.png" / "assets/C#%20架构.png"
        if (PathMatchesAsset(core, docDirFull, assetFullPath))
            return true;
        var unescapedCore = UnescapePercentSafe(core);
        if (!string.Equals(unescapedCore, core, StringComparison.Ordinal) &&
            PathMatchesAsset(unescapedCore, docDirFull, assetFullPath))
            return true;

        // 2) 再剥离查询串与锚点（兼顾文件名本身含 '#' 后接 '#anchor' 的场景）
        var stripped = StripQueryAndFragment(core, useLastHash: false);
        if (!string.Equals(stripped, core, StringComparison.Ordinal))
        {
            if (PathMatchesAsset(stripped, docDirFull, assetFullPath) ||
                PathMatchesAsset(UnescapePercentSafe(stripped), docDirFull, assetFullPath))
                return true;
        }

        if (core.IndexOf('#') != core.LastIndexOf('#'))
        {
            var strippedLast = StripQueryAndFragment(core, useLastHash: true);
            if (PathMatchesAsset(strippedLast, docDirFull, assetFullPath) ||
                PathMatchesAsset(UnescapePercentSafe(strippedLast), docDirFull, assetFullPath))
                return true;
        }

        return false;
    }

    static bool PathMatchesAsset(string candidate, string docDirFull, string assetFullPath)
    {
        var s = candidate.Trim();
        if (s.Length == 0) return false;
        try
        {
            var resolved = Path.IsPathRooted(s)
                ? Path.GetFullPath(s)
                : Path.GetFullPath(Path.Combine(docDirFull, s.Replace('/', Path.DirectorySeparatorChar)));
            return string.Equals(resolved, assetFullPath, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    internal static string StripAngleAndTitle(string raw)
    {
        var s = raw.Trim();
        if (s.Length == 0) return "";
        if (s.StartsWith('<'))
        {
            int close = s.IndexOf('>');
            if (close > 1) return s[1..close].Trim();
        }
        else if (s.Length >= 3 && (s[^1] == '"' || s[^1] == '\''))
        {
            char quote = s[^1];
            for (int i = 1; i < s.Length - 1; i++)
            {
                if ((s[i - 1] == ' ' || s[i - 1] == '\t') && s[i] == quote)
                {
                    s = s[..(i - 1)].TrimEnd(' ', '\t');
                    break;
                }
            }
        }
        return s.Trim();
    }

    internal static string StripQueryAndFragment(string s, bool useLastHash = false)
    {
        int hash = useLastHash ? s.LastIndexOf('#') : s.IndexOf('#');
        if (hash >= 0) s = s[..hash];
        int query = s.IndexOf('?');
        if (query >= 0) s = s[..query];
        return s.Trim();
    }

    /// <summary>
    /// 逐段解码合法的 %HH UTF-8 字节序列，遇到非十六进制的孤立 '%'（如 "100% 完成"）原样保留且绝不抛异常。
    /// </summary>
    internal static string UnescapePercentSafe(string input)
    {
        if (string.IsNullOrEmpty(input) || !input.Contains('%'))
            return input;

        var sb = new StringBuilder(input.Length);
        byte[]? buf = null;
        int i = 0;
        while (i < input.Length)
        {
            if (input[i] == '%' && i + 2 < input.Length &&
                TryParseHexByte(input[i + 1], input[i + 2], out byte first))
            {
                buf ??= new byte[input.Length / 3 + 1];
                int count = 0;
                buf[count++] = first;
                i += 3;
                while (i + 2 < input.Length && input[i] == '%' &&
                       TryParseHexByte(input[i + 1], input[i + 2], out byte next))
                {
                    buf[count++] = next;
                    i += 3;
                }
                sb.Append(Encoding.UTF8.GetString(buf, 0, count));
            }
            else
            {
                sb.Append(input[i]);
                i++;
            }
        }
        return sb.ToString();
    }

    static bool TryParseHexByte(char hi, char lo, out byte value)
    {
        int h = HexVal(hi);
        int l = HexVal(lo);
        if (h < 0 || l < 0)
        {
            value = 0;
            return false;
        }
        value = (byte)((h << 4) | l);
        return true;
    }

    static int HexVal(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1,
    };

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
    internal const ushort FOF_SILENT = 0x0004;
    internal const ushort FOF_NOCONFIRMATION = 0x0010;
    internal const ushort FOF_ALLOWUNDO = 0x0040;
    internal const ushort FOF_NOERRORUI = 0x0400;
    internal const ushort FOF_WANTNUKEWARNING = 0x4000;

    /// <summary>测试注入点：拦截底层 SHFileOperationW 调用以验证标志位与无回收站卷保护。</summary>
    internal static Func<IReadOnlyList<string>, IntPtr, ushort, (int ErrorCode, bool Aborted)>? ShFileOpOverride;

    /// <summary>
    /// 判断目标路径所在卷是否具备标准本地回收站（仅本地固定磁盘 Fixed 支持回收站；
    /// UNC 网络共享、映射网络盘、U 盘 Removable 等默认无回收站，绝不能静默加 FOF_NOCONFIRMATION 压制永久删除确认）。
    /// </summary>
    public static bool IsVolumeRecycleCapable(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return false;
        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal) ||
            fullPath.StartsWith("//", StringComparison.Ordinal))
            return false;
        try
        {
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
                return false;
            return new DriveInfo(root).DriveType == DriveType.Fixed;
        }
        catch
        {
            return false;
        }
    }

    internal static ushort BuildRecycleOperationFlags(bool allFixedRecycleCapable) =>
        allFixedRecycleCapable
            ? (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING | FOF_SILENT | FOF_NOERRORUI)
            : (ushort)(FOF_ALLOWUNDO | FOF_WANTNUKEWARNING);

    static bool TryDeleteBatchToRecycleBin(IReadOnlyList<string> paths, IntPtr ownerHwnd, out int errorCode)
    {
        bool allRecycleCapable = paths.All(IsVolumeRecycleCapable);
        ushort flags = BuildRecycleOperationFlags(allRecycleCapable);

        if (ShFileOpOverride != null)
        {
            var (code, wasAborted) = ShFileOpOverride(paths, ownerHwnd, flags);
            errorCode = code;
            return code == 0 && !wasAborted;
        }

        // 无宿主窗口（后台/无头调用）且目标位于无回收站卷（如 UNC/U 盘）时直接拒绝，既防静默物理销毁也防无主模态框阻塞
        if (!allRecycleCapable && ownerHwnd == IntPtr.Zero)
        {
            errorCode = 0x78; // DE_ACCESSDENIED
            return false;
        }

        var joined = string.Join('\0', paths) + "\0";
        IntPtr pFrom = Marshal.StringToHGlobalUni(joined);
        try
        {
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

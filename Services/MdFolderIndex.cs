using System.IO;
using System.Text;

namespace TodoApp.Services;

public sealed record MdSearchHit(
    string FilePath,
    string RelativePath,
    string Title,
    int LineNumber,
    int Column,
    int MatchLength,
    string Snippet);

/// <summary>
/// 跨文档全文检索（按需建索引）：
/// 仅在用户主动选择目录触发检索时建立内存中倒排索引（ASCII 词 + CJK 二元切片），
/// 复查时按文件修改时间与大小增量更新，避免全盘后台扫描。
/// </summary>
public sealed class MdFolderIndex
{
    sealed class IndexedDoc
    {
        public required string Path { get; init; }
        public required string RelativePath { get; init; }
        public required string Title { get; init; }
        public required long WriteTicks { get; init; }
        public required long Length { get; init; }
        public required string Text { get; init; }
        public required List<string> Tokens { get; init; }
    }

    public const int DefaultMaxFiles = 2000;
    public const long DefaultMaxTotalBytes = 64L * 1024 * 1024;
    const long MaxSingleFileBytes = 4L * 1024 * 1024;

    readonly int _maxFiles;
    readonly long _maxTotalBytes;
    readonly object _gate = new();
    long _generation;
    string _folder = "";
    long _totalBytes;
    bool _isTruncated;
    readonly Dictionary<string, IndexedDoc> _docs = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, HashSet<string>> _inverted = new(StringComparer.OrdinalIgnoreCase);

    public MdFolderIndex(int maxFiles = DefaultMaxFiles, long maxTotalBytes = DefaultMaxTotalBytes)
    {
        _maxFiles = Math.Max(1, maxFiles);
        _maxTotalBytes = Math.Max(1, maxTotalBytes);
    }

    public int MaxFiles => _maxFiles;
    public long MaxTotalBytes => _maxTotalBytes;

    public string CurrentFolder
    {
        get { lock (_gate) return _folder; }
    }

    public int DocumentCount
    {
        get { lock (_gate) return _docs.Count; }
    }

    public long TotalBytes
    {
        get { lock (_gate) return _totalBytes; }
    }

    public bool IsTruncated
    {
        get { lock (_gate) return _isTruncated; }
    }

    public bool HadEnumerationErrors
    {
        get { lock (_gate) return _hadEnumerationErrors; }
    }

    bool _hadEnumerationErrors;

    /// <summary>测试用：替换目录枚举。返回的序列若在遍历时抛错，索引应跳过该目录而不是整次失败。</summary>
    internal static Func<string, IEnumerable<string>>? EnumerateDirectoriesOverride;

    internal static Func<string, IEnumerable<string>>? EnumerateFilesOverride;

    public void Clear()
    {
        lock (_gate)
        {
            _generation++;
            _folder = "";
            _docs.Clear();
            _inverted.Clear();
            _totalBytes = 0;
            _isTruncated = false;
            _hadEnumerationErrors = false;
        }
    }

    public Task<int> BuildOrRefreshAsync(string folder, CancellationToken ct = default)
    {
        var fullRoot = Path.GetFullPath(folder).TrimEnd('\\', '/');
        long myGen;
        Dictionary<string, (long WriteTicks, long Length)> existingMeta;
        lock (_gate)
        {
            myGen = ++_generation;
            existingMeta = string.Equals(_folder, fullRoot, StringComparison.OrdinalIgnoreCase)
                ? _docs.ToDictionary(
                    kv => kv.Key,
                    kv => (kv.Value.WriteTicks, kv.Value.Length),
                    StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, (long WriteTicks, long Length)>(StringComparer.OrdinalIgnoreCase);
        }

        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var diskFiles = EnumerateSearchableFiles(fullRoot, ct, out var hadEnumErrors);
            diskFiles.Sort(StringComparer.OrdinalIgnoreCase);
            var toIndex = new List<(string Path, long WriteTicks, long Length)>();
            int keptCount = 0;
            long keptBytes = 0;
            bool truncated = false;

            // FileInfo 磁盘采样全部在 _gate 锁外进行，避免阻塞 UI 线程 Search / Clear；
            // 中途取消直接退出，绝不提前改写 _folder / _docs / _totalBytes
            foreach (var f in diskFiles)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var info = new FileInfo(f);
                    if (!info.Exists || info.Length > MaxSingleFileBytes) continue;

                    if (keptCount >= _maxFiles || keptBytes + info.Length > _maxTotalBytes)
                    {
                        truncated = true;
                        break;
                    }

                    seen.Add(f);
                    keptCount++;
                    keptBytes += info.Length;

                    var writeTicks = info.LastWriteTimeUtc.Ticks;
                    if (existingMeta.TryGetValue(f, out var existing) &&
                        existing.WriteTicks == writeTicks &&
                        existing.Length == info.Length)
                        continue;
                    toIndex.Add((f, writeTicks, info.Length));
                }
                catch (Exception ex)
                {
                    AppLog.Warn("MdFolderIndexStat", $"Failed to stat {f}", ex);
                }
            }

            var updated = new List<IndexedDoc>(toIndex.Count);
            foreach (var item in toIndex)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var (text, _) = MdFileIo.ReadSmart(item.Path);
                    var rel = Path.GetRelativePath(fullRoot, item.Path);
                    var title = ExtractTitle(text, Path.GetFileName(item.Path));
                    var tokens = ExtractTokens(text);
                    updated.Add(new IndexedDoc
                    {
                        Path = item.Path,
                        RelativePath = rel,
                        Title = title,
                        WriteTicks = item.WriteTicks,
                        Length = item.Length,
                        Text = text,
                        Tokens = tokens,
                    });
                }
                catch (Exception ex)
                {
                    AppLog.Warn("MdFolderIndexRead", $"Failed to read {item.Path}", ex);
                }
            }

            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                ct.ThrowIfCancellationRequested();
                // 若期间已发起更新代际的建索引或 Clear()，旧任务静默让位，绝不抹除新目录索引
                if (_generation != myGen)
                    return _docs.Count;

                if (!string.Equals(_folder, fullRoot, StringComparison.OrdinalIgnoreCase))
                {
                    _folder = fullRoot;
                    _docs.Clear();
                    _inverted.Clear();
                }
                else
                {
                    var removed = _docs.Keys.Where(k => !seen.Contains(k)).ToList();
                    foreach (var r in removed)
                        RemoveDocLocked(r);
                }

                foreach (var doc in updated)
                {
                    RemoveDocLocked(doc.Path);
                    _docs[doc.Path] = doc;
                    foreach (var tok in doc.Tokens)
                    {
                        if (!_inverted.TryGetValue(tok, out var set))
                        {
                            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            _inverted[tok] = set;
                        }
                        set.Add(doc.Path);
                    }
                }
                _totalBytes = _docs.Values.Sum(d => d.Length);
                _isTruncated = truncated;
                _hadEnumerationErrors = hadEnumErrors;
                return _docs.Count;
            }
        }, ct);
    }

    public List<MdSearchHit> Search(string query, int maxResults = 200)
    {
        var hits = new List<MdSearchHit>();
        var q = query.Trim();
        if (q.Length == 0) return hits;

        List<IndexedDoc> candidates;
        lock (_gate)
        {
            if (_docs.Count == 0) return hits;
            var qTokens = ExtractTokens(q);
            if (qTokens.Count > 0)
            {
                HashSet<string>? intersect = null;
                foreach (var tok in qTokens)
                {
                    HashSet<string>? posting = null;
                    if (IsAsciiToken(tok))
                    {
                        // ASCII 词表按整词建索引：查询英文/数字前缀或子串（>=2 字符）时，取所有包含该子串词键的文档并集
                        foreach (var kv in _inverted)
                        {
                            if (kv.Key.Contains(tok, StringComparison.OrdinalIgnoreCase))
                            {
                                posting ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                                posting.UnionWith(kv.Value);
                            }
                        }
                    }
                    else
                    {
                        _inverted.TryGetValue(tok, out posting);
                    }

                    if (posting == null || posting.Count == 0)
                    {
                        intersect = new HashSet<string>();
                        break;
                    }
                    if (intersect == null)
                        intersect = new HashSet<string>(posting, StringComparer.OrdinalIgnoreCase);
                    else
                        intersect.IntersectWith(posting);
                    if (intersect.Count == 0) break;
                }
                candidates = intersect == null
                    ? _docs.Values.ToList()
                    : intersect.Where(_docs.ContainsKey).Select(p => _docs[p]).ToList();
            }
            else
            {
                candidates = _docs.Values.ToList();
            }
        }

        candidates.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath));

        foreach (var doc in candidates)
        {
            ScanDocLines(doc, q, hits, maxResults);
            if (hits.Count >= maxResults) break;
        }
        return hits;
    }

    static void ScanDocLines(IndexedDoc doc, string query, List<MdSearchHit> hits, int maxResults)
    {
        var text = doc.Text;
        int pos = 0;
        int lineNo = 0;
        while (pos <= text.Length)
        {
            int nl = text.IndexOf('\n', pos);
            int end = nl >= 0 ? nl : text.Length;
            int len = end - pos;
            if (len > 0 && text[pos + len - 1] == '\r') len--;
            if (len > 0)
            {
                var lineSpan = text.AsSpan(pos, len);
                int col = lineSpan.IndexOf(query.AsSpan(), StringComparison.OrdinalIgnoreCase);
                if (col >= 0)
                {
                    var snippet = BuildSnippet(lineSpan, col, query.Length);
                    hits.Add(new MdSearchHit(doc.Path, doc.RelativePath, doc.Title, lineNo, col, query.Length, snippet));
                    if (hits.Count >= maxResults) return;
                }
            }
            lineNo++;
            if (nl < 0) break;
            pos = nl + 1;
        }
    }

    static string BuildSnippet(ReadOnlySpan<char> line, int col, int matchLen)
    {
        int start = Math.Max(0, col - 24);
        int end = Math.Min(line.Length, col + matchLen + 56);
        var slice = line[start..end].Trim().ToString();
        if (start > 0) slice = "…" + slice;
        if (end < line.Length) slice += "…";
        return slice;
    }

    void RemoveDocLocked(string path)
    {
        if (!_docs.TryGetValue(path, out var old)) return;
        _docs.Remove(path);
        foreach (var tok in old.Tokens)
        {
            if (_inverted.TryGetValue(tok, out var set))
            {
                set.Remove(path);
                if (set.Count == 0) _inverted.Remove(tok);
            }
        }
    }

    static string ExtractTitle(string text, string fallback)
    {
        int pos = 0;
        for (int i = 0; i < 20 && pos <= text.Length; i++)
        {
            int nl = text.IndexOf('\n', pos);
            int end = nl >= 0 ? nl : text.Length;
            var span = text.AsSpan(pos, end - pos).Trim();
            if (span.StartsWith("# "))
            {
                var t = span[2..].Trim().ToString();
                if (t.Length > 0) return t;
            }
            if (nl < 0) break;
            pos = nl + 1;
        }
        return fallback;
    }

    static List<string> ExtractTokens(string text)
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var asciiBuf = new StringBuilder();
        char prevNonAscii = '\0';

        foreach (char ch in text)
        {
            if (ch <= 0x7F)
            {
                prevNonAscii = '\0';
                if (char.IsLetterOrDigit(ch) || ch == '_')
                {
                    asciiBuf.Append(char.ToLowerInvariant(ch));
                }
                else
                {
                    if (asciiBuf.Length >= 2) tokens.Add(asciiBuf.ToString());
                    asciiBuf.Clear();
                }
            }
            else
            {
                if (asciiBuf.Length >= 2) tokens.Add(asciiBuf.ToString());
                asciiBuf.Clear();

                if (char.IsLetterOrDigit(ch))
                {
                    if (prevNonAscii != '\0')
                        tokens.Add(string.Concat(prevNonAscii, ch));
                    prevNonAscii = ch;
                }
                else
                {
                    prevNonAscii = '\0';
                }
            }
        }
        if (asciiBuf.Length >= 2) tokens.Add(asciiBuf.ToString());
        return tokens.ToList();
    }

    /// <summary>搜索索引不进入的目录名（点开头、assets、node_modules、bin、obj）；MdAssetCleaner 的引用扫描复用同一规则。</summary>
    internal static bool IsSkippedSearchDirName(string name) =>
        name.StartsWith('.') ||
        name.Equals("assets", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("node_modules", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("obj", StringComparison.OrdinalIgnoreCase);

    static bool IsAsciiToken(string tok)
    {
        foreach (char c in tok)
            if (c > 0x7F) return false;
        return true;
    }

    static List<string> EnumerateSearchableFiles(string root, CancellationToken ct, out bool hadErrors)
    {
        hadErrors = false;
        var result = new List<string>();
        if (FsWalk.IsExistingLink(root))
            return result;

        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            List<string> subs;
            try
            {
                subs = (EnumerateDirectoriesOverride ?? Directory.EnumerateDirectories)(dir).ToList();
            }
            catch (Exception ex)
            {
                hadErrors = true;
                AppLog.Warn("MdFolderIndexEnumDirs", $"Failed to enumerate {dir}", ex);
                continue;
            }

            foreach (var sub in subs)
            {
                if (IsSkippedSearchDirName(Path.GetFileName(sub)))
                    continue;
                // 跳过 junction/symlink（FsWalk 只对名字代理重解析点判为链接，云同步占位目录照常索引）：
                // 环状链接若被入栈会让枚举永不终止
                if (FsWalk.IsLink(sub))
                    continue;
                stack.Push(sub);
            }

            List<string> files;
            try
            {
                files = (EnumerateFilesOverride ?? Directory.EnumerateFiles)(dir).ToList();
            }
            catch (Exception ex)
            {
                hadErrors = true;
                AppLog.Warn("MdFolderIndexEnumFiles", $"Failed to enumerate files in {dir}", ex);
                continue;
            }

            foreach (var f in files)
            {
                var ext = Path.GetExtension(f);
                if (ext.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".markdown", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".txt", StringComparison.OrdinalIgnoreCase))
                    result.Add(f);
            }
        }
        return result;
    }
}

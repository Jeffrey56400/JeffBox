using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using static TodoApp.Services.ToolFiles;

namespace TodoApp.Services;

internal sealed record FileStamp(string Name, long Bytes, long UtcTicks, string? Digest)
{
    internal static FileStamp Read(string root, string file, bool full, CancellationToken token)
    {
        var info = new FileInfo(file);
        long stamp = info.LastWriteTimeUtc.Ticks, bytes = info.Length;
        string? hash = null;
        if (full)
        {
            using var input = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            hash = Hash(input, null, token);
            info.Refresh();
            if (!info.Exists || info.Length != bytes || info.LastWriteTimeUtc.Ticks != stamp) throw new IOException(T("文件发生变化", "File changed"));
        }
        return new(Path.GetRelativePath(root, file), bytes, stamp, hash);
    }
    internal static string Hash(Stream source, Stream? destination, CancellationToken token)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            int n;
            while ((n = source.Read(buffer, 0, buffer.Length)) != 0)
            {
                token.ThrowIfCancellationRequested();
                digest.AppendData(buffer, 0, n);
                destination?.Write(buffer, 0, n);
            }
            return Convert.ToHexString(digest.GetHashAndReset());
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }
}

internal static class LocalFiles
{
    internal sealed record SearchEntry(string Name, string FullName, string Folder, long Bytes, DateTime Changed)
    {
        public string Detail => Size(Bytes) + "   ·   " + Changed.ToString("g");
        public override string ToString() => Name + "    " + Folder;
    }

    internal static SearchEntry[] Search(string root,string query,List<string> skipped,CancellationToken token)
    {
        root=Path.TrimEndingDirectorySeparator(LocalPath(root));
        int prefix=root.Length+(Path.EndsInDirectorySeparator(root)?0:1);
        var filter = new FileMatcher(query);
        var rows = new List<SearchEntry>();
        foreach (var file in Walk(root, skipped, token))
        {
            // Descendants come from Walk. Match relative folders as well as the leaf.
            var relative=file.FullName.AsSpan(prefix);
            if (!filter.Matches(relative)) continue;
            try
            {
                var folder=Path.GetDirectoryName(relative);
                rows.Add(new(file.Name,file.FullName,folder.IsEmpty?".":folder.ToString(),file.Length,file.LastWriteTime));
                if (rows.Count == 501) break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped.Add(file.FullName); }
        }
        return rows.ToArray();
    }

    internal static bool Under(string root, string file)
    {
        string prefix = Path.TrimEndingDirectorySeparator(LocalPath(root));
        string dest = LocalPath(file);
        return dest.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
            dest.StartsWith(Path.EndsInDirectorySeparator(prefix) ? prefix : prefix + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
    internal static void Validate(string path)
    {
        var file = LocalPath(path);
        for (string? current = file; current != null; current = Path.GetDirectoryName(current))
            if (FsWalk.IsExistingLink(current)) throw new IOException(T("已跳过链接路径", "Linked paths are not followed") + " · " + current);
    }

    internal static IEnumerable<FileInfo> Walk(string root, List<string> skipped, CancellationToken token, int limit = 150000)
    {
        var dir = new DirectoryInfo(LocalPath(root));
        Validate(dir.FullName);
        if (!dir.Exists) throw new DirectoryNotFoundException(dir.FullName);
        var stack = new Stack<DirectoryInfo>();
        stack.Push(dir);
        int seen = 0;
        while (stack.TryPop(out var next))
        {
            token.ThrowIfCancellationRequested();
            IEnumerator<FileSystemInfo> entries;
            try
            {
                if (FsWalk.IsLink(next.FullName)) { skipped.Add(next.FullName); continue; }
                entries = next.EnumerateFileSystemInfos().GetEnumerator();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped.Add(next.FullName); continue; }
            using (entries)
            while (true)
            {
                token.ThrowIfCancellationRequested();
                FileSystemInfo entry;
                try
                {
                    if (!entries.MoveNext()) break;
                    entry = entries.Current;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { skipped.Add(next.FullName); break; }
                if (++seen > limit) throw new InvalidDataException(T("项目过多，选择小一级目录。", "Too many entries. Choose a smaller folder."));
                if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                { skipped.Add(entry.FullName); continue; }
                if (entry is DirectoryInfo child) stack.Push(child);
                else if (entry is FileInfo file) yield return file;
            }
        }
    }
}

// Positive terms must all match. A leading minus excludes a term. No shell expansion.
internal sealed class FileMatcher
{
    readonly (string Term, bool Exclude, bool Pattern)[] _terms;
    internal FileMatcher(string query)
    {
        _terms = query.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(s=>
        {
            bool negative = s.Length > 1 && s[0]=='-';
            return ((negative?s[1..]:s).Replace('/','\\'),negative,s.Contains('*')||s.Contains('?'));
        }).ToArray();
    }
    internal bool Matches(ReadOnlySpan<char> text)
    {
        foreach (var (term,exclude,pattern) in _terms)
        {
            bool match = pattern
                ? Mask(term,text)
                : text.Contains(term,StringComparison.OrdinalIgnoreCase);
            if (match == exclude) return false;
        }
        return true;
    }

    // The wildcard matcher treats a backslash as an escape. Compare one component at a time.
    static bool Mask(ReadOnlySpan<char> mask,ReadOnlySpan<char> path)
    {
        if (!mask.Contains('\\'))
            return System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(mask,Path.GetFileName(path),true);
        while(true)
        {
            int m=mask.IndexOf('\\');
            int p=path.IndexOfAny('\\','/');
            if(m<0 || p<0)
                return m==p && System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(mask,path,true);
            if(!System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(mask[..m],path[..p],true))return false;
            mask=mask[(m+1)..];path=path[(p+1)..];
        }
    }
}

internal sealed record DeliveryRow(string Status, string Name, FileStamp? Current, string? Prior = null, bool Blocked = false)
{
    public bool Included { get; set; } = Current != null && !Blocked;
    public bool CanInclude => Current != null && !Blocked;
    public bool Unchanged { get; init; }
    public string Caption => $"{Status}  ·  {Name}" + (Current == null ? "" : "   " + Size(Current.Bytes));
    public override string ToString() => Caption;
}

internal sealed record DeliveryPlan(string CurrentRoot, string? PreviousRoot, bool Verified, List<DeliveryRow> Rows, List<string> Skipped)
{
    internal static bool Sensitive(string relative)
    {
        foreach (var segment in relative.Split('\\', '/'))
        {
            string low = segment.ToLowerInvariant();
            if (low is ".git" or ".svn" or ".ssh" or ".idea" or "node_modules" or "desktop.ini" or "thumbs.db" or "settings.json"
                || low.StartsWith(".env", StringComparison.Ordinal) || low.StartsWith("~", StringComparison.Ordinal) ||
                low.Contains("内部") || low.Contains("internal") || low.Contains("private") || low.Contains("secret") ||
                Path.GetExtension(low) is ".key" or ".pem" or ".pfx" or ".p12" or ".bak" or ".log" or ".tmp" or ".dmp") return true;
        }
        return false;
    }

    internal static DeliveryPlan Inspect(string current, string? previous, bool verify, CancellationToken token,string? exclusions=null)
    {
        var masks=(exclusions??"").Split([';','；','\n','\r'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        if(masks.Length>60 || masks.Any(m=>m.Length>220 || m.IndexOfAny([':','/','\\'])>=0))
            throw new InvalidDataException(T("请用文件名或通配符排除文件。","Use file name masks without paths."));
        bool Block(string relative)=>Sensitive(relative)||masks.Any(mask=>System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(mask,Path.GetFileName(relative),true));
        current = LocalPath(current);
        previous = string.IsNullOrWhiteSpace(previous) ? null : LocalPath(previous);
        if (previous != null && (LocalFiles.Under(current, previous) || LocalFiles.Under(previous, current)))
            throw new InvalidDataException(T("两版目录不能相同或相互嵌套。", "Select two separate, non-nested folders."));
        var skipped = new List<string>();
        Dictionary<string, FileStamp> Read(string root)
        {
            var files = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in LocalFiles.Walk(root, skipped, token, 50000))
            {
                try
                {
                    string relative = Path.GetRelativePath(root, file.FullName);
                    var value = FileStamp.Read(root, file.FullName, verify && !Block(relative), token);
                    if (!files.TryAdd(value.Name, value)) throw new InvalidDataException(T("文件名冲突", "Name conflict") + " · " + value.Name);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped.Add(file.FullName); }
            }
            return files;
        }
        var now = Read(current);
        var old = previous == null ? new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase) : Read(previous);
        static Dictionary<string, List<FileStamp>> Group(IEnumerable<FileStamp> set) => set.Where(f => f.Digest != null)
            .GroupBy(f => f.Digest!).ToDictionary(g => g.Key, g => g.ToList());
        var missing = Group(old.Values.Where(f => !now.ContainsKey(f.Name)));
        var added = Group(now.Values.Where(f => !old.ContainsKey(f.Name)));
        var duplicate = Group(now.Values);
        var moved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rows = new List<DeliveryRow>();
        foreach (var (name, value) in now)
        {
            token.ThrowIfCancellationRequested();
            if (Block(name)) { rows.Add(new(T("排除", "Excluded"), name, value, Blocked: true)); continue; }
            string state = previous == null ? T("本次", "Current") : T("新增", "New");
            string? prior = null;
            bool unchanged = false;
            if (old.TryGetValue(name, out var last))
            {
                unchanged = verify ? last.Digest == value.Digest : last.Bytes == value.Bytes && last.UtcTicks == value.UtcTicks;
                state = !unchanged ? T("修改", "Changed") : !verify ? T("未复核", "Unchecked") : last.UtcTicks == value.UtcTicks ?
                    T("相同", "Same") : T("仅时间变化", "Timestamp only");
            }
            else if (value.Digest is string hash && missing.TryGetValue(hash, out var links))
            {
                if (links.Count == 1 && added[hash].Count == 1)
                {
                    state = T("疑似改名", "Likely rename");
                    prior = links[0].Name; moved.Add(prior);
                }
                else state = T("多重匹配", "Ambiguous");
            }
            if (value.Digest != null && duplicate[value.Digest].Count > 1) state += " · " + T("重复", "Duplicate");
            rows.Add(new(state, name, value, prior) { Unchanged = unchanged });
        }
        foreach (var name in old.Keys.Where(n => !now.ContainsKey(n) && !moved.Contains(n)))
            rows.Add(new(Block(name) ? T("排除", "Excluded") : T("缺失", "Missing"), name, null, Blocked: Block(name)));
        return new(current, previous, verify, rows.OrderBy(r => r.Blocked).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList(), skipped);
    }

    internal string[] Missing(string required)
    {
        var names = Rows.Where(r => r.Included && r.CanInclude).Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return required.Split(['\n', '\r', ';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.Replace('/', '\\')).Distinct(StringComparer.OrdinalIgnoreCase).Where(n => !names.Contains(n)).ToArray();
    }

    internal string Describe()
    {
        string Safe(string s) => s.ReplaceLineEndings(" ").Replace("|", "\\|");
        var lines = Rows.Where(r => r.Included && r.CanInclude).Select(r => $"- [{(r.Included && r.CanInclude ? "x" : " ")}] {Safe(r.Status)} · {Safe(r.Name)}" +
            (r.Prior == null ? "" : " ← " + Safe(r.Prior)));
        string scope = T("仅列出勾选的文件", "Checked files only") + " · " + (Verified ? T("已核对内容", "Verified") : T("仅快速预览", "Quick check only"));
        return "# " + T("交付变更", "Delivery changes") + Environment.NewLine + scope + Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, lines);
    }

    internal void Export(string destination, string requirements, CancellationToken token)
    {
        if (!Verified || LocalFiles.Under(CurrentRoot, destination) || PreviousRoot != null && LocalFiles.Under(PreviousRoot, destination))
            throw new InvalidDataException(T("先完整复核，再导出到两个目录之外。", "Verify first and choose a destination outside both folders."));
        var pick = Rows.Where(r => r.Included && r.CanInclude).ToArray();
        if (pick.Length == 0 || Missing(requirements).Length > 0) throw new InvalidDataException(T("未选资料或仍有缺件。", "Select files and resolve missing requirements."));
        LocalFiles.Validate(destination);
        ToolFiles.Create(destination, stream =>
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create, true, Encoding.UTF8);
            foreach (var row in pick)
            {
                token.ThrowIfCancellationRequested();
                string path = Path.Combine(CurrentRoot, row.Name);
                if (!LocalFiles.Under(CurrentRoot, path) || Sensitive(row.Name)) throw new InvalidDataException(row.Name);
                LocalFiles.Validate(path);
                using var read = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var write = zip.CreateEntry(row.Name.Replace('\\', '/'), CompressionLevel.Fastest).Open();
                if (FileStamp.Hash(read, write, token) != row.Current!.Digest) throw new InvalidDataException(
                    T("源文件已变化，请重新核对", "Source changed. Check again") + " · " + row.Name);
            }
            token.ThrowIfCancellationRequested();
        });
    }
}

internal sealed record GrowthLine(string Folder,long Bytes,long? Prior,double Scale)
{
    public long Delta=>Prior.HasValue?Bytes-Prior.Value:0;
    public string Name=>Folder=="."?T("当前目录文件","Files at root"):Folder;
    public string Previous=>Prior.HasValue?Size(Prior.Value):"—";
    public string Current=>Size(Bytes);
    public string Change=>Prior.HasValue?(Delta>0?"+":"")+Size(Delta):"—";
    public double Grow=>Scale<=0?0:Math.Max(0,Delta)*40d/Scale;
    public double Shrink=>Scale<=0?0:Math.Max(0,-Delta)*40d/Scale;
    public override string ToString()=>Name+"   "+Previous+"   "+Current+"   "+Change;
}

internal sealed record DiskSnapshot(string Root, DateTime When, Dictionary<string, long> Sizes, int Skipped, int Files)
{
    public string Caption=>When.ToString("yyyy-MM-dd HH:mm")+"   ·   "+Root;
    public override string ToString()=>Caption;
    internal static List<DiskSnapshot> Retain(List<DiskSnapshot> records,DiskSnapshot next)
    {
        var keep=records.Where(r=>!r.Root.Equals(next.Root,StringComparison.OrdinalIgnoreCase));
        var same=records.Where(r=>r.Root.Equals(next.Root,StringComparison.OrdinalIgnoreCase)&&r.When!=next.When).OrderByDescending(r=>r.When).Take(4);
        return new[]{next}.Concat(same).Concat(keep).ToList();
    }
    internal GrowthLine[] Lines(DiskSnapshot? previous)
    {
        if(previous!=null&&!string.Equals(previous.Root,Root,StringComparison.OrdinalIgnoreCase))previous=null;
        var diffs=Diff(previous).ToArray();
        double scale=diffs.Length==0?0:diffs.Max(t=>Math.Abs((double)t.Change));
        return diffs.Select(d=>new GrowthLine(d.Name,d.Bytes,previous==null?null:d.Bytes-d.Change,scale)).ToArray();
    }
    internal static DiskSnapshot Scan(string folder, CancellationToken token)
    {
        var root = Path.TrimEndingDirectorySeparator(LocalPath(folder));
        var skipped = new List<string>();
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var sizes=map.GetAlternateLookup<ReadOnlySpan<char>>();
        int prefix=root.Length+(Path.EndsInDirectorySeparator(root)?0:1);
        int files = 0;
        foreach (var f in LocalFiles.Walk(root, skipped, token, 500000))
        {
            var relative = f.FullName.AsSpan(prefix);
            int slash = relative.IndexOf(Path.DirectorySeparatorChar);
            ReadOnlySpan<char> key = slash < 0 ? "." : relative[..slash];
            sizes.TryGetValue(key,out long total);
            sizes[key]=checked(total+f.Length);
            files++;
        }
        return new(root, DateTime.Now, map, skipped.Count, files);
    }
    internal IEnumerable<(string Name, long Bytes, long Change)> Diff(DiskSnapshot? before)
    {
        var prior = before == null ? new(StringComparer.OrdinalIgnoreCase) : new Dictionary<string, long>(before.Sizes, StringComparer.OrdinalIgnoreCase);
        return Sizes.Keys.Union(prior.Keys, StringComparer.OrdinalIgnoreCase)
            .Select(key => (key, Sizes.GetValueOrDefault(key), Sizes.GetValueOrDefault(key) - prior.GetValueOrDefault(key)))
            .OrderByDescending(x => before == null ? x.Item2 : x.Item3);
    }
}

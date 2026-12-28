using System.IO;
using System.Text;

namespace TodoApp.Services;

internal static class ToolFiles
{
    // Prefer the nearest distinguishing directory. Paths with a shared leaf
    // such as projectA\Exports and projectB\Exports need one more component.
    internal static string[] SourceNames(IReadOnlyList<string?> files)
    {
        static string Compact(string value, int head, int tail)
        {
            if (value.Length <= head + tail + 1) return value;
            var offsets = System.Globalization.StringInfo.ParseCombiningCharacters(value);
            return offsets.Length <= head + tail + 1 ? value : value[..offsets[head]] + "…" + value[offsets[^tail]..];
        }
        var labels = new string[files.Count];
        Array.Fill(labels, "");
        var groups = Enumerable.Range(0, files.Count).Where(i => files[i] != null)
            .GroupBy(i => Path.GetFileName(files[i]), StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            var rows = group.Select(i => (Index:i, Parts:(Path.GetDirectoryName(files[i]) ?? "")
                .Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))).ToArray();
            foreach (var (index, parts) in rows)
            {
                string parent = parts.Length == 0 ? "" : Compact(parts[^1], 4, 6);
                int depth = 1;
                foreach (var other in rows)
                {
                    if (other.Index == index) continue;
                    int common = 0;
                    while (common < parts.Length && common < other.Parts.Length &&
                        string.Equals(parts[^(common + 1)], other.Parts[^(common + 1)], StringComparison.OrdinalIgnoreCase))
                        common++;
                    depth = Math.Max(depth, Math.Min(parts.Length, common + 1));
                }
                if (depth > 1) parent = Compact(parts[^depth], 4, 5) + (depth == 2 ? "/" : "/…/") + parent;
                labels[index] = (parent.Length == 0 ? "" : parent + "  /  ") + Compact(Path.GetFileName(files[index]!), 6, 10);
            }
        }
        foreach (var duplicate in Enumerable.Range(0, files.Count).Where(i => files[i] != null)
            .GroupBy(i => labels[i],StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            int n = 0;
            foreach (int i in duplicate) labels[i] = $"[{++n}] " + labels[i];
        }
        return labels;
    }

    internal static string NewName(string baseName, string extension) =>
        baseName + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..5] + extension;
    internal static string T(string zh, string en) => Loc.Lang == "en" ? en : zh;
    internal static string LocalPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) ||
            path.AsSpan(2).Contains(':')) throw new InvalidDataException(Loc.Get("Box.Local"));
        return Path.GetFullPath(path);
    }
    internal static void ExpectNew(string path)
    {
        if (File.Exists(path) || Directory.Exists(path) || FsWalk.IsExistingLink(path))
            throw new IOException(T("目标已存在，请选择新名称。", "Choose a new name. The target exists."));
    }
    internal static void Create(string path, Action<Stream> write)
    {
        var dest = LocalPath(path);
        LocalFiles.Validate(dest);
        ExpectNew(dest);
        var dir = Path.GetDirectoryName(dest)!;
        if (!Directory.Exists(dir) || FsWalk.IsExistingLink(dir)) throw new IOException(Loc.Get("Box.Local"));
        var tmp = Path.Combine(dir, ".jeffbox-" + Guid.NewGuid().ToString("N") + ".tmp");
        bool owned = false;
        try
        {
            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = true;
                write(output);
                output.Flush(true);
            }
            LocalFiles.Validate(dest);
            File.Move(tmp, dest, false);
            owned = false;
        }
        finally
        {
            if (owned && File.Exists(tmp) && !FsWalk.IsExistingLink(tmp))
                try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
    internal static void Write(string path, string text, bool bom = false) => Create(path, s =>
    {
        using var w = new StreamWriter(s, new UTF8Encoding(bom, true), 4096, true);
        w.Write(text);
    });
    internal static string Leaf(string leaf)
    {
        var stem = leaf.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(leaf) || leaf.Length > 235 || leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            leaf != leaf.TrimEnd(' ', '.') || stem is "CON" or "PRN" or "NUL" or "AUX" ||
            stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]))
            throw new InvalidDataException(T("文件名无效", "Invalid filename") + " · " + leaf);
        return leaf;
    }
    internal static string Size(long len)
    {
        double bytes = Math.Abs((double)len);
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        int u = 0;
        while (bytes >= 1024 && u < units.Length - 1) { bytes /= 1024; u++; }
        return (len < 0 ? "−" : "") + bytes.ToString("0.##") + " " + units[u];
    }
}

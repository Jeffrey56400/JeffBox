using System.Globalization;
using System.IO;
using System.Text;
using TodoApp.Models;

namespace TodoApp.Services;

internal sealed record InboxInput(InboxRow Row, string Text, string? Version, NoteLink? Link, long CopyBytes = 0,
    long CopyStamp = 0, string? CopyLeaf = null);

internal sealed class InboxBatch
{
    internal const int MaxItems = 64;
    internal const long CopyLimit = 128L * 1024 * 1024;
    readonly string _group = Guid.NewGuid().ToString("N");
    readonly List<InboxInput> _parts = [];
    internal IReadOnlyList<InboxRow> Rows { get; }
    internal InboxOutput Mode { get; }
    internal JournalNote? Target { get; }
    internal IEnumerable<NoteLink> Sources => _parts.Select(p => p.Link).OfType<NoteLink>();
    internal long Bytes { get; }
    internal bool CopyFiles => _parts.Any(p => p.CopyLeaf != null);
    internal string SuggestedTitle => Rows.Count == 1 ? Rows[0].Title :
        Rows.FirstOrDefault(r => r.Kind is InboxKind.Note or InboxKind.Text)?.Title ?? Loc.F("Box.Bundle", Rows.Count);
    internal string? CopiedReference(string key) =>
        _parts.FirstOrDefault(p => p.Row.Key == key)?.CopyLeaf is { } leaf ? _group + "/" + leaf : null;

    internal string Preview()
    {
        var lines = new List<string>();
        foreach (var part in _parts)
        {
            var row = part.Row;
            string text = row.Kind switch
            {
                InboxKind.File => row.Title + " · " + Loc.Get(part.CopyLeaf != null ? "Box.Archived" : "Box.File"),
                InboxKind.Link => new Uri(row.Value).GetComponents(UriComponents.Host | UriComponents.Path, UriFormat.SafeUnescaped),
                _ => part.Text
            };
            lines.Add((Mode != InboxOutput.Task ? "- [ ] " : "") + text);
        }
        return string.Join(Environment.NewLine + Environment.NewLine, lines);
    }

    internal string CopyLabel()
    {
        var size = Bytes switch
        {
            < 1000 => Bytes + " B",
            < 1_000_000 => (Bytes / 1_000m).ToString("0.##") + " KB",
            _ => (Bytes / 1_000_000m).ToString("0.##") + " MB"
        };
        return Loc.F("Box.CopySize", size);
    }

    string CopyRoot => Path.Combine(JournalNote.Folder("attachments"), _group);

    internal InboxBatch(IReadOnlyList<InboxRow> rows, InboxOutput mode, bool copyFiles, DateTime now,
        CancellationToken token = default)
    {
        if (rows.Count is 0 or > MaxItems) throw new InvalidDataException(Loc.F("Box.CountLimit", MaxItems));
        Rows = rows.ToArray();
        Mode = mode;
        long length = 0;
        foreach (var row in Rows)
        {
            token.ThrowIfCancellationRequested();
            var part = Read(row, copyFiles);
            Bytes += part.CopyBytes;
            length += part.Text.Length;
            if (length > 512_000 || Bytes > CopyLimit) throw new InvalidDataException(Loc.Get("Box.Large"));
            _parts.Add(part);
        }
        if (mode != InboxOutput.Task)
        {
            string name = mode == InboxOutput.Daily ? now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".md" :
                now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + _group[..8] + ".md";
            Target = JournalNote.Read(name);
            if (mode == InboxOutput.Note && Target.Version != "missing") throw new MdConflictException();
        }
    }

    static InboxInput Read(InboxRow row, bool copy)
    {
        if (row.Kind == InboxKind.Note)
        {
            if (!string.Equals(Path.GetDirectoryName(row.Value), QuickCapture.Root, StringComparison.OrdinalIgnoreCase) ||
                "note:" + Path.GetFileName(row.Value) != row.Key || !row.Value.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ||
                FsWalk.IsLink(QuickCapture.Root) || FsWalk.IsLink(row.Value))
                throw new InvalidDataException(Loc.Get("Box.Stale"));
            var file = new FileInfo(row.Value);
            if (file.Length > JournalNote.MaxBytes) throw new InvalidDataException(Loc.Get("Box.Large"));
            if (row.Size != file.Length || row.WriteTicks != file.LastWriteTimeUtc.Ticks)
                throw new InvalidDataException(Loc.Get("Box.Stale"));
            string stamp = MdFileIo.DiskDigest(row.Value);
            var body = MdFileIo.ReadSmart(row.Value).Text.Trim();
            if (stamp != MdFileIo.DiskDigest(row.Value)) throw new InvalidDataException(Loc.Get("Box.Stale"));
            return new(row, body, stamp, NoteLink.Create(row.Value, 0, body));
        }
        if (row.Kind == InboxKind.Link && !InboxClip.IsWeb(row.Value)) throw new InvalidDataException(Loc.Get("Box.Local"));
        if (row.Kind == InboxKind.File)
        {
            if (!string.Equals(InboxClip.Reference(row.Value).Content, row.Value, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Loc.Get("Box.Local"));
            if (copy)
            {
                var file = new FileInfo(row.Value);
                if (!file.Exists || FsWalk.IsLink(row.Value) || DataBackup.ShouldExcludeFromExport(file.Name))
                    throw new InvalidDataException(Loc.Get("Box.Missing"));
                var leaf = Guid.NewGuid().ToString("N")[..10] + "-" + file.Name;
                if (leaf.Length > 230) throw new InvalidDataException(Loc.Get("Box.Large"));
                return new(row, "", null, null, file.Length, file.LastWriteTimeUtc.Ticks, leaf);
            }
        }
        return new(row, row.Kind == InboxKind.Text ? row.Value : "", null, null);
    }

    internal void Verify()
    {
        foreach (var p in _parts)
        {
            if (p.Version != null && (FsWalk.IsLink(QuickCapture.Root) || FsWalk.IsLink(p.Row.Value) ||
                MdFileIo.DiskDigest(p.Row.Value) != p.Version)) throw new InvalidDataException(Loc.Get("Box.Stale"));
            if (p.CopyLeaf != null) CheckFile(p);
        }
        Target?.Verify(Target.Version);
    }

    static void CheckFile(InboxInput p)
    {
        var src = new FileInfo(p.Row.Value);
        if (!src.Exists || FsWalk.IsLink(src.FullName) || src.Length != p.CopyBytes || src.LastWriteTimeUtc.Ticks != p.CopyStamp)
            throw new InvalidDataException(Loc.Get("Box.Stale"));
    }

    static string Label(string text) => text.Replace("\\", "\\\\").Replace("[", "\\[").Replace("]", "\\]").ReplaceLineEndings(" ");
    static string Reference(string label, string destination) =>
        "[" + Label(label) + "](" + new Uri(destination, UriKind.Absolute).AbsoluteUri.Replace("(", "%28").Replace(")", "%29") + ")";

    internal string Body()
    {
        var body = new StringBuilder();
        foreach (var item in _parts)
        {
            var row = item.Row;
            string prefix = Mode == InboxOutput.Task ? "- " : "- [ ] ";
            body.Append(prefix);
            if (row.Kind is InboxKind.File or InboxKind.Link)
            {
                var dest = item.CopyLeaf != null ? Path.Combine(CopyRoot, item.CopyLeaf) : row.Value;
                if (Target != null && CopiedReference(row.Key) is { } relative)
                    body.AppendLine("[" + Label(row.Title) + "](attachments/" +
                        string.Join("/", relative.Split('/').Select(Uri.EscapeDataString)) + ")");
                else if (Mode == InboxOutput.Task && row.Kind == InboxKind.File)
                    body.Append(row.Title).Append(" · ").AppendLine(dest);
                else body.AppendLine(Reference(row.Title, dest));
            }
            else if (row.Kind == InboxKind.Note)
            {
                body.AppendLine(Mode == InboxOutput.Task ? row.Title : Reference(row.Title, row.Value));
                if (item.Text.Length != 0) body.Append("  > ").AppendLine(item.Text.ReplaceLineEndings("\n  > "));
            }
            else body.AppendLine(item.Text.ReplaceLineEndings("\n  "));
        }
        return body.ToString().TrimEnd();
    }

    internal string Markdown(string title)
    {
        var heading = (Mode == InboxOutput.Daily ? "## " : "# ") + title.Trim().ReplaceLineEndings(" ");
        return heading + Environment.NewLine + Environment.NewLine + Body();
    }

    internal void CopyAttachments(CancellationToken token)
    {
        if (!CopyFiles) return;
        var root = CopyRoot;
        if (Directory.Exists(root) || FsWalk.IsExistingLink(root)) throw new IOException("Attachment destination exists.");
        Directory.CreateDirectory(root);
        try
        {
            foreach (var item in _parts.Where(p => p.CopyLeaf != null))
            {
                token.ThrowIfCancellationRequested();
                CheckFile(item);
                var dest = Path.Combine(root, item.CopyLeaf!);
                using var input = new FileStream(item.Row.Value, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (input.Length != item.CopyBytes) throw new InvalidDataException(Loc.Get("Box.Stale"));
                using var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                input.CopyTo(output);
                output.Flush(true);
                if (output.Length != item.CopyBytes) throw new IOException("Incomplete file copy.");
            }
        }
        catch
        {
            RetireCopies();
            throw;
        }
    }

    internal void RetireCopies()
    {
        if (!CopyFiles) return;
        var source = CopyRoot;
        if (!Directory.Exists(source) || FsWalk.IsExistingLink(source)) return;
        var owned = _parts.Select(p => p.CopyLeaf).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (Directory.EnumerateFileSystemEntries(source).Any(path => !owned.Contains(Path.GetFileName(path)) ||
            FsWalk.IsLink(path) || Directory.Exists(path))) return;
        var undo = JournalNote.Folder("undo");
        Directory.CreateDirectory(undo);
        Directory.Move(source, Path.Combine(undo, _group));
    }
}

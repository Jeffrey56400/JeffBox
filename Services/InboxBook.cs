using System.Globalization;
using System.IO;

namespace TodoApp.Services;

internal enum InboxKind { Note, Text, File, Link }
internal enum InboxOutput { Task, Note, Daily }
internal sealed record InboxClip(Guid Id, InboxKind Kind, string Content, DateTime Created)
{
    internal static InboxClip Paste(string raw)
    {
        var content = raw.Trim();
        if (content.Length is 0 or > QuickCapture.MaxLength) throw new InvalidDataException(Loc.Get("Box.TextLimit"));
        return new(Guid.NewGuid(), IsWeb(content) ? InboxKind.Link : InboxKind.Text, content, DateTime.Now);
    }

    internal static bool IsWeb(string text) =>
        !text.Any(char.IsWhiteSpace) && Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
        uri.Scheme is "https" or "http" && uri.Host.Length > 0 && uri.UserInfo.Length == 0;

    internal static InboxClip Reference(string file)
    {
        if (!Path.IsPathFullyQualified(file) || file.StartsWith(@"\\", StringComparison.Ordinal) ||
            file.StartsWith("//", StringComparison.Ordinal) || file.AsSpan(2).Contains(':') ||
            !Path.IsPathFullyQualified(Path.GetFullPath(file)) || Directory.Exists(file))
            throw new InvalidDataException(Loc.Get("Box.Local"));
        return new(Guid.NewGuid(), InboxKind.File, Path.GetFullPath(file), DateTime.Now);
    }
}

internal sealed record InboxReceipt(Guid? TaskId = null, string? NoteFile = null, string? Attachment = null)
{
    internal string? CopyPath()
    {
        if (Attachment == null) return null;
        var bits = Attachment.Split('/');
        if (bits.Length != 2 || !Guid.TryParseExact(bits[0], "N", out _) || bits[1] is "" or "." or ".." ||
            bits[1].IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new InvalidDataException(Loc.Get("Box.Missing"));
        var dir = Path.Combine(JournalNote.Folder("attachments"), bits[0]);
        var file = Path.Combine(dir, bits[1]);
        if (FsWalk.IsLink(dir) || FsWalk.IsLink(file) || !System.IO.File.Exists(file))
            throw new InvalidDataException(Loc.Get("Box.Missing"));
        return file;
    }
}
internal sealed record InboxBook
{
    public List<InboxClip> Clips { get; init; } = [];
    public Dictionary<string, InboxReceipt> Filed { get; init; } = [];
    public List<string> Pinned { get; init; } = [];
}

internal sealed record InboxRow(string Key, InboxKind Kind, string Value, string Title, DateTime Created,
    bool Pinned, InboxReceipt? Receipt, long Size = 0, long WriteTicks = 0)
{
    public override string ToString() => Title;
    public string Name => (Pinned ? "★  " : "") + Title;
    public string Caption => Loc.Get("Box." + Kind) + " · " + Created.ToString("MM/dd HH:mm", CultureInfo.InvariantCulture);
    public string Icon => Kind switch
    {
        InboxKind.File => "\uE8A5",
        InboxKind.Link => "\uE71B",
        InboxKind.Note => "\uE70B",
        _ => "\uE8E9"
    };
    public string Hint => Kind == InboxKind.Note ? Title : Value.Length <= 240 ? Value : Value[..240] + "…";
    internal bool Matches(int filter, string[] terms)
    {
        if (filter == 1 && !Pinned || filter >= 2 && (int)Kind != filter - 2) return false;
        foreach (string term in terms)
        {
            if (Title.Contains(term, StringComparison.OrdinalIgnoreCase)) continue;
            // Search only the material already present in the inbox index.
            if (Kind != InboxKind.Note && Value.Contains(term, StringComparison.OrdinalIgnoreCase)) continue;
            return false;
        }
        return true;
    }

    internal static string CaptureTitle(string file)
    {
        var leaf = Path.GetFileNameWithoutExtension(file);
        if (leaf.Length >= 27 && leaf[19] == ' ' && leaf[^7] == '-' &&
            DateTime.TryParseExact(leaf[..19], "yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _))
        {
            var clean = leaf[20..^7].Trim();
            return clean.Length > 0 ? clean : Loc.Get("Quick.Untitled");
        }
        return leaf;
    }
}

internal sealed class InboxSession
{
    readonly LocalRecord<InboxBook> _record = new("inbox", JournalContext.Default.InboxBook);
    InboxBook Book => _record.Value;
    internal IReadOnlyList<InboxClip> ValueClips => Book.Clips;
    Func<bool>? _undo;
    internal bool CanUndo => _undo != null;
    internal bool Truncated { get; private set; }

    internal InboxSession()
    {
        if (Book.Clips == null || Book.Filed == null || Book.Pinned == null ||
            Book.Clips.Count > 2000 || Book.Clips.Any(c => c == null || c.Id == Guid.Empty ||
            string.IsNullOrWhiteSpace(c.Content) || c.Content.Length > QuickCapture.MaxLength ||
            c.Kind is not (InboxKind.File or InboxKind.Text or InboxKind.Link) ||
            c.Kind == InboxKind.Link && !InboxClip.IsWeb(c.Content)) ||
            Book.Clips.DistinctBy(c => c.Id).Count() != Book.Clips.Count ||
            Book.Filed.Any(x => x.Value == null))
            throw new InvalidDataException("Invalid inbox.");
    }

    internal List<InboxRow> Rows(CancellationToken token = default)
    {
        var result = new List<InboxRow>();
        var book = Book;
        var pins = book.Pinned.ToHashSet(StringComparer.Ordinal);
        foreach (var clip in book.Clips)
        {
            var key = clip.Id.ToString("N");
            var title = clip.Kind switch
            {
                InboxKind.File => Path.GetFileName(clip.Content),
                InboxKind.Link => new Uri(clip.Content).Host,
                _ => MdFolderIndex.PreviewText(clip.Content)
            };
            result.Add(new(key, clip.Kind, clip.Content, title.Length == 0 ? Loc.Get("Quick.Untitled") : title,
                clip.Created, pins.Contains(key), book.Filed.GetValueOrDefault(key)));
        }

        Truncated = false;
        var root = QuickCapture.Root;
        if (FsWalk.IsExistingLink(root)) throw new IOException("Unsafe quick note folder.");
        if (Directory.Exists(root))
        {
            var files = new DirectoryInfo(root).EnumerateFiles("*.md").Where(f => !FsWalk.IsLink(f.FullName))
                .OrderByDescending(file => file.LastWriteTimeUtc).Take(MdFolderIndex.DefaultMaxFiles + 1).ToArray();
            Truncated = files.Length > MdFolderIndex.DefaultMaxFiles;
            foreach (var file in files.Take(MdFolderIndex.DefaultMaxFiles))
            {
                token.ThrowIfCancellationRequested();
                var key = "note:" + file.Name;
                result.Add(new(key, InboxKind.Note, file.FullName, InboxRow.CaptureTitle(file.Name),
                    file.LastWriteTime, pins.Contains(key), book.Filed.GetValueOrDefault(key), file.Length, file.LastWriteTimeUtc.Ticks));
            }
        }
        return result.OrderByDescending(item => item.Pinned).ThenByDescending(item => item.Created).ToList();
    }

    void Save(InboxBook next, Func<bool>? reverseOutput = null)
    {
        var old = Book;
        _record.Save(next);
        _undo = () =>
        {
            _record.Verify();
            _record.Save(old);
            if (reverseOutput == null) return true;
            try
            {
                if (reverseOutput()) return true;
            }
            catch
            {
                _record.Save(next);
                throw;
            }
            _record.Save(next);
            return false;
        };
    }

    internal bool Undo()
    {
        if (_undo?.Invoke() != true) return false;
        _undo = null;
        return true;
    }

    internal int Add(IEnumerable<InboxClip> incoming)
    {
        var clips = new List<InboxClip>(Book.Clips);
        foreach (var candidate in incoming)
        {
            if (clips.Any(c => c.Kind == candidate.Kind && string.Equals(c.Content, candidate.Content,
                c.Kind == InboxKind.File ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))) continue;
            if (clips.Count >= 2000) throw new InvalidDataException(Loc.Get("Box.Capacity"));
            clips.Add(candidate);
        }
        int count = clips.Count - Book.Clips.Count;
        if (count != 0) Save(Book with { Clips = clips });
        return count;
    }

    internal void SetPinned(InboxRow item)
    {
        var pins = Book.Pinned.Where(x => x != item.Key).ToList();
        if (!item.Pinned) pins.Add(item.Key);
        Save(Book with { Pinned = pins });
    }

    internal void Remove(InboxRow item)
    {
        if (item.Kind == InboxKind.Note) throw new InvalidOperationException();
        var filed = new Dictionary<string, InboxReceipt>(Book.Filed);
        filed.Remove(item.Key);
        Save(Book with
        {
            Clips = Book.Clips.Where(x => x.Id.ToString("N") != item.Key).ToList(),
            Pinned = Book.Pinned.Where(x => x != item.Key).ToList(),
            Filed = filed
        });
    }

    internal void Rebind(InboxRow item, string file)
    {
        if (item.Kind != InboxKind.File || item.Receipt != null) throw new InvalidOperationException();
        string path = InboxClip.Reference(file).Content;
        if (Book.Clips.Any(c => c.Kind == InboxKind.File && c.Content.Equals(path, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException(Loc.Get("Box.Duplicate"));
        Save(Book with { Clips = Book.Clips.Select(c => c.Id.ToString("N") == item.Key ? c with { Content = path } : c).ToList() });
    }

    internal void VerifyPending(IReadOnlyList<InboxRow> rows)
    {
        _record.Verify();
        foreach (var row in rows.Where(r => r.Kind == InboxKind.Note))
        {
            var file = new FileInfo(row.Value);
            if ("note:" + file.Name != row.Key || !string.Equals(file.DirectoryName, QuickCapture.Root, StringComparison.OrdinalIgnoreCase) ||
                FsWalk.IsLink(QuickCapture.Root) || !file.Exists || FsWalk.IsLink(row.Value) ||
                file.Length != row.Size || file.LastWriteTimeUtc.Ticks != row.WriteTicks)
                throw new InvalidDataException(Loc.Get("Box.Stale"));
        }
        if (rows.Count == 0 || rows.DistinctBy(r => r.Key).Count() != rows.Count ||
            rows.Any(r => r.Receipt != null || Book.Filed.ContainsKey(r.Key) ||
                r.Kind != InboxKind.Note && !Book.Clips.Any(c => c.Id.ToString("N") == r.Key && c.Content == r.Value && c.Kind == r.Kind)))
            throw new InvalidDataException(Loc.Get("Box.Stale"));
    }

    internal void File(IReadOnlyList<InboxRow> rows, InboxReceipt? receipt, Func<bool>? reverseOutput = null,
        InboxBatch? batch = null)
    {
        if (receipt != null) VerifyPending(rows);
        var filed = new Dictionary<string, InboxReceipt>(Book.Filed);
        foreach (var r in rows)
        {
            if (receipt == null) filed.Remove(r.Key);
            else filed[r.Key] = batch?.CopiedReference(r.Key) is string copy
                ? receipt with { Attachment = copy } : receipt;
        }
        Save(Book with { Filed = filed }, reverseOutput);
    }
}

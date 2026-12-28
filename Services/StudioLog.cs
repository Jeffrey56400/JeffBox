using System.IO;
using static TodoApp.Services.ToolFiles;

namespace TodoApp.Services;

internal sealed record FileAction(string Source, string Output, string Digest, long Created);
internal sealed record StudioResult(Guid Id, DateTime At, string Tool, string Name, string[] Files,
    FileAction[]? Changes = null, bool Moved = false, bool Reversed = false, bool Failed = false)
{
    internal bool CanUndo => !Reversed && !Failed && Changes is { Length: > 0 and <= 2000 } && Tool == "Organize";
    public override string ToString() => At.ToString("MM-dd HH:mm") + "   " + (ToolCatalog.Find(Tool)?.Name ?? Tool) + "   ·   " + Name +
        (Failed ? T(" · 未完成", " · Incomplete") : Reversed ? T(" · 已撤销", " · Reverted") : CanUndo ? T(" · 可撤销", " · Undo available") : "");

    internal string RecoveryPath(FileAction change) => Moved ? change.Source :
        Path.Combine(Path.GetDirectoryName(change.Output)!, "JeffBox-Undo-" + Id.ToString("N"), Path.GetFileName(change.Output));
    internal string Describe() => CanUndo ? string.Join(Environment.NewLine, Changes!.Select(p => p.Output +
        (Moved ? "  →  " + p.Source : T("  →  移至撤销目录", "  →  Move to undo folder")))) :
        string.Join(Environment.NewLine, Files);

    public void Undo(CancellationToken token)
    {
        if (!CanUndo) throw new InvalidDataException(Loc.Get("Box.UnsafeUndo"));
        var moves = new List<(string From, string To, string Digest, long Created)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Changes!)
        {
            token.ThrowIfCancellationRequested();
            string from = LocalPath(f.Output), source = LocalPath(f.Source);
            LocalFiles.Validate(from); LocalFiles.Validate(source);
            if (Moved && !LocalFiles.Under(Path.GetDirectoryName(source)!, from))
                throw new IOException(Loc.Get("Box.UnsafeUndo"));
            string to = LocalPath(RecoveryPath(f));
            LocalFiles.Validate(to); ExpectNew(to);
            if (!seen.Add(from) || !seen.Add(to) || !File.Exists(from) || File.GetCreationTimeUtc(from).Ticks != f.Created ||
                !Moved && (!File.Exists(source) || Digest(source, token) != f.Digest) || Digest(from, token) != f.Digest)
                throw new IOException(Loc.Get("Box.UnsafeUndo") + " · " + from);
            moves.Add((from, to, f.Digest, f.Created));
        }
        int done = 0;
        try
        {
            foreach (var move in moves)
            {
                token.ThrowIfCancellationRequested();
                LocalFiles.Validate(move.From); LocalFiles.Validate(move.To);
                if (!Moved) Directory.CreateDirectory(Path.GetDirectoryName(move.To)!);
                LocalFiles.Validate(move.To);
                if (File.GetCreationTimeUtc(move.From).Ticks != move.Created || Digest(move.From, token) != move.Digest)
                    throw new IOException(Loc.Get("Box.UnsafeUndo"));
                File.Move(move.From, move.To, false); done++;
            }
        }
        catch
        {
            bool complete = true;
            for (int i = done - 1; i >= 0; i--)
            {
                var m = moves[i];
                try
                {
                    LocalFiles.Validate(m.From); LocalFiles.Validate(m.To);
                    if (Digest(m.To, default) != m.Digest) { complete = false; continue; }
                    File.Move(m.To, m.From, false);
                }
                catch (IOException) { complete = false; }
                catch (UnauthorizedAccessException) { complete = false; }
            }
            if (!complete) throw new IOException(T("未完全回退，请按预览核查文件。", "Incomplete rollback. Check the files in the preview."));
            throw;
        }
    }
    static string Digest(string file, CancellationToken token)
    {
        using var read = File.OpenRead(file);
        return FileStamp.Hash(read, null, token);
    }
}

internal sealed class StudioLog
{
    LocalRecord<List<StudioResult>>? _record;
    LocalRecord<List<StudioResult>> Record => _record ??= new("operations", JournalContext.Default.ListStudioResult);
    internal List<StudioResult> Recent { get; } = [];
    internal bool Persistent { get; private set; }
    internal bool WriteError { get; private set; }
    internal bool ReadError { get; private set; }
    static bool Valid(StudioResult? entry) =>
        entry is { Id: var id, Tool: { Length: > 0 }, Name: not null, Files: { Length: > 0 and <= 2000 } files } &&
        id != Guid.Empty && files.All(f => !string.IsNullOrWhiteSpace(f)) &&
        (entry.Changes == null || (entry.Changes.Length == files.Length &&
        entry.Changes.Select((f, i) => f is { Source: { Length: > 0 }, Output: { Length: > 0 }, Digest: { Length: 64 } } &&
            f.Output == files[i]).All(valid => valid)));

    internal void Load()
    {
        if (Persistent) return;
        try
        {
            var restored = Record.Value;
            if (restored.Count > 40 || restored.Any(r => !Valid(r)) || restored.Select(r => r.Id).Distinct().Count() != restored.Count)
                throw new InvalidDataException("Invalid operation history.");
            Recent.AddRange(restored.Where(r => !Recent.Any(x => x.Id == r.Id)).Take(40 - Recent.Count));
            ReadError = false;
            Persistent = true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        {
            ReadError = true;
            AppLog.Warn("Operations", "Unreadable history. Retaining new actions in memory only.", ex);
        }
    }
    internal void Add(StudioResult entry)
    {
        Recent.Insert(0, entry);
        if (Recent.Count > 40) Recent.RemoveRange(40, Recent.Count - 40);
        Flush();
    }
    internal void MarkReversed(Guid id)
    {
        var index = Recent.FindIndex(a => a.Id == id);
        if (index >= 0 && Recent[index] is { CanUndo: true } row)
            Recent[index] = row with
            {
                Reversed = true,
                Files = row.Changes!.Select(row.RecoveryPath).ToArray(),
                Changes = null
            };
        Flush();
    }
    internal void Clear()
    {
        if (!ReadError && (_record != null || Persistent)) Record.Save([]);
        Recent.Clear(); WriteError = false;
    }
    internal void Forget(Guid id)
    {
        int index=Recent.FindIndex(r=>r.Id==id);
        if(index<0)throw new InvalidDataException(Loc.Get("Box.Stale"));
        if(Persistent)Record.Save(Recent.Where(r=>r.Id!=id).ToList());
        Recent.RemoveAt(index);
        WriteError=false;
    }
    internal void SetPersistence(bool value)
    {
        if (ReadError) throw new InvalidDataException(Loc.Get("Box.Stale"));
        if (value) Record.Save(Recent.ToList());
        else if (Persistent) Record.Save([]);
        Persistent = value; WriteError = false;
    }
    void Flush()
    {
        if (!Persistent) return;
        try { Record.Save(Recent.ToList()); WriteError = false; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { WriteError = true; AppLog.Warn("Operations", "Could not save operation metadata.", ex); }
    }
}

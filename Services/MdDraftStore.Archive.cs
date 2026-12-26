using System.IO;
using System.Text.Json;

namespace TodoApp.Services;

internal sealed record SavedDraft(Guid Id, MdDraftData Data);

public static partial class MdDraftStore
{
    static string HistoryRoot => Path.Combine(AppPaths.DataDir, "saved-drafts");
    static string HistoryDir(Guid id) => Path.Combine(HistoryRoot, id.ToString("N"));

    internal static SavedDraft? ArchivePending()
    {
        if (!File.Exists(DraftFilePath)) return null;
        if (FsWalk.IsExistingLink(HistoryRoot) || FsWalk.IsExistingLink(DraftDir))
            throw new IOException("Linked draft storage.");
        var data = ReadData(DraftFilePath);
        var id = Guid.NewGuid();
        Directory.CreateDirectory(HistoryRoot);
        // A same-volume move keeps the JSON and every image together even on failure.
        Directory.Move(DraftDir, HistoryDir(id));
        DataChanges.Record(AppPaths.DataDir);
        return new(id, data);
    }

    static MdDraftData ReadData(string path)
    {
        if (FsWalk.IsExistingLink(path)) throw new IOException("Linked draft file.");
        return JsonSerializer.Deserialize(File.ReadAllText(path), MdDraftJsonContext.Default.MdDraftData)
            ?? throw new InvalidDataException("Invalid draft.");
    }

    internal static List<SavedDraft> History()
    {
        var list = new List<SavedDraft>();
        if (!Directory.Exists(HistoryRoot) || FsWalk.IsExistingLink(HistoryRoot)) return list;
        foreach (var dir in Directory.EnumerateDirectories(HistoryRoot))
        {
            if (FsWalk.IsLink(dir) || !Guid.TryParseExact(Path.GetFileName(dir), "N", out var id)) continue;
            var file = Path.Combine(dir, "draft.json");
            if (!File.Exists(file)) continue;
            var data = ReadData(file);
            if (data.SavedAtUtcTicks is > 0 && data.SavedAtUtcTicks <= DateTime.MaxValue.Ticks &&
                DateTime.UtcNow - new DateTime(data.SavedAtUtcTicks, DateTimeKind.Utc) >= MaxDraftAge)
                continue;
            list.Add(new(id, data));
        }
        return list.OrderByDescending(d => d.Data.SavedAtUtcTicks).ToList();
    }

    internal static MdDraftData Activate(Guid id)
    {
        var dir = HistoryDir(id);
        if (FsWalk.IsExistingLink(HistoryRoot) || FsWalk.IsExistingLink(dir) || FsWalk.IsExistingLink(DraftDir))
            throw new IOException("Linked draft storage.");
        var data = ReadData(Path.Combine(dir, "draft.json"));
        if (Directory.Exists(DraftDir))
        {
            Directory.CreateDirectory(HistoryRoot);
            Directory.Move(DraftDir, HistoryDir(Guid.NewGuid()));
        }
        Directory.Move(dir, DraftDir);
        DataChanges.Record(AppPaths.DataDir);
        return data;
    }

    internal static IEnumerable<MdDraftData> RecoverySources()
    {
        if (File.Exists(DraftFilePath)) yield return ReadData(DraftFilePath);
        foreach (var entry in History()) yield return entry.Data;
    }
}

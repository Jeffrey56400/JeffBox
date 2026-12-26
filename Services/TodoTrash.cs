using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using TodoApp.Models;

namespace TodoApp.Services;

internal sealed record TrashEntry(Guid Key, TodoItem Task, Guid? ParentId, int Index,
    DateTime DeletedUtc, DateTime ExpiresUtc, Guid? SourceId);

[JsonSourceGenerationOptions(MaxDepth = 256, WriteIndented = true)]
[JsonSerializable(typeof(TrashEntry))]
internal partial class TrashJsonContext : JsonSerializerContext { }

/// <summary>
/// Stage a private copy before dropping a task from the active index. If the
/// process stops between those steps, the live task takes precedence.
/// </summary>
internal static class TodoTrash
{
    static string Root => Path.Combine(AppPaths.DataDir, "trash");
    static string Folder(Guid key) => Path.Combine(Root, key.ToString("N"));
    static string Live(Guid id) => Path.Combine(AppPaths.DataDir, "attachments", id.ToString("N"));

    internal static IEnumerable<TodoItem> Walk(TodoItem node)
    {
        yield return node;
        foreach (var child in node.Children ?? [])
            if (child != null)
                foreach (var item in Walk(child)) yield return item;
    }

    static void EnsureLocal(string dir)
    {
        if (FsWalk.IsExistingLink(dir)) throw new IOException("Linked trash or attachment directory.");
    }

    static void CopyImages(string from, string to)
    {
        EnsureLocal(from);
        EnsureLocal(to);
        if (!Directory.Exists(from)) return;
        foreach (var file in Directory.EnumerateFiles(from))
        {
            if (FsWalk.IsLink(file)) throw new IOException("Cannot stage linked images.");
            Directory.CreateDirectory(to);
            var dest = Path.Combine(to, Path.GetFileName(file));
            EnsureLocal(dest);
            if (File.Exists(dest))
            {
                using var a = File.OpenRead(file);
                using var b = File.OpenRead(dest);
                if (a.Length != b.Length || !System.Security.Cryptography.SHA256.HashData(a)
                    .AsSpan().SequenceEqual(System.Security.Cryptography.SHA256.HashData(b)))
                    throw new IOException("An attachment with different content already exists.");
                continue;
            }
            File.Copy(file, dest, false);
        }
    }

    internal static TrashEntry Stage(TodoItem task, Guid? parent, int index, Guid? source,
        DateTime nowUtc, int retentionDays)
    {
        var entry = new TrashEntry(Guid.NewGuid(), task, parent, index, nowUtc,
            nowUtc.AddDays(Math.Clamp(retentionDays, 1, 90)), source);
        var dir = Folder(entry.Key);
        EnsureLocal(Root);
        EnsureLocal(Path.Combine(AppPaths.DataDir, "attachments"));
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var node in Walk(task))
                CopyImages(Live(node.Id), Path.Combine(dir, node.Id.ToString("N")));
            AtomicFile.WriteAllText(Path.Combine(dir, "item.json"),
                JsonSerializer.Serialize(entry, TrashJsonContext.Default.TrashEntry));
            return entry;
        }
        catch
        {
            Remove(entry.Key);
            throw;
        }
    }

    internal static List<TrashEntry> Read(DateTime nowUtc)
    {
        var list = new List<TrashEntry>();
        if (!Directory.Exists(Root) || FsWalk.IsExistingLink(Root)) return list;
        foreach (var dir in Directory.GetDirectories(Root))
        {
            if (!Guid.TryParseExact(Path.GetFileName(dir), "N", out var key) || FsWalk.IsLink(dir)) continue;
            try
            {
                var file = Path.Combine(dir, "item.json");
                if (FsWalk.IsLink(file)) continue;
                var entry = JsonSerializer.Deserialize(File.ReadAllText(file), TrashJsonContext.Default.TrashEntry);
                if (entry?.Task == null || entry.Key != key || entry.Task.Id == Guid.Empty) continue;
                if (entry.ExpiresUtc <= nowUtc)
                {
                    if (!TodoStorage.LastLoadFailed && TodoStorage.CanCleanAttachments) Remove(key);
                    continue;
                }
                TodoStorage.NormalizeAndMigrate(entry.Task);
                list.Add(entry);
            }
            catch (Exception ex) { AppLog.Warn("Trash.Read", dir, ex); }
        }
        return list.OrderByDescending(e => e.DeletedUtc).ToList();
    }

    internal static void CopyToLive(TrashEntry entry)
    {
        EnsureLocal(Root);
        EnsureLocal(Folder(entry.Key));
        EnsureLocal(Path.Combine(AppPaths.DataDir, "attachments"));
        foreach (var item in Walk(entry.Task))
            CopyImages(Path.Combine(Folder(entry.Key), item.Id.ToString("N")), Live(item.Id));
    }

    internal static void Remove(Guid key)
    {
        try
        {
            var dir = Folder(key);
            if (!FsWalk.IsExistingLink(Root) && Directory.Exists(dir) && !FsWalk.IsLink(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex) { AppLog.Warn("Trash.Remove", key.ToString(), ex); }
    }
}

using System.Buffers;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TodoApp.Services;

internal sealed record BackupManifest(int Schema, string Product, string Owner, string Kind,
    DateTime CreatedUtc, long Revision, Dictionary<string, string> Files);

[JsonSerializable(typeof(BackupManifest))]
internal partial class BackupJsonContext : JsonSerializerContext { }

internal sealed record BackupPreview(string Path, DateTime Created, string[] Tasks, int TaskCount,
    string[] Attachments, int LauncherCount, bool Settings, bool Draft, bool Verified, int TrashCount,
    string[] QuickNotes, bool CaptureDraft);

public static partial class DataBackup
{
    const string ManifestName = ".jeffbox-backup.json";
    const long MaxManifestBytes = 16 * 1024 * 1024;
    static readonly object ArchiveLock = new();
    static string OwnerId => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        Path.GetFullPath(AppPaths.DataDir).TrimEnd('\\', '/').ToUpperInvariant())))[..24];

    static bool IsManifest(string path) => path.Equals(ManifestName, StringComparison.OrdinalIgnoreCase);

    static string CopyAndHash(Stream source, Stream? output, long length)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            int n;
            while ((n = source.Read(buffer, 0, buffer.Length)) != 0)
            {
                if ((length -= n) < 0) throw new InvalidDataException("File exceeded declared size.");
                hash.AppendData(buffer, 0, n);
                output?.Write(buffer, 0, n);
            }
            if (length != 0) throw new InvalidDataException("Incomplete file.");
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    static void WriteArchive(string dir, string file, string kind, long revision)
    {
        if (FsWalk.IsExistingLink(dir)) throw new IOException("Cannot archive a linked data directory.");
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        long remaining = MaxTotalBytes;
        if (Directory.Exists(dir))
        {
            foreach (var path in FsWalk.EnumerateFiles(dir))
            {
                if (ShouldExcludeFromExport(path, dir) &&
                    !(kind == "raw" && Path.GetFileName(path).Contains(".corrupt-", StringComparison.OrdinalIgnoreCase)
                      && !Path.GetRelativePath(dir, path).StartsWith(BackupsSubdirName + Path.DirectorySeparatorChar,
                          StringComparison.OrdinalIgnoreCase))) continue;
                var rel = Path.GetRelativePath(dir, path).Replace('\\', '/');
                if (IsManifest(rel)) continue;
                using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                var size = input.Length;
                if (size > MaxEntryBytes || (remaining -= size) < 0)
                    throw new InvalidDataException("Data exceeds restore limits.");
                using var output = zip.CreateEntry(rel, CompressionLevel.Optimal).Open();
                hashes.Add(rel, CopyAndHash(input, output, size));
            }
        }
        var manifest = new BackupManifest(1, "JeffBox", OwnerId, kind, DateTime.UtcNow, revision, hashes);
        using var entry = zip.CreateEntry(ManifestName).Open();
        JsonSerializer.Serialize(entry, manifest, BackupJsonContext.Default.BackupManifest);
    }

    static BackupManifest? ReadManifest(ZipArchive zip)
    {
        var entry = zip.Entries.FirstOrDefault(e => IsManifest(e.FullName));
        if (entry == null) return null;
        if (entry.Length > MaxManifestBytes) throw new InvalidDataException("Oversize backup manifest.");
        var m = JsonSerializer.Deserialize(ReadEntryText(entry), BackupJsonContext.Default.BackupManifest);
        if (m is not { Schema: 1, Product: "JeffBox", Files: not null })
            throw new InvalidDataException("Unsupported backup manifest.");
        return m;
    }

    static bool IsOwned(FileInfo file, string kind)
    {
        try
        {
            if (FsWalk.IsLink(file.FullName)) return false;
            using var zip = ZipFile.OpenRead(file.FullName);
            return ReadManifest(zip) is { } m && m.Kind == kind && m.Owner == OwnerId;
        }
        catch { return false; }
    }

    static bool VerifyManifest(ZipArchive zip, BackupManifest m)
    {
        int count = 0;
        foreach (var entry in zip.Entries)
        {
            if (IsManifest(entry.FullName) || entry.Name.Length == 0) continue;
            if (!m.Files.TryGetValue(entry.FullName, out var expected)) return false;
            using var stream = entry.Open();
            if (CopyAndHash(stream, null, entry.Length) != expected) return false;
            count++;
        }
        return m.Files.Count == count;
    }

    internal static BackupPreview Preview(string path)
    {
        using var guard = File.OpenRead(path);
        var check = ValidateBackup(path);
        if (!check.IsValid) throw new InvalidDataException(check.ErrorMessage);
        using var zip = new ZipArchive(guard, ZipArchiveMode.Read);
        var m = ReadManifest(zip);
        var entries = zip.Entries.Where(e => e.Name.Length != 0).ToDictionary(
            e => NormalizeArchivePath(e.FullName), StringComparer.OrdinalIgnoreCase);
        var titles = new List<string>();
        int tasks = 0, launchers = 0;
        if (entries.TryGetValue("todos.json", out var todo))
        {
            void Visit(Models.TodoItem? t)
            {
                if (t == null) return;
                tasks++;
                titles.Add(t.Text ?? "");
                if (t.Children != null) foreach (var child in t.Children) Visit(child);
            }
            var all = JsonSerializer.Deserialize(ReadEntryText(todo), TodoJsonContext.Default.ListTodoItem);
            if (all != null) foreach (var item in all) Visit(item);
        }
        if (entries.TryGetValue("tools.json", out var tools))
        {
            var text = ReadEntryText(tools);
            using var doc = JsonDocument.Parse(text, new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            launchers = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.GetArrayLength()
                : JsonSerializer.Deserialize(text, LauncherJsonContext.Default.LauncherData)?.Categories?
                    .Sum(c => c?.Items?.Count ?? 0) ?? 0;
        }
        return new(path, m?.CreatedUtc.ToLocalTime() ?? File.GetLastWriteTime(path), titles.ToArray(), tasks,
            entries.Keys.Where(k => k.StartsWith("attachments/", StringComparison.OrdinalIgnoreCase)).ToArray(),
            launchers, entries.ContainsKey("settings.json"), entries.ContainsKey("md-drafts/draft.json"),
            m != null, entries.Keys.Count(k => k.StartsWith("trash/", StringComparison.OrdinalIgnoreCase)
                && k.EndsWith("/item.json", StringComparison.OrdinalIgnoreCase)),
            entries.Keys.Where(k => (k.StartsWith("quick-notes/", StringComparison.OrdinalIgnoreCase) ||
                k.StartsWith("journal/notes/",StringComparison.OrdinalIgnoreCase) && k.Count(c=>c=='/') == 2) &&
                k.EndsWith(".md", StringComparison.OrdinalIgnoreCase)).Select(k => Path.GetFileName(k))
                .OrderDescending(StringComparer.OrdinalIgnoreCase).ToArray(),
            entries.ContainsKey("quick-notes/capture.draft"));
    }

    internal static IReadOnlyList<string> ListSafetyBackups() =>
        !Directory.Exists(TempRoot) ? Array.Empty<string>() :
        new DirectoryInfo(TempRoot).EnumerateFiles(PreimportPattern)
            .Where(f => IsOwned(f, "safety")).OrderByDescending(f => f.LastWriteTimeUtc)
            .Select(f => f.FullName).ToArray();

    internal static string ExportSafetyCopy(string source)
    {
        lock (ArchiveLock)
        {
            var sourcePath = Path.GetFullPath(source);
            try { return ExportToTemp(TempRoot, DefaultPreimportKeepCount, sourcePath); }
            catch (InvalidDataException) when (TodoStorage.LastLoadFailed || AppSettings.LastLoadFailed || LauncherStorage.LastLoadFailed)
            {
                var raw = Path.Combine(TempRoot, $"JeffBox-recovery-raw-{Guid.NewGuid():N}.zip");
                ExportRaw(raw);
                return CurrentPreimportCopy = raw;
            }
        }
    }

    internal static void ExportRaw(string path)
    {
        // Explicit emergency copy, never presented as a restorable snapshot.
        lock (ArchiveLock) ExportCore(path, false, "raw");
    }
}

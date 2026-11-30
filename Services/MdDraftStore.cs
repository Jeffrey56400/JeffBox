using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TodoApp.Services;

public sealed class MdDraftData
{
    public string? FilePath { get; set; }
    public string EncodingWebName { get; set; } = "utf-8";
    public bool HasBom { get; set; }
    public long SavedAtUtcTicks { get; set; }
    public string Content { get; set; } = "";
}

[JsonSerializable(typeof(MdDraftData))]
internal partial class MdDraftJsonContext : JsonSerializerContext
{
}

/// <summary>
/// 未保存笔记草稿自动暂存与崩溃后恢复：
/// 暂存到 AppPaths.DataDir/md-drafts/draft.json（跟随 JEFFBOX_DATA 沙箱），
/// 正常保存、切换/新建放弃或干净退出后自动清理；异常崩溃后下次打开提供恢复，
/// 过期（超过 30 天）草稿及未被引用的草稿 assets 会自动清理（进程内首次进入入口时执行一次启动清理），
/// draft.json 损坏时按 .corrupt 策略备份后清理。
/// </summary>
public static class MdDraftStore
{
    public const int MaxDraftAgeDays = 30;
    public static readonly TimeSpan MaxDraftAge = TimeSpan.FromDays(MaxDraftAgeDays);

    public static string DraftDir => Path.Combine(AppPaths.DataDir, "md-drafts");
    public static string DraftAssetsDir => Path.Combine(DraftDir, "assets");
    static string DraftFilePath => Path.Combine(DraftDir, "draft.json");

    public static bool HasPendingDraft() => TryLoad() != null;

    static readonly string[] DraftLinkExts = [".md", ".markdown", ".txt"];

    /// <summary>
    /// 草稿可重新关联 / 可读取比对的文件：绝对路径、笔记类扩展名、且当前存在，三者缺一不可。
    /// 草稿里的 FilePath 来自磁盘文件或备份包，不可信：相对路径会按进程 CWD 解析，一律拒绝；
    /// 笔记视图恢复草稿与本类读取比对共用这一条规则。
    /// </summary>
    internal static bool IsAcceptableDraftFilePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) return false;
        var ext = Path.GetExtension(path);
        return DraftLinkExts.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase)) && File.Exists(path);
    }

    static int _startupCleanupDone;

    /// <summary>测试用：复位进程内一次性启动清理标记。</summary>
    internal static void ResetStartupCleanupForTests() => Interlocked.Exchange(ref _startupCleanupDone, 0);

    /// <summary>进程内只执行一次的启动清理：给 CleanupExpired 接上调用点，清扫过期草稿与孤儿 assets。</summary>
    static void RunStartupCleanupOnce()
    {
        if (Interlocked.Exchange(ref _startupCleanupDone, 1) != 0)
            return;
        try
        {
            CleanupExpired();
        }
        catch (Exception ex)
        {
            AppLog.Warn("MdDraftStartupCleanup", "Startup draft cleanup failed", ex);
        }
    }

    public static void Save(string? filePath, Encoding encoding, string content)
    {
        try
        {
            Directory.CreateDirectory(DraftDir);
            var data = new MdDraftData
            {
                FilePath = filePath,
                EncodingWebName = encoding.WebName,
                HasBom = MdFileIo.HasUtf8Bom(encoding),
                SavedAtUtcTicks = DateTime.UtcNow.Ticks,
                Content = content,
            };
            var json = JsonSerializer.Serialize(data, MdDraftJsonContext.Default.MdDraftData);
            AtomicFile.WriteAllText(DraftFilePath, json, MdFileIo.Utf8NoBom);
            PruneUnreferencedDraftAssets(content);
        }
        catch (Exception ex)
        {
            AppLog.Error("MdDraftSave", ex);
        }
    }

    public static MdDraftData? TryLoad() => TryLoad(DateTime.UtcNow);

    internal static MdDraftData? TryLoad(DateTime utcNow)
    {
        RunStartupCleanupOnce();
        try
        {
            if (!File.Exists(DraftFilePath))
            {
                CleanupExpiredOrphanAssets(utcNow);
                return null;
            }

            string json;
            try
            {
                json = File.ReadAllText(DraftFilePath, MdFileIo.Utf8NoBom);
            }
            catch (Exception readEx)
            {
                // 瞬时占用等读不动的情况：不清草稿，等下次再试
                AppLog.Warn("MdDraftRead", $"Failed to read {DraftFilePath}", readEx);
                return null;
            }

            MdDraftData? data;
            try
            {
                data = JsonSerializer.Deserialize(json, MdDraftJsonContext.Default.MdDraftData);
            }
            catch (Exception parseEx) when (parseEx is JsonException)
            {
                // draft.json 损坏：按损坏备份策略留 .corrupt 底后清理，避免草稿及其 assets 永久残留
                AppLog.Error("MdDraftCorrupt", parseEx, DraftFilePath);
                if (CorruptBackups.Backup(DraftFilePath) == null)
                    AppLog.Warn("MdDraftCorruptBackup", "Failed to back up corrupted draft.json before clearing");
                Clear(clearAssets: true);
                return null;
            }

            var savedUtc = data is { SavedAtUtcTicks: > 0 }
                ? new DateTime(data.SavedAtUtcTicks, DateTimeKind.Utc)
                : File.GetLastWriteTimeUtc(DraftFilePath);

            if (utcNow - savedUtc >= MaxDraftAge)
            {
                Clear(clearAssets: true);
                return null;
            }

            if (data == null || string.IsNullOrEmpty(data.Content))
            {
                Clear(clearAssets: true);
                return null;
            }

            // FilePath 不可信：只对「绝对路径 + 笔记类扩展名 + 文件存在」的路径做读取比对，
            // 其它一律按未命名草稿恢复（内容不丢，也不会去读任意文件）
            if (!IsAcceptableDraftFilePath(data.FilePath))
            {
                data.FilePath = null;
                return data;
            }

            try
            {
                var (diskText, _) = MdFileIo.ReadSmart(data.FilePath!);
                if (string.Equals(diskText, data.Content, StringComparison.Ordinal))
                {
                    Clear(clearAssets: true);
                    return null;
                }
            }
            catch (Exception readEx)
            {
                AppLog.Warn("MdDraftCompareDisk", $"Failed to compare draft with {data.FilePath}", readEx);
            }
            return data;
        }
        catch (Exception ex)
        {
            AppLog.Error("MdDraftLoad", ex);
            return null;
        }
    }

    public static int CleanupExpired(DateTime? utcNow = null)
    {
        var now = utcNow ?? DateTime.UtcNow;
        int cleaned = 0;
        try
        {
            if (File.Exists(DraftFilePath))
            {
                DateTime savedUtc;
                bool corrupt = false;
                try
                {
                    var json = File.ReadAllText(DraftFilePath, MdFileIo.Utf8NoBom);
                    var data = JsonSerializer.Deserialize(json, MdDraftJsonContext.Default.MdDraftData);
                    savedUtc = data is { SavedAtUtcTicks: > 0 }
                        ? new DateTime(data.SavedAtUtcTicks, DateTimeKind.Utc)
                        : File.GetLastWriteTimeUtc(DraftFilePath);
                }
                catch (Exception ex)
                {
                    AppLog.Error("MdDraftCleanupRead", ex);
                    savedUtc = File.GetLastWriteTimeUtc(DraftFilePath);
                    corrupt = true;
                }

                if (now - savedUtc >= MaxDraftAge)
                {
                    // 解析失败的草稿超过保留期也要清理，但先按 .corrupt 策略留底，与 TryLoad 的损坏分支口径一致
                    if (corrupt && CorruptBackups.Backup(DraftFilePath) == null)
                        AppLog.Warn("MdDraftCorruptBackup", "Failed to back up corrupted draft.json before clearing");
                    if (Directory.Exists(DraftAssetsDir))
                        cleaned += Directory.GetFiles(DraftAssetsDir, "*", SearchOption.AllDirectories).Length;
                    Clear(clearAssets: true);
                    cleaned++;
                }
                return cleaned;
            }

            cleaned += CleanupExpiredOrphanAssets(now);
        }
        catch (Exception ex)
        {
            AppLog.Error("MdDraftCleanupExpired", ex);
        }
        return cleaned;
    }

    static int CleanupExpiredOrphanAssets(DateTime utcNow)
    {
        if (!Directory.Exists(DraftAssetsDir)) return 0;
        int removed = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(DraftAssetsDir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    if (utcNow - File.GetLastWriteTimeUtc(f) >= MaxDraftAge)
                    {
                        File.Delete(f);
                        removed++;
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Warn("MdDraftCleanupAsset", $"Failed to delete expired draft asset {f}", ex);
                }
            }
            DeleteEmptyDraftAssetsDir();
        }
        catch (Exception ex)
        {
            AppLog.Warn("MdDraftCleanupAssetDir", "Failed to enumerate draft assets", ex);
        }
        return removed;
    }

    public static void PruneUnreferencedDraftAssets(string? content)
    {
        if (!Directory.Exists(DraftAssetsDir)) return;
        try
        {
            foreach (var f in Directory.EnumerateFiles(DraftAssetsDir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    if (!MdAssetCleaner.IsAssetReferenced(content, DraftDir, f))
                        File.Delete(f);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("MdDraftPruneAsset", $"Failed to delete unreferenced draft asset {f}", ex);
                }
            }
            DeleteEmptyDraftAssetsDir();
        }
        catch (Exception ex)
        {
            AppLog.Warn("MdDraftPruneAssetDir", "Failed to enumerate draft assets", ex);
        }
    }

    static void DeleteEmptyDraftAssetsDir()
    {
        try
        {
            if (Directory.Exists(DraftAssetsDir) && !Directory.EnumerateFileSystemEntries(DraftAssetsDir).Any())
                Directory.Delete(DraftAssetsDir, recursive: false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("MdDraftAssetsDirCleanup", "Failed to remove empty draft assets folder", ex);
        }
    }

    public static void Clear(bool clearAssets = true)
    {
        try
        {
            if (File.Exists(DraftFilePath)) File.Delete(DraftFilePath);
            if (clearAssets && Directory.Exists(DraftAssetsDir))
                Directory.Delete(DraftAssetsDir, recursive: true);
        }
        catch (Exception ex)
        {
            AppLog.Error("MdDraftClear", ex);
        }
    }
}

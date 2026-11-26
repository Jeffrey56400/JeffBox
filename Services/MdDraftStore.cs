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
/// 正常保存、切换/新建放弃或干净退出后自动清理；异常崩溃后下次打开提供恢复。
/// </summary>
public static class MdDraftStore
{
    public static string DraftDir => Path.Combine(AppPaths.DataDir, "md-drafts");
    public static string DraftAssetsDir => Path.Combine(DraftDir, "assets");
    static string DraftFilePath => Path.Combine(DraftDir, "draft.json");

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
        }
        catch (Exception ex)
        {
            AppLog.Error("MdDraftSave", ex);
        }
    }

    public static MdDraftData? TryLoad()
    {
        try
        {
            if (!File.Exists(DraftFilePath)) return null;
            var json = File.ReadAllText(DraftFilePath, MdFileIo.Utf8NoBom);
            var data = JsonSerializer.Deserialize(json, MdDraftJsonContext.Default.MdDraftData);
            if (data == null || string.IsNullOrEmpty(data.Content))
            {
                Clear(clearAssets: false);
                return null;
            }
            if (!string.IsNullOrEmpty(data.FilePath) && File.Exists(data.FilePath))
            {
                var (diskText, _) = MdFileIo.ReadSmart(data.FilePath);
                if (string.Equals(diskText, data.Content, StringComparison.Ordinal))
                {
                    Clear(clearAssets: false);
                    return null;
                }
            }
            return data;
        }
        catch
        {
            return null;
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
        catch { }
    }
}

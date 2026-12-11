using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TodoApp.Services;

namespace TodoApp;

/// <summary>
/// 视图层预览图片异步解码与有界 LRU 缓存（替代原 TodoViewModel 同步解码）。
/// 使用 FileShare.ReadWrite | FileShare.Delete 流式解码，按 (路径 + LastWriteTimeUtc + Length) 建键，
/// 且仅在原图宽度 &gt; 300px 时设置 DecodePixelWidth = 300，避免小图标被强拉模糊或同路径覆盖后命中旧缓存。
/// </summary>
public sealed class TodoPreviewLoader
{
    const long MaxImageBytes = 32L * 1024 * 1024;
    const int MaxPreviewDecodeWidth = 300;

    readonly int _capacity;
    readonly Dictionary<string, (ImageSource Image, LinkedListNode<string> Node)> _cache = new(StringComparer.OrdinalIgnoreCase);
    readonly LinkedList<string> _lru = new();
    readonly object _gate = new();

    public TodoPreviewLoader(int capacity = 32)
    {
        _capacity = Math.Max(4, capacity);
    }

    static bool TryBuildCacheKey(Guid todoId, string? fileName, out string path, out string cacheKey)
    {
        path = "";
        cacheKey = "";
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        var resolved = Attachments.GetPath(todoId, fileName);
        if (resolved == null) return false;
        try
        {
            var info = new FileInfo(resolved);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxImageBytes)
                return false;
            path = resolved;
            cacheKey = $"{resolved}|{info.LastWriteTimeUtc.Ticks}|{info.Length}";
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool TryGetCached(Guid todoId, string? fileName, out ImageSource? image)
    {
        image = null;
        if (!TryBuildCacheKey(todoId, fileName, out _, out var key)) return false;
        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var entry))
            {
                _lru.Remove(entry.Node);
                _lru.AddFirst(entry.Node);
                image = entry.Image;
                return true;
            }
        }
        return false;
    }

    public async Task<ImageSource?> LoadAsync(Guid todoId, string? fileName, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        var resolved = Attachments.GetPath(todoId, fileName);
        if (resolved == null) return null;

        if (TryBuildCacheKey(todoId, fileName, out _, out var fastKey))
        {
            lock (_gate)
            {
                if (_cache.TryGetValue(fastKey, out var entry))
                {
                    _lru.Remove(entry.Node);
                    _lru.AddFirst(entry.Node);
                    return entry.Image;
                }
            }
        }

        var loaded = await Task.Run<(ImageSource? Image, string Key)>(() =>
        {
            if (ct.IsCancellationRequested) return (null, "");
            try
            {
                var info = new FileInfo(resolved);
                if (!info.Exists || info.Length <= 0 || info.Length > MaxImageBytes)
                    return (null, "");
                var key = $"{resolved}|{info.LastWriteTimeUtc.Ticks}|{info.Length}";

                using var fs = new FileStream(
                    resolved,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);

                int naturalWidth = 0;
                try
                {
                    var dec = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                    if (dec.Frames.Count > 0)
                        naturalWidth = dec.Frames[0].PixelWidth;
                }
                catch
                {
                    // DelayCreation 无法读取帧头时回退按原流解码
                }

                fs.Position = 0;
                var img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                if (naturalWidth > MaxPreviewDecodeWidth)
                    img.DecodePixelWidth = MaxPreviewDecodeWidth;
                img.StreamSource = fs;
                img.EndInit();
                img.Freeze();
                return (img, key);
            }
            catch
            {
                return (null, "");
            }
        }, ct).ConfigureAwait(false);

        if (loaded.Image == null || string.IsNullOrEmpty(loaded.Key) || ct.IsCancellationRequested)
            return null;

        lock (_gate)
        {
            if (_cache.TryGetValue(loaded.Key, out var existing))
            {
                _lru.Remove(existing.Node);
                _lru.AddFirst(existing.Node);
                return existing.Image;
            }
            if (_cache.Count >= _capacity && _lru.Last is { } oldest)
            {
                _lru.RemoveLast();
                _cache.Remove(oldest.Value);
            }
            var node = _lru.AddFirst(loaded.Key);
            _cache[loaded.Key] = (loaded.Image, node);
        }

        return loaded.Image;
    }

    public void InvalidateTodo(Guid todoId)
    {
        var token = todoId.ToString("N");
        lock (_gate)
        {
            var keys = _cache.Keys.Where(k => k.Contains(token, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var k in keys)
            {
                if (_cache.Remove(k, out var entry))
                    _lru.Remove(entry.Node);
            }
        }
    }
}

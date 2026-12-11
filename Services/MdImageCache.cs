using System.IO;
using System.Windows.Media.Imaging;

namespace TodoApp.Services;

/// <summary>
/// Markdown 预览图片的有界线程安全 LRU 缓存：
/// 按 (规范路径, 修改时间, 文件长度, 最大解码宽度) 缓存已冻结的 BitmapSource，
/// 避免重复解码并控制内存占用；文件变更时自动失效。
/// </summary>
public static class MdImageCache
{
    readonly record struct CacheKey(string Path, long WriteTicks, long FileLength, int MaxDecodeWidth);

    sealed class Entry
    {
        public required CacheKey Key { get; init; }
        public required BitmapSource Bitmap { get; init; }
        public required long EstimatedBytes { get; init; }
    }

    const int MaxEntries = 64;
    const int MaxNegativeEntries = 128;
    const long NegativeTtlMs = 15_000;
    const long MaxTotalBytes = 48L * 1024 * 1024;
    public const long MaxSingleImageBytes = 32L * 1024 * 1024;
    public const int DefaultDecodeWidth = 520;

    static readonly object Gate = new();
    static readonly Dictionary<CacheKey, LinkedListNode<Entry>> Map = new();
    static readonly LinkedList<Entry> Lru = new();
    static readonly Dictionary<CacheKey, long> NegativeUntil = new();
    static long _totalBytes;

    static bool IsUncPath(string path)
    {
        var s = path.AsSpan().TrimStart();
        if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return true;
        if (s.StartsWith(@"\\?\", StringComparison.Ordinal) || s.StartsWith(@"\\.\", StringComparison.Ordinal)) return false;
        return s.StartsWith(@"\\", StringComparison.Ordinal) || s.StartsWith("//", StringComparison.Ordinal);
    }

    public static BitmapSource? GetOrLoad(string filePath, int maxDecodeWidth = DefaultDecodeWidth)
    {
        if (string.IsNullOrWhiteSpace(filePath) || IsUncPath(filePath)) return null;

        string fullPath;
        long writeTicks;
        long fileLen;
        try
        {
            fullPath = Path.GetFullPath(filePath);
            if (IsUncPath(fullPath)) return null;
            var info = new FileInfo(fullPath);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxSingleImageBytes) return null;
            writeTicks = info.LastWriteTimeUtc.Ticks;
            fileLen = info.Length;
        }
        catch (Exception ex)
        {
            AppLog.Warn("MdImageCacheStat", $"Failed to stat image: {filePath}", ex);
            return null;
        }

        var key = new CacheKey(fullPath, writeTicks, fileLen, maxDecodeWidth);
        lock (Gate)
        {
            if (Map.TryGetValue(key, out var existing))
            {
                Lru.Remove(existing);
                Lru.AddFirst(existing);
                return existing.Value.Bitmap;
            }
            if (NegativeUntil.TryGetValue(key, out var expireTick))
            {
                if (Environment.TickCount64 < expireTick)
                    return null;
                NegativeUntil.Remove(key);
            }
        }

        BitmapSource? decoded;
        try
        {
            using var fs = new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            int pixelWidth = 0;
            try
            {
                var dec = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                if (dec.Frames.Count > 0)
                    pixelWidth = dec.Frames[0].PixelWidth;
            }
            catch
            {
                // 部分格式 DelayCreation 探测不到尺寸时回退直接设 DecodePixelWidth
            }

            fs.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            if (maxDecodeWidth > 0 && (pixelWidth == 0 || pixelWidth > maxDecodeWidth))
                bmp.DecodePixelWidth = maxDecodeWidth;
            bmp.StreamSource = fs;
            bmp.EndInit();
            bmp.Freeze();
            decoded = bmp;
        }
        catch (Exception ex)
        {
            AppLog.Error("MdImageCacheDecode", ex, fullPath);
            lock (Gate)
            {
                if (NegativeUntil.Count >= MaxNegativeEntries)
                    NegativeUntil.Clear();
                NegativeUntil[key] = Environment.TickCount64 + NegativeTtlMs;
            }
            return null;
        }

        var estBytes = Math.Max(1024L, (long)decoded.PixelWidth * decoded.PixelHeight * 4);
        lock (Gate)
        {
            if (Map.TryGetValue(key, out var race))
            {
                Lru.Remove(race);
                Lru.AddFirst(race);
                return race.Value.Bitmap;
            }

            while (Lru.Count > 0 && (Lru.Count >= MaxEntries || _totalBytes + estBytes > MaxTotalBytes))
            {
                var last = Lru.Last!;
                Lru.RemoveLast();
                Map.Remove(last.Value.Key);
                _totalBytes -= last.Value.EstimatedBytes;
            }

            var node = new LinkedListNode<Entry>(new Entry
            {
                Key = key,
                Bitmap = decoded,
                EstimatedBytes = estBytes,
            });
            Lru.AddFirst(node);
            Map[key] = node;
            _totalBytes += estBytes;
        }

        return decoded;
    }

    public static int CachedCount
    {
        get { lock (Gate) return Map.Count; }
    }

    internal static int NegativeCachedCount
    {
        get { lock (Gate) return NegativeUntil.Count; }
    }

    public static void Clear()
    {
        lock (Gate)
        {
            Map.Clear();
            Lru.Clear();
            NegativeUntil.Clear();
            _totalBytes = 0;
        }
    }
}

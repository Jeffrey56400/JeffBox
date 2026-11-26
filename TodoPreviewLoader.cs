using System.Windows.Media;
using System.Windows.Media.Imaging;
using TodoApp.Services;

namespace TodoApp;

/// <summary>
/// 视图层预览图片异步解码与有界 LRU 缓存（替代原 TodoViewModel 同步解码）。
/// 仅在悬停预览弹窗打开时触发，切换语言不会清除已解码缓存。
/// </summary>
public sealed class TodoPreviewLoader
{
    readonly int _capacity;
    readonly Dictionary<string, (ImageSource Image, LinkedListNode<string> Node)> _cache = new(StringComparer.OrdinalIgnoreCase);
    readonly LinkedList<string> _lru = new();
    readonly object _gate = new();

    public TodoPreviewLoader(int capacity = 32)
    {
        _capacity = Math.Max(4, capacity);
    }

    public bool TryGetCached(Guid todoId, string? fileName, out ImageSource? image)
    {
        image = null;
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        var path = Attachments.GetPath(todoId, fileName);
        if (path == null) return false;
        lock (_gate)
        {
            if (_cache.TryGetValue(path, out var entry))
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
        var path = Attachments.GetPath(todoId, fileName);
        if (path == null) return null;

        lock (_gate)
        {
            if (_cache.TryGetValue(path, out var entry))
            {
                _lru.Remove(entry.Node);
                _lru.AddFirst(entry.Node);
                return entry.Image;
            }
        }

        var bmp = await Task.Run(() =>
        {
            if (ct.IsCancellationRequested) return null;
            try
            {
                var img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.DecodePixelWidth = 300;
                img.UriSource = new Uri(path);
                img.EndInit();
                img.Freeze();
                return (ImageSource)img;
            }
            catch
            {
                return null;
            }
        }, ct).ConfigureAwait(false);

        if (bmp == null || ct.IsCancellationRequested) return null;

        lock (_gate)
        {
            if (_cache.TryGetValue(path, out var existing))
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
            var node = _lru.AddFirst(path);
            _cache[path] = (bmp, node);
        }

        return bmp;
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

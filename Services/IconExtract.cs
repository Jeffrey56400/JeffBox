using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TodoApp.Services;

/// <summary>
/// 从 exe/lnk/文件/文件夹/协议/网址提取图标，带并发安全有界 LRU 缓存与后台 STA 异步提取。
/// </summary>
public static class IconExtract
{
    public const int MaxCacheSize = 256;
    const int CustomIconDecodeWidth = 64;
    const int StaWorkerCount = 4;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    private const uint SHGFI_ICON = 0x100;
    private const uint SHGFI_LARGEICON = 0x0;
    private const uint SHGFI_USEFILEATTRIBUTES = 0x10;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes,
        ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    // 并发安全有界 LRU 缓存（只存已 Freeze 的 BitmapSource）
    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, LinkedListNode<(string Key, BitmapSource Icon)>> CacheMap = new(StringComparer.Ordinal);
    private static readonly LinkedList<(string Key, BitmapSource Icon)> CacheLru = new();

    // Shell 系统图像列表冷启动一次性预热锁：避免多 STA worker 首帧并发进 SHGetFileInfo 竞态返回空句柄
    private static readonly object ShellInitLock = new();
    private static volatile bool _shellReady;

    private static void EnsureShellInitialized()
    {
        if (_shellReady) return;
        lock (ShellInitLock)
        {
            if (_shellReady) return;
            try
            {
                var info = new SHFILEINFO();
                var res = SHGetFileInfo(".exe", 0u, ref info,
                    (uint)Marshal.SizeOf<SHFILEINFO>(),
                    SHGFI_ICON | SHGFI_LARGEICON | SHGFI_USEFILEATTRIBUTES);
                if (info.hIcon != IntPtr.Zero) DestroyIcon(info.hIcon);
                if (res != IntPtr.Zero) _shellReady = true;
            }
            catch { }
        }
    }

    public static int CacheCount
    {
        get { lock (CacheLock) return CacheMap.Count; }
    }

    public static void ClearCache()
    {
        lock (CacheLock)
        {
            CacheMap.Clear();
            CacheLru.Clear();
        }
    }

    private static bool TryGetFromCache(string key, out BitmapSource? icon)
    {
        lock (CacheLock)
        {
            if (CacheMap.TryGetValue(key, out var node))
            {
                CacheLru.Remove(node);
                CacheLru.AddFirst(node);
                icon = node.Value.Icon;
                return true;
            }
        }
        icon = null;
        return false;
    }

    private static void PutInCache(string key, BitmapSource icon)
    {
        if (!icon.IsFrozen && icon.CanFreeze) icon.Freeze();
        lock (CacheLock)
        {
            if (CacheMap.TryGetValue(key, out var existing))
            {
                CacheLru.Remove(existing);
                existing.Value = (key, icon);
                CacheLru.AddFirst(existing);
                return;
            }
            if (CacheMap.Count >= MaxCacheSize && CacheLru.Last is { } tail)
            {
                CacheLru.RemoveLast();
                CacheMap.Remove(tail.Value.Key);
            }
            var node = new LinkedListNode<(string, BitmapSource)>((key, icon));
            CacheLru.AddFirst(node);
            CacheMap[key] = node;
        }
    }

    /// <summary>取 32x32 图标；folder=true 时 path 为目录。文件不存在时回退为按扩展名的通用图标。</summary>
    public static BitmapSource? Get(string path, bool folder = false)
    {
        try
        {
            EnsureShellInitialized();
            var info = new SHFILEINFO();
            var attrs = folder ? FILE_ATTRIBUTE_DIRECTORY : 0u;
            var flags = SHGFI_ICON | SHGFI_LARGEICON | (folder ? SHGFI_USEFILEATTRIBUTES : 0u);
            var res = SHGetFileInfo(path, attrs, ref info,
                (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
            if ((res == IntPtr.Zero || info.hIcon == IntPtr.Zero) && !folder)
            {
                // 程序被移动/卸载：用扩展名对应的通用图标，避免磁贴空白
                info = new SHFILEINFO();
                res = SHGetFileInfo(path, 0u, ref info,
                    (uint)Marshal.SizeOf<SHFILEINFO>(),
                    SHGFI_ICON | SHGFI_LARGEICON | SHGFI_USEFILEATTRIBUTES);
            }
            if (res == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;

            try
            {
                var bs = Imaging.CreateBitmapSourceFromHIcon(info.hIcon,
                    Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bs.Freeze(); // 跨线程/缓存安全
                return bs;
            }
            finally
            {
                DestroyIcon(info.hIcon); // 任何路径都不泄漏 GDI 句柄
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>按扩展名取系统通用图标（不触碰目标磁盘/网络路径）</summary>
    public static BitmapSource? GetByExtension(string ext) =>
        Get(string.IsNullOrEmpty(ext) ? ".bin" : ext, folder: false);

    /// <summary>
    /// 用户指定的自定义图标：png/jpg/bmp/webp 限 DecodePixelWidth=64 解码，
    /// ico/exe/dll 走 Shell 提取。失败返回 null（磁贴回退默认图标）。
    /// </summary>
    public static BitmapSource? GetCustom(string path)
    {
        try
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".gif")
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.DecodePixelWidth = CustomIconDecodeWidth;
                bi.StreamSource = fs;
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            // .ico / .exe / .dll / 其他 → Shell 图标
            return Get(path, folder: false);
        }
        catch
        {
            return null;
        }
    }

    public static bool TryGetCustomCached(string path, out BitmapSource? icon)
    {
        var key = "custom:" + path.ToLowerInvariant();
        return TryGetFromCache(key, out icon);
    }

    public static BitmapSource? GetCustomCached(string path)
    {
        var key = "custom:" + path.ToLowerInvariant();
        if (TryGetFromCache(key, out var cached)) return cached;
        var icon = GetCustom(path);
        if (icon != null) PutInCache(key, icon);
        return icon;
    }

    public static bool TryGetCached(string path, bool folder, out BitmapSource? icon)
    {
        var key = (folder ? "dir:" : "file:") + path.ToLowerInvariant();
        return TryGetFromCache(key, out icon);
    }

    public static BitmapSource? GetCached(string path, bool folder = false)
    {
        var key = (folder ? "dir:" : "file:") + path.ToLowerInvariant();
        if (TryGetFromCache(key, out var cached)) return cached;
        var icon = Get(path, folder);
        if (icon != null) PutInCache(key, icon); // 失败不缓存：文件出现后仍可重试
        return icon;
    }

    static string TileCacheKey(string targetPath, string iconPath) =>
        "tile:" + iconPath.Trim().ToLowerInvariant() + "|" + targetPath.Trim().ToLowerInvariant();

    /// <summary>纯内存缓存查询（零磁盘/Shell IO，可在 UI 线程直接调用）</summary>
    public static bool TryGetTileIconCached(string targetPath, string iconPath, out BitmapSource? icon) =>
        TryGetFromCache(TileCacheKey(targetPath, iconPath), out icon);

    /// <summary>同步解析磁贴图标（包含 Directory.Exists/PATH/协议探测，请在后台 STA 线程调用）</summary>
    public static BitmapSource? GetTileIcon(string targetPath, string iconPath)
    {
        var tileKey = TileCacheKey(targetPath, iconPath);
        if (TryGetFromCache(tileKey, out var hit)) return hit;

        BitmapSource? icon = null;

        if (!string.IsNullOrWhiteSpace(iconPath))
        {
            var expandedIcon = Environment.ExpandEnvironmentVariables(LauncherTarget.UnwrapOuterQuotes(iconPath.Trim()));
            if (File.Exists(expandedIcon))
                icon = GetCustomCached(expandedIcon);
        }

        if (icon == null && !string.IsNullOrWhiteSpace(targetPath))
        {
            var kind = LauncherTarget.Classify(targetPath, out var normalized, out var resolvedExec);
            icon = kind switch
            {
                LaunchTargetKind.Directory => GetCached(resolvedExec ?? normalized, folder: true),
                LaunchTargetKind.File => GetCached(resolvedExec ?? normalized, folder: false),
                LaunchTargetKind.PathCommand => resolvedExec != null
                    ? GetCached(resolvedExec, folder: false)
                    : GetCached(".exe", folder: false),
                LaunchTargetKind.WebUrl => GetCached(".url", folder: false),
                LaunchTargetKind.Protocol => ResolveProtocolIcon(normalized),
                _ => ExtractFallbackForUnreachable(normalized),
            };
        }

        if (icon != null) PutInCache(tileKey, icon);
        return icon;
    }

    static BitmapSource? ResolveProtocolIcon(string uriText)
    {
        var colon = uriText.IndexOf(':');
        if (colon > 1)
        {
            var scheme = uriText[..colon];
            var src = LauncherTarget.ResolveProtocolIconSource(scheme);
            if (src != null)
            {
                var icon = GetCached(src, folder: false);
                if (icon != null) return icon;
            }
        }
        return GetCached(".url", folder: false);
    }

    static BitmapSource? ExtractFallbackForUnreachable(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var ext = Path.GetExtension(path);
        return string.IsNullOrEmpty(ext) ? GetCached(path, folder: false) : GetCached(ext, folder: false);
    }

    // ---------- 后台 STA 工作池：防止 UNC/离线盘卡住 UI 线程，且满足 SHGetFileInfo 的 STA 要求 ----------

    static readonly object PoolLock = new();
    static BlockingCollection<Action>? _staQueue;

    static void EnsureStaPool()
    {
        if (_staQueue != null) return;
        lock (PoolLock)
        {
            if (_staQueue != null) return;
            var q = new BlockingCollection<Action>();
            for (int i = 0; i < StaWorkerCount; i++)
            {
                var t = new Thread(() =>
                {
                    foreach (var work in q.GetConsumingEnumerable())
                    {
                        try { work(); } catch { }
                    }
                })
                {
                    IsBackground = true,
                    Name = $"JeffBox-IconSTA-{i}",
                };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
            }
            _staQueue = q;
        }
    }

    /// <summary>在后台 STA 线程池异步提取磁贴图标；已在缓存时立即完成且零 IO。</summary>
    public static Task<BitmapSource?> GetTileIconAsync(string targetPath, string iconPath, CancellationToken ct = default)
    {
        if (TryGetTileIconCached(targetPath, iconPath, out var cached))
            return Task.FromResult(cached);

        if (ct.IsCancellationRequested)
            return Task.FromCanceled<BitmapSource?>(ct);

        EnsureStaPool();
        var tcs = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _staQueue!.Add(() =>
        {
            if (ct.IsCancellationRequested)
            {
                tcs.TrySetCanceled(ct);
                return;
            }
            try
            {
                tcs.TrySetResult(GetTileIcon(targetPath, iconPath));
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    /// <summary>在后台 STA 线程池异步提取自定义图标</summary>
    public static Task<BitmapSource?> GetCustomAsync(string path, CancellationToken ct = default)
    {
        if (TryGetCustomCached(path, out var cached))
            return Task.FromResult(cached);

        if (ct.IsCancellationRequested)
            return Task.FromCanceled<BitmapSource?>(ct);

        EnsureStaPool();
        var tcs = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _staQueue!.Add(() =>
        {
            if (ct.IsCancellationRequested)
            {
                tcs.TrySetCanceled(ct);
                return;
            }
            try
            {
                tcs.TrySetResult(GetCustomCached(path));
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }
}

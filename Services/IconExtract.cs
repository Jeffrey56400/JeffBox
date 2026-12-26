using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Application = System.Windows.Application;
using ExitEventArgs = System.Windows.ExitEventArgs;
using ExitEventHandler = System.Windows.ExitEventHandler;

namespace TodoApp.Services;

/// <summary>
/// 从 exe/lnk/文件/文件夹/协议/网址提取图标，带并发安全有界 LRU 缓存与后台 STA 异步提取。
/// </summary>
public static class IconExtract
{
    public const int MaxCacheSize = 256;
    const int CustomIconDecodeWidth = 64;
    internal const int MaxStaWorkers = 2;
    internal static readonly TimeSpan DefaultStaIdleTimeout = TimeSpan.FromSeconds(60);
    internal static TimeSpan StaIdleTimeout = DefaultStaIdleTimeout;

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

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint PrivateExtractIconsW(string path, int index, int width, int height,
        out IntPtr icon, out uint resource, uint count, uint flags);

    static BitmapSource? TryLargeArtwork(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\",StringComparison.Ordinal) ||
            !(path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) || path.EndsWith(".ico",StringComparison.OrdinalIgnoreCase)))
            return null;
        IntPtr handle = IntPtr.Zero;
        try
        {
            if (PrivateExtractIconsW(path,0,64,64,out handle,out _,1,0) != 1 || handle == IntPtr.Zero) return null;
            var source = Imaging.CreateBitmapSourceFromHIcon(handle,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or NotSupportedException or
            ArgumentException or InvalidOperationException or ExternalException)
        {
            return null;
        }
        finally { if (handle != IntPtr.Zero) DestroyIcon(handle); }
    }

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
            catch (Exception ex)
            {
                AppLog.Warn("IconExtract.EnsureShellInitialized", "Shell icon warmup failed", ex);
            }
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

    static string NormalizeExtensionToken(string? ext)
    {
        if (string.IsNullOrWhiteSpace(ext)) return ".bin";
        var trimmed = ext.Trim();
        return trimmed.StartsWith('.') ? trimmed : "." + trimmed;
    }

    static BitmapSource? ExtractShellIcon(string pszPath, uint attrs, uint extraFlags)
    {
        EnsureShellInitialized();
        var info = new SHFILEINFO();
        var res = SHGetFileInfo(pszPath, attrs, ref info,
            (uint)Marshal.SizeOf<SHFILEINFO>(),
            SHGFI_ICON | SHGFI_LARGEICON | extraFlags);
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

    /// <summary>Prefer larger artwork on local executables and icons. Shell handles folders and fallback artwork.</summary>
    public static BitmapSource? Get(string path, bool folder = false)
    {
        try
        {
            if (folder)
                return ExtractShellIcon(path, FILE_ATTRIBUTE_DIRECTORY, SHGFI_USEFILEATTRIBUTES);

            return TryLargeArtwork(path) ?? ExtractShellIcon(path, 0u, 0u)
                   ?? ExtractShellIcon(NormalizeExtensionToken(Path.GetExtension(path)), 0u, SHGFI_USEFILEATTRIBUTES);
        }
        catch (Exception ex)
        {
            AppLog.Warn("IconExtract.Get", $"Failed extracting icon for {path}", ex);
            return null;
        }
    }

    /// <summary>按扩展名取系统通用图标（直接传 SHGFI_USEFILEATTRIBUTES，绝不触碰当前工作目录或网络路径）</summary>
    public static BitmapSource? GetByExtension(string ext)
    {
        try
        {
            return ExtractShellIcon(NormalizeExtensionToken(ext), 0u, SHGFI_USEFILEATTRIBUTES);
        }
        catch (Exception ex)
        {
            AppLog.Warn("IconExtract.GetByExtension", $"Failed extracting extension icon for {ext}", ex);
            return null;
        }
    }

    static BitmapSource? GetByExtensionCached(string? ext)
    {
        var norm = NormalizeExtensionToken(ext).ToLowerInvariant();
        var key = "ext:" + norm;
        if (TryGetFromCache(key, out var cached)) return cached;
        var icon = GetByExtension(norm);
        if (icon != null) PutInCache(key, icon);
        return icon;
    }

    static string NormalizeCustomIconPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        return Environment.ExpandEnvironmentVariables(LauncherTarget.UnwrapOuterQuotes(path.Trim()));
    }

    static long SafeGetLastWriteUtcTicks(string resolvedPath)
    {
        try { return File.GetLastWriteTimeUtc(resolvedPath).Ticks; }
        catch { return 0; }
    }

    static string? BuildCustomCacheKey(string? rawPath, bool allowUncStat)
    {
        var resolved = NormalizeCustomIconPath(rawPath);
        if (resolved.Length == 0) return null;
        if (!allowUncStat && resolved.StartsWith(@"\\", StringComparison.Ordinal))
            return null;
        var ticks = SafeGetLastWriteUtcTicks(resolved);
        return $"custom:{resolved.ToLowerInvariant()}|{ticks}";
    }

    /// <summary>
    /// 用户指定的自定义图标：png/jpg/bmp/webp 限 DecodePixelWidth=64 解码，
    /// ico/exe/dll 走 Shell 提取。失败返回 null（磁贴回退默认图标）。
    /// </summary>
    public static BitmapSource? GetCustom(string path)
    {
        var resolved = NormalizeCustomIconPath(path);
        if (resolved.Length == 0) return null;
        try
        {
            var ext = Path.GetExtension(resolved).ToLowerInvariant();
            if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".gif")
            {
                using var fs = new FileStream(resolved, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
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
            return Get(resolved, folder: false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("IconExtract.GetCustom", $"Failed loading custom icon {resolved}", ex);
            return null;
        }
    }

    public static bool TryGetCustomCached(string path, out BitmapSource? icon)
    {
        icon = null;
        var key = BuildCustomCacheKey(path, allowUncStat: false);
        return key != null && TryGetFromCache(key, out icon);
    }

    public static BitmapSource? GetCustomCached(string path)
    {
        var resolved = NormalizeCustomIconPath(path);
        if (resolved.Length == 0) return null;
        var key = BuildCustomCacheKey(resolved, allowUncStat: true)!;
        if (TryGetFromCache(key, out var cached)) return cached;
        var icon = GetCustom(resolved);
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

    static string? BuildTileCacheKey(string targetPath, string iconPath, bool allowUncStat)
    {
        var normTarget = (targetPath ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(iconPath))
            return "tile:|" + normTarget;

        var resolvedIcon = NormalizeCustomIconPath(iconPath);
        if (!allowUncStat && resolvedIcon.StartsWith(@"\\", StringComparison.Ordinal))
            return null;
        var ticks = SafeGetLastWriteUtcTicks(resolvedIcon);
        return $"tile:{resolvedIcon.ToLowerInvariant()}@{ticks}|{normTarget}";
    }

    /// <summary>纯内存缓存查询（对无自定义图标零 IO，对本地自定义图标按修改时间命中，UNC 自定义图标交后台 STA）</summary>
    public static bool TryGetTileIconCached(string targetPath, string iconPath, out BitmapSource? icon)
    {
        icon = null;
        var key = BuildTileCacheKey(targetPath, iconPath, allowUncStat: false);
        return key != null && TryGetFromCache(key, out icon);
    }

    /// <summary>同步解析磁贴图标（包含 Directory.Exists/PATH/协议探测，请在后台 STA 线程调用）</summary>
    public static BitmapSource? GetTileIcon(string targetPath, string iconPath)
    {
        var tileKey = BuildTileCacheKey(targetPath, iconPath, allowUncStat: true)!;
        if (TryGetFromCache(tileKey, out var hit)) return hit;

        BitmapSource? icon = null;

        if (!string.IsNullOrWhiteSpace(iconPath))
        {
            var expandedIcon = NormalizeCustomIconPath(iconPath);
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
                    : GetByExtensionCached(".exe"),
                LaunchTargetKind.WebUrl => GetByExtensionCached(".url"),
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
        return GetByExtensionCached(".url");
    }

    static BitmapSource? ExtractFallbackForUnreachable(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        // 绝不将不可达的原始 UNC/离线路径传给不带 SHGFI_USEFILEATTRIBUTES 的调用，避免第 3 次 SMB 超时耗尽 STA 池
        var ext = Path.GetExtension(path);
        return GetByExtensionCached(string.IsNullOrEmpty(ext) ? ".bin" : ext);
    }

    // ---------- 后台 STA 工作池：防止 UNC/离线盘卡住 UI 线程，且满足 SHGetFileInfo 的 STA 要求 ----------
    // 按需创建（上限 2 线程）、空闲超时自动回收、应用退出时显式停止。

    readonly record struct StaWorkItem(Action Run, Action Cancel);

    static readonly object PoolLock = new();
    static readonly Queue<StaWorkItem> StaQueue = new();
    static readonly List<Thread> StaThreads = new();
    static int _staWaitingCount;
    static int _currentGenWorkerCount;
    static int _staWorkerSeq;
    static int _staPoolGeneration;

    static readonly object HookLock = new();
    static Application? _hookedApp;
    static bool _processExitHooked;
    static readonly ExitEventHandler ExitHandler = OnApplicationExit;

    internal static int ActiveStaWorkerCount
    {
        get { lock (PoolLock) return StaThreads.Count; }
    }

    internal static bool IsExitHooked
    {
        get { lock (HookLock) return _hookedApp != null; }
    }

    static void OnApplicationExit(object? sender, ExitEventArgs e)
    {
        StopStaPool(waitMs: 200);
        DetachExitHook();
    }

    /// <summary>在 UI 线程与进程退出时注册 STA 线程池显式停止钩子</summary>
    public static void EnsureExitHook()
    {
        lock (HookLock)
        {
            if (!_processExitHooked)
            {
                _processExitHooked = true;
                AppDomain.CurrentDomain.ProcessExit += (_, _) => StopStaPool(waitMs: 100);
            }
        }

        var app = Application.Current;
        if (app == null) return;

        void Attach()
        {
            Application? prevToDetach = null;
            lock (HookLock)
            {
                if (ReferenceEquals(_hookedApp, app)) return;
                prevToDetach = _hookedApp;
                _hookedApp = app;
            }
            if (prevToDetach != null)
                UnhookApp(prevToDetach);
            app.Exit += ExitHandler;
        }

        if (app.Dispatcher.CheckAccess())
            Attach();
        else if (!app.Dispatcher.HasShutdownStarted && !app.Dispatcher.HasShutdownFinished)
            app.Dispatcher.BeginInvoke(Attach);
    }

    /// <summary>解绑应用退出时的 STA 线程池清理钩子</summary>
    public static void DetachExitHook()
    {
        Application? app;
        lock (HookLock)
        {
            app = _hookedApp;
            _hookedApp = null;
        }
        if (app != null)
            UnhookApp(app);
    }

    static void UnhookApp(Application app)
    {
        try
        {
            if (app.Dispatcher.CheckAccess())
                app.Exit -= ExitHandler;
            else if (!app.Dispatcher.HasShutdownStarted && !app.Dispatcher.HasShutdownFinished)
                app.Dispatcher.Invoke(() => app.Exit -= ExitHandler);
        }
        catch (Exception ex)
        {
            AppLog.Warn("IconExtract.DetachExitHook", "Failed detaching exit hook", ex);
        }
    }

    /// <summary>显式停止所有后台 STA 图标工作线程并取消队列中尚未开始的任务</summary>
    public static void StopStaPool(int waitMs = 200)
    {
        List<StaWorkItem>? cancelled = null;
        Thread[] threadsToJoin;
        lock (PoolLock)
        {
            _staPoolGeneration++;
            _currentGenWorkerCount = 0;
            if (StaQueue.Count > 0)
            {
                cancelled = new List<StaWorkItem>(StaQueue.Count);
                while (StaQueue.Count > 0)
                    cancelled.Add(StaQueue.Dequeue());
            }
            threadsToJoin = StaThreads.ToArray();
            Monitor.PulseAll(PoolLock);
        }

        if (cancelled != null)
        {
            foreach (var item in cancelled)
            {
                try { item.Cancel(); }
                catch (Exception ex) { AppLog.Warn("IconExtract.StopStaPool", "Cancel callback failed", ex); }
            }
        }

        if (waitMs > 0 && threadsToJoin.Length > 0)
        {
            var deadline = Environment.TickCount64 + waitMs;
            foreach (var t in threadsToJoin)
            {
                if (ReferenceEquals(t, Thread.CurrentThread)) continue;
                var remaining = deadline - Environment.TickCount64;
                if (remaining <= 0) break;
                try { t.Join((int)remaining); }
                catch (Exception ex) { AppLog.Warn("IconExtract.StopStaPool", "Worker join failed", ex); }
            }
        }
    }

    internal static void ResetForTests()
    {
        StopStaPool(waitMs: 500);
        DetachExitHook();
        StaIdleTimeout = DefaultStaIdleTimeout;
        ClearCache();
    }

    static bool EnqueueStaWork(Action run, Action cancel)
    {
        if (Application.Current?.Dispatcher is { HasShutdownStarted: true })
        {
            cancel();
            return false;
        }

        EnsureExitHook();

        lock (PoolLock)
        {
            StaQueue.Enqueue(new StaWorkItem(run, cancel));
            if (_staWaitingCount < StaQueue.Count && _currentGenWorkerCount < MaxStaWorkers)
            {
                var myGen = _staPoolGeneration;
                var workerId = Interlocked.Increment(ref _staWorkerSeq);
                _currentGenWorkerCount++;
                var t = new Thread(() => StaWorkerLoop(myGen))
                {
                    IsBackground = true,
                    Name = $"JeffBox-IconSTA-{workerId}",
                };
                t.SetApartmentState(ApartmentState.STA);
                StaThreads.Add(t);
                t.Start();
            }
            Monitor.Pulse(PoolLock);
        }
        return true;
    }

    static void RemoveSelfLocked(int myGen)
    {
        if (StaThreads.Remove(Thread.CurrentThread) && myGen == _staPoolGeneration && _currentGenWorkerCount > 0)
            _currentGenWorkerCount--;
    }

    static void StaWorkerLoop(int myGen)
    {
        try
        {
            while (true)
            {
                StaWorkItem item;
                lock (PoolLock)
                {
                    if (myGen != _staPoolGeneration)
                    {
                        RemoveSelfLocked(myGen);
                        return;
                    }

                    if (StaQueue.Count == 0)
                    {
                        var timeoutMs = (int)Math.Clamp(StaIdleTimeout.TotalMilliseconds, 1, int.MaxValue);
                        var deadline = Environment.TickCount64 + timeoutMs;
                        _staWaitingCount++;
                        try
                        {
                            while (StaQueue.Count == 0 && myGen == _staPoolGeneration)
                            {
                                var remaining = deadline - Environment.TickCount64;
                                if (remaining <= 0)
                                {
                                    RemoveSelfLocked(myGen);
                                    return;
                                }
                                Monitor.Wait(PoolLock, (int)Math.Min(remaining, int.MaxValue));
                            }
                        }
                        finally
                        {
                            _staWaitingCount--;
                        }

                        if (myGen != _staPoolGeneration || StaQueue.Count == 0)
                        {
                            RemoveSelfLocked(myGen);
                            return;
                        }
                    }

                    item = StaQueue.Dequeue();
                }

                try
                {
                    item.Run();
                }
                catch (Exception ex)
                {
                    AppLog.Warn("IconExtract.StaWorker", "STA icon worker unhandled exception", ex);
                }
            }
        }
        finally
        {
            lock (PoolLock)
                RemoveSelfLocked(myGen);
        }
    }

    /// <summary>在后台 STA 线程池异步提取磁贴图标；已在缓存时立即完成且零 IO。</summary>
    public static Task<BitmapSource?> GetTileIconAsync(string targetPath, string iconPath, CancellationToken ct = default)
    {
        if (TryGetTileIconCached(targetPath, iconPath, out var cached))
            return Task.FromResult(cached);

        if (ct.IsCancellationRequested)
            return Task.FromCanceled<BitmapSource?>(ct);

        var tcs = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        EnqueueStaWork(
            () =>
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
            },
            () => tcs.TrySetCanceled(ct.IsCancellationRequested ? ct : CancellationToken.None));
        return tcs.Task;
    }

    /// <summary>在后台 STA 线程池异步提取自定义图标</summary>
    public static Task<BitmapSource?> GetCustomAsync(string path, CancellationToken ct = default)
    {
        if (TryGetCustomCached(path, out var cached))
            return Task.FromResult(cached);

        if (ct.IsCancellationRequested)
            return Task.FromCanceled<BitmapSource?>(ct);

        var tcs = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        EnqueueStaWork(
            () =>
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
            },
            () => tcs.TrySetCanceled(ct.IsCancellationRequested ? ct : CancellationToken.None));
        return tcs.Task;
    }
}

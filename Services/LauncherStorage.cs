using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Windows;
using Application = System.Windows.Application;

namespace TodoApp.Services;

public class LaunchItem
{
    public string Id { get; set; } = System.Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    string _aliases = "";
    internal string[] AliasList { get; private set; } = [];
    internal string AliasInitials { get; private set; } = "";
    public string Aliases
    {
        get => _aliases;
        set
        {
            if (string.Equals(_aliases, value, StringComparison.Ordinal)) return;
            AliasList = string.IsNullOrWhiteSpace(value) ? [] : value
                .Split([',','，',';','；','\r','\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            _aliases = string.Join(", ", AliasList);
            AliasInitials = AliasList.Length == 0 ? "" : Pinyin.GetInitials(_aliases);
        }
    }
    internal string? FindAlias(string query)
    {
        if (query.Length == 0) return null;
        foreach (var alias in AliasList)
            if (alias.Equals(query,StringComparison.OrdinalIgnoreCase)) return alias;
        return null;
    }
    /// <summary>启动参数（可选）</summary>
    public string Arguments { get; set; } = "";
    /// <summary>工作目录（可选）</summary>
    public string WorkingDir { get; set; } = "";
    /// <summary>累计启动次数（用于"最常用"排序）</summary>
    public int LaunchCount { get; set; }
    public bool DockPinned { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int PinOrder { get; set; }

    /// <summary>自定义图标来源（.ico/.png/.jpg/.exe/.dll），空串 = 用目标本身的图标</summary>
    public string IconPath { get; set; } = "";
}

public class LaunchCategory
{
    public string Id { get; set; } = System.Guid.NewGuid().ToString("N");
    /// <summary>空串表示未命名（界面显示为本地化的默认名）</summary>
    public string Name { get; set; } = "";
    public List<LaunchItem> Items { get; set; } = new();
}

public class LauncherData
{
    public List<LaunchCategory> Categories { get; set; } = new();
    public List<LaunchWorkspace> Workspaces { get; set; } = [];
    /// <summary>记住上次停留的分类</summary>
    public string? SelectedCategory { get; set; }
    /// <summary>true = 按启动次数排序；false = 手动拖动排序</summary>
    public bool SortByCount { get; set; }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    // 与 Todo/AppSettings 两个上下文保持一致：camelCase、注释与尾随逗号的 tools.json 不得静默清空或误判损坏
    PropertyNameCaseInsensitive = true,
    AllowTrailingCommas = true,
    ReadCommentHandling = JsonCommentHandling.Skip)]
[JsonSerializable(typeof(LauncherData))]
[JsonSerializable(typeof(List<LaunchItem>))]
internal partial class LauncherJsonContext : JsonSerializerContext { }

/// <summary>
/// 快捷启动持久化：%APPDATA%\JeffBox\tools.json（多分类结构，兼容旧版平铺数组）。
/// 支持防抖后台写盘、退出 Flush、原子写以及损坏备份与只读保护。
/// </summary>
public static class LauncherStorage
{
    const int DebounceMs = 300;
    const int SaveFailedNotifyThrottleMs = 30_000;

    static string FilePath =>
        System.IO.Path.Combine(AppPaths.DataDir, "tools.json");

    static int _lastLoadFailed;
    static int _suppressSaveForRestore;

    /// <summary>是否处于「上次加载失败」状态：为 true 时进入只读保护，绝不覆盖磁盘损坏文件</summary>
    public static bool LastLoadFailed
    {
        get => Volatile.Read(ref _lastLoadFailed) != 0;
        private set => Volatile.Write(ref _lastLoadFailed, value ? 1 : 0);
    }

    /// <summary>备份恢复期间抑制旧内存数据写回磁盘，防止覆盖刚恢复的 tools.json</summary>
    public static bool SuppressSaveForRestore
    {
        get => Volatile.Read(ref _suppressSaveForRestore) != 0;
        set => Volatile.Write(ref _suppressSaveForRestore, value ? 1 : 0);
    }

    static long _lastSaveFailedNotifyTickMs;

    /// <summary>
    /// tools.json 写盘失败通知：同一次故障期间 30 秒内最多触发一次。
    /// 可能在防抖定时器线程触发，订阅者须自行调度回 UI 线程；订阅者自身的异常会被捕获记录，不影响写盘流程。
    /// </summary>
    public static event Action<Exception>? SaveFailed;

    static void RaiseSaveFailed(Exception ex)
    {
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastSaveFailedNotifyTickMs);
        if (last != 0 && now - last < SaveFailedNotifyThrottleMs) return;
        Interlocked.Exchange(ref _lastSaveFailedNotifyTickMs, now);

        var handler = SaveFailed;
        if (handler == null) return;
        foreach (Delegate d in handler.GetInvocationList())
        {
            try { ((Action<Exception>)d)(ex); }
            catch (Exception hookEx) { AppLog.Warn("LauncherStorage.SaveFailed", "SaveFailed 订阅者抛出异常", hookEx); }
        }
    }

    static readonly object PendingLock = new();
    static readonly object WriteLock = new();
    static readonly object HookLock = new();
    static readonly ExitEventHandler ExitHandler = OnApplicationExit;
    static System.Threading.Timer? _debounceTimer;
    static LauncherData? _pendingData;
    static string? _pendingPath;
    static Application? _hookedApp;
    static int _retryCount;
    static long _revision;

    internal static bool HasPendingChanges
    {
        get { lock (PendingLock) return _pendingData != null; }
    }

    internal static bool IsExitHooked
    {
        get { lock (HookLock) return _hookedApp != null; }
    }

    internal static bool HasDebounceTimerForTests
    {
        get { lock (PendingLock) return _debounceTimer != null; }
    }

    static void OnApplicationExit(object? sender, ExitEventArgs e)
    {
        Flush();
        DetachExitHook();
    }

    /// <summary>确保在 UI 线程注册应用退出时的自动 Flush 兜底</summary>
    public static void EnsureExitHook()
    {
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
            app.Dispatcher.Invoke(Attach);
    }

    /// <summary>解绑应用退出时的自动 Flush 钩子</summary>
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
            AppLog.Warn("LauncherStorage.DetachExitHook", "Failed detaching exit hook", ex);
        }
    }

    public static LauncherData Load()
    {
        LastLoadFailed = false;
        var path = FilePath;
        if (!File.Exists(path)) return NewData();

        string raw;
        try
        {
            raw = AtomicFile.ReadAllTextWithRetry(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return NewData();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 重试后仍无法读取（如被独占锁定/无权限）：进入只读保护，不误标为 .corrupt
            LastLoadFailed = true;
            AppLog.Error("LauncherStorage.Load", ex, $"Failed to read {path} after retries");
            return NewData();
        }
        catch (Exception ex)
        {
            LastLoadFailed = true;
            AppLog.Error("LauncherStorage.Load", ex, $"Unexpected read error for {path}");
            return NewData();
        }

        try
        {
            var trimmed = raw.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            if (trimmed.Length == 0)
                throw new JsonException("tools.json is empty");

            using var doc = JsonDocument.Parse(raw, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });

            // 旧版格式：平铺数组 [ {Name,Path}, ... ] → 迁移进默认分类（支持前置注释）
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                var legacy = JsonSerializer.Deserialize(raw, LauncherJsonContext.Default.ListLaunchItem)
                             ?? throw new JsonException("Null legacy launcher list");
                legacy.RemoveAll(i => i == null);
                foreach (var item in legacy) NormalizeItem(item);
                var converted = new LauncherData
                {
                    Categories = { new LaunchCategory { Name = "", Items = legacy } },
                };
                LaunchCatalog.NormalizePins(converted);
                return converted;
            }

            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new JsonException("tools.json root must be a JSON object or array");

            var data = JsonSerializer.Deserialize(raw, LauncherJsonContext.Default.LauncherData)
                       ?? throw new JsonException("Null LauncherData");
            data.Categories ??= new List<LaunchCategory>();
            data.Categories.RemoveAll(c => c == null);
            if (data.Categories.Count == 0)
                data.Categories.Add(new LaunchCategory { Name = "" });

            foreach (var c in data.Categories)
            {
                if (string.IsNullOrEmpty(c.Id)) c.Id = System.Guid.NewGuid().ToString("N");
                c.Name ??= "";
                c.Items ??= new List<LaunchItem>();
                c.Items.RemoveAll(i => i == null);
                foreach (var item in c.Items) NormalizeItem(item);
            }
            LaunchWorkspace.Normalize(data);
            LaunchCatalog.NormalizePins(data);
            return data;
        }
        catch (Exception ex)
        {
            // 文件存在且已读出内容但解析失败：备份原文件为 .corrupt-<时间戳>（保留最新 5 份），进入只读保护，绝不覆盖坏文件
            LastLoadFailed = true;
            AppLog.Error("LauncherStorage.Load", ex, $"Corrupt launcher data: {path}");
            CorruptBackups.Backup(path);
            return NewData();
        }
    }

    static void NormalizeItem(LaunchItem item)
    {
        if (!item.DockPinned) item.PinOrder = 0;
        if (string.IsNullOrEmpty(item.Id)) item.Id = System.Guid.NewGuid().ToString("N");
        item.Name ??= "";
        item.Path ??= "";
        item.Arguments ??= "";
        item.WorkingDir ??= "";
        item.IconPath ??= "";
    }

    static LauncherData NewData() =>
        new() { Categories = { new LaunchCategory { Name = "" } } };

    /// <summary>防抖后台写盘（约 300ms 合并频繁变更，不阻塞 UI 线程）</summary>
    public static void ScheduleSave(LauncherData data)
    {
        if (LastLoadFailed || SuppressSaveForRestore) return;
        var snapshot = CloneData(data);
        var targetPath = FilePath;
        lock (PendingLock)
        {
            if (LastLoadFailed || SuppressSaveForRestore) return;
            _revision++;
            _retryCount = 0;
            _pendingData = snapshot;
            _pendingPath = targetPath;
            _debounceTimer ??= new System.Threading.Timer(_ => TryFlush(), null, Timeout.Infinite, Timeout.Infinite);
            _debounceTimer.Change(DebounceMs, Timeout.Infinite);
        }
    }

    /// <summary>立即同步刷出所有待写数据（退出或测试时调用）</summary>
    public static void Flush() => TryFlush();

    /// <summary>取消待写的防抖数据并等待在途写入结束（备份恢复覆盖前调用，避免旧数据反手覆写）</summary>
    public static void CancelPendingSave()
    {
        lock (WriteLock)
        {
            lock (PendingLock)
            {
                DisposeTimerLocked();
                _pendingData = null;
                _pendingPath = null;
                _revision++;
                _retryCount = 0;
            }
        }
    }

    /// <summary>同步原子保存（用于显式立即落盘场景）</summary>
    public static void Save(LauncherData data)
    {
        if (LastLoadFailed || SuppressSaveForRestore) return;
        ScheduleSave(data);
        TryFlush();
    }

    internal static SaveResult TryFlush()
    {
        lock (WriteLock)
        {
            while (true)
            {
                LauncherData snapshot;
                string path;
                long revision;
                lock (PendingLock)
                {
                    if (LastLoadFailed || SuppressSaveForRestore) return SaveResult.Protected;
                    if (_pendingData == null || _pendingPath == null)
                        return new(SaveOutcome.Unchanged, _revision);
                    DisposeTimerLocked();
                    snapshot = _pendingData;
                    path = _pendingPath;
                    revision = _revision;
                }

                try
                {
                    var json = JsonSerializer.Serialize(snapshot, LauncherJsonContext.Default.LauncherData);
                    AtomicFile.WriteAllText(path, json);
                }
                catch (Exception ex)
                {
                    AppLog.Error("LauncherStorage.Save", ex, path);
                    lock (PendingLock)
                    {
                        if (_revision == revision && ++_retryCount <= 3)
                            _debounceTimer = new System.Threading.Timer(_ => TryFlush(), null,
                                500 << (_retryCount - 1), Timeout.Infinite);
                    }
                    RaiseSaveFailed(ex);
                    return new(SaveOutcome.Failed, revision);
                }
                DataChanges.Record(Path.GetDirectoryName(path)!);
                lock (PendingLock)
                {
                    if (_revision != revision) continue;
                    _pendingData = null;
                    _pendingPath = null;
                    _retryCount = 0;
                    return new(SaveOutcome.Saved, revision);
                }
            }
        }
    }

    static void DisposeTimerLocked()
    {
        _debounceTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        _debounceTimer?.Dispose();
        _debounceTimer = null;
    }

    internal static void ResetForTests()
    {
        CancelPendingSave();
        DetachExitHook();
        LastLoadFailed = false;
        SuppressSaveForRestore = false;
        Volatile.Write(ref _lastSaveFailedNotifyTickMs, 0);
    }

    internal static LauncherData CloneData(LauncherData src)
    {
        var copy = new LauncherData
        {
            SelectedCategory = src.SelectedCategory,
            Workspaces = src.Workspaces.Select(w => w.Copy()).ToList(),
            SortByCount = src.SortByCount,
            Categories = new List<LaunchCategory>(src.Categories.Count),
        };
        foreach (var cat in src.Categories)
        {
            var catCopy = new LaunchCategory
            {
                Id = cat.Id,
                Name = cat.Name,
                Items = new List<LaunchItem>(cat.Items.Count),
            };
            foreach (var it in cat.Items)
            {
                catCopy.Items.Add(new LaunchItem
                {
                    Id = it.Id,
                    Name = it.Name,
                    Path = it.Path,
                    Aliases = it.Aliases,
                    Arguments = it.Arguments,
                    WorkingDir = it.WorkingDir,
                    LaunchCount = it.LaunchCount,
                    DockPinned = it.DockPinned,
                    PinOrder = it.PinOrder,
                    IconPath = it.IconPath,
                });
            }
            copy.Categories.Add(catCopy);
        }
        return copy;
    }
}

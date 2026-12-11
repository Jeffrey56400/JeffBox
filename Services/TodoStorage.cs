using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using TodoApp.Models;

namespace TodoApp.Services;

/// <summary>JSON 文件持久化，保存在 %APPDATA%\JeffBox\todos.json（树形结构，含旧数据迁移）</summary>
public static class TodoStorage
{
    const int DefaultDebounceMs = 300;
    const int DefaultIdleExitMs = 5000;
    const int SaveFailedNotifyThrottleMs = 30_000;
    internal static int DebounceMs = DefaultDebounceMs;
    internal static int IdleExitMs = DefaultIdleExitMs;

    static string Dir => AppPaths.DataDir;
    static string FilePath => Path.Combine(Dir, "todos.json");

    static int _lastLoadFailed;
    static int _suppressSaveForRestore;

    /// <summary>是否处于「上次加载失败」状态：为 true 时禁止孤儿清理与覆盖保存，保护用户数据</summary>
    public static bool LastLoadFailed
    {
        get => Volatile.Read(ref _lastLoadFailed) != 0;
        private set => Volatile.Write(ref _lastLoadFailed, value ? 1 : 0);
    }

    /// <summary>备份恢复期间抑制旧内存数据写回磁盘，防止覆盖刚恢复的备份文件</summary>
    public static bool SuppressSaveForRestore
    {
        get => Volatile.Read(ref _suppressSaveForRestore) != 0;
        set => Volatile.Write(ref _suppressSaveForRestore, value ? 1 : 0);
    }

    /// <summary>最近一次因 JSON 损坏产生的 .corrupt 备份路径</summary>
    public static string? LastLoadBackupPath { get; private set; }

    static long _lastSaveFailedNotifyTickMs;

    /// <summary>
    /// todos.json 写盘失败通知：同一次故障期间 30 秒内最多触发一次。
    /// 可能在后台写线程触发，订阅者须自行调度回 UI 线程；订阅者自身的异常会被捕获记录，不影响写盘流程。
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
            catch (Exception hookEx) { AppLog.Warn("TodoStorage.SaveFailed", "SaveFailed 订阅者抛出异常", hookEx); }
        }
    }

    static readonly object QueueLock = new();
    static Thread? _writerThread;
    static Func<IReadOnlyList<TodoItem>>? _pendingSnapshot;
    static string? _pendingDir;
    static Dispatcher? _pendingDispatcher;
    static long _scheduledSeq;
    static long _dispatchedSeq;
    static long _dueTickMs;
    static (string Json, string Dir, long Seq)? _readyPayload;
    static bool _pendingNeedsUiFlushOnly;
    static bool _writing;

    internal static bool IsWriterThreadAlive
    {
        get
        {
            lock (QueueLock)
                return _writerThread is { IsAlive: true };
        }
    }

    public static List<TodoItem> Load()
    {
        LastLoadFailed = false;
        SuppressSaveForRestore = false;
        LastLoadBackupPath = null;
        var path = FilePath;

        if (!File.Exists(path))
            return new List<TodoItem>();

        string json;
        try
        {
            json = AtomicFile.ReadAllTextWithRetry(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new List<TodoItem>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 重试后仍无法读取（如被独占锁定/无权限）：进入只读保护但不误标为 .corrupt
            LastLoadFailed = true;
            AppLog.Error("TodoStorage.Load", ex, $"Failed to read {path} after retries");
            return new List<TodoItem>();
        }
        catch (Exception ex)
        {
            LastLoadFailed = true;
            AppLog.Error("TodoStorage.Load", ex, $"Unexpected read error for {path}");
            return new List<TodoItem>();
        }

        try
        {
            var items = JsonSerializer.Deserialize(json, TodoJsonContext.Default.ListTodoItem)
                        ?? new List<TodoItem>();
            items.RemoveAll(i => i == null);
            foreach (var item in items)
                NormalizeAndMigrate(item);
            return items;
        }
        catch (Exception ex)
        {
            // 文件存在且成功读出内容但 JSON 解析失败：确认为损坏，备份原文件并进入只读保护
            LastLoadFailed = true;
            BackupCorruptFile(path, ex);
            return new List<TodoItem>();
        }
    }

    static void BackupCorruptFile(string path, Exception ex)
    {
        var backup = CorruptBackups.Backup(path);
        LastLoadBackupPath = backup;
        AppLog.Error("TodoStorage.Load", ex,
            backup != null ? $"Corrupt todos.json backed up to {backup}" : $"Corrupt todos.json at {path}");
    }

    /// <summary>归一化空/缺省字段并把 v2.0 扁平 SubTasks 迁移为 Children 树（递归处理所有层级）</summary>
    static void NormalizeAndMigrate(TodoItem item)
    {
        if (item.Id == Guid.Empty) item.Id = Guid.NewGuid();
        item.Text ??= "";
        item.Details ??= "";
        item.Children ??= new List<TodoItem>();
        item.Children.RemoveAll(c => c == null);

        if (item.SubTasks is { Count: > 0 })
        {
            foreach (var sub in item.SubTasks)
            {
                if (sub == null) continue;
                item.Children.Add(new TodoItem
                {
                    Id = sub.Id == Guid.Empty ? Guid.NewGuid() : sub.Id,
                    Text = sub.Text ?? "",
                    IsDone = sub.IsDone,
                    CreatedAt = item.CreatedAt,
                });
            }
        }
        item.SubTasks = null;

        foreach (var child in item.Children)
            NormalizeAndMigrate(child);
    }

    /// <summary>
    /// 防抖异步保存（默认 300ms）：连续编辑只保留最后一次调度并在单线程串行队列中原子落盘。
    /// 若从 WPF Dispatcher 线程调用，触发保存时会在原 Dispatcher 线程采集快照，再由后台线程写盘；
    /// 退出前请调用 <see cref="Flush"/> 确保最新改动同步落盘。
    /// </summary>
    public static void ScheduleSave(Func<IReadOnlyList<TodoItem>> snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (LastLoadFailed || SuppressSaveForRestore) return;

        var dir = Dir;
        var dispatcher = Dispatcher.FromThread(Thread.CurrentThread);
        var delayMs = Math.Max(0, DebounceMs);

        lock (QueueLock)
        {
            if (LastLoadFailed || SuppressSaveForRestore) return;
            EnsureWriterThreadStarted();
            _pendingSnapshot = snapshot;
            _pendingDir = dir;
            _pendingDispatcher = dispatcher;
            _pendingNeedsUiFlushOnly = false;
            _scheduledSeq++;
            _dueTickMs = Environment.TickCount64 + delayMs;
            Monitor.PulseAll(QueueLock);
        }
    }

    /// <summary>
    /// 同步刷盘：等待正在进行的后台写入完成，并将所有尚未写入的防抖任务立即同步落盘。
    /// 适用于窗口关闭 / 进程退出 / 备份导入前。
    /// </summary>
    public static void Flush()
    {
        while (true)
        {
            string? readyJson = null;
            string? readyDir = null;
            Func<IReadOnlyList<TodoItem>>? snapshot = null;
            string? snapshotDir = null;

            lock (QueueLock)
            {
                while (_writing)
                    Monitor.Wait(QueueLock);

                if (LastLoadFailed || SuppressSaveForRestore)
                {
                    ClearPendingLocked();
                    return;
                }

                if (_readyPayload is { } ready)
                {
                    _readyPayload = null;
                    _writing = true;
                    readyJson = ready.Json;
                    readyDir = ready.Dir;
                }
                else if (_pendingSnapshot != null)
                {
                    if (_pendingDispatcher != null &&
                        !ReferenceEquals(_pendingDispatcher.Thread, Thread.CurrentThread))
                    {
                        if (_pendingDispatcher.HasShutdownStarted || _pendingDispatcher.HasShutdownFinished)
                            ClearPendingLocked();
                        return;
                    }

                    snapshot = _pendingSnapshot;
                    snapshotDir = _pendingDir;
                    _pendingSnapshot = null;
                    _pendingDir = null;
                    _pendingDispatcher = null;
                    _pendingNeedsUiFlushOnly = false;
                    _dispatchedSeq = 0;
                    _writing = true;
                }
                else
                {
                    return;
                }
            }

            try
            {
                if (readyJson != null && readyDir != null)
                {
                    WriteJsonToDisk(readyDir, readyJson);
                }
                else if (snapshot != null && snapshotDir != null && !LastLoadFailed && !SuppressSaveForRestore)
                {
                    var items = snapshot();
                    var json = SerializeItems(items);
                    WriteJsonToDisk(snapshotDir, json);
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("TodoStorage.Flush", ex);
                RaiseSaveFailed(ex);
            }
            finally
            {
                lock (QueueLock)
                {
                    _writing = false;
                    Monitor.PulseAll(QueueLock);
                }
            }
        }
    }

    /// <summary>
    /// 丢弃尚未落盘的防抖保存任务，并等待正在进行的后台写入结束。
    /// 适用于备份导入恢复期间，防止旧实例的防抖保存覆盖刚恢复的备份文件。
    /// </summary>
    public static void CancelPendingSave()
    {
        lock (QueueLock)
        {
            while (_writing)
                Monitor.Wait(QueueLock);
            ClearPendingLocked();
            _scheduledSeq++;
            Monitor.PulseAll(QueueLock);
        }
    }

    /// <summary>立即同步序列化并原子写盘（与异步防抖队列共享同一串行写入锁）</summary>
    public static void Save(IEnumerable<TodoItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (LastLoadFailed || SuppressSaveForRestore) return;

        var dir = Dir;
        string json;
        try
        {
            var list = items as IReadOnlyList<TodoItem> ?? items.ToList();
            json = SerializeItems(list);
        }
        catch (Exception ex)
        {
            AppLog.Error("TodoStorage.Save", ex, $"Failed to serialize todos.json in {dir}");
            RaiseSaveFailed(ex);
            return;
        }

        lock (QueueLock)
        {
            while (_writing)
                Monitor.Wait(QueueLock);

            if (LastLoadFailed || SuppressSaveForRestore)
            {
                ClearPendingLocked();
                return;
            }

            // 同步保存已包含最新数据，作废之前排队中的防抖快照
            ClearPendingLocked();
            _scheduledSeq++;
            _writing = true;
        }

        try
        {
            WriteJsonToDisk(dir, json);
        }
        finally
        {
            lock (QueueLock)
            {
                _writing = false;
                Monitor.PulseAll(QueueLock);
            }
        }
    }

    static void EnsureWriterThreadStarted()
    {
        if (_writerThread is { IsAlive: true }) return;
        _writerThread = new Thread(WriterLoop)
        {
            IsBackground = true,
            Name = "JeffBox.TodoStorage.Writer",
        };
        _writerThread.Start();
    }

    static void WriterLoop()
    {
        while (true)
        {
            string? readyJson = null;
            string? readyDir = null;
            Func<IReadOnlyList<TodoItem>>? snapshot = null;
            string? snapshotDir = null;
            Dispatcher? dispatcher = null;
            long dispatchSeq = 0;

            lock (QueueLock)
            {
                var idleSinceTickMs = Environment.TickCount64;
                while (true)
                {
                    if (LastLoadFailed || SuppressSaveForRestore)
                        ClearPendingLocked();

                    if (_writing)
                    {
                        Monitor.Wait(QueueLock);
                        idleSinceTickMs = Environment.TickCount64;
                        continue;
                    }

                    if (_readyPayload is { } ready)
                    {
                        _readyPayload = null;
                        _writing = true;
                        readyJson = ready.Json;
                        readyDir = ready.Dir;
                        break;
                    }

                    if (_pendingSnapshot != null && !_pendingNeedsUiFlushOnly)
                    {
                        var remaining = _dueTickMs - Environment.TickCount64;
                        if (remaining > 0)
                        {
                            Monitor.Wait(QueueLock, (int)Math.Min(remaining, int.MaxValue));
                            idleSinceTickMs = Environment.TickCount64;
                            continue;
                        }

                        if (_pendingDispatcher != null)
                        {
                            if (_pendingDispatcher.HasShutdownStarted || _pendingDispatcher.HasShutdownFinished)
                            {
                                // Dispatcher 正在关闭：绝不在后台线程调用 snapshot()，由 UI 线程 Flush 负责或跳过
                                _pendingNeedsUiFlushOnly = true;
                                _dispatchedSeq = 0;
                                idleSinceTickMs = Environment.TickCount64;
                                continue;
                            }

                            if (_dispatchedSeq != _scheduledSeq)
                            {
                                _dispatchedSeq = _scheduledSeq;
                                dispatcher = _pendingDispatcher;
                                dispatchSeq = _scheduledSeq;
                                break;
                            }
                        }
                        else
                        {
                            // 非 Dispatcher 线程调度的快照可直接由后台线程采集落盘
                            snapshot = _pendingSnapshot;
                            snapshotDir = _pendingDir;
                            _pendingSnapshot = null;
                            _pendingDir = null;
                            _pendingDispatcher = null;
                            _pendingNeedsUiFlushOnly = false;
                            _dispatchedSeq = 0;
                            _writing = true;
                            break;
                        }
                    }

                    // 空闲或仅待 UI 线程收尾时：超时后退出 Writer 线程，下次保存按需重建
                    var idleTimeout = Math.Max(50, IdleExitMs);
                    var waitMs = idleTimeout - (Environment.TickCount64 - idleSinceTickMs);
                    if (waitMs <= 0)
                    {
                        if (ReferenceEquals(_writerThread, Thread.CurrentThread))
                            _writerThread = null;
                        Monitor.PulseAll(QueueLock);
                        return;
                    }

                    Monitor.Wait(QueueLock, (int)Math.Min(waitMs, int.MaxValue));
                }
            }

            if (dispatcher != null)
            {
                try
                {
                    var op = dispatcher.BeginInvoke(() => CaptureSnapshotFromDispatcher(dispatchSeq));
                    op.Aborted += (_, _) => MarkPendingDispatcherShuttingDown(dispatchSeq);
                    if (op.Status == DispatcherOperationStatus.Aborted)
                        MarkPendingDispatcherShuttingDown(dispatchSeq);
                }
                catch
                {
                    MarkPendingDispatcherShuttingDown(dispatchSeq);
                }
                continue;
            }

            try
            {
                if (readyJson != null && readyDir != null)
                {
                    WriteJsonToDisk(readyDir, readyJson);
                }
                else if (snapshot != null && snapshotDir != null && !LastLoadFailed && !SuppressSaveForRestore)
                {
                    var items = snapshot();
                    var json = SerializeItems(items);
                    WriteJsonToDisk(snapshotDir, json);
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("TodoStorage.WriterLoop", ex);
                RaiseSaveFailed(ex);
            }
            finally
            {
                lock (QueueLock)
                {
                    _writing = false;
                    Monitor.PulseAll(QueueLock);
                }
            }
        }
    }

    static void MarkPendingDispatcherShuttingDown(long seq)
    {
        lock (QueueLock)
        {
            if (_dispatchedSeq == seq)
            {
                _dispatchedSeq = 0;
                _pendingNeedsUiFlushOnly = true;
                Monitor.PulseAll(QueueLock);
            }
        }
    }

    static void CaptureSnapshotFromDispatcher(long seq)
    {
        Func<IReadOnlyList<TodoItem>>? snapshot;
        string? dir;

        lock (QueueLock)
        {
            if (_pendingSnapshot == null || _scheduledSeq != seq || LastLoadFailed || SuppressSaveForRestore)
                return;

            snapshot = _pendingSnapshot;
            dir = _pendingDir;
            _pendingSnapshot = null;
            _pendingDir = null;
            _pendingDispatcher = null;
            _pendingNeedsUiFlushOnly = false;
            _dispatchedSeq = 0;
        }

        try
        {
            var items = snapshot();
            var json = SerializeItems(items);
            lock (QueueLock)
            {
                // 若在序列化期间未产生更新的调度且未失败，提交给后台线程落盘
                if (_scheduledSeq == seq && !LastLoadFailed && !SuppressSaveForRestore && dir != null)
                {
                    _readyPayload = (json, dir, seq);
                    EnsureWriterThreadStarted();
                    Monitor.PulseAll(QueueLock);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("TodoStorage.Snapshot", ex);
            RaiseSaveFailed(ex);
        }
    }

    static void ClearPendingLocked()
    {
        _pendingSnapshot = null;
        _pendingDir = null;
        _pendingDispatcher = null;
        _pendingNeedsUiFlushOnly = false;
        _readyPayload = null;
        _dispatchedSeq = 0;
    }

    static string SerializeItems(IReadOnlyList<TodoItem> items) =>
        JsonSerializer.Serialize(items, TodoJsonContext.Default.IReadOnlyListTodoItem);

    static void WriteJsonToDisk(string dir, string json)
    {
        try
        {
            Directory.CreateDirectory(dir);
            AtomicFile.WriteAllText(Path.Combine(dir, "todos.json"), json);
        }
        catch (Exception ex)
        {
            AppLog.Error("TodoStorage.Save", ex, $"Failed to write todos.json in {dir}");
            RaiseSaveFailed(ex);
        }
    }

    internal static void ResetForTests()
    {
        Flush();
        lock (QueueLock)
        {
            ClearPendingLocked();
            DebounceMs = DefaultDebounceMs;
            IdleExitMs = DefaultIdleExitMs;
        }
        LastLoadFailed = false;
        SuppressSaveForRestore = false;
        LastLoadBackupPath = null;
        Volatile.Write(ref _lastSaveFailedNotifyTickMs, 0);
    }
}

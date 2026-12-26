namespace TodoApp.Services;

/// <summary>Coalesces startup, wake, first-save and calendar-day triggers for a resident process.</summary>
internal sealed class DailyBackupScheduler : IDisposable
{
    readonly object _sync = new();
    readonly string _directory = AppPaths.DataDir;
    readonly TimeProvider _clock;
    readonly ITimer _timer;
    bool _running;
    bool _queued;
    bool _disposed;
    DateTime _lastSavedDay;
    DateTime _next;

    internal DailyBackupScheduler(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _timer = _clock.CreateTimer(_ => Run(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        DataChanges.Committed += OnCommitted;
        Schedule(TimeSpan.FromSeconds(10));
    }

    void OnCommitted(string directory)
    {
        if (!string.Equals(directory, _directory, StringComparison.OrdinalIgnoreCase)) return;
        lock (_sync)
        {
            if (_lastSavedDay != Now.Date) Schedule(TimeSpan.FromSeconds(10));
        }
    }

    DateTime Now => _clock.GetLocalNow().DateTime;

    internal void Resume()
    {
        lock (_sync)
        {
            _next = default;
            Schedule(TimeSpan.FromSeconds(2));
        }
    }

    void Schedule(TimeSpan delay)
    {
        lock (_sync)
        {
            if (_disposed) return;
            if (_running) { _queued = true; return; }
            var due = Now + delay;
            if (_next != default && _next <= due) return;
            _next = due;
            _timer.Change(delay, Timeout.InfiniteTimeSpan);
        }
    }

    internal bool Run()
    {
        lock (_sync)
        {
            if (_disposed || _running || !string.Equals(AppPaths.DataDir, _directory, StringComparison.OrdinalIgnoreCase))
                return false;
            _running = true;
            _next = default;
        }
        bool saved = false;
        var now = Now;
        try
        {
            saved = DataBackup.TryCreateDailyAutoBackup(DataBackup.DefaultAutoBackupRetainCount, now, out _);
            return saved;
        }
        catch (Exception ex)
        {
            AppLog.Warn("DailyBackup", "Daily backup failed", ex);
            return false;
        }
        finally
        {
            lock (_sync)
            {
                _running = false;
                if (saved) _lastSavedDay = now.Date;
                var current = Now;
                var midnight = current.Date.AddDays(1).AddSeconds(2) - current;
                var next = _queued ? TimeSpan.FromSeconds(10) : TimeSpan.FromMinutes(30);
                _queued = false;
                Schedule(midnight < next ? midnight : next);
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            DataChanges.Committed -= OnCommitted;
            _timer.Dispose();
        }
    }
}

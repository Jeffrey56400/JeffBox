using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using TodoApp.Services;
using TodoApp.Views;

namespace TodoApp;

public partial class MainWindow
{
    [DllImport("kernel32.dll")]
    static extern uint SetThreadExecutionState(uint flags);
    internal ObservableCollection<OutputWatcher> Observers { get; } = [];
    int _keepAwake;
    internal bool Presenting { get; private set; }

    internal async Task<Process?> LaunchForMonitor(string id, string name)
    {
        var view = EnsureLaunchView();
        var tiles = view.AllShortcuts().Where(t => t.Item.Id == id && t.Item.Name == name).Take(2).ToArray();
        if (tiles.Length != 1) throw new InvalidOperationException(Loc.Get("Actions.Stale"));
        Process? process = null;
        if (!await view.StartObservedAsync(tiles[0], p => process = p))
        {
            process?.Dispose();
            throw new InvalidOperationException(Loc.Get("Actions.Failed"));
        }
        return process;
    }

    internal string? LaunchPreview(string id, string name) =>
        EnsureLaunchView().AllShortcuts().SingleOrDefault(t => t.Item.Id == id && t.Item.Name == name)?.TargetSummary;

    internal OutputWatcher StartObservation(WatchTarget target, WatchBaseline baseline, Process? process)
    {
        if (!CanCapture || Observers.Count(w => w.Active) >= 12)
        {
            process?.Dispose();
            throw new InvalidOperationException(Loc.Get("Actions.Failed"));
        }
        while (Observers.Count >= 40)
        {
            var done = Observers.LastOrDefault(w => !w.Active);
            if (done == null) break;
            Observers.Remove(done);
        }
        var watch = new OutputWatcher(target);
        Observers.Insert(0, watch);
        _ = MonitorAsync(watch, process, baseline);
        return watch;
    }

    async Task MonitorAsync(OutputWatcher watch, Process? process, WatchBaseline baseline)
    {
        bool hold = watch.Target.Hold && !AppPaths.IsSandbox;
        if (hold && _keepAwake == 0 && SetThreadExecutionState(0x80000001) == 0)
        {
            hold = false;
            ShowTrayWarning(ToolFiles.T("无法请求临时防休眠。", "Keep-awake request failed."));
        }
        if (hold) _keepAwake++;
        try { await watch.Observe(process, baseline); }
        finally
        {
            if (hold && _keepAwake > 0 && --_keepAwake == 0) SetThreadExecutionState(0x80000000);
        }
        if (!CanCapture || !watch.Target.Notify || watch.Muted || watch.State == WatchState.Cancelled) return;
        if (Presenting) { _completedDuringShow++; return; }
        if (!AppPaths.IsSandbox)
            ShowTrayInfo(Loc.Get("Kit.ToolWatch"), watch.Title + " · " + watch.Status, () => OpenToolbox("Watch",new ToolInput(Source:"watch",Title:watch.Id.ToString("N"))));
    }

    partial void StopUtilityTasks()
    {
        foreach (var watcher in Observers) watcher.Stop();
        if (_keepAwake > 0) { _keepAwake = 0; SetThreadExecutionState(0x80000000); }
    }
}

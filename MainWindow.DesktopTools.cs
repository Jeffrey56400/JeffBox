using System.Windows;
using TodoApp.Services;
using TodoApp.Views;

namespace TodoApp;

public partial class MainWindow
{
    internal List<ReferenceWindow> Pins { get; } = [];
    PresentationBar? _presenter;
    (string Title, string Detail)? _presentationWarning;
    int _completedDuringShow;
    readonly List<Window> _presentationHidden = [];

    internal void AddReference(ReferenceWindow pin)
    {
        if (!CanCapture || Presenting || Pins.Count >= 12)
            throw new System.IO.InvalidDataException(ToolFiles.T("最多同时打开 12 张贴窗。", "Up to 12 references can be open."));
        int shift = Pins.Count % 7 * 21;
        pin.Closed += (_, _) => Pins.Remove(pin);
        pin.Loaded += (_, _) => { pin.Left += shift; pin.Top += shift; };
        Pins.Add(pin);
        try { pin.Show(); } catch { Pins.Remove(pin); throw; }
    }

    void UnlockPins()
    {
        if (Presenting) return;
        foreach (var pin in Pins.ToArray())
        {
            pin.SetPass(false);
            if (!pin.IsVisible) pin.Show();
            if (pin.WindowState == WindowState.Minimized) pin.WindowState = WindowState.Normal;
        }
    }

    internal void StartPresentation(int minutes, int mode)
    {
        if (!CanCapture || Presenting || minutes is < 1 or > 360) return;
        var bar = new PresentationBar(minutes, mode);
        _presenter = bar;
        Presenting = true;
        UpdateTrayText();
        bar.Closed += (_, _) => EndPresentation();
        try
        {
            if (_reminderShowing && _bannerVm is { } task && !_pendingReminders.Contains(task)) _pendingReminders.Enqueue(task);
            _bannerTimer.Stop(); _trayReminderTimer.Stop(); _bannerGen++;
            _reminderShowing = false; _bannerVm = null;
            BannerHost.Visibility = Visibility.Collapsed;
            _trayBalloonClick = null; _trayBalloonIsReminder = false;
            Window?[] personal = [this, _toolbox, _focusBar, _activityWindow, _capture, _hwMonitorWindow, _activePalette, _inbox, _dropWindow, .. Pins];
            foreach (var win in personal.OfType<Window>().Where(w => w.IsVisible))
            {
                _presentationHidden.Add(win);
                win.Hide();
            }
            bar.Show();
        }
        catch { EndPresentation(); throw; }
    }

    internal void StopPresentation() => _presenter?.Close();
    void EndPresentation()
    {
        Presenting = false; _presenter = null;
        if (CanCapture && !Dispatcher.HasShutdownStarted)
        {
            foreach (var window in _presentationHidden.ToList())
                if (!window.IsVisible && window.IsLoaded) window.Show();
            UpdateTrayText();
            if (_openFileQueue.Count > 0 && !_drainingOpenQueue) _ = DrainOpenQueueAsync();
            if (_presentationWarning is { } warning) ShowTrayWarning(warning.Title, warning.Detail);
            if (_completedDuringShow > 0)
            {
                string summary = ToolFiles.T($"演示期间有 {_completedDuringShow} 项观察结束。请查看「长任务提醒」。",
                    $"{_completedDuringShow} watchers finished during the presentation. Check Task watcher.");
                _toolbox?.Report(summary);
                if (_presentationWarning == null && !AppPaths.IsSandbox)
                    ShowTrayInfo(Loc.Get("Kit.ToolWatch"), summary, () => OpenToolbox("Watch"));
            }
            _presentationWarning = null;
            _completedDuringShow = 0;
            PresentNextReminder();
        }
        _presentationHidden.Clear();
    }

    partial void StopDesktopTools()
    {
        _presentationHidden.Clear();
        StopPresentation();
        foreach (var pin in Pins.ToArray()) pin.Close();
    }
}

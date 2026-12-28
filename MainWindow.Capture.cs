using System.Windows;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace TodoApp;

public partial class MainWindow
{
    CaptureWindow? _capture;

    internal bool CanCapture => !_shutdown.IsClosingCommitted && !_suppressSaveOnClose &&
                                 !_saveSuppressedByRestore && !TodoStorage.SuppressSaveForRestore;

    void ThemeFlip_Click(object sender, RoutedEventArgs e) => SwitchTheme(Theme.IsDark ? Theme.Light : Theme.Dark);
    void Capture_Click(object sender, RoutedEventArgs e) => OpenCapture();

    void OpenCapture()
    {
        if (Presenting) return;
        if (!CanCapture || !IsEnabled || ThemeDialog.IsOpen) return;
        if (_capture == null)
        {
            var capture = _capture = new CaptureWindow(this);
            capture.Closed += (_, _) => _capture = null;
            capture.Show();
        }
        if (_capture.WindowState == WindowState.Minimized) _capture.WindowState = WindowState.Normal;
        _capture.Activate();
    }

    internal bool SaveCapturedTask(string raw, EntryChoice choice = EntryChoice.Auto)
    {
        if (!CanCapture || TodoStorage.LastLoadFailed || _suppressSave) return false;
        var lines = raw.Trim().Split(['\r', '\n'], 2);
        var now = DateTime.Now;
        var title = lines[0].Trim();
        var vm = CreateParsedTask(title, lines.Length > 1 ? lines[1].Trim() : "", null, EntryPlan.Parse(title, now, now.Date, choice));
        Attach(vm);
        _all.Insert(0, vm);
        ScheduleTodoSave();
        if (!TodoStorage.TryFlush().Success)
        {
            Detach(vm);
            _all.Remove(vm);
            ScheduleTodoSave();
            return false;
        }
        ApplyFilter();
        RescheduleReminderTimer();
        return true;
    }
}

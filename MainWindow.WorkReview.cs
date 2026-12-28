using System.Windows;
using TodoApp.Services;
using TodoApp.Views;

namespace TodoApp;

public partial class MainWindow
{
    FocusEntry? _activeEntry;

    void BeginFocusEntry(DateTimeOffset now)
    {
        if (!_settings.FocusLogEnabled || !CanCapture || _focusClock.Deadline is not { } end || now >= end) return;
        try
        {
            var projects = _launchView?.Data.Workspaces ?? LauncherStorage.Load().Workspaces;
            var id = FocusHistory.WorkspaceFor(_timedTask?.Item, projects, _settings.SmartLists, _activeProject);
            _activeEntry = new(now.ToLocalTime(), end, _focusClock.TaskId, id);
        }
        catch (Exception ex) { ReportFocusLogFailure(ex); }
    }

    void EndFocusEntry(DateTimeOffset now)
    {
        if (_activeEntry is not { } segment) return;
        _activeEntry = null;
        if (_suppressSaveOnClose || _saveSuppressedByRestore || TodoStorage.SuppressSaveForRestore) return;
        try
        {
            FocusHistory.Append(segment with { End = segment.End > now ? now : segment.End });
        }
        catch (Exception ex) { ReportFocusLogFailure(ex); }
    }

    void ReportFocusLogFailure(Exception ex)
    {
        AppLog.Warn("Focus.Entry", "Unable to record manual focus time.", ex);
        if (CanCapture && !AppPaths.IsSandbox) ShowTrayInfo(Loc.Get("Week.Title"), Loc.Get("Week.Failed"), ShowFromTray);
    }

    internal List<FocusTotal> ReviewTotals(DateTime monday, IReadOnlyList<FocusEntry> entries) =>
        FocusHistory.Summarize(monday, _all.SelectMany(t => t.Flatten()).Select(t => t.Item), entries,
            _launchView?.Data.Workspaces ?? LauncherStorage.Load().Workspaces, _settings.SmartLists, _activeProject);

    internal bool SaveHours(WorkHours hours, bool track)
    {
        if (!CanCapture || !hours.Valid) return false;
        var previous = (_settings.PlanningHours, _settings.FocusLogEnabled);
        (_settings.PlanningHours, _settings.FocusLogEnabled) = (hours, track);
        if (!_settings.TrySave().Success)
        {
            (_settings.PlanningHours, _settings.FocusLogEnabled) = previous;
            return false;
        }
        var now = DateTimeOffset.UtcNow;
        if (previous.FocusLogEnabled && !track) EndFocusEntry(now);
        else if (!previous.FocusLogEnabled && track) BeginFocusEntry(now);
        return true;
    }

    void ShowWorkReview(Window? owner = null)
    {
        if (!CanCapture || ThemeDialog.IsOpen) return;
        var dialog = new WorkReviewWindow(this, _settings) { Owner = owner ?? this };
        dialog.ShowDialog();
    }

    TimePlanWindow PlanDialog(TodoViewModel task, Window owner, DateTime? suggested)
    {
        var planner = PlannerFor(task);
        var dialog = new TimePlanWindow(task, planner, suggested) { Owner = owner };
        dialog.ConfigureHours = () =>
        {
            ShowWorkReview(dialog);
            planner.Hours = _settings.PlanningHours;
        };
        return dialog;
    }
}

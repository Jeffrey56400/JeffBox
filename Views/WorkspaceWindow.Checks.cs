using System.Windows;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class WorkspaceWindow
{
    readonly Dictionary<string,WorkspaceCheck> _checks = new();
    readonly HashSet<string> _skipped = [];
    readonly Dictionary<string,WindowMatch> _reuse = new();
    CancellationTokenSource? _inspect;
    string? SelectedStep => Steps.SelectedIndex >= 0 && Steps.SelectedIndex < _plan.Steps.Count
        ? _plan.Steps[Steps.SelectedIndex].ItemId : null;

    void SyncStepActions()
    {
        var id = SelectedStep;
        CheckPlan.IsEnabled = _plan.Steps.Count > 0 && _inspect == null;
        RelinkStep.IsEnabled = id != null && _targets.Count > 0;
        SkipStep.IsEnabled = id != null;
        SkipStep.IsChecked = id != null && _skipped.Contains(id);
        ReuseChoice.Visibility = id != null && _checks.GetValueOrDefault(id)?.Window != null
            ? Visibility.Visible : Visibility.Collapsed;
        ReuseStep.IsChecked = id != null && _reuse.ContainsKey(id);
    }

    void StopInspection()
    {
        _inspect?.Cancel();
        _inspect = null;
    }

    async void CheckPlan_Click(object sender, RoutedEventArgs e) => await InspectPlanAsync();

    internal async Task InspectPlanAsync()
    {
        if (_run != null || _plan.Steps.Count == 0) return;
        StopInspection();
        using var cancel = _inspect = new();
        _checks.Clear();
        _reuse.Clear();
        SyncStepActions();
        StatusText.Text = Loc.Get("Plan.Checking");
        try
        {
            var items = _view.Data.Categories.SelectMany(c => c.Items).ToLookup(i => i.Id);
            var tasks = _plan.Steps.Select(async step =>
            {
                var found = items[step.ItemId].Take(2).ToArray();
                var status = await WorkspacePreflight.CheckAsync(found.Length == 1 ? found[0] : null, cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                _checks[step.ItemId] = status;
                DisplayCheck(step.ItemId);
                SyncStepActions();
            }).ToArray();
            await Task.WhenAll(tasks);
            cancel.Token.ThrowIfCancellationRequested();
            int invalid = _checks.Values.Count(x => x.State is TargetAvailability.Missing or TargetAvailability.Timeout);
            StatusText.Text = Loc.F("Plan.Checked", _checks.Count - invalid, invalid);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Warn("Workspace.Check", "Unable to check workspace.", ex);
            if (!cancel.IsCancellationRequested) StatusText.Text = Loc.Get("Workspace.Failed");
        }
        finally
        {
            if (_inspect == cancel) { _inspect = null; SyncStepActions(); }
        }
    }

    void DisplayCheck(string id)
    {
        if (!_rows.TryGetValue(id,out var row)) return;
        if (_skipped.Contains(id)) row.Set("Plan.SkipNow");
        else if (_reuse.ContainsKey(id)) row.Set("Plan.WillReuse");
        else if (_checks.TryGetValue(id,out var check)) row.Set("Plan." + check.State);
        else row.Set(null);
    }

    void CheckChoice_Click(object sender, RoutedEventArgs e)
    {
        if (_run != null || SelectedStep is not { } id) return;
        if (sender == SkipStep)
        {
            if (SkipStep.IsChecked == true) { _skipped.Add(id); _reuse.Remove(id); }
            else _skipped.Remove(id);
        }
        else if (ReuseStep.IsChecked == true && _checks.GetValueOrDefault(id)?.Window is { } found)
        {
            _skipped.Remove(id);
            _reuse[id] = found;
        }
        else _reuse.Remove(id);
        DisplayCheck(id);
        SyncStepActions();
    }

    void RelinkStep_Click(object sender, RoutedEventArgs e)
    {
        if (_run != null || SelectedStep is not { } id || Available.SelectedItem is not Target next) return;
        if (_plan.Steps.Any(x => x.ItemId == next.Id))
        {
            StatusText.Text = Loc.Get("Plan.Duplicate");
            return;
        }
        int i = Steps.SelectedIndex;
        _plan.Steps[i] = _plan.Steps[i] with { ItemId = next.Id };
        _skipped.Remove(id);
        _reuse.Remove(id);
        _checks.Remove(id);
        Changed();
        ShowSteps(i);
        StatusText.Text = Loc.Get("Workspace.SaveFirst");
    }

    async Task<bool> StartCheckedAsync(string id, CancellationToken ct)
    {
        if (!_reuse.TryGetValue(id,out var existing)) return await _view.StartByIdAsync(id,ct);
        var matches = _view.Data.Categories.SelectMany(c => c.Items).Where(i => i.Id == id).Take(2).ToArray();
        return matches.Length == 1 && await WorkspacePreflight.ActivateAsync(matches[0], existing, ct);
    }
}

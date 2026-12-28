using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class WorkspaceWindow : ToolWindowBase
{
    sealed record Target(string Id, string Label, string Description)
    {
        public override string ToString() => Label;
    }
    sealed class StepRow(int number, string name, string target, int delay) : System.ComponentModel.INotifyPropertyChanged
    {
        public int Number => number;
        public string Name => name;
        public string Target => target;
        public string? Key { get; private set; }
        public string Status => Key switch
        {
            null => Loc.F("Workspace.Time", delay),
            "Workspace.Started" => "✓  " + Loc.Get(Key),
            "Workspace.Failed" => "!  " + Loc.Get(Key),
            _ when Key.StartsWith("Plan.", StringComparison.Ordinal) && delay > 0 => $"{Loc.Get(Key)} · {delay}s",
            _ => Loc.Get(Key)
        };
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public void Set(string? key)
        {
            if (Key == key) return;
            Key = key;
            PropertyChanged?.Invoke(this, new(nameof(Key)));
            PropertyChanged?.Invoke(this, new(nameof(Status)));
        }
    }

    readonly LaunchToolView _view;
    readonly Dictionary<string, Target> _targets;
    readonly Dictionary<string, StepRow> _rows = new(StringComparer.OrdinalIgnoreCase);
    int _completed;
    readonly HashSet<string> _reported = new(StringComparer.OrdinalIgnoreCase);
    LaunchWorkspace _plan = new();
    HashSet<string> _failed = [];
    CancellationTokenSource? _run;
    bool _syncing = true;
    bool _dirty;
    bool _confirmDelete;
    bool _confirmClose;

    internal WorkspaceWindow(LaunchToolView view, string? selectedId)
    {
        _view = view;
        InitializeComponent();
        _targets = view.AllShortcuts().GroupBy(t => t.Item.Id).Where(g => g.Count() == 1)
            .Select(g => g.Single()).ToDictionary(t => t.Item.Id, t =>
                new Target(t.Item.Id, $"{(t.Category.Name.Length > 0 ? t.Category.Name : Loc.Get("CatDefaultName"))} · {t.Name}",
                    t.TargetSummary));
        Available.ItemsSource = _targets.Values;
        Available.SelectedIndex = _targets.Count > 0 ? 0 : -1;
        AddStep.IsEnabled = _targets.Count > 0;
        Delay.ItemsSource = Enumerable.Range(0, 61);
        SelectPlan(view.Data.Workspaces.FirstOrDefault(w => w.Id == selectedId) ?? view.Data.Workspaces.FirstOrDefault());
        Loaded += (_, _) => _ = InspectPlanAsync();
        Closed += (_, _) => StopInspection();
        Closing += (_, e) =>
        {
            if (_run != null) { _run.Cancel(); e.Cancel = true; }
            else if (_dirty && !_confirmClose)
            {
                StatusText.Text = Loc.Get("Workspace.SaveFirst");
                _confirmClose = true;
                e.Cancel = true;
            }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !Available.IsDropDownOpen && !Delay.IsDropDownOpen)
            {
                e.Handled = true;
                Close();
            }
        };
    }

    void SelectPlan(LaunchWorkspace? workspace)
    {
        StopInspection();
        _skipped.Clear();
        _reuse.Clear();
        _checks.Clear();
        _syncing = true;
        _plan = workspace?.Copy() ?? new();
        Workspaces.ItemsSource = _view.Data.Workspaces.ToArray();
        Workspaces.SelectedItem = workspace;
        NameBox.Text = _plan.Name;
        SyncProjectActions();
        _dirty = false;
        Library.IsEnabled = true;
        DeleteWorkspace.IsEnabled = workspace != null;
        ResetStatus();
        ShowSteps(0);
        _syncing = false;
        if (IsLoaded) _ = InspectPlanAsync();
    }

    void ResetStatus()
    {
        foreach (var row in _rows.Values) row.Set(null);
        _completed = 0;
        _reported.Clear();
        RunProgress.Value = 0;
        _failed.Clear();
        _confirmDelete = _confirmClose = false;
        DeleteWorkspace.Content = Loc.Get("Delete");
        Retry.Visibility = Visibility.Collapsed;
        StatusText.Text = Loc.Get(_targets.Count == 0 ? "Workspace.NoItems" : "Workspace.Hint");
    }

    void Changed()
    {
        StopInspection();
        _dirty = true;
        Library.IsEnabled = false;
        ResetStatus();
        Launch.IsEnabled = false;
    }

    void ShowSteps(int index)
    {
        bool old = _syncing;
        _syncing = true;
        _rows.Clear();
        RunProgress.Maximum = Math.Max(1, _plan.Steps.Count);
        Steps.ItemsSource = _plan.Steps.Select((s, i) =>
        {
            var target = _targets.GetValueOrDefault(s.ItemId);
            return _rows[s.ItemId] = new StepRow(i + 1, target?.Label ?? Loc.Get("Workspace.Missing"),
                target?.Description ?? s.ItemId, s.DelaySeconds);
        }).ToList();
        Steps.SelectedIndex = Math.Min(index, Steps.Items.Count - 1);
        if (Steps.SelectedItem != null) Steps.ScrollIntoView(Steps.SelectedItem);
        Delay.SelectedIndex = Steps.SelectedIndex >= 0 ? _plan.Steps[Steps.SelectedIndex].DelaySeconds : -1;
        StepActions.IsEnabled = _run == null && Steps.SelectedIndex >= 0;
        Launch.IsEnabled = _run != null || (!_dirty && Steps.Items.Count > 0);
        _syncing = old;
        SyncStepActions();
    }

    void Workspace_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing && Workspaces.SelectedItem is LaunchWorkspace selected) SelectPlan(selected);
    }

    void Name_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_syncing) Changed();
    }

    void Step_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        _syncing = true;
        Delay.SelectedIndex = Steps.SelectedIndex >= 0 ? _plan.Steps[Steps.SelectedIndex].DelaySeconds : -1;
        StepActions.IsEnabled = _run == null && Steps.SelectedIndex >= 0;
        _syncing = false;
        SyncStepActions();
    }

    void Delay_Changed(object sender, SelectionChangedEventArgs e)
    {
        int i = Steps.SelectedIndex;
        if (_syncing || i < 0 || Delay.SelectedIndex < 0 || _run != null) return;
        _plan.Steps[i] = _plan.Steps[i] with { DelaySeconds = Delay.SelectedIndex };
        Changed();
        ShowSteps(i);
    }

    void Add_Click(object sender, RoutedEventArgs e)
    {
        if (Available.SelectedItem is not Target t) return;
        int i = _plan.Steps.FindIndex(s => s.ItemId == t.Id);
        if (i >= 0) { Steps.SelectedIndex = i; return; }
        _plan.Steps.Add(new(t.Id));
        Changed();
        ShowSteps(_plan.Steps.Count - 1);
    }

    void Move(int delta)
    {
        int i = Steps.SelectedIndex;
        int dest = i + delta;
        if (i < 0 || dest < 0 || dest >= _plan.Steps.Count) return;
        (_plan.Steps[i], _plan.Steps[dest]) = (_plan.Steps[dest], _plan.Steps[i]);
        Changed();
        ShowSteps(dest);
    }

    void Up_Click(object sender, RoutedEventArgs e) => Move(-1);
    void Down_Click(object sender, RoutedEventArgs e) => Move(1);
    void Remove_Click(object sender, RoutedEventArgs e)
    {
        int i = Steps.SelectedIndex;
        if (i < 0) return;
        _skipped.Remove(_plan.Steps[i].ItemId);
        _reuse.Remove(_plan.Steps[i].ItemId);
        _checks.Remove(_plan.Steps[i].ItemId);
        _plan.Steps.RemoveAt(i);
        Changed();
        ShowSteps(i);
    }

    void New_Click(object sender, RoutedEventArgs e)
    {
        SelectPlan(null);
        NameBox.Focus();
    }

    internal (LaunchWorkspace Plan,string Target)? ProjectRequest { get; private set; }

    void SyncProjectActions()
    {
        ProjectList.Visibility = _plan.SmartListId == null ? Visibility.Collapsed : Visibility.Visible;
        ProjectNote.Visibility = _plan.Note == null ? Visibility.Collapsed : Visibility.Visible;
        PinState.Visibility = _plan.Pinned ? Visibility.Visible : Visibility.Collapsed;
        ProjectResume.Visibility = _plan.Note == null && _plan.SmartListId == null ? Visibility.Collapsed : Visibility.Visible;
        ProjectNote.ToolTip = _plan.Note?.FilePath;
        ProjectList.ToolTip = AppSettings.Current.SmartLists.FirstOrDefault(r=>r.Id==_plan.SmartListId)?.Name ?? Loc.Get("P.Lost");
    }

    void ProjectOpen_Click(object sender,RoutedEventArgs e)
    {
        if (_dirty || _run!=null || sender is not Button {CommandParameter:string target}) return;
        ProjectRequest=(_plan,target);
        Close();
    }

    void ProjectSettings_Click(object sender,RoutedEventArgs e)
    {
        if (_run!=null) return;
        var host=Window.GetWindow(_view) as MainWindow;
        var links=new ProjectLinksWindow(_plan,host?.CurrentProjectNote){Owner=this};
        if (links.ShowDialog()!=true) return;
        SyncProjectActions();
        Changed();
        StatusText.Text=Loc.Get("P.LinkChange");
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        var plans = _view.Data.Workspaces;
        var name = NameBox.Text.Trim();
        if (name.Length == 0 || _plan.Steps.Count == 0 && _plan.SmartListId==null && _plan.Note==null ||
            plans.Any(w => w.Id != _plan.Id && w.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            StatusText.Text = Loc.Get("P.NoPlan");
            return;
        }
        if (LauncherStorage.LastLoadFailed) { StatusText.Text = Loc.Get("Recovery.Protected"); return; }
        _plan.Name = name;
        var i = plans.FindIndex(w => w.Id == _plan.Id);
        var next=plans.Select(w=>w.Copy()).ToList();
        if (_plan.Pinned) foreach (var existing in next) existing.Pinned=false;
        var saved=_plan.Copy();
        if (i < 0) next.Add(saved);
        else next[i] = saved;
        if (!_view.TrySaveWorkspaces(next)) { StatusText.Text=Loc.Get("Shell.SaveFailedMsg");return; }
        if (i>=0 && (plans[i].Note!=saved.Note || plans[i].SmartListId!=saved.SmartListId)) ClearPlace(saved.Id);
        SelectPlan(saved);
    }

    static void ClearPlace(string id)
    {
        var s=AppSettings.Current;
        if (s.ProjectPlaces.RemoveAll(p=>p.Id==id)>0) s.Save();
    }

    void Discard_Click(object sender, RoutedEventArgs e) =>
        SelectPlan(Workspaces.SelectedItem as LaunchWorkspace ?? _view.Data.Workspaces.FirstOrDefault());

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Workspaces.SelectedItem is not LaunchWorkspace selected || LauncherStorage.LastLoadFailed) return;
        if (!_confirmDelete)
        {
            StatusText.Text = Loc.Get("Workspace.DeleteHint");
            DeleteWorkspace.Content = Loc.Get("Workspace.Delete");
            _confirmDelete = true;
            return;
        }
        if (!_view.TrySaveWorkspaces(_view.Data.Workspaces.Where(w=>w!=selected).ToList()))
        { StatusText.Text=Loc.Get("Shell.SaveFailedMsg");return; }
        ClearPlace(selected.Id);
        SelectPlan(_view.Data.Workspaces.FirstOrDefault());
    }

    async void Launch_Click(object sender, RoutedEventArgs e)
    {
        if (_run != null) _run.Cancel();
        else await RunAsync(false);
    }

    async void Retry_Click(object sender, RoutedEventArgs e) => await RunAsync(true);

    void StepStatusUpdated(object sender, System.Windows.Data.DataTransferEventArgs e)
    {
        if (sender is TextBlock { DataContext: StepRow { Key: not null } } text)
            Motion.Pulse(text);
    }

    void ReportStep(string id, string status)
    {
        if (!_rows.TryGetValue(id, out var row)) return;
        if (status is "Workspace.Started" or "Workspace.Failed") _reported.Add(id);
        else _reported.Remove(id);
        _completed = _reported.Count;
        if (status == "Workspace.Failed") _failed.Add(id);
        else if (status == "Workspace.Started") _failed.Remove(id);
        row.Set(status);
        if (status == "Workspace.Starting")
        {
            Steps.SelectedIndex = row.Number - 1;
            Steps.ScrollIntoView(row);
        }
        RunProgress.Value = _completed;
        StatusText.Text = Loc.F("Workspace.Finished", _completed, _plan.Steps.Count, _failed.Count);
    }

    internal async Task RunAsync(bool retry)
    {
        if (_dirty || _run != null) return;
        StopInspection();
        var include = _plan.Steps.Where(x => !_skipped.Contains(x.ItemId) && (!retry || _failed.Contains(x.ItemId)))
            .Select(x => x.ItemId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (include.Count == 0) { StatusText.Text = Loc.Get("Plan.None"); return; }
        CheckActions.IsEnabled = false;
        bool started = false;
        using var cts = _run = new CancellationTokenSource();
        Library.IsEnabled = EditorHeader.IsEnabled = StepActions.IsEnabled = Retry.IsEnabled = false;
        Launch.Content = Loc.Get("Workspace.Stop");
        if (!retry) ResetStatus();
        try
        {
            foreach (var id in _skipped)
                if (_rows.TryGetValue(id, out var row)) row.Set("Plan.SkipNow");
            await _plan.RunAsync(StartCheckedAsync, include, (id, status) =>
            {
                if (status == "Workspace.Started") started = true;
                ReportStep(id, status);
            }, cts.Token);
            StatusText.Text = _skipped.Count == 0 ? Loc.F("Workspace.Result", _completed - _failed.Count, _failed.Count)
                : Loc.F("Plan.Summary", _completed - _failed.Count, _failed.Count, _skipped.Count);
        }
        catch (OperationCanceledException)
        {
            foreach (var (id, row) in _rows)
                if (row.Key == "Workspace.Starting")
                    ReportStep(id, _failed.Contains(id) ? "Workspace.Failed" : "Workspace.Aborted");
            StatusText.Text = Loc.Get("Workspace.Stopped");
        }
        catch (Exception ex)
        {
            AppLog.Error("Workspace.Run", ex);
            StatusText.Text = Loc.Get("Workspace.Failed");
        }
        finally
        {
            _run = null;
            CheckActions.IsEnabled = true;
            _skipped.Clear();
            _reuse.Clear();
            SyncStepActions();
            if (started && LaunchHistory.Record(AppSettings.Current, LaunchHistory.Plan, _plan.Id))
                AppSettings.Current.Save();
            Launch.Content = Loc.Get("Workspace.Launch");
            Library.IsEnabled = EditorHeader.IsEnabled = Retry.IsEnabled = true;
            StepActions.IsEnabled = Steps.SelectedIndex >= 0;
            Retry.Visibility = _failed.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class OrganizerWindow : ToolWindowBase
{
    readonly ShortcutOrganizer _model;
    readonly LaunchToolView _host;
    readonly List<Entry> _entries = [];
    readonly Dictionary<LaunchItem, TargetAvailability> _checks = [];
    CancellationTokenSource? _scan;
    LaunchItem[]? _pending;
    internal string? EditId { get; private set; }
    internal LauncherData Draft => _model.Data;

    sealed class Entry(LaunchPick pair, bool duplicate, TargetAvailability? state)
    {
        public LaunchItem Item => pair.Item;
        public LaunchCategory Group => pair.Category;
        public bool Chosen { get; set; }
        public bool Duplicate => duplicate;
        public bool Invalid => state is TargetAvailability.Missing or TargetAvailability.Timeout;
        public string Label => (Item.DockPinned ? "★  " : "") + Item.Name +
            (Item.Aliases.Length > 0 ? "  ·  " + Item.Aliases : "");
        public string Detail => CategoryName(Group) + "   ·   " + Item.Path +
            (Item.Arguments.Length > 0 ? " " + Item.Arguments : "") +
            (Item.WorkingDir.Length > 0 ? "   ·   " + Item.WorkingDir : "");
        public string State => string.Join(" · ", new[]{duplicate ? Loc.Get("P.Dup") : null, state switch
        {
            TargetAvailability.Missing => Loc.Get("P.Invalid"),
            TargetAvailability.Timeout => Loc.Get("P.Timeout"),
            TargetAvailability.Ready or TargetAvailability.ExistingWindow => Loc.Get("P.Available"),
            _ => null
        }}.OfType<string>());
    }

    internal OrganizerWindow(LaunchToolView host, string? current)
    {
        _host = host;
        _model = new(host.Data);
        InitializeComponent();
        Scope.ItemsSource = new[] { Loc.Get("P.AllCats") }.Concat(Draft.Categories.Select(CategoryName)).ToArray();
        Scope.SelectedIndex = current == null ? 0 : 1 + Draft.Categories.FindIndex(t => t.Id == current);
        Scan.Content = Loc.Get("P.CheckTargets");
        Status.Text = Loc.Get("P.OrgHelp");
        RefreshRows();
        Closed += (_, _) => _scan?.Cancel();
    }

    static string CategoryName(LaunchCategory group) => string.IsNullOrWhiteSpace(group.Name) ? Loc.Get("CatDefaultName") : group.Name;
    LaunchItem[] Marked => _entries.Where(r => r.Chosen).Select(r => r.Item).ToArray();

    void RefreshRows(bool keep = false)
    {
        var chosen = keep ? Marked.ToHashSet() : [];
        _entries.Clear();
        var dup = _model.Duplicates();
        foreach (var pair in LaunchCatalog.All(Draft))
        {
            TargetAvailability? check = _checks.TryGetValue(pair.Item, out var state) ? state : null;
            _entries.Add(new(pair, dup.Contains(pair.Item), check) { Chosen = chosen.Contains(pair.Item) });
        }
        Usage.IsChecked = Draft.SortByCount;
        int target = Target.SelectedIndex;
        Target.ItemsSource = Draft.Categories.Select(CategoryName).ToArray();
        Target.SelectedIndex = target >= 0 ? target : Scope.SelectedIndex == 1 && Draft.Categories.Count > 1 ? 1 : 0;
        int workspace = Workspace.SelectedIndex;
        WorkspaceActions.Visibility = Draft.Workspaces.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Workspace.ItemsSource = Draft.Workspaces;
        if (Draft.Workspaces.Count > 0) Workspace.SelectedIndex = Math.Max(0, workspace);
        Issues.IsEnabled = _checks.Count > 0;
        if (!Issues.IsEnabled) Issues.IsChecked = false;
        FilterRows();
    }

    void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (IsInitialized && Rows != null) FilterRows();
    }

    void FilterRows()
    {
        var group = Scope.SelectedIndex > 0 ? Draft.Categories[Scope.SelectedIndex - 1] : null;
        var term = Terms.Text.Trim();
        var shown = new List<Entry>();
        foreach (var row in _entries)
        {
            if ((group == null || row.Group == group) && (Issues.IsChecked != true || row.Invalid) &&
                (Duplicates.IsChecked != true || row.Duplicate) && (term.Length == 0 ||
                row.Label.Contains(term, StringComparison.OrdinalIgnoreCase) || row.Detail.Contains(term, StringComparison.OrdinalIgnoreCase)))
                shown.Add(row);
            else row.Chosen = false;
        }
        Rows.ItemsSource = shown;
        Total.Text = Loc.F("P.Matches", shown.Count, shown.Count(x => x.Duplicate));
        SyncActions();
    }

    void SyncActions()
    {
        int count = _entries.Count(r => r.Chosen);
        Picked.Text = Loc.F("P.Selected", count);
        Actions.IsEnabled = count > 0 && _scan == null;
        Edit.IsEnabled = count == 1 && !_model.Dirty;
        Undo.IsEnabled = _model.CanUndo && _pending == null && _scan == null;
        Apply.IsEnabled = _model.Dirty && _pending == null && _scan == null;
        Usage.IsEnabled = _pending == null && _scan == null;
        Scan.IsEnabled = Scope.IsEnabled = Rows.IsEnabled = Terms.IsEnabled = Duplicates.IsEnabled = _pending == null;
        Issues.IsEnabled = _pending == null && _checks.Count > 0;
    }

    void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        if (_pending != null) return;
        foreach (Entry row in Rows.Items) row.Chosen = true;
        Rows.Items.Refresh();
        SyncActions();
    }

    void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (_pending != null) return;
        foreach (var row in _entries) row.Chosen = false;
        Rows.Items.Refresh();
        SyncActions();
    }
    void Pick_Click(object sender, RoutedEventArgs e) => SyncActions();

    void Label_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Entry row }) return;
        row.Chosen = !row.Chosen;
        Rows.Items.Refresh();
        SyncActions();
    }

    void Changed(string message)
    {
        Status.Text = message;
        RefreshRows(true);
    }

    void Move_Click(object sender, RoutedEventArgs e)
    {
        if (Target.SelectedIndex >= 0) Changed(_model.Move(Marked, Draft.Categories[Target.SelectedIndex]));
    }
    void Pin_Click(object sender, RoutedEventArgs e) => Changed(_model.Pin(Marked, sender is Button { CommandParameter: "pin" }));
    void Detach_Click(object sender, RoutedEventArgs e) => Changed(_model.RemoveSteps(Marked, Workspace.SelectedItem as LaunchWorkspace));
    void Sort_Click(object sender, RoutedEventArgs e)
    {
        _model.Sort(Usage.IsChecked == true);
        Changed(Loc.Get("P.OrgChanged"));
    }
    void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (!_model.Undo()) return;
        _checks.Clear();
        RefreshRows();
        Status.Text = Loc.Get("P.OrgUndo");
    }

    void Remove_Click(object sender, RoutedEventArgs e)
    {
        _pending = Marked;
        Prompt.Text = Loc.F("P.Selected", _pending.Length) + " · " + string.Join("、", _pending.Take(3).Select(i => i.Name.Length > 24 ? i.Name[..24] + "…" : i.Name)) +
            (_pending.Length > 3 ? "…" : "") + "  " + Loc.Get("P.DeleteAsk");
        Confirmation.Visibility = Visibility.Visible;
        Actions.Visibility = Visibility.Collapsed;
        SyncActions();
    }

    void CancelRemove_Click(object sender, RoutedEventArgs e)
    {
        _pending = null;
        Confirmation.Visibility = Visibility.Collapsed;
        Actions.Visibility = Visibility.Visible;
        SyncActions();
    }

    void ConfirmRemove_Click(object sender, RoutedEventArgs e)
    {
        var pending = _pending;
        CancelRemove_Click(sender, e);
        if (pending != null) Changed(_model.Remove(pending));
    }

    async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (_scan != null) { _scan.Cancel(); return; }
        using var job = _scan = new CancellationTokenSource();
        Scan.Content = Loc.Get("P.ScanStop");
        var items = _entries.Select(e => e.Item).ToArray();
        SyncActions();
        try
        {
            int complete = 0;
            foreach (var batch in items.Chunk(4))
            {
                job.Token.ThrowIfCancellationRequested();
                var result = await Task.WhenAll(batch.Select(i => WorkspacePreflight.CheckAsync(i, job.Token, _ => null)));
                job.Token.ThrowIfCancellationRequested();
                for (int i = 0; i < batch.Length; i++) _checks[batch[i]] = result[i].State;
                complete += batch.Length;
                if (complete % 40 == 0 || complete == items.Length) Status.Text = Loc.F("P.Checking", complete, items.Length);
            }
            Status.Text = Loc.F("P.Warnings", _checks.Values.Count(s => s is TargetAvailability.Missing or TargetAvailability.Timeout));
        }
        catch (OperationCanceledException) { Status.Text = Loc.Get("Actions.Abort"); }
        catch (Exception ex) { AppLog.Error("Launcher.Scan", ex); Status.Text = Loc.Get("Actions.Failed"); }
        finally
        {
            _scan = null;
            Scan.Content = Loc.Get("P.CheckTargets");
            if (IsLoaded) RefreshRows(true);
        }
    }

    void Edit_Click(object sender, RoutedEventArgs e)
    {
        var items = Marked;
        if (_model.Dirty || items.Length != 1) return;
        EditId = items[0].Id;
        DialogResult = true;
    }

    void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_scan != null || _pending != null || !_model.Dirty) return;
        if (_host.ApplyOrganization(Draft)) DialogResult = true;
        else Status.Text = Loc.Get("Actions.Failed");
    }
}

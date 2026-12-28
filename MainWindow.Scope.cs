using System.Windows;
using TodoApp.Services;
using TodoApp.Views;

namespace TodoApp;

public partial class MainWindow
{
    TodoQueryOptions? ActiveScope => !_calMode && !_timelineMode &&
        (_filter != TodoStatusFilter.All || _quickFilter != TodoQuickFilter.None || !string.IsNullOrWhiteSpace(_searchQuery))
        ? new(_filter, _quickFilter, _searchQuery, _sortMode) : null;

    string ScopeName(TodoQueryOptions? scope)
    {
        if (scope == null) return Loc.Get("P.AllLists");
        return _settings.SmartLists.FirstOrDefault(s => s.Options == scope)?.Name ?? Loc.Get("P.Scope");
    }

    static bool FullyMatched(TodoViewModel vm, TodoQueryOptions? scope, DateTime now, string[] terms)
    {
        if (!vm.IsDone || scope != null && !TodoQuery.MatchNode(vm.Item, scope, now, terms)) return false;
        foreach (var child in vm.Children)
            if (!FullyMatched(child, scope, now, terms)) return false;
        return true;
    }

    internal List<TodoViewModel> ClearCandidates()
    {
        if (_timelineMode || _calMode) return [];
        var scope = ActiveScope;
        var now = DateTime.Now;
        var terms = TodoQuery.SplitTerms(scope?.Search);
        return _view.Where(v => FullyMatched(v, scope, now, terms)).ToList();
    }

    void SyncScopeActions(int rootDone)
    {
        var scope = ActiveScope;
        bool filtered = scope != null;
        int count = 0;
        if (rootDone > 0 && !_calMode && !_timelineMode)
        {
            var now = DateTime.Now;
            var terms = TodoQuery.SplitTerms(scope?.Search);
            foreach (var row in _view)
                if (FullyMatched(row, scope, now, terms)) count++;
        }
        ClearDoneBtn.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearDoneBtn.IsEnabled = count > 0;
        ClearDoneBtn.Content = filtered ? Loc.F("P.ClearMatch", count) : Loc.Get("ClearDone");
        ClearDoneBtn.ToolTip = filtered ? Loc.Get("P.ClearHint") : null;
        EmptyTitleTb.Text = Loc.Get(filtered ? "P.Zero" : "EmptyTitle");
        EmptyArt.Visibility = EmptyHintTb.Visibility = EmptyHint2Tb.Visibility =
            filtered ? Visibility.Collapsed : Visibility.Visible;
        EmptyState.Margin = filtered ? new Thickness() : new Thickness(0, 12, 0, 0);
        EmptyClearFilter.Visibility = filtered ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = !_calMode && !_timelineMode && _view.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    static string PreviewRows(IEnumerable<string> titles)
    {
        var list = titles.ToArray();
        var preview = list.Take(5).Select(t => "• " + (t.Length > 48 ? t[..48] + "…" : t));
        if (list.Length > 5) preview = preview.Append(Loc.F("P.More", list.Length - 5));
        return string.Join(Environment.NewLine, preview);
    }

    async void ClearDoneBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_calMode || _timelineMode || ThemeDialog.IsOpen || _shutdown.IsClosingCommitted) return;
        var scope = ActiveScope;
        var targets = ClearCandidates();
        if (scope == null)
        {
            int skipped = _all.Count(v => v.IsDone) - targets.Count;
            if (skipped > 0 && !AppPaths.IsSandbox)
                ShowTrayInfo(Loc.Get("ClearDone"), Loc.F("Todo.MixedSkipped", skipped));
        }
        if (targets.Count == 0) return;
        if (targets.Count > 1 || scope != null || targets[0].Children.Count > 0)
        {
            var original = targets.SelectMany(t => t.Flatten()).Select(t => (t, t.Text)).ToArray();
            var prompt = Loc.F("P.ClearPreview", ScopeName(scope), targets.Count, original.Length) +
                Environment.NewLine + PreviewRows(targets.Select(t => t.Text));
            if (!await ThemeDialog.ConfirmAsync(prompt, Loc.Get("ClearDone"), danger: true) ||
                _shutdown.IsClosingCommitted) return;
            var check = ClearCandidates();
            if (ActiveScope != scope || !check.SequenceEqual(targets) ||
                !original.SequenceEqual(check.SelectMany(t => t.Flatten()).Select(t => (t, t.Text))))
            {
                await ThemeDialog.AlertAsync(Loc.Get("ClearDone"), Loc.Get("P.Changed"));
                return;
            }
        }
        DeleteWithUndo(targets);
    }
}

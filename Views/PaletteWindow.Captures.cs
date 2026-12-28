using System.IO;
using System.Windows;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class PaletteWindow
{
    bool _quickStarted, _quickLoading, _quickError;
    bool _journalStarted, _journalLoading, _journalError;

    void EnsureQuickIndex(string scope)
    {
        if (!_quickStarted && _search.CaptureIndex is { } quick && quick != _index)
        {
            _quickStarted = true;
            LoadLocalIndex(quick, false);
        }
        if (scope != "q" && !_journalStarted && _search.JournalIndex is { } journal)
        {
            _journalStarted = true;
            LoadLocalIndex(journal, true);
        }
    }

    async void LoadLocalIndex(MdFolderIndex index, bool journal)
    {
        if (journal) _journalLoading = true;
        else _quickLoading = true;
        var token = _lifetime.Token;
        try
        {
            string root = journal ? JournalNote.Folder("notes") : QuickCapture.Root;
            if (!Directory.Exists(root)) { index.Clear(); return; }
            if (FsWalk.IsExistingLink(root)) throw new IOException("Unsafe notes directory.");
            await index.BuildOrRefreshAsync(root, token);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            index.Clear();
            if (journal) _journalError = true;
            else _quickError = true;
            AppLog.Warn("Palette.Quick", "Unable to load local notes.", ex);
        }
        finally
        {
            if (journal) _journalLoading = false;
            else _quickLoading = false;
        }
        if (token.IsCancellationRequested) return;
        var (scope, _) = QuickSearch.SplitQuery(Query.Text);
        if (scope is "n" or "" || scope == "q" && !journal) Refresh(false);
    }

    void UpdateCoverage()
    {
        var (scope, term) = QuickSearch.SplitQuery(Query.Text);
        ShowNoteCoverage(scope, term, Results.Items.OfType<SearchResult>().ToList());
    }

    void ShowNoteCoverage(string scope, string term, List<SearchResult> results)
    {
        var quick = _search.CaptureIndex;
        bool missing = results.All(r => r.Kind != SearchKind.Note);
        bool noExternal = string.IsNullOrWhiteSpace(AppSettings.Current.MdSearchFolder);
        bool loading = _quickLoading || _indexing && (scope != "q" || quick == _index) || _journalLoading && scope != "q";
        static bool Limited(MdFolderIndex? index) => index is { IsTruncated: true } or { HadEnumerationErrors: true } or { ReadErrorCount: > 0 };
        bool limited = _quickError || Limited(quick) || scope != "q" && (_journalError || Limited(_search.JournalIndex));
        bool show = quick != null && (scope == "q" || scope == "n" && (missing || limited || loading) ||
            scope == "" && term.Length > 0 && (limited || loading || results.All(r => r.Kind is SearchKind.CreateNote or SearchKind.CreateTask)));
        NoteHint.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show || quick == null) return;
        OpenInbox.IsEnabled = _editing == Editing.None;
        Coverage.Text = loading ? Loc.Get("Quick.Index") :
            limited ? Loc.Get("Quick.Truncated") :
            scope == "q" ? (missing ? Loc.Get("Quick.NoMatch") : Loc.F("Quick.Count", quick.DocumentCount)) :
            noExternal ? Loc.F("Quick.Checked", quick.DocumentCount, _search.RecentCount, _search.JournalIndex?.DocumentCount ?? 0) :
            _indexMessage.Length > 0 ? _indexMessage : Loc.Get("Quick.None");
        if (!loading && !limited && scope == "n" && missing && term.Length > 0 && (noExternal || _indexMessage.Length == 0))
            Coverage.Text += " " + Loc.Get("Quick.New");
    }

    void Inbox_Click(object sender, RoutedEventArgs e)
    {
        if (_actionBusy || _editing != Editing.None) return;
        Selection = new(SearchKind.Command, "Quick.Inbox", Loc.Get("Quick.Inbox"), "");
        DialogResult = true;
    }
}

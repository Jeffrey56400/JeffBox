using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TodoApp.Models;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class PaletteWindow
{
    enum Editing { None, Task, List, Date }

    Editing _editing;
    NoteLink? _source;
    SearchResult? _editingRow;
    string? _creationText;
    Func<bool>? _undo;
    bool _actionBusy;

    void RenderQuickActions(SearchResult? row)
    {
        if (_host == null || _editing != Editing.None) return;
        static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
        var (scope, query) = QuickSearch.SplitQuery(Query.Text);
        bool canFilter = scope is "" or "t" && query.Length != 0;
        string? verb = row?.Kind switch
        {
            SearchKind.Todo => row.Completed ? "Actions.OpenAgain" : "Actions.Done",
            SearchKind.Shortcut => row.Pinned ? "Actions.Unpin" : "Actions.Pin",
            SearchKind.Note => "Actions.NewTask",
            _ => null
        };
        PrimaryQuick.Content = verb == null ? "" : Loc.Get(verb);
        PrimaryQuick.Visibility = Show(verb != null);
        TomorrowQuick.Visibility = DateQuick.Visibility = Show(row is { Kind: SearchKind.Todo, Completed: false });
        SaveQuery.Visibility = Show(canFilter);
        var raw = row is { Kind: SearchKind.CreateTask } ? row.Key : null;
        if (_creationText != raw) ActionSchedule.Choice = EntryChoice.Auto;
        _creationText = raw;
        SyncActionPreview();
        RowActions.Visibility = Show(verb != null || canFilter);
        QuickRow.Visibility = Show(verb != null || canFilter || ActionSchedule.Visibility == Visibility.Visible);
    }

    void SyncActionPreview()
    {
        var value = _editing == Editing.Task ? ActionValue.Text :
            _editing == Editing.None ? _creationText : null;
        ActionSchedule.Refresh(_editing == Editing.None ? EntryPlan.SelectionTitle(value ?? "") : value ?? "", DateTime.Today);
    }

    void ShowResult(QuickChange result)
    {
        if (_lifetime.IsCancellationRequested) return;
        ActionStatus.Text = result.Message;
        ActionStatus.ToolTip = result.Message;
        if (result.Undo == null) return;
        _undo = result.Undo;
        UndoAction.Visibility = Visibility.Visible;
        ReloadSearch();
    }

    void ReloadSearch()
    {
        if (_host == null || _lifetime.IsCancellationRequested) return;
        CloseActionEditor();
        _search = _host.SearchSnapshot(_index);
        _explicitChoice = true;
        Refresh(false);
        Query.Focus();
    }

    void UndoAction_Click(object sender, RoutedEventArgs e)
    {
        if (_undo == null || _actionBusy) return;
        var undo = _undo;
        _undo = null;
        UndoAction.Visibility = Visibility.Collapsed;
        bool saved = undo();
        ActionStatus.Text = Loc.Get(saved ? "Actions.Undone" : "Actions.Failed");
        ActionStatus.ToolTip = ActionStatus.Text;
        ReloadSearch();
    }

    async void PrimaryQuick_Click(object sender, RoutedEventArgs e)
    {
        if (_host == null || _updating || _actionBusy || Results.SelectedItem is not SearchResult row) return;
        switch (row.Kind)
        {
            case SearchKind.Todo:
                ShowResult(_host.ChangeSearchTask(row));
                break;
            case SearchKind.Shortcut:
                ShowResult(_host.PinSearchShortcut(row));
                break;
            case SearchKind.Note:
                _actionBusy = true;
                try
                {
                    var line = await Task.Run(() => ReadSource(row));
                    if (_lifetime.IsCancellationRequested || Results.SelectedItem as SearchResult != row) return;
                    _source = line;
                    var text = EntryPlan.SelectionTitle(line.Quote.TrimStart('#', ' ', '\t'));
                    StartEditor(Editing.Task, row, text.Length > 0 ? text : Path.GetFileNameWithoutExtension(row.Key));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
                {
                    ShowResult(new(Loc.Get("Notes.SourceError")));
                }
                finally { _actionBusy = false; }
                break;
        }
    }

    static NoteLink ReadSource(SearchResult row)
    {
        if (!MdDraftStore.IsAcceptableDraftFilePath(row.Key) || new FileInfo(row.Key).Length > 4L * 1024 * 1024)
            throw new IOException("The note is unavailable for quick capture.");
        var (text, _) = MdFileIo.ReadSmart(row.Key);
        int i = 0;
        foreach (var line in text.AsSpan().EnumerateLines())
            if (i++ == row.Line) return NoteLink.Create(row.Key, row.Line, line.ToString());
        throw new IOException("The source line has changed.");
    }

    void TomorrowQuick_Click(object sender, RoutedEventArgs e)
    {
        if (!_updating && !_actionBusy && _host != null && Results.SelectedItem is SearchResult row)
            ShowResult(_host.ChangeSearchTask(row, DateTime.Today.AddDays(1)));
    }

    void DateQuick_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _actionBusy || Results.SelectedItem is not SearchResult row) return;
        var field = new DateField { SelectedDate = DateTime.Today.AddDays(1) };
        field.RefreshLocale();
        field.DatePicked += () => ConfirmAction.IsEnabled = field.SelectedDate.HasValue;
        ActionDateHost.Content = field;
        StartEditor(Editing.Date, row, "");
    }

    void SaveQuery_Click(object sender, RoutedEventArgs e)
    {
        var (_, words) = QuickSearch.SplitQuery(Query.Text);
        if (!_updating && !_actionBusy && words.Length > 0)
            StartEditor(Editing.List, Results.SelectedItem as SearchResult, words);
    }

    void StartEditor(Editing edit, SearchResult? row, string value)
    {
        _editing = edit;
        _editingRow = row;
        Results.IsEnabled = false;
        PreviewAction.IsEnabled = false;
        ActionEdit.Visibility = QuickRow.Visibility = Visibility.Visible;
        RowActions.Visibility = Visibility.Collapsed;
        ActionValue.Visibility = edit == Editing.Date ? Visibility.Collapsed : Visibility.Visible;
        ActionDateHost.Visibility = edit == Editing.Date ? Visibility.Visible : Visibility.Collapsed;
        ActionSchedule.Choice = EntryChoice.Auto;
        AutomationProperties.SetName(ActionValue, Loc.Get(edit == Editing.List ? "Lists.Name" : "Actions.Title"));
        ConfirmAction.Content = Loc.Get(edit switch
        {
            Editing.List => "Lists.QuickSave",
            Editing.Date => "Actions.Date",
            _ => "Actions.Add"
        });
        ActionValue.Text = value;
        ConfirmAction.IsEnabled = edit == Editing.Date || !string.IsNullOrWhiteSpace(value);
        SyncActionPreview();
        if (edit != Editing.Date) { ActionValue.Focus(); ActionValue.SelectAll(); }
        else ActionDateHost.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First));
    }

    void ActionValue_Changed(object sender, TextChangedEventArgs e)
    {
        if (_editing is not (Editing.Task or Editing.List)) return;
        ConfirmAction.IsEnabled = !string.IsNullOrWhiteSpace(ActionValue.Text);
        SyncActionPreview();
    }

    void DismissAction_Click(object sender, RoutedEventArgs e)
    {
        CloseActionEditor();
        Query.Focus();
    }

    void CloseActionEditor()
    {
        if (_editing == Editing.None) return;
        _editing = Editing.None;
        Results.IsEnabled = true;
        PreviewAction.IsEnabled = true;
        _editingRow = null;
        _source = null;
        ActionDateHost.Content = null;
        ActionEdit.Visibility = Visibility.Collapsed;
        ActionSchedule.Choice = EntryChoice.Auto;
        RenderQuickActions(Results.SelectedItem as SearchResult);
    }

    async void ApplyAction_Click(object sender, RoutedEventArgs e)
    {
        if (_actionBusy || _host == null || !ConfirmAction.IsEnabled) return;
        switch (_editing)
        {
            case Editing.List:
                ShowResult(_host.SaveSearchRule(QuickSearch.SplitQuery(Query.Text).Query, ActionValue.Text));
                break;
            case Editing.Date when _editingRow is { } row && ActionDateHost.Content is DateField { SelectedDate: DateTime day }:
                ShowResult(_host.ChangeSearchTask(row, day));
                break;
            case Editing.Task when _source is { } source && _editingRow is { } note:
                _actionBusy = true;
                try
                {
                    var verified = await Task.Run(() => ReadSource(note));
                    if (_lifetime.IsCancellationRequested || _editingRow != note || _source != source) return;
                    if (verified != source) { ShowResult(new(Loc.Get("Actions.Stale"))); return; }
                    ShowResult(_host.AddSearchTask(source, ActionValue.Text, ActionSchedule.Choice));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
                {
                    ShowResult(new(Loc.Get("Notes.SourceError")));
                }
                finally { _actionBusy = false; }
                break;
        }
    }
}

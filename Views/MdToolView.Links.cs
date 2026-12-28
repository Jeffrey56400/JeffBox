using System.IO;
using System.Windows;
using TodoApp.Models;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class MdToolView
{
    internal string? SavedRevision => _dirty ? null : _baseDigest;
    internal int ProjectLine()
    {
        if (_previewMode || _readOnly) return Math.Max(0,GetPreviewTopSourceLine());
        if (!Editor.IsLoaded) return LogicalLineAt(Editor.Text,Editor.CaretIndex);
        var top=GetEditorAnchorLine();
        var caret=LogicalLineAt(Editor.Text,Editor.CaretIndex);
        int last=Editor.GetLastVisibleLineIndex();
        return caret>=top && last>=0 && Editor.CaretIndex<=Editor.GetCharacterIndexFromLineIndex(last)+Editor.GetLineLength(last)
            ? caret : top;
    }

    async void ToTaskBtn_Click(object sender, RoutedEventArgs e)
    {
        CloseMoreCommandsPopup();
        if (IsFileActionBusy || Window.GetWindow(this) is not MainWindow host) return;
        if (_previewMode || _readOnly || string.IsNullOrWhiteSpace(Editor.SelectedText))
        {
            await ShowAlertAsync(Loc.Get("Notes.ToTask"), Loc.Get("Notes.NoSelection"));
            return;
        }
        _fileActionBusy = true;
        try
        {
            var selected = Editor.SelectedText.Trim();
            var line = LogicalLineAt(Editor.Text, Editor.SelectionStart);
            bool includeLink = true;
            if (_file == null || _dirty)
            {
                int choice = await ThemeDialog.ChooseAsync(Loc.Get("Notes.SaveFirst"),
                    [Loc.Get("Save"), Loc.Get("Notes.Unlinked")]);
                if (choice < 0 || (choice == 0 && !Save())) return;
                includeLink = choice == 0;
            }
            var note = includeLink && _file != null ? NoteLink.Create(_file, line, selected) : null;
            var first = EntryPlan.SelectionTitle(selected.Split(['\r', '\n'], 2)[0]);
            var now = DateTime.Now;
            var parsed = EntryPlan.Parse(first, now, now.Date, EntryChoice.Auto);
            var schedule = EntryChoice.Auto;
            if (parsed.DueAt is DateTime due && TodoQuickParse.Parse(first, now).DueAt == null)
            {
                int pick = await ThemeDialog.ChooseAsync(Loc.F("Actions.TimeQuestion", due.ToString("g")),
                    [Loc.Get("Actions.Schedule"), Loc.Get("Actions.Keep")]);
                if (pick < 0) return;
                if (pick == 1) schedule = EntryChoice.Literal;
            }
            await host.CreateLinkedTaskAsync(selected, note, schedule);
        }
        catch (Exception ex)
        {
            AppLog.Error("NoteToTask", ex);
            await ShowAlertAsync(Loc.Get("Notes.ToTask"), Loc.Get("Recovery.Failed"));
        }
        finally { _fileActionBusy = false; }
    }

    internal async Task<bool> OpenAtAsync(string path, int line, NoteLink? source = null, string? savedRevision = null)
    {
        if (_fileActionBusy || _recoveringDraft || string.IsNullOrWhiteSpace(path)) return false;
        _fileActionBusy = true;
        try
        {
            if (!string.Equals(_file, path, StringComparison.OrdinalIgnoreCase))
            {
                if (!MdDraftStore.IsAcceptableDraftFilePath(path)) return false;
                if (!await ConfirmDiscardAsync() || !LoadFile(path)) return false;
            }
            else if (!_dirty && _baseDigest != null && NoteLink.FolderOf(path) != null)
            {
                var revision = _baseDigest;
                var current = await Task.Run(() => MdFileIo.DiskDigest(path));
                if (_file != path || _dirty || _baseDigest != revision) return false;
                if (current != revision && (!MdDraftStore.IsAcceptableDraftFilePath(path) || !LoadFile(path))) return false;
            }
            var target = savedRevision!=null && SavedRevision==savedRevision ? line : source?.Locate(CurrentText) ?? line;
            JumpToLineAfterLoad(Math.Max(0, target));
            return true;
        }
        finally { _fileActionBusy = false; }
    }
}

using System.IO;
using System.Windows;
using TodoApp.Models;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class MdToolView
{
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

    internal async Task<bool> OpenAtAsync(string path, int line, NoteLink? source = null)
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
            var target = source?.Locate(CurrentText) ?? line;
            JumpToLineAfterLoad(Math.Max(0, target));
            return true;
        }
        finally { _fileActionBusy = false; }
    }
}

using System.IO;
using System.Windows;
using TodoApp.Models;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class MdToolView
{
    Func<bool>? _batchUndo;
    Guid? _batchTask;

    async void ExtractChecklist_Click(object sender, RoutedEventArgs e)
    {
        CloseMoreCommandsPopup();
        if (IsFileActionBusy || _recoveringDraft || Window.GetWindow(this) is not MainWindow host) return;
        _fileActionBusy = true;
        try
        {
            if (_file == null || _dirty)
            {
                if (!await ThemeDialog.ConfirmAsync(Loc.Get("P.ExtractSave"), Loc.Get("Save")) || !Save()) return;
            }
            if (_file is not string path || _dirty) return;
            string text = CurrentText;
            bool range = !_previewMode && !_readOnly && Editor.SelectionLength > 0;
            int first = range ? LogicalLineAt(text, Editor.SelectionStart) : 0;
            int last = range ? LogicalLineAt(text, Editor.SelectionStart + Editor.SelectionLength - 1) : int.MaxValue;
            var links = host.LinkedTasks(path).SelectMany(t => t.Item.Sources())
                .Where(link=>string.Equals(link.FilePath,path,StringComparison.OrdinalIgnoreCase)).ToArray();
            var digest = _baseDigest;
            var now = DateTime.Now;
            var rows = await Task.Run(() => NoteChecklist.Extract(path, text, first, last, links, now));
            if (!IsLoaded || !host.CanCapture || path != _file || text != CurrentText) return;
            if (rows.Count == 0)
            {
                await ShowAlertAsync(Loc.Get("P.Extract"), Loc.Get("P.ExtractEmpty"));
                return;
            }
            var window = new ChecklistWindow(path, range, rows) { Owner = host };
            if (window.ShowDialog() != true) return;
            bool current = await Task.Run(() => digest != null
                ? MdFileIo.DiskDigest(path) == digest
                : MdFileIo.ReadSmart(path).Text.ReplaceLineEndings() == text.ReplaceLineEndings());
            if (!IsLoaded || !host.CanCapture) return;
            if (!current || _file != path || _dirty || text != CurrentText || digest != _baseDigest)
            {
                await ShowAlertAsync(Loc.Get("P.Extract"), Loc.Get("P.ExtractConflict"));
                return;
            }
            var change = host.ImportChecklist(rows, window.WithoutReminders, out var firstId);
            if (change.Undo == null)
            {
                await ShowAlertAsync(Loc.Get("P.Extract"), change.Message);
                return;
            }
            _batchTask = firstId;
            _batchUndo = change.Undo;
            BatchResult.Visibility = UndoBatch.Visibility = ViewBatch.Visibility = Visibility.Visible;
            BatchStatus.Text = change.Message + " · " + Path.GetFileName(path);
        }
        catch (InvalidDataException ex) { await ShowAlertAsync(Loc.Get("P.Extract"), ex.Message); }
        catch (Exception ex)
        {
            AppLog.Error("Notes.Extract", ex);
            await ShowAlertAsync(Loc.Get("P.Extract"), Loc.Get("Actions.Failed"));
        }
        finally { _fileActionBusy = false; }
    }

    void UndoBatch_Click(object sender, RoutedEventArgs e)
    {
        bool success = _batchUndo?.Invoke() == true;
        BatchStatus.Text = Loc.Get(success ? "P.ExtractUndoDone" : "P.ExtractStale");
        if (!success) return;
        _batchUndo = null;
        _batchTask = null;
        UndoBatch.Visibility = ViewBatch.Visibility = Visibility.Collapsed;
    }

    void ViewBatch_Click(object sender, RoutedEventArgs e)
    {
        if (_batchTask is Guid id && Window.GetWindow(this) is MainWindow host) host.OpenLinkedTask(id);
    }

    void DismissBatch_Click(object sender, RoutedEventArgs e)
    {
        _batchUndo = null;
        _batchTask = null;
        BatchResult.Visibility = Visibility.Collapsed;
    }
}

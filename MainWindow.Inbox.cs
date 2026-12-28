using System.IO;
using System.Windows;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace TodoApp;

public partial class MainWindow
{
    InboxWindow? _inbox;

    void RelatedSources_Click(object sender, RoutedEventArgs e)
    {
        if (_detailVm?.Item.InboxKeys is { Count: > 0 } keys) ShowInbox(this, keys);
    }

    internal async void ShowInbox(Window? owner = null, IReadOnlyList<string>? initial = null)
    {
        if (Presenting) return;
        if (_inbox is { IsVisible: true }) { _inbox.Activate(); return; }
        if (!CanCapture || !IsEnabled || ThemeDialog.IsOpen) return;
        try
        {
            var popup = _inbox = new InboxWindow(this, initial);
            if (owner is { IsVisible: true }) popup.Owner = owner;
            else if (IsVisible && WindowState != WindowState.Minimized) popup.Owner = this;
            else popup.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (popup.ShowDialog() != true || !CanCapture) return;
            if(popup.NextTool is {} next)
            {
                OpenToolbox(next.Id,next.Input);return;
            }
            if (owner is CaptureWindow capture && capture.TrySaveDraft()) capture.Close();
            ShowFromTray();
            if (popup.OpenTask is Guid id && FindVmById(id) is { } vm) RevealTask(vm);
            else if (popup.OpenNote is string path)
                await ActivateSearchResultAsync(new(SearchKind.Note, path, "", ""));
            else if (popup.OpenTask != null)
                await ThemeDialog.AlertAsync(Loc.Get("Quick.Inbox"), Loc.Get("Box.Missing"));
        }
        catch (Exception ex)
        {
            AppLog.Error("Inbox.Open", ex);
            if (CanCapture) await ThemeDialog.AlertAsync(Loc.Get("Quick.Inbox"), Loc.Get("Box.Error"));
        }
        finally { _inbox = null; }
    }

    internal TodoViewModel? ExistingInboxTask(InboxBatch batch)
    {
        var ids = batch.Rows.Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
        var links = batch.Sources.ToArray();
        return _all.SelectMany(r => r.Flatten()).FirstOrDefault(t =>
            t.Item.InboxKeys?.Any(ids.Contains) == true ||
            links.Length > 0 && t.Item.Sources().Any(l => links.Any(l.Matches)));
    }

    internal bool NoteHasEdits(string path) => _mdView is { } view &&
        string.Equals(view.DocumentPath, path, StringComparison.OrdinalIgnoreCase) &&
        (view.IsDirty || view.IsFileActionBusy);

    internal async Task<InboxReceipt> SubmitInboxAsync(InboxSession session, InboxBatch batch,
        string title, CancellationToken token)
    {
        title = title.Trim();
        if (!CanCapture || title.Length is 0 or > 200 || title.IndexOfAny(['\r', '\n']) >= 0)
            throw new InvalidDataException(Loc.Get("Box.TitleRequired"));
        if (batch.Mode == InboxOutput.Task && ExistingInboxTask(batch) != null)
            throw new InvalidDataException(Loc.Get("Actions.Linked"));
        session.VerifyPending(batch.Rows);
        bool copied = false, committed = false;
        Func<bool>? rollback = null;
        try
        {
            await Task.Run(() =>
            {
                batch.Verify();
                batch.CopyAttachments(token);
            }, token);
            copied = batch.CopyFiles;
            token.ThrowIfCancellationRequested();
            if (!CanCapture || batch.Sources.Any(source => NoteHasEdits(source.FilePath)))
                throw new InvalidDataException(Loc.Get("Box.OpenDirty"));
            session.VerifyPending(batch.Rows);
            await Task.Run(batch.Verify, token);
            token.ThrowIfCancellationRequested();
            if (!CanCapture) throw new OperationCanceledException();
            InboxReceipt receipt;
            if (batch.Target is { } note)
            {
                if (NoteHasEdits(note.PathName)) throw new InvalidDataException(Loc.Get("Box.OpenDirty"));
                var saved = note.Write(note.Compose(batch.Markdown(title)));
                rollback = () => !NoteHasEdits(note.PathName) && saved();
                receipt = new(NoteFile: Path.GetFileName(note.PathName));
            }
            else
            {
                if (ExistingInboxTask(batch) != null) throw new InvalidDataException(Loc.Get("Actions.Linked"));
                var links = batch.Sources.ToArray();
                var task = new TodoItem
                {
                    Text = title,
                    Details = batch.Body(),
                    SourceNote = links.FirstOrDefault(),
                    AdditionalSources = links.Length <= 1 ? null : links.Skip(1).ToList(),
                    InboxKeys = batch.Rows.Select(r => r.Key).ToList()
                };
                var change = InsertTaskBatch([new(task)], out var id);
                if (change.Undo == null) throw new InvalidDataException(change.Message);
                rollback = change.Undo;
                receipt = new(id);
            }
            session.File(batch.Rows, receipt, () =>
            {
                if (!CanCapture || !rollback()) return false;
                try { batch.RetireCopies(); }
                catch (Exception ex) { AppLog.Warn("Inbox.Undo", "Retained attachments after undo.", ex); }
                return true;
            }, batch);
            committed = true;
            return receipt;
        }
        finally
        {
            if (!committed)
            {
                bool removed = rollback == null || rollback();
                if (copied && removed) batch.RetireCopies();
                if (!removed) throw new InvalidDataException(Loc.Get("Box.Partial"));
            }
        }
    }
}

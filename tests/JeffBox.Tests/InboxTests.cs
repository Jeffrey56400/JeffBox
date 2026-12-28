using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;
using static JeffBox.Tests.ActionRegressionTests;

namespace JeffBox.Tests;

public class InboxTests
{
    static T Finish<T>(Task<T> work)
    {
        Until(() => work.IsCompleted);
        return work.GetAwaiter().GetResult();
    }

    static InboxReceipt Submit(MainWindow host, InboxSession session, InboxBatch batch) =>
        Finish(host.SubmitInboxAsync(session, batch, "Review pack", CancellationToken.None));

    [Fact]
    public void DurableCombinedTaskLinksEveryNoteAndGuardsAgainstDuplicates()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, tasks) =>
        {
            string first = QuickCapture.SaveNote("# Invoice\nLine one");
            string second = QuickCapture.SaveNote("Statement\nLine two");
            var book = new InboxSession();
            Assert.Equal(2, book.Add([InboxClip.Paste("https://example.org/info"), InboxClip.Paste("Call Alice")]));
            var rows = book.Rows();
            Assert.Contains(rows, r => r.Title == "Invoice");
            var batch = new InboxBatch(rows, InboxOutput.Task, false, DateTime.Now);
            var result = Submit(host, book, batch);
            var task = Assert.Single(TodoStorage.Load());
            Assert.Equal(task.Id, result.TaskId);
            Assert.Null(task.DueAt);
            Assert.Equal(2, task.Sources().Count());
            Assert.Contains("Line two", task.Details);
            Assert.Contains("Call Alice", task.Details);
            Assert.Contains("https://example.org/info", task.Details);
            Assert.Single(host.LinkedTasks(first));
            Assert.Single(host.LinkedTasks(second));
            Assert.All(new InboxSession().Rows(), r => Assert.Equal(result, r.Receipt));
            Assert.Throws<InvalidDataException>(() => Submit(host, book, batch));
            Assert.True(book.Undo());
            Assert.Empty(TodoStorage.Load());
            Assert.True(File.Exists(first) && File.Exists(second));
            Assert.All(book.Rows(), r => Assert.Null(r.Receipt));
            Submit(host, book, batch);
            tasks.Single().Text = "My newer edit";
            Assert.False(book.Undo());
            Assert.Single(tasks);
            Assert.All(book.Rows(), r => Assert.NotNull(r.Receipt));
        });
    }

    [Fact]
    public void SimultaneousAndLockedJournalsKeepSourcesAndDoNotCommitAnotherTask()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, tasks) =>
        {
            var stale = new InboxSession();
            var book = new InboxSession();
            book.Add([InboxClip.Paste("One")]);
            Assert.Throws<IOException>(() => stale.Add([InboxClip.Paste("Two")]));
            var batch = new InboxBatch(book.Rows(), InboxOutput.Task, false, DateTime.Now);
            using (File.Open(sb.PathInData("journal/inbox.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.True(Record.Exception(() => { Submit(host, book, batch); }) is IOException or UnauthorizedAccessException);
            Assert.Empty(TodoStorage.Load());
            Assert.Null(book.Rows().Single().Receipt);
            var sent = Submit(host, book, batch);
            Assert.Single(tasks);
            Assert.Equal(sent, new InboxSession().Rows().Single().Receipt);
        });
    }

    [Fact]
    public void DailyAppendPreservesBytesAndRefusesExternalChangesBeforeWriteOrUndo()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            QuickCapture.SaveNote("draft contents");
            var day = new DateTime(2026, 12, 31);
            var file = JournalNote.FilePath("2026-12-31.md");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "# keep\r\n", new UTF8Encoding(true));
            var original = File.ReadAllBytes(file);
            var book = new InboxSession();
            var draft = new InboxBatch(book.Rows(), InboxOutput.Daily, false, day);
            Submit(host, book, draft);
            Assert.Contains("## Review pack", File.ReadAllText(file));
            Assert.True(book.Undo());
            Assert.Equal(original, File.ReadAllBytes(file));
            File.AppendAllText(file, "new revision");
            Assert.Throws<MdConflictException>(() => Submit(host, book, draft));
            Assert.EndsWith("new revision", File.ReadAllText(file));
            Assert.Null(book.Rows().Single().Receipt);
            var updated = new InboxBatch(book.Rows(), InboxOutput.Daily, false, day);
            Submit(host, book, updated);
            File.AppendAllText(file, "owner changed again");
            Assert.Throws<MdConflictException>(() => book.Undo());
            Assert.NotNull(book.Rows().Single().Receipt);
            Assert.EndsWith("owner changed again", File.ReadAllText(file));
        });
    }

    [Fact]
    public void OnlyExplicitCopiesArchiveTheAttachmentAndUndoPreservesOriginal()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var file = sb.PathInData("travel (24).pdf");
            File.WriteAllText(file, "invoice");
            var book = new InboxSession();
            var fileClip = InboxClip.Reference(file);
            Assert.Equal(1, book.Add([fileClip, fileClip]));
            var linkOnly = new InboxBatch(book.Rows(), InboxOutput.Note, false, DateTime.Today);
            var linked = Submit(host, book, linkOnly);
            Assert.Contains("travel%20%2824%29.pdf", File.ReadAllText(JournalNote.FilePath(linked.NoteFile!)));
            Assert.False(Directory.Exists(JournalNote.Folder("attachments")));
            Assert.True(book.Undo());
            Assert.False(File.Exists(JournalNote.FilePath(linked.NoteFile!)));
            var copy = new InboxBatch(book.Rows(), InboxOutput.Note, true, DateTime.Today);
            Assert.Equal(7, copy.Bytes);
            var result = Submit(host, book, copy);
            var saved = File.ReadAllText(JournalNote.FilePath(result.NoteFile!));
            Assert.Contains("attachments/", saved);
            var stored = Assert.Single(Directory.GetFiles(JournalNote.Folder("attachments"), "*", SearchOption.AllDirectories));
            Assert.Equal("invoice", File.ReadAllText(stored));
            var link = new InboxSession().Rows().Single().Receipt!;
            Assert.Equal(stored, link.CopyPath());
            var uri = saved.Split("](").Last().Split(')')[0];
            Assert.True(MarkdownLite.TryGetSafeNavigateUri(uri, JournalNote.Folder("notes"), out var target));
            Assert.Equal(stored, target.LocalPath);
            Assert.True(book.Undo());
            Assert.False(File.Exists(stored));
            book.Remove(book.Rows().Single());
            Assert.Equal("invoice", File.ReadAllText(file));
            Assert.Empty(book.Rows());
        });
    }

    [Fact]
    public void ChangedSourceBlockedAndMarkedItemsCanReturnToInbox()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var path = QuickCapture.SaveNote("# A");
            var book = new InboxSession();
            var batch = new InboxBatch(book.Rows(), InboxOutput.Note, false, DateTime.Now);
            File.AppendAllText(path, "Changed");
            Assert.Throws<InvalidDataException>(() => Submit(host, book, batch));
            Assert.Null(book.Rows().Single().Receipt);
            book.SetPinned(book.Rows().Single());
            Assert.True(book.Rows().Single().Pinned);
            book.File(book.Rows(), new());
            Assert.NotNull(book.Rows().Single().Receipt);
            book.File(book.Rows(), null);
            Assert.Null(book.Rows().Single().Receipt);
            Assert.Throws<InvalidOperationException>(() => book.Remove(book.Rows().Single()));
            Assert.Equal("# AChanged", File.ReadAllText(path));
        });
    }

    [Fact]
    public void RealWindowUsesExplicitPasteAndPreviewAndAbsorbsRepeatedClick()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, tasks) =>
        {
            var orig = AppClipboard.ReadOverride;
            int reads = 0;
            AppClipboard.ReadOverride = () => { reads++; return new DataObject(DataFormats.UnicodeText, "https://example.org/bills"); };
            var win = new InboxWindow(host) { ShowActivated = false, Opacity = 0 };
            try
            {
                QuickCapture.SaveNote("# Finance\nFollow-up");
                win.Show();
                void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Until(() => win.Sources.Items.Count == 1 && win.Body.IsEnabled);
                Assert.Equal(0, reads);
                win.Sources.SelectedIndex = 0;
                Click(win.Paste);
                Until(() => win.Commit.IsEnabled && win.Body.IsEnabled && win.Sources.SelectedItems.Count == 2);
                Assert.Equal(1, reads);
                win.AsNote.IsChecked = true;
                win.AsNote.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Until(() => win.Commit.IsEnabled && win.ContentPreview.Text.Contains("- [ ]"));
                win.AsTask.IsChecked = true;
                win.AsTask.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Until(() => win.Commit.IsEnabled && !win.ContentPreview.Text.Contains("- [ ]"));
                Click(win.Commit);
                Click(win.Commit);
                Until(() => win.Body.IsEnabled && win.Undo.IsVisible && tasks.Count == 1);
                Assert.True(win.ShowResult.IsVisible);
                Assert.Empty(win.Sources.Items);
                Click(win.Undo);
                Until(() => win.Sources.Items.Count == 2 && win.Body.IsEnabled);
                Assert.Empty(tasks);
            }
            finally { AppClipboard.ReadOverride = orig; win.Close(); }
        });
    }

    [Theory]
    [InlineData("file:///C:/invoice.pdf")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://username:password@example.com")]
    public void OnlyOrdinaryWebLinksAreRecognized(string raw) => Assert.Equal(InboxKind.Text, InboxClip.Paste(raw).Kind);
}

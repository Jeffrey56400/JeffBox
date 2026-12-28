using System.IO;
using System.Windows.Controls;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;
using static JeffBox.Tests.ActionRegressionTests;

namespace JeffBox.Tests;

public class LocalWorkflowTests
{
    static T Resolve<T>(Task<T> work)
    {
        Until(() => work.IsCompleted);
        return work.GetAwaiter().GetResult();
    }

    [Fact]
    public void DailyAppendRefreshesTheOpenEditorButCannotOverwriteAnUnsavedRevision()
    {
        using var sb = new SandboxScope();
        new AppSettings { FirstRunGuideShown = true, MdPreviewMode = false }.Save();
        var today = new DateTime(2026, 12, 28);
        var note = JournalNote.Read("2026-12-28.md");
        note.Write("# Daily\n\nOriginal");
        TestWindow.With((host, _) =>
        {
            host.Show();
            host.SwitchMdCommand.Execute(null);
            WpfStaHost.Pump();
            var view = (MdToolView)host.Call("EnsureMdView")!;
            Assert.True(Resolve(view.OpenAtAsync(note.PathName, 1)));
            var session = new InboxSession();
            session.Add([InboxClip.Paste("First item")]);
            var first = new InboxBatch(session.Rows(), InboxOutput.Daily, false, today);
            Resolve(host.SubmitInboxAsync(session, first, "Notes", CancellationToken.None));
            Assert.True(Resolve(view.OpenAtAsync(note.PathName, 1)));
            Assert.Contains("First item", view.DocumentText);
            Assert.False(view.IsDirty);
            session.Add([InboxClip.Paste("Second item")]);
            var second = new InboxBatch(session.Rows().Where(r => r.Receipt == null).ToArray(), InboxOutput.Daily, false, today);
            var editor = view.Field<TextBox>("Editor");
            editor.Select(0, 7);
            Assert.True(view.InsertSnippet(" draft"));
            Assert.StartsWith("# Daily draft", editor.Text);
            Assert.True(view.IsDirty);
            Assert.Throws<InvalidDataException>(() => Resolve(host.SubmitInboxAsync(session, second, "More", CancellationToken.None)));
            Assert.DoesNotContain("Second item", File.ReadAllText(note.PathName));
            Assert.DoesNotContain("draft", File.ReadAllText(note.PathName));
            Assert.Contains("draft", editor.Text);
            Assert.Single(session.Rows(), r => r.Receipt == null);
        });
    }

    [Fact]
    public void ExistingAttachmentCanBeLocatedAndReboundAfterItsSourceMoves()
    {
        using var sb = new SandboxScope();
        var original = sb.PathInData("old.pdf");
        var current = sb.PathInData("renamed.pdf");
        File.WriteAllText(original, "travel");
        var session = new InboxSession();
        var clip = InboxClip.Reference(original);
        session.Add([clip]);
        File.Move(original, current);
        Assert.Throws<InvalidDataException>(() => new InboxBatch(session.Rows(), InboxOutput.Note, true, DateTime.Today));
        session.Rebind(session.Rows().Single(), current);
        var batch = new InboxBatch(session.Rows(), InboxOutput.Note, true, DateTime.Today);
        Assert.Equal(6, batch.Bytes);
        Assert.Contains("renamed.pdf", batch.Preview());
        Assert.DoesNotContain("file:", batch.Preview());
        Assert.Equal(current, new InboxSession().Rows().Single().Value);
        Assert.True(session.Undo());
        Assert.Equal(original, new InboxSession().Rows().Single().Value);
        Assert.Equal("travel", File.ReadAllText(current));
    }

    [Fact]
    public void ReceiptCannotMarkReplacedNoteAndAttachmentsAreNotReadByDefault()
    {
        using var sb = new SandboxScope();
        var path = QuickCapture.SaveNote("First");
        var book = new InboxSession();
        var rows = book.Rows();
        File.AppendAllText(path, " changes");
        Assert.Throws<InvalidDataException>(() => book.File(rows, new()));
        var file = sb.PathInData("ref.pdf");
        File.WriteAllText(file, "article");
        book.Add([InboxClip.Reference(file)]);
        using var lease = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
        var linked = new InboxBatch(book.Rows(), InboxOutput.Note, false, DateTime.Now);
        Assert.False(linked.CopyFiles);
        Assert.Contains("ref.pdf", linked.Markdown("file"));
    }

    [Fact]
    public void NoImplicitDateActionsForInvalidExpressionsOrClosedTasks()
    {
        using var sb = new SandboxScope();
        Assert.StartsWith("00:05", InstantMath.Calculate("23:50+15min").Title);
        Assert.StartsWith("23:55", InstantMath.Calculate("00:10-15min").Title);
        Assert.Equal(SearchKind.MathError, InstantMath.Calculate(new string('8', 300)).Kind);
        var done = new TodoItem { Text = "old", IsDone = true, DueAt = DateTime.Today };
        TodoStorage.Save([done]);
        TestWindow.With((host, _) =>
        {
            var row = host.SearchSnapshot(new()).Query("t:old").First();
            Assert.Null(host.MoveSearchTask(row, DateTime.Today.AddDays(1), MovePart.Deadline).Undo);
            Assert.Equal(done.DueAt, TodoStorage.Load().Single().DueAt);
        });
    }
}

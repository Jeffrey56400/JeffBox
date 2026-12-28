using System.IO;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;
using static JeffBox.Tests.ActionRegressionTests;

namespace JeffBox.Tests;

public class InboxRestoreTests
{
    [Fact]
    public void FullBackupRetainsJournalAndResolvesNotesAndAttachmentsOnAnotherProfile()
    {
        using var original = new SandboxScope();
        var archive = Path.Combine(original.TempDir, "transfer.zip");
        var date = new DateTime(2027, 2, 1);
        var pattern = new TemplateLibrary().Save(null, "Paperwork", "## {{project}}\n- [x] File invoice");
        var plan = TemplatePlan.Prepare(pattern, new("work", "Finance"), date);
        FocusHistory.Append(new(new DateTimeOffset(date).AddHours(10), new DateTimeOffset(date).AddHours(11), null, "work"));
        TestWindow.With((w, tasks) =>
        {
            QuickCapture.SaveNote("# First note\nSource");
            QuickCapture.SaveNote("Second note");
            var outside = Path.Combine(original.TempDir, "document.pdf");
            File.WriteAllText(outside, "example received");
            var session = new InboxSession();
            session.Add([InboxClip.Reference(outside)]);
            var batch = new InboxBatch(session.Rows(), InboxOutput.Task, true, date);
            var op = w.SubmitInboxAsync(session, batch, "Travel", CancellationToken.None);
            Until(() => op.IsCompleted);
            Assert.NotNull(op.GetAwaiter().GetResult().TaskId);
            Assert.NotNull(w.GenerateProjectNote(plan, true).Undo);
            Assert.Equal(2, tasks.Count);
            Assert.True(w.SaveHours(WorkHours.Weekdays, true));
        });
        DataBackup.Export(archive);
        var preview = DataBackup.Preview(archive);
        Assert.True(preview.Verified);
        Assert.Contains(plan.Leaf, preview.QuickNotes);
        using (var choice = new DataBackup.Selection(archive))
            Assert.Contains(choice.Items, r => r.Kind == BackupPart.Draft && r.Title == "Finance");

        using var target = new SandboxScope();
        DataBackup.Restore(archive);
        Assert.True(AppSettings.Load().FocusLogEnabled);
        Assert.Equal(WorkHours.Weekdays, AppSettings.Load().PlanningHours);
        Assert.Single(FocusHistory.Get(date));
        Assert.Contains(pattern, new TemplateLibrary().Items);
        var restored = TodoStorage.Load();
        Assert.Equal("work", restored.First(t => t.Text == "File invoice").ProjectId);
        var sources = restored.SelectMany(t => t.Sources()).ToArray();
        Assert.Equal(3, sources.Length);
        Assert.All(sources, link =>
        {
            Assert.StartsWith(target.DataDir, link.FilePath);
            Assert.True(File.Exists(link.FilePath));
        });
        var items = new InboxSession().Rows();
        Assert.Equal(3, items.Count);
        var file = items.Single(r => r.Kind == InboxKind.File).Receipt!.CopyPath()!;
        Assert.StartsWith(target.DataDir, file);
        Assert.Equal("example received", File.ReadAllText(file));
    }

    [Fact]
    public void LocalNoteSearchExcludesAttachmentFolderAndKeepsQuickScopeSeparate()
    {
        using var sb = new SandboxScope();
        var plan = TemplatePlan.Prepare(new("demo", "Body", "# Journal test\nField note token"), new("", "General"), DateTime.Today);
        TestWindow.With((host, _) =>
        {
            Assert.NotNull(host.GenerateProjectNote(plan, false).Undo);
            var files = Directory.CreateDirectory(JournalNote.Folder("attachments")).FullName;
            File.WriteAllText(Path.Combine(files, "invisible.md"), "Field note token");
            QuickCapture.SaveNote("# Source\nField note token");
            var idx = host.TakeSearchIndex();
            var palette = new PaletteWindow(host.SearchSnapshot(idx), idx, host) { Opacity = 0, ShowActivated = false };
            try
            {
                palette.Show();
                palette.Query.Text = "n:Field note token";
                int Count() => palette.Results.Items.OfType<SearchResult>().Count(r => r.Kind == SearchKind.Note);
                Until(() => !palette.Field<bool>("_updating") && !palette.Field<bool>("_journalLoading") && Count() == 2);
                Assert.Contains(palette.Results.Items.OfType<SearchResult>(), r => r.Title == "Journal test");
                palette.Query.Text = "q:Field note token";
                Until(() => !palette.Field<bool>("_updating") && Count() == 1);
                Assert.Equal("Source", palette.Results.Items.OfType<SearchResult>().Single().Title);
            }
            finally { palette.Close(); host.ReleaseSearchIndex(); }
        });
    }

    [Fact]
    public void ExternalPathIsNeverRelocatedAndTraversalNamesAreRejected()
    {
        using var sb = new SandboxScope();
        var external = NoteLink.Create(Path.Combine(sb.TempDir, "file.md"), 0, "manual");
        Assert.Null(external.ManagedFolder);
        Assert.Equal(external, external.InCurrentProfile());
        Assert.Throws<InvalidDataException>(() => JournalNote.Read("../other.md"));
        Assert.Throws<InvalidDataException>(() => new InboxReceipt(Attachment: "../other.pdf").CopyPath());
        Assert.Throws<InvalidDataException>(() => new InboxReceipt(Attachment: Guid.NewGuid().ToString("N") + "/../other.pdf").CopyPath());
    }
}

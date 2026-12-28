using System.IO;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class ChecklistTests
{
    static readonly DateTime Now = new(2026, 12, 27, 8, 30, 0);

    [Fact]
    public void MixedSourceSkipsFencesClosedAndLinkedLines()
    {
        const string source = "# Review\r\n- [ ] first\r\n* [x] done\n~~~md\n- [ ] code\n~~~\n+ [ ] 15:20 testing\n1. [ ] more";
        var rows = NoteChecklist.Extract("paper", source, 0, int.MaxValue, [new("PAPER", 1, "- [ ] first")], Now);
        Assert.Equal(4, rows.Count);
        Assert.True(rows[0].Linked);
        Assert.True(rows[1].CheckedInNote);
        Assert.Equal(2, rows.Count(r => r.Selected));
        Assert.Equal("testing", rows[2].Title);
        Assert.Equal(Now.Date.AddHours(15).AddMinutes(20), rows[2].Plan.DueAt);
        Assert.Equal(6, rows[2].Source.Line);
        Assert.Equal("Review", rows[2].Source.Section);
        Assert.Empty(NoteChecklist.Extract("paper", source, 4, 5, [], Now));
    }

    [Fact]
    public void RepeatedTextRequiresReviewAndKeepsSourceSection()
    {
        const string source = "# One\n- [ ] review\n## Two\n- [ ] review";
        var rows = NoteChecklist.Extract("paper", source, 0, 20, [], Now);
        Assert.All(rows, row => Assert.True(row.Repeated && !row.Selected));
        Assert.False(rows[0].Source.Matches(rows[1].Source));
        var link = rows[1].Source with { Line = 0 };
        Assert.Equal(3, link.Locate(source));
        var repeated = Assert.Single(NoteChecklist.Extract("paper", source, 3, 3, [rows[0].Source], Now));
        Assert.True(repeated.Repeated && repeated.CanChoose);
    }

    [Fact]
    public void ExtractionIsBoundedAndCancellable()
    {
        var source = string.Join("\n", Enumerable.Repeat("- [ ] todo", 501));
        Assert.Throws<InvalidDataException>(() => NoteChecklist.Extract("paper", source, 0, int.MaxValue, [], Now));
        Assert.Throws<OperationCanceledException>(() => NoteChecklist.Extract("paper", source, 0, 2, [], Now, new(true)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BatchUsesRealStorageAndDoesNotRemoveEditedTasks(bool edit)
    {
        using var sb = new SandboxScope();
        var path = Path.Combine(sb.DataDir, "sample.md");
        const string md = "- [ ] A\n- [ ] 明天 11:30 B\n- [x] C";
        File.WriteAllText(path, md);
        var rows = NoteChecklist.Extract(path, md, 0, 8, [], Now);
        TestWindow.With((w, tasks) =>
        {
            var change = w.ImportChecklist(rows, true, out var first);
            Assert.NotNull(change.Undo);
            Assert.Equal(2, tasks.Count);
            Assert.Equal(first, tasks[0].Id);
            Assert.False(tasks[1].Remind);
            Assert.Equal("B", tasks[1].Text);
            Assert.Equal(1, tasks[1].Item.SourceNote!.Line);
            Assert.Equal(2, TodoStorage.Load().Count);
            Assert.Null(w.ImportChecklist(rows, false, out _).Undo);
            if (edit) tasks[1].Text = "edited";
            Assert.Equal(!edit, change.Undo!());
            Assert.Equal(edit ? 2 : 0, tasks.Count);
            Assert.Equal(md, File.ReadAllText(path));
            var dialog = new ChecklistWindow(path, false, rows) { ShowActivated = false, Opacity = 0 };
            dialog.Show(); WpfStaHost.Pump();
            Assert.True(dialog.Create.IsEnabled);
            dialog.Close();
        });
    }
}

using System.IO;
using System.Windows;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public sealed class PolishNoteTests
{
    [Fact]
    public void LiteralPreviewSupportsSelectionCaseAndDeletionWithoutRegexExpansion()
    {
        const string doc = "Top $1\r\n中间 $1 and $1\r\nTail $1";
        int start = doc.IndexOf("中间", StringComparison.Ordinal);
        int end = doc.IndexOf("Tail", StringComparison.Ordinal);
        var plan = NoteReplacement.Inspect(doc, start, end - start, "$1", "$2", true);
        Assert.Equal(2, plan.Count);
        Assert.Contains("L2", plan.Examples);
        Assert.DoesNotContain("Top", plan.Examples);
        Assert.DoesNotContain("Tail", plan.Examples);
        Assert.Contains("L2", NoteReplacement.Inspect("a\rb", 0, 3, "b", "B", true).Examples);
        var e = plan.Edit(true);
        Assert.Equal("Top $1\r\n中间 $2 and $2\r\nTail $1", doc.Remove(e.Start, e.Length).Insert(e.Start, e.Text));
        Assert.Equal("$2", plan.Edit(false).Text);
        Assert.Equal(" and ", NoteReplacement.Inspect(doc, start, end - start, "$1", "", true).Edit(true).Text);
        Assert.Equal(0, NoteReplacement.Inspect(doc, 0, doc.Length, "top", "X", true).Count);
        Assert.Equal(1, NoteReplacement.Inspect(doc, 0, doc.Length, "top", "X", false).Count);
        Assert.Equal(0, NoteReplacement.Inspect(doc, 0, doc.Length, "$1", "$1", false).Count);
    }

    [Fact]
    public void InspectRejectsUnboundedGrowthAndHonorsCancellation()
    {
        string repeated = new('x', 10_000);
        var plan = NoteReplacement.Inspect(repeated, 0, repeated.Length, "x", new string('a', 300), true);
        Assert.Throws<InvalidDataException>(() => plan.Edit(true));
        Assert.Equal(300, plan.Edit(false).Text.Length);
        Assert.Throws<OperationCanceledException>(() => NoteReplacement.Inspect(repeated, 0, repeated.Length, "x", "y", false, new(true)));
    }

    [Fact]
    public void EditorRejectsStalePreviewAndUndoesAllReplacementsInOneStep()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var view = new MdToolView();
            var win = new Window { Content = view, ShowActivated = false, Opacity = 0 };
            try
            {
                win.Show(); WpfStaHost.Pump();
                var editor = view.Editor;
                editor.Text = "1 rabbit\r\n2 Rabbit\r\n3 rabbit";
                var plan = NoteReplacement.Inspect(editor.Text, 0, editor.Text.Length, "rabbit", "fox", false);
                Assert.True(view.ApplyNoteEdit(plan, true));
                Assert.Equal("1 fox\r\n2 fox\r\n3 fox", editor.Text);
                Assert.True(editor.CanUndo);
                Assert.False(view.ApplyNoteEdit(plan, false));
                editor.Undo();
                Assert.Equal(plan.Original, editor.Text);
                editor.IsReadOnly = true;
                Assert.False(view.ApplyNoteEdit(plan, true));
            }
            finally { win.Close(); }
        });
    }
}

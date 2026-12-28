using System.IO;
using System.Windows;
using System.Windows.Controls;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class ProjectTemplateTests
{
    [Fact]
    public void VariablesAreLiteralAndCheckedItemsResetOnlyOutsideCode()
    {
        using var sb = new SandboxScope();
        var pattern = new ProjectTemplate("demo", "Test",
            "{{project}} {{week}} {{date}} {{weekday}}\n- [X] Test one\n~~~\n- [x] Example\n~~~\n- [ ] Test two");
        var plan = TemplatePlan.Prepare(pattern, new("id", "Roadmap {{date}}"), new DateTime(2027, 1, 1));
        Assert.Contains("Roadmap {{date}} 2026-W53 2027-01-01", plan.Text);
        Assert.Contains("- [ ] Test one", plan.Text);
        Assert.Contains("- [x] Example", plan.Text);
        Assert.Equal(2, plan.Tasks.Count);
    }

    [Fact]
    public void OwnPatternsPersistAndCannotReplaceBuiltinsOrNewerEdits()
    {
        using var sb = new SandboxScope();
        var source = new TemplateLibrary();
        Assert.Equal(6, source.Items.Count());
        var item = source.Save(null, "Demo", "draft");
        Assert.Contains(item, new TemplateLibrary().Items);
        Assert.Throws<InvalidDataException>(() => source.Save(source.Items.First(), "Demo2", "Body"));
        Assert.Throws<InvalidDataException>(() => source.Save(null, "DEMO", "Body"));
        var other = new TemplateLibrary();
        var edited = source.Save(item, "Demo", "Updated");
        Assert.Throws<IOException>(() => other.Remove(item));
        Assert.Contains(edited, new TemplateLibrary().Items);
        source.Remove(edited);
        Assert.Equal(6, new TemplateLibrary().Items.Count());
    }

    [Fact]
    public void OneNotePerProjectPatternAndDayLinksTasksWithoutScheduling()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, tasks) =>
        {
            var pattern = new ProjectTemplate("id", "Report", "- [ ] Tomorrow 10:00\n- [X] Still pending");
            var plan = TemplatePlan.Prepare(pattern, new("a", "Alpha"), DateTime.Today);
            Assert.NotEqual(plan.Leaf, TemplatePlan.Prepare(pattern, new("b", "Alpha"), DateTime.Today).Leaf);
            var path = JournalNote.FilePath(plan.Leaf);
            var saved = host.GenerateProjectNote(plan, true);
            Assert.NotNull(saved.Undo);
            Assert.True(File.Exists(path));
            Assert.Equal(2, tasks.Count);
            Assert.All(TodoStorage.Load(), t => { Assert.Null(t.DueAt); Assert.False(t.Remind); Assert.Equal(path, t.SourceNote!.FilePath); });
            Assert.Null(host.GenerateProjectNote(plan, true).Undo);
            Assert.True(saved.Undo());
            Assert.False(File.Exists(path));
            Assert.Empty(TodoStorage.Load());
            var note = host.GenerateProjectNote(plan, false);
            File.AppendAllText(path, "other");
            Assert.Throws<MdConflictException>(() => note.Undo!());
            Assert.EndsWith("other", File.ReadAllText(path));
        });
    }

    [Fact]
    public void RealTemplateWindowCreatesPreviewsAndUndoesLinkedChecklist()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, tasks) =>
        {
            var win = new TemplatesWindow(host, [new("demo", "Alpha")], "demo", null) { Opacity = 0, ShowActivated = false };
            void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            try
            {
                win.Show();
                Assert.Contains("Alpha", win.Rendered.Text);
                Click(win.New);
                win.TitleBox.Text = "Travel";
                Click((Button)win.Tokens.Children[1]);
                Assert.Equal("{{date}}", win.Raw.Text);
                win.Raw.Text += "\n- [x] Invoice";
                Click(win.SavePattern);
                Assert.Contains("- [ ] Invoice", win.Rendered.Text);
                win.LinkTasks.IsChecked = true;
                Click(win.Generate);
                Assert.Single(tasks);
                Assert.True(win.Undo.IsVisible);
                Click(win.Undo);
                Assert.Empty(tasks);
            }
            finally { win.Set("_editMode", false); win.Close(); }
        });
    }
}

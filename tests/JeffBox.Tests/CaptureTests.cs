using System.IO;
using System.Windows;
using System.Windows.Controls;
using TodoApp;
using TodoApp.Services;

namespace JeffBox.Tests;

public class CaptureTests
{
    [Fact]
    public void CaptureDraft_FailedWritePreventsShutdownWithoutDiscardingInput()
    {
        using var sb = new SandboxScope();
        TestWindow.With((w, _) =>
        {
            var capture = Open(w);
            var box = (TextBox)capture.FindName("CaptureText");
            box.Text = "preserve me";
            var directory = Directory.CreateDirectory(sb.PathInData("quick-notes"));
            using (var locked = File.Open(Path.Combine(directory.FullName, "capture.draft"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                Assert.False(w.TrySaveSession());
            Assert.Equal("preserve me",box.Text);
            Assert.True(w.TrySaveSession());
            Assert.Equal("preserve me",QuickCapture.ReadDraft().Text);
            capture.Close();
        });
    }

    [Fact]
    public void QuickNotesAndDraft_AppearInPreviewAndRestoreToAnotherFolder()
    {
        using var sb = new SandboxScope();
        string path = QuickCapture.SaveNote("# copy\nbody");
        QuickCapture.WriteDraft(true,"draft here");
        var archive = Path.Combine(sb.TempDir,"quick.zip");
        DataBackup.Export(archive);
        var preview = DataBackup.Preview(archive);
        Assert.True(preview.Verified);
        Assert.Contains(Path.GetFileName(path), preview.QuickNotes);
        Assert.True(preview.CaptureDraft);
        using var restore = new SandboxScope();
        DataBackup.Restore(archive);
        Assert.Equal("draft here",QuickCapture.ReadDraft().Text);
        var restored = Path.Combine(restore.DataDir,"quick-notes",Path.GetFileName(path));
        Assert.Equal("# copy\nbody",File.ReadAllText(restored));
    }

    static Window Open(MainWindow w)
    {
        var button = Assert.IsType<Button>(w.FindName("CaptureBtn"));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WpfStaHost.Pump();
        return w.Field<Window>("_capture");
    }

    static void Submit(Window capture)
    {
        ((Button)capture.FindName("CaptureSave")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WpfStaHost.Pump();
    }

    [Fact]
    public void Capture_TaskKeepsMainInputAndParsesTimeWhenHidden()
    {
        using var sandbox = new SandboxScope();
        TestWindow.With((w, all) =>
        {
            ((TextBox)w.FindName("InputBox")).Text = "unsent draft";
            var quick = Open(w);
            ((TextBox)quick.FindName("CaptureText")).Text = "明天 12:45 核对单据 !高\nDetails";
            Submit(quick);
            Assert.False(w.IsVisible);
            Assert.Equal("unsent draft", ((TextBox)w.FindName("InputBox")).Text);
            var row = Assert.Single(all);
            Assert.Equal("核对单据", row.Text);
            Assert.Equal(3, row.Priority);
            Assert.Equal("Details", row.Details);
            Assert.Equal(DateTime.Today.AddDays(1).AddHours(12).AddMinutes(45), row.DueAt);
            Assert.Equal(row.Id, Assert.Single(TodoStorage.Load()).Id);
        });
    }

    [Fact]
    public void Capture_MarkdownSurvivesCancellationAndDeduplicatesNamesWithoutTouchingEditor()
    {
        using var sandbox = new SandboxScope();
        const string text = "# A note\r\n\r\nMy text";
        TestWindow.With((w, _) =>
        {
            var quick = Open(w);
            ((RadioButton)quick.FindName("CaptureNote")).IsChecked = true;
            ((TextBox)quick.FindName("CaptureText")).Text = text;
            quick.Close();
        });
        TestWindow.With((w, _) =>
        {
            var quick = Open(w);
            Assert.True(((RadioButton)quick.FindName("CaptureNote")).IsChecked);
            Assert.Equal(text, ((TextBox)quick.FindName("CaptureText")).Text);
            Submit(quick);
            quick = Open(w);
            ((RadioButton)quick.FindName("CaptureNote")).IsChecked = true;
            ((TextBox)quick.FindName("CaptureText")).Text = text;
            Submit(quick);
            var files = Directory.GetFiles(sandbox.DataDir, "*.md", SearchOption.AllDirectories);
            Assert.Equal(2, files.Length);
            Assert.All(files, file => Assert.Equal(text, File.ReadAllText(file)));
            Assert.Contains(files[0], AppSettings.Current.RecentFiles);
            Assert.Null(w.Field<object?>("_mdView"));
        });
    }

    [Fact]
    public void Capture_ConflictsDetectedAcrossAllHotkeySlots()
    {
        using var sandbox = new SandboxScope();
        TestWindow.With((w, _) =>
        {
            Assert.True(Enum.TryParse<MainWindow.HkSlot>("Capture",out var slot));
            Assert.NotNull(w.TrySetSlot(slot, "Ctrl+Alt+T"));
            Assert.Null(w.TrySetSlot(slot, "Alt+Shift+P"));
            Assert.True(w.DupInOtherSlot(MainWindow.HkSlot.Search,"Alt+Shift+P"));
        });
    }
}

using System.Windows;
using System.Windows.Controls;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class SchedulePreviewTests
{
    static T Part<T>(FrameworkElement parent, string name) where T : FrameworkElement =>
        Assert.IsAssignableFrom<T>(parent.FindName(name));

    static void Click(FrameworkElement parent, string name)
    {
        var b = Part<Button>(parent, name);
        Assert.True(b.IsVisible, name);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WpfStaHost.Pump();
    }

    [Fact]
    public void ClockPrefix_CanBeScheduledOrKeptLiteralWithoutLeakingOptionsToNextTask()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, tasks) =>
        {
            host.Show();
            var input = Part<TextBox>(host, "InputBox");
            input.Text = "14:35 Team review";
            WpfStaHost.Pump();
            var bar = Part<FrameworkElement>(host, "EntryPreview");
            Assert.Contains("14:35", Part<TextBlock>(bar, "PlanLabel").Text);
            Click(bar, "ReminderButton");
            Click(host, "AddBtn");
            Assert.Equal(DateTime.Today.AddHours(14).AddMinutes(35), tasks[0].DueAt);
            Assert.True(tasks[0].Remind);
            Assert.Equal("Team review", tasks[0].Text);
            Assert.False(bar.IsVisible);

            input.Text = "15:20 Another";
            Click(host, "AddBtn");
            Assert.False(tasks[0].Remind);
            input.Text = "明天 10:45 Check !p3";
            Click(bar, "LiteralButton");
            Click(host, "AddBtn");
            Assert.Equal("明天 10:45 Check !p3", tasks[0].Text);
            Assert.Null(tasks[0].DueAt);
            Assert.False(tasks[0].Remind);
            Assert.Equal(0, tasks[0].Priority);
        });
    }

    [Fact]
    public void Capture_MultilinePreviewEscDraftAndSubmissionUseTheSameChoices()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, tasks) =>
        {
            host.Show();
            var capture = new CaptureWindow(host) { Opacity = 0, ShowActivated = false };
            capture.Show();
            Part<TextBox>(capture, "CaptureText").Text = "tomorrow 10:20 Call\nDo not lose details";
            WpfStaHost.Pump();
            var bar = Part<FrameworkElement>(capture, "CapturePreview");
            Assert.True(bar.IsVisible);
            Click(bar, "ReminderButton");
            capture.Close();
            var second = new CaptureWindow(host) { Opacity = 0, ShowActivated = false };
            try
            {
                second.Show();
                WpfStaHost.Pump();
                Assert.True(Part<FrameworkElement>(second, "CapturePreview").IsVisible);
                Click(second, "CaptureSave");
                Assert.False(tasks[0].Remind);
                Assert.Equal(DateTime.Today.AddDays(1).AddHours(10).AddMinutes(20), tasks[0].DueAt);
                Assert.Equal("Call", tasks[0].Text);
                Assert.Equal("Do not lose details", tasks[0].Details);
                Assert.Equal("", QuickCapture.ReadDraft().Text);
            }
            finally { if (second.IsVisible) second.Close(); }
        });
    }

    [Fact]
    public void Capture_PrefixUsesTodayAndNotesNeverHaveScheduleControls()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, tasks) =>
        {
            host.Show();
            var capture = new CaptureWindow(host) { Opacity = 0, ShowActivated = false };
            try
            {
                capture.Show();
                Part<TextBox>(capture, "CaptureText").Text = "21:15 Draft";
                WpfStaHost.Pump();
                var bar = Part<FrameworkElement>(capture, "CapturePreview");
                Assert.True(bar.IsVisible);
                Part<RadioButton>(capture, "CaptureNote").IsChecked = true;
                Assert.False(bar.IsVisible);
                Part<RadioButton>(capture, "CaptureTask").IsChecked = true;
                Click(capture, "CaptureSave");
                Assert.Equal(DateTime.Today.AddHours(21).AddMinutes(15), tasks[0].DueAt);
                Assert.False(tasks[0].Remind);
            }
            finally { if (capture.IsVisible) capture.Close(); }
        });
    }

    [Fact]
    public void ManualDateAndReminderTakePrecedenceInBothPreviewAndSavedTask()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, tasks) =>
        {
            host.Show();
            Part<TextBox>(host, "InputBox").Text = "Tomorrow 19:45 Call";
            Part<DateField>(host, "NewDatePicker").SelectedDate = DateTime.Today.AddDays(3);
            Part<ComboBox>(host, "NewHourCombo").SelectedIndex = 11;
            Part<ComboBox>(host, "NewMinCombo").SelectedIndex = 5;
            Part<CheckBox>(host, "NewRemindToggle").IsChecked = true;
            WpfStaHost.Pump();
            var bar = Part<FrameworkElement>(host, "EntryPreview");
            Assert.Contains("11:25", Part<TextBlock>(bar, "PlanLabel").Text);
            Click(bar, "ReminderButton");
            Assert.False(Part<CheckBox>(host, "NewRemindToggle").IsChecked);
            Click(host, "AddBtn");
            Assert.Equal(DateTime.Today.AddDays(3).AddHours(11).AddMinutes(25), tasks[0].DueAt);
            Assert.False(tasks[0].Remind);
            Assert.Equal("Call", tasks[0].Text);
        });
    }

    [Fact]
    public void Capture_ExplicitChoicesRoundTripAndOldDraftHeadersStillLoad()
    {
        using var sb = new SandboxScope();
        var folder = QuickCapture.EnsureFolder();
        foreach (var mode in Enum.GetValues<EntryChoice>())
        {
            QuickCapture.WriteDraft(false, "14:35 Draft", mode);
            Assert.Equal("T\n14:35 Draft", System.IO.File.ReadAllText(System.IO.Path.Combine(folder, "capture.draft")));
            var text = QuickCapture.ReadDraft(out var choice);
            Assert.False(text.Note);
            Assert.Equal("14:35 Draft", text.Text);
            Assert.Equal(mode, choice);
        }
        System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "capture.draft"), "T\nLegacy");
        Assert.Equal((false, "Legacy"), QuickCapture.ReadDraft(out var old));
        Assert.Equal(EntryChoice.Auto, old);
        QuickCapture.WriteDraft(true, "Note", EntryChoice.Literal);
        Assert.Equal((true, "Note"), QuickCapture.ReadDraft(out var note));
        Assert.Equal(EntryChoice.Auto, note);
    }

    [Fact]
    public void DraftMetadata_IsBoundToTheTextAndNeverBlocksReadingTheOriginal()
    {
        using var sb = new SandboxScope();
        var folder = QuickCapture.EnsureFolder();
        string draft = System.IO.Path.Combine(folder, "capture.draft");
        string state = draft + ".state";
        QuickCapture.WriteDraft(false, "16:20 Call", EntryChoice.Remind);
        Assert.True(System.IO.File.Exists(state));
        System.IO.File.WriteAllText(draft, "T\n16:20 Another");
        Assert.Equal((false, "16:20 Another"), QuickCapture.ReadDraft(out var changed));
        Assert.Equal(EntryChoice.Auto, changed);
        System.IO.File.WriteAllText(state, "bad");
        Assert.Equal((false, "16:20 Another"), QuickCapture.ReadDraft(out var invalid));
        Assert.Equal(EntryChoice.Auto, invalid);
        QuickCapture.WriteDraft(false, "16:20 Another", EntryChoice.Literal);
        QuickCapture.WriteDraft(false, "16:20 Another");
        Assert.False(System.IO.File.Exists(state));
        QuickCapture.WriteDraft(false, "16:20 Another", EntryChoice.Remind);
        QuickCapture.WriteDraft(false, "");
        Assert.False(System.IO.File.Exists(draft));
        Assert.False(System.IO.File.Exists(state));
    }

    [Fact]
    public void DraftMetadata_SurvivesAnExportAndRestoreWithTheText()
    {
        using var sb = new SandboxScope();
        const string body = "明天 16:20 会议 📝\r\nAttendees";
        QuickCapture.WriteDraft(false, body, EntryChoice.Silent);
        var archive = System.IO.Path.Combine(sb.TempDir, "capture.zip");
        DataBackup.Export(archive);
        var preview = DataBackup.Preview(archive);
        Assert.True(preview.Verified && preview.CaptureDraft);
        Assert.Empty(preview.QuickNotes);
        using var restore = new SandboxScope();
        DataBackup.Restore(archive);
        Assert.Equal((false, body), QuickCapture.ReadDraft(out var restored));
        Assert.Equal(EntryChoice.Silent, restored);
    }

    [Fact]
    public void Timeline_DialMatchesOnlyScheduledRowsAndPreviewTracksDayChanges()
    {
        using var sb = new SandboxScope();
        new AppSettings { TodoTimelineView = true, FirstRunGuideShown = true }.Save();
        TodoStorage.Save([
            new TodoItem { Text = "one", DueAt = DateTime.Today, IsDone = true, CompletedAt = DateTime.Today },
            new TodoItem { Text = "two", DueAt = DateTime.Today.AddHours(18) },
            new TodoItem { Text = "undated" }
        ]);
        TestWindow.With((host, tasks) =>
        {
            host.Show();
            WpfStaHost.Pump();
            var dial = Part<ProgressDial>(host, "FocusDial");
            Assert.Equal(.5, (double)dial.GetAnimationBaseValue(ProgressDial.FractionProperty));
            Assert.Equal("50%", Part<TextBlock>(host, "FocusRatio").Text);
            Assert.False(Part<TextBlock>(host, "DoneText").IsVisible);
            Assert.False(Part<ProgressBar>(host, "DoneBar").IsVisible);
            var box = Part<TextBox>(host, "InputBox");
            box.Text = "11:20 Meeting";
            var label = Part<TextBlock>(Part<FrameworkElement>(host, "EntryPreview"), "PlanLabel");
            string old = label.Text;
            Click(host, "TimelineNextWeek");
            Assert.NotEqual(old, label.Text);
            Click(host, "AddBtn");
            Assert.Equal(DateTime.Today.AddDays(7).AddHours(11).AddMinutes(20), tasks[0].DueAt);
            Click(host, "TimelineViewBtn");
            Assert.True(Part<ProgressBar>(host, "DoneBar").IsVisible);
            Assert.True(Part<TextBlock>(host, "DoneText").IsVisible);
        });
    }
}

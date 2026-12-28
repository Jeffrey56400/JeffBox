using System.IO;
using System.Windows.Controls;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class TranscriptTests
{
    [Theory]
    [InlineData("srt")]
    [InlineData("vtt")]
    public void TimeAndTextRoundTrip(string format)
    {
        var values = Subtitle.Parse("WEBVTT\n\n00:01.200 --> 00:04.240 align:middle\n听写一\nline two\n\n01:05.000 --> 01:08.400\nend");
        Assert.Equal(2, values.Count);
        Assert.Equal(1200, values[0].Start);
        Assert.Equal(68400, values[1].End);
        Assert.Equal(values, Subtitle.Parse(Subtitle.Export(values, format)));
        Assert.Contains("听写一", Subtitle.Export(values, "md"));
        Assert.Throws<FormatException>(() => Subtitle.Milliseconds("10:93.7"));
        Assert.Throws<FormatException>(() => Subtitle.Parse("00:02.000 --> 00:01.100\nerror"));
    }
    [Fact]
    public void CueSwitchPreservesEditsAndRejectsBlankTextOrExternalExit()
    {
        using var sb = new SandboxScope();
        var input = sb.PathInData("sample.txt");
        File.WriteAllText(input, "first\nsecond");
        TestWindow.With((host, _) =>
        {
            host.OpenToolbox("Speech", new ToolInput(Files: [input]));
            var box = host.Field<ToolboxWindow>("_toolbox");
            var page = box.ActivePage!;
            try
            {
                var list = page.Children.OfType<ListBox>().Single();
                var content = page.Children.OfType<TextBox>().Single();
                Assert.Equal(0, list.SelectedIndex);
                Assert.False(box.HasPendingWork);
                content.Text = "corrected";
                list.SelectedIndex = 1;
                WpfStaHost.Pump();
                Assert.Equal("second", content.Text);
                Assert.Equal("corrected", ((Subtitle)list.Items[0]).Text);
                content.Clear();
                list.SelectedIndex = 0;
                WpfStaHost.Pump();
                Assert.Equal(1, list.SelectedIndex);
                Assert.Equal("", content.Text);
                Assert.True(box.HasPendingWork);
                box.Home();
                Assert.False(host.TryHandleExternalQuitRequest(false));
                box.Open("Speech");
                Assert.Equal("", content.Text);
                content.Text = "second again";
                list.SelectedIndex = 0;
                Assert.Equal("corrected", content.Text);
                Assert.Equal("second again", ((Subtitle)list.Items[1]).Text);
                Assert.Equal("first\nsecond", File.ReadAllText(input));
            }
            finally { page.Set("_draft", null); box.Close(); }
        });
    }

    [Fact]
    public void PlainLinesAndWindow()
    {
        using var sb = new SandboxScope();
        Assert.Equal(5000, Subtitle.Parse("test\nretry")[1].Start);
        TestWindow.With((host, _) =>
        {
            var w = new ToolboxWindow(host) { Opacity = 0, ShowActivated = false };
            try
            {
                w.Show(); w.Open("Speech", new ToolInput(Files: null));
                Assert.Equal("Speech", w.ActivePage?.Item.Id);
                Assert.NotNull(typeof(OfflineMedia).Assembly.GetManifestResourceInfo("JeffBox.Transcribe"));
                Assert.NotNull(typeof(OfflineMedia).Assembly.GetManifestResourceInfo("JeffBox.ReadPicture"));
            }
            finally { w.Close(); }
        });
    }
}

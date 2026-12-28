using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class RefineReviewTests
{
    [Fact]
    public void LongPathsKeepTheirRootAndTailWithoutChangingTheCopyValue()
    {
        const string source = @"D:\Notes\Shared\Weekly\Sales\Review\明细📁\本周";
        string brief = PathPresenter.Shorten(source, s => s.Length <= 14);
        Assert.StartsWith("D:\\…", brief);
        Assert.EndsWith("\\本周", brief);
        Assert.Equal(source, PathPresenter.Shorten(source, _ => true));
        var utf8 = new UTF8Encoding(false, true);
        for (int i = 5; i < 40; i++)
        {
            var shortName = PathPresenter.Shorten(source + new string('好', 20) + "🍀📕", s => s.Length <= i);
            Assert.InRange(shortName.Length, 1, i);
            Assert.Equal(shortName, utf8.GetString(utf8.GetBytes(shortName)));
        }
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var input = ToolUi.Input("Source", source);
            var box = PathPresenter.Wrap(input);
            var dialog = new Window { Width = 185, Height = 110, ShowActivated = false, Opacity = 0, Content = box };
            try
            {
                dialog.Show();
                dialog.UpdateLayout();
                WpfStaHost.Pump();
                Assert.InRange(input.ActualWidth, 1, 186);
                Assert.Equal(source, input.Text);
                Assert.Equal(source, input.ToolTip);
                Assert.Contains("本周", box.Children.OfType<TextBlock>().Single().Text);
                dialog.Width = 960;
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Collapsed, box.Children.OfType<TextBlock>().Single().Visibility);
            }
            finally { dialog.Close(); }
        });
    }

    [Fact]
    public void SuspectWordsAndWholePhrasesAreExplicitAndDoNotLeakOnExport()
    {
        var row = JsonSerializer.SerializeToElement(new
        {
            Start = 4220,
            Duration = 1860,
            Text = "明显整理会议记录",
            Score = .49,
            Rejected = false,
            Language = "zh-CN",
            Words = new[] { new { Text = "明显", Score = .35 }, new { Text = "整理", Score = .65 } },
            Alternatives = new[] { "民间整理会议记录", "明天讲理会议记录", "明天整理会议记录", "明天整理会议记录" }
        });
        var cue = SpeechReview.Parse(row);
        Assert.True(cue.Review);
        var info = Assert.IsType<SpeechReview>(cue.Hints);
        Assert.Equal("明显", Assert.Single(info.Suspects));
        Assert.Equal(3, info.Candidates.Length);
        var preferred = info.Ranked("明天").First();
        Assert.Equal("明显", preferred.Before);
        Assert.Equal("明天", preferred.After);
        Assert.Equal("明天整理会议记录", preferred.Text);
        Assert.Contains("明显", Subtitle.Export([cue], "srt"));
        Assert.DoesNotContain("明天", Subtitle.Export([cue], "srt"));
        var shortForm = SpeechReview.Parse(row, false);
        Assert.Null(shortForm.Hints);
        Assert.Equal(cue.Text, shortForm.Text);
        Assert.True(shortForm.Review);
    }

    [Fact]
    public void LegacyRecognizerAndWeakWordsAreSupported()
    {
        var simple = SpeechReview.Parse(JsonSerializer.SerializeToElement(new
        {
            Start = 5,
            Duration = 0,
            Text = "Simple",
            Score = .99,
            Rejected = false
        }));
        Assert.Empty(simple.Hints!.Candidates);
        Assert.False(simple.Review);
        Assert.Equal(6, simple.End);
        var weak = SpeechReview.Parse(JsonSerializer.SerializeToElement(new
        {
            Start = 5,
            Duration = 12,
            Text = "Meet on Tuesday",
            Score = .88,
            Rejected = false,
            Words = new[] { new { Text = "Tuesday", Score = .21 } },
            Alternatives = new[] { "Meet on Thursday" }
        }));
        Assert.True(weak.Review);
        Assert.Equal("Thursday", Assert.Single(weak.Hints!.Candidates).After);
    }
}

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public sealed class PolishMediaTests
{
    [Fact]
    public void AHiddenThumbnailCannotRetainUncoveredContentWhenBatchGrowsAgain()
    {
        using var sb = new SandboxScope();
        TestWindow.With((_, _) =>
        {
            var image = ToolRaster.Render(188, 116, c => c.DrawRectangle(Brushes.White, null, new Rect(0, 0, 188, 116)));
            var a = new SourcePicture(image);
            var b = new SourcePicture(image);
            using var strip = new GuideStrip();
            strip.Display([a, b], 0);
            strip.Update(a, image);
            var cache = strip.Field<Dictionary<SourcePicture, BitmapSource>>("_thumbnails");
            static byte Blue(BitmapSource frame)
            {
                byte[] data = new byte[4];
                frame.CopyPixels(new Int32Rect(frame.PixelWidth / 2, frame.PixelHeight / 2, 1, 1), data, 4, 0);
                return data[0];
            }
            Assert.Equal(255, Blue(cache[a]));
            strip.Display([a], 0);
            a.AddMark(new PictureMark(new(.2, .2), new(.8, .8), false));
            strip.Update(a, image);
            Assert.False(cache.ContainsKey(a));
            strip.Display([a, b], 0);
            strip.Update(a, image);
            WpfStaHost.Pump();
            Assert.Equal(0, Blue(cache[a]));
            Assert.Equal(0, Blue(ToolRaster.Prepare(a, 188)));
            Assert.True(a.ChangeMark(false));
            Assert.True(a.CanRedo);
            Assert.False(b.CanRedo);
            Assert.True(a.ChangeMark(true));
            Assert.Equal(0, Blue(ToolRaster.Prepare(a, 188)));
            Assert.True(a.ChangeMark(false));
            a.AddMark(new PictureMark(new(.21, .21), new(.7, .7), false));
            Assert.False(a.ChangeMark(true));
        });
    }

    [Fact]
    public void ShiftsPreserveGapsAndRefuseOverlapOrOutOfRangeWithoutMutation()
    {
        Subtitle[] rows = [new(800, 1200, "first"), new(1700, 2200, "second", true), new(3000, 4000, "third")];
        var moved = Subtitle.Shift(rows, 1, -300);
        Assert.Equal(rows[0], moved[0]);
        Assert.Equal(1400, moved[1].Start);
        Assert.Equal(800, moved[2].Start - moved[1].End);
        Assert.True(moved[1].Review);
        Assert.Equal(-1, Subtitle.FirstConflict(moved));
        Assert.Throws<InvalidDataException>(() => Subtitle.Shift(rows, 1, -501));
        Assert.Throws<InvalidDataException>(() => Subtitle.Shift(rows, 0, -801));
        Assert.Throws<InvalidDataException>(() => Subtitle.Shift(rows, 0, long.MaxValue));
        Assert.Equal(1700, rows[1].Start);
        Assert.Equal(4000, rows[^1].End);
    }

    [Fact]
    public void PlainTextArrowsStayReadableAndMalformedTimedCuesCannotDisappear()
    {
        var simple = Subtitle.Parse("A --> B\nFollow-up");
        Assert.Equal("A --> B", simple[0].Text);
        Assert.Throws<FormatException>(() => Subtitle.Parse("00:00 --> 00:02\nfirst\n00:02 --> 00:05\nsecond"));
        Assert.Throws<FormatException>(() => Subtitle.Parse("00:00 --> 00:02\n\n00:02 --> 00:05\nsecond"));
    }
}

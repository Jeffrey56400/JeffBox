using System.Windows;
using System.Windows.Media;
using System.IO;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class StudioMediaTests
{
    [Fact]
    public void CropMaintainsSolidRedactionAndGuideReferencesDetectChanges()
    {
        using var sb = new SandboxScope();
        TestWindow.With((_, _) =>
        {
            string path = sb.PathInData("source.png");
            var image = ToolRaster.Render(180, 100, dc => dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 180, 100)));
            File.WriteAllBytes(path, ToolRaster.Encode(image));
            var photo = new SourcePicture(path) { Caption = "One", TargetAspect = 1, Watermark = "Sample" };
            photo.Marks.Add(new(new(.25, .25), new(.75, .75), false));
            var cropped = ToolRaster.Prepare(photo, 180);
            Assert.Equal(100, cropped.PixelWidth); Assert.Equal(100, cropped.PixelHeight);
            var pixels = new byte[4]; cropped.CopyPixels(new Int32Rect(50, 50, 1, 1), pixels, 4, 0);
            Assert.Equal(0, pixels[0]);
            var draft = sb.PathInData("draft.jbguide");
            GuideDraft.Save(draft, "Demo", [photo, new SourcePicture(path) { Caption = "Two" }], default);
            var doc = GuideDraft.Read(draft);
            var loaded = doc.Load(default);
            Assert.Equal(2, loaded.Count); Assert.Single(loaded[0].Marks); Assert.Equal("Two", loaded[1].Caption);
            File.WriteAllBytes(path, ToolRaster.Encode(ToolRaster.Render(180, 100, dc => dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, 180, 100)))));
            Assert.Throws<InvalidDataException>(() => doc.Load(default));
        });
    }

    [Fact]
    public void EditorSplitsGraphemesAndSpotsOverlappingTimeRanges()
    {
        var cue = new Subtitle(100, 1800, "你🙂好");
        var parts = cue.SplitAt(3);
        Assert.Equal("你🙂", parts.First.Text);
        Assert.Equal("好", parts.Second.Text);
        Assert.True(parts.Second.Review);
        Assert.Equal(-1, Subtitle.FirstConflict([parts.First, parts.Second]));
        Assert.Equal(1, Subtitle.FirstConflict([cue, parts.Second]));
        Assert.Throws<InvalidDataException>(() => new Subtitle(0, 1, "x").SplitAt(0));
    }

    [Fact]
    public void NestedSnapshotsRetainFiveAndDontCompareDifferentDirectories()
    {
        var sample = new DiskSnapshot("test", DateTime.Today, new() { { "images", 120 } }, 0, 2);
        List<DiskSnapshot> records = [];
        for (int i = 0; i < 8; i++) records = DiskSnapshot.Retain(records, sample with { When = DateTime.Today.AddDays(i) });
        Assert.Equal(5, records.Count);
        Assert.Equal(DateTime.Today.AddDays(3), records.Last().When);
        var old = sample with { Sizes = new() { { "images", 80 }, { "deleted", 90 } } };
        var entries = sample.Lines(old);
        Assert.Equal(40, entries.Single(v => v.Folder == "images").Delta);
        Assert.Equal(40, entries.Single(v => v.Folder == "deleted").Shrink);
        Assert.Null(Assert.Single(sample.Lines(old with { Root = "other" })).Prior);
        Assert.Equal([25, 10, 50, 25], DesktopLayout.CropPercent(new(-1000, 40, 800, 400), new(-800, 80, 400, 100)));
        Assert.Throws<InvalidDataException>(() => DesktopLayout.CropPercent(new(-1000, 40, 800, 400), new(0, 0, 500, 200)));
    }

    [Fact]
    public void SeeImageAndTextWithoutLaunchingAssociatedSoftware()
    {
        using var sb = new SandboxScope();
        TestWindow.With((_, _) =>
        {
            string picture = sb.PathInData("test.png"), text = sb.PathInData("long.md");
            File.WriteAllBytes(picture, ToolRaster.Encode(ToolRaster.Render(1560, 920, dc => dc.DrawRectangle(Brushes.LightBlue, null, new Rect(0, 0, 1560, 920)))));
            var result = FilePreview.Read(picture, default);
            Assert.NotNull(result.Picture);
            Assert.InRange(result.Picture.PixelWidth, 1, 1200);
            File.WriteAllText(text, new string('x', 40000));
            Assert.InRange(FilePreview.Read(text, default).Text.Length, 32768, 33000);
            Assert.ThrowsAny<OperationCanceledException>(() => FilePreview.Read(text, new(true)));
        });
    }
}

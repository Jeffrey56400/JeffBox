using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Text;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class ToolboxImageTests
{
    [Fact]
    public void RedactionIsBurnedIntoDetachedPixelsAndExportsReopen()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var white = ToolRaster.Render(160, 80, d => d.DrawRectangle(Brushes.White, null, new Rect(0, 0, 160, 80)));
            var source = new SourcePicture(white);
            source.Marks.Add(new(new(.2, .2), new(.8, .8), false));
            var output = ToolRaster.Prepare(source, 120);
            Assert.Equal(120, output.PixelWidth);
            var encoded = ToolRaster.Encode(output);
            var check = ToolRaster.Preview(encoded);
            var data = new byte[4];
            check.CopyPixels(new Int32Rect(60, 30, 1, 1), data, 4, 0);
            Assert.Equal((byte)0, data[0]);
            white.CopyPixels(new Int32Rect(60, 30, 1, 1), data, 4, 0);
            Assert.Equal((byte)255, data[0]);
            Assert.True(ToolRaster.Compress(output, 90, 4, default).Length <= 4096);
            var joined = ToolRaster.Join([source, source], false, 140, default);
            Assert.Equal(140, joined.PixelHeight);
            var strip = ToolRaster.Join([source, source, source], true, 158, default);
            Assert.Equal(158, strip.PixelWidth);
            Assert.Equal(26, strip.PixelHeight);
            Assert.Throws<InvalidDataException>(() => ToolRaster.Check(19000, 19000));
        });
    }

    [Fact]
    public void ChangedPixelsWithTheSameTimestampCannotReplaceMarkedContent()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var file = sb.PathInData("preview.png");
            var white = ToolRaster.Render(60, 60, d => d.DrawRectangle(Brushes.White, null, new Rect(0, 0, 60, 60)));
            byte[] bytes = ToolRaster.Encode(white);
            File.WriteAllBytes(file, bytes);
            var stamp = File.GetLastWriteTimeUtc(file);
            var picture = new SourcePicture(file);
            picture.Load();
            picture.Marks.Add(new(new(.15, .15), new(.8, .8), false));
            bytes[^4] ^= 1;
            File.WriteAllBytes(file, bytes);
            File.SetLastWriteTimeUtc(file, stamp);
            Assert.Throws<IOException>(() => ToolRaster.Prepare(picture, 100));
        });
    }

    [Fact]
    public void InterruptedBatchNeverPublishesOrDisturbsPreviousOutputs()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("existing.txt"), "existing");
        string folder = sb.PathInData("images");
        using (var batch = new ExportSet(folder))
        {
            batch.Write("step.txt", "test"u8.ToArray(), "steps");
            Assert.False(Directory.Exists(folder));
            Assert.ThrowsAny<OperationCanceledException>(() => batch.Publish(new(true)));
        }
        Assert.Empty(Directory.GetDirectories(sb.DataDir));
        Assert.Equal("existing", File.ReadAllText(sb.PathInData("existing.txt")));
        using var completed = new ExportSet(folder);
        completed.Write("step.txt", "done"u8.ToArray());
        completed.Publish(default);
        Assert.Equal("done", File.ReadAllText(Path.Combine(folder, "step.txt")));
        Assert.Throws<IOException>(() => new ExportSet(folder));
    }

    [Fact]
    public void GuidesWriteNewCopiesAndNeverOverwrite()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            string path = sb.PathInData("steps.pdf");
            var image = ToolRaster.Render(600, 250, d => d.DrawRectangle(Brushes.Blue, null, new Rect(0, 0, 600, 250)));
            var a = new SourcePicture(image) { Caption = "Step A" };
            a.Marks.Add(new(new(.1, .2), new(.78, .6), true));
            var b = new SourcePicture(image) { Caption = "Step B" };
            PictureGuide.ExportPdf(path, [a, b], "Demo", default);
            string raw = Encoding.ASCII.GetString(File.ReadAllBytes(path));
            Assert.StartsWith("%PDF-1.4", raw);
            Assert.Contains("/Count 2", raw);
            Assert.Contains("%%EOF", raw);
            Assert.Throws<IOException>(() => PictureGuide.ExportPdf(path, [a], "Denied", default));
            var doc = PictureGuide.ExportMarkdown(sb.DataDir, [b, a], "Guide", default);
            Assert.Contains("01  Step B", File.ReadAllText(doc));
            Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(doc)!, "images", "step-002.png")));
            var win = new ToolboxWindow(host) { Opacity = 0, ShowActivated = false };
            try
            {
                win.Show();
                foreach (var id in new[] { "Images", "Guide" })
                {
                    win.Open(id, new ToolInput(Files: [Path.Combine(Path.GetDirectoryName(doc)!, "images", "step-002.png")]));
                    Assert.Equal(id, win.ActivePage?.Item.Id);
                    WpfStaHost.Pump();
                }
            }
            finally { win.Close(); }
        });
    }
}

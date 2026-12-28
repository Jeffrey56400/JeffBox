using System.IO;
using System.IO.Compression;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class ToolboxFileTests
{
    [Fact]
    public void IdenticalBytesWithDifferentDatesRemainUnchanged()
    {
        using var sb = new SandboxScope();
        var a = Directory.CreateDirectory(sb.PathInData("a")).FullName;
        var b = Directory.CreateDirectory(sb.PathInData("b")).FullName;
        File.WriteAllText(Path.Combine(a, "sample.txt"), "same");
        File.WriteAllText(Path.Combine(b, "sample.txt"), "same");
        File.SetLastWriteTimeUtc(Path.Combine(a, "sample.txt"), new DateTime(2002, 4, 5));
        Assert.False(Assert.Single(DeliveryPlan.Inspect(b, a, false, default).Rows).Unchanged);
        Assert.True(Assert.Single(DeliveryPlan.Inspect(b, a, true, default).Rows).Unchanged);
    }

    [Fact]
    public void VerifiedPackageRejectsStaleFilesAndOmitsSensitiveExtras()
    {
        using var sb = new SandboxScope();
        string old = Directory.CreateDirectory(sb.PathInData("old")).FullName;
        string next = Directory.CreateDirectory(sb.PathInData("new")).FullName;
        void Write(string folder, string name, string text)
        {
            var path = Path.Combine(folder, name);
            File.WriteAllText(path, text); File.SetLastWriteTimeUtc(path, new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc));
        }
        Write(old, "main.csv", "x"); Write(next, "main.csv", "y");
        Write(old, "moved.csv", "abc"); Write(next, "revised.csv", "abc");
        Write(next, "private.log", "excluded"); Write(next, ".env", "excluded");
        Write(old, "missing.txt", "info");
        var meta = DeliveryPlan.Inspect(next, old, false, default);
        var full = DeliveryPlan.Inspect(next, old, true, default);
        Assert.NotEqual(meta.Rows.First(r => r.Name == "main.csv").Status, full.Rows.First(r => r.Name == "main.csv").Status);
        Assert.Equal("moved.csv", full.Rows.First(r => r.Name == "revised.csv").Prior);
        Assert.Equal(2, full.Rows.Count(r => r.Blocked));
        Assert.DoesNotContain("private.log", full.Describe());
        Assert.DoesNotContain(".env", full.Describe());
        Assert.DoesNotContain("missing.txt", full.Describe());
        full.Rows.Single(r => r.Name == "revised.csv").Included = false;
        Assert.DoesNotContain("revised.csv", full.Describe());
        full.Rows.Single(r => r.Name == "revised.csv").Included = true;
        Assert.Single(full.Missing("main.csv;missing.txt"));
        var dest = sb.PathInData("package.zip");
        Assert.Throws<InvalidDataException>(() => meta.Export(dest, "", default));
        Assert.Throws<InvalidDataException>(() => full.Export(dest, "missing.txt", default));
        Assert.Throws<InvalidDataException>(() => full.Export(Path.Combine(next, "bad.zip"), "", default));
        full.Export(dest, "main.csv", default);
        using (var z = ZipFile.OpenRead(dest))
            Assert.Equal(new[] { "main.csv", "revised.csv" }, z.Entries.Select(e => e.FullName).ToArray());
        Write(next, "main.csv", "z");
        var other = sb.PathInData("second.zip");
        Assert.Throws<InvalidDataException>(() => full.Export(other, "", default));
        Assert.False(File.Exists(other));
        Assert.Throws<IOException>(() => full.Export(dest, "", default));
    }

    [Fact]
    public void RenamingChecksCollisionPreservesManualEditsAndCanUndo()
    {
        using var sb = new SandboxScope();
        string a = sb.PathInData("a.md"), b = sb.PathInData("b.md");
        File.WriteAllText(a, "a"); File.WriteAllText(b, "b");
        var collision = new OrganizationPlan([a, b], sb.DataDir, "fixed", false, false, false, FileGrouping.Flat, false);
        Assert.All(collision.Rows, r => Assert.True(r.Conflict));
        Assert.Throws<IOException>(() => collision.Apply(default));
        var copy = new OrganizationPlan([a, b], sb.DataDir, "pack", false, true, true, FileGrouping.Extension, false);
        var undo = copy.Apply(default);
        Assert.True(File.Exists(a));
        File.AppendAllText(copy.Rows[1].Destination, "edited");
        Assert.False(undo(default));
        Assert.True(File.Exists(copy.Rows[0].Destination));
        var rename = new OrganizationPlan([a, b], "", "x", false, true, true, FileGrouping.Flat, true);
        var reverse = rename.Apply(default);
        Assert.False(File.Exists(a));
        Assert.True(reverse(default));
        Assert.Equal("b", File.ReadAllText(b));
        Assert.Throws<InvalidDataException>(() => new OrganizationPlan([a], sb.DataDir, "../escape", false, true, true, FileGrouping.Flat, false));
    }

    [Fact]
    public void StorageSnapshotsAreReadOnlyAndSkipLinkedFiles()
    {
        using var sb = new SandboxScope();
        Directory.CreateDirectory(sb.PathInData("logs"));
        string file = sb.PathInData(@"logs\app.txt");
        File.WriteAllText(file, "begin");
        var a = DiskSnapshot.Scan(sb.DataDir, default);
        File.AppendAllText(file, "more");
        var b = DiskSnapshot.Scan(sb.DataDir, default);
        Assert.Equal(4, b.Diff(a).Single(row => row.Name == "logs").Change);
        FsWalk.IsLinkOverride = path => path.EndsWith("logs") ? true : null;
        try
        {
            var after = DiskSnapshot.Scan(sb.DataDir, default);
            Assert.True(after.Skipped > 0);
            Assert.DoesNotContain("logs", after.Sizes.Keys);
        }
        finally { FsWalk.IsLinkOverride = null; }
        Assert.Equal("beginmore", File.ReadAllText(file));
    }

    [Fact]
    public void FilePagesOpenFromToolsWithoutScanningOnStartup()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var w = new ToolboxWindow(host) { ShowActivated = false, Opacity = 0 };
            try
            {
                w.Show();
                foreach (var key in new[] { "Deliver", "Growth", "Paths", "Organize" })
                {
                    w.Open(key);
                    WpfStaHost.Pump();
                    Assert.Equal(key, w.ActivePage?.Item.Id);
                    Assert.False(w.ActivePage!.Running);
                }
            }
            finally { w.Close(); }
        });
    }
}

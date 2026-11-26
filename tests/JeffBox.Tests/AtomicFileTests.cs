using System.IO;
using System.Text;
using TodoApp.Services;

namespace JeffBox.Tests;

public class AtomicFileTests
{
    [Fact]
    public void WriteAllText_DefaultUtf8NoBom_CreatesAndReplacesAtomically()
    {
        using var sb = new SandboxScope();
        var target = sb.PathInData("nested/dir/sample.txt");

        AtomicFile.WriteAllText(target, "hello 世界");
        var bytes = File.ReadAllBytes(target);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Equal("hello 世界", File.ReadAllText(target, Encoding.UTF8));

        AtomicFile.WriteAllText(target, "updated 内容");
        Assert.Equal("updated 内容", File.ReadAllText(target, Encoding.UTF8));

        var leftovers = Directory.GetFiles(Path.GetDirectoryName(target)!, "*.tmp");
        Assert.Empty(leftovers);
    }

    [Fact]
    public void WriteAllText_ExplicitBomEncoding_PreservesBom()
    {
        using var sb = new SandboxScope();
        var target = sb.PathInData("with_bom.md");

        AtomicFile.WriteAllText(target, "# 标题", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var bytes = File.ReadAllBytes(target);
        Assert.True(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Equal("# 标题", File.ReadAllText(target, Encoding.UTF8));
    }

    [Fact]
    public void WriteAllBytes_WritesAndOverwritesExactBytes()
    {
        using var sb = new SandboxScope();
        var target = sb.PathInData("blob.bin");
        var data1 = new byte[] { 1, 2, 3, 4 };
        var data2 = new byte[] { 9, 8, 7 };

        AtomicFile.WriteAllBytes(target, data1);
        Assert.Equal(data1, File.ReadAllBytes(target));

        AtomicFile.WriteAllBytes(target, data2);
        Assert.Equal(data2, File.ReadAllBytes(target));
    }

    [Fact]
    public async Task ReadAllTextWithRetry_SucceedsAfterTransientExclusiveLock()
    {
        using var sb = new SandboxScope();
        var target = sb.PathInData("locked.json");
        AtomicFile.WriteAllText(target, "{\"ok\":true}");

        var lockedSignal = new ManualResetEventSlim(false);
        var holder = Task.Run(() =>
        {
            using var fs = new FileStream(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            lockedSignal.Set();
            Thread.Sleep(120);
        });

        lockedSignal.Wait();
        var content = AtomicFile.ReadAllTextWithRetry(target);
        await holder;

        Assert.Equal("{\"ok\":true}", content);
    }
}

using System.Diagnostics;
using System.IO;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class OutputWatcherTests
{
    static Process Child(int code) => Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
    { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden, CreateNoWindow = true, ArgumentList = { "/D", "/C", "exit", code.ToString() } })!;

    [Fact]
    public async Task ExistingOutputAndOldMarkerNeverCountAsSuccess()
    {
        using var sb = new SandboxScope();
        string file = sb.PathInData("output.txt"), marker = sb.PathInData("ready.txt");
        File.WriteAllText(file, "past"); File.WriteAllText(marker, "past");
        var target = new WatchTarget("Demo", file, marker, TimeSpan.FromSeconds(8), false, false);
        var watch = new OutputWatcher(target);
        var work = watch.Observe(Child(0), target.Snapshot(), 15);
        await Task.Delay(120);
        Assert.True(watch.Active);
        File.WriteAllText(file, "actual new result");
        await Task.Delay(115);
        Assert.True(watch.Active);
        File.WriteAllText(marker, "Ready now");
        await work;
        Assert.Equal(WatchState.Ready, watch.State);
        Assert.Equal(0, watch.Code);
        Assert.False(watch.Active);
    }
    [Theory]
    [InlineData(0, true)]
    [InlineData(14, false)]
    public async Task ExitStatusRecordedSeparately(int code, bool clean)
    {
        var target = new WatchTarget("example", null, null, TimeSpan.FromSeconds(5), false, false);
        var watch = new OutputWatcher(target);
        await watch.Observe(Child(code), target.Snapshot(), 10);
        Assert.Equal(clean ? WatchState.Exited : WatchState.Failed, watch.State);
        Assert.Equal(code, watch.Code);
    }
    [Fact]
    public async Task TimeoutAndCancelNeverKillTheWorker()
    {
        using var sb = new SandboxScope();
        var target = new WatchTarget("example", sb.PathInData("missing"), null, TimeSpan.FromMilliseconds(110), false, false);
        var timeout = new OutputWatcher(target);
        await timeout.Observe(null, target.Snapshot(), 10);
        Assert.Equal(WatchState.Timeout, timeout.State);
        var cancel = new OutputWatcher(target);
        var watching = cancel.Observe(Process.GetCurrentProcess(), target.Snapshot(), 20);
        cancel.Stop(); await watching;
        Assert.Equal(WatchState.Cancelled, cancel.State);
        var ready = new OutputWatcher(target with { Timeout = TimeSpan.FromSeconds(4) });
        var run = ready.Observe(null, target.Snapshot(), 10);
        File.WriteAllText(target.Output!, "done");
        await run;
        Assert.Equal(WatchState.Review, ready.State);
    }
    [Fact]
    public async Task AFolderIgnoresOldOutputsSubdirectoriesPartialFilesAndItsOwnMarker()
    {
        using var sb = new SandboxScope();
        string folder = Directory.CreateDirectory(sb.PathInData("out")).FullName;
        var marker = Path.Combine(folder, "status.done");
        var target = new WatchTarget("Batch", folder, marker, TimeSpan.FromSeconds(7), false, false, "*.txt");
        var item = new OutputWatcher(target);
        File.WriteAllText(Path.Combine(folder, "unchanged.txt"), "before");
        var run = item.Observe(null, target.Snapshot(), 20);
        File.WriteAllText(marker, "ready");
        File.WriteAllText(Path.Combine(folder, "progress.tmp"), "working");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "nested")).FullName, "a"), "nested");
        await Task.Delay(340);
        Assert.True(item.Active);
        var output = Path.Combine(folder, "01.txt");
        using (var held = File.Create(output))
        {
            held.Write("content"u8); held.Flush();
            File.WriteAllText(Path.Combine(folder, "02.txt"), "second file");
            await Task.Delay(180);
            Assert.True(item.Active);
        }
        await Task.Delay(180);
        Assert.True(item.Active);
        File.WriteAllText(marker, "after both outputs closed");
        await run;
        Assert.Equal(WatchState.Ready, item.State);
        Assert.Equal(new[] { output, Path.Combine(folder, "02.txt") }, item.Outputs);
    }

    [Theory]
    [InlineData("", (int)WatchState.Review)]
    [InlineData("*.mp4;cover.???", (int)WatchState.Ready)]
    public async Task DirectoryRequiresExpectedFilesAndALateMarker(string pattern,int expected)
    {
        using var sb=new SandboxScope();
        string dir=Directory.CreateDirectory(sb.PathInData("media")).FullName;
        string marker=Path.Combine(dir,"job.done");
        var t=new WatchTarget("Video",dir,marker,TimeSpan.FromSeconds(4),false,false,pattern);
        var watch=new OutputWatcher(t);
        var job=watch.Observe(null,t.Snapshot(),15);
        File.WriteAllText(marker,"old");
        File.WriteAllText(Path.Combine(dir,"progress.log"),"not a video");
        await Task.Delay(140);
        Assert.True(watch.Active);
        File.WriteAllText(Path.Combine(dir,"demo.MP4"),"movie");
        await Task.Delay(130);
        Assert.True(watch.Active);
        File.WriteAllText(Path.Combine(dir,"cover.jpg"),"image");
        await Task.Delay(120);
        Assert.True(watch.Active);
        File.WriteAllText(marker,"all outputs complete");
        await job;
        Assert.Equal((WatchState)expected,watch.State);
        Assert.Equal(2,watch.Outputs.Length);
        Assert.DoesNotContain(watch.Outputs,s=>s.EndsWith(".log"));
        var explicitLog=t with {Pattern="*.log"};
        Assert.Single(explicitLog.Snapshot().Files!);
        Assert.Throws<InvalidDataException>(()=>(t with {Pattern="../*.jpg"}).Snapshot());
    }

    [Fact]
    public void WatchPageCanOutliveTheToolWindow()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            host.OpenToolbox("Watch");
            Assert.Equal("Watch", host.Field<ToolboxWindow>("_toolbox").ActivePage?.Item.Id);
            var target = new WatchTarget("example", sb.PathInData("result"), null, TimeSpan.FromMinutes(10), false, false);
            var item = host.StartObservation(target, target.Snapshot(), null);
            host.Field<ToolboxWindow>("_toolbox").Close();
            Assert.True(item.Active);
            item.Stop();
            ActionRegressionTests.Until(() => !item.Active);
            Assert.Equal(WatchState.Cancelled, item.State);
        });
    }
}

using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using TodoApp;
using TodoApp.Services;

namespace JeffBox.Tests;

// 回归测试：shell 组 2026-11-30 审计修复（IPC 限流、单实例唤醒失败提示、热键采集框健壮性）
public class Fix1130ShellTests
{
    // ---------- 修复项 1：命名管道协议上限 ----------

    [Fact]
    public async Task SingleInstanceIpc_OverlongLineWithoutNewline_DropsWholeConnection()
    {
        using var sb = new SandboxScope();
        var suffix = ".toolong." + Guid.NewGuid().ToString("N")[..8];
        var wakeTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var server = SingleInstanceIpc.StartServer(suffix, _ => wakeTcs.TrySetResult());

        using var client = new NamedPipeClientStream(".", SingleInstanceIpc.GetPipeName(suffix), PipeDirection.Out);
        await client.ConnectAsync(2000);
        try
        {
            // 单行 9KB 无换行：超过单行长度上限，服务端必须断开整条连接（含其后的指令），不得照常投递
            await client.WriteAsync(Encoding.UTF8.GetBytes(new string('A', 9000)));
            await client.WriteAsync(Encoding.UTF8.GetBytes("\nSHOW\n"));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // 服务端提前断开导致写入失败也属合理路径；断言以“未投递”为准
        }
        client.Close(); // EOF：旧实现（只限行数）会在此走完读取并照常唤醒

        var delivered = await Task.WhenAny(wakeTcs.Task, Task.Delay(2500)) == wakeTcs.Task;
        Assert.False(delivered, "无换行的超长行应导致整条连接被丢弃，而不是照常唤醒主实例");
    }

    [Fact]
    public async Task SingleInstanceIpc_LimitsCommandLinesPerConnection()
    {
        using var sb = new SandboxScope();
        var suffix = ".lines." + Guid.NewGuid().ToString("N")[..8];
        var received = new List<string>();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var server = SingleInstanceIpc.StartServer(suffix, files =>
        {
            lock (received)
                received.AddRange(files);
            done.TrySetResult();
        });

        // 超过单连接指令行数上限：多余文件必须被丢弃
        using (var client = new NamedPipeClientStream(".", SingleInstanceIpc.GetPipeName(suffix), PipeDirection.Out))
        {
            await client.ConnectAsync(2000);
            try
            {
                using (var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true })
                {
                    for (int i = 0; i < 70; i++)
                        writer.WriteLine("OPEN\tline-limit-" + i + ".md");
                } // writer/client 依次 Dispose 即向服务端发送 EOF
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // 服务端达到行数上限后主动断开属合理路径；断言以实际投递内容为准
            }
        }

        Assert.True(await Task.WhenAny(done.Task, Task.Delay(3000)) == done.Task, "Timed out waiting for IPC delivery");
        lock (received)
        {
            Assert.Equal(64, received.Count);
            Assert.DoesNotContain("line-limit-64.md", received);
        }
    }

    [Fact]
    public async Task SingleInstanceIpc_LimitsGlobalConcurrentConnections()
    {
        using var sb = new SandboxScope();
        var suffix = ".conc." + Guid.NewGuid().ToString("N")[..8];
        var received = new List<string>();
        using var server = SingleInstanceIpc.StartServer(suffix, files =>
        {
            lock (received)
                received.AddRange(files);
        });

        var idle = new List<NamedPipeClientStream>();
        try
        {
            // 先占满全局并发连接配额（只连不发，各自占用一个处理任务）
            for (int i = 0; i < 8; i++)
            {
                var c = new NamedPipeClientStream(".", SingleInstanceIpc.GetPipeName(suffix), PipeDirection.Out);
                await c.ConnectAsync(2000);
                idle.Add(c);
            }
            await Task.Delay(500); // 等服务端把 8 条连接全部交给处理任务并计数

            // 第 9 条连接应被直接断开，其指令不得投递
            using (var extra = new NamedPipeClientStream(".", SingleInstanceIpc.GetPipeName(suffix), PipeDirection.Out))
            {
                await extra.ConnectAsync(2000);
                try
                {
                    using (var writer = new StreamWriter(extra, new UTF8Encoding(false)) { AutoFlush = true })
                    {
                        writer.WriteLine("SHOW");
                        writer.WriteLine("OPEN\tshould-not-arrive.md");
                    } // writer/extra 依次 Dispose 即向服务端发送 EOF
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                    // 连接被服务端拒绝时写入可能失败，属合理路径
                }
            }

            await Task.Delay(1500);
            lock (received)
                Assert.Empty(received);
        }
        finally
        {
            foreach (var c in idle)
                c.Dispose();
        }
    }

    // ---------- 修复项 2：单实例落败方唤醒失败要留痕并给用户可见提示 ----------

    [Fact]
    public void SingleInstanceSendFailure_LogsWarningAndShowsUserVisiblePrompt()
    {
        using var sb = new SandboxScope();
        var prevLang = Loc.Lang;
        Loc.Init("zh");
        string? shownMessage = null;
        string? shownTitle = null;
        App.ShowSystemMessageBoxForTests = (msg, title) => { shownMessage = msg; shownTitle = title; };
        try
        {
            // 修复前：发送失败被静默吞掉（不检查返回值、无日志、无提示）
            var notify = typeof(App).GetMethod("NotifySendToRunningInstanceFailed",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.True(notify != null,
                "单实例落败方发送失败应有统一处理（写警告日志 + 用户可见提示），而不是静默 Shutdown");

            notify!.Invoke(null, null);

            Assert.Equal(Loc.Get("Shell.IpcWakeFailed"), shownMessage);
            Assert.Equal(Loc.Get("Shell.IpcWakeFailedTitle"), shownTitle);
            var log = File.ReadAllText(AppLog.LogPath);
            Assert.Contains("[WARN]", log);
            Assert.Contains("App.SingleInstance", log);
        }
        finally
        {
            App.ShowSystemMessageBoxForTests = null;
            Loc.Init(prevLang);
        }
    }
}

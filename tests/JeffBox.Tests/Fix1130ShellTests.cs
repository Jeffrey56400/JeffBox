using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;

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

    /// <summary>轮询等待条件成立（上限 timeoutMs，返回是否等到）：用服务端的计数做握手，不靠固定 sleep。</summary>
    static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            await Task.Delay(20);
        return condition();
    }

    [Fact]
    public async Task SingleInstanceIpc_DeliversAllSeventyFilesInOneBatch()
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

        // 一次投递 70 个文件：全部送达、顺序不变、没有重复（修复前 SHOW 也计入 64 行上限，只投递前 63 个）
        using (var client = new NamedPipeClientStream(".", SingleInstanceIpc.GetPipeName(suffix), PipeDirection.Out))
        {
            await client.ConnectAsync(2000);
            using (var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true })
            {
                writer.WriteLine("SHOW");
                for (int i = 0; i < 70; i++)
                    writer.WriteLine("OPEN\tbatch-" + i + ".md");
            } // writer/client 依次 Dispose 即向服务端发送 EOF
        }

        Assert.True(await Task.WhenAny(done.Task, Task.Delay(3000)) == done.Task, "Timed out waiting for IPC delivery");
        lock (received)
        {
            Assert.Equal(Enumerable.Range(0, 70).Select(i => "batch-" + i + ".md"), received);
        }
    }

    [Fact]
    public async Task SingleInstanceIpc_OverCapBatch_FailsExplicitly_WithoutDuplicates()
    {
        using var sb = new SandboxScope();
        var suffix = ".cap." + Guid.NewGuid().ToString("N")[..8];
        var received = new List<string>();
        int wakes = 0;
        using var server = SingleInstanceIpc.StartServer(suffix, files =>
        {
            Interlocked.Increment(ref wakes);
            lock (received)
                received.AddRange(files);
        });
        int cap = SingleInstanceIpc.MaxOpenFilesPerClient;
        Assert.True(cap >= 1024, "单连接文件数上限应与命令行长度相称（≥1024）");
        var tooMany = Enumerable.Range(0, cap + 1).Select(i => $"overflow-{i}.md").ToArray();

        // 客户端一侧：超过上限必须是明确的失败，而不是「成功返回但少开了文件」，也不得投递任何文件
        var result = SingleInstanceIpc.TrySendToRunningInstance(suffix, tooMany, timeoutMs: 1500);
        Assert.Equal(IpcSendResult.TooManyFiles, result);
        Assert.Equal(0, Volatile.Read(ref wakes));
        Assert.Empty(received);

        // 服务端一侧：别的（旧版/手工）客户端直接发超限批次时，整包作废而不是截断后部分投递
        using (var client = new NamedPipeClientStream(".", SingleInstanceIpc.GetPipeName(suffix), PipeDirection.Out))
        {
            await client.ConnectAsync(2000);
            using (var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true })
            {
                writer.WriteLine("SHOW");
                foreach (var f in tooMany)
                    writer.WriteLine("OPEN\t" + f);
            }
        }
        // 等服务端处理完这条连接：要么按整包作废计入 dropped，要么（修复前）部分投递触发了 wake
        Assert.True(await WaitUntilAsync(() => Volatile.Read(ref wakes) > 0 || server.DroppedClientsForTests > 0),
            "Timed out waiting for the server to handle the over-cap batch");
        Assert.Equal(0, Volatile.Read(ref wakes));
        Assert.Empty(received);
        Assert.Equal(1, server.DroppedClientsForTests);
    }

    [Fact]
    public async Task SingleInstanceIpc_WriteFailureAfterShow_DoesNotResendWholePayload()
    {
        using var sb = new SandboxScope();
        var suffix = ".resend." + Guid.NewGuid().ToString("N")[..8];
        int connections = 0;
        using var stop = new CancellationTokenSource();

        // 假服务端：每条连接读到第一段数据（SHOW）后立刻断开，模拟服务端在 SHOW 之后丢弃连接；
        // 之后继续接受重连，用来观察客户端有没有把整包重发（修复前每 40ms 重发一次直到超时）
        async Task AcceptLoop()
        {
            while (!stop.IsCancellationRequested)
            {
                NamedPipeServerStream? server = null;
                try
                {
                    server = new NamedPipeServerStream(SingleInstanceIpc.GetPipeName(suffix), PipeDirection.In,
                        NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(stop.Token);
                    Interlocked.Increment(ref connections);
                    _ = Task.Run(async () =>
                    {
                        using var s = server;
                        try
                        {
                            // 客户端先单独写出 SHOW\n：精确读走这 6 字节后断开，客户端后续的 OPEN 写入失败
                            await s.ReadExactlyAsync(new byte[6].AsMemory(), stop.Token);
                        }
                        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or EndOfStreamException) { }
                        // 离开 using 即断开：客户端后续的 OPEN 写入失败
                    });
                }
                catch (OperationCanceledException) { server?.Dispose(); break; }
                catch (IOException) { server?.Dispose(); await Task.Delay(10); }
            }
        }

        var accept = Task.Run(AcceptLoop);
        try
        {
            // 载荷远超管道缓冲：SHOW 写出后的后续写入必然撞上服务端断开
            var files = Enumerable.Range(0, SingleInstanceIpc.MaxOpenFilesPerClient)
                .Select(i => $"C:\\notes\\{i}-{new string('x', 1000)}.md").ToArray();
            var result = SingleInstanceIpc.TrySendToRunningInstance(suffix, files, timeoutMs: 1500);

            Assert.Equal(IpcSendResult.Unreachable, result); // 写入阶段失败：明确失败
            // 修复前：客户端每 40ms 重发整包直到超时，这里会等到第二条连接
            await WaitUntilAsync(() => Volatile.Read(ref connections) > 1, timeoutMs: 500);
            Assert.Equal(1, Volatile.Read(ref connections));  // 没有重发整包
        }
        finally
        {
            stop.Cancel();
            await accept;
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
            // 握手：等服务端把这 8 条连接全部交给处理任务并计数（原来是固定等 500ms，重载的 runner 上会抖动）
            Assert.True(await WaitUntilAsync(() => server.ActiveClientsForTests == 8),
                "Server did not pick up the 8 idle connections");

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
            // 握手：等第 9 条连接被服务端按并发上限拒绝并计入 dropped（原来是固定等 1500ms 再断言没收到）
            Assert.True(await WaitUntilAsync(() => server.DroppedClientsForTests == 1),
                "The 9th connection was not rejected by the concurrency limit");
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
        var prevFiles = App.PendingOpenFiles.ToArray();
        try
        {
            // 修复前：发送失败被静默吞掉（不检查返回值、无日志、无提示）
            var notify = typeof(App).GetMethod("NotifySendToRunningInstanceFailed",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.True(notify != null,
                "单实例落败方发送失败应有统一处理（写警告日志 + 用户可见提示），而不是静默 Shutdown");

            // 本次确实有要打开的文件：提示要点明文件未被打开
            App.PendingOpenFiles.Clear();
            App.PendingOpenFiles.Add("C:\\notes\\a.md");
            notify!.Invoke(null, null);

            Assert.Equal(Loc.Get("Shell.IpcWakeFailed"), shownMessage);
            Assert.Equal(Loc.Get("Shell.IpcWakeFailedTitle"), shownTitle);
            var log = File.ReadAllText(AppLog.LogPath);
            Assert.Contains("[WARN]", log);
            Assert.Contains("App.SingleInstance", log);
        }
        finally
        {
            App.PendingOpenFiles.Clear();
            foreach (var f in prevFiles) App.PendingOpenFiles.Add(f);
            App.ShowSystemMessageBoxForTests = null;
            Loc.Init(prevLang);
        }
    }

    [Fact]
    public void WakeFailedWithoutPendingFiles_DoesNotClaimFilesWereNotOpened()
    {
        using var sb = new SandboxScope();
        var prevLang = Loc.Lang;
        Loc.Init("zh");
        string? shownMessage = null;
        string? shownTitle = null;
        App.ShowSystemMessageBoxForTests = (msg, title) => { shownMessage = msg; shownTitle = title; };
        var prevFiles = App.PendingOpenFiles.ToArray();
        try
        {
            var notify = typeof(App).GetMethod("NotifySendToRunningInstanceFailed",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;

            // 裸 SHOW 唤醒失败（快捷方式二次启动等）：本次没有要打开的文件，不得说「文件未被打开」
            App.PendingOpenFiles.Clear();
            notify.Invoke(null, null);
            Assert.Equal(Loc.Get("Shell.IpcWakeFailedNoFiles"), shownMessage);
            Assert.NotEqual(Loc.Get("Shell.IpcWakeFailed"), shownMessage);
            Assert.DoesNotContain("文件", shownMessage);
            Assert.Equal(Loc.Get("Shell.IpcWakeFailedTitle"), shownTitle);

            Loc.Init("en");
            shownMessage = null;
            notify.Invoke(null, null);
            Assert.Equal(Loc.Get("Shell.IpcWakeFailedNoFiles"), shownMessage);
            Assert.DoesNotContain("files you opened", shownMessage);
            Assert.False(string.IsNullOrWhiteSpace(shownMessage));
        }
        finally
        {
            App.PendingOpenFiles.Clear();
            foreach (var f in prevFiles) App.PendingOpenFiles.Add(f);
            App.ShowSystemMessageBoxForTests = null;
            Loc.Init(prevLang);
        }
    }

    [Fact]
    public void OpenFilesOverflow_ShowsFittingPrompt_WithLimitIncluded()
    {
        using var sb = new SandboxScope();
        var prevLang = Loc.Lang;
        Loc.Init("zh");
        string? shownMessage = null;
        string? shownTitle = null;
        App.ShowSystemMessageBoxForTests = (msg, title) => { shownMessage = msg; shownTitle = title; };
        try
        {
            // 超过单连接上限是另一种失败：文案要说明上限且中英占位符一致，不能复用「无法连接实例」
            var notify = typeof(App).GetMethod("NotifyOpenFilesOverflow",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.NotNull(notify);
            notify!.Invoke(null, [SingleInstanceIpc.MaxOpenFilesPerClient]);

            Assert.Equal(Loc.F("Shell.IpcTooManyFilesFmt", SingleInstanceIpc.MaxOpenFilesPerClient), shownMessage);
            Assert.Contains(((int)SingleInstanceIpc.MaxOpenFilesPerClient).ToString(), shownMessage);
            Assert.Equal(Loc.Get("Shell.IpcWakeFailedTitle"), shownTitle);

            Loc.Init("en");
            shownMessage = null;
            notify.Invoke(null, [SingleInstanceIpc.MaxOpenFilesPerClient]);
            Assert.Equal(Loc.F("Shell.IpcTooManyFilesFmt", SingleInstanceIpc.MaxOpenFilesPerClient), shownMessage);
            Assert.Contains(((int)SingleInstanceIpc.MaxOpenFilesPerClient).ToString(), shownMessage);
            Assert.DoesNotContain("{0}", shownMessage);
        }
        finally
        {
            App.ShowSystemMessageBoxForTests = null;
            Loc.Init(prevLang);
        }
    }

    // ---------- 修复项 3：热键采集框在 LL 钩子被系统摘除后的健壮性 ----------

    static Window CreateHotkeyHostWindow(out StackPanel host)
    {
        var win = new Window { Width = 620, Height = 200, ShowActivated = false };
        host = new StackPanel();
        win.Content = host;
        Application.Current.MainWindow = win;
        win.Show();
        WpfStaHost.Pump();
        return win;
    }

    static (bool Handled, KeyEventArgs Args) RaiseKey(Border box, Key key, RoutedEvent? routed = null)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromDependencyObject(box), 0, key)
        {
            RoutedEvent = routed ?? Keyboard.PreviewKeyDownEvent,
        };
        box.RaiseEvent(args);
        return (args.Handled, args);
    }

    static (FieldInfo Hook, FieldInfo Pressed, MethodInfo Install) HotkeyBoxReflections() =>
    (
        typeof(HotkeyBox).GetField("_llHook", BindingFlags.NonPublic | BindingFlags.Instance)!,
        typeof(HotkeyBox).GetField("_pressedVks", BindingFlags.NonPublic | BindingFlags.Instance)!,
        typeof(HotkeyBox).GetMethod("InstallHook", BindingFlags.NonPublic | BindingFlags.Instance)!
    );

    [Fact]
    public void HotkeyBox_EscExitsCapture_EvenWhenHookWasSilentlyRemoved()
    {
        WpfStaHost.Run(() =>
        {
            var win = CreateHotkeyHostWindow(out var host);
            var hb = new HotkeyBox();
            try
            {
                host.Children.Add(hb);
                WpfStaHost.Pump();
                var box = (Border)hb.FindName("Box")!;
                Assert.True(box.Focus());
                WpfStaHost.Pump();
                Assert.True(box.IsKeyboardFocused);

                // 模拟钩子被系统因回调超时静默摘除：句柄仍非零，但钩子已不存在
                var (hookField, _, _) = HotkeyBoxReflections();
                hookField.SetValue(hb, (IntPtr)0x515);

                var (handled, _) = RaiseKey(box, Key.Escape);
                WpfStaHost.Pump();

                Assert.True(handled);
                Assert.False(box.IsKeyboardFocused,
                    "钩子失效后 Esc 也必须能退出采集（修复前被句柄非零的提前 return 挡住）");
            }
            finally
            {
                host.Children.Remove(hb);
                WpfStaHost.Pump();
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public void HotkeyBox_FallbackCapturesWhenHookDead_AndSkipsWhenHookSawTheKey()
    {
        WpfStaHost.Run(() =>
        {
            var win = CreateHotkeyHostWindow(out var host);
            var hb = new HotkeyBox();
            var (hookField, pressedField, installHook) = HotkeyBoxReflections();
            try
            {
                host.Children.Add(hb);
                WpfStaHost.Pump();
                var box = (Border)hb.FindName("Box")!;
                Assert.True(box.Focus());
                WpfStaHost.Pump();

                installHook.Invoke(hb, null);
                Assert.NotEqual(IntPtr.Zero, (IntPtr)hookField.GetValue(hb)!);
                var comboText = (TextBlock)hb.FindName("ComboText")!;
                Assert.NotEqual("T", comboText.Text);

                // 钩子健在且已处理过本键（普通放行的组合，键码在 _pressedVks 中）→ 兜底不得重复录入
                var pressed = (HashSet<int>)pressedField.GetValue(hb)!;
                pressed.Add(0x54); // VK_T
                RaiseKey(box, Key.T);
                WpfStaHost.Pump();
                Assert.NotEqual("T", comboText.Text);

                // WPF 收到键起后清掉键码（钩子随后死亡也绝不残留旧键码）
                RaiseKey(box, Key.T, routed: Keyboard.PreviewKeyUpEvent);
                WpfStaHost.Pump();
                Assert.DoesNotContain(0x54, pressed);

                // 钩子已失效（收不到按键、句柄仍非零）→ 兜底采集必须生效
                RaiseKey(box, Key.T);
                WpfStaHost.Pump();
                Assert.Equal("T", comboText.Text);
            }
            finally
            {
                host.Children.Remove(hb);
                WpfStaHost.Pump();
                Assert.Equal(IntPtr.Zero, (IntPtr)hookField.GetValue(hb)!);
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public void HotkeyBox_InstallHookClearsStaleHandleBeforeReinstall()
    {
        WpfStaHost.Run(() =>
        {
            var win = CreateHotkeyHostWindow(out var host);
            var hb = new HotkeyBox();
            try
            {
                host.Children.Add(hb);
                WpfStaHost.Pump();

                var (hookField, _, installHook) = HotkeyBoxReflections();
                installHook.Invoke(hb, null);
                var firstHandle = (IntPtr)hookField.GetValue(hb)!;
                Assert.NotEqual(IntPtr.Zero, firstHandle);

                installHook.Invoke(hb, null); // 重装钩子
                Assert.NotEqual(IntPtr.Zero, (IntPtr)hookField.GetValue(hb)!);
                // 旧句柄必须已被卸载：再次 Unhook 应失败（修复前第二次 InstallHook 直接 return，旧句柄仍挂着）
                Assert.False(Native.UnhookWindowsHookEx(firstHandle),
                    "重装前必须先卸掉旧钩子句柄");
            }
            finally
            {
                host.Children.Remove(hb);
                WpfStaHost.Pump();
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    // ---------- 修复项 4：录制中按下本槽位当前热键不得触发窗口/工具切换 ----------

    [Fact]
    public void MainWindow_SkipsSlotHotkeyToggle_WhileThatSlotCaptureBoxIsRecording()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"),
            """{"Language":"zh","MinimizeToTray":true,"LastTool":"md","FirstRunGuideShown":true,"WinX":120,"WinY":100,"WinW":620,"WinH":680}""");

        WpfStaHost.Run(() =>
        {
            var win = new MainWindow();
            Application.Current.MainWindow = win;
            win.Show();
            WpfStaHost.Pump();

            var showSettings = typeof(MainWindow).GetMethod("ShowSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var closeSettings = typeof(MainWindow).GetMethod("CloseSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var wndProc = typeof(MainWindow).GetMethod("WndProc", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var hkIds = (int[])typeof(MainWindow).GetField("HkIds", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            const int wmHotkey = 0x0312;

            try
            {
                // 当前工具页设为笔记，保证「切换到待办」在导航上可见
                Assert.True(win.TryHandleToolSwitchShortcut(Key.D2, ModifierKeys.Control));
                var navTodo = (System.Windows.Controls.RadioButton)win.FindName("NavTodo")!;
                Assert.False(navTodo.IsChecked);
                WpfStaHost.Pump();

                // 打开设置并聚焦"直达·待办"采集框（录制中）
                showSettings.Invoke(win, null);
                WpfStaHost.Pump();
                var hkTodo = (HotkeyBox)win.FindName("HkTodo")!;
                var box = (Border)hkTodo.FindName("Box")!;
                Assert.True(box.Focus());
                WpfStaHost.Pump();
                Assert.True(box.IsKeyboardFocused);

                // 录制中触发该槽位的 WM_HOTKEY：不得切换工具页（修复前会 SummonTool 直接切走）
                var args = new object[] { IntPtr.Zero, wmHotkey, (IntPtr)hkIds[1], IntPtr.Zero, false };
                wndProc.Invoke(win, args);
                WpfStaHost.Pump();
                Assert.True((bool)args[4]);
                Assert.False(navTodo.IsChecked,
                    "录制本槽位热键时，按下当前已注册的组合不应触发窗口/工具切换");

                // 失焦（关闭设置）后再触发：正常切换路径不受影响
                closeSettings.Invoke(win, null);
                WpfStaHost.Pump();
                Assert.False(box.IsKeyboardFocused);

                var args2 = new object[] { IntPtr.Zero, wmHotkey, (IntPtr)hkIds[1], IntPtr.Zero, false };
                wndProc.Invoke(win, args2);
                WpfStaHost.Pump();
                Assert.True((bool)args2[4]);
                Assert.True(navTodo.IsChecked, "未在录制时，槽位热键仍应正常切换工具页");
            }
            finally
            {
                while (ThemeDialog.TryHandleEscape()) { }
                var mdField = typeof(MainWindow).GetField("_mdView", BindingFlags.Instance | BindingFlags.NonPublic);
                if (mdField?.GetValue(win) is MdToolView mv)
                    typeof(MdToolView).GetMethod("SetDirty", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(mv, [false]);
                typeof(MainWindow).GetField("_forceExit", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(win, true);
                typeof(MainWindow).GetField("_mdCloseConfirmed", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(win, true);
                if (win.IsLoaded) win.Close();
                WpfStaHost.Pump();
            }
        });
    }
}

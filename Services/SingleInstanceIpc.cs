using System.IO;
using System.IO.Pipes;
using System.Text;

namespace TodoApp.Services;

/// <summary>向已运行实例投递的结果：送达 / 无法连接（含写入阶段失败）/ 超过单连接文件数上限。</summary>
public enum IpcSendResult
{
    Delivered,
    Unreachable,
    TooManyFiles,
}

/// <summary>
/// 单实例命名管道 IPC：替代 open_request.txt，支持唤醒主实例与连续打开多个文件不丢请求。
/// 按 JEFFBOX_DATA 沙箱后缀隔离，不干扰宿主机实例。
/// </summary>
public sealed class SingleInstanceIpc : IDisposable
{
    const string PipePrefix = "JeffBox.Ipc";
    const int MaxConcurrentClients = 8; // 全局并发连接上限：超出直接断开，防洪水连接拖垮主实例
    /// <summary>单连接最多投递的 OPEN 文件数：与 Windows 命令行长度上限相称（约 300 个长路径），远高于资源管理器多选打开的常规规模。
    /// SHOW 等控制行不占配额；超过时整包作废（服务端）或直接拒发（客户端），绝不截断后部分投递</summary>
    internal const int MaxOpenFilesPerClient = 1024;
    const int MaxLineLength = 8 * 1024; // 单行最大长度（字符）：超长即断开该连接

    readonly string _pipeName;
    readonly Action<IReadOnlyList<string>> _onWake;
    readonly CancellationTokenSource _cts = new();
    Thread? _thread;
    int _disposed;
    int _activeClients;
    int _droppedClients;

    /// <summary>测试用：当前正在处理中的连接数（并发上限判定后的存量）。</summary>
    internal int ActiveClientsForTests => Volatile.Read(ref _activeClients);

    /// <summary>测试用：载荷被整包丢弃的连接数（并发上限 / 超长行 / 超过 OPEN 上限）。</summary>
    internal int DroppedClientsForTests => Volatile.Read(ref _droppedClients);

    /// <summary>收到客户端 QUIT 指令时触发（供安装升级/卸载优雅关闭常驻托盘实例）。</summary>
    public event Action? QuitRequested;

    SingleInstanceIpc(string pipeName, Action<IReadOnlyList<string>> onWake)
    {
        _pipeName = pipeName;
        _onWake = onWake;
    }

    public static string GetPipeName(string sandboxSuffix) => PipePrefix + sandboxSuffix;

    public static SingleInstanceIpc StartServer(string sandboxSuffix, Action<IReadOnlyList<string>> onWake)
    {
        var ipc = new SingleInstanceIpc(GetPipeName(sandboxSuffix), onWake);
        ipc.Start();
        return ipc;
    }

    void Start()
    {
        _thread = new Thread(ListenLoop)
        {
            IsBackground = true,
            Name = "JeffBox.IpcServer",
        };
        _thread.Start();
    }

    void ListenLoop()
    {
        var ct = _cts.Token;
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                server.WaitForConnectionAsync(ct).GetAwaiter().GetResult();

                // 立即把已连接的流交给短任务异步读取，主循环立刻挂出下一条服务端实例，避免连续并发连接丢失
                var connected = server;
                server = null;
                _ = Task.Run(() => HandleClientAsync(connected, ct));
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                break;
            }
            catch (Exception ex)
            {
                server?.Dispose();
                if (ct.IsCancellationRequested) break;
                AppLog.Warn("SingleInstanceIpc.Listen", "IPC server accept error", ex);
                ct.WaitHandle.WaitOne(50);
            }
        }
    }

    async Task HandleClientAsync(NamedPipeServerStream stream, CancellationToken serverCt)
    {
        using (stream)
        {
            // 全局并发连接上限：超出直接断开，避免同一会话的本地进程洪水连接耗尽资源
            if (Interlocked.Increment(ref _activeClients) > MaxConcurrentClients)
            {
                Interlocked.Decrement(ref _activeClients);
                Interlocked.Increment(ref _droppedClients);
                AppLog.Warn("SingleInstanceIpc.Client", $"Too many concurrent IPC connections (>{MaxConcurrentClients}); dropping client");
                return;
            }
            try
            {
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
                readCts.CancelAfter(TimeSpan.FromSeconds(5));
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
                var files = new List<string>();
                var pending = new StringBuilder(512);
                var buf = new char[512];
                string? line;
                bool overflow = false;
                bool quitRequested = false;
                // 只对 OPEN 行计数（SHOW / QUIT 等控制行不占配额），读到 EOF 为止：
                // 超限时不半途断开，否则客户端会在写入中途报错并可能重发整包
                while ((line = await ReadBoundedLineAsync(reader, pending, buf, readCts.Token).ConfigureAwait(false)) != null)
                {
                    if (line.Equals("QUIT", StringComparison.Ordinal))
                    {
                        quitRequested = true;
                        continue;
                    }
                    if (!line.StartsWith("OPEN\t", StringComparison.Ordinal))
                        continue;
                    if (files.Count >= MaxOpenFilesPerClient)
                    {
                        overflow = true;
                        continue;
                    }
                    var path = line[5..].Trim();
                    if (path.Length > 0)
                        files.Add(path);
                }
                if (serverCt.IsCancellationRequested)
                    return;
                if (quitRequested)
                {
                    QuitRequested?.Invoke();
                    return;
                }
                if (overflow)
                {
                    // 截断后部分投递等于「成功但少开了文件」，调用方无从得知：整包作废并留痕
                    Interlocked.Increment(ref _droppedClients);
                    AppLog.Error("SingleInstanceIpc.Client",
                        $"IPC batch exceeds {MaxOpenFilesPerClient} OPEN lines; dropped the whole batch instead of delivering a truncated one");
                    return;
                }
                _onWake(files);
            }
            catch (OperationCanceledException ex)
            {
                if (!serverCt.IsCancellationRequested)
                    AppLog.Warn("SingleInstanceIpc.Client", "IPC client read timed out", ex);
            }
            catch (InvalidDataException ex)
            {
                Interlocked.Increment(ref _droppedClients);
                if (!serverCt.IsCancellationRequested)
                    AppLog.Warn("SingleInstanceIpc.Client", "IPC line exceeds max length; dropped client", ex);
            }
            catch (Exception ex)
            {
                AppLog.Error("SingleInstanceIpc.Client", ex);
            }
            finally
            {
                Interlocked.Decrement(ref _activeClients);
            }
        }
    }

    /// <summary>
    /// 带单行长度上限的行读取（跨块缓冲）：
    /// ReadLineAsync 只能限制行数，单个无换行的超长行会被无限缓冲进内存，
    /// 这里在超过 MaxLineLength 时抛 InvalidDataException 让调用方断开整条连接。
    /// </summary>
    static async Task<string?> ReadBoundedLineAsync(StreamReader reader, StringBuilder pending, char[] buf, CancellationToken ct)
    {
        while (true)
        {
            int nl = IndexOfChar(pending, '\n');
            if (nl >= 0)
            {
                var text = pending.ToString(0, nl);
                pending.Remove(0, nl + 1);
                return text.TrimEnd('\r');
            }
            if (pending.Length > MaxLineLength)
                throw new InvalidDataException($"IPC line exceeds {MaxLineLength} chars without newline");
            var read = await reader.ReadAsync(buf, ct).ConfigureAwait(false);
            if (read <= 0)
            {
                // EOF：残余未换行内容按最后一行处理（与 ReadLineAsync 行为一致）
                if (pending.Length == 0) return null;
                var text = pending.ToString().TrimEnd('\r');
                pending.Clear();
                return text;
            }
            pending.Append(buf, 0, read);
        }
    }

    static int IndexOfChar(StringBuilder sb, char c)
    {
        for (int i = 0; i < sb.Length; i++)
            if (sb[i] == c) return i;
        return -1;
    }

    /// <summary>向已运行的主实例发送唤醒及待打开文件列表；重试等待服务端初始化/轮转。</summary>
    public static bool SendToRunningInstance(string sandboxSuffix, IReadOnlyList<string> files, int timeoutMs = 3000)
        => TrySendToRunningInstance(sandboxSuffix, files, timeoutMs) == IpcSendResult.Delivered;

    /// <summary>向已运行的主实例发送优雅退出指令（供安装升级与卸载调用）。</summary>
    public static bool SendQuitToRunningInstance(string sandboxSuffix, int timeoutMs = 3000)
        => TrySendQuitToRunningInstance(sandboxSuffix, timeoutMs) == IpcSendResult.Delivered;

    /// <summary>同 <see cref="SendQuitToRunningInstance"/>，返回投递状态。</summary>
    public static IpcSendResult TrySendQuitToRunningInstance(string sandboxSuffix, int timeoutMs = 3000)
    {
        var pipeName = GetPipeName(sandboxSuffix);
        var deadline = Environment.TickCount64 + timeoutMs;

        while (true)
        {
            var remaining = (int)Math.Max(50, deadline - Environment.TickCount64);
            try
            {
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.None);
                client.Connect(Math.Min(remaining, 800));
                using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true);
                writer.WriteLine("QUIT");
                writer.Flush();
                return IpcSendResult.Delivered;
            }
            catch (TimeoutException)
            {
                if (Environment.TickCount64 >= deadline) return IpcSendResult.Unreachable;
            }
            catch (IOException)
            {
                if (Environment.TickCount64 >= deadline) return IpcSendResult.Unreachable;
                Thread.Sleep(40);
            }
            catch (Exception ex)
            {
                AppLog.Warn("SingleInstanceIpc.SendQuit", "Failed sending IPC QUIT payload", ex);
                return IpcSendResult.Unreachable;
            }
        }
    }

    /// <summary>
    /// 同 <see cref="SendToRunningInstance"/>，但区分失败原因：文件数超过 <see cref="MaxOpenFilesPerClient"/> 时直接返回
    /// <see cref="IpcSendResult.TooManyFiles"/> 且不投递任何文件——截断投递会让调用方「成功返回但少开了文件」。
    /// </summary>
    public static IpcSendResult TrySendToRunningInstance(string sandboxSuffix, IReadOnlyList<string> files, int timeoutMs = 3000)
    {
        if (files.Count > MaxOpenFilesPerClient)
        {
            AppLog.Warn("SingleInstanceIpc.Send",
                $"Refusing to send {files.Count} files: exceeds the per-connection limit of {MaxOpenFilesPerClient}");
            return IpcSendResult.TooManyFiles;
        }

        var pipeName = GetPipeName(sandboxSuffix);
        var deadline = Environment.TickCount64 + timeoutMs;

        while (true)
        {
            var remaining = (int)Math.Max(50, deadline - Environment.TickCount64);
            bool showSent = false;
            try
            {
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.None);
                client.Connect(Math.Min(remaining, 800));
                using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true);
                writer.WriteLine("SHOW");
                writer.Flush();
                // SHOW 已送达：此后再失败不得重发整包（主实例已被唤醒，重发会把同一批文件重复投递）
                showSent = true;
                foreach (var f in files)
                    writer.WriteLine("OPEN\t" + f);
                writer.Flush();
                return IpcSendResult.Delivered;
            }
            catch (TimeoutException)
            {
                if (Environment.TickCount64 >= deadline) return IpcSendResult.Unreachable;
            }
            catch (IOException) when (showSent)
            {
                AppLog.Warn("SingleInstanceIpc.Send", "IPC write failed after SHOW was sent; not resending the payload");
                return IpcSendResult.Unreachable;
            }
            catch (IOException)
            {
                if (Environment.TickCount64 >= deadline) return IpcSendResult.Unreachable;
                Thread.Sleep(40);
            }
            catch (Exception ex)
            {
                AppLog.Warn("SingleInstanceIpc.Send", "Failed sending IPC wake payload", ex);
                return IpcSendResult.Unreachable;
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts.Cancel();
        bool joined = true;
        if (_thread != null && _thread.IsAlive)
        {
            try
            {
                joined = _thread.Join(2000);
            }
            catch (Exception ex)
            {
                joined = false;
                AppLog.Warn("SingleInstanceIpc.Dispose", "Error joining IPC server thread", ex);
            }
        }
        if (joined)
            _cts.Dispose();
        else
            AppLog.Warn("SingleInstanceIpc.Dispose", "IPC server thread did not exit within timeout; skipping CTS dispose");
    }
}

using System.IO;
using System.IO.Pipes;
using System.Text;

namespace TodoApp.Services;

/// <summary>
/// 单实例命名管道 IPC：替代 open_request.txt，支持唤醒主实例与连续打开多个文件不丢请求。
/// 按 JEFFBOX_DATA 沙箱后缀隔离，不干扰宿主机实例。
/// </summary>
public sealed class SingleInstanceIpc : IDisposable
{
    const string PipePrefix = "JeffBox.Ipc";

    readonly string _pipeName;
    readonly Action<IReadOnlyList<string>> _onWake;
    readonly CancellationTokenSource _cts = new();
    Thread? _thread;
    int _disposed;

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
            try
            {
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
                readCts.CancelAfter(TimeSpan.FromSeconds(5));
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
                var files = new List<string>();
                string? line;
                const int maxLines = 4096;
                int count = 0;
                while (count++ < maxLines &&
                       (line = await reader.ReadLineAsync(readCts.Token).ConfigureAwait(false)) != null)
                {
                    if (line.StartsWith("OPEN\t", StringComparison.Ordinal))
                    {
                        var path = line[5..].Trim();
                        if (path.Length > 0)
                            files.Add(path);
                    }
                }
                if (!serverCt.IsCancellationRequested)
                    _onWake(files);
            }
            catch (OperationCanceledException ex)
            {
                if (!serverCt.IsCancellationRequested)
                    AppLog.Warn("SingleInstanceIpc.Client", "IPC client read timed out", ex);
            }
            catch (Exception ex)
            {
                AppLog.Error("SingleInstanceIpc.Client", ex);
            }
        }
    }

    /// <summary>向已运行的主实例发送唤醒及待打开文件列表；重试等待服务端初始化/轮转。</summary>
    public static bool SendToRunningInstance(string sandboxSuffix, IReadOnlyList<string> files, int timeoutMs = 3000)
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
                writer.WriteLine("SHOW");
                foreach (var f in files)
                    writer.WriteLine("OPEN\t" + f);
                writer.Flush();
                return true;
            }
            catch (TimeoutException)
            {
                if (Environment.TickCount64 >= deadline) return false;
            }
            catch (IOException)
            {
                if (Environment.TickCount64 >= deadline) return false;
                Thread.Sleep(40);
            }
            catch (Exception ex)
            {
                AppLog.Warn("SingleInstanceIpc.Send", "Failed sending IPC wake payload", ex);
                return false;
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

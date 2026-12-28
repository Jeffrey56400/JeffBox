using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using static TodoApp.Services.ToolFiles;

namespace TodoApp.Services;

// Single-use, user-approved LAN transfer. Only a fixed page and the three transfer routes are exposed.
internal sealed record TransferPrompt(string Remote, bool Download, string Name, long Bytes);
internal sealed record TransferResult(bool Download, string Name, string? SavedPath, long Bytes);

internal sealed class PhoneBridge : IDisposable
{
    internal const int MaxBytes = 128 * 1024 * 1024;
    readonly TcpListener _listener;
    readonly CancellationTokenSource _stop = new();
    readonly string _authority;
    readonly string _nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    readonly bool _localTest;
    int _used, _failures, _disposed;
    internal string Code { get; } = RandomNumberGenerator.GetInt32(10_000_000, 100_000_000).ToString(CultureInfo.InvariantCulture);
    internal string Address => "http://" + _authority + "/";
    internal DateTimeOffset Expires { get; }
    internal static bool Private(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return b.Length == 4 && (b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] >= 16 && b[1] <= 31);
    }

    internal static IPAddress[] Interfaces() => NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up &&
        n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address).Where(Private).Distinct().ToArray();

    internal PhoneBridge(IPAddress local, TimeSpan? duration = null)
    {
        _localTest = IPAddress.IsLoopback(local);
        if (!_localTest && (!Private(local) || !Interfaces().Contains(local) || AppPaths.IsSandbox))
            throw new InvalidDataException(T("请选择本机私有网络地址。", "Select a private LAN interface."));
        var ttl = duration ?? TimeSpan.FromMinutes(5);
        if (ttl <= TimeSpan.Zero || ttl > TimeSpan.FromMinutes(5)) throw new ArgumentException(nameof(duration));
        Expires = DateTimeOffset.UtcNow + ttl;
        _listener = new TcpListener(local, 0) { ExclusiveAddressUse = true };
        _listener.Start(3);
        _authority = _listener.LocalEndpoint.ToString()!;
        _stop.CancelAfter(ttl);
    }

    internal async Task<TransferResult> ServeAsync(string? sendPath, byte[]? sendText, string? receiveFolder,
        Func<TransferPrompt, CancellationToken, Task<bool>> approve,IProgress<(long Done,long Total)>? progress=null)
    {
        using var life = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var token = life.Token;
        try
        {
            bool sending = sendPath != null || sendText != null;
            if (sending == (receiveFolder != null) || sendPath != null && sendText != null)
                throw new ArgumentException("Choose a single direction.");
            if (sendPath != null) LocalFiles.Validate(sendPath);
            if (receiveFolder != null)
            {
                LocalFiles.Validate(receiveFolder);
                if (!Directory.Exists(receiveFolder)) throw new DirectoryNotFoundException(receiveFolder);
            }
            using var payload = sendPath != null ? File.Open(sendPath, FileMode.Open, FileAccess.Read, FileShare.Read) :
                sendText != null ? (Stream)new MemoryStream(sendText, false) : null;
            if (payload?.Length is > MaxBytes or 0) throw new InvalidDataException(T("单次传输上限为 128 MiB，不能发送空文件。", "Send a non-empty file up to 128 MiB."));
            string? download = sendPath != null ? Leaf(Path.GetFileName(sendPath)) : sendText != null ? "message.txt" : null;
            string page = PhonePage.Create(sending, _nonce);
            string? ticket = null;
            TransferPrompt? approved = null;
            await using var incoming = new PendingClients(_listener, token);
            while (true)
            {
                token.ThrowIfCancellationRequested();
                using var client = await incoming.NextAsync().ConfigureAwait(false);
                if (client.Client.RemoteEndPoint is not IPEndPoint remote || (_localTest ? !IPAddress.IsLoopback(remote.Address) : !Private(remote.Address))) continue;
                using var socket = client.GetStream();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                try
                {
                    var (line, headers) = await ReadHeader(socket, timeout.Token).ConfigureAwait(false);
                    if (headers.GetValueOrDefault("Host") != _authority || headers.ContainsKey("Transfer-Encoding"))
                    { await Reply(socket, 400, "Invalid request", timeout.Token); continue; }
                    if (line == "GET / HTTP/1.1")
                    {
                        await Reply(socket, 200, page, timeout.Token, "text/html; charset=utf-8", _nonce);
                        continue;
                    }
                    if (headers.GetValueOrDefault("Origin") != "http://" + _authority ||
                        !long.TryParse(headers.GetValueOrDefault("Content-Length") ?? "0", NumberStyles.None, CultureInfo.InvariantCulture, out long size) ||
                        size < 0 || size > MaxBytes)
                    { await Reply(socket, 403, "Denied", timeout.Token); continue; }
                    string name;
                    if (line == "POST /put HTTP/1.1")
                    {
                        if (ticket == null || approved == null || headers.GetValueOrDefault("X-JeffBox-Token") != ticket ||
                           approved.Remote != remote.Address.ToString() || approved.Bytes != size || sending)
                        { await Reply(socket, 403, "Approval required", timeout.Token); continue; }
                        name = approved.Name;
                    }
                    else
                    {
                        if (ticket != null || line != (sending ? "POST /get HTTP/1.1" : "POST /prepare HTTP/1.1") || size != 0)
                        { await Reply(socket, 403, "Denied", timeout.Token); continue; }
                        if (headers.GetValueOrDefault("X-JeffBox-Code") != Code)
                        {
                            _failures++;
                            await Reply(socket, 403, "Wrong code", timeout.Token);
                            if (_failures >= 6) throw new InvalidDataException(T("配对码失败次数过多。", "Too many failed attempts."));
                            continue;
                        }
                        if (!sending && (!long.TryParse(headers.GetValueOrDefault("X-JeffBox-Size"), NumberStyles.None,
                            CultureInfo.InvariantCulture, out size) || size <= 0 || size > MaxBytes))
                        { await Reply(socket, 413, "Invalid size", timeout.Token); continue; }
                        var proposed = download ?? UploadName(headers.GetValueOrDefault("X-JeffBox-Name"));
                        if (proposed == null) { await Reply(socket, 400, "Unsupported file name or type", timeout.Token); continue; }
                        name = proposed;
                        var prompt = new TransferPrompt(remote.Address.ToString(), sending, name, payload?.Length ?? size);
                        timeout.CancelAfter(TimeSpan.FromSeconds(55));
                        bool permitted = await approve(prompt, timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
                        if (!permitted) { await Reply(socket, 403, "Declined", timeout.Token); continue; }
                        token.ThrowIfCancellationRequested();
                        if (!sending)
                        {
                            string approval = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
                            await Reply(socket, 200, approval, token);
                            approved = prompt;
                            ticket = approval;
                            continue;
                        }
                    }
                    if (Interlocked.Exchange(ref _used, 1) != 0) throw new InvalidOperationException();
                    if (payload != null)
                    {
                        string info = $"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {payload.Length}\r\n" +
                            "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n" +
                            $"Content-Disposition: attachment; filename*=UTF-8''{Uri.EscapeDataString(name)}\r\n" +
                            $"X-JeffBox-Name: {Uri.EscapeDataString(name)}\r\n\r\n";
                        await socket.WriteAsync(Encoding.ASCII.GetBytes(info), token);
                        var chunk=new byte[65536];
                        long sent=0,next=0;
                        while(sent<payload.Length){
                            int count=await payload.ReadAsync(chunk.AsMemory(),token).ConfigureAwait(false);
                            if(count==0)throw new EndOfStreamException();
                            await socket.WriteAsync(chunk.AsMemory(0,count),token).ConfigureAwait(false);
                            sent+=count;
                            if(sent>=next || sent==payload.Length){progress?.Report((sent,payload.Length));next=sent+524288;}
                        }
                        return new(true, name, null, payload.Length);
                    }
                    LocalFiles.Validate(receiveFolder!);
                    string path = Path.Combine(receiveFolder!, NewName("inbox", "") + "-" + name);
                    if (!LocalFiles.Under(receiveFolder!, path)) throw new InvalidDataException();
                    string temp = Path.Combine(receiveFolder!, ".jeffbox-" + Guid.NewGuid().ToString("N") + ".tmp");
                    bool scratch = false;
                    try
                    {
                        await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                        {
                            scratch = true;
                            var buffer = new byte[65536];
                            long left = size, nextProgress=0;
                            while (left > 0)
                            {
                                int read = await socket.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), token);
                                if (read == 0) throw new EndOfStreamException();
                                await file.WriteAsync(buffer.AsMemory(0, read), token);
                                left -= read;
                                if(size-left>=nextProgress || left==0){progress?.Report((size-left,size));nextProgress=size-left+524288;}
                            }
                            file.Flush(true);
                        }
                        token.ThrowIfCancellationRequested();
                        LocalFiles.Validate(receiveFolder!);
                        File.Move(temp, path, false); scratch = false;
                    }
                    finally
                    {
                        if (scratch && File.Exists(temp) && !FsWalk.IsExistingLink(temp)) File.Delete(temp);
                    }
                    try { await Reply(socket, 200, "OK", token); }
                    catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
                    return new(false, name, path, size);
                }
                catch (Exception ex) when (_used == 0 && _failures < 6 && !token.IsCancellationRequested &&
                    ex is IOException or SocketException or OperationCanceledException or InvalidDataException or FormatException)
                { /* Ignore malformed and half-open requests before approval. */ }
            }
        }
        finally { Dispose(); }
    }

    // A browser may open several speculative sockets. Only process clients that sent data.
    // Keep approval and file access serialized, even when more than one client is ready.
    sealed class PendingClients(TcpListener listener, CancellationToken token) : IAsyncDisposable
    {
        readonly CancellationTokenSource _life = CancellationTokenSource.CreateLinkedTokenSource(token);
        readonly List<(Task<bool> Check, TcpClient Client)> _waiting = [];
        Task<TcpClient>? _accept;

        static async Task<bool> Readable(Socket socket, CancellationToken cancellation)
        {
            using var expiry = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            expiry.CancelAfter(TimeSpan.FromSeconds(4));
            try { return await socket.ReceiveAsync(new byte[1].AsMemory(), SocketFlags.Peek, expiry.Token).ConfigureAwait(false) == 1; }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException or ObjectDisposedException) { return false; }
        }

        internal async Task<TcpClient> NextAsync()
        {
            while (true)
            {
                _life.Token.ThrowIfCancellationRequested();
                if (_waiting.Count < 6) _accept ??= listener.AcceptTcpClientAsync(_life.Token).AsTask();
                var tasks = _waiting.Select(x => (Task)x.Check).ToList();
                if (_accept != null) tasks.Add(_accept);
                var ready = await Task.WhenAny(tasks).ConfigureAwait(false);
                if (ready == _accept)
                {
                    var client = await _accept!.ConfigureAwait(false);
                    _accept = null;
                    _waiting.Add((Readable(client.Client, _life.Token), client));
                }
                else
                {
                    var check = (Task<bool>)ready;
                    int at = _waiting.FindIndex(x => x.Check == check);
                    var client = _waiting[at].Client;
                    _waiting.RemoveAt(at);
                    if (await check.ConfigureAwait(false)) return client;
                    client.Dispose();
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _life.Cancel();
            foreach (var entry in _waiting) entry.Client.Dispose();
            if (_accept != null)
            {
                try { (await _accept.ConfigureAwait(false)).Dispose(); }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException) { }
            }
            await Task.WhenAll(_waiting.Select(x => x.Check)).ConfigureAwait(false);
            _life.Dispose();
        }
    }

    static async Task<(string Line, Dictionary<string, string> Headers)> ReadHeader(NetworkStream stream, CancellationToken token)
    {
        var data = new byte[12288];
        int n = 0;
        for (; n < data.Length; n++)
        {
            if (await stream.ReadAsync(data.AsMemory(n, 1), token) != 1) throw new EndOfStreamException();
            if (n < 3 || data[n] != 10 || data[n - 1] != 13 || data[n - 2] != 10 || data[n - 3] != 13) continue;
            string[] lines = Encoding.ASCII.GetString(data, 0, n - 3).Split("\r\n");
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in lines.Skip(1))
            {
                int offset = line.IndexOf(':');
                if (offset <= 0 || !map.TryAdd(line[..offset].Trim(), line[(offset + 1)..].Trim())) throw new InvalidDataException();
            }
            return (lines[0], map);
        }
        throw new InvalidDataException();
    }

    internal static string? UploadName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            var name = Leaf(Uri.UnescapeDataString(value));
            if (name.Length > 148 || name.Any(c => char.GetUnicodeCategory(c) == UnicodeCategory.Format)) return null;
            return Path.GetExtension(name).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".heic" or
                ".pdf" or ".txt" or ".csv" or ".tsv" or ".md" or ".docx" or ".xlsx" or ".pptx" or ".zip" or ".webp" or
                ".mp4" or ".mov" or ".mp3" or ".aac" or ".flac" or ".m4a" or ".wav" or ".srt" or ".vtt" ? name : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or UriFormatException) { return null; }
    }

    static async Task Reply(NetworkStream stream, int code, string body, CancellationToken token, string mime = "text/plain; charset=utf-8", string? nonce = null)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var head = $"HTTP/1.1 {code} {(code == 200 ? "OK" : "Rejected")}\r\nContent-Type: {mime}\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n" +
            "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\n" +
            (nonce != null ? $"Content-Security-Policy: default-src 'none'; script-src 'nonce-{nonce}'; style-src 'nonce-{nonce}'; connect-src 'self'; frame-ancestors 'none'; form-action 'none'\r\n" : "") + "\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), token);
        await stream.WriteAsync(bytes, token);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Cancel(); _listener.Stop(); _stop.Dispose();
    }
}

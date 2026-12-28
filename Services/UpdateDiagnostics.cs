using System.Diagnostics;
using System.IO;
using System.Net.Http;

namespace TodoApp.Services;

internal enum RouteStage { Feed, Alternate, Conflict, Chosen, Checksum, Download, Resume, Restart, Verify, Unpack, Fallback, Cancelled, Failed }

internal sealed record RouteEntry(DateTime Time, string Host, RouteStage Stage, long Bytes, int Attempt, int Milliseconds, string Error)
{
    public override string ToString()
    {
        var pieces = new List<string> { Time.ToString("HH:mm:ss"), Loc.Get("Route." + Stage) };
        if (Host.Length > 0) pieces.Add(Host);
        if (Attempt > 0) pieces.Add("#" + Attempt);
        if (Bytes > 0) pieces.Add($"{Bytes:N0} B");
        if (Milliseconds >= 0) pieces.Add(Milliseconds + " ms");
        if (Error.Length > 0) pieces.Add(Error.StartsWith("HTTP ", StringComparison.Ordinal) ? Error : Loc.Get("Route." + Error));
        return string.Join("  ·  ", pieces);
    }
}

// Per operation, held in memory only. Never keep a URI, request header, local path or exception message.
public sealed class UpdateDiagnostics
{
    readonly Queue<RouteEntry> _entries = new();
    internal event Action? Changed;
    internal RouteEntry[] Snapshot() { lock (_entries) return _entries.ToArray(); }

    internal void Record(RouteStage stage, string? route = null, long bytes = 0, int attempt = 0,
        long start = 0, Exception? failure = null)
    {
        string host = "";
        if (!string.IsNullOrWhiteSpace(route))
        {
            if (Uri.TryCreate(route, UriKind.Absolute, out var parsed) && parsed.Scheme == "https") host = parsed.IdnHost;
            else if (Uri.CheckHostName(route) == UriHostNameType.Dns) host = route;
        }
        string reason = failure switch
        {
            null => "",
            HttpRequestException { StatusCode: { } code } => "HTTP " + (int)code,
            OperationCanceledException or TimeoutException => "Timeout",
            InvalidDataException => "Invalid",
            HttpRequestException => "Network",
            IOException => "IO",
            _ => "Failed"
        };
        var ms = start == 0 ? -1 : (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        lock (_entries)
        {
            if (_entries.Count == 64) _entries.Dequeue();
            _entries.Enqueue(new(DateTime.Now, host, stage, bytes, attempt, ms, reason));
        }
        Changed?.Invoke();
    }

    public override string ToString() => string.Join(Environment.NewLine,Snapshot().Select(entry => entry.ToString()));
}

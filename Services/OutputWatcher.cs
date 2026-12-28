using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using static TodoApp.Services.ToolFiles;

namespace TodoApp.Services;

internal readonly record struct WatchStamp(long Bytes, long Write, long Created)
{
    internal static WatchStamp? Read(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var info = new FileInfo(path);
        if (!info.Exists) return null;
        if (FsWalk.IsLink(path)) throw new IOException(T("输出路径指向链接。", "Linked output is unsupported."));
        return new(info.Length, info.LastWriteTimeUtc.Ticks, info.CreationTimeUtc.Ticks);
    }
}

internal sealed record WatchTarget(string Name, string? Output, string? Marker, TimeSpan Timeout, bool Hold, bool Notify, string Pattern = "")
{
    internal string[] Filters => Pattern.Split([';', '；'],StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    internal bool Specific => Filters.Any(f=>f.Trim('*','?','.').Length>0);
    static bool Matches(string name,string pattern) =>
        System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern,Path.GetFileName(name),true);
    internal bool CompleteSet(IEnumerable<string> paths)=>Filters.All(f=>paths.Any(p=>Matches(p,f)));
    internal WatchBaseline Snapshot()
    {
        if (Timeout <= TimeSpan.Zero || Timeout > TimeSpan.FromDays(1) || Marker != null &&
            (Output == null || string.Equals(Output, Marker, StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException(
                T("完成标记必须与输出文件不同。", "Use different paths for output and marker."));
        var folder = Output != null && Directory.Exists(Output);
        if (Filters.Length>0 && (!folder || Filters.Length>20 ||
            Filters.Any(f=>f.Length>150 || f is "." or ".." || f.Any(c=>c is not ('?' or '*') && Path.GetInvalidFileNameChars().Contains(c)))))
            throw new InvalidDataException(T("文件名规则只用于目录。用分号分隔，如 *.mp4;cover.jpg。", "Use name patterns for a folder, such as *.mp4;cover.jpg."));
        foreach (var path in new[] { Output, Marker }.OfType<string>())
        {
            LocalFiles.Validate(path);
            if (folder && path == Output) continue;
            if (Directory.Exists(path) || !Directory.Exists(Path.GetDirectoryName(path))) throw new IOException(
                T("请选择有效目录下的文件路径。", "Choose a file path in an existing directory."));
        }
        return new(folder ? null : WatchStamp.Read(Output), WatchStamp.Read(Marker), folder ? ReadFolder(default) : null);
    }

    internal Dictionary<string, WatchStamp> ReadFolder(CancellationToken token)
    {
        LocalFiles.Validate(Output!);
        var files = new Dictionary<string, WatchStamp>(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        var patterns=Filters;
        foreach (var file in new DirectoryInfo(Output!).EnumerateFiles())
        {
            token.ThrowIfCancellationRequested();
            if (++count > 2000) throw new InvalidDataException(T("目录文件超过 2,000 个，请直接指定输出文件。",
                "Choose an output file for folders with over 2,000 files."));
            if (string.Equals(file.FullName, Marker, StringComparison.OrdinalIgnoreCase) ||
                (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Temporary)) != 0 ||
                file.Extension.ToLowerInvariant() is ".part" or ".tmp" or ".crdownload" or ".download" ||
                file.Name.StartsWith("~$", StringComparison.Ordinal)) continue;
            if(patterns.Length>0 && !patterns.Any(f=>Matches(file.Name,f)))continue;
            if(file.Extension.Equals(".log",StringComparison.OrdinalIgnoreCase) && !patterns.Any(f=>f.EndsWith(".log",StringComparison.OrdinalIgnoreCase)))continue;
            if (file.Exists) files.Add(file.FullName, new(file.Length, file.LastWriteTimeUtc.Ticks, file.CreationTimeUtc.Ticks));
        }
        return files;
    }
}
internal sealed record WatchBaseline(WatchStamp? Output, WatchStamp? Marker, Dictionary<string, WatchStamp>? Files = null);

internal sealed class FolderSignal : IDisposable
{
    readonly FileSystemWatcher? _watch;
    int _changed = 1;
    internal FolderSignal(string folder)
    {
        try
        {
            _watch = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
            _watch.Created += Signal; _watch.Changed += Signal; _watch.Renamed += Signal; _watch.Deleted += Signal;
            _watch.Error += (_, _) => Interlocked.Exchange(ref _changed, 1);
            _watch.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            _watch?.Dispose();
            _watch = null;
        }
    }
    void Signal(object sender, FileSystemEventArgs e) => Interlocked.Exchange(ref _changed, 1);
    internal bool Consume() => _watch == null || Interlocked.Exchange(ref _changed, 0) == 1;
    public void Dispose() => _watch?.Dispose();
}
internal enum WatchState { Running, Waiting, Writing, AwaitMarker, Ready, Review, Exited, Failed, Cancelled, Timeout, Unknown }

internal sealed class OutputWatcher : INotifyPropertyChanged
{
    readonly Stopwatch _elapsed = Stopwatch.StartNew();
    readonly CancellationTokenSource _stop = new();
    internal WatchTarget Target { get; }
    internal bool Muted {get;set;}
    internal Guid Id {get;}=Guid.NewGuid();
    internal string[] Outputs { get; private set; } = [];
    internal WatchState State { get; private set; } = WatchState.Running;
    internal bool Active => _elapsed.IsRunning;
    internal int? Code { get; private set; }
    internal string Problem { get; private set; } = "";
    internal DateTime Started { get; } = DateTime.Now;
    internal string Message => State switch
    {
        WatchState.Running => T("正在运行", "Running"),
        WatchState.Waiting => T("等待新输出", "Waiting for new output"),
        WatchState.Writing => T("输出正在变化", "Writing"),
        WatchState.AwaitMarker => T("等待新完成标记", "Waiting for a fresh marker"),
        WatchState.Ready => T("输出和标记已就绪", "Output and marker ready"),
        WatchState.Review => T("发现稳定输出，请核对", "Output stable. Review it."),
        WatchState.Exited => T("程序已退出", "Process exited"),
        WatchState.Failed => T("异常结束", "Failed"),
        WatchState.Cancelled => T("已停止观察", "Stopped watching"),
        WatchState.Timeout => T("等待超时", "Timed out"),
        _ => T("无法确认结果", "Unconfirmed")
    };
    public string Title => Target.Name;
    public string Status => Message + (Code.HasValue ? $" · {T("退出码", "Exit")} {Code}" : "") +
        (Outputs.Length > 1 ? " · " + Outputs.Length + T(" 个文件", " files") : "") +
        (Problem.Length == 0 ? "" : " · " + Problem);
    public string Elapsed => FormatDuration(_elapsed.Elapsed);
    internal string Remaining => FormatDuration(Target.Timeout - _elapsed.Elapsed);
    internal static string FormatDuration(TimeSpan value)
    {
        if (value < TimeSpan.Zero) value = TimeSpan.Zero;
        return $"{(long)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}";
    }
    public override string ToString() => Title + " · " + Status;
    public event PropertyChangedEventHandler? PropertyChanged;
    internal OutputWatcher(WatchTarget target) => Target = target;
    void Set(WatchState state)
    {
        if (state == State) return;
        State = state;
        PropertyChanged?.Invoke(this, new(nameof(Status)));
    }
    internal void Tick() => PropertyChanged?.Invoke(this, new(nameof(Elapsed)));
    internal void Stop() { if (Active) _stop.Cancel(); }

    internal async Task Observe(Process? process, WatchBaseline baseline, int interval = 1200)
    {
        using var timeout = new CancellationTokenSource(Target.Timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, timeout.Token);
        var token = linked.Token;
        try
        {
            Task? ended = process?.WaitForExitAsync(token);
            if (Target.Output == null)
            {
                if (ended == null) { Set(WatchState.Unknown); return; }
                await ended;
                Code = process!.ExitCode;
                Set(Code == 0 ? WatchState.Exited : WatchState.Failed);
                return;
            }
            using var signal = baseline.Files != null ? new FolderSignal(Target.Output) : null;
            long recheck = 0;
            KeyValuePair<string, WatchStamp>[] previous = [];
            int stable = 0;
            WatchStamp? earlyMarker=null;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (ended?.IsCompleted == true && Code == null)
                {
                    await ended;
                    Code = process!.ExitCode;
                    if (Code != 0) { Set(WatchState.Failed); return; }
                    PropertyChanged?.Invoke(this, new(nameof(Status)));
                }
                if (signal != null && !signal.Consume() && previous.Length == 0 && _elapsed.ElapsedMilliseconds < recheck)
                {
                    await Task.Delay(interval, token);
                    continue;
                }
                recheck = _elapsed.ElapsedMilliseconds + Math.Min(12000, interval * 10);
                var sample = await Task.Run(() =>
                {
                    KeyValuePair<string, WatchStamp>[] changes;
                    if (baseline.Files != null)
                    {
                        changes = Target.ReadFolder(token).Where(x => !baseline.Files.TryGetValue(x.Key, out var old) || old != x.Value)
                            .OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).ToArray();
                    }
                    else
                    {
                        LocalFiles.Validate(Target.Output);
                        var now = WatchStamp.Read(Target.Output);
                        changes = now.HasValue && now != baseline.Output ? [new(Target.Output, now.Value)] : [];
                    }
                    if (Target.Marker != null) LocalFiles.Validate(Target.Marker);
                    var marker = WatchStamp.Read(Target.Marker);
                    bool released = changes.Length > 0;
                    foreach (var item in changes)
                    {
                        token.ThrowIfCancellationRequested();
                        if (item.Value.Bytes <= 0) { released = false; break; }
                        try { using var f = File.Open(item.Key, FileMode.Open, FileAccess.Read, FileShare.Read); }
                        catch (IOException) { released = false; break; }
                    }
                    return (changes, marker, released);
                }, token);
                token.ThrowIfCancellationRequested();
                bool hasAll = sample.changes.Length!=0 && (baseline.Files==null || Target.CompleteSet(sample.changes.Select(p=>p.Key)));
                if(!hasAll || sample.marker is { } stamp && stamp.Write<sample.changes.Max(p=>p.Value.Write))
                    earlyMarker=sample.marker;
                if (!hasAll) { stable = 0; Set(WatchState.Waiting); }
                else if (!sample.released || !sample.changes.SequenceEqual(previous)) { stable = 0; Set(WatchState.Writing); }
                else if (++stable < 2) Set(WatchState.Writing);
                else if (ended != null && Code == null) Set(WatchState.Running);
                else if (Target.Marker != null && (sample.marker == null || sample.marker == baseline.Marker || sample.marker==earlyMarker)) Set(WatchState.AwaitMarker);
                else
                {
                    Outputs = sample.changes.Select(x => x.Key).ToArray();
                    Set(Target.Marker == null || baseline.Files!=null && !Target.Specific ? WatchState.Review : WatchState.Ready); return;
                }
                previous = sample.changes;
                await Task.Delay(interval, token);
            }
        }
        catch (OperationCanceledException) { Set(_stop.IsCancellationRequested ? WatchState.Cancelled : WatchState.Timeout); }
        catch (Exception ex) { Problem = ex.Message; Set(WatchState.Unknown); }
        finally
        {
            linked.Cancel();
            _elapsed.Stop(); process?.Dispose(); _stop.Dispose(); Tick();
        }
    }
}

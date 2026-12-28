using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static TodoApp.Services.ToolFiles;

namespace TodoApp.Services;

internal sealed record Subtitle(long Start, long End, string Text, bool Review = false)
{
    internal SpeechReview? Hints { get; init; }
    internal static string Clock(long ms) => $"{ms / 3600000:00}:{ms / 60000 % 60:00}:{ms / 1000 % 60:00}.{ms % 1000:000}";
    internal static long Milliseconds(string raw)
    {
        var pieces = raw.Trim().Replace(',', '.').Split(':');
        if (pieces.Length is < 2 or > 3) throw new FormatException(T("时间格式为 时:分:秒.毫秒", "Use hh:mm:ss.fff"));
        int h = 0;
        var suffix = pieces[^1].Split('.');
        if (pieces.Length == 3 && (!int.TryParse(pieces[0], out h) || h is < 0 or > 999) ||
            !int.TryParse(pieces[^2], out int m) || m is < 0 or > 59 ||
            !int.TryParse(suffix[0], out int s) || s is < 0 or > 59 ||
            suffix.Length > 2 || suffix.Length == 2 && (suffix[1].Length is 0 or > 3 || !suffix[1].All(char.IsAsciiDigit)))
            throw new FormatException(T("时间无效", "Invalid timestamp"));
        return (h * 3600L + m * 60 + s) * 1000 + (suffix.Length == 2 ? int.Parse(suffix[1].PadRight(3, '0')) : 0);
    }

    internal static List<Subtitle> Parse(string source)
    {
        if (source.Length > 2_000_000) throw new InvalidDataException(Loc.Get("Box.Large"));
        var rows = new List<Subtitle>();
        var lines = source.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n');
        bool timed = lines.Any(line =>
        {
            int separator = line.IndexOf("-->",StringComparison.Ordinal);
            if (separator < 0) return false;
            var prefix = line.AsSpan(0,separator).Trim();
            return !prefix.IsEmpty && char.IsAsciiDigit(prefix[0]) && prefix.Contains(':');
        });
        for (int i = 0; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            if (rows.Count >= 20000) throw new InvalidDataException(Loc.Get("Box.Large"));
            if (!timed)
            {
                long at = rows.Count * 5000L;
                rows.Add(new(at, at + 5000, lines[i].Trim(), true));
                continue;
            }
            var timing = lines[i].Split("-->", 2);
            if (timing.Length != 2) continue;
            long from = Milliseconds(timing[0]), to = Milliseconds(timing[1].Trim().Split(' ', '\t')[0]);
            if (to <= from) throw new FormatException(T("结束应晚于开始。", "End must follow start."));
            int start = ++i;
            while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]))
            {
                int delimiter=lines[i].IndexOf("-->",StringComparison.Ordinal);
                if(delimiter>0 && lines[i].AsSpan(0,delimiter).Contains(':') && char.IsAsciiDigit(lines[i][0]))
                    throw new FormatException(T("字幕段之间需要空行。","Separate subtitle cues with blank lines."));
                i++;
            }
            string text = string.Join(Environment.NewLine, lines[start..i]).Trim();
            if (text.Length == 0) throw new FormatException(T("字幕段缺少正文。","A subtitle cue has no text."));
            rows.Add(new(from, to, text));
        }
        if (rows.Count == 0) throw new InvalidDataException(T("没有可用的文字。", "No usable text."));
        return rows.OrderBy(r => r.Start).ToList();
    }

    internal (Subtitle First,Subtitle Second) SplitAt(int cursor)
    {
        var stops=System.Globalization.StringInfo.ParseCombiningCharacters(Text);
        if(End-Start<2 || stops.Length<2)throw new InvalidDataException(T("此段过短。","Cue is too short."));
        var cut=cursor>0 && cursor<Text.Length?cursor:stops[stops.Length/2];
        int index=Array.FindLastIndex(stops,p=>p<=cut);
        if(index<1)throw new InvalidDataException(T("请在文字中间放置光标。","Move the caret between words."));
        var position=stops[index];
        string left=Text[..position].Trim(),right=Text[position..].Trim();
        if(left.Length==0||right.Length==0)throw new InvalidDataException(T("请在文字中间放置光标。","Move the caret between words."));
        long middle=Math.Clamp(Start+(End-Start)*index/stops.Length,Start+1,End-1);
        return (new(Start,middle,left,true),new(middle,End,right,true));
    }

    internal static int FirstConflict(IReadOnlyList<Subtitle> cues)
    {
        for(int i=1;i<cues.Count;i++)if(cues[i].Start<cues[i-1].End)return i;
        return -1;
    }

    internal static List<Subtitle> Shift(IReadOnlyList<Subtitle> cues, int first, long delta)
    {
        const long maximum = 1_000L * 3_600_000 - 1;
        if (first < 0 || first >= cues.Count || delta == 0 || delta < -maximum || delta > maximum)
            throw new InvalidDataException(T("选择字幕段并填写非零偏移量。","Select a cue and specify a non-zero time shift."));
        var result = cues.ToList();
        for (int index = first; index < result.Count; index++)
        {
            var row = result[index];
            if (row.Start < 0 || row.End <= row.Start || row.End > maximum || row.Start + delta < 0 || row.End + delta > maximum)
                throw new InvalidDataException(T("偏移后时间越界，原字幕已保留。","Time shift is out of range. Cues were kept."));
            if (index == first && index > 0 && delta < 0 && row.Start + delta < result[index - 1].End)
                throw new InvalidDataException(T("偏移后会与上一段重叠。","This shift would overlap the preceding cue."));
            result[index] = row with { Start = row.Start + delta, End = row.End + delta };
        }
        return result;
    }

    internal static string Export(IEnumerable<Subtitle> rows, string mode)
    {
        var buffer = new StringBuilder();
        if (mode == "vtt") buffer.AppendLine("WEBVTT").AppendLine();
        int i = 0;
        foreach (var cue in rows.OrderBy(x => x.Start))
        {
            if (cue.Start < 0 || cue.End <= cue.Start || string.IsNullOrWhiteSpace(cue.Text))
                throw new InvalidDataException(T("请检查空字幕和时间范围。", "Check empty cues or timestamps."));
            i++;
            if (mode == "md") buffer.Append("- ").Append(Clock(cue.Start)).Append("  ").AppendLine(cue.Text.ReplaceLineEndings(" "));
            else if (mode == "txt") buffer.AppendLine(cue.Text);
            else
            {
                string Time(long n) => mode == "srt" ? Clock(n).Replace('.', ',') : Clock(n);
                if (mode == "srt") buffer.AppendLine(i.ToString());
                buffer.Append(Time(cue.Start)).Append(" --> ").AppendLine(Time(cue.End));
                foreach (string line in cue.Text.ReplaceLineEndings("\n").Split('\n').Where(l => !string.IsNullOrWhiteSpace(l))) buffer.AppendLine(line);
                buffer.AppendLine();
            }
        }
        if (i == 0) throw new InvalidDataException(T("尚无字幕", "No cues"));
        return buffer.ToString();
    }

    public override string ToString() => Clock(Start) + "  ·  " + (Review ? "?  " : "") + Text.ReplaceLineEndings(" ");
}

internal static class OfflineMedia
{
    // A fixed embedded program is the only command. File paths are passed as literal text over stdin.
    static async Task<string> Invoke(string name, string[] arguments, CancellationToken token, Action<string>? receive = null)
    {
        var host = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        if (!File.Exists(host)) throw new IOException(T("Windows PowerShell 不可用", "Windows PowerShell unavailable"));
        using var code = typeof(OfflineMedia).Assembly.GetManifestResourceStream("JeffBox." + name) ?? throw new InvalidDataException();
        using var reader = new StreamReader(code, Encoding.UTF8);
        var utf8 = new UTF8Encoding(false, true);
        var info = new ProcessStartInfo(host)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Environment.SystemDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = utf8,
            StandardOutputEncoding = utf8,
            StandardErrorEncoding = Encoding.UTF8,
            ArgumentList = { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", reader.ReadToEnd() }
        };
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(info) ?? throw new IOException(Loc.Get("Actions.Failed"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(name == "ReadPicture" ? TimeSpan.FromSeconds(60) : TimeSpan.FromHours(4));
        using var registration = timeout.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
        });
        async Task<string> ReadSegments()
        {
            try
            {
                while (await process.StandardOutput.ReadLineAsync(timeout.Token).ConfigureAwait(false) is { } line)
                    if (!string.IsNullOrWhiteSpace(line)) receive!(line);
                return "";
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { return ""; }
            catch
            {
                timeout.Cancel();
                throw;
            }
        }
        var text = receive == null ? process.StandardOutput.ReadToEndAsync() : ReadSegments();
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            using var input = process.StandardInput;
            foreach (string path in arguments) await input.WriteLineAsync(path);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // A cancelled or unavailable host can exit before consuming all input.
            if (!process.HasExited && !timeout.IsCancellationRequested)
            {
                try { process.Kill(); } catch (InvalidOperationException) { }
                await process.WaitForExitAsync();
                throw;
            }
        }
        await process.WaitForExitAsync();
        _ = await errors;
        token.ThrowIfCancellationRequested();
        string result = await text;
        if (timeout.IsCancellationRequested) throw new IOException(T("本机识别超时，请缩短输入后重试。", "Local recognition timed out. Try a shorter input."));
        if (process.ExitCode != 0)
        {
            AppLog.Warn("Media.Local", "System component failed. Exit code " + process.ExitCode);
            throw new IOException(name == "ReadPicture" ? T("系统文字识别不可用，请检查 OCR 语言包和系统支持。", "Check Windows OCR language and availability.") :
                T("请检查音频格式、Windows 语音语言包及本机脚本策略，或直接导入字幕。", "Check audio codec, Windows speech language and system policy, or import subtitles."));
        }
        return result.Trim();
    }

    internal static async Task<string> ReadPicture(byte[] png, CancellationToken token)
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".png");
        bool created = false;
        try
        {
            await using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                created = true;
                await f.WriteAsync(png.AsMemory(), token);
            }
            return await Invoke("ReadPicture", [path], token);
        }
        finally { if (created) RemoveTemporary(path); }
    }

    internal static async Task<List<Subtitle>> Transcribe(string audio, CancellationToken token)
    {
        audio = LocalPath(audio);
        LocalFiles.Validate(audio);
        if (!File.Exists(audio) || FsWalk.IsLink(audio) || Path.GetExtension(audio).ToLowerInvariant() is not
           (".wav" or ".mp3" or ".m4a" or ".flac" or ".wma" or ".aac" or ".mp4"))
            throw new InvalidDataException(T("选择本地音频或 MP4 文件。", "Choose local audio or MP4."));
        string temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".wav");
        using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        try
        {
            var items = new List<Subtitle>();
            long characters = 0, details = 0;
            await Invoke("Transcribe", [audio, temp], token, line =>
            {
                token.ThrowIfCancellationRequested();
                if (line.Length > 256 * 1024 || items.Count >= 100_000)
                    throw new InvalidDataException(Loc.Get("Box.Large"));
                using var doc = JsonDocument.Parse(line);
                // On long recordings retain the cues even after the suggestion budget is spent.
                var cue = SpeechReview.Parse(doc.RootElement, (details+=line.Length) <= 16*1024*1024);
                if ((characters+=cue.Text.Length)>2_000_000)
                    throw new InvalidDataException(Loc.Get("Box.Large"));
                items.Add(cue);
            }).ConfigureAwait(false);
            if (items.Count == 0) throw new InvalidDataException(T("没有识别到有效语音，请检查系统识别语言。", "No speech detected. Check the installed recognition language."));
            return items;
        }
        finally { RemoveTemporary(temp); }
    }

    static void RemoveTemporary(string path)
    {
        try { if (File.Exists(path) && !FsWalk.IsLink(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { AppLog.Warn("Media.Temp", "Could not remove local media scratch file.", ex); }
    }
}

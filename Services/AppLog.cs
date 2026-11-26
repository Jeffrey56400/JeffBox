using System.IO;
using System.Text;

namespace TodoApp.Services;

/// <summary>
/// 统一错误日志服务：写入 %APPDATA%\JeffBox\crash.log（沙箱模式下为 JEFFBOX_DATA\crash.log），
/// 线程安全、相同异常连发去重计数、自动限制日志文件大小（超过上限轮转为 crash.log.1）。
/// 任何日志 I/O 异常均在内部吞掉，绝不抛出影响业务流程。
/// </summary>
public static class AppLog
{
    static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    static readonly object SyncLock = new();

    internal static long MaxLogBytes = 512 * 1024; // 单文件上限 512 KB（加上 .1 轮转文件总计 <= 1 MB）

    static string? _lastSig;
    static string? _lastPath;
    static int _repeatCount;

    public static string LogPath => Path.Combine(AppPaths.DataDir, "crash.log");

    public static void Error(string source, Exception? ex, string? context = null)
    {
        try
        {
            var path = LogPath;
            var firstTraceLine = ex?.StackTrace?.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
            var sig = $"ERR|{source}|{context}|{ex?.GetType().FullName}|{ex?.Message}|{firstTraceLine}";
            var body = ex == null ? "(null exception)" : ex.ToString();
            if (ex?.InnerException != null)
                body += "\n-- Inner --\n" + ex.InnerException;
            if (!string.IsNullOrWhiteSpace(context))
                body = context + "\n" + body;
            WriteEntry(path, "ERROR", source, sig, body);
        }
        catch
        {
            // 日志自身绝不抛出
        }
    }

    public static void Error(string source, string message)
    {
        try
        {
            var path = LogPath;
            var sig = $"ERR|{source}|{message}";
            WriteEntry(path, "ERROR", source, sig, message);
        }
        catch
        {
        }
    }

    public static void Warn(string source, string message, Exception? ex = null)
    {
        try
        {
            var path = LogPath;
            var sig = $"WARN|{source}|{message}|{ex?.GetType().FullName}";
            var body = ex == null ? message : $"{message}\n{ex}";
            WriteEntry(path, "WARN", source, sig, body);
        }
        catch
        {
        }
    }

    static void WriteEntry(string path, string level, string source, string sig, string body)
    {
        lock (SyncLock)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var entryText = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {source}\n{body}\n---\n";
            var entryBytes = Utf8NoBom.GetByteCount(entryText);

            if (RotateIfNeeded(path, entryBytes))
            {
                _lastSig = null;
                _lastPath = null;
                _repeatCount = 0;
            }

            // 相同异常在同一日志文件连续出现时只追加计数，避免布局/轮询死循环把日志刷满
            if (sig == _lastSig && string.Equals(path, _lastPath, StringComparison.OrdinalIgnoreCase) && _repeatCount < 1000)
            {
                _repeatCount++;
                var repeatLine = $"x{_repeatCount}\n";
                RotateIfNeeded(path, Utf8NoBom.GetByteCount(repeatLine));
                AppendUtf8(path, repeatLine);
                return;
            }

            _lastSig = sig;
            _lastPath = path;
            _repeatCount = 0;
            AppendUtf8(path, entryText);
        }
    }

    static bool RotateIfNeeded(string path, int incomingBytes)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return false;
            if (fi.Length == 0 || fi.Length + incomingBytes <= MaxLogBytes) return false;

            var backup = path + ".1";
            File.Move(path, backup, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    static void AppendUtf8(string path, string text)
    {
        using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        using var sw = new StreamWriter(fs, Utf8NoBom);
        sw.Write(text);
    }

    internal static void ResetForTests()
    {
        lock (SyncLock)
        {
            _lastSig = null;
            _lastPath = null;
            _repeatCount = 0;
            MaxLogBytes = 512 * 1024;
        }
    }
}

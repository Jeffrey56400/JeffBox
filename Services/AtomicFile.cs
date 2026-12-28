using System.IO;
using System.Text;

namespace TodoApp.Services;

/// <summary>
/// 原子写文件工具：先写入同目录临时文件并 Flush(true) 刷盘，
/// 再通过 File.Replace / File.Move 原子替换目标文件，防止半写入损坏。
/// </summary>
public static class AtomicFile
{
    static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    static readonly int[] CommitRetryDelaysMs = [15, 35, 70];
    static readonly int[] ReadRetryDelaysMs = [30, 60, 100, 150, 200];
    static readonly TimeSpan DefaultStaleTempMaxAge = TimeSpan.FromHours(1);

    /// <summary>测试钩子：非 null 时在 File.Replace 前调用（可抛 IOException 模拟 FAT/exFAT 等卷不支持 ReplaceFile API）</summary>
    internal static Action? ReplaceFailureHookForTests;

    /// <summary>
    /// 清理目录及其子目录下超过指定时长（默认 1 小时）的残留 .*.tmp 临时文件。
    /// 适用于启动时清扫上次异常中断留下的原子写临时文件。
    /// </summary>
    public static int CleanupStaleTempFiles(string rootDir, TimeSpan? maxAge = null)
    {
        if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir))
            return 0;

        var age = maxAge ?? DefaultStaleTempMaxAge;
        if (age < TimeSpan.Zero) age = TimeSpan.Zero;
        var cutoffUtc = DateTime.UtcNow - age;
        var removed = 0;

        try
        {
            // 不跟随链接（FsWalk 只对 junction/symlink 判为链接，云同步占位目录照常清理）：清理范围必须留在数据目录内；
            // 沿用原有语义：跳过隐藏/系统项，不可访问的子目录静默跳过
            var opts = new FsWalkOptions { SkipHiddenAndSystem = true, IgnoreInaccessible = true };
            foreach (var file in FsWalk.EnumerateFiles(rootDir, opts))
            {
                var name = Path.GetFileName(file);
                if (!name.StartsWith(".", StringComparison.Ordinal) ||
                    !name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
                    name.Length <= 5)
                    continue;

                try
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoffUtc)
                    {
                        File.Delete(file);
                        removed++;
                    }
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                }
                catch (Exception ex)
                {
                    AppLog.Warn("AtomicFile.CleanupStaleTemp", $"Failed deleting stale temp file {file}", ex);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("AtomicFile.CleanupStaleTemp", $"Failed enumerating stale temp files under {rootDir}", ex);
        }

        return removed;
    }

    public static void WriteAllText(string path, string contents, Encoding? encoding = null) =>
        WriteChecked(path, contents, encoding);

    internal static void WriteChecked(string path, string contents, Encoding? encoding, Action<string>? beforeCommit = null,
        bool createOnly = false)
    {
        var enc = encoding ?? Utf8NoBom;
        WriteTempAndCommit(path, fs =>
        {
            using var sw = new StreamWriter(fs, enc, bufferSize: 4096, leaveOpen: true);
            sw.Write(contents);
            sw.Flush();
        }, beforeCommit, createOnly);
    }

    internal static void WriteStream(string path, Stream source) =>
        WriteTempAndCommit(path, stream => source.CopyTo(stream));

    public static void WriteAllBytes(string path, byte[] data)
    {
        WriteTempAndCommit(path, fs => fs.Write(data, 0, data.Length));
    }

    /// <summary>
    /// 读取文本文件：对瞬时 IOException（如杀毒软件/索引器短暂占用）执行退避重试；
    /// 文件不存在/路径非法等确定性错误不重试直接抛出。
    /// </summary>
    internal static string ReadAllTextWithRetry(string path, int maxAttempts = 6) =>
        ReadWithRetry(path, fs =>
        {
            using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return sr.ReadToEnd();
        },maxAttempts);

    // Read UTF-8 without allocating a second full UTF-16 copy. Preserve BOM-based legacy imports.
    internal static ReadOnlyMemory<byte> ReadJsonWithRetry(string path) =>
        ReadWithRetry<ReadOnlyMemory<byte>>(path, fs =>
        {
            byte[] data = GC.AllocateUninitializedArray<byte>(checked((int)fs.Length));
            fs.ReadExactly(data);
            if (fs.Length != data.Length) throw new IOException("File changed while reading.");
            if (data.AsSpan().StartsWith(Encoding.UTF8.Preamble)) return data.AsMemory(Encoding.UTF8.Preamble.Length);
            if (data.Length > 1 && data[0] is 0 or 0xff or 0xfe)
            {
                using var sr = new StreamReader(new MemoryStream(data,false), Encoding.UTF8, true);
                return Encoding.UTF8.GetBytes(sr.ReadToEnd());
            }
            return data;
        },6);

    static T ReadWithRetry<T>(string path, Func<FileStream,T> read, int maxAttempts)
    {
        var attempts = Math.Max(1, maxAttempts);
        for (var i = 0; ; i++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                return read(fs);
            }
            catch (IOException ex) when (IsTransientIo(ex) && i < attempts - 1)
            {
                var delay = ReadRetryDelaysMs[Math.Min(i, ReadRetryDelaysMs.Length - 1)];
                Thread.Sleep(delay);
            }
        }
    }

    static bool IsTransientIo(IOException ex) =>
        ex is not FileNotFoundException &&
        ex is not DirectoryNotFoundException &&
        ex is not PathTooLongException &&
        ex is not DriveNotFoundException;

    static void WriteTempAndCommit(string path, Action<FileStream> write, Action<string>? beforeCommit = null, bool createOnly = false)
    {
        var fullPath = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(fullPath);
        var fileName = Path.GetFileName(fullPath);
        var tmp = string.IsNullOrEmpty(dir)
            ? $"{fullPath}.{Guid.NewGuid():N}.tmp"
            : Path.Combine(dir, $".{fileName}.{Guid.NewGuid():N}.tmp");

        try
        {
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                write(fs);
                fs.Flush(true);
            }

            if (createOnly)
            {
                beforeCommit?.Invoke(tmp);
                File.Move(tmp, fullPath, overwrite: false);
            }
            else CommitWithRetry(tmp, fullPath, beforeCommit);
        }
        catch
        {
            try
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
            catch (Exception cleanupEx)
            {
                AppLog.Warn("AtomicFile.Cleanup", $"Failed to delete temp file {tmp}", cleanupEx);
            }
            throw;
        }
    }

    static void CommitWithRetry(string tmp, string target, Action<string>? beforeCommit)
    {
        var skipReplace = false;
        for (var i = 0; ; i++)
        {
            beforeCommit?.Invoke(tmp);
            var attemptedReplace = !skipReplace && File.Exists(target);
            try
            {
                if (attemptedReplace)
                {
                    try
                    {
                        ReplaceFailureHookForTests?.Invoke();
                        File.Replace(tmp, target, null, ignoreMetadataErrors: true);
                    }
                    catch (FileNotFoundException)
                    {
                        // 目标在替换瞬间被外部并发删除：退回带覆盖的 Move
                        beforeCommit?.Invoke(tmp);
                        File.Move(tmp, target, overwrite: true);
                    }
                }
                else
                {
                    File.Move(tmp, target, overwrite: true);
                }
                return;
            }
            catch (IOException ex) when (IsTransientIo(ex) && i < CommitRetryDelaysMs.Length)
            {
                Thread.Sleep(CommitRetryDelaysMs[i]);
            }
            catch (IOException ex) when (attemptedReplace && IsTransientIo(ex))
            {
                // File.Replace 重试耗尽仍失败（如 FAT32/exFAT 卷不支持 ReplaceFile API）：
                // 退回带覆盖的 File.Move，Move 自身再失败才上抛
                AppLog.Warn("AtomicFile.Commit", $"File.Replace kept failing on {target}, falling back to File.Move", ex);
                skipReplace = true;
            }
        }
    }
}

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

    public static void WriteAllText(string path, string contents, Encoding? encoding = null)
    {
        var enc = encoding ?? Utf8NoBom;
        WriteTempAndCommit(path, fs =>
        {
            using var sw = new StreamWriter(fs, enc, bufferSize: 4096, leaveOpen: true);
            sw.Write(contents);
            sw.Flush();
        });
    }

    public static void WriteAllBytes(string path, byte[] data)
    {
        WriteTempAndCommit(path, fs => fs.Write(data, 0, data.Length));
    }

    static void WriteTempAndCommit(string path, Action<FileStream> write)
    {
        var tmp = path + ".tmp";
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                write(fs);
                fs.Flush(true);
            }
            if (File.Exists(path))
                File.Replace(tmp, path, null, ignoreMetadataErrors: true);
            else
                File.Move(tmp, path);
        }
        catch
        {
            try
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
            catch { }
            throw;
        }
    }
}

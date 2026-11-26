using System.IO;
using System.Text;

namespace TodoApp.Services;

/// <summary>
/// Markdown 文件编码识别与原子写回：
/// 按 UTF-8 BOM → 严格 UTF-8（无 BOM）→ GB18030 探测原编码，保存时保持原编码与 BOM 状态并通过 AtomicFile 落盘。
/// </summary>
public static class MdFileIo
{
    public static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    public static readonly Encoding Utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    static MdFileIo()
    {
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); }
        catch { }
    }

    public static (string Text, Encoding Encoding) ReadSmart(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return DecodeSmart(bytes);
    }

    public static (string Text, Encoding Encoding) DecodeSmart(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return (Utf8NoBom.GetString(bytes, 3, bytes.Length - 3), Utf8Bom);

        try
        {
            var strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return (strict.GetString(bytes), Utf8NoBom);
        }
        catch (DecoderFallbackException)
        {
            try
            {
                var gb = Encoding.GetEncoding("GB18030");
                return (gb.GetString(bytes), gb);
            }
            catch (Exception ex)
            {
                AppLog.Warn("MdFileIoEncoding", "GB18030 fallback failed, using UTF-8", ex);
                return (Utf8NoBom.GetString(bytes), Utf8NoBom);
            }
        }
    }

    public static void WriteSmart(string path, string contents, Encoding? encoding)
    {
        AtomicFile.WriteAllText(path, contents, encoding ?? Utf8NoBom);
    }

    public static Encoding ResolveEncoding(string? webName, bool hasBom)
    {
        if (string.IsNullOrEmpty(webName) || webName.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
            return hasBom ? Utf8Bom : Utf8NoBom;
        try { return Encoding.GetEncoding(webName); }
        catch (Exception ex)
        {
            AppLog.Warn("MdFileIoResolveEncoding", $"Unknown encoding {webName}", ex);
            return Utf8NoBom;
        }
    }

    public static bool HasUtf8Bom(Encoding encoding) =>
        encoding.CodePage == Encoding.UTF8.CodePage && encoding.GetPreamble().Length > 0;
}

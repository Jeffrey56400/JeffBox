using System.IO;
using System.Text;

namespace TodoApp.Services;

/// <summary>
/// Markdown 文件编码识别与原子写回：
/// 按 UTF-8 BOM → UTF-16 BOM（FF FE / FE FF）→ 无 BOM UTF-16 启发式 → 严格 UTF-8 → GB18030 探测原编码，
/// 保存时保持原编码与 BOM 状态并通过 AtomicFile 落盘。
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

        // UTF-16 BOM（FF FE / FE FF）：按对应编码解码，保存时保持 UTF-16 与 BOM 写回，
        // 避免 FF 首字节把严格 UTF-8 打失败后被 GB18030 兜底解成乱码并写回损毁
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return (Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2), Encoding.Unicode);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return (Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2), Encoding.BigEndianUnicode);

        // 无 BOM 的 UTF-16：FF 首字节同样会把严格 UTF-8 打失败，而内嵌 NUL 又是合法 UTF-8，
        // 两条路都产出乱码，故先做保守启发式识别
        if (LooksLikeBomlessUtf16(bytes, out var utf16))
            return (utf16.GetString(bytes), utf16);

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

    /// <summary>
    /// 无 BOM UTF-16 的保守启发式：开头若干字节里「高位字节」大量为 0（以 ASCII/半角为主的 UTF-16 形态）才判定，
    /// 宁可不识别也不误判普通 UTF-8 / GB18030 文本。LE 的高位字节落在奇数下标，BE 落在偶数下标。
    /// </summary>
    static bool LooksLikeBomlessUtf16(byte[] bytes, out Encoding encoding)
    {
        encoding = Encoding.Unicode;
        // UTF-16 的字节数必为偶数；样本过短不足以判断，保守跳过
        if (bytes.Length < 4 || (bytes.Length & 1) != 0)
            return false;

        int sample = Math.Min(bytes.Length, 256); // 前 128 个字符
        int pairs = sample / 2;
        int highZeroLe = 0, highZeroBe = 0;
        for (int i = 0; i + 1 < sample; i += 2)
        {
            if (bytes[i + 1] == 0) highZeroLe++;
            if (bytes[i] == 0) highZeroBe++;
        }

        // 超过一半采样位为 0 才判定；LE / BE 同时命中（如全零字节）时按 Windows 常见的 LE 处理
        bool le = highZeroLe * 2 >= pairs;
        bool be = highZeroBe * 2 >= pairs;
        if (!le && !be)
            return false;
        encoding = le ? Encoding.Unicode : Encoding.BigEndianUnicode;
        return true;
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

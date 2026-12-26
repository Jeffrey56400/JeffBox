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
    public static readonly Encoding Utf16LeBom = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
    public static readonly Encoding Utf16BeBom = new UnicodeEncoding(bigEndian: true, byteOrderMark: true);
    public static readonly Encoding Utf16LeNoBom = new UnicodeEncoding(bigEndian: false, byteOrderMark: false);
    public static readonly Encoding Utf16BeNoBom = new UnicodeEncoding(bigEndian: true, byteOrderMark: false);
    public static readonly Encoding Utf32LeBom = new UTF32Encoding(bigEndian: false, byteOrderMark: true);
    public static readonly Encoding Utf32BeBom = new UTF32Encoding(bigEndian: true, byteOrderMark: true);
    public static readonly Encoding Utf32LeNoBom = new UTF32Encoding(bigEndian: false, byteOrderMark: false);
    public static readonly Encoding Utf32BeNoBom = new UTF32Encoding(bigEndian: true, byteOrderMark: false);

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

        // 4 字节 UTF-32 BOM（FF FE 00 00 / 00 00 FE FF）必须在 2 字节 UTF-16LE BOM（FF FE）之前识别，
        // 否则 UTF-32LE 会被误判成 UTF-16LE 仅剥 2 字节解出含 NUL 的乱码并在写回时损毁原文件
        if (bytes.Length >= 4 && (bytes.Length & 3) == 0)
        {
            if (bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00)
                return (Utf32LeNoBom.GetString(bytes, 4, bytes.Length - 4), Utf32LeBom);
            if (bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF)
                return (Utf32BeNoBom.GetString(bytes, 4, bytes.Length - 4), Utf32BeBom);
        }

        // UTF-16 BOM（FF FE / FE FF）：按对应编码解码，保存时保持 UTF-16 与 BOM 写回，
        // 避免 FF 首字节把严格 UTF-8 打失败后被 GB18030 兜底解成乱码并写回损毁
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return (Utf16LeNoBom.GetString(bytes, 2, bytes.Length - 2), Utf16LeBom);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return (Utf16BeNoBom.GetString(bytes, 2, bytes.Length - 2), Utf16BeBom);

        // 无 BOM 的 UTF-16：返回无 BOM 的 UnicodeEncoding，保存时不会静默注入 BOM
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
        encoding = Utf16LeNoBom;
        // UTF-16 的字节数必为偶数；样本过短不足以判断，保守跳过
        if (bytes.Length < 4 || (bytes.Length & 1) != 0)
            return false;

        int sample = Math.Min(bytes.Length, 256); // 前 128 个字符
        int pairs = sample / 2;
        int highZeroLe = 0, highZeroBe = 0, doubleZero = 0;
        for (int i = 0; i + 1 < sample; i += 2)
        {
            if (bytes[i] == 0 && bytes[i + 1] == 0) doubleZero++;
            if (bytes[i + 1] == 0) highZeroLe++;
            if (bytes[i] == 0) highZeroBe++;
        }

        // 排除大量 00 00 双零字节（如二进制或 UTF-32），仅当半数以上采样对呈单侧高位 0 时判为无 BOM UTF-16
        if (doubleZero * 4 >= pairs)
            return false;

        bool le = (highZeroLe - doubleZero) * 2 >= pairs;
        bool be = (highZeroBe - doubleZero) * 2 >= pairs;
        if (!le && !be)
            return false;
        encoding = le ? Utf16LeNoBom : Utf16BeNoBom;
        return true;
    }

    internal static string DiskDigest(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return "missing";
        }
    }

    internal static string WriteVersion(string path, string text, Encoding encoding, string? expected)
    {
        string? saved = null;
        AtomicFile.WriteChecked(path, text, encoding, temp =>
        {
            saved ??= DiskDigest(temp);
            if (expected == null || DiskDigest(path) != expected)
                throw new MdConflictException();
        }, createOnly: expected == "missing");
        return saved!;
    }

    public static void WriteSmart(string path, string contents, Encoding? encoding)
    {
        AtomicFile.WriteAllText(path, contents, encoding ?? Utf8NoBom);
    }

    public static Encoding ResolveEncoding(string? webName, bool hasBom)
    {
        if (string.IsNullOrEmpty(webName) || webName.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
            return hasBom ? Utf8Bom : Utf8NoBom;
        if (webName.Equals("utf-16", StringComparison.OrdinalIgnoreCase) ||
            webName.Equals("unicode", StringComparison.OrdinalIgnoreCase))
            return hasBom ? Utf16LeBom : Utf16LeNoBom;
        if (webName.Equals("utf-16BE", StringComparison.OrdinalIgnoreCase) ||
            webName.Equals("unicodeFFFE", StringComparison.OrdinalIgnoreCase))
            return hasBom ? Utf16BeBom : Utf16BeNoBom;
        if (webName.Equals("utf-32", StringComparison.OrdinalIgnoreCase))
            return hasBom ? Utf32LeBom : Utf32LeNoBom;
        if (webName.Equals("utf-32BE", StringComparison.OrdinalIgnoreCase))
            return hasBom ? Utf32BeBom : Utf32BeNoBom;
        try { return Encoding.GetEncoding(webName); }
        catch (Exception ex)
        {
            AppLog.Warn("MdFileIoResolveEncoding", $"Unknown encoding {webName}", ex);
            return Utf8NoBom;
        }
    }

    public static bool HasBom(Encoding encoding) => encoding.GetPreamble().Length > 0;

    public static bool HasUtf8Bom(Encoding encoding) => encoding.GetPreamble().Length > 0;
}

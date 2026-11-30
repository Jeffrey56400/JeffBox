using System.IO;
using System.Text;
using TodoApp.Services;

namespace JeffBox.Tests;

/// <summary>
/// 2026-11-30 发布前缺陷修复回归测试：笔记数据服务组
/// （MdFileIo / MdDraftStore / MdAssetCleaner / MdFolderIndex / MdClipboard）。
/// </summary>
public class Fix1130MdServicesTests
{
    // ---------- 修复项 1：UTF-16（含 BOM 与无 BOM 启发式）的识别与编码保持 ----------

    [Fact]
    public void FileIo_Utf16WithBom_DecodesAndWritesBackWithSameEncoding()
    {
        using var sb = new SandboxScope();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        const string text = "# 笔记\n\nUTF-16 内容 with ASCII mixed\n";

        var lePath = sb.PathInData("utf16le.md");
        var bePath = sb.PathInData("utf16be.md");
        File.WriteAllBytes(lePath, Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray());
        File.WriteAllBytes(bePath, Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes(text)).ToArray());

        // UTF-16LE（FF FE BOM，PowerShell 5.1 Out-File 默认形态）
        var (leText, leEnc) = MdFileIo.ReadSmart(lePath);
        Assert.Equal(text, leText);
        Assert.Equal("utf-16", leEnc.WebName);
        MdFileIo.WriteSmart(lePath, leText + "!", leEnc);
        var leBytes = File.ReadAllBytes(lePath);
        Assert.Equal((byte)0xFF, leBytes[0]);
        Assert.Equal((byte)0xFE, leBytes[1]);
        Assert.Equal(Encoding.Unicode.GetBytes(text + "!"), leBytes.Skip(2).ToArray());

        // UTF-16BE（FE FF BOM，Notepad「Unicode」大端形态）
        var (beText, beEnc) = MdFileIo.ReadSmart(bePath);
        Assert.Equal(text, beText);
        Assert.Equal("utf-16BE", beEnc.WebName);
        MdFileIo.WriteSmart(bePath, beText + "!", beEnc);
        var beBytes = File.ReadAllBytes(bePath);
        Assert.Equal((byte)0xFE, beBytes[0]);
        Assert.Equal((byte)0xFF, beBytes[1]);
        Assert.Equal(Encoding.BigEndianUnicode.GetBytes(text + "!"), beBytes.Skip(2).ToArray());
    }

    [Fact]
    public void FileIo_Utf16WithoutBom_HeuristicDetectsAndKeepsContent()
    {
        using var sb = new SandboxScope();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        const string text = "无 BOM 的 UTF-16 正文 plain ascii body\n- list item\n";

        var lePath = sb.PathInData("utf16le-nobom.md");
        var bePath = sb.PathInData("utf16be-nobom.md");
        File.WriteAllBytes(lePath, Encoding.Unicode.GetBytes(text));
        File.WriteAllBytes(bePath, Encoding.BigEndianUnicode.GetBytes(text));

        var (leText, leEnc) = MdFileIo.ReadSmart(lePath);
        Assert.Equal(text, leText);
        Assert.Equal("utf-16", leEnc.WebName);
        MdFileIo.WriteSmart(lePath, leText, leEnc);
        Assert.True(File.ReadAllBytes(lePath).Length > 0);
        Assert.Equal(text, Encoding.Unicode.GetString(File.ReadAllBytes(lePath).Skip(2).ToArray()));

        var (beText, beEnc) = MdFileIo.ReadSmart(bePath);
        Assert.Equal(text, beText);
        Assert.Equal("utf-16BE", beEnc.WebName);
    }

    [Fact]
    public void FileIo_HeuristicDoesNotMisfireOnUtf8AndGb18030()
    {
        using var sb = new SandboxScope();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gb = Encoding.GetEncoding("GB18030");

        var utf8Path = sb.PathInData("still-utf8.md");
        File.WriteAllBytes(utf8Path, new UTF8Encoding(false).GetBytes("# 中文标题\n\n正文 ASCII mixed 内容\n"));
        var (utf8Text, utf8Enc) = MdFileIo.ReadSmart(utf8Path);
        Assert.Equal("# 中文标题\n\n正文 ASCII mixed 内容\n", utf8Text);
        Assert.False(MdFileIo.HasUtf8Bom(utf8Enc));
        Assert.Equal("utf-8", utf8Enc.WebName);

        var gbPath = sb.PathInData("still-gb.md");
        File.WriteAllBytes(gbPath, gb.GetBytes("GB18030中文编码"));
        var (gbText, gbEnc) = MdFileIo.ReadSmart(gbPath);
        Assert.Equal("GB18030中文编码", gbText);
        Assert.Equal(gb.CodePage, gbEnc.CodePage);
    }
}

using System.IO;
using System.Text;
using TodoApp.Services;

namespace JeffBox.Tests;

public class TaskLoadEncodingTests
{
    [Theory]
    [InlineData("utf8")]
    [InlineData("utf8-bom")]
    [InlineData("utf16")]
    [InlineData("utf16be")]
    [InlineData("utf32")]
    [InlineData("utf32be")]
    public void ReadJsonPreservesExistingEncodingSupport(string label)
    {
        using var sandbox = new SandboxScope();
        var file = sandbox.PathInData("todos.json");
        Encoding encoding = label switch
        {
            "utf16" => Encoding.Unicode,
            "utf16be" => Encoding.BigEndianUnicode,
            "utf32" => Encoding.UTF32,
            "utf32be" => new UTF32Encoding(true, true),
            "utf8-bom" => Encoding.UTF8,
            _ => new UTF8Encoding(false)
        };
        File.WriteAllText(file, """[{"Text":"中文 · café ✓","children":[{"text":"child"}],},]""", encoding);
        var row = Assert.Single(TodoStorage.Load());
        Assert.Equal("中文 · café ✓", row.Text);
        Assert.Equal("child", Assert.Single(row.Children).Text);
        Assert.False(TodoStorage.LastLoadFailed);
        Assert.True(TodoStorage.CanCleanAttachments);
    }

    [Fact]
    public void InvalidUtf8DoesNotSilentlyReplaceASavedTitle()
    {
        using var sandbox = new SandboxScope();
        var file = sandbox.PathInData("todos.json");
        byte[] data = Encoding.UTF8.GetBytes("""[{"Text":"sample"}]""");
        data[Array.IndexOf(data, (byte)'p')] = 0xff;
        File.WriteAllBytes(file, data);
        Assert.Empty(TodoStorage.Load());
        Assert.True(TodoStorage.LastLoadFailed);
        Assert.False(TodoStorage.CanCleanAttachments);
        Assert.Equal(data, File.ReadAllBytes(file));
    }
}

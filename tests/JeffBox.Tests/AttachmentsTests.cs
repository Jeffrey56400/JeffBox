using System.IO;
using TodoApp.Models;
using TodoApp.Services;

namespace JeffBox.Tests;

public class AttachmentsTests
{
    [Theory]
    [InlineData("photo..png", true)]
    [InlineData("a..b..c.jpg", true)]
    [InlineData("..leading.webp", true)]
    [InlineData("normal.png", true)]
    [InlineData("..", false)]
    [InlineData(".", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("../secret.png", false)]
    [InlineData("..\\secret.png", false)]
    [InlineData("sub/file.png", false)]
    [InlineData("sub\\file.png", false)]
    [InlineData("C:\\Windows\\win.ini", false)]
    [InlineData("C:evil.png", false)]
    public void IsValidFileName_AcceptsDoubleDotFilenamesAndRejectsTraversal(string name, bool expected)
    {
        Assert.Equal(expected, Attachments.IsValidFileName(name));
    }

    [Fact]
    public void GetPath_AllowsDoubleDotFilesInsideTodoFolderAndRejectsOutside()
    {
        using var sb = new SandboxScope();
        var todoId = Guid.NewGuid();
        var todoDir = sb.PathInData(Path.Combine("attachments", todoId.ToString("N")));
        Directory.CreateDirectory(todoDir);

        var doubleDotFile = Path.Combine(todoDir, "shot..v2.png");
        File.WriteAllBytes(doubleDotFile, [1, 2, 3]);

        // 外部文件不应被穿越读取
        var outsideFile = sb.PathInData("attachments/secret.png");
        File.WriteAllBytes(outsideFile, [9, 9, 9]);

        Assert.Equal(Path.GetFullPath(doubleDotFile), Attachments.GetPath(todoId, "shot..v2.png"));
        Assert.Null(Attachments.GetPath(todoId, "../secret.png"));
        Assert.Null(Attachments.GetPath(todoId, "..\\secret.png"));
        Assert.Null(Attachments.GetPath(todoId, outsideFile));
    }

    [Fact]
    public void AddCopyBytes_AndDeleteAll_ManageAttachmentLifecycle()
    {
        using var sb = new SandboxScope();
        var id = Guid.NewGuid();

        var fileName = Attachments.AddCopyBytes(id, [10, 20, 30], ".png");
        Assert.NotNull(fileName);
        var path = Attachments.GetPath(id, fileName!);
        Assert.NotNull(path);
        Assert.Equal([10, 20, 30], File.ReadAllBytes(path!));

        Attachments.DeleteAll(id);
        Assert.Null(Attachments.GetPath(id, fileName!));
    }

    [Fact]
    public void CleanupOrphans_NeverDeletesWhenRootsEmptyOrLoadFailed()
    {
        using var sb = new SandboxScope();
        var liveId = Guid.NewGuid();
        var orphanId = Guid.NewGuid();

        var liveName = Attachments.AddCopyBytes(liveId, [1], ".png")!;
        var orphanName = Attachments.AddCopyBytes(orphanId, [2], ".png")!;

        // 1. 列表为空时绝不删附件
        Attachments.CleanupOrphans([]);
        Assert.NotNull(Attachments.GetPath(liveId, liveName));
        Assert.NotNull(Attachments.GetPath(orphanId, orphanName));

        // 2. LastLoadFailed == true 时绝不删附件（即使传入非空列表）
        File.WriteAllText(sb.PathInData("todos.json"), "{corrupt");
        TodoStorage.Load();
        Assert.True(TodoStorage.LastLoadFailed);

        Attachments.CleanupOrphans([new TodoItem { Id = liveId, Text = "Live" }]);
        Assert.NotNull(Attachments.GetPath(liveId, liveName));
        Assert.NotNull(Attachments.GetPath(orphanId, orphanName));

        // 3. 恢复正常加载且列表非空时，仅删除孤儿目录（含子任务附件应被保留）
        var childId = Guid.NewGuid();
        var childName = Attachments.AddCopyBytes(childId, [3], ".png")!;
        File.Delete(sb.PathInData("todos.json"));
        TodoStorage.Load(); // Re-evaluate protection after the corrupt test fixture is removed.
        var rootWithChild = new TodoItem
        {
            Id = liveId,
            Text = "Live",
            Children = [new TodoItem { Id = childId, Text = "Child" }]
        };
        TodoStorage.Save([rootWithChild]);
        TodoStorage.Load();
        Assert.False(TodoStorage.LastLoadFailed);

        Attachments.CleanupOrphans([rootWithChild]);
        Assert.NotNull(Attachments.GetPath(liveId, liveName));
        Assert.NotNull(Attachments.GetPath(childId, childName));
        Assert.Null(Attachments.GetPath(orphanId, orphanName));
    }
}

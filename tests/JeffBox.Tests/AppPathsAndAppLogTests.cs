using System.IO;
using TodoApp.Services;

namespace JeffBox.Tests;

public class AppPathsAndAppLogTests
{
    [Fact]
    public void MigrateDirectory_MigratesEvenWhenDataDirAlreadyCreatedWithLogs()
    {
        using var sb = new SandboxScope();
        var root = Path.Combine(Path.GetTempPath(), "jb-mig-" + Guid.NewGuid().ToString("N"));
        var legacy = Path.Combine(root, "TodoApp");
        var data = Path.Combine(root, "JeffBox");

        try
        {
            // 准备旧版数据目录
            Directory.CreateDirectory(Path.Combine(legacy, "attachments", "abc"));
            File.WriteAllText(Path.Combine(legacy, "todos.json"), """[{"Text":"OldTodo"}]""");
            File.WriteAllText(Path.Combine(legacy, "attachments", "abc", "pic.png"), "img");

            // 模拟 DataDir 在迁移前已被提前创建，并已有 crash.log / open_request.txt
            Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "crash.log"), "prior log");
            File.WriteAllText(Path.Combine(data, "open_request.txt"), "note.md");

            var migrated = AppPaths.MigrateDirectory(legacy, data);

            Assert.True(migrated);
            Assert.True(File.Exists(Path.Combine(data, "todos.json")));
            Assert.True(File.Exists(Path.Combine(data, "attachments", "abc", "pic.png")));
            Assert.Equal("prior log", File.ReadAllText(Path.Combine(data, "crash.log")));
            Assert.True(File.Exists(Path.Combine(data, ".migrated")));

            // 再次调用不应覆盖或复活已删除的用户数据
            File.Delete(Path.Combine(data, "todos.json"));
            var secondRun = AppPaths.MigrateDirectory(legacy, data);
            Assert.False(secondRun);
            Assert.False(File.Exists(Path.Combine(data, "todos.json")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void MigrateDirectory_SkipsWhenUserDataAlreadyExists()
    {
        using var sb = new SandboxScope();
        var root = Path.Combine(Path.GetTempPath(), "jb-mig2-" + Guid.NewGuid().ToString("N"));
        var legacy = Path.Combine(root, "TodoApp");
        var data = Path.Combine(root, "JeffBox");

        try
        {
            Directory.CreateDirectory(legacy);
            File.WriteAllText(Path.Combine(legacy, "todos.json"), """[{"Text":"Old"}]""");
            Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "todos.json"), """[{"Text":"New"}]""");

            var migrated = AppPaths.MigrateDirectory(legacy, data);

            Assert.False(migrated);
            Assert.Contains("New", File.ReadAllText(Path.Combine(data, "todos.json")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void EnsureMigrated_IsNoOpInSandbox()
    {
        using var sb = new SandboxScope();
        Assert.True(AppPaths.IsSandbox);
        AppPaths.EnsureMigrated();
        Assert.False(File.Exists(sb.PathInData(".migrated")));
    }

    [Fact]
    public void AppLog_DeduplicatesRepeatedErrorsAndRotatesAtMaxSize()
    {
        using var sb = new SandboxScope();
        AppLog.MaxLogBytes = 300;

        var ex = new InvalidOperationException("Boom");
        AppLog.Error("TestSrc", ex);
        AppLog.Error("TestSrc", ex);
        AppLog.Error("TestSrc", ex);

        var log = File.ReadAllText(AppLog.LogPath);
        Assert.Contains("TestSrc", log);
        Assert.Contains("x1", log);
        Assert.Contains("x2", log);

        for (var i = 0; i < 20; i++)
            AppLog.Warn($"Src{i}", new string('A', 60));

        Assert.True(File.Exists(AppLog.LogPath));
        Assert.True(new FileInfo(AppLog.LogPath).Length <= AppLog.MaxLogBytes);
        Assert.True(File.Exists(AppLog.LogPath + ".1"));
    }
}

using System.IO;
using System.IO.Compression;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;

namespace JeffBox.Tests;

public class V14PersistenceTests
{
    [Fact]
    public void FailedFlush_RetainsLatestRevision_WithoutPublishingStaleBackup()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "old-todo" }]);
        var tools = new LauncherData { Categories = [new LaunchCategory { Name = "old-category" }] };
        LauncherStorage.Save(tools);
        var target = Path.Combine(sb.TempDir, "previous.zip");
        DataBackup.Export(target);
        var prior = File.ReadAllBytes(target);
        using (File.Open(sb.PathInData("todos.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        using (File.Open(sb.PathInData("tools.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            TodoStorage.ScheduleSave(() => [new TodoItem { Text = "intermediate" }]);
            tools.Categories[0].Name = "latest-category";
            LauncherStorage.ScheduleSave(tools);
            Assert.False(TodoStorage.TryFlush().Success);
            Assert.False(LauncherStorage.TryFlush().Success);
            TodoStorage.ScheduleSave(() => [new TodoItem { Text = "latest-todo" }]);
            Assert.False(TodoStorage.TryFlush().Success);
            Assert.Throws<IOException>(() => DataBackup.Export(target));
            Assert.Equal(prior, File.ReadAllBytes(target));
            Assert.False(DataBackup.TryCreateDailyAutoBackup());
        }
        Assert.True(TodoStorage.TryFlush().Success);
        Assert.True(LauncherStorage.TryFlush().Success);
        DataBackup.Export(target);
        using var zip = ZipFile.OpenRead(target);
        string Read(string name)
        {
            using var input = new StreamReader(zip.GetEntry(name)!.Open());
            return input.ReadToEnd();
        }
        Assert.Contains("latest-todo", Read("todos.json"));
        Assert.Contains("latest-category", Read("tools.json"));
        Assert.Equal("latest-todo", TodoStorage.Load().Single().Text);
        Assert.Equal("latest-category", LauncherStorage.Load().Categories.Single().Name);
    }

    [Fact]
    public void NullOrMissingIndex_CannotAuthorizeOrphanCleanup()
    {
        using var sb = new SandboxScope();
        var id = Guid.NewGuid();
        var name = Attachments.AddCopyBytes(id, [1, 2, 3], ".png")!;
        var img = Attachments.GetPath(id, name)!;
        Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(img)!, DateTime.UtcNow.AddDays(-5));
        Attachments.CleanupOrphans(TodoStorage.Load());
        Assert.True(File.Exists(img));
        File.WriteAllText(sb.PathInData("todos.json"), "null");
        Attachments.CleanupOrphans(TodoStorage.Load());
        Assert.True(TodoStorage.LastLoadFailed);
        Assert.True(File.Exists(img));
    }

    [Fact]
    public void ManualAndSafetyArchives_WithOnlyANote_RoundTripAndKeepUnrelatedTasks()
    {
        using var sb = new SandboxScope();
        MdDraftStore.Save(null, MdFileIo.Utf8NoBom, "only draft");
        new AppSettings { Language = "en" }.Save();
        var path = DataBackup.ExportToTemp();
        Assert.True(DataBackup.ValidateBackup(path).IsValid);
        Assert.True(DataBackup.TryCreateDailyAutoBackup());
        TodoStorage.Save([new TodoItem { Text = "independent" }]);
        MdDraftStore.Save(null, MdFileIo.Utf8NoBom, "changed");
        DataBackup.Restore(path);
        Assert.Equal("independent", TodoStorage.Load().Single().Text);
        Assert.Equal("only draft", MdDraftStore.TryLoad()?.Content);
    }

    [Fact]
    public void InvalidExport_DoesNotReplaceLastGoodFile()
    {
        using var sb = new SandboxScope();
        var target = Path.Combine(sb.TempDir, "safe.zip");
        TodoStorage.Save([new TodoItem { Text = "valid" }]);
        DataBackup.Export(target);
        var prior = File.ReadAllBytes(target);
        File.WriteAllText(sb.PathInData("todos.json"), "{");
        Assert.Throws<InvalidDataException>(() => DataBackup.Export(target));
        Assert.Equal(prior, File.ReadAllBytes(target));
    }

    [Fact]
    public void Rotation_ProtectsTheSourceAndUnownedFiles()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "initial" }]);
        var source = DataBackup.ExportToTemp();
        File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddDays(-3));
        TodoStorage.Save([new TodoItem { Text = "recent" }]);
        DataBackup.ExportToTemp();
        DataBackup.ExportToTemp();
        var other = Path.Combine(sb.TempDir, "JeffBox-preimport-mine.zip");
        File.WriteAllText(other, "user-owned");
        DataBackup.ExportSafetyCopy(source);
        DataBackup.Restore(source);
        Assert.True(File.Exists(source));
        Assert.True(File.Exists(other));
        Assert.Equal("initial", TodoStorage.Load().Single().Text);
        Directory.CreateDirectory(DataBackup.AutoBackupsDir);
        var unowned = Path.Combine(DataBackup.AutoBackupsDir, "auto-manual.zip");
        File.WriteAllText(unowned, "manual");
        DataBackup.CleanupOldAutoBackups(DataBackup.AutoBackupsDir, 0);
        Assert.True(File.Exists(unowned));
    }
}

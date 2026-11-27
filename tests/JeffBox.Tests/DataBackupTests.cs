using System.IO;
using System.IO.Compression;
using TodoApp.Models;
using TodoApp.Services;

namespace JeffBox.Tests;

public class DataBackupTests
{
    [Fact]
    public void Export_RejectsTargetInsideDataDir()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "Task" }]);

        Assert.Throws<InvalidOperationException>(() => DataBackup.Export(sb.PathInData("backup.zip")));
        Assert.Throws<InvalidOperationException>(() => DataBackup.Export(sb.PathInData("sub/backup.zip")));
        Assert.Throws<InvalidOperationException>(() => DataBackup.Export(sb.DataDir));

        // 共享前缀的兄弟目录应允许导出
        var siblingDir = sb.DataDir + "-sibling";
        Directory.CreateDirectory(siblingDir);
        try
        {
            var siblingZip = Path.Combine(siblingDir, "ok.zip");
            DataBackup.Export(siblingZip);
            Assert.True(File.Exists(siblingZip));
        }
        finally
        {
            if (Directory.Exists(siblingDir)) Directory.Delete(siblingDir, true);
        }
    }

    [Fact]
    public void Export_Validate_AndRestore_RoundTripsCleanly()
    {
        using var sb = new SandboxScope();
        var itemId = Guid.NewGuid();
        TodoStorage.Save([new TodoItem { Id = itemId, Text = "Backup Task" }]);
        var s = new AppSettings { Language = "en", Theme = "dark" };
        s.Save();
        var attName = Attachments.AddCopyBytes(itemId, [42, 43], ".png")!;
        File.WriteAllText(sb.PathInData("tools.json"), """{ "Categories": [] }""");
        File.WriteAllText(sb.PathInData("stale.tmp"), "should skip");

        var exportDir = Path.Combine(Path.GetTempPath(), "jb-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(exportDir);
        try
        {
            var zipPath = Path.Combine(exportDir, "backup.zip");
            DataBackup.Export(zipPath);

            var check = DataBackup.ValidateBackup(zipPath);
            Assert.True(check.IsValid);
            Assert.True(DataBackup.LooksLikeBackup(zipPath));

            // 确认临时文件未打入压缩包
            using (var z = ZipFile.OpenRead(zipPath))
                Assert.DoesNotContain(z.Entries, e => e.FullName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));

            // 清空原数据后再恢复
            File.Delete(sb.PathInData("todos.json"));
            File.Delete(sb.PathInData("settings.json"));
            Attachments.DeleteAll(itemId);

            DataBackup.Restore(zipPath);

            var restoredTodos = TodoStorage.Load();
            Assert.Single(restoredTodos);
            Assert.Equal("Backup Task", restoredTodos[0].Text);
            Assert.Equal("en", AppSettings.Load().Language);
            Assert.NotNull(Attachments.GetPath(itemId, attName));
        }
        finally
        {
            if (Directory.Exists(exportDir)) Directory.Delete(exportDir, true);
        }
    }

    [Fact]
    public void Restore_DeletesFilesThatAreNotInTheArchive()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "Keep" }]);

        var exportDir = Path.Combine(Path.GetTempPath(), "jb-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(exportDir);
        try
        {
            var zipPath = Path.Combine(exportDir, "backup.zip");
            DataBackup.Export(zipPath);

            var draftDir = sb.PathInData("md-drafts");
            Directory.CreateDirectory(draftDir);
            var draft = Path.Combine(draftDir, "draft.json");
            File.WriteAllText(draft, "written after the backup");

            DataBackup.Restore(zipPath);

            Assert.False(File.Exists(draft));
            Assert.False(Directory.Exists(draftDir));
            var restored = TodoStorage.Load();
            Assert.Single(restored);
            Assert.Equal("Keep", restored[0].Text);
        }
        finally
        {
            if (Directory.Exists(exportDir)) Directory.Delete(exportDir, true);
        }
    }

    [Fact]
    public void Restore_KeepsTheArchiveWhenItLivesInsideTheDataDirectory()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "Keep" }]);
        File.WriteAllText(sb.PathInData("tools.json"), """{ "Categories": [] }""");

        var exportDir = Path.Combine(Path.GetTempPath(), "jb-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(exportDir);
        try
        {
            var outside = Path.Combine(exportDir, "backup.zip");
            DataBackup.Export(outside);
            var inside = sb.PathInData("backup.zip");
            File.Copy(outside, inside);
            File.WriteAllText(sb.PathInData("later.txt"), "after backup");

            DataBackup.Restore(inside);

            Assert.True(File.Exists(inside));
            Assert.False(File.Exists(sb.PathInData("later.txt")));
            Assert.Equal("Keep", TodoStorage.Load()[0].Text);
        }
        finally
        {
            if (Directory.Exists(exportDir)) Directory.Delete(exportDir, true);
        }
    }

    [Fact]
    public void Restore_MoveFailure_PutsAlreadyMovedFilesBack()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "Keep" }]);
        var exportDir = Path.Combine(Path.GetTempPath(), "jb-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(exportDir);
        try
        {
            var zipPath = Path.Combine(exportDir, "backup.zip");
            DataBackup.Export(zipPath);
            TodoStorage.Save([new TodoItem { Text = "Changed" }]);
            File.WriteAllText(sb.PathInData("first.txt"), "one");
            File.WriteAllText(sb.PathInData("second.txt"), "two");

            DataBackup.OnRemovingExtra = path =>
            {
                if (Path.GetFileName(path).Equals("second.txt", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("locked");
            };
            try
            {
                Assert.Throws<IOException>(() => DataBackup.Restore(zipPath));
            }
            finally
            {
                DataBackup.OnRemovingExtra = null;
            }

            Assert.True(File.Exists(sb.PathInData("first.txt")));
            Assert.True(File.Exists(sb.PathInData("second.txt")));
            Assert.Equal("Changed", TodoStorage.Load()[0].Text);
        }
        finally
        {
            if (Directory.Exists(exportDir)) Directory.Delete(exportDir, true);
        }
    }

    [Fact]
    public void Restore_PartialArchive_DoesNotDeleteMissingCoreFiles()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "Keep todos" }]);
        var settings = new AppSettings { Language = "en" };
        settings.Save();

        var zipPath = Path.Combine(Path.GetTempPath(), "jb-tools-only-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                WriteEntry(z, "tools.json", """{ "Categories": [] }""");

            DataBackup.Restore(zipPath);

            Assert.Equal("Keep todos", TodoStorage.Load()[0].Text);
            Assert.Equal("en", AppSettings.Load().Language);
            Assert.Equal("""{ "Categories": [] }""", File.ReadAllText(sb.PathInData("tools.json")).Trim());
        }
        finally
        {
            if (File.Exists(zipPath)) File.Delete(zipPath);
        }
    }

    [Fact]
    public void ValidateBackup_AndRestore_RejectInvalidJsonOrZipSlip()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "Original Safe Data" }]);

        var tempDir = Path.Combine(Path.GetTempPath(), "jb-badzip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            // 1. 损坏 todos.json
            var badTodosZip = Path.Combine(tempDir, "bad-todos.zip");
            using (var z = ZipFile.Open(badTodosZip, ZipArchiveMode.Create))
            {
                WriteEntry(z, "todos.json", "{ not an array");
            }
            var r1 = DataBackup.ValidateBackup(badTodosZip);
            Assert.False(r1.IsValid);
            Assert.Equal("todos.json", r1.InvalidEntry);
            Assert.Throws<InvalidDataException>(() => DataBackup.Restore(badTodosZip));

            // 2. 损坏 tools.json
            var badToolsZip = Path.Combine(tempDir, "bad-tools.zip");
            using (var z = ZipFile.Open(badToolsZip, ZipArchiveMode.Create))
            {
                WriteEntry(z, "tools.json", """{ "Categories": "oops" }""");
            }
            var r2 = DataBackup.ValidateBackup(badToolsZip);
            Assert.False(r2.IsValid);
            Assert.Equal("tools.json", r2.InvalidEntry);

            // 3. 损坏 settings.json
            var badSettingsZip = Path.Combine(tempDir, "bad-settings.zip");
            using (var z = ZipFile.Open(badSettingsZip, ZipArchiveMode.Create))
            {
                WriteEntry(z, "todos.json", "[]");
                WriteEntry(z, "settings.json", "{ broken");
            }
            var r3 = DataBackup.ValidateBackup(badSettingsZip);
            Assert.False(r3.IsValid);
            Assert.Equal("settings.json", r3.InvalidEntry);

            // 4. 缺少核心文件
            var noCoreZip = Path.Combine(tempDir, "no-core.zip");
            using (var z = ZipFile.Open(noCoreZip, ZipArchiveMode.Create))
            {
                WriteEntry(z, "settings.json", "{}");
            }
            Assert.False(DataBackup.ValidateBackup(noCoreZip).IsValid);

            // 5. Zip Slip 路径穿越
            var slipZip = Path.Combine(tempDir, "slip.zip");
            using (var z = ZipFile.Open(slipZip, ZipArchiveMode.Create))
            {
                WriteEntry(z, "todos.json", "[]");
                WriteEntry(z, "../escape.txt", "evil");
            }
            Assert.False(DataBackup.ValidateBackup(slipZip).IsValid);

            // 原数据未被任何无效 Restore 破坏
            var current = TodoStorage.Load();
            Assert.Single(current);
            Assert.Equal("Original Safe Data", current[0].Text);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void ExportToTemp_KeepsOnlyThreeMostRecentPreimportZips()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "Preimport" }]);

        var tempDir = Path.Combine(Path.GetTempPath(), "jb-preimport-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var unrelated = Path.Combine(tempDir, "keep-other-file.zip");
            File.WriteAllText(unrelated, "unrelated");

            var created = new List<string>();
            for (var i = 0; i < 5; i++)
            {
                var p = DataBackup.ExportToTemp(tempDir, keepCount: 3);
                File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(-10 + i));
                created.Add(p);
                // 再跑一次清理确保最新时间戳排序保留最后 3 个
                DataBackup.CleanupOldPreimports(tempDir, keepCount: 3);
            }

            var remaining = Directory.GetFiles(tempDir, "JeffBox-preimport-*.zip")
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
            Assert.Equal(3, remaining.Count);
            Assert.DoesNotContain(created[0], remaining);
            Assert.DoesNotContain(created[1], remaining);
            Assert.Contains(created[2], remaining);
            Assert.Contains(created[3], remaining);
            Assert.Contains(created[4], remaining);
            Assert.True(File.Exists(unrelated));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    static void WriteEntry(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name);
        using var sw = new StreamWriter(entry.Open());
        sw.Write(content);
    }
}

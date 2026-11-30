using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using TodoApp.Models;
using TodoApp.Services;

namespace JeffBox.Tests;

/// <summary>
/// 独立评审后的修复回归测试（数据与备份组，2026-11-30）：
/// 提交阶段回滚、回滚放回失败时保留隔离目录、受保护附件先隔离、导入中断标记文件、
/// 链接判定收紧为 junction / 符号链接、按实际解压字节数限额、不可访问子目录抛异常。
/// </summary>
public class Fix1130ReviewBackupTests
{
    // ---------- R5：提交阶段中途失败的回滚 ----------

    [Fact]
    public void Restore_CommitFailure_RollsBackDataDirToPreImportState()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "本地待办" }]);
        File.WriteAllText(sb.PathInData("tools.json"), """{ "Categories": [] }""");
        File.WriteAllText(sb.PathInData("extra.txt"), "导入前就在这里");
        var before = Snapshot(sb.DataDir);

        var zipPath = TempZip("jb-commit-rollback");
        try
        {
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                WriteEntry(z, "todos.json", """[{"Id":"00000000-0000-0000-0000-000000000001","Text":"备份待办"}]""");
                WriteEntry(z, "newdir/a.txt", "新目录里的新文件");
                WriteEntry(z, "newdir/b.txt", "同目录第二个文件");
                WriteEntry(z, "zzz/last.txt", "移到这个文件时注入失败");
            }

            // 前面的暂存文件已移入数据目录，移入最后一个之前失败：回滚必须把一切还原
            DataBackup.OnMovingStagedFile = target =>
            {
                if (target.EndsWith("last.txt", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("injected");
            };
            try
            {
                Assert.Throws<IOException>(() => DataBackup.Restore(zipPath));
            }
            finally
            {
                DataBackup.OnMovingStagedFile = null;
            }

            // 文件清单与内容与导入前完全一致（crash.log 是运行期日志，不计入）
            Assert.Equal(before, Snapshot(sb.DataDir));
            Assert.Equal("本地待办", TodoStorage.Load()[0].Text);
            Assert.Empty(EmptyDirectories(sb.DataDir)); // 提交阶段新建的目录不能留成空目录
            Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "jb-staging-*"));
            Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "jb-restore-*"));
        }
        finally
        {
            DataBackup.OnMovingStagedFile = null;
            DeleteFileIfExists(zipPath);
        }
    }

    [Fact]
    public void Restore_CommitFailure_KeepsProtectedLocalFilesUntouched()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "本地待办" }]);
        var pic = sb.PathInData("attachments/pic.png");
        Directory.CreateDirectory(Path.GetDirectoryName(pic)!);
        File.WriteAllText(pic, "本地附件");

        var zipPath = TempZip("jb-commit-protected");
        try
        {
            // 包里没有 todos.json：本地待办与附件是受保护数据，导入失败时必须原样留着
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                WriteEntry(z, "tools.json", """{ "Categories": [] }""");
                WriteEntry(z, "newdir/last.txt", "移到这个文件时注入失败");
            }

            DataBackup.OnMovingStagedFile = target =>
            {
                if (target.EndsWith("last.txt", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("injected");
            };
            try
            {
                Assert.Throws<IOException>(() => DataBackup.Restore(zipPath));
            }
            finally
            {
                DataBackup.OnMovingStagedFile = null;
            }

            Assert.Equal("本地待办", TodoStorage.Load()[0].Text);
            Assert.Equal("本地附件", File.ReadAllText(pic));
            Assert.Empty(EmptyDirectories(sb.DataDir));
            Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "jb-staging-*"));
            Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "jb-restore-*"));
        }
        finally
        {
            DataBackup.OnMovingStagedFile = null;
            DeleteFileIfExists(zipPath);
        }
    }

    // ---------- R2：回滚放回失败时不删隔离目录 ----------

    [Fact]
    public void Restore_RollbackWithUnrestorableFile_KeepsQuarantineDirectory_AndNamesItInException()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "本地待办" }]);
        var keepPath = sb.PathInData("keep.txt");
        File.WriteAllText(keepPath, "原文件");

        var zipPath = TempZip("jb-stranded");
        DataBackup.OnMovingStagedFile = target =>
        {
            if (target.EndsWith("last.txt", StringComparison.OrdinalIgnoreCase))
                throw new IOException("injected commit failure");
        };
        // 放回 keep.txt 前把它的原路径占成一个目录：File.Move 必然失败（模拟目标被占用）
        DataBackup.OnRestoringQuarantined = original =>
        {
            if (string.Equals(original, keepPath, StringComparison.OrdinalIgnoreCase))
                Directory.CreateDirectory(original);
        };
        try
        {
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                WriteEntry(z, "todos.json", """[{"Id":"00000000-0000-0000-0000-000000000001","Text":"备份待办"}]""");
                WriteEntry(z, "newdir/last.txt", "移到这个文件时注入失败");
            }

            var ex = Assert.Throws<ImportRollbackIncompleteException>(() => DataBackup.Restore(zipPath));

            // 隔离目录保留，没放回的原文件仍在里面
            Assert.StartsWith("jb-restore-", Path.GetFileName(ex.QuarantineRoot));
            Assert.True(Directory.Exists(ex.QuarantineRoot));
            var stranded = Assert.Single(ex.Stranded);
            Assert.Equal(keepPath, stranded.Original);
            Assert.Equal("原文件", File.ReadAllText(stranded.Quarantined));
            Assert.True(File.Exists(Path.Combine(ex.QuarantineRoot, "keep.txt")));

            // 异常消息带隔离目录路径与失败清单，原始异常保留为 InnerException
            Assert.Contains(ex.QuarantineRoot, ex.Message);
            Assert.Contains("keep.txt", ex.Message);
            Assert.IsType<IOException>(ex.InnerException);

            // 其余文件照常放回，新建的空目录清掉，暂存目录删掉
            Assert.Equal("本地待办", TodoStorage.Load()[0].Text);
            Assert.DoesNotContain(EmptyDirectories(sb.DataDir),
                d => !string.Equals(d, keepPath, StringComparison.OrdinalIgnoreCase)); // keep.txt 的原路径被钩子占成了目录，不算
            Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "jb-staging-*"));

            // 留痕日志写在放回结束之后：被放回来的旧 crash.log 里能看到滞留记录（含隔离目录路径与清单）
            var log = File.ReadAllText(AppLog.LogPath);
            Assert.Contains(ex.QuarantineRoot, log);
            Assert.Contains("keep.txt", log);
            Assert.Contains("still in quarantine directory", log);
        }
        finally
        {
            DataBackup.OnMovingStagedFile = null;
            DataBackup.OnRestoringQuarantined = null;
            DeleteFileIfExists(zipPath);
            foreach (var d in Directory.GetDirectories(Path.GetTempPath(), "jb-restore-*"))
                Directory.Delete(d, true);
        }
    }

    // ---------- R4：包里有的受保护附件也要先隔离 ----------

    [Fact]
    public void Restore_CommitFailure_BringsBackProtectedAttachmentThatExistsInArchive()
    {
        using var sb = new SandboxScope();
        var pic = sb.PathInData("attachments/a/x.png");
        Directory.CreateDirectory(Path.GetDirectoryName(pic)!);
        File.WriteAllText(pic, "本地附件");

        var zipPath = TempZip("jb-protected-in-package");
        DataBackup.OnMovingStagedFile = target =>
        {
            if (target.EndsWith("z.txt", StringComparison.OrdinalIgnoreCase))
                throw new IOException("injected");
        };
        try
        {
            // 包里没有 todos.json 却带了同路径的附件：本地附件受保护，但它会被包里的版本覆盖，
            // 必须先移入隔离，回滚时才能放回（修复前原地覆盖后被当作新写入删掉，文件消失）
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                WriteEntry(z, "tools.json", """{ "Categories": [] }""");
                WriteEntry(z, "attachments/a/x.png", "备份里的图");
                WriteEntry(z, "attachments/a/z.txt", "同目录里排在 x.png 之后");
            }

            Assert.Throws<IOException>(() => DataBackup.Restore(zipPath));

            Assert.Equal("本地附件", File.ReadAllText(pic));
            Assert.Empty(EmptyDirectories(sb.DataDir));
            Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "jb-staging-*"));
            Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "jb-restore-*"));
        }
        finally
        {
            DataBackup.OnMovingStagedFile = null;
            DeleteFileIfExists(zipPath);
        }
    }

    [Fact]
    public void Restore_Success_ProtectedAttachmentInArchive_TakesPackageVersion()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "本地待办" }]);
        var pic = sb.PathInData("attachments/a/x.png");
        Directory.CreateDirectory(Path.GetDirectoryName(pic)!);
        File.WriteAllText(pic, "本地附件");

        var zipPath = TempZip("jb-protected-success");
        try
        {
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                WriteEntry(z, "tools.json", """{ "Categories": [] }""");
                WriteEntry(z, "attachments/a/x.png", "备份里的图");
            }

            DataBackup.Restore(zipPath);

            // 成功时以包里的版本为准；包里没有 todos.json，本地待办仍受保护
            Assert.Equal("备份里的图", File.ReadAllText(pic));
            Assert.Equal("本地待办", TodoStorage.Load()[0].Text);
            Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "jb-restore-*"));
        }
        finally
        {
            DeleteFileIfExists(zipPath);
        }
    }

    // ---------- R3：导入被强杀后的标记文件与启动期检测 ----------

    [Fact]
    public void Restore_MarkerExistsDuringQuarantine_AndRemovedAfterSuccess()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "本地待办" }]);
        File.WriteAllText(sb.PathInData("extra.txt"), "多余文件");
        var markerPath = DataBackup.GetImportInProgressMarkerPath(sb.DataDir);
        Assert.Equal(sb.DataDir + ".import-inprogress", markerPath); // 在数据目录之外、可由数据目录推出

        string? markerDuringQuarantine = null;
        DataBackup.OnRemovingExtra = _ =>
        {
            markerDuringQuarantine ??= File.Exists(markerPath) ? File.ReadAllText(markerPath) : null;
        };
        var zipPath = TempZip("jb-marker-success");
        try
        {
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                WriteEntry(z, "todos.json", """[{"Id":"00000000-0000-0000-0000-000000000001","Text":"备份待办"}]""");

            DataBackup.Restore(zipPath);

            // 隔离阶段标记已经写好（强杀后靠它找回线索），导入一致结束后删除
            Assert.NotNull(markerDuringQuarantine);
            Assert.Contains("dataDir=" + sb.DataDir, markerDuringQuarantine);
            Assert.Contains("stagingRoot=", markerDuringQuarantine);
            Assert.Contains("jb-staging-", markerDuringQuarantine);
            Assert.Contains("quarantineRoot=", markerDuringQuarantine);
            Assert.Contains("jb-restore-", markerDuringQuarantine);
            Assert.Contains("startedUtc=", markerDuringQuarantine);
            Assert.False(File.Exists(markerPath));
            Assert.Null(DataBackup.FindInterruptedImport());
        }
        finally
        {
            DataBackup.OnRemovingExtra = null;
            DeleteFileIfExists(zipPath);
        }
    }

    [Fact]
    public void Restore_MarkerRemovedAfterFullRollback()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "本地待办" }]);
        File.WriteAllText(sb.PathInData("extra.txt"), "多余文件");
        var markerPath = DataBackup.GetImportInProgressMarkerPath(sb.DataDir);

        var zipPath = TempZip("jb-marker-rollback");
        try
        {
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                WriteEntry(z, "todos.json", """[{"Id":"00000000-0000-0000-0000-000000000001","Text":"备份待办"}]""");

            DataBackup.OnRemovingExtra = _ => throw new IOException("injected");
            try
            {
                Assert.Throws<IOException>(() => DataBackup.Restore(zipPath));
            }
            finally
            {
                DataBackup.OnRemovingExtra = null;
            }

            Assert.False(File.Exists(markerPath)); // 全部放回：一致状态，标记删除
            Assert.Null(DataBackup.FindInterruptedImport());
        }
        finally
        {
            DeleteFileIfExists(zipPath);
        }
    }

    [Fact]
    public void InterruptedImport_DetectedFromMarker_PromptListsPaths_AndResolveKeepsQuarantineAndPreimport()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "本地待办" }]);
        var keepPath = sb.PathInData("keep.txt");
        File.WriteAllText(keepPath, "原文件");
        var preimportDir = Path.Combine(Path.GetTempPath(), "jb-preimport-" + Guid.NewGuid().ToString("N"));
        var markerPath = DataBackup.GetImportInProgressMarkerPath(sb.DataDir);

        // 先留一份导入前安全副本（真实流程里 MainWindow 在 Restore 之前这么做），再制造回滚不完整
        DataBackup.OnMovingStagedFile = target =>
        {
            if (target.EndsWith("last.txt", StringComparison.OrdinalIgnoreCase))
                throw new IOException("injected commit failure");
        };
        DataBackup.OnRestoringQuarantined = original =>
        {
            if (string.Equals(original, keepPath, StringComparison.OrdinalIgnoreCase))
                Directory.CreateDirectory(original);
        };
        var zipPath = TempZip("jb-marker-stranded");
        try
        {
            var preimportCopy = DataBackup.ExportToTemp(preimportDir);
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                WriteEntry(z, "todos.json", """[{"Id":"00000000-0000-0000-0000-000000000001","Text":"备份待办"}]""");
                WriteEntry(z, "newdir/last.txt", "移到这个文件时注入失败");
            }
            var ex = Assert.Throws<ImportRollbackIncompleteException>(() => DataBackup.Restore(zipPath));

            // 回滚有滞留：标记保留，并指向仍持有原文件的隔离目录
            Assert.True(File.Exists(markerPath));
            var marker = File.ReadAllText(markerPath);
            Assert.Contains("quarantineRoot=" + ex.QuarantineRoot, marker);
            Assert.Contains("preimportZip=" + preimportCopy, marker);

            // 启动期检测：返回记录，提示文案列出各路径
            var info = DataBackup.FindInterruptedImport();
            Assert.NotNull(info);
            Assert.Equal(ex.QuarantineRoot, info!.QuarantineRoot);
            Assert.Equal(preimportCopy, info.PreimportZip);
            Assert.Equal(sb.DataDir, info.DataDir);
            var prompt = DataBackup.BuildInterruptedImportPrompt(info);
            foreach (var p in new[] { sb.DataDir, info.StagingRoot!, ex.QuarantineRoot, preimportCopy })
                Assert.Contains(p, prompt);
            Assert.Contains(Loc.Get("BackupImport"), prompt); // 提示可以用「导入恢复」重新导入安全副本
            var log = File.ReadAllText(AppLog.LogPath);
            Assert.Contains(ex.QuarantineRoot, log); // Error 级别把路径写进日志

            // 用户确认：删标记与暂存目录，保留隔离目录与安全副本
            Directory.CreateDirectory(info.StagingRoot!);
            File.WriteAllText(Path.Combine(info.StagingRoot!, "todos.json"), "只是那个 zip 的一次解压");
            DataBackup.ResolveInterruptedImport(info);

            Assert.False(File.Exists(markerPath));
            Assert.False(Directory.Exists(info.StagingRoot));
            Assert.True(Directory.Exists(ex.QuarantineRoot));
            Assert.Equal("原文件", File.ReadAllText(Path.Combine(ex.QuarantineRoot, "keep.txt")));
            Assert.True(File.Exists(preimportCopy));
        }
        finally
        {
            DataBackup.OnMovingStagedFile = null;
            DataBackup.OnRestoringQuarantined = null;
            DeleteFileIfExists(zipPath);
            foreach (var d in Directory.GetDirectories(Path.GetTempPath(), "jb-restore-*"))
                Directory.Delete(d, true);
            if (Directory.Exists(preimportDir)) Directory.Delete(preimportDir, true);
        }
    }

    // ---------- 测试辅助 ----------

    static string TempZip(string prefix) =>
        Path.Combine(Path.GetTempPath(), prefix + "-" + Guid.NewGuid().ToString("N") + ".zip");

    static void DeleteFileIfExists(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>递归快照数据目录：相对路径 -> 文本内容（不含运行期日志 crash.log*），用于前后一致性比较</summary>
    static SortedDictionary<string, string> Snapshot(string root)
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(root)) return result;
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(f).StartsWith("crash.log", StringComparison.OrdinalIgnoreCase))
                continue;
            var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
            result[rel] = File.ReadAllText(f);
        }
        return result;
    }

    static string[] EmptyDirectories(string root) =>
        Directory.GetDirectories(root, "*", SearchOption.AllDirectories)
            .Where(d => !Directory.EnumerateFileSystemEntries(d).Any())
            .ToArray();

    static void WriteEntry(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name);
        using var sw = new StreamWriter(entry.Open());
        sw.Write(content);
    }

    /// <summary>用 mklink /J 创建目录 junction（不需要管理员权限）</summary>
    static void CreateJunction(string linkPath, string targetPath)
    {
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linkPath}\" \"{targetPath}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        p.WaitForExit(15000);
        Assert.Equal(0, p.ExitCode);
        var attrs = new DirectoryInfo(linkPath).Attributes;
        Assert.True((attrs & FileAttributes.ReparsePoint) != 0, "junction was not created");
    }

    /// <summary>把中央目录中第 entryIndex 个条目的无压缩大小补丁成 newSize（模拟声明长度与实际解出不符）</summary>
    static void PatchCentralDirectoryUncompressedSize(string zipPath, int entryIndex, long newSize)
    {
        var bytes = File.ReadAllBytes(zipPath);
        var seen = 0;
        for (var i = 0; i <= bytes.Length - 28; i++)
        {
            if (bytes[i] == 0x50 && bytes[i + 1] == 0x4B && bytes[i + 2] == 0x01 && bytes[i + 3] == 0x02)
            {
                if (seen == entryIndex)
                {
                    // 中央目录文件头（PK\x01\x02）的无压缩大小位于签名后第 24 字节（小端 4 字节）
                    var offset = i + 24;
                    var value = unchecked((uint)newSize);
                    bytes[offset] = (byte)value;
                    bytes[offset + 1] = (byte)(value >> 8);
                    bytes[offset + 2] = (byte)(value >> 16);
                    bytes[offset + 3] = (byte)(value >> 24);
                    File.WriteAllBytes(zipPath, bytes);
                    return;
                }
                seen++;
            }
        }
        throw new InvalidOperationException("central directory entry not found");
    }
}

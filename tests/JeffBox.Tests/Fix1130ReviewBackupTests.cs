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

    // ---------- R1：链接判定收紧为 junction / 符号链接（云同步占位符照常处理） ----------

    /// <summary>把一组普通目录/文件标记成「带 ReparsePoint 位但不是链接」（false）或「是链接」（true）：测试里造不出真实的云占位符</summary>
    static void MarkLinks(params (string Path, bool IsLink)[] marks)
    {
        var map = marks.ToDictionary(m => Path.GetFullPath(m.Path), m => m.IsLink, StringComparer.OrdinalIgnoreCase);
        FsWalk.IsLinkOverride = path => map.TryGetValue(Path.GetFullPath(path), out var forced) ? forced : null;
    }

    [Fact]
    public async Task FolderIndex_IndexesDocsUnderNonLinkReparseDir_SkipsDirMarkedAsLink()
    {
        using var sb = new SandboxScope();
        var root = sb.PathInData("notes");
        var cloud = Path.Combine(root, "cloud");
        Directory.CreateDirectory(cloud);
        File.WriteAllText(Path.Combine(root, "a.md"), "root doc visible", MdFileIo.Utf8NoBom);
        File.WriteAllText(Path.Combine(cloud, "b.md"), "cloud doc visible", MdFileIo.Utf8NoBom);
        try
        {
            // 云同步占位目录：带 ReparsePoint 位但不是链接，其下的文档必须照常索引
            MarkLinks((cloud, false));
            var index = new MdFolderIndex();
            Assert.Equal(2, await index.BuildOrRefreshAsync(root));
            Assert.Single(index.Search("cloud doc"));

            // 标记成链接的普通目录：不跟随
            MarkLinks((cloud, true));
            index = new MdFolderIndex();
            Assert.Equal(1, await index.BuildOrRefreshAsync(root));
            Assert.Empty(index.Search("cloud doc"));
        }
        finally
        {
            FsWalk.IsLinkOverride = null;
        }
    }

    [Fact]
    public void BatchExport_EnumeratesDocsUnderNonLinkReparseDir_SkipsDirMarkedAsLink()
    {
        using var sb = new SandboxScope();
        var root = sb.PathInData("jroot");
        var cloud = Path.Combine(root, "cloud");
        Directory.CreateDirectory(cloud);
        File.WriteAllText(Path.Combine(root, "a.md"), "# A", MdFileIo.Utf8NoBom);
        File.WriteAllText(Path.Combine(cloud, "b.md"), "# B", MdFileIo.Utf8NoBom);
        var method = typeof(MdExport).GetMethod("EnumerateMarkdownFiles",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(method);
        try
        {
            MarkLinks((cloud, false));
            var files = ((IEnumerable<string>)method!.Invoke(null, new object?[] { root, sb.PathInData("out") })!).ToList();
            Assert.Equal(2, files.Count);
            Assert.Contains(files, f => f.EndsWith("b.md", StringComparison.OrdinalIgnoreCase));

            MarkLinks((cloud, true));
            files = ((IEnumerable<string>)method!.Invoke(null, new object?[] { root, sb.PathInData("out") })!).ToList();
            Assert.EndsWith("a.md", Assert.Single(files), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            FsWalk.IsLinkOverride = null;
        }
    }

    [Fact]
    public void Export_PacksNonLinkReparseItems_SkipsItemsMarkedAsLink()
    {
        using var sb = new SandboxScope();
        var cloud = sb.PathInData("cloud");
        Directory.CreateDirectory(cloud);
        File.WriteAllText(sb.PathInData("plain.txt"), "plain");
        File.WriteAllText(Path.Combine(cloud, "a.txt"), "cloud file");
        var pic = Path.Combine(cloud, "pic.png");
        File.WriteAllText(pic, "cloud pic");
        var zipPath = TempZip("jb-cloud-export");
        try
        {
            // 云占位符目录与文件：照常打包
            MarkLinks((cloud, false), (pic, false));
            DataBackup.Export(zipPath);
            using (var zr = ZipFile.OpenRead(zipPath))
            {
                var entries = zr.Entries.Select(e => e.FullName.Replace('\\', '/')).ToList();
                Assert.Contains("plain.txt", entries);
                Assert.Contains("cloud/a.txt", entries);
                Assert.Contains("cloud/pic.png", entries);
            }

            // 目录是链接：整棵不打包
            MarkLinks((cloud, true));
            DataBackup.Export(zipPath);
            using (var zr = ZipFile.OpenRead(zipPath))
            {
                Assert.Contains(zr.Entries, e => e.FullName == "plain.txt");
                Assert.DoesNotContain(zr.Entries, e => e.FullName.StartsWith("cloud/", StringComparison.Ordinal));
            }

            // 目录不是链接但文件是：只跳过那个文件
            MarkLinks((cloud, false), (pic, true));
            DataBackup.Export(zipPath);
            using (var zr = ZipFile.OpenRead(zipPath))
            {
                Assert.Contains(zr.Entries, e => e.FullName == "cloud/a.txt");
                Assert.DoesNotContain(zr.Entries, e => e.FullName == "cloud/pic.png");
            }
        }
        finally
        {
            FsWalk.IsLinkOverride = null;
            DeleteFileIfExists(zipPath);
        }
    }

    [Fact]
    public void Restore_QuarantinesNonLinkReparseItems_AndRestoresThemOnRollback_NeverTouchesMarkedLink()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "本地待办" }]);
        var cloud = sb.PathInData("cloud");
        var linked = sb.PathInData("linked");
        Directory.CreateDirectory(cloud);
        Directory.CreateDirectory(linked);
        var cloudExtra = Path.Combine(cloud, "extra.txt");
        var linkedExtra = Path.Combine(linked, "extra.txt");
        File.WriteAllText(cloudExtra, "云里的多余文件");
        File.WriteAllText(linkedExtra, "链接里的文件，不能动");
        var before = Snapshot(sb.DataDir);

        var zipPath = TempZip("jb-cloud-restore");
        MarkLinks((cloud, false), (linked, true));
        try
        {
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                WriteEntry(z, "todos.json", """[{"Id":"00000000-0000-0000-0000-000000000001","Text":"备份待办"}]""");

            // 提交阶段第一个文件就失败：此前所有多余文件都已进入隔离目录，回滚时逐项放回
            DataBackup.OnMovingStagedFile = _ => throw new IOException("injected commit failure");
            DataBackup.OnRestoringQuarantined = original =>
            {
                if (string.Equals(original, cloudExtra, StringComparison.OrdinalIgnoreCase))
                {
                    // 放回时原位置已空、文件确实躺在隔离目录里：它被当作普通文件隔离了
                    var quarantine = Assert.Single(Directory.GetDirectories(Path.GetTempPath(), "jb-restore-*"));
                    Assert.False(File.Exists(original));
                    Assert.True(File.Exists(Path.Combine(quarantine, "cloud", "extra.txt")));
                }
                if (string.Equals(original, linkedExtra, StringComparison.OrdinalIgnoreCase))
                    Assert.Fail("链接里的文件绝不该被隔离");
            };
            try
            {
                Assert.Throws<IOException>(() => DataBackup.Restore(zipPath));
            }
            finally
            {
                DataBackup.OnMovingStagedFile = null;
                DataBackup.OnRestoringQuarantined = null;
            }

            Assert.Equal(before, Snapshot(sb.DataDir));
            Assert.Equal("本地待办", TodoStorage.Load()[0].Text);
            Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "jb-staging-*"));
            Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "jb-restore-*"));
        }
        finally
        {
            FsWalk.IsLinkOverride = null;
            DeleteFileIfExists(zipPath);
        }
    }

    [Fact]
    public void OrphanScan_ReadsRefsUnderNonLinkReparseDir_IgnoresRefsUnderMarkedLink()
    {
        using var sb = new SandboxScope();
        var docDir = sb.PathInData("notes");
        var cloud = Path.Combine(docDir, "cloud");
        var assets = Path.Combine(docDir, "assets");
        Directory.CreateDirectory(cloud);
        Directory.CreateDirectory(assets);
        File.WriteAllText(Path.Combine(docDir, "a.md"), "# top\n\n无引用\n", MdFileIo.Utf8NoBom);
        File.WriteAllText(Path.Combine(cloud, "old.md"), "![i](../assets/keep.png)\n", MdFileIo.Utf8NoBom);
        var keep = Path.Combine(assets, "keep.png");
        File.WriteAllBytes(keep, [1, 2, 3, 4]);
        try
        {
            // 云占位符目录里的子目录文档引用照常读到：图片不是孤儿
            MarkLinks((cloud, false));
            var scan = MdAssetCleaner.FindOrphanImages(docDir);
            Assert.False(scan.HadReadErrors);
            Assert.Empty(scan.OrphanFiles);

            // 链接目录不跟随：里面的引用不算数
            MarkLinks((cloud, true));
            scan = MdAssetCleaner.FindOrphanImages(docDir);
            Assert.False(scan.HadReadErrors);
            Assert.Equal(keep, Assert.Single(scan.OrphanFiles));
        }
        finally
        {
            FsWalk.IsLinkOverride = null;
        }
    }

    [Fact]
    public void OrphanScan_SkipsNodeModulesAndDotDirs_LikeFolderIndex()
    {
        using var sb = new SandboxScope();
        var docDir = sb.PathInData("notes");
        var nodeModules = Path.Combine(docDir, "node_modules");
        var gitDir = Path.Combine(docDir, ".git");
        var assets = Path.Combine(docDir, "assets");
        Directory.CreateDirectory(nodeModules);
        Directory.CreateDirectory(gitDir);
        Directory.CreateDirectory(assets);
        File.WriteAllText(Path.Combine(docDir, "a.md"), "# top\n\n无引用\n", MdFileIo.Utf8NoBom);
        File.WriteAllText(Path.Combine(nodeModules, "README.md"), "![n](../assets/keep.png)\n", MdFileIo.Utf8NoBom);
        File.WriteAllText(Path.Combine(gitDir, "notes.txt"), "![g](../assets/keep.png)\n", MdFileIo.Utf8NoBom);
        var keep = Path.Combine(assets, "keep.png");
        File.WriteAllBytes(keep, [1, 2, 3, 4]);

        // 与搜索索引同一套目录排除规则：代码工程与 .git 里的引用不算数
        var scan = MdAssetCleaner.FindOrphanImages(docDir);
        Assert.False(scan.HadReadErrors);
        Assert.Equal(keep, Assert.Single(scan.OrphanFiles));
    }

    [Fact]
    public void CleanupStaleTempFiles_CleansUnderNonLinkReparseDir_SkipsDirMarkedAsLink()
    {
        using var sb = new SandboxScope();
        var root = sb.PathInData("data");
        var cloud = Path.Combine(root, "cloud");
        var linked = Path.Combine(root, "linked");
        Directory.CreateDirectory(cloud);
        Directory.CreateDirectory(linked);
        var cloudTmp = Path.Combine(cloud, ".abc.tmp");
        var linkedTmp = Path.Combine(linked, ".def.tmp");
        File.WriteAllText(cloudTmp, "stale");
        File.WriteAllText(linkedTmp, "stale");
        var old = DateTime.UtcNow.AddHours(-1);
        File.SetLastWriteTimeUtc(cloudTmp, old);
        File.SetLastWriteTimeUtc(linkedTmp, old);
        try
        {
            MarkLinks((cloud, false), (linked, true));
            var removed = AtomicFile.CleanupStaleTempFiles(root, TimeSpan.Zero);
            Assert.Equal(1, removed);
            Assert.False(File.Exists(cloudTmp));
            Assert.True(File.Exists(linkedTmp));
        }
        finally
        {
            FsWalk.IsLinkOverride = null;
        }
    }

    // ---------- R6：解压上限按实际解出的字节数执行 ----------

    [Fact]
    public void Restore_AbortsWhenEntryActuallyDecompressesBeyondLimit_LeavesDataDirUntouched()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "本地待办" }]);
        File.WriteAllText(sb.PathInData("extra.txt"), "导入前就在这里");
        var before = Snapshot(sb.DataDir);

        var zipPath = TempZip("jb-realbomb-entry");
        DataBackup.MaxEntryBytesOverride = 1024;
        try
        {
            // Stored 条目中央目录声明只有 100 字节，实际解出 200 KB（.NET 对不压缩条目不按声明长度截断）：
            // 预校验按声明放行，解压必须按实际字节数中止
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                WriteEntry(z, "todos.json", File.ReadAllText(sb.PathInData("todos.json")));
                WriteStoredEntry(z, "attachments/big.bin", new string('x', 200 * 1024));
            }
            PatchCentralDirectoryUncompressedSize(zipPath, entryIndex: 1, newSize: 100);
            var check = DataBackup.ValidateBackup(zipPath);
            Assert.True(check.IsValid, check.ErrorMessage);

            Assert.Throws<InvalidDataException>(() => DataBackup.Restore(zipPath));

            Assert.Equal(before, Snapshot(sb.DataDir)); // 数据目录未被触碰
            Assert.Equal("本地待办", TodoStorage.Load()[0].Text);
            Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "jb-staging-*")); // 没留下暂存目录
            Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "jb-restore-*"));
        }
        finally
        {
            DataBackup.MaxEntryBytesOverride = null;
            DeleteFileIfExists(zipPath);
        }
    }

    [Fact]
    public void Restore_AbortsWhenTotalActuallyDecompressedBytesExceedLimit_LeavesDataDirUntouched()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "本地待办" }]);
        var before = Snapshot(sb.DataDir);

        var zipPath = TempZip("jb-realbomb-total");
        DataBackup.MaxEntryBytesOverride = 1024;
        DataBackup.MaxTotalBytesOverride = 1024;
        try
        {
            // 两个 Stored 条目各自声明 100 字节、实际各解出 700 字节：各自低于单条目上限，累计超过总量上限
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                WriteEntry(z, "todos.json", File.ReadAllText(sb.PathInData("todos.json")));
                WriteStoredEntry(z, "attachments/part1.bin", new string('x', 700));
                WriteStoredEntry(z, "attachments/part2.bin", new string('y', 700));
            }
            PatchCentralDirectoryUncompressedSize(zipPath, entryIndex: 1, newSize: 100);
            PatchCentralDirectoryUncompressedSize(zipPath, entryIndex: 2, newSize: 100);
            var check = DataBackup.ValidateBackup(zipPath);
            Assert.True(check.IsValid, check.ErrorMessage);

            Assert.Throws<InvalidDataException>(() => DataBackup.Restore(zipPath));

            Assert.Equal(before, Snapshot(sb.DataDir));
            Assert.Equal("本地待办", TodoStorage.Load()[0].Text);
            Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "jb-staging-*"));
        }
        finally
        {
            DataBackup.MaxEntryBytesOverride = null;
            DataBackup.MaxTotalBytesOverride = null;
            DeleteFileIfExists(zipPath);
        }
    }

    // ---------- R7：不可访问的子目录不能被静默略过 ----------

    /// <summary>
    /// 模拟 ACL 损坏的子目录：让对它的目录枚举抛 UnauthorizedAccessException。
    /// 不用真实拒绝访问 ACE：测试进程通常是提升权限的管理员（.NET 以备份语义打开目录，ACE 拦不住），CI 上同样不可靠。
    /// </summary>
    static void DenyEnumerationOf(string lockedDir)
    {
        FsWalk.EnumerateDirectoriesOverride = dir =>
            string.Equals(dir, lockedDir, StringComparison.OrdinalIgnoreCase)
                ? ThrowUnauthorized()
                : Directory.GetDirectories(dir);

        static IEnumerable<string> ThrowUnauthorized()
        {
            yield return Path.Combine(Path.GetTempPath(), "never-listed.txt");
            throw new UnauthorizedAccessException("Access to the path is denied (injected).");
        }
    }

    [Fact]
    public void Export_InaccessibleSubdir_ThrowsInsteadOfSilentlySkipping()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("a.txt"), "visible");
        var locked = sb.PathInData("locked");
        Directory.CreateDirectory(locked);
        File.WriteAllText(Path.Combine(locked, "secret.txt"), "must not be silently dropped");
        var zipPath = TempZip("jb-acl-export");
        DenyEnumerationOf(locked);
        try
        {
            // 导出必须失败可见（SearchOption 重载的旧行为），而不是给用户一份缺了子目录、毫无提示的备份
            Assert.Throws<UnauthorizedAccessException>(() => DataBackup.Export(zipPath));
            Assert.False(File.Exists(zipPath)); // 临时 zip 已清理
        }
        finally
        {
            FsWalk.EnumerateDirectoriesOverride = null;
            DeleteFileIfExists(zipPath);
        }
    }

    [Fact]
    public void Restore_InaccessibleSubdir_ThrowsBeforeTouchingDataDir()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "本地待办" }]);
        var locked = sb.PathInData("locked");
        Directory.CreateDirectory(locked);
        File.WriteAllText(Path.Combine(locked, "secret.txt"), "must not be silently dropped");
        var before = Snapshot(sb.DataDir);
        var zipPath = TempZip("jb-acl-restore");
        DenyEnumerationOf(locked);
        try
        {
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                WriteEntry(z, "todos.json", """[{"Id":"00000000-0000-0000-0000-000000000001","Text":"备份待办"}]""");

            // 隔离阶段枚举到不可访问的子目录：抛异常而不是静默略过，且发生在任何文件被移动之前
            Assert.Throws<UnauthorizedAccessException>(() => DataBackup.Restore(zipPath));

            Assert.Equal(before, Snapshot(sb.DataDir));
            Assert.Equal("本地待办", TodoStorage.Load()[0].Text);
            Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "jb-staging-*"));
            Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "jb-restore-*"));
        }
        finally
        {
            FsWalk.EnumerateDirectoriesOverride = null;
            DeleteFileIfExists(zipPath);
        }
    }

    // ---------- 测试辅助 ----------

    /// <summary>运行 icacls 并返回退出码（0 成功）。用来给沙箱目录加/去拒绝访问 ACE，模拟 ACL 损坏的子目录。</summary>
    static int RunIcacls(string arguments)
    {
        using var p = Process.Start(new ProcessStartInfo("icacls.exe", arguments)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        p.WaitForExit(15000);
        return p.ExitCode;
    }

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

    /// <summary>写一个不压缩（Stored）的条目：.NET 对 Stored 条目不按声明的无压缩长度截断解压输出</summary>
    static void WriteStoredEntry(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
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

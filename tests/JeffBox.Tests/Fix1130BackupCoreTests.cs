using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using TodoApp.Models;
using TodoApp.Services;

namespace JeffBox.Tests;

/// <summary>
/// 发布前缺陷修复回归测试（backup-core 组，2026-11-30）：
/// 覆盖备份导入的完整回滚、junction 不被穿越、条目名口径统一、解压上限、
/// 空目录删除失败放行、隔离目录留痕与启动器防抖取消。
/// </summary>
public class Fix1130BackupCoreTests
{
    // ---------- 修复项 1：解压中途失败时数据目录必须与导入前完全一致 ----------

    [Fact]
    public void Restore_ExtractFailure_LeavesDataDirExactlyAsBefore()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "本地待办" }]);
        File.WriteAllText(sb.PathInData("tools.json"), """{ "Categories": [] }""");
        File.WriteAllText(sb.PathInData("extra.txt"), "导入前就在这里");

        // 构造能通过预校验、但解压中途必然失败的 zip：
        // 先写 todos.json 文件条目，再写一个把 todos.json 当目录用的子条目，
        // 解压器写第二个条目时无法在已有文件下建目录，必然抛 IOException。
        var zipPath = Path.Combine(Path.GetTempPath(), "jb-conflict-import-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                WriteEntry(z, "todos.json", """[{"Id":"00000000-0000-0000-0000-000000000001","Text":"备份待办"}]""");
                WriteEntry(z, "todos.json/conflict.txt", "把文件当目录，解压到此必失败");
                WriteEntry(z, "md-drafts/draft.json", "{}");
            }
            Assert.True(DataBackup.ValidateBackup(zipPath).IsValid);

            var before = Snapshot(sb.DataDir);
            Assert.Throws<IOException>(() => DataBackup.Restore(zipPath));
            var after = Snapshot(sb.DataDir);

            // 关键断言：失败后数据目录内容与导入前完全一致（旧实现会留下被覆盖的 todos.json）
            Assert.Equal(before, after);

            // 暂存目录与隔离目录都不留残留（仅检查当前测试沙箱作用域，绝不触碰宿主机全局 %TEMP%）
            Assert.Empty(sb.GetStagingDirectories());
            Assert.Empty(sb.GetQuarantineDirectories());
        }
        finally
        {
            if (File.Exists(zipPath)) File.Delete(zipPath);
        }
    }

    // ---------- 修复项 2：数据目录里的 junction/symlink 不被穿越 ----------

    [Fact]
    public void Export_And_Restore_SkipReparsePointsInsideDataDir()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "Keep" }]);

        var outsideDir = Path.Combine(Path.GetTempPath(), "jb-junction-target-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outsideDir);
        var outsideFile = Path.Combine(outsideDir, "photo.txt");
        File.WriteAllText(outsideFile, "珍贵数据");
        var link = sb.PathInData("attachments-link");
        CreateJunction(link, outsideDir);

        var zipPath = Path.Combine(Path.GetTempPath(), "jb-junction-import-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            // 导出：junction 指向的外部文件不应被打进备份包
            DataBackup.Export(zipPath);
            using (var zr = ZipFile.OpenRead(zipPath))
                Assert.DoesNotContain(zr.Entries,
                    e => e.FullName.StartsWith("attachments-link/", StringComparison.OrdinalIgnoreCase));

            // 导入：包里没有 junction 内的路径，恢复时也不许移走/删除外部真实文件
            File.Delete(zipPath);
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                WriteEntry(z, "todos.json", File.ReadAllText(sb.PathInData("todos.json")));

            DataBackup.Restore(zipPath);

            Assert.True(File.Exists(outsideFile));
            Assert.Equal("珍贵数据", File.ReadAllText(outsideFile));
            Assert.True(Directory.Exists(link)); // 链接本身保留，不跟随也不删除
            Assert.Equal("Keep", TodoStorage.Load()[0].Text);
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link); // 只删链接本身，绝不误删目标内容
            try { if (Directory.Exists(outsideDir)) Directory.Delete(outsideDir, true); } catch { }
            if (File.Exists(zipPath)) File.Delete(zipPath);
        }
    }

    // ---------- 修复项 3：条目名归一化口径统一 ----------

    [Theory]
    [InlineData("settings.json.", "GARBAGE")] // 尾随点：绕过根层 JSON 校验，落盘仍覆盖 settings.json
    [InlineData(" todos.json", "[{\"Text\":\"x\"}]")] // 前导空白：归一化后与字面不一致
    [InlineData("todos.json ", "{}")] // 尾随空白：Windows 会剥掉，校验却按原名放行
    [InlineData("x/../settings.json", "{\"a\":1}")] // 非越界的中间上级目录段
    [InlineData("a//b.json", "[]")] // 空路径段
    public void ValidateBackup_RejectsEntryNamesInconsistentWithLiteral(string trickyName, string payload)
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "Keep" }]);
        File.WriteAllText(sb.PathInData("settings.json"), "Local");

        var zipPath = Path.Combine(Path.GetTempPath(), "jb-tricky-entry-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                WriteEntry(z, "tools.json", """{ "Categories": [] }""");
                WriteEntry(z, trickyName, payload);
            }

            var check = DataBackup.ValidateBackup(zipPath);
            Assert.False(check.IsValid);
            Assert.Equal(trickyName, check.InvalidEntry);
            Assert.Throws<InvalidDataException>(() => DataBackup.Restore(zipPath));

            // 本地数据未被任何一步改动，也不留暂存目录残留
            Assert.Equal("Local", File.ReadAllText(sb.PathInData("settings.json")));
            Assert.Equal("Keep", TodoStorage.Load()[0].Text);
            Assert.Empty(sb.GetStagingDirectories());
        }
        finally
        {
            if (File.Exists(zipPath)) File.Delete(zipPath);
        }
    }

    [Fact]
    public void ValidateBackup_AcceptsCleanEntryNames_AndRestoreMirrorsNormalizedPaths()
    {
        using var sb = new SandboxScope();

        var zipPath = Path.Combine(Path.GetTempPath(), "jb-clean-entry-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                WriteEntry(z, "todos.json", "[]");
                WriteEntry(z, "tools.json", """{ "Categories": [] }""");
                WriteEntry(z, "attachments/sub/pic.png", "png");
                WriteEntry(z, "md-drafts\\draft.json", "{}"); // 反斜杠分隔与正斜杠同义
                _ = z.CreateEntry("empty-dir/"); // 目录条目仍合法
            }

            Assert.True(DataBackup.ValidateBackup(zipPath).IsValid);
            DataBackup.Restore(zipPath);

            Assert.True(File.Exists(sb.PathInData("todos.json")));
            Assert.True(File.Exists(sb.PathInData("tools.json")));
            Assert.True(File.Exists(sb.PathInData("attachments/sub/pic.png")));
            Assert.True(File.Exists(sb.PathInData("md-drafts/draft.json")));
            Assert.True(Directory.Exists(sb.PathInData("empty-dir")));
        }
        finally
        {
            if (File.Exists(zipPath)) File.Delete(zipPath);
        }
    }

    // ---------- 修复项 4：解压总量/单条目大小上限 ----------

    [Fact]
    public void ValidateBackup_RejectsOversizedEntry_BeforeTouchingDataDir()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "Original" }]);

        var zipPath = Path.Combine(Path.GetTempPath(), "jb-bigentry-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            // 实际数据很小，仅把中央目录的无压缩大小补丁成 600MB，超过单条目 512MB 上限
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                WriteEntry(z, "todos.json", File.ReadAllText(sb.PathInData("todos.json")));
                WriteEntry(z, "attachments/big.bin", new string('x', 100));
            }
            PatchCentralDirectoryUncompressedSize(zipPath, entryIndex: 1, newSize: 600L * 1024 * 1024);

            var check = DataBackup.ValidateBackup(zipPath);
            Assert.False(check.IsValid);
            Assert.Equal("attachments/big.bin", check.InvalidEntry);

            // Restore 在预校验阶段就拒绝：连多余文件的隔离钩子都不该触发，本地数据原样
            var hookFired = false;
            DataBackup.OnRemovingExtra = _ => hookFired = true;
            try
            {
                Assert.Throws<InvalidDataException>(() => DataBackup.Restore(zipPath));
            }
            finally
            {
                DataBackup.OnRemovingExtra = null;
            }
            Assert.False(hookFired);
            Assert.Equal("Original", TodoStorage.Load()[0].Text);
        }
        finally
        {
            if (File.Exists(zipPath)) File.Delete(zipPath);
        }
    }

    [Fact]
    public void ValidateBackup_RejectsTotalSizeOverLimit()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "Original" }]);

        var zipPath = Path.Combine(Path.GetTempPath(), "jb-zipbomb-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            // 5 个各 450MB 的条目（各自低于单条目上限），总量 2250MB 超过 2GB 总上限
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                WriteEntry(z, "todos.json", File.ReadAllText(sb.PathInData("todos.json")));
                for (var i = 1; i <= 5; i++)
                    WriteEntry(z, $"attachments/part{i}.bin", new string('x', 100));
            }
            for (var i = 1; i <= 5; i++)
                PatchCentralDirectoryUncompressedSize(zipPath, entryIndex: i, newSize: 450L * 1024 * 1024);

            var check = DataBackup.ValidateBackup(zipPath);
            Assert.False(check.IsValid);
            Assert.Null(check.InvalidEntry); // 总量超限不指向单个条目，走通用错误文案
            Assert.Throws<InvalidDataException>(() => DataBackup.Restore(zipPath));
            Assert.Equal("Original", TodoStorage.Load()[0].Text);
        }
        finally
        {
            if (File.Exists(zipPath)) File.Delete(zipPath);
        }
    }

    // ---------- 修复项 5：空目录删除失败不再触发全量回滚 ----------

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    static extern SafeFileHandle OpenDirectoryHandle(string path, uint access, FileShare share, nint security,
        FileMode mode, uint flags, nint template);

    [Fact]
    public void Restore_EmptyDirDeleteFailure_ImportsSuccessfully()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "Keep" }]);

        var zipPath = Path.Combine(Path.GetTempPath(), "jb-lockeddir-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                WriteEntry(z, "todos.json", File.ReadAllText(sb.PathInData("todos.json")));

            // Acquire the lock before restoring. A freshly launched child may not yet own its working directory.
            var lockedDir = sb.PathInData("locked-empty");
            Directory.CreateDirectory(lockedDir);
            const uint genericRead = 0x80000000, backupSemantics = 0x02000000;
            using var handle = OpenDirectoryHandle(lockedDir, genericRead, FileShare.ReadWrite, 0,
                FileMode.Open, backupSemantics, 0);
            Assert.False(handle.IsInvalid, $"Failed to lock test directory: {Marshal.GetLastWin32Error()}");
            Assert.ThrowsAny<IOException>(() => Directory.Delete(lockedDir));
            File.WriteAllText(Path.Combine(lockedDir, "extra.txt"), "remove me");

            DataBackup.Restore(zipPath);

            Assert.Equal("Keep", TodoStorage.Load()[0].Text);
            Assert.True(Directory.Exists(lockedDir));
            Assert.False(File.Exists(Path.Combine(lockedDir, "extra.txt")));
        }
        finally
        {
            if (File.Exists(zipPath)) File.Delete(zipPath);
        }
    }

    // ---------- 修复项 6：隔离目录路径写入日志留痕 ----------

    [Fact]
    public void Restore_LogsQuarantineDirectoryPath_OnFailedImport()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "Keep" }]);

        var zipPath = Path.Combine(Path.GetTempPath(), "jb-logtrace-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                WriteEntry(z, "todos.json", File.ReadAllText(sb.PathInData("todos.json")));

            // 导入开始时隔离目录路径必须先留痕：强杀进程/回滚失败时可从日志找回被移走的原文件。
            // 注：导入成功时 crash.log 本身作为“包里没有的多余文件”会被清理（数据目录内容 == zip 内容），
            // 因此留痕的取证价值在失败/强杀路径上，这里用失败注入断言日志内容。
            File.WriteAllText(sb.PathInData("extra.txt"), "多余文件");
            DataBackup.OnRemovingExtra = _ => throw new IOException("injected");
            try
            {
                Assert.Throws<IOException>(() => DataBackup.Restore(zipPath));
            }
            finally
            {
                DataBackup.OnRemovingExtra = null;
            }

            var log = File.ReadAllText(AppLog.LogPath);
            Assert.Contains("jb-restore-", log);
        }
        finally
        {
            if (File.Exists(zipPath)) File.Delete(zipPath);
        }
    }

    // ---------- 修复项 7：Restore 内部同时取消启动器存储的待决防抖 ----------

    [Fact]
    public void Restore_CancelsLauncherDebouncedSave_Too()
    {
        using var sb = new SandboxScope();
        LauncherStorage.ResetForTests();
        try
        {
            TodoStorage.Save([new TodoItem { Text = "Keep" }]);
            var zipPath = Path.Combine(Path.GetTempPath(), "jb-launcher-debounce-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                {
                    WriteEntry(z, "todos.json", File.ReadAllText(sb.PathInData("todos.json")));
                    WriteEntry(z, "tools.json", """{"Categories":[{"Id":"c1","Name":"BackupCat","Items":[]}]}""");
                }

                // 磁盘上是本地 tools.json，防抖队列里挂着更旧的快照：
                // Restore 若不取消启动器防抖，300ms 定时器随后会把 StaleCat 反手写回，覆盖恢复结果
                File.WriteAllText(sb.PathInData("tools.json"), """{"Categories":[{"Id":"c1","Name":"LocalCat","Items":[]}]}""");
                var stale = new LauncherData { Categories = [new LaunchCategory { Id = "c1", Name = "StaleCat" }] };
                LauncherStorage.ScheduleSave(stale);

                DataBackup.Restore(zipPath);

                Thread.Sleep(700); // 越过 300ms 防抖窗口，确认待决写盘确实被取消
                var tools = File.ReadAllText(sb.PathInData("tools.json"));
                Assert.Contains("BackupCat", tools);
                Assert.DoesNotContain("StaleCat", tools);
            }
            finally
            {
                if (File.Exists(zipPath)) File.Delete(zipPath);
            }
        }
        finally
        {
            LauncherStorage.ResetForTests();
        }
    }

    // ---------- 测试辅助 ----------

    /// <summary>递归快照数据目录：相对路径 -> 文本内容，用于前后一致性比较</summary>
    static SortedDictionary<string, string> Snapshot(string root)
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(root)) return result;
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
            result[rel] = File.ReadAllText(f);
        }
        return result;
    }

    /// <summary>用 mklink /J 创建目录 junction（不需要管理员权限）</summary>
    static void CreateJunction(string linkPath, string targetPath)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linkPath}\" \"{targetPath}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var p = System.Diagnostics.Process.Start(psi)!;
        p.WaitForExit(15000);
        Assert.Equal(0, p.ExitCode);
        var attrs = new DirectoryInfo(linkPath).Attributes;
        Assert.True((attrs & FileAttributes.ReparsePoint) != 0, "junction was not created");
    }

    /// <summary>把中央目录中第 entryIndex 个条目的无压缩大小补丁成 newSize，模拟超大条目（不用真的写几 GB 数据）</summary>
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

    static void WriteEntry(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name);
        using var sw = new StreamWriter(entry.Open());
        sw.Write(content);
    }
}

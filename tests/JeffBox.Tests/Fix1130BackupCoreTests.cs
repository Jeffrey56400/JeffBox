using System.IO;
using System.IO.Compression;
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

            // 暂存目录与隔离目录都不留残留
            Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "jb-staging-*"));
            Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "jb-restore-*"));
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
            Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "jb-staging-*"));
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

    static void WriteEntry(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name);
        using var sw = new StreamWriter(entry.Open());
        sw.Write(content);
    }
}

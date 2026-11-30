using System.Diagnostics;
using System.IO;
using TodoApp.Models;
using TodoApp.Services;

namespace JeffBox.Tests;

/// <summary>
/// 2026-11-30 审计第 2 轮（persistence 组）回归测试：
/// 覆盖 tools.json 大小写容错、损坏备份清理顺序、原子写 Move 回退、
/// 临时文件清理跳过链接目录、写盘失败通知与设置字段归一化。
/// </summary>
public class Fix1130PersistenceTests
{
    /// <summary>沙箱 + 启动器存储复位，保证测试间不共享可变静态状态</summary>
    sealed class PersistenceScope : IDisposable
    {
        readonly SandboxScope _sandbox = new();

        public PersistenceScope() => LauncherStorage.ResetForTests();

        public string DataDir => _sandbox.DataDir;
        public string PathInData(string rel) => _sandbox.PathInData(rel);

        public void Dispose()
        {
            LauncherStorage.ResetForTests();
            _sandbox.Dispose();
        }
    }

    /// <summary>
    /// 用 cmd mklink /J 创建 junction（无需管理员权限）。等待子进程退出有上限：
    /// 超时后 Kill 并明确失败，避免卡住触发 CI 的 25 秒挂起判定。
    /// </summary>
    internal static void CreateJunctionWithTimeout(string linkPath, string targetPath)
    {
        using var mklink = Process.Start(new ProcessStartInfo(
            "cmd.exe", $"/c mklink /J \"{linkPath}\" \"{targetPath}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        });
        Assert.NotNull(mklink);
        if (!mklink.WaitForExit(10000))
        {
            try { mklink.Kill(entireProcessTree: true); } catch { }
            Assert.Fail($"mklink /J 子进程 10 秒内未退出：{linkPath} -> {targetPath}");
        }
        Assert.True(mklink.ExitCode == 0,
            $"mklink /J 失败（退出码 {mklink.ExitCode}）：{linkPath} -> {targetPath}");
    }

    // ---------- 修复项 6：非规范 Language/Theme 值归一化 ----------

    [Fact]
    public void AppSettings_Load_NormalizesLanguageAndThemeVariants()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("settings.json");

        // 区域变体 + 非规范大小写：必须归一到 zh/en 与 dark/light 常量，
        // 否则界面语言判断与设置页语言/主题单选（精确等值比较）会全部落空
        File.WriteAllText(path, """{"Language":"zh-CN","Theme":"Dark"}""");
        var zh = AppSettings.Load();
        Assert.Equal("zh", zh.Language);
        Assert.Equal("dark", zh.Theme);

        File.WriteAllText(path, """{"Language":"en-US","Theme":"LIGHT"}""");
        var en = AppSettings.Load();
        Assert.Equal("en", en.Language);
        Assert.Equal("light", en.Theme);

        // 未知值归一到安全默认值
        File.WriteAllText(path, """{"Language":"fr","Theme":"blue"}""");
        var fallback = AppSettings.Load();
        Assert.Equal("zh", fallback.Language);
        Assert.Equal("light", fallback.Theme);
    }

    // ---------- 修复项 5：三存储写盘失败发出节流的 SaveFailed 通知 ----------

    [Fact]
    public void TodoStorage_SaveFailed_IsThrottledAndIsolatesSubscriberErrors()
    {
        using var scope = new PersistenceScope();
        // 用同名目录占位模拟持久性写盘失败（磁盘满/权限问题），写入会一直失败
        var placeholder = scope.PathInData("todos.json");
        Directory.CreateDirectory(placeholder);

        var fired = 0;
        void Handler(Exception _)
        {
            Interlocked.Increment(ref fired);
            throw new InvalidOperationException("订阅者故意抛出");
        }
        TodoStorage.SaveFailed += Handler;
        try
        {
            // 订阅者抛出的异常必须被隔离，不得打断写盘调用方
            TodoStorage.Save([new TodoItem { Text = "x" }]);
            // 同一次故障期间节流：30 秒内同一存储只通知一次
            TodoStorage.Save([new TodoItem { Text = "y" }]);
            Assert.Equal(1, Volatile.Read(ref fired));
        }
        finally
        {
            TodoStorage.SaveFailed -= Handler;
        }
        Assert.True(File.Exists(AppLog.LogPath));

        // 解除占位目录后保存能力恢复
        Directory.Delete(placeholder);
        TodoStorage.Save([new TodoItem { Text = "Recovered" }]);
        var loaded = TodoStorage.Load();
        Assert.Single(loaded);
        Assert.Equal("Recovered", loaded[0].Text);
    }

    [Fact]
    public void LauncherStorage_SaveFailed_IsThrottledOnWriteFailure()
    {
        using var scope = new PersistenceScope();
        Directory.CreateDirectory(scope.PathInData("tools.json"));

        var data = new LauncherData();
        data.Categories.Add(new LaunchCategory
        {
            Name = "分类",
            Items = { new LaunchItem { Name = "条目", Path = "notepad" } },
        });

        var fired = 0;
        void Handler(Exception _) => Interlocked.Increment(ref fired);
        LauncherStorage.SaveFailed += Handler;
        try
        {
            LauncherStorage.Save(data);
            LauncherStorage.Save(data);
            Assert.Equal(1, Volatile.Read(ref fired));
        }
        finally
        {
            LauncherStorage.SaveFailed -= Handler;
        }
        Assert.True(File.Exists(AppLog.LogPath));
    }

    [Fact]
    public void AppSettings_SaveFailed_IsThrottledOnWriteFailure()
    {
        using var sb = new SandboxScope();
        Directory.CreateDirectory(sb.PathInData("settings.json"));

        var fired = 0;
        void Handler(Exception _) => Interlocked.Increment(ref fired);
        AppSettings.SaveFailed += Handler;
        try
        {
            var s = new AppSettings();
            s.Save();
            s.Save();
            Assert.Equal(1, Volatile.Read(ref fired));
        }
        finally
        {
            AppSettings.SaveFailed -= Handler;
        }
        Assert.True(File.Exists(AppLog.LogPath));
    }

    // ---------- 修复项 4：CleanupStaleTempFiles 递归跳过 junction/symlink ----------

    [Fact]
    public void CleanupStaleTempFiles_SkipsReparsePointDirectories()
    {
        using var scope = new PersistenceScope();

        // 数据目录内的 junction 指向沙箱之外的真实目录，其中留一个过期的 .tmp 文件
        var external = Path.Combine(Path.GetTempPath(), "jb-test-ext-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(external);
        var link = scope.PathInData("linked");
        CreateJunctionWithTimeout(link, external);

        try
        {
            var extTmp = Path.Combine(external, ".outside.old.tmp");
            File.WriteAllText(extTmp, "must survive");
            File.SetLastWriteTimeUtc(extTmp, DateTime.UtcNow - TimeSpan.FromHours(2));

            // 沙箱内：一个过期 tmp（应删）+ 一个新鲜 tmp（应留）
            var stale = scope.PathInData(".stale.old.tmp");
            File.WriteAllText(stale, "x");
            File.SetLastWriteTimeUtc(stale, DateTime.UtcNow - TimeSpan.FromHours(2));
            Directory.CreateDirectory(scope.PathInData("sub"));
            var fresh = scope.PathInData(Path.Combine("sub", ".fresh.tmp"));
            File.WriteAllText(fresh, "x");

            var removed = AtomicFile.CleanupStaleTempFiles(scope.DataDir);

            // 只清理数据目录自身的过期 tmp，绝不跟随 junction 删除外部文件
            Assert.Equal(1, removed);
            Assert.True(File.Exists(extTmp));
            Assert.False(File.Exists(stale));
            Assert.True(File.Exists(fresh));
        }
        finally
        {
            // 只删除链接本身，不动外部目标目录
            if (Directory.Exists(link)) Directory.Delete(link);
            Directory.Delete(external, recursive: true);
        }
    }

    // ---------- 修复项 3：File.Replace 持续失败时退回带覆盖的 File.Move ----------

    [Fact]
    public void AtomicFile_WriteAllText_FallsBackToMoveOverwriteWhenReplaceKeepsFailing()
    {
        using var scope = new PersistenceScope();
        var target = scope.PathInData("fat.json");
        AtomicFile.WriteAllText(target, "old 内容");

        AtomicFile.ReplaceFailureHookForTests = () =>
            throw new IOException("模拟 FAT/exFAT 卷不支持 File.Replace");
        try
        {
            AtomicFile.WriteAllText(target, "new 内容");
        }
        finally
        {
            AtomicFile.ReplaceFailureHookForTests = null;
        }

        // Replace 重试耗尽后退回 Move 覆盖：内容更新且无残留 tmp
        Assert.Equal("new 内容", File.ReadAllText(target));
        Assert.Empty(Directory.GetFiles(scope.DataDir, "*.tmp"));
    }

    // ---------- 修复项 2：CorruptBackups 剪枝顺序以文件名时间戳为主键 ----------

    [Fact]
    public void CorruptBackups_PruneKeepsNewestSampleEvenWhenItsMtimeIsStale()
    {
        using var scope = new PersistenceScope();
        var src = scope.PathInData("data.json");
        const int keep = 3;

        File.WriteAllText(src, "v1");
        var backupA = CorruptBackups.Backup(src, keep);
        Assert.NotNull(backupA);
        Thread.Sleep(25);

        File.WriteAllText(src, "v2");
        var backupB = CorruptBackups.Backup(src, keep);
        Assert.NotNull(backupB);
        Thread.Sleep(25);

        // 模拟 File.SetLastWriteTimeUtc 失败：最新创建的备份 B 继承了源文件的旧修改时间
        File.SetLastWriteTimeUtc(backupB, DateTime.UtcNow - TimeSpan.FromDays(2));

        File.WriteAllText(src, "v3");
        Assert.NotNull(CorruptBackups.Backup(src, keep));
        Thread.Sleep(25);

        File.WriteAllText(src, "v4");
        var backupD = CorruptBackups.Backup(src, keep);
        Assert.NotNull(backupD);

        // 剪枝后应保留 keep 份：被删的必须是文件名时间戳最旧的 backupA，
        // 而不是 mtime 垫底但实际更新的损坏样本 backupB（含 v2 内容）
        var remaining = Directory.GetFiles(scope.DataDir, "data.json.corrupt-*");
        Assert.Equal(keep, remaining.Length);
        Assert.True(File.Exists(backupB));
        Assert.Equal("v2", File.ReadAllText(backupB));
        Assert.True(File.Exists(backupD));
        Assert.False(File.Exists(backupA));
    }

    // ---------- 修复项 1：LauncherJsonContext 缺 PropertyNameCaseInsensitive ----------

    [Fact]
    public void LauncherStorage_CamelCaseToolsJson_LoadsWithoutSilentDataLoss()
    {
        using var scope = new PersistenceScope();
        var toolsPath = scope.PathInData("tools.json");
        File.WriteAllText(toolsPath, """
        {
          "categories": [
            {
              "id": "c1",
              "name": "工作",
              "items": [
                { "id": "i1", "name": "VSCode", "path": "C:\\Tools\\code.exe", "arguments": "--new-window", "launchCount": 7 }
              ]
            }
          ],
          "selectedCategory": "c1",
          "sortByCount": true
        }
        """);

        var data = LauncherStorage.Load();

        // camelCase 键必须正常解析，且不得进入损坏/只读状态
        Assert.False(LauncherStorage.LastLoadFailed);
        Assert.Empty(Directory.GetFiles(scope.DataDir, "tools.json.corrupt-*"));
        var cat = Assert.Single(data.Categories);
        Assert.Equal("工作", cat.Name);
        var item = Assert.Single(cat.Items);
        Assert.Equal("VSCode", item.Name);
        Assert.Equal(@"C:\Tools\code.exe", item.Path);
        Assert.Equal("--new-window", item.Arguments);
        Assert.Equal(7, item.LaunchCount);
        Assert.Equal("c1", data.SelectedCategory);
        Assert.True(data.SortByCount);

        // 触发一次保存（等同切换分类/启动计数场景）：数据不得被空结构覆盖
        LauncherStorage.Save(data);
        var reloaded = LauncherStorage.Load();
        Assert.False(LauncherStorage.LastLoadFailed);
        Assert.Equal("VSCode", Assert.Single(reloaded.Categories[0].Items).Name);
    }
}

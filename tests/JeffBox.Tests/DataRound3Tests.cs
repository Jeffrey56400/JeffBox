using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Windows.Threading;
using TodoApp.Models;
using TodoApp.Services;

namespace JeffBox.Tests;

public class DataRound3Tests
{
    [Fact]
    public void AppSettings_CorruptJson_EntersReadOnlyProtection_AndResetRestoresPersistence()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("settings.json");
        const string corruptContent = "{ not-valid-json [";
        File.WriteAllText(path, corruptContent);

        var prevUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("en-US");

            var loaded = AppSettings.Current;
            Assert.True(AppSettings.LastLoadFailed);
            Assert.False(loaded.MdAssociate);
            Assert.NotNull(AppSettings.LastLoadBackupPath);
            Assert.True(File.Exists(AppSettings.LastLoadBackupPath!));
            Assert.Equal(corruptContent, File.ReadAllText(AppSettings.LastLoadBackupPath!));

            // 只读保护：未确认重置前，Save() 不得覆盖原损坏文件
            loaded.Hotkey = "Ctrl+Alt+K";
            loaded.Save();
            Assert.Equal(corruptContent, File.ReadAllText(path));

            // 用户确认重置后：解除只读保护、写入新缺省设置并更新 Current
            var reset = AppSettings.ResetAfterCorruption();
            Assert.False(AppSettings.LastLoadFailed);
            Assert.Null(AppSettings.LastLoadBackupPath);
            Assert.Same(reset, AppSettings.Current);
            Assert.False(reset.MdAssociate);
            Assert.Equal("en", reset.Language);
            Assert.True(File.Exists(path));
            Assert.NotEqual(corruptContent, File.ReadAllText(path));

            // 重置后可正常保存并重新读取
            reset.Hotkey = "Ctrl+Alt+Z";
            reset.Save();
            AppSettings.ResetCurrentForTests();
            var reloaded = AppSettings.Current;
            Assert.False(AppSettings.LastLoadFailed);
            Assert.Equal("Ctrl+Alt+Z", reloaded.Hotkey);
            Assert.Single(Directory.GetFiles(sb.DataDir, "settings.json.corrupt-*"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = prevUi;
        }
    }

    [Fact]
    public void AppSettings_PersistentIoLock_EntersReadOnlyWithoutCorruptBackup()
    {
        using var sb = new SandboxScope();
        var s = new AppSettings { Language = "en", MdAssociate = false };
        s.Save();
        var path = sb.PathInData("settings.json");

        using (var _ = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var loaded = AppSettings.Load();
            Assert.True(AppSettings.LastLoadFailed);
            Assert.Empty(Directory.GetFiles(sb.DataDir, "settings.json.corrupt-*"));

            loaded.Language = "zh";
            loaded.Save();
        }

        // 解锁后重新加载：原文件未被覆盖
        var recovered = AppSettings.Load();
        Assert.False(AppSettings.LastLoadFailed);
        Assert.Equal("en", recovered.Language);
    }

    [Fact]
    public void AppSettings_FreshInstallFollowsSystemUiLanguageAndDisablesMdAssoc_WhileLegacyPreservesValues()
    {
        using var sb = new SandboxScope();
        var prevUi = CultureInfo.CurrentUICulture;
        try
        {
            // 1. 全新安装（无 settings.json）：zh* -> zh，其他 -> en，MdAssociate = false
            foreach (var cultureName in new[] { "zh-CN", "zh-TW", "zh-Hans", "zh" })
            {
                CultureInfo.CurrentUICulture = new CultureInfo(cultureName);
                var fresh = AppSettings.Load();
                Assert.False(fresh.MdAssociate);
                Assert.False(fresh.FirstRunGuideShown);
                Assert.Equal("zh", fresh.Language);
            }

            foreach (var cultureName in new[] { "en-US", "en-GB", "ja-JP", "fr-FR" })
            {
                CultureInfo.CurrentUICulture = new CultureInfo(cultureName);
                var fresh = AppSettings.Load();
                Assert.False(fresh.MdAssociate);
                Assert.False(fresh.FirstRunGuideShown);
                Assert.Equal("en", fresh.Language);
            }

            // 2. 老文件里的值不变（显式配置不受系统语言影响；旧文件缺省 MdAssociate 保持原语义）
            var path = sb.PathInData("settings.json");
            File.WriteAllText(path, """{"Language":"zh","MdAssociate":true}""");
            CultureInfo.CurrentUICulture = new CultureInfo("en-US");
            var oldZh = AppSettings.Load();
            Assert.Equal("zh", oldZh.Language);
            Assert.True(oldZh.MdAssociate);

            File.WriteAllText(path, """{"Language":"en","MdAssociate":false}""");
            CultureInfo.CurrentUICulture = new CultureInfo("zh-CN");
            var oldEn = AppSettings.Load();
            Assert.Equal("en", oldEn.Language);
            Assert.False(oldEn.MdAssociate);

            // 旧文件缺失 MdAssociate 字段时保留历史兼容缺省值 true
            File.WriteAllText(path, """{"MinimizeToTray":false}""");
            var legacyOmitted = AppSettings.Load();
            Assert.True(legacyOmitted.MdAssociate);
            Assert.Equal("zh", legacyOmitted.Language);
        }
        finally
        {
            CultureInfo.CurrentUICulture = prevUi;
        }
    }

    [Fact]
    public void CorruptBackups_TodoStorageAndAppSettings_KeepAtMostFiveCopies()
    {
        using var sb = new SandboxScope();
        var todosPath = sb.PathInData("todos.json");
        var settingsPath = sb.PathInData("settings.json");

        var createdTodos = new List<string>();
        var createdSettings = new List<string>();

        for (var i = 1; i <= 7; i++)
        {
            File.WriteAllText(todosPath, $"{{ bad todo {i}");
            TodoStorage.Load();
            Assert.True(TodoStorage.LastLoadFailed);
            Assert.NotNull(TodoStorage.LastLoadBackupPath);
            createdTodos.Add(TodoStorage.LastLoadBackupPath!);

            File.WriteAllText(settingsPath, $"{{ bad settings {i}");
            AppSettings.Load();
            Assert.True(AppSettings.LastLoadFailed);
            Assert.NotNull(AppSettings.LastLoadBackupPath);
            createdSettings.Add(AppSettings.LastLoadBackupPath!);
        }

        var todoBackups = Directory.GetFiles(sb.DataDir, "todos.json.corrupt-*");
        var settingsBackups = Directory.GetFiles(sb.DataDir, "settings.json.corrupt-*");
        Assert.Equal(5, todoBackups.Length);
        Assert.Equal(5, settingsBackups.Length);

        for (var i = 0; i < 2; i++)
        {
            Assert.False(File.Exists(createdTodos[i]));
            Assert.False(File.Exists(createdSettings[i]));
        }
        for (var i = 2; i < 7; i++)
        {
            Assert.True(File.Exists(createdTodos[i]));
            Assert.True(File.Exists(createdSettings[i]));
        }
    }

    [Fact]
    public void DataBackup_Export_ExcludesCorruptCrashLogsTmpAndOpenRequest()
    {
        using var sb = new SandboxScope();
        var id = Guid.NewGuid();
        TodoStorage.Save([new TodoItem { Id = id, Text = "Keep" }]);
        new AppSettings { Language = "en", MdAssociate = false }.Save();
        var att = Attachments.AddCopyBytes(id, [1, 2, 3], ".png")!;

        // 应被排除的文件（含根目录和子目录）
        File.WriteAllText(sb.PathInData("todos.json.corrupt-20261126-120000"), "bad");
        File.WriteAllText(sb.PathInData("settings.json.corrupt-20261126-120001"), "bad");
        File.WriteAllText(sb.PathInData("tools.json.corrupt-20261126-120002"), "bad");
        File.WriteAllText(sb.PathInData("crash.log"), "log0");
        File.WriteAllText(sb.PathInData("crash.log.1"), "log1");
        File.WriteAllText(sb.PathInData(".todos.json.1234.tmp"), "tmp");
        File.WriteAllText(sb.PathInData("attachments/stale.tmp"), "tmp2");
        File.WriteAllText(sb.PathInData("open_request.txt"), "open");

        var exportDir = Path.Combine(Path.GetTempPath(), "jb-export-r3-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(exportDir);
        try
        {
            var zipPath = Path.Combine(exportDir, "backup.zip");
            DataBackup.Export(zipPath);

            using var zip = ZipFile.OpenRead(zipPath);
            var names = zip.Entries.Select(e => e.FullName).ToList();

            Assert.Contains("todos.json", names);
            Assert.Contains("settings.json", names);
            Assert.Contains($"attachments/{id:N}/{att}", names);

            Assert.DoesNotContain(names, n => n.Contains(".corrupt-", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(names, n => Path.GetFileName(n).StartsWith("crash.log", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(names, n => n.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(names, n => string.Equals(Path.GetFileName(n), "open_request.txt", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(exportDir)) Directory.Delete(exportDir, true);
        }
    }

    [Fact]
    public void AtomicFile_CleanupStaleTempFiles_DeletesOnlyDotTmpOlderThanOneHour()
    {
        using var sb = new SandboxScope();
        var staleRoot = sb.PathInData(".todos.json.old1.tmp");
        var staleNested = sb.PathInData("attachments/sub/.pic.png.old2.tmp");
        var freshRoot = sb.PathInData(".settings.json.new1.tmp");
        var nonDotStale = sb.PathInData("regular.tmp");
        var normalFile = sb.PathInData("todos.json");
        var dotNonTmp = sb.PathInData(".migrated");

        Directory.CreateDirectory(Path.GetDirectoryName(staleNested)!);
        File.WriteAllText(staleRoot, "1");
        File.WriteAllText(staleNested, "2");
        File.WriteAllText(freshRoot, "3");
        File.WriteAllText(nonDotStale, "4");
        File.WriteAllText(normalFile, "[]");
        File.WriteAllText(dotNonTmp, "ok");

        var oldTime = DateTime.UtcNow.AddMinutes(-65);
        var freshTime = DateTime.UtcNow.AddMinutes(-20);
        File.SetLastWriteTimeUtc(staleRoot, oldTime);
        File.SetLastWriteTimeUtc(staleNested, oldTime);
        File.SetLastWriteTimeUtc(nonDotStale, oldTime);
        File.SetLastWriteTimeUtc(normalFile, oldTime);
        File.SetLastWriteTimeUtc(dotNonTmp, oldTime);
        File.SetLastWriteTimeUtc(freshRoot, freshTime);

        AppPaths.EnsureMigrated();

        Assert.False(File.Exists(staleRoot));
        Assert.False(File.Exists(staleNested));
        Assert.True(File.Exists(freshRoot));
        Assert.True(File.Exists(nonDotStale));
        Assert.True(File.Exists(normalFile));
        Assert.True(File.Exists(dotNonTmp));
    }

    [Fact]
    public void Attachments_CleanupOrphans_DistinguishesLoadFailedFromLegitEmptyList_AndProtectsRecentDrafts()
    {
        using var sb = new SandboxScope();
        var recentDraftId = Guid.NewGuid();
        var oldOrphanId = Guid.NewGuid();
        var liveId = Guid.NewGuid();

        var recentName = Attachments.AddCopyBytes(recentDraftId, [1], ".png")!;
        var oldName = Attachments.AddCopyBytes(oldOrphanId, [2], ".png")!;
        var oldDir = sb.PathInData(Path.Combine("attachments", oldOrphanId.ToString("N")));
        Directory.SetLastWriteTimeUtc(oldDir, DateTime.UtcNow.AddHours(-25));

        // 1. 加载失败（LastLoadFailed == true）：即使超过 24 小时也绝不删
        File.WriteAllText(sb.PathInData("todos.json"), "{ corrupt");
        TodoStorage.Load();
        Assert.True(TodoStorage.LastLoadFailed);
        Attachments.CleanupOrphans([]);
        Assert.NotNull(Attachments.GetPath(recentDraftId, recentName));
        Assert.NotNull(Attachments.GetPath(oldOrphanId, oldName));

        // 2. 合法清空所有待办（LastLoadFailed == false）：清理超过 24 小时的孤儿，保护 24 小时内新建草稿
        TodoStorage.ResetForTests();
        TodoStorage.Save([]);
        TodoStorage.Load();
        Assert.False(TodoStorage.LastLoadFailed);

        Attachments.CleanupOrphans([]);
        Assert.Null(Attachments.GetPath(oldOrphanId, oldName));
        Assert.NotNull(Attachments.GetPath(recentDraftId, recentName));

        // 3. 非空列表时：保留存活任务附件并清理孤儿
        var liveName = Attachments.AddCopyBytes(liveId, [3], ".png")!;
        Attachments.CleanupOrphans([new TodoItem { Id = liveId, Text = "Live" }]);
        Assert.NotNull(Attachments.GetPath(liveId, liveName));
        Assert.Null(Attachments.GetPath(recentDraftId, recentName));
    }

    [Fact]
    public void TodoStorage_WriterLoop_NeverCallsSnapshotOffThreadDuringDispatcherShutdown()
    {
        using var sb = new SandboxScope();
        TodoStorage.DebounceMs = 40;
        TodoStorage.IdleExitMs = 120;

        var staThreadId = 0;
        var offThreadCalls = 0;
        var uiCalls = 0;
        var done = new ManualResetEventSlim(false);
        Exception? staEx = null;

        // 1) Dispatcher 开始关闭后：即使尚未调用 Flush，后台 WriterLoop 也绝不跨线程调用 snapshot()
        var sta = new Thread(() =>
        {
            try
            {
                staThreadId = Environment.CurrentManagedThreadId;
                var dispatcher = Dispatcher.CurrentDispatcher;

                TodoStorage.ScheduleSave(() =>
                {
                    if (Environment.CurrentManagedThreadId != staThreadId)
                        Interlocked.Increment(ref offThreadCalls);
                    else
                        Interlocked.Increment(ref uiCalls);
                    return [new TodoItem { Text = "ShouldNotRunOffThread" }];
                });

                dispatcher.InvokeShutdown();
            }
            catch (Exception ex)
            {
                staEx = ex;
            }
            finally
            {
                done.Set();
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();

        Assert.True(done.Wait(TimeSpan.FromSeconds(5)));
        Assert.Null(staEx);

        // 等待超过 DebounceMs + IdleExitMs，确保后台 WriterLoop 经过关闭判定并空闲退出
        Assert.True(SpinWait.SpinUntil(() => !TodoStorage.IsWriterThreadAlive, 5000));
        Assert.Equal(0, Volatile.Read(ref offThreadCalls));
        Assert.Equal(0, Volatile.Read(ref uiCalls));
        Assert.False(File.Exists(sb.PathInData("todos.json")));

        // 即便此时从非 UI 线程调 Flush()，也不得跨线程执行属于已关闭 Dispatcher 的 snapshot()
        TodoStorage.Flush();
        Assert.Equal(0, Volatile.Read(ref offThreadCalls));
        Assert.False(File.Exists(AppLog.LogPath));

        // 2) 若在 UI 线程 ShutdownStarted 时调用 Flush()（模拟 OnClosed）：应由 UI 线程安全采集并落盘
        TodoStorage.ResetForTests();
        TodoStorage.DebounceMs = 500;
        var done2 = new ManualResetEventSlim(false);
        var uiCalls2 = 0;
        var offCalls2 = 0;

        var sta2 = new Thread(() =>
        {
            try
            {
                var id = Environment.CurrentManagedThreadId;
                var d = Dispatcher.CurrentDispatcher;
                d.ShutdownStarted += (_, _) => TodoStorage.Flush();
                d.BeginInvoke(() =>
                {
                    TodoStorage.ScheduleSave(() =>
                    {
                        if (Environment.CurrentManagedThreadId != id)
                            Interlocked.Increment(ref offCalls2);
                        else
                            Interlocked.Increment(ref uiCalls2);
                        return [new TodoItem { Text = "UiFlushedOnClose" }];
                    });
                    d.BeginInvokeShutdown(DispatcherPriority.Normal);
                });
                Dispatcher.Run();
            }
            catch (Exception ex)
            {
                staEx = ex;
            }
            finally
            {
                done2.Set();
            }
        });
        sta2.SetApartmentState(ApartmentState.STA);
        sta2.Start();

        Assert.True(done2.Wait(TimeSpan.FromSeconds(5)));
        Assert.Null(staEx);
        Assert.Equal(0, offCalls2);
        Assert.Equal(1, uiCalls2);
        var loaded = TodoStorage.Load();
        Assert.Single(loaded);
        Assert.Equal("UiFlushedOnClose", loaded[0].Text);
    }

    [Fact]
    public void TodoStorage_WriterThread_ExitsWhenIdleAndRecreatesOnDemand()
    {
        using var sb = new SandboxScope();
        TodoStorage.DebounceMs = 20;
        TodoStorage.IdleExitMs = 100;

        static void ScheduleOnCleanThread(Func<IReadOnlyList<TodoItem>> snapshot)
        {
            Exception? err = null;
            var t = new Thread(() =>
            {
                try { TodoStorage.ScheduleSave(snapshot); }
                catch (Exception ex) { err = ex; }
            })
            { IsBackground = true };
            t.Start();
            Assert.True(t.Join(TimeSpan.FromSeconds(5)));
            if (err != null) throw new InvalidOperationException("ScheduleSave failed", err);
        }

        ScheduleOnCleanThread(() => [new TodoItem { Text = "FirstBatch" }]);
        Assert.True(SpinWait.SpinUntil(() => File.Exists(sb.PathInData("todos.json")), 3000));
        TodoStorage.Flush();
        Assert.Equal("FirstBatch", TodoStorage.Load()[0].Text);

        // 空闲超时后 Writer 线程应自动退出
        Assert.True(SpinWait.SpinUntil(() => !TodoStorage.IsWriterThreadAlive, 3000));

        // 再次 ScheduleSave 应按需重建 Writer 线程并完成写盘
        ScheduleOnCleanThread(() => [new TodoItem { Text = "SecondBatch" }]);
        Assert.True(SpinWait.SpinUntil(
            () => TodoStorage.Load() is { Count: 1 } list && list[0].Text == "SecondBatch",
            3000));
    }

    [Fact]
    public void AppPaths_PortableMode_ResolvesMarkersAndRespectsSandboxPriority()
    {
        var root = Path.Combine(Path.GetTempPath(), "jb-portable-test-" + Guid.NewGuid().ToString("N"));
        var exeNoMarker = Path.Combine(root, "plain");
        var exeFileMarker = Path.Combine(root, "with-file");
        var exeDirMarker = Path.Combine(root, "with-dir");
        var exeFalseMarkers = Path.Combine(root, "false-markers");

        Directory.CreateDirectory(exeNoMarker);
        Directory.CreateDirectory(exeFileMarker);
        Directory.CreateDirectory(Path.Combine(exeDirMarker, "data"));
        Directory.CreateDirectory(exeFalseMarkers);

        try
        {
            var appDataExpected = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "JeffBox");

            // 1. 无便携标记：走 %APPDATA%\JeffBox
            var d1 = AppPaths.ResolveDataDir(null, exeNoMarker, out var p1);
            Assert.False(p1);
            Assert.Equal(appDataExpected, d1);

            // 2. JeffBox.portable 文件存在（即使 data\ 目录尚未创建）
            File.WriteAllText(Path.Combine(exeFileMarker, "JeffBox.portable"), "");
            var d2 = AppPaths.ResolveDataDir(null, exeFileMarker, out var p2);
            Assert.True(p2);
            Assert.Equal(Path.Combine(exeFileMarker, "data"), d2);

            // 3. data\ 目录存在
            var d3 = AppPaths.ResolveDataDir(null, exeDirMarker, out var p3);
            Assert.True(p3);
            Assert.Equal(Path.Combine(exeDirMarker, "data"), d3);

            // 4. 同名但类型不对（data 是文件、JeffBox.portable 是目录）不触发便携模式
            File.WriteAllText(Path.Combine(exeFalseMarkers, "data"), "not a dir");
            Directory.CreateDirectory(Path.Combine(exeFalseMarkers, "JeffBox.portable"));
            var d4 = AppPaths.ResolveDataDir(null, exeFalseMarkers, out var p4);
            Assert.False(p4);
            Assert.Equal(appDataExpected, d4);

            // 5. JEFFBOX_DATA 沙箱优先级最高，覆盖便携标记
            var sandboxPath = Path.Combine(root, "sandbox");
            var d5 = AppPaths.ResolveDataDir(sandboxPath, exeFileMarker, out var p5);
            Assert.False(p5);
            Assert.Equal(sandboxPath, d5);

            // 6. 在当前测试沙箱作用域下，IsSandbox 为 true 且 IsPortable 为 false
            using var sb = new SandboxScope();
            Assert.True(AppPaths.IsSandbox);
            Assert.False(AppPaths.IsPortable);
            Assert.Equal(sb.DataDir, AppPaths.DataDir);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}

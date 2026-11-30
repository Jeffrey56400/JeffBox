using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace JeffBox.Tests;

/// <summary>
/// 发布前缺陷修复回归测试（backup-hooks 组，2026-11-30）：
/// 覆盖备份导入的界面侧钩子——导入失败后的状态复原、恢复成功但重启失败的处理、
/// 导出前刷盘、导出失败文案与失败提示附上安全副本路径。
/// </summary>
public class Fix1130BackupHooksTests
{
    static readonly byte[] MinimalPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    const string BackupTodoText = "来自备份的待办";
    const string PreimportPattern = "JeffBox-preimport-*.zip";

    // ---------- 公共辅助 ----------

    /// <summary>
    /// 测试工作目录（放备份包）。导入流程会在系统临时目录留下 JeffBox-preimport-*.zip 安全副本，
    /// 这里记下测试前已有的，结束时只删本次新产生的。
    /// </summary>
    sealed class WorkScope : IDisposable
    {
        readonly string _temp = Path.GetTempPath();
        readonly HashSet<string> _preimportsBefore;

        public string Dir { get; } = Path.Combine(Path.GetTempPath(), "jb-hooks-" + Guid.NewGuid().ToString("N"));

        public WorkScope() =>
            _preimportsBefore = new HashSet<string>(Directory.GetFiles(_temp, PreimportPattern), StringComparer.OrdinalIgnoreCase);

        public string PathIn(string name) => Path.Combine(Dir, name);

        public void Dispose()
        {
            if (Directory.Exists(Dir)) Directory.Delete(Dir, true);
            foreach (var f in Directory.GetFiles(_temp, PreimportPattern))
            {
                if (_preimportsBefore.Contains(f)) continue;
                try { File.Delete(f); }
                catch { /* 清理失败不影响测试结果 */ }
            }
        }
    }

    /// <summary>关窗即退出（不缩到托盘）、跳过首引导览，避免测试里冒出无关弹窗。</summary>
    static void WriteSettings(SandboxScope sb) =>
        File.WriteAllText(sb.PathInData("settings.json"),
            """{"Language":"zh","MinimizeToTray":false,"LastTool":"todo","FirstRunGuideShown":true}""");

    static string TodosJson(params TodoItem[] items) =>
        JsonSerializer.Serialize(items.ToList(), TodoJsonContext.Default.ListTodoItem);

    /// <summary>在数据目录之外构造一份合法备份包（todos.json + settings.json）。</summary>
    static string WriteBackupZip(string dir, string todosJson)
    {
        Directory.CreateDirectory(dir);
        var zipPath = Path.Combine(dir, "backup.zip");
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        PutEntry(zip, "todos.json", todosJson);
        PutEntry(zip, "settings.json", """{"Language":"zh","MinimizeToTray":false,"LastTool":"todo","FirstRunGuideShown":true}""");
        return zipPath;
    }

    static void PutEntry(ZipArchive zip, string name, string content)
    {
        using var stream = zip.CreateEntry(name).Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content);
    }

    static string ReadEntry(ZipArchive zip, string name)
    {
        using var stream = zip.GetEntry(name)!.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    static List<TodoItem> ReadTodos(ZipArchive zip) =>
        JsonSerializer.Deserialize(ReadEntry(zip, "todos.json"), TodoJsonContext.Default.ListTodoItem)!;

    /// <summary>让下一次 Restore 在隔离多余文件时抛错：数据目录内容与导入前完全一致，仅模拟导入失败。</summary>
    sealed class RestoreFailureScope : IDisposable
    {
        public RestoreFailureScope() => DataBackup.OnRemovingExtra = _ => throw new IOException("injected: 多余文件被占用");
        public void Dispose() => DataBackup.OnRemovingExtra = null;
    }

    static MainWindow CreateShownWindow()
    {
        var win = new MainWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
        };
        Application.Current.MainWindow = win;
        win.Show();
        return win;
    }

    /// <summary>收尾惯用法：先让脏笔记不再卡住关闭，再关窗并复位各存储的静态状态。</summary>
    static void CleanupWindow(MainWindow win)
    {
        while (ThemeDialog.TryHandleEscape()) { }
        if (GetFieldOrNull<MdToolView>(win, "_mdView") is { } md)
            Invoke(md, "SetDirty", false);
        SetField(win, "_suppressSaveOnClose", true);
        SetField(win, "_forceExit", true);
        SetField(win, "_mdCloseConfirmed", true);
        win.StopTodoTimers();
        if (win.IsLoaded)
            win.Close();
        TodoStorage.ResetForTests();
        AppSettings.ResetCurrentForTests();
        WpfStaHost.Pump();
    }

    static T GetField<T>(object target, string name)
    {
        var f = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (T)f.GetValue(target)!;
    }

    static T? GetFieldOrNull<T>(object target, string name) where T : class
    {
        var f = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
        return f.GetValue(target) as T;
    }

    static void SetField(object target, string name, object? value)
    {
        var f = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
        f.SetValue(target, value);
    }

    static object? Invoke(object target, string method, params object?[] args)
    {
        var m = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!;
        return m.Invoke(target, args);
    }

    /// <summary>
    /// 取当前打开的 ThemeDialog 全部文字（标题 + 正文）。遮罩层是主窗口根网格的最后一个 Grid 子元素；
    /// 正文藏在 ScrollViewer 里，弹窗刚挂上时模板尚未展开，所以沿逻辑树而非视觉树取。
    /// </summary>
    static IReadOnlyList<string> DialogTexts(Window win)
    {
        if (win.Content is not Grid root) return [];
        for (var i = root.Children.Count - 1; i >= 0; i--)
        {
            if (root.Children[i] is not Grid overlay) continue;
            var texts = new List<string>();
            CollectTexts(overlay, texts);
            if (texts.Count > 0) return texts;
        }
        return [];

        static void CollectTexts(DependencyObject parent, List<string> list)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(parent))
            {
                if (child is TextBlock tb) list.Add(tb.Text);
                if (child is DependencyObject d) CollectTexts(d, list);
            }
        }
    }

    /// <summary>发起导入（跳过确认框）。流程走到提示弹框处让出，返回未完成的任务供调用方断言与收尾。</summary>
    static Task<bool> StartImport(MainWindow win, string zipPath, bool shutdownApp = false) =>
        win.ImportBackupFromPathAsync(zipPath, skipConfirm: true, shutdownApp);

    /// <summary>关掉当前弹框并等待导入流程收尾，返回导入结果。</summary>
    static bool DismissAndAwait(Task<bool> importTask)
    {
        while (ThemeDialog.TryHandleEscape()) { }
        for (var i = 0; i < 50 && !importTask.IsCompleted; i++)
            WpfStaHost.Pump();
        Assert.True(importTask.IsCompleted, "提示关闭后导入流程应立即收尾");
        return importTask.Result;
    }

    // ---------- 修复项 1：导入失败后必须复原全部状态 ----------

    [Fact]
    public void ImportBackup_RestoreThrows_SubsequentTodoEditsStillPersist()
    {
        using var sb = new SandboxScope();
        using var work = new WorkScope();
        WriteSettings(sb);
        TodoStorage.Save([new TodoItem { Text = "导入前的待办" }]);
        var zipPath = WriteBackupZip(work.Dir, TodosJson(new TodoItem { Text = BackupTodoText }));
        // 包里没有的多余文件：Restore 隔离它时触发注入钩子抛错
        File.WriteAllText(sb.PathInData("extra.txt"), "多余文件");

        WpfStaHost.Run(() =>
        {
            var win = CreateShownWindow();
            try
            {
                using (new RestoreFailureScope())
                {
                    var importTask = StartImport(win, zipPath);
                    Assert.True(ThemeDialog.IsOpen, "导入失败应弹提示");
                    Assert.False(DismissAndAwait(importTask));
                }
                // 数据目录与导入前一致
                Assert.Equal("导入前的待办", Assert.Single(TodoStorage.Load()).Text);

                // 失败后照常新增一条待办（真实 UI 路径），再走关窗落盘：必须写进磁盘
                var inputBox = (TextBox)win.FindName("InputBox");
                inputBox.Text = "导入失败后新增的待办";
                ((Button)win.FindName("AddBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var all = GetField<System.Collections.ObjectModel.ObservableCollection<TodoViewModel>>(win, "_all");
                Assert.Contains(all, v => v.Text == "导入失败后新增的待办");

                win.FlushTodoOnClose();
                Assert.Contains(TodoStorage.Load(), item => item.Text == "导入失败后新增的待办");
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void ImportBackup_RestoreThrows_PendingDeleteIsCommittedSoNoOrphanAttachments()
    {
        using var sb = new SandboxScope();
        using var work = new WorkScope();
        WriteSettings(sb);
        var doomed = new TodoItem { Text = "等待撤销的待办" };
        var attachment = Attachments.AddCopyBytes(doomed.Id, MinimalPng, ".png")!;
        TodoStorage.Save([doomed]);
        var zipPath = WriteBackupZip(work.Dir, TodosJson(new TodoItem { Text = BackupTodoText }));
        File.WriteAllText(sb.PathInData("extra.txt"), "多余文件");

        WpfStaHost.Run(() =>
        {
            var win = CreateShownWindow();
            try
            {
                var all = GetField<System.Collections.ObjectModel.ObservableCollection<TodoViewModel>>(win, "_all");
                var vm = Assert.Single(all);
                Assert.Equal(doomed.Text, vm.Text);

                // 删除后处于 5 秒撤销窗口：附件此时必须还在
                Invoke(win, "DeleteWithUndo", new object[] { new[] { vm } });
                WpfStaHost.Pump();
                Assert.Empty(all);
                var attachmentDir = Path.Combine(sb.DataDir, "attachments", doomed.Id.ToString("N"));
                Assert.True(Directory.Exists(attachmentDir));
                Assert.NotNull(Attachments.GetPath(doomed.Id, attachment));

                using (new RestoreFailureScope())
                {
                    var importTask = StartImport(win, zipPath);
                    Assert.True(ThemeDialog.IsOpen);
                    Assert.False(DismissAndAwait(importTask));
                }

                // 导入失败：挂起的删除已按提交处理，附件不再滞留为无主文件；撤销提示一并收起
                Assert.False(Directory.Exists(attachmentDir));
                Assert.False(GetField<DispatcherTimer>(win, "_undoTimer").IsEnabled);
                Assert.Equal(Visibility.Collapsed, ((Border)win.FindName("UndoToast")).Visibility);

                // 被删待办不再复活：失败后补回的防抖写盘在关窗时落盘，磁盘与内存一致
                win.FlushTodoOnClose();
                Assert.DoesNotContain(TodoStorage.Load(), item => item.Id == doomed.Id);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void ImportBackup_RestoreThrows_CleanCloseClearsStaleDraftAgain()
    {
        using var sb = new SandboxScope();
        using var work = new WorkScope();
        WriteSettings(sb);
        TodoStorage.Save([new TodoItem { Text = "导入前的待办" }]);
        MdDraftStore.Save(null, MdFileIo.Utf8NoBom, "残留的旧草稿");
        var draftPath = sb.PathInData(Path.Combine("md-drafts", "draft.json"));
        var zipPath = WriteBackupZip(work.Dir, TodosJson(new TodoItem { Text = BackupTodoText }));
        File.WriteAllText(sb.PathInData("extra.txt"), "多余文件");

        WpfStaHost.Run(() =>
        {
            var win = CreateShownWindow();
            try
            {
                // 先建笔记视图再泵消息：启动提示看到笔记页已存在就不会弹「发现未恢复的草稿」
                var md = (MdToolView)Invoke(win, "EnsureMdView")!;
                WpfStaHost.Pump();
                Assert.False(md.IsDirty);

                using (new RestoreFailureScope())
                {
                    var importTask = StartImport(win, zipPath);
                    Assert.True(ThemeDialog.IsOpen);
                    Assert.False(DismissAndAwait(importTask));
                }
                Assert.True(File.Exists(draftPath));

                // 干净关窗：旧草稿照常清掉，下次启动不再提示恢复
                Invoke(md, "HostWindow_Closed", win, EventArgs.Empty);
                Assert.False(File.Exists(draftPath));
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void ImportBackup_RestoreThrows_DirtyCloseWritesDraftAgain()
    {
        using var sb = new SandboxScope();
        using var work = new WorkScope();
        WriteSettings(sb);
        TodoStorage.Save([new TodoItem { Text = "导入前的待办" }]);
        MdDraftStore.Save(null, MdFileIo.Utf8NoBom, "残留的旧草稿");
        var zipPath = WriteBackupZip(work.Dir, TodosJson(new TodoItem { Text = BackupTodoText }));
        File.WriteAllText(sb.PathInData("extra.txt"), "多余文件");

        WpfStaHost.Run(() =>
        {
            var win = CreateShownWindow();
            try
            {
                var md = (MdToolView)Invoke(win, "EnsureMdView")!;
                WpfStaHost.Pump();

                using (new RestoreFailureScope())
                {
                    var importTask = StartImport(win, zipPath);
                    Assert.True(ThemeDialog.IsOpen);
                    Assert.False(DismissAndAwait(importTask));
                }

                // 失败后编辑笔记再关窗：脏内容必须补写为草稿，而不是被跳过留下旧草稿
                var editor = (TextBox)md.FindName("Editor")!;
                editor.Text = "导入失败后敲下的笔记";
                Assert.True(md.IsDirty);
                Invoke(md, "HostWindow_Closed", win, EventArgs.Empty);

                var draft = MdDraftStore.TryLoad();
                Assert.NotNull(draft);
                Assert.Equal("导入失败后敲下的笔记", draft!.Content);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    // ---------- 修复项 2：恢复成功但拉起新进程失败时给出明确提示并仍然退出 ----------

    [Fact]
    public void ImportBackup_RestoreSucceededButRestartFailed_AlertsAndStillExits()
    {
        using var sb = new SandboxScope();
        using var work = new WorkScope();
        WriteSettings(sb);
        TodoStorage.Save([new TodoItem { Text = "导入前的待办" }]);
        var startCalls = 0;
        var shutdownCalls = 0;
        // 注入：新实例拉不起来（杀软拦截 / exe 被占用）；退出动作只计数，不能真的关掉测试共享的 Dispatcher
        MainWindow.StartNewInstanceForTests = _ =>
        {
            startCalls++;
            throw new Win32Exception(5, "拒绝访问（注入）");
        };
        MainWindow.ShutdownAppForTests = () => shutdownCalls++;
        try
        {
            var zipPath = WriteBackupZip(work.Dir, TodosJson(new TodoItem { Text = BackupTodoText }));

            WpfStaHost.Run(() =>
            {
                var win = CreateShownWindow();
                try
                {
                    var importTask = StartImport(win, zipPath, shutdownApp: true);

                    // 恢复已经完成：磁盘是备份内容，提示的是「已恢复、请手动重开」而不是「导入失败」
                    Assert.Equal(BackupTodoText, Assert.Single(TodoStorage.Load()).Text);
                    Assert.True(ThemeDialog.IsOpen);
                    var texts = DialogTexts(win);
                    Assert.Contains(texts, t => t == Loc.Get("Shell.BackupRestoredRestartFailed"));
                    Assert.DoesNotContain(texts, t => t.Contains(Loc.Get("ImportFailed")));
                    // 提示期间抑制位保持：不能走失败回滚，否则关窗会把恢复前的内存数据写回
                    Assert.True(GetField<bool>(win, "_suppressSaveOnClose"));
                    Assert.True(GetField<bool>(win, "_saveSuppressedByRestore"));
                    Assert.Equal(0, shutdownCalls);

                    Assert.True(DismissAndAwait(importTask)); // 导入本身是成功的
                    Assert.Equal(1, startCalls);
                    Assert.Equal(1, shutdownCalls); // 提示后仍然退出，不带着旧内存数据继续运行
                    Assert.Equal(BackupTodoText, Assert.Single(TodoStorage.Load()).Text);
                }
                finally
                {
                    CleanupWindow(win);
                }
            });
        }
        finally
        {
            MainWindow.StartNewInstanceForTests = null;
            MainWindow.ShutdownAppForTests = null;
        }
    }

    // ---------- 修复项 3：导出前先把防抖中的修改落盘 ----------

    [Fact]
    public void ExportBackup_FlushesPendingDebouncedSavesBeforePacking()
    {
        using var sb = new SandboxScope();
        using var work = new WorkScope();
        WriteSettings(sb);
        TodoStorage.Save([new TodoItem { Text = "磁盘上的待办" }]);
        LauncherStorage.Save(new LauncherData
        {
            Categories = { new LaunchCategory { Name = "", Items = { new LaunchItem { Name = "已落盘的启动项", Path = "a.exe" } } } },
        });
        var zipPath = work.PathIn("export.zip");

        WpfStaHost.Run(() =>
        {
            var win = CreateShownWindow();
            try
            {
                // 模拟用户勾选待办 / 编辑启动器后处于 300ms 防抖窗口内：内存已变、磁盘未变
                GetField<System.Collections.ObjectModel.ObservableCollection<TodoViewModel>>(win, "_all")[0].IsDone = true;
                LauncherStorage.ScheduleSave(new LauncherData
                {
                    Categories = { new LaunchCategory { Name = "", Items = { new LaunchItem { Name = "防抖中的启动项", Path = "b.exe" } } } },
                });
                Assert.False(Assert.Single(TodoStorage.Load()).IsDone);

                win.ExportBackup(zipPath);

                // 备份里必须带上防抖尚未落盘的最近修改，否则日后用它恢复会丢这一笔
                using var zip = ZipFile.OpenRead(zipPath);
                Assert.True(Assert.Single(ReadTodos(zip)).IsDone);
                var tools = JsonSerializer.Deserialize(ReadEntry(zip, "tools.json"), LauncherJsonContext.Default.LauncherData)!;
                Assert.Contains(tools.Categories.SelectMany(c => c.Items), item => item.Name == "防抖中的启动项");
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    // ---------- 修复项 4：导出失败弹窗不再错用「导入失败」文案 ----------

    [Fact]
    public void ExportBackup_FailureAlertUsesExportFailedText()
    {
        using var sb = new SandboxScope();
        WriteSettings(sb);

        WpfStaHost.Run(() =>
        {
            var win = CreateShownWindow();
            try
            {
                // 导出目标在数据目录内：DataBackup.Export 必然拒绝，弹窗标题「导出备份」正文应报导出失败
                var target = sb.PathInData("should-fail.zip");
                win.ExportBackup(target);

                Assert.True(ThemeDialog.IsOpen);
                var texts = DialogTexts(win);
                Assert.Contains(texts, t => t == Loc.Get("BackupExport"));
                Assert.Contains(texts, t => t.StartsWith(Loc.Get("Shell.BackupExportFailed")) && t.EndsWith(target));
                Assert.DoesNotContain(texts, t => t.Contains(Loc.Get("ImportFailed")));
                Assert.False(File.Exists(target));

                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();
                Assert.False(ThemeDialog.IsOpen);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    // ---------- 修复项 5：导入失败提示附上导入前安全副本的路径 ----------

    [Fact]
    public void ImportBackup_RestoreThrows_FailureAlertKeepsPreimportCopyPath()
    {
        using var sb = new SandboxScope();
        using var work = new WorkScope();
        WriteSettings(sb);
        TodoStorage.Save([new TodoItem { Text = "导入前的待办" }]);
        var zipPath = WriteBackupZip(work.Dir, TodosJson(new TodoItem { Text = BackupTodoText }));
        File.WriteAllText(sb.PathInData("extra.txt"), "多余文件");

        WpfStaHost.Run(() =>
        {
            var win = CreateShownWindow();
            try
            {
                using (new RestoreFailureScope())
                {
                    var importTask = StartImport(win, zipPath);
                    Assert.True(ThemeDialog.IsOpen);

                    // 失败提示里必须给出导入前安全副本的路径，且该副本确实存在、装的是导入前的数据
                    var copyLine = DialogTexts(win).SelectMany(t => t.Split('\n'))
                        .FirstOrDefault(line => line.Contains("JeffBox-preimport-"));
                    Assert.NotNull(copyLine);
                    var keptCopy = copyLine!.Trim();
                    Assert.StartsWith(Path.GetTempPath(), keptCopy, StringComparison.OrdinalIgnoreCase);
                    Assert.True(File.Exists(keptCopy), "安全副本应存在于磁盘: " + keptCopy);
                    using var zip = ZipFile.OpenRead(keptCopy);
                    Assert.Equal("导入前的待办", Assert.Single(ReadTodos(zip)).Text);

                    Assert.False(DismissAndAwait(importTask));
                }
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }
}

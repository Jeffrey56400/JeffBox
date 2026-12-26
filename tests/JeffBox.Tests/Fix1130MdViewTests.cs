using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;

using Clipboard = JeffBox.Tests.TestClipboard;

namespace JeffBox.Tests;

/// <summary>
/// 发布前（v1.1.0）缺陷修复回归测试：笔记工具视图组
/// （Views/MdToolView、MainWindow.Ipc、MdDraftStore 相关的界面逻辑）。
/// </summary>
public class Fix1130MdViewTests
{
    const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;

    static object? InvokeNonPublic(object target, string name, params object?[] args)
    {
        var candidates = target.GetType().GetMethods(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.Name == name).ToList();
        var method = candidates.Count == 1
            ? candidates[0]
            : candidates.First(m => m.GetParameters().Length == args.Length);
        return method.Invoke(target, args);
    }

    static T GetField<T>(object target, string name) =>
        (T)target.GetType().GetField(name, PrivateInstance)!.GetValue(target)!;

    static void SetField(object target, string name, object? value) =>
        target.GetType().GetField(name, PrivateInstance)!.SetValue(target, value);

    static string CurrentText(MdToolView view) =>
        (string)typeof(MdToolView).GetProperty("CurrentText", PrivateInstance)!.GetValue(view)!;

    static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var sub in FindVisualChildren<T>(child)) yield return sub;
        }
    }

    static string GetText(TextBlock tb) => new TextRange(tb.ContentStart, tb.ContentEnd).Text;

    /// <summary>泵消息直到条件成立或超时（沿用现有测试的 Stopwatch 有界等待，不靠固定 sleep）。</summary>
    static void WaitFor(Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            WpfStaHost.Pump();
    }

    static void ClickDialogButton(Grid dialogRoot, string content)
    {
        var btn = FindVisualChildren<Button>(dialogRoot).First(b => Equals(b.Content, content));
        btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    static string GetDialogMessage(Grid dialogRoot) =>
        string.Join("\n", FindVisualChildren<TextBlock>(dialogRoot).Select(GetText));

    /// <summary>
    /// 把 MdToolView 放进独立窗口；根容器是 Grid，needDialog 时顶替 Application.Current.MainWindow，
    /// 让 ThemeDialog 把弹窗挂进来（用完在 Dispose 里还原 MainWindow）。
    /// </summary>
    sealed class MdViewHost : IDisposable
    {
        public MdToolView View { get; }
        public Window Win { get; }
        public Grid Root { get; } = new();
        Window? _prevMain;

        public MdViewHost(bool needDialog = false, double width = 900, double height = 600)
        {
            Theme.EnsureRegistered();
            View = new MdToolView();
            Root.Children.Add(View);
            Win = new Window
            {
                Width = width,
                Height = height,
                Content = Root,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                Opacity = 0,
            };
            Win.Show();
            if (needDialog)
            {
                _prevMain = Application.Current.MainWindow;
                Application.Current.MainWindow = Win;
            }
            WpfStaHost.Pump();
        }

        public TextBox Editor => (TextBox)View.FindName("Editor")!;

        public void Dispose()
        {
            while (ThemeDialog.TryHandleEscape()) { }
            WpfStaHost.Pump();
            if (_prevMain != null || !ReferenceEquals(Application.Current.MainWindow, Win))
                Application.Current.MainWindow = _prevMain;
            Win.Close();
            WpfStaHost.Pump();
        }
    }

    static string DraftFile => Path.Combine(MdDraftStore.DraftDir, "draft.json");

    // ---------- 修复项 1：保存超过只读阈值的文档后 CurrentText 恒为空 ----------

    [Fact]
    public void WriteTo_AboveReadOnlyThreshold_MovesTextIntoReadOnlySource_CurrentTextStaysNonEmpty()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("big.md");
        var saveAsPath = sb.PathInData("big-copy.md");
        // 约 2.2MB（每行约 1.1KB × 2000 行），越过 2MB 只读阈值
        var line = "# h " + new string('x', 1090) + "\n";
        var big = string.Concat(Enumerable.Repeat(line, 2000));
        Assert.True(new UTF8Encoding(false).GetByteCount(big) > 2 * 1024 * 1024);

        WpfStaHost.Run(() =>
        {
            using var host = new MdViewHost();
            var view = host.View;
            var editor = host.Editor;

            SetField(view, "_loading", true);
            editor.Text = big;
            SetField(view, "_loading", false);

            Assert.True((bool)InvokeNonPublic(view, "WriteTo", path)!);
            Assert.True(GetField<bool>(view, "_readOnly"));
            Assert.True(editor.IsReadOnly);
            Assert.Equal("", editor.Text);
            Assert.Equal(big, CurrentText(view));
            Assert.Equal(new FileInfo(path).Length, new UTF8Encoding(false).GetByteCount(big));

            // 再保存 / 另存为 / 导出拿到的都是只读文本源，不能是空串
            Assert.True((bool)InvokeNonPublic(view, "Save")!);
            Assert.Equal(big, CurrentText(view));
            Assert.True((bool)InvokeNonPublic(view, "WriteTo", saveAsPath)!);
            Assert.Equal(new FileInfo(path).Length, new FileInfo(saveAsPath).Length);

            // 与加载时一致：进入预览（分屏关闭），预览有内容
            Assert.True(GetField<bool>(view, "_previewMode"));
            Assert.False(GetField<bool>(view, "_splitActive"));
            Assert.True(GetField<MdDocument>(view, "_doc").Blocks.Count > 0);
        });
    }

    // ---------- 修复项 2：编辑器内向后查找（任务书主张卡在当前命中——实测未复现，本用例固化现有正确行为） ----------
    // .NET 的 string.LastIndexOf(value, startIndex) 要求整个命中落在 [0, startIndex] 内，
    // Editor.Select(idx, len) 之后 SelectionStart==idx 并不会再次命中 idx，现有实现已从当前命中之前开始查找且环绕分支可达。

    [Fact]
    public void FindNextInEditor_BackwardMovesToPreviousMatch_AndWrapsToLastFromFirst()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            using var host = new MdViewHost();
            var view = host.View;
            var editor = host.Editor;
            var findBox = (TextBox)view.FindName("FindBox")!;
            var findCount = (TextBlock)view.FindName("FindCount")!;

            SetField(view, "_loading", true);
            editor.Text = "beta alpha beta alpha"; // 命中起点 5 与 16
            SetField(view, "_loading", false);

            findBox.Text = "alpha"; // TextChanged → 向前查第一处
            Assert.Equal("1/2", findCount.Text);
            Assert.Equal(5, editor.SelectionStart);
            Assert.Equal(5, editor.SelectionLength);

            InvokeNonPublic(view, "FindNext", false);
            Assert.Equal("2/2", findCount.Text);
            Assert.Equal(16, editor.SelectionStart);

            // Shift+Enter：从当前命中之前找，回到第一处而不是原地不动
            InvokeNonPublic(view, "FindNext", true);
            Assert.Equal("1/2", findCount.Text);
            Assert.Equal(5, editor.SelectionStart);

            // 再向前：第一处之前没有命中，环绕到最后一处
            InvokeNonPublic(view, "FindNext", true);
            Assert.Equal("2/2", findCount.Text);
            Assert.Equal(16, editor.SelectionStart);

            // 光标无选区停在中间：向后找到最近的上一处
            editor.Select(10, 0);
            InvokeNonPublic(view, "FindNext", true);
            Assert.Equal("1/2", findCount.Text);
            Assert.Equal(5, editor.SelectionStart);
        });
    }

    // ---------- 修复项 3：程序化打开（文件关联 / IPC / 拖拽）绕过崩溃草稿的恢复提示并静默清除草稿 ----------

    [Fact]
    public void OpenExternal_WithPendingCrashDraft_PromptsRecoveryAfterLoad_InsteadOfSilentlyClearing()
    {
        using var sb = new SandboxScope();
        var aPath = sb.PathInData("a.md");
        var bPath = sb.PathInData("b.md");
        File.WriteAllText(aPath, "disk A", MdFileIo.Utf8NoBom);
        File.WriteAllText(bPath, "disk B", MdFileIo.Utf8NoBom);
        // note-a.md 异常退出前留下的未保存草稿
        MdDraftStore.Save(aPath, MdFileIo.Utf8NoBom, "unsaved A edits");
        Assert.True(MdDraftStore.HasPendingDraft());

        WpfStaHost.Run(() =>
        {
            using var host = new MdViewHost(needDialog: true);
            var view = host.View;
            var editor = host.Editor;

            // 第二实例 IPC / 文件关联：非脏视图同步完成打开
            var openTask = view.OpenExternalAsync(bPath);
            WaitFor(() => openTask.IsCompleted);
            Assert.True(openTask.GetAwaiter().GetResult());
            Assert.Equal("disk B", editor.Text);
            // 草稿没有随加载被静默清除
            Assert.True(File.Exists(DraftFile));

            // 稍后一个 UI tick 补弹恢复确认，正文带草稿对应的文件名
            WaitFor(() => ThemeDialog.IsOpen);
            Assert.True(ThemeDialog.IsOpen);
            Assert.Contains(Path.GetFileName(aPath), GetDialogMessage(host.Root));
            Assert.True(File.Exists(DraftFile));

            // 用户选择恢复：草稿内容回到编辑器并重新关联 a.md
            ClickDialogButton(host.Root, Loc.Get("Md.RecoverBtn"));
            WaitFor(() => editor.Text == "unsaved A edits");
            Assert.Equal("unsaved A edits", editor.Text);
            Assert.Equal(aPath, GetField<string?>(view, "_file"));
            Assert.True(view.IsDirty);
        });
    }

    [Fact]
    public void OpenExternal_WithPendingCrashDraft_DeclineClearsDraft_AndKeepsOpenedFile()
    {
        using var sb = new SandboxScope();
        var aPath = sb.PathInData("a.md");
        var bPath = sb.PathInData("b.md");
        File.WriteAllText(aPath, "disk A", MdFileIo.Utf8NoBom);
        File.WriteAllText(bPath, "disk B", MdFileIo.Utf8NoBom);
        MdDraftStore.Save(aPath, MdFileIo.Utf8NoBom, "unsaved A edits");

        WpfStaHost.Run(() =>
        {
            using var host = new MdViewHost(needDialog: true);
            var view = host.View;
            var editor = host.Editor;

            var openTask = view.OpenExternalAsync(bPath);
            WaitFor(() => openTask.IsCompleted);
            Assert.True(openTask.GetAwaiter().GetResult());

            WaitFor(() => ThemeDialog.IsOpen);
            Assert.True(ThemeDialog.IsOpen);
            ClickDialogButton(host.Root, Loc.Get("Cancel"));
            WaitFor(() => !File.Exists(DraftFile));
            Assert.False(File.Exists(DraftFile));
            Assert.Equal("disk B", editor.Text);
            Assert.Equal(bPath, GetField<string?>(view, "_file"));
            Assert.False(view.IsDirty);
        });
    }

    [Fact]
    public void OnShown_WithPendingCrashDraft_PromptsRecovery()
    {
        using var sb = new SandboxScope();
        var aPath = sb.PathInData("a.md");
        File.WriteAllText(aPath, "disk A", MdFileIo.Utf8NoBom);
        MdDraftStore.Save(aPath, MdFileIo.Utf8NoBom, "unsaved A edits");

        WpfStaHost.Run(() =>
        {
            using var host = new MdViewHost(needDialog: true);
            host.View.OnShown();
            WaitFor(() => ThemeDialog.IsOpen);
            Assert.True(ThemeDialog.IsOpen);
            Assert.Contains(Path.GetFileName(aPath), GetDialogMessage(host.Root));
        });
    }

    [Fact]
    public void OnShown_AfterStartupDraftPromptDeclined_DoesNotAskAgain_AndKeepsDraftFile()
    {
        using var sb = new SandboxScope();
        var aPath = sb.PathInData("a.md");
        File.WriteAllText(aPath, "disk A", MdFileIo.Utf8NoBom);
        MdDraftStore.Save(aPath, MdFileIo.Utf8NoBom, "unsaved A edits");
        // 主窗口启动提示（MainWindow.ShowStartupPromptsAsync）被用户拒绝后的接线：之后创建的视图不再问第二次
        MdToolView.NoteStartupDraftPromptDeclined();
        try
        {
            WpfStaHost.Run(() =>
            {
                using var host = new MdViewHost(needDialog: true);
                var editor = host.Editor;
                host.View.OnShown();
                WpfStaHost.Pump();
                WpfStaHost.Pump();
                Assert.False(ThemeDialog.IsOpen);
                Assert.Equal("", editor.Text);
                // 草稿文件不因拒绝而立即删除（留给过期清理或下一次加载）
                Assert.True(File.Exists(DraftFile));
            });
        }
        finally
        {
            typeof(MdToolView).GetField("_startupDraftPromptDeclined", BindingFlags.Static | BindingFlags.NonPublic)!
                .SetValue(null, false);
        }
    }

    // ---------- 修复项 4：OpenExternalAsync 把「视图忙」折叠成用户取消，IPC 批量打开队列被静默清空 ----------

    [Fact]
    public void OpenExternalFiles_ViewBusy_KeepsQueue_AndOpensWhenBusyEnds()
    {
        using var sb = new SandboxScope();
        var first = sb.PathInData("a.md");
        var second = sb.PathInData("b.md");
        File.WriteAllText(first, "FILE-A", MdFileIo.Utf8NoBom);
        File.WriteAllText(second, "FILE-B", MdFileIo.Utf8NoBom);

        WpfStaHost.Run(() =>
        {
            var prevMain = Application.Current.MainWindow;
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
            WpfStaHost.Pump();
            var md = (MdToolView)InvokeNonPublic(win, "EnsureMdView")!;
            try
            {
                var editor = (TextBox)md.FindName("Editor")!;
                // 模拟「打开」文件对话框 / 未保存确认框期间：视图持有 _fileActionBusy
                SetField(md, "_fileActionBusy", true);

                win.OpenExternalFiles([first, second]);
                WpfStaHost.Pump();
                // 视图忙不是用户取消：不出队、不清队列、不丢文件
                Assert.Collection(GetField<Queue<string>>(win, "_openFileQueue"),
                    q => Assert.Equal(first, q),
                    q => Assert.Equal(second, q));
                Assert.Equal("", editor.Text);

                // 对话框关闭、视图空闲后：两份文件依次打开，最后一份留在界面上
                SetField(md, "_fileActionBusy", false);
                WaitFor(() => GetField<string?>(md, "_file") == second);
                Assert.Equal("FILE-B", editor.Text);
                Assert.Empty(GetField<Queue<string>>(win, "_openFileQueue"));
            }
            finally
            {
                while (ThemeDialog.TryHandleEscape()) { }
                SetField(win, "_forceExit", true);
                SetField(win, "_mdCloseConfirmed", true);
                InvokeNonPublic(md, "SetDirty", false);
                Application.Current.MainWindow = prevMain;
                if (win.IsLoaded) win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    // ---------- 修复项 5：自写盘后的抑制窗内到达的外部修改事件被直接丢弃 ----------

    [Fact]
    public void WatcherEventDuringSelfWriteSuppressWindow_IsRecheckedAfterWindowExpires()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("synced.md");
        File.WriteAllText(path, "# T\nv1", MdFileIo.Utf8NoBom);

        WpfStaHost.Run(() =>
        {
            using var host = new MdViewHost();
            var view = host.View;
            var editor = host.Editor;
            var banner = (Border)view.FindName("ExternalBanner")!;

            InvokeNonPublic(view, "LoadFile", path, null);
            SetField(view, "_loading", true);
            editor.Text = "# T\nv2";
            SetField(view, "_loading", false);
            Assert.True((bool)InvokeNonPublic(view, "WriteTo", path)!);
            Assert.True(GetField<long>(view, "_suppressWatchUntil") > Environment.TickCount64);
            // 只验证事件处理逻辑本身：停掉真实监听器、把抑制窗缩短，不依赖真实 FSW 时序也不等满 1.5 秒
            GetField<FileSystemWatcher?>(view, "_watcher")!.EnableRaisingEvents = false;
            SetField(view, "_suppressWatchUntil", Environment.TickCount64 + 150);

            // 同步客户端在抑制窗内把远端新版本写回，watcher 事件落在抑制窗内
            File.WriteAllText(path, "# T\nremote v3", MdFileIo.Utf8NoBom);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));
            InvokeNonPublic(view, "OnWatcherEvent", null,
                new FileSystemEventArgs(WatcherChangeTypes.Changed, sb.DataDir, Path.GetFileName(path)));
            Assert.NotEqual(Visibility.Visible, banner.Visibility); // 窗内不弹

            // 窗口过期后补做一次外部修改检查 → 横幅出现
            WaitFor(() => banner.Visibility == Visibility.Visible);
            Assert.Equal(Visibility.Visible, banner.Visibility);
            Assert.Equal(Loc.Get("Md.ExternalModified"), ((TextBlock)view.FindName("ExternalBannerMsgTb")!).Text);
        });
    }

    // ---------- 修复项 6：恢复确认框打开期间并发加载了别的文档，点「恢复」会覆盖刚加载的文档 ----------

    [Fact]
    public void RecoverDraft_DoesNotOverwriteDocumentLoadedWhilePromptWasOpen()
    {
        using var sb = new SandboxScope();
        var aPath = sb.PathInData("a.md");
        var bPath = sb.PathInData("b.md");
        File.WriteAllText(aPath, "disk A", MdFileIo.Utf8NoBom);
        File.WriteAllText(bPath, "disk B", MdFileIo.Utf8NoBom);
        MdDraftStore.Save(aPath, MdFileIo.Utf8NoBom, "unsaved A edits");

        WpfStaHost.Run(() =>
        {
            using var host = new MdViewHost(needDialog: true);
            var view = host.View;
            var editor = host.Editor;

            // 空视图弹出草稿恢复确认
            var recoverTask = view.RecoverPendingDraftAsync(promptConfirm: true);
            WaitFor(() => ThemeDialog.IsOpen);
            Assert.True(ThemeDialog.IsOpen);

            // 确认框打开期间，IPC / 拖拽等程序化打开加载了另一份文档（非脏 → 同步完成）
            var openTask = view.OpenExternalAsync(bPath);
            WaitFor(() => openTask.IsCompleted);
            Assert.True(openTask.GetAwaiter().GetResult());
            Assert.Equal("disk B", editor.Text);

            // 用户点「恢复草稿」：不得用草稿覆盖刚加载的文档
            ClickDialogButton(host.Root, Loc.Get("Md.RecoverBtn"));
            WaitFor(() => recoverTask.IsCompleted);
            Assert.False(recoverTask.GetAwaiter().GetResult());
            Assert.Equal("disk B", editor.Text);
            Assert.Equal(bPath, GetField<string?>(view, "_file"));
            Assert.False(view.IsDirty);
        });
    }

    // ---------- 修复项 7：RefreshLocale 排队的 UpdateWindowTitle 在切页后覆写窗口标题 ----------

    [Fact]
    public void QueuedUpdateWindowTitle_DoesNotOverwriteTitleAfterViewHidden()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("t.md");
        File.WriteAllText(path, "hello", MdFileIo.Utf8NoBom);
        var fileTitle = Path.GetFileName(path) + " · " + Loc.Get("AppTitle");

        WpfStaHost.Run(() =>
        {
            using var host = new MdViewHost();
            var view = host.View;
            InvokeNonPublic(view, "LoadFile", path, null);
            Assert.Equal(fileTitle, host.Win.Title);

            // Md 页可见时触发 RefreshLocale（排队一个 Background 优先级的 UpdateWindowTitle），
            // 同一 Dispatcher 周期内用户切到待办页：MainWindow.SwitchTool 把标题复位为 AppTitle
            view.RefreshLocale();
            view.Visibility = Visibility.Collapsed;
            host.Win.Title = Loc.Get("AppTitle");
            WpfStaHost.Pump();
            WpfStaHost.Pump();
            Assert.False(view.IsVisible);
            // 排队的回调执行时视图已不可见：不得把文件名写回标题
            Assert.Equal(Loc.Get("AppTitle"), host.Win.Title);

            // 切回笔记页：标题恢复为文件名
            view.Visibility = Visibility.Visible;
            WpfStaHost.Pump();
            Assert.Equal(fileTitle, host.Win.Title);
        });
    }

    // ---------- 修复项 8：贴图插入用整体 Editor.Text 赋值「会丢失撤销栈」——实测未复现，本用例固化现有行为 ----------
    // .NET 9 WPF 的 TextBox 对程序化 Text 赋值同样记录撤销单元（清空撤销栈是 WinForms 的语义）：
    // 现有实现贴图后 CanUndo 为 true、Ctrl+Z 回到插入前，滚动位置也保持。

    [Fact]
    public void PasteImage_InsertionKeepsUndoStack_AndReplacesSelection()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            using var host = new MdViewHost();
            var view = host.View;
            var editor = host.Editor;
            SetField(view, "_loading", true);
            editor.Text = "before  after";
            SetField(view, "_loading", false);
            editor.Select(8, 5); // 选中 "after"

            // 往剪贴板放一张非空白位图（模拟截图），走真实的贴图路径
            var pixels = new byte[4 * 4 * 3];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i % 200 + 1);
            var bmp = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgr24, null, pixels, 4 * 3);
            try
            {
                Clipboard.SetImage(bmp);
                Assert.True((bool)InvokeNonPublic(view, "TryHandleClipboardImagePaste")!);

                // 选中的 "after" 被图片引用替换（"before" 后保留原来的两个空格）
                Assert.StartsWith("before  ![", editor.Text);
                Assert.Contains("](assets/", editor.Text);
                Assert.EndsWith(".png)\n", editor.Text);
                Assert.True(view.IsDirty);

                // 与普通文本粘贴一样可撤销：Ctrl+Z 回到插入前
                Assert.True(editor.CanUndo);
                editor.Undo();
                Assert.Equal("before  after", editor.Text);
            }
            finally
            {
                try { Clipboard.Clear(); } catch { }
            }
        });
    }

    // ---------- 修复项 9：FlushDraft 不检查 _discardUnsavedDraft / _leaveDraftOnDisk，把用户已放弃的内容重新写成草稿 ----------

    [Fact]
    public void FlushDraft_SkipsDiscardedOrLeaveOnDiskDrafts_LikeHostWindowClosed()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            using var host = new MdViewHost(needDialog: true);
            var view = host.View;
            var editor = host.Editor;
            editor.Text = "discarded content";
            Assert.True(view.IsDirty);

            // 未保存确认里选「不保存」：草稿被清、_discardUnsavedDraft 置位（随后的 LoadFile 失败时视图仍是脏 + 已放弃）
            var discardTask = view.ConfirmDiscardAsync();
            WaitFor(() => ThemeDialog.IsOpen);
            ClickDialogButton(host.Root, Loc.Get("DontSave"));
            WaitFor(() => discardTask.IsCompleted);
            Assert.True(discardTask.GetAwaiter().GetResult());
            Assert.True(view.IsDirty);
            Assert.False(File.Exists(DraftFile));
            Assert.True(GetField<bool>(view, "_discardUnsavedDraft"));

            // 关机 / 注销 / 失活 / 定时器：都不得把用户已放弃的内容重新写回草稿
            view.FlushDraft();
            InvokeNonPublic(view, "SaveDraftNow");
            Assert.False(File.Exists(DraftFile));

            // 导入备份后要求关闭时保留磁盘上的草稿：同样不覆盖它
            MdDraftStore.Save(sb.PathInData("x.md"), MdFileIo.Utf8NoBom, "restored draft on disk");
            var before = File.ReadAllText(DraftFile);
            view.LeaveDraftOnDiskAtClose();
            view.FlushDraft();
            InvokeNonPublic(view, "SaveDraftNow");
            Assert.Equal(before, File.ReadAllText(DraftFile));
        });
    }

    // ---------- 修复项 10：文件夹索引部分失败（有目录读不了）时状态栏没有任何提示 ----------

    [Fact]
    public void FolderIndex_PartialEnumerationFailure_ShowsHintInStatusBar()
    {
        using var sb = new SandboxScope();
        var root = sb.PathInData("notes");
        Directory.CreateDirectory(Path.Combine(root, "locked"));
        File.WriteAllText(Path.Combine(root, "keep.md"), "keepme visible", MdFileIo.Utf8NoBom);

        // 注入：locked 子目录的文件枚举抛错（用完在 finally 里复位，静态钩子不跨测试泄漏）
        MdFolderIndex.EnumerateFilesOverride = dir =>
        {
            if (string.Equals(Path.GetFileName(dir), "locked", StringComparison.OrdinalIgnoreCase))
                return ThrowOnRead();
            return Directory.EnumerateFiles(dir);
        };
        try
        {
            WpfStaHost.Run(() =>
            {
                using var host = new MdViewHost();
                var view = host.View;
                var status = (TextBlock)view.FindName("FolderSearchStatusTb")!;
                var indexTask = (Task)InvokeNonPublic(view, "IndexFolderAsync", root, false, false)!;
                WaitFor(() => indexTask.IsCompleted);
                indexTask.GetAwaiter().GetResult();

                // 有文档索引成功（DocumentCount > 0）但也有目录读不了：状态栏要带上提示，不能显示成完全正常
                var index = GetField<MdFolderIndex>(view, "_folderIndex");
                Assert.Equal(1, index.DocumentCount);
                Assert.True(index.HadEnumerationErrors);
                Assert.StartsWith(Loc.F("Md.IndexStatsFmt", 1, 0), status.Text);
                Assert.Contains(Loc.Get("Md.IndexPartialHint"), status.Text);
            });
        }
        finally
        {
            MdFolderIndex.EnumerateFilesOverride = null;
            MdFolderIndex.EnumerateDirectoriesOverride = null;
        }

        static IEnumerable<string> ThrowOnRead()
        {
            yield return "skipped.md";
            throw new UnauthorizedAccessException("denied");
        }
    }

    // ---------- 修复项 11：预览内相对链接的基目录没有接到当前文档所在目录 ----------

    [Fact]
    public void PreviewLinks_FollowDocumentDirectory_OnLoadSaveAsAndNew()
    {
        using var sb = new SandboxScope();
        var docDir = sb.PathInData("notes");
        var otherDir = sb.PathInData("other");
        Directory.CreateDirectory(docDir);
        Directory.CreateDirectory(otherDir);
        File.WriteAllText(Path.Combine(docDir, "note.txt"), "hello", MdFileIo.Utf8NoBom);
        Directory.CreateDirectory(MdDraftStore.DraftDir);
        File.WriteAllText(Path.Combine(MdDraftStore.DraftDir, "linked.txt"), "draft sibling", MdFileIo.Utf8NoBom);
        var docPath = Path.Combine(docDir, "doc.md");
        File.WriteAllText(docPath, "[doc](note.txt)", MdFileIo.Utf8NoBom);

        WpfStaHost.Run(() =>
        {
            using var host = new MdViewHost();
            var view = host.View;
            var editor = host.Editor;
            var previewList = (ItemsControl)view.FindName("PreviewList")!;
            Hyperlink[] Links() =>
                FindVisualChildren<TextBlock>(previewList).SelectMany(tb => tb.Inlines.OfType<Hyperlink>()).ToArray();
            string PlainText() => string.Join("\n", FindVisualChildren<TextBlock>(previewList).Select(GetText));

            // 加载：相对链接按文档所在目录解析，note.txt 存在 → 可点击
            InvokeNonPublic(view, "LoadFile", docPath, null);
            InvokeNonPublic(view, "EnterPreviewMode");
            WpfStaHost.Pump();
            var link = Assert.Single(Links());
            Assert.Equal(new Uri(Path.Combine(docDir, "note.txt"), UriKind.Absolute), link.NavigateUri);

            // 另存到别的目录：预览随即按新目录解析，那里没有 note.txt → 降级为纯文本
            var newPath = Path.Combine(otherDir, "doc.md");
            Assert.True((bool)InvokeNonPublic(view, "WriteTo", newPath)!);
            WpfStaHost.Pump();
            Assert.Empty(Links());
            Assert.Contains("[doc](note.txt)", PlainText());

            // 新建未命名文档：基目录改用草稿目录，与贴图 / 图片解析同口径
            InvokeNonPublic(view, "NewBtn_Click", view.FindName("NewBtn"), new RoutedEventArgs());
            Assert.Null(GetField<string?>(view, "_file"));
            SetField(view, "_loading", true);
            editor.Text = "[x](linked.txt)";
            SetField(view, "_loading", false);
            InvokeNonPublic(view, "EnterPreviewMode");
            WpfStaHost.Pump();
            link = Assert.Single(Links());
            Assert.Equal(new Uri(Path.Combine(MdDraftStore.DraftDir, "linked.txt"), UriKind.Absolute), link.NavigateUri);
        });
    }

    // ---------- 11B：预览查找的纯文本口径必须与渲染使用同一基目录（可点击链接只算链接文字） ----------

    [Fact]
    public void PreviewFind_WithClickableRelativeLink_HighlightsRenderedLinkText()
    {
        using var sb = new SandboxScope();
        var docDir = sb.PathInData("notes");
        Directory.CreateDirectory(docDir);
        File.WriteAllText(Path.Combine(docDir, "note.txt"), "hello", MdFileIo.Utf8NoBom);
        var path = Path.Combine(docDir, "doc.md");
        File.WriteAllText(path, "[doc](note.txt) then target", MdFileIo.Utf8NoBom);

        WpfStaHost.Run(() =>
        {
            using var host = new MdViewHost();
            var view = host.View;
            InvokeNonPublic(view, "LoadFile", path, null);
            InvokeNonPublic(view, "EnterPreviewMode");
            WpfStaHost.Pump();
            var findBox = (TextBox)view.FindName("FindBox")!;
            var findCount = (TextBlock)view.FindName("FindCount")!;

            // 渲染文本是 "doc then target"：按同一口径算出的偏移 9 要高亮到 "target"，
            // 而不是按原文 "[doc](note.txt) then target" 算出偏移 21 后落空
            findBox.Text = "target";
            Assert.Equal("1/1", findCount.Text);
            var sel = GetField<MdPreviewSelection>(view, "_selection");
            Assert.Equal(9, GetField<int>(sel, "_findStart"));
            Assert.Equal("target".Length, GetField<int>(sel, "_findLength"));
            var findTb = GetField<TextBlock?>(sel, "_findTb");
            Assert.NotNull(findTb);
            Assert.Contains("doc then target", InlineText(findTb!));
        });
    }

    // ---------- 修复项 12：draft.json 的 FilePath 零校验可绑到任意已存在文件，恢复确认框不显示将关联的文件 ----------

    [Fact]
    public void RestoreDraft_RejectsNonNoteFilePath_AndPromptShowsLinkedFile()
    {
        using var sb = new SandboxScope();
        var docxPath = sb.PathInData("important.docx");
        File.WriteAllText(docxPath, "original docx bytes");
        // 恶意备份里的草稿：FilePath 指向一个已存在、但不是笔记的文件
        MdDraftStore.Save(docxPath, MdFileIo.Utf8NoBom, "attacker content");

        WpfStaHost.Run(() =>
        {
            using var host = new MdViewHost(needDialog: true);
            var view = host.View;
            var editor = host.Editor;

            // 启动提示「恢复」路径（promptConfirm: false）：内容照常恢复，但不绑到 .docx
            Assert.True(view.RecoverPendingDraftAsync(promptConfirm: false).GetAwaiter().GetResult());
            Assert.Equal("attacker content", editor.Text);
            Assert.Null(GetField<string?>(view, "_file"));
            Assert.True(view.IsDirty);
        });
        Assert.Equal("original docx bytes", File.ReadAllText(docxPath));

        // 合法的 .md 路径：恢复确认框正文显示将关联的文件路径，恢复后重新关联到它
        var mdPath = sb.PathInData("note.md");
        File.WriteAllText(mdPath, "disk text", MdFileIo.Utf8NoBom);
        MdDraftStore.Save(mdPath, MdFileIo.Utf8NoBom, "unsaved edits");

        WpfStaHost.Run(() =>
        {
            using var host = new MdViewHost(needDialog: true);
            var view = host.View;
            var task = view.RecoverPendingDraftAsync(promptConfirm: true);
            WaitFor(() => ThemeDialog.IsOpen);
            Assert.True(ThemeDialog.IsOpen);
            Assert.Contains(Loc.F("Md.RecoverLinkFileFmt", mdPath), GetDialogMessage(host.Root));
            ClickDialogButton(host.Root, Loc.Get("Md.RecoverBtn"));
            WaitFor(() => task.IsCompleted);
            Assert.True(task.GetAwaiter().GetResult());
            Assert.Equal(mdPath, GetField<string?>(view, "_file"));
        });
    }

    static string InlineText(TextBlock tb) => string.Concat(tb.Inlines.Select(InlineTextOf));

    static string InlineTextOf(Inline inline) => inline switch
    {
        Run r => r.Text,
        LineBreak => "\n",
        Span s => string.Concat(s.Inlines.Select(InlineTextOf)),
        _ => "",
    };
}

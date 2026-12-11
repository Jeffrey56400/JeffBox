using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using Clipboard = System.Windows.Clipboard;
using Cursors = System.Windows.Input.Cursors;
using DataFormats = System.Windows.DataFormats;
using DataObject = System.Windows.DataObject;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using MouseButton = System.Windows.Input.MouseButton;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using TextBox = System.Windows.Controls.TextBox;

namespace JeffBox.Tests;

/// <summary>
/// v1.2 Markdown 引擎、笔记服务与视图缺陷修复及交互升级回归测试：
/// 覆盖 BUG-C01 / H04 / H05 / H06 / H10 / H15 / M08 / M11a / M12 / M16 / M17 / M18 / M19 / M20 / M21
/// 以及 v1.2 预览交互式任务复选框联动回写（保留 Undo）与代码块悬停复制。
/// </summary>
public class V12MdUpgradeAndFixTests
{
    const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;

    static object? InvokeNonPublic(object target, string name, params object?[] args)
    {
        var candidates = target.GetType()
            .GetMethods(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.Name == name)
            .ToList();
        var method = candidates.Count == 1
            ? candidates[0]
            : candidates.First(m => m.GetParameters().Length == args.Length);
        return method.Invoke(target, args);
    }

    static T GetField<T>(object target, string name) =>
        (T)target.GetType().GetField(name, PrivateInstance)!.GetValue(target)!;

    static void SetField(object target, string name, object? value) =>
        target.GetType().GetField(name, PrivateInstance)!.SetValue(target, value);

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

    static byte[] CreatePngBytes(int w, int h, byte fill = 80)
    {
        var pixels = new byte[w * h * 3];
        Array.Fill(pixels, fill);
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, pixels, w * 3);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    static void WaitFor(Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            WpfStaHost.Pump();
    }

    sealed class MdViewHost : IDisposable
    {
        public MdToolView View { get; }
        public Window Win { get; }
        public Grid Root { get; } = new();
        Window? _prevMain;

        public MdViewHost(bool needDialog = false, double width = 920, double height = 640)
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
        public ItemsControl PreviewList => (ItemsControl)View.FindName("PreviewList")!;

        public void Dispose()
        {
            while (ThemeDialog.TryHandleEscape()) { }
            WpfStaHost.Pump();
            if (_prevMain != null || ReferenceEquals(Application.Current.MainWindow, Win))
                Application.Current.MainWindow = _prevMain;
            Win.Close();
            WpfStaHost.Pump();
        }
    }

    // ---------- BUG-C01：相对链接安全扩展名白名单、URL 解码/#fragment/?query 剥离、UNC 防卡顿与应用内打开 ----------

    [Fact]
    public void SafeNavigateUri_EnforcesAllowlist_DecodesFragmentsAndSpaces_AndSkipsUncBlocking()
    {
        using var sb = new SandboxScope();
        var docDir = sb.PathInData("notes");
        Directory.CreateDirectory(Path.Combine(docDir, "assets"));

        var safeNote = Path.Combine(docDir, "my note.md");
        var csharpNote = Path.Combine(docDir, "C# 指南.md");
        var safeImg = Path.Combine(docDir, "assets", "image (1).png");
        File.WriteAllText(safeNote, "# Note");
        File.WriteAllText(csharpNote, "# CSharp");
        File.WriteAllBytes(safeImg, CreatePngBytes(4, 4));

        var dangerousExts = new[] { ".exe", ".bat", ".cmd", ".hta", ".lnk", ".ps1", ".vbs", ".js", ".msi" };
        foreach (var ext in dangerousExts)
            File.WriteAllText(Path.Combine(docDir, "payload" + ext), "echo pwned");

        // 所有可执行/脚本扩展名（含伪造 #fragment / ?query 绕过尝试）一律拒绝
        foreach (var ext in dangerousExts)
        {
            Assert.False(MarkdownLite.TryGetSafeNavigateUri("payload" + ext, docDir, out _), $"must block {ext}");
            Assert.False(MarkdownLite.TryGetSafeNavigateUri("payload" + ext + "#.md", docDir, out _), $"must block {ext}#.md");
            Assert.False(MarkdownLite.TryGetSafeNavigateUri("payload" + ext + "?.md", docDir, out _), $"must block {ext}?.md");
        }

        // URL 编码越界与控制字符注入一律拒绝
        Assert.False(MarkdownLite.TryGetSafeNavigateUri("%2e%2e%2foutside.md", docDir, out _));
        Assert.False(MarkdownLite.TryGetSafeNavigateUri("my%00note.md", docDir, out _));

        // 合法含 %20、?query、#fragment、字面 C# 与平衡括号的本地文档/图片正常解析
        Assert.True(MarkdownLite.TryGetSafeNavigateUri("my%20note.md#intro", docDir, out var noteUri));
        Assert.Equal(new Uri(safeNote, UriKind.Absolute), noteUri);

        Assert.True(MarkdownLite.TryGetSafeNavigateUri("my%20note.md?tab=2#sec", docDir, out var queryUri));
        Assert.Equal(new Uri(safeNote, UriKind.Absolute), queryUri);

        Assert.True(MarkdownLite.TryGetSafeNavigateUri("C#%20指南.md", docDir, out var csUri));
        Assert.Equal(new Uri(csharpNote, UriKind.Absolute), csUri);

        Assert.True(MarkdownLite.TryGetSafeNavigateUri("assets/image%20(1).png", docDir, out var imgUri));
        Assert.Equal(new Uri(safeImg, UriKind.Absolute), imgUri);

        // 离线 UNC 基目录绝不在 UI 线程同步阻塞调用 File.Exists
        var sw = Stopwatch.StartNew();
        Assert.False(MarkdownLite.TryGetSafeNavigateUri("my%20note.md", @"\\192.0.2.1\offline-share\notes", out _));
        Assert.True(sw.ElapsedMilliseconds < 500, $"UNC link check blocked for {sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void MdToolView_ClickingRelativeMarkdownLink_OpensTargetDirectlyInView()
    {
        using var sb = new SandboxScope();
        var docDir = sb.PathInData("notes");
        Directory.CreateDirectory(docDir);
        var indexMd = Path.Combine(docDir, "index.md");
        var targetMd = Path.Combine(docDir, "sub guide.md");
        File.WriteAllText(indexMd, "前往 [子指南](sub%20guide.md#section-1)", MdFileIo.Utf8NoBom);
        File.WriteAllText(targetMd, "# 子指南正文", MdFileIo.Utf8NoBom);

        WpfStaHost.Run(() =>
        {
            using var host = new MdViewHost();
            InvokeNonPublic(host.View, "LoadFile", indexMd, null);
            InvokeNonPublic(host.View, "EnterPreviewMode");
            WpfStaHost.Pump();

            var link = FindVisualChildren<TextBlock>(host.PreviewList)
                .SelectMany(tb => tb.Inlines.OfType<Hyperlink>())
                .Single();
            Assert.Equal(new Uri(targetMd, UriKind.Absolute), link.NavigateUri);

            link.RaiseEvent(new RequestNavigateEventArgs(link.NavigateUri, null)
            {
                RoutedEvent = Hyperlink.RequestNavigateEvent,
                Source = link,
            });
            WaitFor(() => string.Equals(GetField<string?>(host.View, "_file"), targetMd, StringComparison.OrdinalIgnoreCase));
            Assert.Equal("# 子指南正文", host.Editor.Text);
        });
    }

    // ---------- BUG-H04 & BUG-M12：孤儿图片扫描的特殊文件名引用识别、点开头文档目录与子树未保存文档保护 ----------

    [Fact]
    public void AssetCleaner_ProtectsParens_LiteralHash_TabTitle_UnquotedHtml_DotFolders_AndSubtreeUnsavedDocs()
    {
        using var sb = new SandboxScope();
        var docDir = sb.PathInData("vault");
        var assetsDir = Path.Combine(docDir, "assets");
        var obsidianDir = Path.Combine(docDir, ".obsidian-notes");
        var gitDir = Path.Combine(docDir, ".git");
        var nestedDir = Path.Combine(docDir, "2026", "q4");
        Directory.CreateDirectory(assetsDir);
        Directory.CreateDirectory(obsidianDir);
        Directory.CreateDirectory(gitDir);
        Directory.CreateDirectory(nestedDir);

        var imgParen = Path.Combine(assetsDir, "image (1).png");
        var imgCSharp = Path.Combine(assetsDir, "C# 架构.png");
        var imgNestedAlt = Path.Combine(assetsDir, "架构 1.png");
        var imgTabTitle = Path.Combine(assetsDir, "tab pic.png");
        var imgUnquoted = Path.Combine(assetsDir, "html raw.png");
        var imgDotFolder = Path.Combine(assetsDir, "from-dot-folder.png");
        var imgUnsavedSub = Path.Combine(assetsDir, "from-unsaved-sub.png");
        var imgGitOnly = Path.Combine(assetsDir, "only-in-git.png");

        foreach (var p in new[] { imgParen, imgCSharp, imgNestedAlt, imgTabTitle, imgUnquoted, imgDotFolder, imgUnsavedSub, imgGitOnly })
            File.WriteAllBytes(p, CreatePngBytes(4, 4));

        var rootDoc = Path.Combine(docDir, "main.md");
        File.WriteAllText(rootDoc,
            "完成率 100% 记录\n" +
            "![p](assets/image%20(1).png)\n" +
            "![cs](assets/C#%20架构.png)\n" +
            "![图[1]](assets/架构%201.png)\n" +
            "![t](assets/tab%20pic.png\t\"Tab标题\")\n" +
            "<img src=assets/html%20raw.png>\n",
            MdFileIo.Utf8NoBom);

        // .obsidian-notes 等非 VCS 点目录应被扫描，而 .git 目录应被排除
        File.WriteAllText(Path.Combine(obsidianDir, "note.md"), "![d](../assets/from-dot-folder.png)", MdFileIo.Utf8NoBom);
        File.WriteAllText(Path.Combine(gitDir, " description.md"), "![g](../assets/only-in-git.png)", MdFileIo.Utf8NoBom);

        // 尚未落盘的子树新文档也应纳入保护
        var unsavedSubPath = Path.Combine(nestedDir, "draft-new.md");
        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [unsavedSubPath] = "![u](../../assets/from-unsaved-sub.png)",
        };

        var scan = MdAssetCleaner.FindOrphanImages(docDir, overrides);
        Assert.False(scan.HadReadErrors);
        Assert.DoesNotContain(imgParen, scan.OrphanFiles);
        Assert.DoesNotContain(imgCSharp, scan.OrphanFiles);
        Assert.DoesNotContain(imgNestedAlt, scan.OrphanFiles);
        Assert.DoesNotContain(imgTabTitle, scan.OrphanFiles);
        Assert.DoesNotContain(imgUnquoted, scan.OrphanFiles);
        Assert.DoesNotContain(imgDotFolder, scan.OrphanFiles);
        Assert.DoesNotContain(imgUnsavedSub, scan.OrphanFiles);
        Assert.Equal(imgGitOnly, Assert.Single(scan.OrphanFiles));
    }

    // ---------- BUG-H05：MoveToRecycleBin 必须携带 FOF_WANTNUKEWARNING 且拒绝无回收站卷静默物理销毁 ----------

    [Fact]
    public void MoveToRecycleBin_IncludesWantNukeWarning_AndNeverSuppressesConfirmOnNonRecycleVolumes()
    {
        ushort fixedFlags = MdAssetCleaner.BuildRecycleOperationFlags(allFixedRecycleCapable: true);
        Assert.NotEqual(0, fixedFlags & MdAssetCleaner.FOF_ALLOWUNDO);
        Assert.NotEqual(0, fixedFlags & MdAssetCleaner.FOF_WANTNUKEWARNING);

        ushort nonRecycleFlags = MdAssetCleaner.BuildRecycleOperationFlags(allFixedRecycleCapable: false);
        Assert.NotEqual(0, nonRecycleFlags & MdAssetCleaner.FOF_ALLOWUNDO);
        Assert.NotEqual(0, nonRecycleFlags & MdAssetCleaner.FOF_WANTNUKEWARNING);
        Assert.Equal(0, nonRecycleFlags & MdAssetCleaner.FOF_NOCONFIRMATION);
        Assert.Equal(0, nonRecycleFlags & MdAssetCleaner.FOF_SILENT);

        Assert.False(MdAssetCleaner.IsVolumeRecycleCapable(@"\\server\share\assets\a.png"));

        using var sb = new SandboxScope();
        var f = sb.PathInData("test-recycle.png");
        File.WriteAllBytes(f, [1, 2, 3]);
        ushort capturedFlags = 0;
        MdAssetCleaner.ShFileOpOverride = (_, _, flags) =>
        {
            capturedFlags = flags;
            return (0, false);
        };
        try
        {
            var res = MdAssetCleaner.MoveToRecycleBin([f]);
            Assert.Equal(1, res.MovedCount);
            Assert.NotEqual(0, capturedFlags & MdAssetCleaner.FOF_WANTNUKEWARNING);
        }
        finally
        {
            MdAssetCleaner.ShFileOpOverride = null;
        }
    }

    // ---------- BUG-H06：入口根目录自身为 junction/symlink 时绝不穿透越界枚举 ----------

    [Fact]
    public async Task EntryRootJunction_IsSkippedByFsWalk_OrphanScan_FolderIndex_AndBatchExport()
    {
        using var sb = new SandboxScope();
        var externalAssets = sb.PathInData("shared-gallery");
        Directory.CreateDirectory(externalAssets);
        var externalImg = Path.Combine(externalAssets, "shared.png");
        var externalMd = Path.Combine(externalAssets, "shared.md");
        File.WriteAllBytes(externalImg, CreatePngBytes(4, 4));
        File.WriteAllText(externalMd, "# Shared Doc", MdFileIo.Utf8NoBom);

        var noteDir = sb.PathInData("note-dir");
        Directory.CreateDirectory(noteDir);
        File.WriteAllText(Path.Combine(noteDir, "doc.md"), "# Local doc without image ref", MdFileIo.Utf8NoBom);

        var linkedAssets = Path.Combine(noteDir, "assets");
        Fix1130PersistenceTests.CreateJunctionWithTimeout(linkedAssets, externalAssets);

        // 1) FsWalk 入口根为 junction：直接跳过，返回空序列
        Assert.Empty(FsWalk.EnumerateFiles(linkedAssets));

        // 2) MdAssetCleaner：assets/ 本身为指向外部图库的 junction 时绝不把外部图片判为孤儿
        var scan = MdAssetCleaner.FindOrphanImages(noteDir);
        Assert.False(scan.HadReadErrors);
        Assert.Empty(scan.OrphanFiles);

        // 3) MdFolderIndex：根目录自身为 junction 时不穿透索引
        var idx = new MdFolderIndex();
        Assert.Equal(0, await idx.BuildOrRefreshAsync(linkedAssets));
        Assert.Equal(0, idx.DocumentCount);

        // 4) MdExport.BatchExportFolderAsync：源根目录自身为 junction 时不穿透导出
        var outDir = sb.PathInData("batch-out");
        var exportRes = await MdExport.BatchExportFolderAsync(linkedAssets, outDir, darkTheme: false);
        Assert.Equal(0, exportRes.Succeeded);

        // 5) FsWalk IgnoreInaccessible 对并发消失的子目录捕获 DirectoryNotFoundException
        FsWalk.EnumerateDirectoriesOverride = dir =>
            string.Equals(Path.GetFileName(dir), "vanished", StringComparison.OrdinalIgnoreCase)
                ? throw new DirectoryNotFoundException("gone")
                : Directory.GetDirectories(dir);
        try
        {
            Directory.CreateDirectory(Path.Combine(noteDir, "vanished"));
            var walked = FsWalk.EnumerateFiles(noteDir, new FsWalkOptions { IgnoreInaccessible = true }).ToList();
            Assert.Single(walked);
        }
        finally
        {
            FsWalk.EnumerateDirectoriesOverride = null;
        }
    }

    // ---------- BUG-H10 & BUG-M19：跨文档全文检索英文/数字前缀子串命中与取消代际隔离 ----------

    [Fact]
    public async Task FolderIndex_FindsAsciiPrefixAndSubstrings_AndCancelledBuildNeverWipesNewFolder()
    {
        using var sb = new SandboxScope();
        var dirA = sb.PathInData("dirA");
        var dirB = sb.PathInData("dirB");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);

        File.WriteAllText(Path.Combine(dirA, "code.md"), "# JeffBox\nMethod ReadSmart version 20261211", MdFileIo.Utf8NoBom);
        File.WriteAllText(Path.Combine(dirB, "target.md"), "# FreshFolder\nUniqueBetaToken content", MdFileIo.Utf8NoBom);

        var index = new MdFolderIndex();
        Assert.Equal(1, await index.BuildOrRefreshAsync(dirA));

        // >= 2 字符英文/数字前缀、词中子串、词尾后缀均能命中
        Assert.Single(index.Search("Je"));
        Assert.Single(index.Search("Jeff"));
        Assert.Single(index.Search("Box"));
        Assert.Single(index.Search("Smart"));
        Assert.Single(index.Search("2026"));
        Assert.Single(index.Search("1211"));

        // 模拟慢速旧构建 A 在新构建 B 完成后才结束枚举/尝试提交：旧代际绝不能清空或覆盖 dirB 的索引
        using var slowGate = new ManualResetEventSlim(false);
        using var enteredA = new ManualResetEventSlim(false);
        MdFolderIndex.EnumerateFilesOverride = dir =>
        {
            if (string.Equals(dir, Path.GetFullPath(dirA).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                enteredA.Set();
                slowGate.Wait(TimeSpan.FromSeconds(5));
            }
            return Directory.EnumerateFiles(dir);
        };
        try
        {
            using var ctsA = new CancellationTokenSource();
            var taskA = index.BuildOrRefreshAsync(dirA, ctsA.Token);
            Assert.True(enteredA.Wait(TimeSpan.FromSeconds(3)));

            // 用户立即切到 dirB 并完成构建
            Assert.Equal(1, await index.BuildOrRefreshAsync(dirB));
            long expectedBytes = index.TotalBytes;
            Assert.True(expectedBytes > 0);

            // 放行旧任务 A（不取消也不应提交，取消同样不应污染状态）
            slowGate.Set();
            await taskA;

            Assert.Equal(Path.GetFullPath(dirB).TrimEnd('\\', '/'), index.CurrentFolder);
            Assert.Equal(1, index.DocumentCount);
            Assert.Equal(expectedBytes, index.TotalBytes);
            Assert.Single(index.Search("UniqueBeta"));
            Assert.Empty(index.Search("ReadSmart"));
        }
        finally
        {
            slowGate.Set();
            MdFolderIndex.EnumerateFilesOverride = null;
        }
    }

    static DragEventArgs CreateDragArgs(
        DataObject data,
        DragDropEffects allowedEffects,
        DependencyObject target,
        RoutedEvent routedEvent)
    {
        var args = (DragEventArgs)Activator.CreateInstance(
            typeof(DragEventArgs),
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null,
            [data, DragDropKeyStates.LeftMouseButton, allowedEffects, target, new Point(10, 10)],
            null)!;
        args.RoutedEvent = routedEvent;
        return args;
    }

    // ---------- BUG-H15、BUG-M08、BUG-M11a：编辑态文件拖放、单字符向后查找与外部重载防重入 ----------

    [Fact]
    public void MdToolView_EditModePreviewDragDrop_OpensRealNote_AndRejectsDirectoryNamedMd()
    {
        using var sb = new SandboxScope();
        var realNote = sb.PathInData("dropped.md");
        var fakeDirMd = sb.PathInData("folder.md");
        var pngFile = sb.PathInData("image.png");
        File.WriteAllText(realNote, "# Dropped Content", MdFileIo.Utf8NoBom);
        Directory.CreateDirectory(fakeDirMd);
        File.WriteAllBytes(pngFile, CreatePngBytes(4, 4));

        WpfStaHost.Run(() =>
        {
            using var host = new MdViewHost();
            InvokeNonPublic(host.View, "EnterEditModeCore", false);
            WpfStaHost.Pump();

            // 1) 名为 folder.md 的文件夹与 .png 非笔记文件：Effects 必须置为 None
            foreach (var invalid in new[] { fakeDirMd, pngFile })
            {
                var badData = new DataObject(DataFormats.FileDrop, new[] { invalid });
                var overBad = CreateDragArgs(badData, DragDropEffects.Copy, host.Editor, UIElement.PreviewDragOverEvent);
                host.Editor.RaiseEvent(overBad);
                Assert.True(overBad.Handled);
                Assert.Equal(DragDropEffects.None, overBad.Effects);
            }

            // 2) 真实 .md 文件拖到编辑模式下的 Editor 上：PreviewDragOver 拦截为 Copy，PreviewDrop 直接加载打开
            var goodData = new DataObject(DataFormats.FileDrop, new[] { realNote });
            var overGood = CreateDragArgs(goodData, DragDropEffects.Copy, host.Editor, UIElement.PreviewDragOverEvent);
            host.Editor.RaiseEvent(overGood);
            Assert.True(overGood.Handled);
            Assert.Equal(DragDropEffects.Copy, overGood.Effects);

            var dropGood = CreateDragArgs(goodData, DragDropEffects.Copy, host.Editor, UIElement.PreviewDropEvent);
            host.Editor.RaiseEvent(dropGood);
            WpfStaHost.Pump();

            Assert.Equal(realNote, GetField<string?>(host.View, "_file"));
            Assert.Equal("# Dropped Content", host.Editor.Text);
        });
    }

    [Fact]
    public void MdToolView_SingleCharBackwardSearch_StepsCleanlyAndWraps_AndExternalReloadSetsBusyLock()
    {
        using var sb = new SandboxScope();
        var fileA = sb.PathInData("a.md");
        var fileB = sb.PathInData("b.md");
        File.WriteAllText(fileA, "# A\n# B\n# C", MdFileIo.Utf8NoBom);
        File.WriteAllText(fileB, "other doc", MdFileIo.Utf8NoBom);

        WpfStaHost.Run(() =>
        {
            using var host = new MdViewHost(needDialog: true);
            var findBox = (TextBox)host.View.FindName("FindBox")!;
            var findCount = (TextBlock)host.View.FindName("FindCount")!;

            InvokeNonPublic(host.View, "LoadFile", fileA, null);
            InvokeNonPublic(host.View, "EnterEditModeCore", false);
            WpfStaHost.Pump();

            // 单字符 '#' 共 3 处（偏移 0, 4, 8）：向后查找必须依次退回并环绕，绝不卡死在当前位置
            findBox.Text = "#";
            Assert.Equal("1/3", findCount.Text);
            Assert.Equal(0, host.Editor.SelectionStart);

            InvokeNonPublic(host.View, "FindNext", true); // 从第 1 处环绕到第 3 处
            Assert.Equal("3/3", findCount.Text);
            Assert.Equal(8, host.Editor.SelectionStart);

            InvokeNonPublic(host.View, "FindNext", true); // 从第 3 处退到第 2 处
            Assert.Equal("2/3", findCount.Text);
            Assert.Equal(4, host.Editor.SelectionStart);

            InvokeNonPublic(host.View, "FindNext", true); // 从第 2 处退到第 1 处
            Assert.Equal("1/3", findCount.Text);
            Assert.Equal(0, host.Editor.SelectionStart);

            // ExternalReloadBtn_Click 弹窗确认期间必须持有 IsFileActionBusy 锁且快照校验原文件
            host.Editor.Text = "dirty edit";
            File.WriteAllText(fileA, "disk changed", MdFileIo.Utf8NoBom);
            var reloadBtn = (Button)host.View.FindName("ExternalReloadBtn")!;
            InvokeNonPublic(host.View, "ExternalReloadBtn_Click", reloadBtn, new RoutedEventArgs());
            WaitFor(() => ThemeDialog.IsOpen);
            Assert.True(host.View.IsFileActionBusy);

            // 若确认期间 _file 已变成 fileB，点确认也不得误用 fileA 覆盖或重载 fileB
            SetField(host.View, "_file", fileB);
            SetField(host.View, "_loading", true);
            host.Editor.Text = "other doc";
            SetField(host.View, "_loading", false);

            var confirmBtn = FindVisualChildren<Button>(host.Root).Last(b => Equals(b.Content, Loc.Get("Md.Reload")));
            confirmBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(() => !host.View.IsFileActionBusy);
            Assert.Equal(fileB, GetField<string?>(host.View, "_file"));
            Assert.Equal("other doc", host.Editor.Text);
        });
    }

    // ---------- BUG-M16 & BUG-M17：CommonMark 围栏、任务缩进/空任务、平衡括号链接、H5/H6、多行公式与表格语法 ----------

    [Fact]
    public void MarkdownLite_CommonMarkFences_TaskDepth_BalancedParens_H5H6_MultilineMath_AndTableRules()
    {
        var md = """
            ```inline``` 后面紧跟说明文字
            ````markdown
            ```csharp
            var inner = 1;
            ```
            ````
            - [ ]
              + [x] 二级已完成任务
            ##### 五级标题
            ###### 六级标题
            $$
            a^2 + b^2 = c^2
            $$
            单行绝对值 |x + y| 不成表
            | 代码列 | 链接列 |
            | --- | --- |
            | `a | b` | [Wiki](https://en.wikipedia.org/wiki/C_(programming_language)) |
            """;

        var doc = MarkdownLite.Parse(md);

        // 1) 行首单行三反引号代码不吞没后续正文
        Assert.Equal(MdBlockKind.Paragraph, doc.Blocks[0].Kind);
        Assert.Equal("inline 后面紧跟说明文字", MarkdownLite.GetBlockPlainText(doc.Blocks[0]));

        // 2) 四反引号外层围栏不被内部 ```csharp / ``` 提前截断
        Assert.Equal(MdBlockKind.Code, doc.Blocks[1].Kind);
        Assert.Equal("```csharp\nvar inner = 1;\n```", doc.Blocks[1].Text);

        // 3) 空任务与带缩进的 + [x] 任务均解析为 Task 并保留缩进层级 Depth
        Assert.Equal(MdBlockKind.Task, doc.Blocks[2].Kind);
        Assert.Equal("", doc.Blocks[2].Text);
        Assert.Equal(0, doc.Blocks[2].Depth);
        Assert.Equal(0, doc.Blocks[2].IntParam);

        Assert.Equal(MdBlockKind.Task, doc.Blocks[3].Kind);
        Assert.Equal("二级已完成任务", doc.Blocks[3].Text);
        Assert.Equal(1, doc.Blocks[3].Depth);
        Assert.Equal(1, doc.Blocks[3].IntParam);

        // 4) H5 / H6 进入块模型与大纲
        Assert.Equal(2, doc.Outline.Count);
        Assert.Equal(5, doc.Outline[0].Level);
        Assert.Equal("五级标题", doc.Outline[0].Title);
        Assert.Equal(6, doc.Outline[1].Level);
        Assert.Equal("六级标题", doc.Outline[1].Title);

        // 5) 多行 $$ 公式块
        Assert.Equal(MdBlockKind.MathBlock, doc.Blocks[6].Kind);
        Assert.Equal("a^2 + b^2 = c^2", doc.Blocks[6].Text);

        // 6) 单行 |...| 保持段落；表格内反引号 `a | b` 不被拆列，单元格内带括号 URL 正常剥离渲染
        var singlePipe = MarkdownLite.Parse("|x + y|");
        Assert.Equal(MdBlockKind.Paragraph, Assert.Single(singlePipe.Blocks).Kind);

        var table = doc.Blocks[8];
        Assert.Equal(MdBlockKind.Table, table.Kind);
        Assert.Equal(2, table.IntParam);
        Assert.Equal("`a | b`", table.TableRows![1].Cells[0]);
        Assert.Equal("a | b\tWiki", MarkdownLite.GetBlockPlainText(table).Split('\n')[1]);
    }

    // ---------- BUG-M18、BUG-M20、BUG-M21：导出图片解码与批量重名消歧、UTF-32/无BOM UTF-16、图片缓存与剪贴板保护 ----------

    [Fact]
    public async Task Export_DecodesEncodedAndTitledImages_AndBatchDisambiguatesMdVsMarkdown()
    {
        using var sb = new SandboxScope();
        var srcDir = sb.PathInData("src");
        var assetsDir = Path.Combine(srcDir, "assets");
        var outDir = sb.PathInData("out");
        Directory.CreateDirectory(assetsDir);

        var spaceImg = Path.Combine(assetsDir, "my pic (1).png");
        File.WriteAllBytes(spaceImg, CreatePngBytes(6, 6));

        File.WriteAllText(Path.Combine(srcDir, "note.md"), "# From MD\n![a](assets/my%20pic%20(1).png \"标题\")", MdFileIo.Utf8NoBom);
        File.WriteAllText(Path.Combine(srcDir, "note.markdown"), "# From MARKDOWN\n![b](<assets/my pic (1).png>)", MdFileIo.Utf8NoBom);

        var res = await MdExport.BatchExportFolderAsync(srcDir, outDir, darkTheme: false);
        Assert.Equal(2, res.Succeeded);
        Assert.Equal(0, res.Failed);

        var html1 = Path.Combine(outDir, "note.html");
        var html2 = Path.Combine(outDir, "note-markdown.html");
        Assert.True(File.Exists(html1));
        Assert.True(File.Exists(html2));
        Assert.Contains("From MD", File.ReadAllText(html1));
        Assert.Contains("data:image/png;base64,", File.ReadAllText(html1));
        Assert.Contains("From MARKDOWN", File.ReadAllText(html2));
        Assert.Contains("data:image/png;base64,", File.ReadAllText(html2));
    }

    [Fact]
    public void FileIo_PreservesUtf32Bom_AndBomlessUtf16WithoutInjectingBom()
    {
        using var sb = new SandboxScope();
        const string text = "# UTF-32 与无 BOM UTF-16 测试\nLine 2 ASCII\n";

        // UTF-32LE (FF FE 00 00) 不得被误判成 UTF-16LE (FF FE)
        var u32LePath = sb.PathInData("u32le.md");
        var u32LeEnc = new UTF32Encoding(bigEndian: false, byteOrderMark: true);
        File.WriteAllBytes(u32LePath, u32LeEnc.GetPreamble().Concat(u32LeEnc.GetBytes(text)).ToArray());

        var (t32Le, enc32Le) = MdFileIo.ReadSmart(u32LePath);
        Assert.Equal(text, t32Le);
        Assert.Equal("utf-32", enc32Le.WebName);
        MdFileIo.WriteSmart(u32LePath, t32Le + "!", enc32Le);
        var saved32Le = File.ReadAllBytes(u32LePath);
        Assert.Equal(new byte[] { 0xFF, 0xFE, 0x00, 0x00 }, saved32Le.Take(4).ToArray());
        Assert.Equal(text + "!", u32LeEnc.GetString(saved32Le, 4, saved32Le.Length - 4));

        // UTF-32BE (00 00 FE FF)
        var u32BePath = sb.PathInData("u32be.md");
        var u32BeEnc = new UTF32Encoding(bigEndian: true, byteOrderMark: true);
        File.WriteAllBytes(u32BePath, u32BeEnc.GetPreamble().Concat(u32BeEnc.GetBytes(text)).ToArray());
        var (t32Be, enc32Be) = MdFileIo.ReadSmart(u32BePath);
        Assert.Equal(text, t32Be);
        Assert.Equal("utf-32BE", enc32Be.WebName);

        // 无 BOM UTF-16LE 保存时不得静默注入 FF FE BOM
        var bomless16Path = sb.PathInData("u16-nobom.md");
        var rawNoBom = new UnicodeEncoding(bigEndian: false, byteOrderMark: false).GetBytes(text);
        File.WriteAllBytes(bomless16Path, rawNoBom);
        var (t16, enc16) = MdFileIo.ReadSmart(bomless16Path);
        Assert.Equal(text, t16);
        Assert.Empty(enc16.GetPreamble());
        MdFileIo.WriteSmart(bomless16Path, t16, enc16);
        var saved16 = File.ReadAllBytes(bomless16Path);
        Assert.False(saved16[0] == 0xFF && saved16[1] == 0xFE, "BOM-less UTF-16 must not be injected with BOM");
        Assert.Equal(rawNoBom, saved16);
    }

    [Fact]
    public void ImageCache_SupportsWriteLockedFiles_SizeCap_NegativeCache_AndClipboardBlankDoesNotWriteDisk()
    {
        using var sb = new SandboxScope();
        MdImageCache.Clear();

        // 1) 被外部画图工具以读写共享打开的图片仍可正常流式解码
        var sharedImg = sb.PathInData("shared.png");
        File.WriteAllBytes(sharedImg, CreatePngBytes(12, 12));
        using (var writerLock = new FileStream(sharedImg, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            Assert.NotNull(MdImageCache.GetOrLoad(sharedImg));
        }

        // 2) 损坏文件命中负缓存，文件修复（修改时间/长度变化）后立即自动解码恢复
        var corruptImg = sb.PathInData("corrupt.png");
        File.WriteAllBytes(corruptImg, [1, 2, 3, 4, 5]);
        Assert.Null(MdImageCache.GetOrLoad(corruptImg));
        Assert.Equal(1, MdImageCache.NegativeCachedCount);
        Assert.Null(MdImageCache.GetOrLoad(corruptImg)); // 负缓存直接拦截

        File.WriteAllBytes(corruptImg, CreatePngBytes(10, 10));
        File.SetLastWriteTimeUtc(corruptImg, DateTime.UtcNow.AddSeconds(2));
        Assert.NotNull(MdImageCache.GetOrLoad(corruptImg));

        // 3) 超过 32MB 上限的文件与离线 UNC 直接拒绝不读取
        var hugeImg = sb.PathInData("huge.png");
        using (var fs = new FileStream(hugeImg, FileMode.Create, FileAccess.Write))
            fs.SetLength(MdImageCache.MaxSingleImageBytes + 1);
        Assert.Null(MdImageCache.GetOrLoad(hugeImg));
        Assert.Null(MdImageCache.GetOrLoad(@"\\192.0.2.1\share\a.png"));

        // 4) MdClipboard 全白截图不落盘产生孤儿 PNG，且 MigrateDraftAssets 单文件失败不中断后续迁移
        var draftAssets = sb.PathInData("draft-assets");
        WpfStaHost.Run(() =>
        {
            var whitePixels = Enumerable.Repeat((byte)255, 4 * 4 * 3).ToArray();
            var whiteBmp = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgr24, null, whitePixels, 4 * 3);
            var saveMethod = typeof(MdClipboard).GetMethod("SaveBitmapToAssets", BindingFlags.NonPublic | BindingFlags.Static)!;
            var res = ((string? RelPath, bool Blank))saveMethod.Invoke(null, [draftAssets, whiteBmp])!;
            Assert.Null(res.RelPath);
            Assert.True(res.Blank);
            Assert.False(Directory.Exists(draftAssets) && Directory.EnumerateFiles(draftAssets).Any());
        });

        Directory.CreateDirectory(draftAssets);
        var lockedAsset = Path.Combine(draftAssets, "img-1.png");
        var goodAsset = Path.Combine(draftAssets, "img-2.png");
        File.WriteAllBytes(lockedAsset, CreatePngBytes(4, 4));
        File.WriteAllBytes(goodAsset, CreatePngBytes(4, 4));
        var savedDoc = Path.Combine(sb.PathInData("target-notes"), "doc.md");
        Directory.CreateDirectory(Path.GetDirectoryName(savedDoc)!);
        using (new FileStream(lockedAsset, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            MdClipboard.MigrateDraftAssets("![](assets/img-1.png)\n![](assets/img-2.png)", draftAssets, savedDoc);
        }
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(savedDoc)!, "assets", "img-2.png")));
    }

    // ---------- v1.2 升级特性：预览态交互式任务复选框（跨折行精确定位、保留 Undo、只读禁用）与代码块悬停复制 ----------

    [Fact]
    public void V12_InteractiveTaskCheckbox_TogglesSourcePreservingUndo_AndDisablesWhenReadOnly()
    {
        using var sb = new SandboxScope();
        var notePath = sb.PathInData("sop.md");
        // 首段超长文本在窄编辑器下必然产生多行视觉折行，验证 StartLine 按 '\n' 逻辑行精确定位不漂移
        var longIntro = "这是一段用于触发编辑器自动折行的超长前置说明文本 " + new string('文', 200);
        var initialMd = $"{longIntro}\n- [ ] 第一步检查\n  + [x] 子步骤已完成";
        File.WriteAllText(notePath, initialMd, MdFileIo.Utf8NoBom);

        WpfStaHost.Run(() =>
        {
            using var host = new MdViewHost(width: 780, height: 600);
            InvokeNonPublic(host.View, "LoadFile", notePath, null);
            InvokeNonPublic(host.View, "EnterPreviewMode");
            WpfStaHost.Pump();

            Border GetTaskCheckboxBorder(int blockIdx)
            {
                var container = (FrameworkElement)host.PreviewList.ItemContainerGenerator.ContainerFromIndex(blockIdx)!;
                var blockHost = FindVisualChildren<MdBlockHost>(container).Single();
                var sp = Assert.IsType<StackPanel>(blockHost.Content);
                return Assert.IsType<Border>(sp.Children[0]);
            }

            // 可编辑文档：复选框显示手型光标，点击即切换 '[ ]' -> '[x]' 并同步刷新预览与脏状态
            var box1 = GetTaskCheckboxBorder(1);
            Assert.Equal(Cursors.Hand, box1.Cursor);
            box1.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonDownEvent,
                Source = box1,
            });
            WpfStaHost.Pump();

            Assert.Contains("\n- [x] 第一步检查\n", host.Editor.Text);
            Assert.True(host.View.IsDirty);
            Assert.NotNull(GetTaskCheckboxBorder(1).Child); // 预览即时刷新出 ✓ 勾选标记

            // 点击带缩进的已完成子任务：切换 '[x]' -> '[ ]'，保持前导缩进与 '+' 标记不变
            var box2 = GetTaskCheckboxBorder(2);
            box2.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonDownEvent,
                Source = box2,
            });
            WpfStaHost.Pump();
            Assert.Contains("\n  + [ ] 子步骤已完成", host.Editor.Text);
            Assert.Null(GetTaskCheckboxBorder(2).Child);

            // 局部 SelectedText 替换必须完整保留 WPF TextBox 的 Undo 撤销栈
            Assert.True(host.Editor.CanUndo);
            host.Editor.Undo();
            Assert.Contains("\n  + [x] 子步骤已完成", host.Editor.Text);
            host.Editor.Undo();
            Assert.Equal(initialMd, host.Editor.Text);

            // NTFS 只读文档：复选框禁用交互（非手型光标，点击不改文本）
            var roPath = sb.PathInData("readonly-sop.md");
            File.WriteAllText(roPath, "- [ ] 只读步骤", MdFileIo.Utf8NoBom);
            File.SetAttributes(roPath, FileAttributes.ReadOnly);
            try
            {
                InvokeNonPublic(host.View, "SetDirty", false);
                InvokeNonPublic(host.View, "LoadFile", roPath, null);
                InvokeNonPublic(host.View, "EnterPreviewMode");
                WpfStaHost.Pump();

                var roBox = GetTaskCheckboxBorder(0);
                Assert.NotEqual(Cursors.Hand, roBox.Cursor);
                roBox.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonDownEvent,
                    Source = roBox,
                });
                WpfStaHost.Pump();
                Assert.Equal("- [ ] 只读步骤", host.Editor.Text);
            }
            finally
            {
                File.SetAttributes(roPath, FileAttributes.Normal);
            }
        });
    }

    [Fact]
    public void V12_CodeBlockHoverCopy_CopiesCodeShowsCheckFeedback_AndDoesNotPollutePreviewSelection()
    {
        using var sb = new SandboxScope();
        const string codeText = "dotnet publish -c Release\necho done";
        var md = $"```powershell\n{codeText}\n```";

        WpfStaHost.Run(() =>
        {
            using var host = new MdViewHost();
            SetField(host.View, "_loading", true);
            host.Editor.Text = md;
            SetField(host.View, "_loading", false);
            InvokeNonPublic(host.View, "EnterPreviewMode");
            WpfStaHost.Pump();

            var container = (FrameworkElement)host.PreviewList.ItemContainerGenerator.ContainerFromIndex(0)!;
            var blockHost = FindVisualChildren<MdBlockHost>(container).Single();
            var codeBorder = Assert.IsType<Border>(blockHost.Content);

            // 视觉树中仅含代码本身的唯一 TextBlock，复制按钮不引入任何干扰划词/搜索偏移的额外 TextBlock
            var tbs = FindVisualChildren<TextBlock>(codeBorder).ToList();
            Assert.Single(tbs);
            Assert.Equal(codeText, tbs[0].Text);

            var copyBtn = FindVisualChildren<Button>(codeBorder)
                .Single(b => Equals(b.Tag, MarkdownLite.CodeCopyButtonTag));
            Assert.Equal(0, copyBtn.Opacity);
            Assert.Equal(Loc.Get("Md.Copy"), copyBtn.Content);

            // 鼠标移入代码块显现复制按钮
            codeBorder.RaiseEvent(new System.Windows.Input.MouseEventArgs(Mouse.PrimaryDevice, 0)
            {
                RoutedEvent = UIElement.MouseEnterEvent,
                Source = codeBorder,
            });
            Assert.Equal(1, copyBtn.Opacity);

            try
            {
                copyBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();

                Assert.Equal("\u2713", copyBtn.Content);
                Assert.Equal(codeText, Clipboard.GetText());
            }
            finally
            {
                try { Clipboard.Clear(); } catch { }
            }

            // 预览全选复制只含代码纯文本，不混入按钮文案
            var sel = GetField<MdPreviewSelection>(host.View, "_selection");
            sel.SelectAll();
            Assert.Equal(codeText, sel.GetSelectedText());
        });
    }
}

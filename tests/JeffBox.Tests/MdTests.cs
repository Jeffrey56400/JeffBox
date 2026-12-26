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

namespace JeffBox.Tests;

public class MdTests
{
    static byte[] CreatePngBytes(int w, int h)
    {
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, new byte[w * h * 3], w * 3);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    static object? InvokeNonPublic(object target, string name, params object?[] args)
    {
        const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
        var candidates = target.GetType().GetMethods(Flags).Where(m => m.Name == name).ToList();
        var method = candidates.Count == 1
            ? candidates[0]
            : candidates.First(m => m.GetParameters().Length == args.Length);
        return method.Invoke(target, args);
    }

    static T GetField<T>(object target, string name)
    {
        var f = target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (T)f.GetValue(target)!;
    }

    [Fact]
    public void FileIo_PreservesUtf8NoBom_Utf8Bom_AndGb18030()
    {
        using var sb = new SandboxScope();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gb = Encoding.GetEncoding("GB18030");

        var noBomPath = sb.PathInData("nobom.md");
        var bomPath = sb.PathInData("bom.md");
        var gbPath = sb.PathInData("gb.md");

        File.WriteAllBytes(noBomPath, new UTF8Encoding(false).GetBytes("UTF8无BOM正文"));
        File.WriteAllText(bomPath, "UTF8带BOM正文", new UTF8Encoding(true));
        File.WriteAllBytes(gbPath, gb.GetBytes("GB18030中文编码"));

        var (t1, e1) = MdFileIo.ReadSmart(noBomPath);
        Assert.Equal("UTF8无BOM正文", t1);
        Assert.False(MdFileIo.HasUtf8Bom(e1));
        MdFileIo.WriteSmart(noBomPath, t1 + "!", e1);
        var b1 = File.ReadAllBytes(noBomPath);
        Assert.False(b1.Length >= 3 && b1[0] == 0xEF && b1[1] == 0xBB && b1[2] == 0xBF);

        var (t2, e2) = MdFileIo.ReadSmart(bomPath);
        Assert.Equal("UTF8带BOM正文", t2);
        Assert.True(MdFileIo.HasUtf8Bom(e2));
        MdFileIo.WriteSmart(bomPath, t2 + "!", e2);
        var b2 = File.ReadAllBytes(bomPath);
        Assert.True(b2.Length >= 3 && b2[0] == 0xEF && b2[1] == 0xBB && b2[2] == 0xBF);

        var (t3, e3) = MdFileIo.ReadSmart(gbPath);
        Assert.Equal("GB18030中文编码", t3);
        Assert.Equal(gb.CodePage, e3.CodePage);
        MdFileIo.WriteSmart(gbPath, t3 + "!", e3);
        Assert.Equal("GB18030中文编码!", gb.GetString(File.ReadAllBytes(gbPath)));
    }

    [Fact]
    public void Parse_SinglePassOutlineMatchesTrimAndSupportsOver30kBlocks()
    {
        var sbText = new StringBuilder();
        sbText.AppendLine("  #   Indented Heading  ");
        sbText.AppendLine("```");
        sbText.AppendLine("# Heading Inside Fence Should Skip");
        sbText.AppendLine("```");
        for (int i = 0; i < 31000; i++)
            sbText.AppendLine(i == 30500 ? "## Deep Target" : $"Line {i}");

        var doc = MarkdownLite.Parse(sbText.ToString());
        Assert.Equal(2, doc.Outline.Count);
        Assert.Equal("Indented Heading", doc.Outline[0].Title);
        Assert.Equal(1, doc.Outline[0].Level);
        Assert.Equal("Deep Target", doc.Outline[1].Title);
        Assert.Equal(2, doc.Outline[1].Level);
        Assert.True(doc.Outline[1].BlockIndex > 30000);
        Assert.Equal(MdBlockKind.Heading, doc.Blocks[doc.Outline[1].BlockIndex].Kind);
    }

    [Fact]
    public void Export_ToHtml_InlinesLightDarkCssAndBase64ImagesAndSanitizesLinks()
    {
        using var sb = new SandboxScope();
        var imgPath = sb.PathInData("assets/test.png");
        Directory.CreateDirectory(Path.GetDirectoryName(imgPath)!);
        File.WriteAllBytes(imgPath, CreatePngBytes(16, 16));

        var md = "# Report\n\n![pic](assets/test.png)\n\n==mark== ~~del~~ [^1] $a^2$ [bad](javascript:alert(1))\n\n[^1]: note\n";
        var htmlDark = MdExport.ToHtml(md, n => n == "assets/test.png" ? imgPath : null, "Report", darkTheme: true);
        var htmlLight = MdExport.ToHtml(md, n => n == "assets/test.png" ? imgPath : null, "Report", darkTheme: false);

        Assert.Contains("data:image/png;base64,", htmlDark);
        Assert.Contains("#171A22", htmlDark);
        Assert.Contains("#F4F5F8", htmlLight);
        Assert.Contains("<mark>mark</mark>", htmlDark);
        Assert.Contains("<del>del</del>", htmlDark);
        Assert.DoesNotContain("<a href=\"javascript:", htmlDark, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[bad](javascript:alert(1))", htmlDark);
    }

    [Fact]
    public async Task BatchExportAndFolderIndex_WorkOnDemandAndSupportCjk()
    {
        using var sb = new SandboxScope();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gb = Encoding.GetEncoding("GB18030");

        var srcDir = sb.PathInData("docs");
        var outDir = sb.PathInData("out");
        Directory.CreateDirectory(Path.Combine(srcDir, "sub"));
        Directory.CreateDirectory(Path.Combine(srcDir, "assets"));
        File.WriteAllBytes(Path.Combine(srcDir, "assets", "p.png"), CreatePngBytes(8, 8));
        File.WriteAllText(Path.Combine(srcDir, "one.md"), "# First\n![alt](assets/p.png)\nHello world", MdFileIo.Utf8NoBom);
        File.WriteAllBytes(Path.Combine(srcDir, "sub", "two.md"), gb.GetBytes("# 二级\n这里有跨文档全文检索关键词"));

        var res = await MdExport.BatchExportFolderAsync(srcDir, outDir, darkTheme: false);
        Assert.Equal(2, res.Succeeded);
        Assert.Equal(0, res.Failed);
        Assert.True(File.Exists(Path.Combine(outDir, "one.html")));
        Assert.True(File.Exists(Path.Combine(outDir, "sub", "two.html")));
        var oneHtml = File.ReadAllText(Path.Combine(outDir, "one.html"));
        Assert.Contains("data:image/png;base64,", oneHtml);

        var index = new MdFolderIndex();
        int count = await index.BuildOrRefreshAsync(srcDir);
        Assert.Equal(2, count);

        var cjkHits = index.Search("全文检索");
        Assert.Single(cjkHits);
        Assert.Equal(1, cjkHits[0].LineNumber);
        Assert.EndsWith("two.md", cjkHits[0].FilePath, StringComparison.OrdinalIgnoreCase);

        var enHits = index.Search("Hello");
        Assert.Single(enHits);

        // Incremental refresh after modifying one.md
        File.WriteAllText(Path.Combine(srcDir, "one.md"), "# First\nUpdatedKeyword", MdFileIo.Utf8NoBom);
        await index.BuildOrRefreshAsync(srcDir);
        Assert.Empty(index.Search("Hello"));
        Assert.Single(index.Search("UpdatedKeyword"));
    }

    [Fact]
    public void ExternalReload_AsksBeforeDiscardingUnsavedEdits()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("note.md");
        File.WriteAllText(path, "original", MdFileIo.Utf8NoBom);

        WpfStaHost.Run(() =>
        {
            var view = new MdToolView();
            var win = new Window
            {
                Width = 900,
                Height = 600,
                Content = view,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                Opacity = 0,
            };
            var hostGrid = new Grid();
            var dialogHost = new Window
            {
                Width = 500,
                Height = 400,
                Content = hostGrid,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                Opacity = 0,
            };
            var prevMain = System.Windows.Application.Current!.MainWindow;
            win.Show();
            dialogHost.Show();
            System.Windows.Application.Current.MainWindow = dialogHost;
            WpfStaHost.Pump();
            try
            {
                var editor = (System.Windows.Controls.TextBox)view.FindName("Editor")!;
                InvokeNonPublic(view, "LoadFile", path, null);
                WpfStaHost.Pump();
                editor.Text = "local edit";
                InvokeNonPublic(view, "SetDirty", true);
                InvokeNonPublic(view, "SaveDraftNow");
                Assert.NotNull(MdDraftStore.TryLoad());

                File.WriteAllText(path, "external text", MdFileIo.Utf8NoBom);
                var reloadBtn = (System.Windows.Controls.Button)view.FindName("ExternalReloadBtn")!;
                InvokeNonPublic(view, "ExternalReloadBtn_Click", reloadBtn, new RoutedEventArgs());
                WpfStaHost.Pump();

                var cancel = FindVisualChildren<System.Windows.Controls.Button>(hostGrid)
                    .First(b => Equals(b.Content, Loc.Get("Cancel")));
                cancel.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                var fade = System.Diagnostics.Stopwatch.StartNew();
                // Reduced motion removes the overlay before the asynchronous cancellation continuation runs.
                while ((view.IsFileActionBusy || FindVisualChildren<System.Windows.Controls.Button>(hostGrid)
                           .Any(b => Equals(b.Content, Loc.Get("Cancel"))))
                       && fade.ElapsedMilliseconds < 1000)
                    WpfStaHost.Pump();

                Assert.False(view.IsFileActionBusy);
                Assert.Equal("local edit", editor.Text);
                Assert.True(view.IsDirty);
                Assert.NotNull(MdDraftStore.TryLoad());

                InvokeNonPublic(view, "ExternalReloadBtn_Click", reloadBtn, new RoutedEventArgs());
                WpfStaHost.Pump();
                var confirm = FindVisualChildren<System.Windows.Controls.Button>(hostGrid)
                    .Last(b => Equals(b.Content, Loc.Get("Md.Reload")));
                confirm.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                var waited = System.Diagnostics.Stopwatch.StartNew();
                while (editor.Text != "external text" && waited.ElapsedMilliseconds < 2000)
                    WpfStaHost.Pump();

                Assert.Equal("external text", editor.Text);
                Assert.False(view.IsDirty);
                Assert.Null(MdDraftStore.TryLoad());
            }
            finally
            {
                System.Windows.Application.Current.MainWindow = prevMain;
                dialogHost.Close();
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public async Task FolderIndex_DeferredEnumerationError_SkipsThatDirectory()
    {
        using var sb = new SandboxScope();
        var root = sb.PathInData("notes");
        var locked = Path.Combine(root, "locked");
        Directory.CreateDirectory(locked);
        File.WriteAllText(Path.Combine(root, "keep.md"), "keepme visible", MdFileIo.Utf8NoBom);

        MdFolderIndex.EnumerateFilesOverride = dir =>
        {
            if (string.Equals(Path.GetFileName(dir), "locked", StringComparison.OrdinalIgnoreCase))
                return ThrowOnRead();
            return Directory.EnumerateFiles(dir);
        };
        try
        {
            var index = new MdFolderIndex();
            int count = await index.BuildOrRefreshAsync(root);
            Assert.Equal(1, count);
            Assert.True(index.HadEnumerationErrors);
            Assert.Single(index.Search("keepme"));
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

    [Fact]
    public void DraftStore_SavesLoadsSkipsIdenticalAndClears()
    {
        using var sb = new SandboxScope();
        var file = sb.PathInData("note.md");
        File.WriteAllText(file, "original", MdFileIo.Utf8NoBom);

        MdDraftStore.Save(file, MdFileIo.Utf8NoBom, "original");
        Assert.Null(MdDraftStore.TryLoad());

        MdDraftStore.Save(file, MdFileIo.Utf8Bom, "modified draft");
        var draft = MdDraftStore.TryLoad();
        Assert.NotNull(draft);
        Assert.Equal("modified draft", draft!.Content);
        Assert.True(draft.HasBom);

        MdDraftStore.Clear();
        Assert.Null(MdDraftStore.TryLoad());
    }

    [Fact]
    public void MarkdownLite_ImageRegex_Highlight_ThemeDynamic_AndCacheLru()
    {
        using var sb = new SandboxScope();
        var imgPath = sb.PathInData("big.png");
        File.WriteAllBytes(imgPath, CreatePngBytes(800, 400));

        WpfStaHost.Run(() =>
        {
            Theme.Apply(Theme.Light);
            var host = new StackPanel();
            var win = new Window { Width = 500, Height = 400, Content = host, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Opacity = 0 };
            win.Show();
            try
            {
                var md = "# Heading\n![cap](big.png)\n==hl== ~~del~~ `code` $x+y$ [^1]\n[^1]: fn\n$$E=mc^2$$\n```\nlong code line\n```";
                MarkdownLite.Render(host, md, name => name == "big.png" ? imgPath : null);
                WpfStaHost.Pump();

                // ImageLine capture group fix + DecodePixelWidth <= 520
                var imgBorder = host.Children.OfType<Border>().FirstOrDefault(b => b.Child is System.Windows.Controls.Image);
                Assert.NotNull(imgBorder);
                var img = (System.Windows.Controls.Image)imgBorder!.Child;
                Assert.Equal(520, ((BitmapSource)img.Source).PixelWidth);

                // Verify LRU cache returns same frozen instance for unchanged file
                var cached2 = MdImageCache.GetOrLoad(imgPath);
                Assert.Same(img.Source, cached2);

                // Verify SetResourceReference updates Heading and ==highlight== on theme toggle
                var heading = (TextBlock)host.Children[0];
                var inlinePara = host.Children.OfType<TextBlock>().First(tb => tb.Inlines.OfType<Run>().Any(r => r.Text == "hl"));
                var hlRun = inlinePara.Inlines.OfType<Run>().First(r => r.Text == "hl");
                var lightHeading = ((SolidColorBrush)heading.Foreground).Color;
                var lightHl = ((SolidColorBrush)hlRun.Background).Color;

                Theme.Apply(Theme.Dark);
                WpfStaHost.Pump();
                var darkHeading = ((SolidColorBrush)heading.Foreground).Color;
                var darkHl = ((SolidColorBrush)hlRun.Background).Color;

                Assert.NotEqual(lightHeading, darkHeading);
                Assert.NotEqual(lightHl, darkHl);

                // Code block horizontal ScrollViewer
                var codeBorder = host.Children.OfType<Border>().FirstOrDefault(b => b.Child is ScrollViewer);
                Assert.NotNull(codeBorder);
                Assert.Equal(ScrollBarVisibility.Auto, ((ScrollViewer)codeBorder!.Child).HorizontalScrollBarVisibility);

                // FlowDocument print builder
                var flow = MdExport.BuildFlowDocument(md, name => name == "big.png" ? imgPath : null);
                Assert.True(flow.Blocks.Count >= 6);
            }
            finally
            {
                Theme.Apply(Theme.Light);
                win.Close();
            }
        });
    }

    [Fact]
    public void MdToolView_LargeReadOnly_AndOutlineJumpPast30k_AndPreviewFind()
    {
        using var sb = new SandboxScope();
        var bigPath = sb.PathInData("huge.md");
        var bigSb = new StringBuilder();
        for (int i = 0; i < 62000; i++)
            bigSb.AppendLine(i == 61000 ? "# DeepAnchor\nTargetPreviewNeedle" : $"Filler line {i:D6} padding content to exceed 2MB threshold cleanly.");
        File.WriteAllText(bigPath, bigSb.ToString(), MdFileIo.Utf8NoBom);
        Assert.True(new FileInfo(bigPath).Length > 2 * 1024 * 1024);

        WpfStaHost.Run(() =>
        {
            var view = new MdToolView();
            var win = new Window { Width = 920, Height = 700, Content = view, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Opacity = 0 };
            win.Show();
            WpfStaHost.Pump();
            try
            {
                var editor = (System.Windows.Controls.TextBox)view.FindName("Editor")!;
                var previewList = (ItemsControl)view.FindName("PreviewList")!;
                var findBox = (System.Windows.Controls.TextBox)view.FindName("FindBox")!;
                var findCount = (TextBlock)view.FindName("FindCount")!;

                InvokeNonPublic(view, "LoadFile", bigPath, null);
                WpfStaHost.Pump();
                Assert.Equal(0, editor.Text.Length);
                Assert.True(editor.IsReadOnly);

                // Verify initial viewport items actually render with non-null Content and positive ActualHeight, and ScrollViewer has scrollable extent
                var previewHost = GetField<ScrollViewer?>(view, "_previewHost");
                Assert.NotNull(previewHost);
                Assert.True(previewHost!.ExtentHeight > previewHost.ViewportHeight, $"Expected ExtentHeight ({previewHost.ExtentHeight}) > ViewportHeight ({previewHost.ViewportHeight})");
                Assert.True(previewHost.ScrollableHeight > 0);

                var c0 = previewList.ItemContainerGenerator.ContainerFromIndex(0) as ContentPresenter;
                Assert.NotNull(c0);
                var host0 = FindVisualChildren<MdBlockHost>(c0!).FirstOrDefault();
                Assert.NotNull(host0);
                Assert.NotNull(host0!.Content);
                Assert.True(host0.ActualHeight > 0, $"Expected positive ActualHeight for block 0, got {host0.ActualHeight}");

                // Verify VirtualizingStackPanel is truly virtualizing (not realizing all 62,000 containers)
                var vsp = GetField<VirtualizingStackPanel?>(view, "_previewVsp");
                Assert.NotNull(vsp);
                Assert.True(vsp!.Children.Count < 500, $"Expected viewport-only virtualization (<500), got {vsp.Children.Count}");

                // Jump past 60,000 blocks
                var sw = System.Diagnostics.Stopwatch.StartNew();
                InvokeNonPublic(view, "ScrollToHeading", 0);
                WpfStaHost.Pump();
                var elapsedMs = sw.ElapsedMilliseconds;
                Assert.True(elapsedMs < 3000, $"Virtualization jump should be fast, took {elapsedMs}ms");
                Assert.True(previewHost.VerticalOffset > 0, $"Expected VerticalOffset > 0 after jumping to block 61000, got {previewHost.VerticalOffset}");

                var cJump = previewList.ItemContainerGenerator.ContainerFromIndex(61000) as ContentPresenter;
                Assert.NotNull(cJump);
                var hostJump = FindVisualChildren<MdBlockHost>(cJump!).FirstOrDefault();
                Assert.NotNull(hostJump);
                Assert.NotNull(hostJump!.Content);
                Assert.True(hostJump.ActualHeight > 0);

                // Preview Ctrl+F on >2MB doc
                findBox.Text = "TargetPreviewNeedle";
                WpfStaHost.Pump();
                Assert.Equal("1/1", findCount.Text);
                var cFind = previewList.ItemContainerGenerator.ContainerFromIndex(61001) as ContentPresenter;
                Assert.NotNull(cFind);
                var hostFind = FindVisualChildren<MdBlockHost>(cFind!).FirstOrDefault();
                Assert.NotNull(hostFind?.Content);
                Assert.True(hostFind!.ActualHeight > 0);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void MdToolView_LockedEditor_SplitDiff_Watcher_WriteFail_AndSelection()
    {
        using var sb = new SandboxScope();
        var smallPath = sb.PathInData("small.md");
        var splitPath = sb.PathInData("split.md");
        File.WriteAllText(smallPath, "# Small\nreadonly test", MdFileIo.Utf8NoBom);
        File.WriteAllText(splitPath, "# H1\nAlpha\nBeta", MdFileIo.Utf8NoBom);

        WpfStaHost.Run(() =>
        {
            var view = new MdToolView();
            var win = new Window { Width = 920, Height = 700, Content = view, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Opacity = 0 };
            win.Show();
            WpfStaHost.Pump();

            try
            {
                var editor = (System.Windows.Controls.TextBox)view.FindName("Editor")!;
                var previewList = (ItemsControl)view.FindName("PreviewList")!;
                var splitBtn = (System.Windows.Controls.Button)view.FindName("SplitBtn")!;
                var extBanner = (Border)view.FindName("ExternalBanner")!;

                File.SetAttributes(smallPath, FileAttributes.ReadOnly);
                try
                {
                    InvokeNonPublic(view, "LoadFile", smallPath, null);
                    WpfStaHost.Pump();
                    Assert.True(editor.IsReadOnly);
                }
                finally
                {
                    File.SetAttributes(smallPath, FileAttributes.Normal);
                }

                InvokeNonPublic(view, "LoadFile", splitPath, null);
                InvokeNonPublic(view, "EnterEditMode");
                WpfStaHost.Pump();
                Assert.True(splitBtn.IsEnabled);

                InvokeNonPublic(view, "SplitBtn_Click", splitBtn, new RoutedEventArgs());
                WpfStaHost.Pump();
                var origH1Container = previewList.ItemContainerGenerator.ContainerFromIndex(0);
                var origBetaContainer = previewList.ItemContainerGenerator.ContainerFromIndex(2);
                var splitHost0 = FindVisualChildren<MdBlockHost>(origH1Container!).FirstOrDefault();
                Assert.NotNull(splitHost0?.Content);
                Assert.True(splitHost0!.ActualHeight > 0, $"Split mode block 0 height must be > 0, got {splitHost0.ActualHeight}");

                editor.Text = "# H1\nAlpha Edited\nBeta";
                InvokeNonPublic(view, "ApplyIncrementalPreviewUpdate");
                WpfStaHost.Pump();
                Assert.Same(origH1Container, previewList.ItemContainerGenerator.ContainerFromIndex(0));
                Assert.Same(origBetaContainer, previewList.ItemContainerGenerator.ContainerFromIndex(2));
                var splitHost1 = FindVisualChildren<MdBlockHost>(previewList.ItemContainerGenerator.ContainerFromIndex(1)!).FirstOrDefault();
                Assert.NotNull(splitHost1?.Content);
                Assert.True(splitHost1!.ActualHeight > 0);
                var tb1 = (TextBlock)splitHost1.Content!;
                Assert.Contains("Alpha Edited", new System.Windows.Documents.TextRange(tb1.ContentStart, tb1.ContentEnd).Text);

                typeof(MdToolView).GetField("_suppressWatchUntil", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .SetValue(view, 0L);
                File.WriteAllText(splitPath, "# H1\nChanged externally", MdFileIo.Utf8NoBom);
                InvokeNonPublic(view, "CheckExternalChange");
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Visible, extBanner.Visibility);

                var prevFile = GetField<string?>(view, "_file");
                var badPath = Path.Combine(sb.DataDir, "bad\0path", "x.md");
                bool ok = (bool)InvokeNonPublic(view, "WriteTo", badPath)!;
                Assert.False(ok);
                Assert.Equal(prevFile, GetField<string?>(view, "_file"));

                InvokeNonPublic(view, "LoadFile", splitPath, null);
                WpfStaHost.Pump();
                InvokeNonPublic(view, "EnterPreviewMode");
                WpfStaHost.Pump();
                var sel = GetField<MdPreviewSelection>(view, "_selection");
                sel.SelectAll();
                Assert.True(sel.HasSelection);
                Assert.Contains("Changed externally", sel.GetSelectedText());

                Assert.Equal(splitPath, AppSettings.Current.RecentMd);

                // MdClipboard.MigrateDraftAssets
                var draftAssets = MdDraftStore.DraftAssetsDir;
                Directory.CreateDirectory(draftAssets);
                var pastedName = "img-test-1234.png";
                File.WriteAllBytes(Path.Combine(draftAssets, pastedName), CreatePngBytes(4, 4));
                var savedTarget = sb.PathInData("migrated_note.md");
                MdClipboard.MigrateDraftAssets($"![img](assets/{pastedName})", draftAssets, savedTarget);
                Assert.True(File.Exists(Path.Combine(sb.DataDir, "assets", pastedName)));

                // 10) ConfirmDiscardAsync: Don't save (or Cancel) must NOT prematurely clear _dirty
                InvokeNonPublic(view, "SetDirty", true);
                Assert.True(view.IsDirty);
                var hostGrid = new Grid();
                var prevMain = System.Windows.Application.Current!.MainWindow;
                var dialogHostWin = new Window { Width = 500, Height = 400, Content = hostGrid, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Opacity = 0 };
                dialogHostWin.Show();
                System.Windows.Application.Current.MainWindow = dialogHostWin;
                try
                {
                    var discardTask = view.ConfirmDiscardAsync();
                    WpfStaHost.Pump();
                    // Click "Don't save" button (2nd button in ConfirmSaveAsync row: Cancel, DontSave, Save)
                    var buttons = FindVisualChildren<System.Windows.Controls.Button>(hostGrid).ToList();
                    var dontSaveBtn = buttons.First(b => Equals(b.Content, Loc.Get("DontSave")));
                    dontSaveBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    WpfStaHost.Pump();
                    bool proceed = discardTask.GetAwaiter().GetResult();
                    Assert.True(proceed);
                    Assert.True(view.IsDirty); // Must stay dirty in case OpenFileDialog is cancelled!
                }
                finally
                {
                    System.Windows.Application.Current.MainWindow = prevMain;
                    dialogHostWin.Close();
                }
            }
            finally
            {
                win.Close();
            }
        });
    }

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
}

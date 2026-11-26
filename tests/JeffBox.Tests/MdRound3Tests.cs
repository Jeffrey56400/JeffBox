using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;

namespace JeffBox.Tests;

public class MdRound3Tests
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

    [Fact]
    public void Contrast_PreviewListAndMarkdownBlocks_DistinguishableInLightAndDark()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            Theme.EnsureRegistered();
            Theme.Apply(Theme.Light);

            var view = new MdToolView();
            var win = new Window
            {
                Width = 860,
                Height = 640,
                Content = view,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                Opacity = 0,
            };
            win.Show();
            WpfStaHost.Pump();

            try
            {
                var editor = (System.Windows.Controls.TextBox)view.FindName("Editor")!;
                var previewList = (ItemsControl)view.FindName("PreviewList")!;
                editor.Text = "```cs\nvar x = 1;\n```\n> quote line\n$$a+b=c$$\n- [x] done task\ninline `code` here";
                InvokeNonPublic(view, "EnterPreviewModeCore", false);
                WpfStaHost.Pump();

                foreach (var mode in new[] { Theme.Light, Theme.Dark })
                {
                    Theme.Apply(mode);
                    WpfStaHost.Pump();

                    var listColor = ((SolidColorBrush)previewList.Background).Color;
                    Assert.Equal(Theme.Color("Card", mode), listColor);

                    var hosts = FindVisualChildren<MdBlockHost>(previewList).ToList();
                    Assert.True(hosts.Count >= 5);

                    var borders = hosts.Select(h => h.Content).OfType<Border>().ToList();
                    Assert.True(borders.Count >= 3);
                    foreach (var bd in borders)
                    {
                        var blockColor = ((SolidColorBrush)bd.Background).Color;
                        Assert.NotEqual(listColor, blockColor);
                    }

                    var taskRow = hosts.Select(h => h.Content).OfType<StackPanel>().First();
                    var checkBorder = (Border)taskRow.Children[0];
                    var checkMark = (TextBlock)checkBorder.Child;
                    Assert.Equal(Theme.Color("OnAccent", mode), ((SolidColorBrush)checkMark.Foreground).Color);

                    var inlinePara = hosts.Select(h => h.Content).OfType<TextBlock>()
                        .First(tb => tb.Inlines.OfType<Run>().Any(r => r.Text == "code"));
                    var inlineRun = inlinePara.Inlines.OfType<Run>().First(r => r.Text == "code");
                    var inlineColor = ((SolidColorBrush)inlineRun.Background).Color;
                    Assert.NotEqual(listColor, inlineColor);
                }
            }
            finally
            {
                Theme.Apply(Theme.Light);
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public void Watcher_PausesOnHideAndMinimize_ReleasesCaches_AndChecksChangesOnResume()
    {
        using var sb = new SandboxScope();
        var notePath = sb.PathInData("watched.md");
        File.WriteAllText(notePath, "# Title\ninitial body", MdFileIo.Utf8NoBom);
        var searchDir = sb.PathInData("search-docs");
        Directory.CreateDirectory(searchDir);
        File.WriteAllText(Path.Combine(searchDir, "s.md"), "# S\nfindme", MdFileIo.Utf8NoBom);
        var imgPath = sb.PathInData("pic.png");
        File.WriteAllBytes(imgPath, CreatePngBytes(16, 16));

        WpfStaHost.Run(() =>
        {
            var view = new MdToolView();
            var win = new Window
            {
                Width = 900,
                Height = 650,
                Content = view,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                Opacity = 0,
            };
            win.Show();
            WpfStaHost.Pump();

            try
            {
                InvokeNonPublic(view, "LoadFile", notePath, null);
                WpfStaHost.Pump();

                var watcher = GetField<FileSystemWatcher?>(view, "_watcher");
                Assert.NotNull(watcher);
                Assert.True(watcher!.EnableRaisingEvents);

                // Populate MdFolderIndex and MdImageCache
                var folderIndex = GetField<MdFolderIndex>(view, "_folderIndex");
                var idxTask = folderIndex.BuildOrRefreshAsync(searchDir);
                while (!idxTask.IsCompleted) WpfStaHost.Pump();
                idxTask.GetAwaiter().GetResult();
                Assert.Equal(1, folderIndex.DocumentCount);
                Assert.NotNull(MdImageCache.GetOrLoad(imgPath));
                Assert.True(MdImageCache.CachedCount >= 1);

                // 1) Switch away (Visibility = Collapsed) -> pauses watcher and clears caches
                view.Visibility = Visibility.Collapsed;
                WpfStaHost.Pump();
                Assert.False(watcher.EnableRaisingEvents);
                Assert.Equal(0, folderIndex.DocumentCount);
                Assert.Equal(0, MdImageCache.CachedCount);

                // External modification happens while paused
                File.WriteAllText(notePath, "# Title\nexternally updated while hidden", MdFileIo.Utf8NoBom);
                File.SetLastWriteTimeUtc(notePath, DateTime.UtcNow.AddSeconds(2));

                // Switch back -> resumes watcher and detects external change immediately
                view.Visibility = Visibility.Visible;
                WpfStaHost.Pump();
                Assert.True(watcher.EnableRaisingEvents);
                var extBanner = (Border)view.FindName("ExternalBanner")!;
                Assert.Equal(Visibility.Visible, extBanner.Visibility);

                // 2) Window hidden to tray (win.Hide()) -> pauses watcher; win.Show() -> resumes
                win.Hide();
                WpfStaHost.Pump();
                Assert.False(watcher.EnableRaisingEvents);
                win.Show();
                WpfStaHost.Pump();
                Assert.True(watcher.EnableRaisingEvents);

                // 3) Window minimized -> pauses watcher; Normal -> resumes
                win.WindowState = WindowState.Minimized;
                WpfStaHost.Pump();
                Assert.False(watcher.EnableRaisingEvents);
                win.WindowState = WindowState.Normal;
                WpfStaHost.Pump();
                Assert.True(watcher.EnableRaisingEvents);

                // 4) Closing search panel releases MdFolderIndex
                var searchPanel = (Border)view.FindName("FolderSearchPanel")!;
                searchPanel.Visibility = Visibility.Visible;
                var idxTask2 = folderIndex.BuildOrRefreshAsync(searchDir);
                while (!idxTask2.IsCompleted) WpfStaHost.Pump();
                idxTask2.GetAwaiter().GetResult();
                Assert.Equal(1, folderIndex.DocumentCount);
                InvokeNonPublic(view, "CloseFolderSearchPanel");
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Collapsed, searchPanel.Visibility);
                Assert.Equal(0, folderIndex.DocumentCount);
            }
            finally
            {
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public async Task FolderIndex_EnforcesMaxFilesAndMaxTotalBytes_AndClearResetsState()
    {
        using var sb = new SandboxScope();
        Assert.Equal(2000, MdFolderIndex.DefaultMaxFiles);
        Assert.Equal(64L * 1024 * 1024, MdFolderIndex.DefaultMaxTotalBytes);

        var dir = sb.PathInData("corpus");
        Directory.CreateDirectory(dir);
        var payload = new string('a', 200);
        for (int i = 0; i < 5; i++)
            File.WriteAllText(Path.Combine(dir, $"doc-{i:D2}.md"), $"# Doc {i}\n{payload}", MdFileIo.Utf8NoBom);

        var countLimited = new MdFolderIndex(maxFiles: 3, maxTotalBytes: 1024 * 1024);
        int indexed1 = await countLimited.BuildOrRefreshAsync(dir);
        Assert.Equal(3, indexed1);
        Assert.Equal(3, countLimited.DocumentCount);
        Assert.True(countLimited.IsTruncated);

        var bytesLimited = new MdFolderIndex(maxFiles: 100, maxTotalBytes: 450);
        int indexed2 = await bytesLimited.BuildOrRefreshAsync(dir);
        Assert.Equal(2, indexed2);
        Assert.Equal(2, bytesLimited.DocumentCount);
        Assert.True(bytesLimited.TotalBytes <= 450);
        Assert.True(bytesLimited.IsTruncated);

        bytesLimited.Clear();
        Assert.Equal(0, bytesLimited.DocumentCount);
        Assert.Equal(0, bytesLimited.TotalBytes);
        Assert.Equal("", bytesLimited.CurrentFolder);
        Assert.False(bytesLimited.IsTruncated);
    }

    [Fact]
    public void DraftStore_HasPendingDraft_PrunesUnusedAssets_AndCleansAfter30Days()
    {
        using var sb = new SandboxScope();
        Assert.False(MdDraftStore.HasPendingDraft());

        Directory.CreateDirectory(MdDraftStore.DraftAssetsDir);
        var usedAsset = Path.Combine(MdDraftStore.DraftAssetsDir, "img-used.png");
        var unusedAsset = Path.Combine(MdDraftStore.DraftAssetsDir, "img-unused.png");
        File.WriteAllBytes(usedAsset, CreatePngBytes(4, 4));
        File.WriteAllBytes(unusedAsset, CreatePngBytes(4, 4));

        MdDraftStore.Save(null, MdFileIo.Utf8NoBom, "![keep](assets/img-used.png)\nDraft text");
        Assert.True(MdDraftStore.HasPendingDraft());
        Assert.True(File.Exists(usedAsset));
        Assert.False(File.Exists(unusedAsset));

        // 29 days old -> still kept
        var draftFile = Path.Combine(MdDraftStore.DraftDir, "draft.json");
        var data = JsonSerializer.Deserialize(File.ReadAllText(draftFile), MdDraftJsonContext.Default.MdDraftData)!;
        data.SavedAtUtcTicks = DateTime.UtcNow.AddDays(-29).Ticks;
        File.WriteAllText(draftFile, JsonSerializer.Serialize(data, MdDraftJsonContext.Default.MdDraftData), MdFileIo.Utf8NoBom);
        Assert.True(MdDraftStore.HasPendingDraft());
        Assert.True(File.Exists(usedAsset));

        // 31 days old -> cleaned automatically (including draft assets)
        data.SavedAtUtcTicks = DateTime.UtcNow.AddDays(-31).Ticks;
        File.WriteAllText(draftFile, JsonSerializer.Serialize(data, MdDraftJsonContext.Default.MdDraftData), MdFileIo.Utf8NoBom);
        Assert.False(MdDraftStore.HasPendingDraft());
        Assert.False(File.Exists(draftFile));
        Assert.False(Directory.Exists(MdDraftStore.DraftAssetsDir));

        // Direct recovery entry on MdToolView
        MdDraftStore.Save(null, MdFileIo.Utf8NoBom, "Recovered draft content");
        Assert.True(MdDraftStore.HasPendingDraft());

        WpfStaHost.Run(() =>
        {
            var view = new MdToolView();
            var win = new Window
            {
                Width = 800,
                Height = 600,
                Content = view,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                Opacity = 0,
            };
            win.Show();
            WpfStaHost.Pump();
            try
            {
                bool ok = view.RecoverPendingDraftAsync(promptConfirm: false).GetAwaiter().GetResult();
                WpfStaHost.Pump();
                Assert.True(ok);
                var editor = (System.Windows.Controls.TextBox)view.FindName("Editor")!;
                Assert.Equal("Recovered draft content", editor.Text);
                Assert.True(view.IsDirty);
            }
            finally
            {
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public void OrphanAssets_ScansAllSiblingMdFiles_ProtectsUnsavedText_AndRecycles()
    {
        using var sb = new SandboxScope();
        var docDir = sb.PathInData("notes");
        var assetsDir = Path.Combine(docDir, "assets");
        Directory.CreateDirectory(assetsDir);

        var noteA = Path.Combine(docDir, "a.md");
        var noteB = Path.Combine(docDir, "b.md");
        File.WriteAllText(noteA, "![a](assets/used-a.png)\n![short](assets/a.png)", MdFileIo.Utf8NoBom);
        File.WriteAllText(noteB, "![b](assets/used-b.png)", MdFileIo.Utf8NoBom);

        var usedA = Path.Combine(assetsDir, "used-a.png");
        var usedB = Path.Combine(assetsDir, "used-b.png");
        var exactA = Path.Combine(assetsDir, "a.png");
        var prefixExtra = Path.Combine(assetsDir, "a_extra.png");
        var unsavedImg = Path.Combine(assetsDir, "unsaved.png");
        var orphan1 = Path.Combine(assetsDir, "orphan1.png");
        var orphan2 = Path.Combine(assetsDir, "orphan2.jpg");

        foreach (var p in new[] { usedA, usedB, exactA, prefixExtra, unsavedImg, orphan1, orphan2 })
            File.WriteAllBytes(p, CreatePngBytes(4, 4));

        var scan1 = MdAssetCleaner.FindOrphanImages(docDir);
        Assert.False(scan1.HadReadErrors);
        Assert.DoesNotContain(usedA, scan1.OrphanFiles);
        Assert.DoesNotContain(usedB, scan1.OrphanFiles);
        Assert.DoesNotContain(exactA, scan1.OrphanFiles);
        Assert.Contains(prefixExtra, scan1.OrphanFiles);
        Assert.Contains(unsavedImg, scan1.OrphanFiles);
        Assert.Contains(orphan1, scan1.OrphanFiles);
        Assert.Contains(orphan2, scan1.OrphanFiles);

        // Unsaved editor content in noteA protects unsaved.png and keeps sibling b.md's used-b.png protected
        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [noteA] = "![a](assets/used-a.png)\n![short](assets/a.png)\n![new](assets/unsaved.png)",
        };
        var scan2 = MdAssetCleaner.FindOrphanImages(docDir, overrides);
        Assert.DoesNotContain(unsavedImg, scan2.OrphanFiles);
        Assert.DoesNotContain(usedB, scan2.OrphanFiles);
        Assert.Equal(3, scan2.OrphanFiles.Count);

        // Unreadable sibling .md aborts orphan detection safely (HadReadErrors = true)
        using (var locker = new FileStream(noteB, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var blockedScan = MdAssetCleaner.FindOrphanImages(docDir);
            Assert.True(blockedScan.HadReadErrors);
            Assert.Empty(blockedScan.OrphanFiles);
        }

        // Move orphan1 to Recycle Bin via SHFileOperation FOF_ALLOWUNDO
        var recycleRes = MdAssetCleaner.MoveToRecycleBin(new[] { orphan1 });
        Assert.Equal(1, recycleRes.MovedCount);
        Assert.Equal(0, recycleRes.FailedCount);
        Assert.False(File.Exists(orphan1));
        Assert.True(File.Exists(usedA));
    }

    [Fact]
    public void ViewStatePersistence_KeyboardAccessibility_AndReentrancy()
    {
        using var sb = new SandboxScope();
        var searchDir = sb.PathInData("saved-search");
        Directory.CreateDirectory(searchDir);

        var st = AppSettings.Current;
        st.MdSplit = true;
        st.MdSplitRatio = 0.65;
        st.MdPreviewMode = false;
        st.MdSearchFolder = searchDir;
        st.Save();
        AppSettings.ResetCurrentForTests();

        WpfStaHost.Run(() =>
        {
            var view = new MdToolView();
            var win = new Window
            {
                Width = 920,
                Height = 680,
                Content = view,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                Opacity = 0,
            };
            win.Show();
            WpfStaHost.Pump();

            try
            {
                // Split & ratio restored + active SplitBtn uses OnAccent foreground
                Theme.EnsureRegistered();
                Theme.Apply(Theme.Dark);
                WpfStaHost.Pump();
                var edCol = (ColumnDefinition)view.FindName("EditorCol")!;
                var pvCol = (ColumnDefinition)view.FindName("PreviewCol")!;
                var splitHandle = (GridSplitter)view.FindName("SplitHandle")!;
                var splitBtn = (Button)view.FindName("SplitBtn")!;
                Assert.Equal(Visibility.Visible, splitHandle.Visibility);
                Assert.Equal(Theme.Color("OnAccent", Theme.Dark), ((SolidColorBrush)splitBtn.Foreground).Color);
                Theme.Apply(Theme.Light);
                WpfStaHost.Pump();
                Assert.True(edCol.Width.IsStar && pvCol.Width.IsStar);
                double ratio = edCol.Width.Value / (edCol.Width.Value + pvCol.Width.Value);
                Assert.Equal(0.65, ratio, 2);

                var searchPathTb = (TextBlock)view.FindName("SearchFolderPathTb")!;
                Assert.Equal(searchDir, searchPathTb.Text);

                // Keyboard accessibility on all toolbar/action buttons
                foreach (var name in new[]
                {
                    "NewBtn", "OpenBtn", "RecentBtn", "SaveBtn", "SaveAsBtn", "ExportBtn",
                    "SearchDocsBtn", "CleanAssetsBtn", "SplitBtn", "ModeBtn",
                    "FindPrevBtn", "FindNextBtn", "FindCloseBtn",
                    "ExternalReloadBtn", "ExternalIgnoreBtn",
                    "RefreshIndexBtn", "CloseFolderSearchBtn", "PickSearchFolderBtn",
                })
                {
                    var btn = (Button)view.FindName(name)!;
                    Assert.True(btn.Focusable, $"{name} must be Focusable");
                    Assert.NotNull(btn.FocusVisualStyle);
                    Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(btn)),
                        $"{name} must have AutomationProperties.Name");
                }

                var newBtn = (Button)view.FindName("NewBtn")!;
                newBtn.Focus();
                Assert.True(newBtn.IsTabStop);
                Assert.True(newBtn.IsFocused, "NewBtn must accept WPF focus");

                // Reentrancy guard: double NewBtn_Click while dirty shows only 1 dialog
                var prevMain = Application.Current.MainWindow;
                var dlgHost = new Window
                {
                    Width = 500,
                    Height = 400,
                    Content = new Grid(),
                    ShowInTaskbar = false,
                    WindowStyle = WindowStyle.None,
                    Opacity = 0,
                };
                dlgHost.Show();
                Application.Current.MainWindow = dlgHost;
                try
                {
                    InvokeNonPublic(view, "SetDirty", true);
                    InvokeNonPublic(view, "NewBtn_Click", newBtn, new RoutedEventArgs());
                    InvokeNonPublic(view, "NewBtn_Click", newBtn, new RoutedEventArgs());
                    WpfStaHost.Pump();

                    Assert.True(ThemeDialog.IsOpen);
                    Assert.True(ThemeDialog.TryHandleEscape());
                    WpfStaHost.Pump();
                    Assert.False(ThemeDialog.IsOpen); // Second click must NOT queue a second dialog
                }
                finally
                {
                    while (ThemeDialog.TryHandleEscape()) { }
                    Application.Current.MainWindow = prevMain;
                    dlgHost.Close();
                    WpfStaHost.Pump();
                }

                // Switching to preview mode persists MdPreviewMode = true, MdSplit = false
                var modeBtn = (Button)view.FindName("ModeBtn")!;
                InvokeNonPublic(view, "ModeBtn_Click", modeBtn, new RoutedEventArgs());
                WpfStaHost.Pump();
                Assert.False(AppSettings.Current.MdSplit);
                Assert.True(AppSettings.Current.MdPreviewMode);
            }
            finally
            {
                win.Close();
                WpfStaHost.Pump();
            }
        });

        // Fresh MdToolView restores MdPreviewMode = true
        AppSettings.ResetCurrentForTests();
        WpfStaHost.Run(() =>
        {
            var view2 = new MdToolView();
            var win2 = new Window
            {
                Width = 920,
                Height = 680,
                Content = view2,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                Opacity = 0,
            };
            win2.Show();
            WpfStaHost.Pump();
            try
            {
                var editor = (System.Windows.Controls.TextBox)view2.FindName("Editor")!;
                var previewList = (ItemsControl)view2.FindName("PreviewList")!;
                Assert.Equal(Visibility.Collapsed, editor.Visibility);
                Assert.Equal(Visibility.Visible, previewList.Visibility);
            }
            finally
            {
                win2.Close();
                WpfStaHost.Pump();
            }
        });
    }
}

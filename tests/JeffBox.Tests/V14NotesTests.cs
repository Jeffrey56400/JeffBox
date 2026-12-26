using System.IO;
using System.Windows;
using System.Windows.Controls;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class V14NotesTests
{
    static void WithView(Action<MdToolView, TextBox> run)
    {
        WpfStaHost.Run(() =>
        {
            Theme.EnsureRegistered();
            var before = Application.Current.MainWindow;
            var view = new MdToolView();
            var host = new Window
            {
                ShowInTaskbar = false, ShowActivated = false, Opacity = 0, Width = 850, Height = 550,
                Content = new Grid { Children = { view } },
            };
            Application.Current.MainWindow = host;
            try
            {
                host.Show();
                WpfStaHost.Pump();
                run(view, (TextBox)view.FindName("Editor"));
            }
            finally
            {
                while (ThemeDialog.TryHandleEscape()) { }
                host.Close();
                Application.Current.MainWindow = before;
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public void Save_DoesNotOverwriteExternalEdits_EvenWithSameStamp_OrViaRecovery()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("note.md");
        File.WriteAllText(path, "AAAA");
        var stamp = File.GetLastWriteTimeUtc(path);
        WithView((view, editor) =>
        {
            Assert.True((bool)view.Call("LoadFile", path, null)!);
            File.WriteAllText(path, "BBBB");
            File.SetLastWriteTimeUtc(path, stamp);
            Assert.True((bool)view.Call("Save")!);
            Assert.Equal("BBBB", File.ReadAllText(path));
            editor.Text = "mine";
            Assert.False((bool)view.Call("Save")!);
            Assert.Equal("BBBB", File.ReadAllText(path));
            Assert.True(view.IsDirty);
            Assert.NotNull(MdDraftStore.TryLoad()?.BaseDigest);
        });
        Assert.NotNull(MdDraftStore.TryLoad());
        WpfStaHost.Run(() =>
        {
            var view = new MdToolView();
            Assert.True(view.RecoverPendingDraftAsync(false).GetAwaiter().GetResult());
            Assert.False((bool)view.Call("Save")!);
            Assert.Equal("BBBB", File.ReadAllText(path));
            Assert.Equal("mine", view.DocumentText);
        });
    }

    [Fact]
    public void FirstSave_AssetFailureRetainsDraft_AndUndoKeepsTheImage()
    {
        using var sb = new SandboxScope();
        WithView((view, editor) =>
        {
            var file = Path.Combine(Directory.CreateDirectory(MdDraftStore.DraftAssetsDir).FullName, "image.png");
            File.WriteAllText(file, "image");
            editor.SelectedText = "![](assets/image.png)";
            view.FlushDraft();
            editor.SelectAll();
            editor.SelectedText = "temporary";
            view.FlushDraft();
            editor.Undo();
            Assert.Equal("![](assets/image.png)", editor.Text);
            Assert.True(File.Exists(file));
            File.WriteAllText(sb.PathInData("assets"), "occupied");
            var target = sb.PathInData("note.md");
            Assert.False((bool)view.Call("WriteTo", target)!);
            Assert.False(File.Exists(target));
            Assert.True(view.IsDirty);
            Assert.True(File.Exists(file));
            Assert.Equal(editor.Text, MdDraftStore.TryLoad()?.Content);
            ThemeDialog.TryHandleEscape();
            var other = Path.Combine(Directory.CreateDirectory(sb.PathInData("other")).FullName, "note.md");
            Assert.True((bool)view.Call("WriteTo", other)!);
            Assert.Equal("image", File.ReadAllText(sb.PathInData("other/assets/image.png")));
            Assert.False(view.IsDirty);
        });
    }

    [Fact]
    public void OrphanScan_ProtectsDiskAndDraft_WhenEditorRemovesLinks()
    {
        using var sb = new SandboxScope();
        var file = sb.PathInData("note.md");
        Directory.CreateDirectory(sb.PathInData("assets"));
        File.WriteAllText(file, "![disk](assets/disk.png)");
        File.WriteAllText(sb.PathInData("assets/disk.png"), "1");
        File.WriteAllText(sb.PathInData("assets/draft.png"), "2");
        MdDraftStore.Save(file, MdFileIo.Utf8NoBom, "![draft](assets/draft.png)");
        var scan = MdAssetCleaner.FindOrphanImages(sb.DataDir, new Dictionary<string, string> { [file] = "edited" });
        Assert.Empty(scan.OrphanFiles);
        Assert.False(scan.HadReadErrors);
    }

    [Fact]
    public void StaleSplitCheckboxDoesNotEditANeighbor_AndWrappedJumpUsesLogicalLines()
    {
        using var sb = new SandboxScope();
        WithView((view, editor) =>
        {
            editor.Text = new string('x', 1800) + "\n# Target";
            view.Call("JumpToLineAfterLoad", 1);
            WpfStaHost.Pump();
            Assert.Equal(editor.Text.IndexOf("# Target", StringComparison.Ordinal), editor.CaretIndex);
            editor.Text = "- [ ] A\n- [ ] B";
            view.Call("SplitBtn_Click", view, new RoutedEventArgs());
            WpfStaHost.Pump();
            var b = view.Field<MdDocument>("_doc").Blocks.Last();
            editor.Select(0, 0);
            editor.SelectedText = "- [ ] New\n";
            var before = editor.Text;
            view.Call("OnPreviewTaskToggle", b, true);
            Assert.Equal(before, editor.Text);
            Assert.Equal(5, MdToolView.OffsetForLine("a\r\nb\nc", 2));
        });
    }

    [Fact]
    public async Task Index_FailedRefreshSuppressesStaleMatches_AndRecovers()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("note.md");
        var index = new MdFolderIndex();
        File.WriteAllText(path, "# before");
        await index.BuildOrRefreshAsync(sb.DataDir);
        File.WriteAllText(path, "# later changes");
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await index.BuildOrRefreshAsync(sb.DataDir);
            Assert.Empty(index.Search("before"));
            Assert.Equal(1, index.ReadErrorCount);
        }
        await index.BuildOrRefreshAsync(sb.DataDir);
        Assert.Single(index.Search("changes"));
        Assert.Equal(0, index.ReadErrorCount);
    }

    [Fact]
    public async Task BatchExport_PreservesPriorFilesUnlessExplicitlyReplaced()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("index.md"), "# Hello");
        var target = Path.Combine(sb.TempDir, "index.html");
        File.WriteAllText(target, "previous");
        var skipped = await MdExport.BatchExportFolderAsync(sb.DataDir, sb.TempDir, false);
        Assert.Equal(1, skipped.Skipped);
        Assert.Equal("previous", File.ReadAllText(target));
        var renamed = await MdExport.BatchExportFolderAsync(sb.DataDir, sb.TempDir, false,
            resolve: _ => Task.FromResult(MdExportConflict.Rename));
        Assert.Equal(1, renamed.Succeeded);
        Assert.True(File.Exists(Path.Combine(sb.TempDir, "index-2.html")));
        Assert.Equal("previous", File.ReadAllText(target));
        var replaced = await MdExport.BatchExportFolderAsync(sb.DataDir, sb.TempDir, false,
            resolve: _ => Task.FromResult(MdExportConflict.Replace));
        Assert.Equal(1, replaced.Succeeded);
        Assert.Contains("Hello", File.ReadAllText(target));
    }

    [Fact]
    public void ReviewArchivesDeferredDraftAndPreservesItsImages()
    {
        using var sb = new SandboxScope();
        var file = Path.Combine(Directory.CreateDirectory(MdDraftStore.DraftAssetsDir).FullName, "image.png");
        File.WriteAllText(file, "picture");
        MdDraftStore.Save(null, MdFileIo.Utf8NoBom, "old ![](assets/image.png)");
        MdToolView.NoteStartupDraftPromptDeclined();
        TestWindow.With((w, _) =>
        {
            Assert.True(w.OpenReviewInNotesAsync(false).GetAwaiter().GetResult());
            var prior = Assert.Single(MdDraftStore.History());
            Assert.Contains("old", prior.Data.Content);
            Assert.DoesNotContain("old ![]", MdDraftStore.TryLoad()!.Content);
            var old = MdDraftStore.Activate(prior.Id);
            Assert.Contains("old", old.Content);
            Assert.True(File.Exists(file));
        });
    }

    [Fact]
    public void LongOutline_VirtualizesAndDetachesWhenCollapsed()
    {
        using var sb = new SandboxScope();
        WithView((view, editor) =>
        {
            editor.Text = string.Join("\n", Enumerable.Range(0, 2000).Select(i => $"# {i} {new string('x', 300)}"));
            view.Call("EnterPreviewModeCore", false);
            WpfStaHost.Pump();
            var outline = (ListBox)view.FindName("OutlineList");
            Assert.Equal(2000, outline.Items.Count);
            Assert.True(VirtualizingPanel.GetIsVirtualizing(outline));
            Assert.NotNull(outline.ItemContainerGenerator.ContainerFromIndex(0));
            Assert.Null(outline.ItemContainerGenerator.ContainerFromIndex(1999));
            view.Call("OutlineToggleBtn_Click", view, new RoutedEventArgs());
            Assert.Empty(outline.Items);
        });
    }
}

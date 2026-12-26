using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class V14ToolsTests
{
    static void PumpUntil(Func<bool> done)
    {
        var deadline = Environment.TickCount64 + 6000;
        while (!done() && Environment.TickCount64 < deadline)
        {
            WpfStaHost.Pump();
            Thread.Sleep(5);
        }
        Assert.True(done());
    }

    [Fact]
    public async Task Search_FindsAllTools_PreservesTaskSyntax_AndSupportsCancellation()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("note.md"), "# 报销\n报销发票");
        var index = new MdFolderIndex();
        await index.BuildOrRefreshAsync(sb.DataDir);
        var item = new TodoItem { Text = "报销发票 #财务", Priority = 3 };
        var data = new LauncherData
        {
            Categories = [new() { Items = [new() { Name = "报销系统", Path = "https://example.org" }] }],
            Workspaces = [new() { Name = "报销工作区" }]
        };
        var search = new QuickSearch([item], data, [], index);
        var rows = search.Query("报销");
        Assert.Contains(rows, r => r.Kind == SearchKind.Todo);
        Assert.Contains(rows, r => r.Kind == SearchKind.Note);
        Assert.Contains(rows, r => r.Kind == SearchKind.Shortcut);
        Assert.Contains(rows, r => r.Kind == SearchKind.Workspace);
        Assert.Contains(rows, r => r.Kind == SearchKind.CreateTask);
        Assert.Contains(search.Query("t:bxfp !p3 #财务"), r => r.Key == item.Id.ToString());
        Assert.DoesNotContain(search.Query("n:报销"), r => r.Kind == SearchKind.Shortcut);
        Assert.All(search.Query(">"), r => Assert.Equal(SearchKind.Command, r.Kind));
        Assert.Throws<OperationCanceledException>(() => search.Query("报销", new CancellationToken(true)));
    }

    [Fact]
    public void Palette_DropsStaleQueriesAndCanOpenAChildTask()
    {
        using var sb = new SandboxScope();
        TodoStorage.Save([new TodoItem { Text = "alpha", Children = [new() { Text = "bravo" }] }]);
        TestWindow.With((w, all) =>
        {
            var index = new MdFolderIndex();
            var search = new QuickSearch(all.Select(v => v.Item), new(), [], index);
            var palette = new PaletteWindow(search, index) { ShowActivated = false, Opacity = 0 };
            try
            {
                palette.Show();
                var input = (TextBox)palette.FindName("Query");
                input.Text = "alpha";
                input.Text = "t:bravo";
                var list = (ListBox)palette.FindName("Results");
                PumpUntil(() => list.SelectedItem is SearchResult { Title: "bravo" });
                Assert.DoesNotContain(list.Items.Cast<SearchResult>(), x => x.Title == "alpha");
                w.ActivateSearchResultAsync((SearchResult)list.SelectedItem).GetAwaiter().GetResult();
                Assert.Equal("bravo", w.Field<TodoViewModel>("_detailVm").Text);
                Assert.Null(w.TrySetSlot(MainWindow.HkSlot.Search, "Ctrl+Alt+K"));
                Assert.True(w.DupInOtherSlot(MainWindow.HkSlot.Launch, "ctrl+alt+k"));
                Assert.Equal("Ctrl+Alt+K", AppSettings.Load().HotkeySearch);
            }
            finally { palette.Close(); }
        });
    }

    [Fact]
    public void LinkedNote_PreservesSource_AndRepositionsQuoteAfterNewLines()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("note.md");
        var line = "- [ ] 明天 14:00 报销 !高";
        File.WriteAllText(path, "# meeting\n" + line);
        var link = NoteLink.Create(path, 1, line);
        TestWindow.With((w, all) =>
        {
            Assert.True(w.CreateLinkedTaskAsync(line, link).GetAwaiter().GetResult());
            Assert.Single(all);
            Assert.Equal("报销", all.Single().Text);
            Assert.Equal(3, all.Single().Priority);
            Assert.Equal(DateTime.Today.AddDays(1).AddHours(14), all.Single().DueAt);
            Assert.Equal("# meeting\n" + line, File.ReadAllText(path));
            Assert.True(w.TrySaveSession());
            var reload = TodoStorage.Load().Single().SourceNote!;
            Assert.Equal(3, reload.Locate("intro\n\n# meeting\n" + line));
            Assert.Equal(Visibility.Visible, ((WrapPanel)w.FindName("SourceNotePanel")).Visibility);
            var duplicate = w.CreateLinkedTaskAsync(line, link);
            PumpUntil(() => ThemeDialog.IsOpen);
            ThemeDialog.TryHandleEscape();
            PumpUntil(() => duplicate.IsCompleted);
            Assert.False(duplicate.GetAwaiter().GetResult());
            Assert.Single(all);
        });
    }

    [Fact]
    public async Task Workspace_RepeatsOnlyFailures_AndPersistsStepOrder()
    {
        using var sb = new SandboxScope();
        var plan = new LaunchWorkspace { Name = "Morning", Steps = [new("a"), new("missing"), new("b")] };
        LauncherStorage.Save(new LauncherData { Workspaces = [plan] });
        var saved = Assert.Single(LauncherStorage.Load().Workspaces);
        var calls = new List<string>();
        var failed = await saved.RunAsync((id, _) =>
        {
            calls.Add(id);
            return Task.FromResult(id != "missing");
        }, null, (_, _) => { }, default);
        Assert.Equal(["a", "missing", "b"], calls);
        calls.Clear();
        var remaining = await saved.RunAsync((id, _) =>
        {
            calls.Add(id);
            return Task.FromResult(true);
        }, failed, (_, _) => { }, default);
        Assert.Empty(remaining);
        Assert.Equal(["missing"], calls);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => saved.RunAsync(
            (_, _) => Task.FromResult(true), null, (_, _) => { }, new CancellationToken(true)));
    }

    [Fact]
    public void WorkspaceWindow_CreateSaveRunAndReportMissingShortcuts()
    {
        using var sb = new SandboxScope();
        LauncherStorage.Save(new LauncherData { Categories =
            [new() { Name = "work", Items = [new() { Id = "a", Name = "first", Path = "https://example.org" },
                new() { Id = "b", Name = "second", Path = "https://example.com" }] }] });
        TestWindow.With((w, _) =>
        {
            var view = (LaunchToolView)w.Call("EnsureLaunchView")!;
            var dlg = new WorkspaceWindow(view, null) { Opacity = 0, ShowActivated = false };
            int launches = 0;
            LaunchToolView.StartProcessForTests = start => { Assert.NotEqual("runas", start.Verb); launches++; };
            try
            {
                dlg.Show();
                ((TextBox)dlg.FindName("NameBox")).Text = "daily";
                var select = (ComboBox)dlg.FindName("Available");
                for (int i = 0; i < 2; i++)
                {
                    select.SelectedIndex = i;
                    dlg.Call("Add_Click", dlg, new RoutedEventArgs());
                }
                dlg.Call("Up_Click", dlg, new RoutedEventArgs());
                dlg.Call("Save_Click", dlg, new RoutedEventArgs());
                var loaded = LauncherStorage.Load().Workspaces.Single();
                Assert.Equal(["b", "a"], loaded.Steps.Select(x => x.ItemId).ToArray());
                view.Data.Categories[0].Items.RemoveAt(0);
                var work = dlg.RunAsync(false);
                PumpUntil(() => work.IsCompleted);
                work.GetAwaiter().GetResult();
                Assert.Equal(1, launches);
                Assert.Equal(Visibility.Visible, ((Button)dlg.FindName("Retry")).Visibility);
                var retry = dlg.RunAsync(true);
                PumpUntil(() => retry.IsCompleted);
                retry.GetAwaiter().GetResult();
                Assert.Equal(1, launches);
            }
            finally
            {
                LaunchToolView.StartProcessForTests = null;
                dlg.Close();
            }
        });
    }

    [Fact]
    public void RecoveryPreview_ListsTaskImages_AndRejectsChangesToArchivedData()
    {
        using var sb = new SandboxScope();
        var task = new TodoItem { Text = "preview-this" };
        Attachments.AddCopyBytes(task.Id, [1, 2, 3], ".png");
        TodoStorage.Save([task]);
        Assert.True(DataBackup.TryCreateDailyAutoBackup());
        var path = DataBackup.ListAutoBackups().Single();
        var preview = DataBackup.Preview(path);
        Assert.Equal(task.Text, Assert.Single(preview.Tasks));
        Assert.Single(preview.Attachments);
        Assert.True(preview.Verified);
        TestWindow.With((w, _) =>
        {
            var view = new RecoveryWindow(w) { ShowActivated = false, Opacity = 0 };
            try
            {
                view.Show();
                var text = (TextBox)view.FindName("PreviewText");
                PumpUntil(() => text.Text.Contains(task.Text));
                Assert.True(((Button)view.FindName("RestoreButton")).IsEnabled);
                Assert.Contains(".png", text.Text);
            }
            finally { view.Close(); }
        });
        using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Update))
        {
            using var stream = zip.GetEntry("todos.json")!.Open();
            stream.SetLength(0);
            stream.Write("[]"u8);
        }
        Assert.False(DataBackup.ValidateBackup(path).IsValid);
    }

    [Fact]
    public void WorkspaceDragAndCategoryCommands_ValidateMembershipAndDuplicates()
    {
        using var sb = new SandboxScope();
        LauncherStorage.Save(new LauncherData { Categories =
            [new() { Name = "a", Items = [new() { Name = "first", Path = "notepad.exe" }] },
             new() { Name = "b", Items = [new() { Name = "other", Path = "notepad.exe" }] }] });
        TestWindow.With((w, _) =>
        {
            var view = (LaunchToolView)w.Call("EnsureLaunchView")!;
            var cats = (ListBox)view.FindName("Cats");
            var first = cats.Items[0];
            view.Call("MoveCat", first, 1);
            Assert.Same(first, cats.SelectedItem);
            view.RefreshLocale();
            Assert.Equal(1, cats.SelectedIndex);
            var target = view.Data.Categories[0];
            var tile = (LaunchToolView.TileVm)((ListBox)view.FindName("Tiles")).Items[0];
            view.Call("MoveTileTo", tile, target);
            Assert.Single(target.Items);
            Assert.Single(tile.Category.Items);
            while (ThemeDialog.TryHandleEscape()) { }
            target.Items[0].Arguments = "--new-window";
            view.Call("MoveTileTo", tile, target);
            Assert.Equal(2, target.Items.Count);
            Assert.Empty(tile.Category.Items);
            view.Call("MoveCat", first, -1);
            Assert.Equal(1, cats.SelectedIndex);
        });
    }

    [Fact]
    public void InstallerChoice_SyncsOnlyMatchingInstallAndOnlyOnce()
    {
        using var sb = new SandboxScope();
        var rootName = @"Software\JeffBoxTests\" + Guid.NewGuid().ToString("N");
        const string exe = @"D:\Tools\JeffBox.exe";
        try
        {
            using var hive = Registry.CurrentUser.CreateSubKey(rootName);
            using var setup = hive.CreateSubKey(SystemIntegration.InstallerKey);
            using var run = hive.CreateSubKey(SystemIntegration.RunKeyPath);
            var settings = new AppSettings { AutoStart = false };
            setup.SetValue("ApplyStartupFor", exe);
            run.SetValue("JeffBox", SystemIntegration.BuildAutoStartCommand(exe));
            SystemIntegration.ApplyInstallerChoice(settings, @"D:\Other\JeffBox.exe", hive);
            Assert.False(settings.AutoStart);
            SystemIntegration.ApplyInstallerChoice(settings, exe, hive);
            Assert.True(settings.AutoStart);
            Assert.Null(setup.GetValue("ApplyStartupFor"));
            run.DeleteValue("JeffBox");
            SystemIntegration.ApplyInstallerChoice(settings, exe, hive);
            Assert.True(settings.AutoStart);
            setup.SetValue("ApplyStartupFor", exe);
            SystemIntegration.ApplyInstallerChoice(settings, exe, hive);
            Assert.False(settings.AutoStart);
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(rootName, false); }
    }
}

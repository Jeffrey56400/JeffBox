using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using TextBox = System.Windows.Controls.TextBox;

namespace JeffBox.Tests;

public class LaunchViewTests
{
    sealed class LaunchViewScope : IDisposable
    {
        readonly SandboxScope _sandbox = new();
        readonly string _prevTheme;
        readonly string _prevLang;

        public string DataDir => _sandbox.DataDir;
        public string PathInData(string rel) => _sandbox.PathInData(rel);

        public LaunchViewScope(string lang = "zh", string theme = Theme.Light)
        {
            _prevTheme = Theme.Current;
            _prevLang = Loc.Lang;
            LauncherStorage.ResetForTests();
            IconExtract.ResetForTests();
            Loc.Init(lang);
            WpfStaHost.Run(() => Theme.Apply(theme));
        }

        public void Dispose()
        {
            WpfStaHost.Run(() =>
            {
                while (ThemeDialog.TryHandleEscape()) { }
                Theme.Apply(_prevTheme);
                WpfStaHost.Pump();
            });
            Loc.Init(_prevLang);
            LauncherStorage.ResetForTests();
            IconExtract.ResetForTests();
            _sandbox.Dispose();
        }
    }

    static Task RunOnWpfStaAsync(Func<Task> work)
    {
        WpfStaHost.Run(() => { });
        return Application.Current.Dispatcher.InvokeAsync(work).Task.Unwrap();
    }

    static Window CreateHostWindow(LaunchToolView view)
    {
        var win = new Window
        {
            Width = 620,
            Height = 680,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
            Content = new Grid(),
        };
        ((Grid)win.Content).Children.Add(view);
        Application.Current.MainWindow = win;
        win.Show();
        WpfStaHost.Pump();
        view.UpdateLayout();
        return win;
    }

    static void CloseHostWindow(Window win)
    {
        while (ThemeDialog.TryHandleEscape()) { }
        win.Close();
        WpfStaHost.Pump();
    }

    static void PumpUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 >= deadline)
                throw new TimeoutException("Timed out waiting for condition on WPF STA dispatcher.");
            WpfStaHost.Pump();
            Thread.Sleep(15);
        }
        WpfStaHost.Pump();
    }

    static T FindControl<T>(LaunchToolView view, string name) where T : class
    {
        var obj = view.FindName(name) as T;
        Assert.NotNull(obj);
        return obj!;
    }

    static T? FindDescendantByName<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T fe && fe.Name == name)
                return fe;
            var nested = FindDescendantByName<T>(child, name);
            if (nested != null)
                return nested;
        }
        return null;
    }

    static void RaiseKey(UIElement target, RoutedEvent routedEvent, Key key)
    {
        var src = PresentationSource.FromVisual(target) ?? throw new InvalidOperationException("Element has no PresentationSource");
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, src, Environment.TickCount, key)
        {
            RoutedEvent = routedEvent,
        };
        target.RaiseEvent(args);
    }

    static void RaiseTextInput(UIElement target, string text)
    {
        var comp = new TextComposition(InputManager.Current, target, text);
        var args = new TextCompositionEventArgs(Keyboard.PrimaryDevice, comp)
        {
            RoutedEvent = UIElement.PreviewTextInputEvent,
        };
        target.RaiseEvent(args);
    }

    static BitmapSource CreateSolidIconBitmap(Color color)
    {
        var wb = new WriteableBitmap(32, 32, 96, 96, PixelFormats.Bgra32, null);
        var pixels = new byte[32 * 32 * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = color.A;
        }
        wb.WritePixels(new Int32Rect(0, 0, 32, 32), pixels, 32 * 4, 0);
        wb.Freeze();
        return wb;
    }

    static double RelativeLuminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    [Fact]
    public async Task LaunchToolView_TypeToSearch_FocusesSearchBoxFiltersCrossCategoryAndEscClears()
    {
        using var scope = new LaunchViewScope();
        LauncherStorage.Save(new LauncherData
        {
            Categories =
            [
                new LaunchCategory
                {
                    Id = "c1",
                    Name = "常用",
                    Items =
                    [
                        new LaunchItem { Name = "记事本", Path = "notepad" },
                        new LaunchItem { Name = "微信", Path = "https://wx.qq.com" },
                    ],
                },
                new LaunchCategory
                {
                    Id = "c2",
                    Name = "开发",
                    Items =
                    [
                        new LaunchItem { Name = "VS Code", Path = "cmd.exe", Arguments = "/c exit 0" },
                        new LaunchItem { Name = "终端", Path = "cmd.exe" },
                    ],
                },
            ],
        });

        await RunOnWpfStaAsync(() =>
        {
            var view = new LaunchToolView();
            var win = CreateHostWindow(view);
            try
            {
                var addBtn = FindControl<Button>(view, "AddBtn");
                var searchBox = FindControl<TextBox>(view, "SearchBox");
                var scopeTb = FindControl<TextBlock>(view, "SearchScopeTb");
                var tiles = FindControl<System.Windows.Controls.ListBox>(view, "Tiles");

                Assert.Equal(2, tiles.Items.Count);
                Assert.True(addBtn.Focus());
                WpfStaHost.Pump();
                Assert.False(searchBox.IsKeyboardFocusWithin);

                // 直接打字触发跨分类搜索
                RaiseTextInput(view, "vsc");
                WpfStaHost.Pump();

                Assert.True(searchBox.IsKeyboardFocusWithin);
                Assert.Equal("vsc", searchBox.Text);
                Assert.Equal(Visibility.Visible, scopeTb.Visibility);
                Assert.Single(tiles.Items);
                Assert.Equal("VS Code", ((LaunchToolView.TileVm)tiles.Items[0]).Name);
                Assert.Equal(0, tiles.SelectedIndex);

                // Esc 清空搜索并回到当前分类
                RaiseKey(view, UIElement.PreviewKeyDownEvent, Key.Escape);
                WpfStaHost.Pump();

                Assert.Equal("", searchBox.Text);
                Assert.Equal(Visibility.Collapsed, scopeTb.Visibility);
                Assert.Equal(2, tiles.Items.Count);

                // 再次从磁贴区域直接打拼音首字母搜索
                tiles.Focus();
                WpfStaHost.Pump();
                RaiseTextInput(view, "wx");
                WpfStaHost.Pump();

                Assert.Equal("wx", searchBox.Text);
                Assert.Single(tiles.Items);
                Assert.Equal("微信", ((LaunchToolView.TileVm)tiles.Items[0]).Name);
            }
            finally
            {
                CloseHostWindow(win);
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task LaunchToolView_KeyboardNavigation_ArrowsSelectAndEnterLaunches()
    {
        using var scope = new LaunchViewScope();
        var data = new LauncherData
        {
            Categories =
            [
                new LaunchCategory
                {
                    Id = "c1",
                    Name = "常用",
                    Items =
                    [
                        new LaunchItem { Name = "Missing", Path = @"C:\__missing_jeffbox_test_99999__.exe" },
                        new LaunchItem { Name = "CmdOk", Path = "cmd.exe", Arguments = "/c exit 0" },
                    ],
                },
            ],
        };
        LauncherStorage.Save(data);

        await RunOnWpfStaAsync(async () =>
        {
            var view = new LaunchToolView();
            var launched = new List<bool>();
            view.Launched += keep => launched.Add(keep);
            var win = CreateHostWindow(view);
            try
            {
                var searchBox = FindControl<TextBox>(view, "SearchBox");
                var tiles = FindControl<System.Windows.Controls.ListBox>(view, "Tiles");

                searchBox.Focus();
                WpfStaHost.Pump();
                Assert.Equal(-1, tiles.SelectedIndex);

                // SearchBox 下键选中第一项，再下键选中第二项
                RaiseKey(searchBox, UIElement.PreviewKeyDownEvent, Key.Down);
                WpfStaHost.Pump();
                Assert.Equal(0, tiles.SelectedIndex);

                RaiseKey(searchBox, UIElement.PreviewKeyDownEvent, Key.Down);
                WpfStaHost.Pump();
                Assert.Equal(1, tiles.SelectedIndex);

                RaiseKey(searchBox, UIElement.PreviewKeyDownEvent, Key.Up);
                WpfStaHost.Pump();
                Assert.Equal(0, tiles.SelectedIndex);

                RaiseKey(searchBox, UIElement.PreviewKeyDownEvent, Key.Down);
                WpfStaHost.Pump();
                Assert.Equal(1, tiles.SelectedIndex);

                // SearchBox 回车启动选中磁贴
                RaiseKey(searchBox, UIElement.PreviewKeyDownEvent, Key.Enter);
                PumpUntil(() => launched.Count == 1);

                var cmdTile = (LaunchToolView.TileVm)tiles.Items[1];
                Assert.Equal(1, cmdTile.Item.LaunchCount);

                // 聚焦到磁贴容器本身按 Enter 启动
                var lbi = (System.Windows.Controls.ListBoxItem)tiles.ItemContainerGenerator.ContainerFromIndex(1);
                Assert.True(lbi.Focus());
                WpfStaHost.Pump();
                RaiseKey(lbi, UIElement.KeyDownEvent, Key.Enter);
                PumpUntil(() => launched.Count == 2);
                Assert.Equal(2, cmdTile.Item.LaunchCount);

                // 等待任何异步保存刷新落盘
                await Task.Yield();
                LauncherStorage.Flush();
                var reloaded = LauncherStorage.Load();
                Assert.Equal(2, reloaded.Categories[0].Items[1].LaunchCount);
            }
            finally
            {
                CloseHostWindow(win);
            }
        });
    }

    [Fact]
    public async Task LaunchToolView_DragReorder_PreservesAllItemsAndPersistsOrder()
    {
        using var scope = new LaunchViewScope();
        var items = Enumerable.Range(1, 5)
            .Select(i => new LaunchItem { Id = $"id-{i}", Name = $"App-{i}", Path = "notepad" })
            .ToList();
        LauncherStorage.Save(new LauncherData
        {
            Categories =
            [
                new LaunchCategory { Id = "c1", Name = "One", Items = items },
                new LaunchCategory { Id = "c2", Name = "Two", Items = [] },
            ],
        });

        await RunOnWpfStaAsync(() =>
        {
            var view = new LaunchToolView();
            var win = CreateHostWindow(view);
            try
            {
                var tiles = FindControl<System.Windows.Controls.ListBox>(view, "Tiles");
                view.UpdateLayout();
                WpfStaHost.Pump();

                var expectedIds = items.Select(i => i.Id).OrderBy(x => x).ToArray();

                // 取最后一个磁贴右半边坐标，将第 0 项拖到末尾
                var vm0 = (LaunchToolView.TileVm)tiles.Items[0];
                var lbi4 = (System.Windows.Controls.ListBoxItem)tiles.ItemContainerGenerator.ContainerFromIndex(4);
                var ptEnd = lbi4.TranslatePoint(new Point(lbi4.RenderSize.Width - 4, lbi4.RenderSize.Height / 2), tiles);

                Assert.True(view.ReorderTileAtPoint(vm0, ptEnd));
                WpfStaHost.Pump();
                Assert.Equal(5, tiles.Items.Count);
                Assert.Equal(expectedIds, tiles.Items.Cast<LaunchToolView.TileVm>().Select(t => t.Item.Id).OrderBy(x => x).ToArray());
                Assert.Equal("id-1", ((LaunchToolView.TileVm)tiles.Items[4]).Item.Id);

                // 再拖回第 0 项左侧位置
                var lbi0 = (System.Windows.Controls.ListBoxItem)tiles.ItemContainerGenerator.ContainerFromIndex(0);
                var ptStart = lbi0.TranslatePoint(new Point(4, lbi0.RenderSize.Height / 2), tiles);
                Assert.True(view.ReorderTileAtPoint(vm0, ptStart));
                WpfStaHost.Pump();
                Assert.Equal("id-1", ((LaunchToolView.TileVm)tiles.Items[0]).Item.Id);

                // 拖到中间位置（第 2 项右半边）并持久化
                var lbi2 = (System.Windows.Controls.ListBoxItem)tiles.ItemContainerGenerator.ContainerFromIndex(2);
                var ptMid = lbi2.TranslatePoint(new Point(lbi2.RenderSize.Width - 4, lbi2.RenderSize.Height / 2), tiles);
                Assert.True(view.ReorderTileAtPoint(vm0, ptMid));
                WpfStaHost.Pump();

                var syncMethod = typeof(LaunchToolView).GetMethod("SyncTilesOrderToItems", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var saveMethod = typeof(LaunchToolView).GetMethod("SaveData", BindingFlags.Instance | BindingFlags.NonPublic)!;
                syncMethod.Invoke(view, null);
                saveMethod.Invoke(view, null);
                LauncherStorage.Flush();

                var reloaded = LauncherStorage.Load();
                Assert.Equal(5, reloaded.Categories[0].Items.Count);
                Assert.Equal(expectedIds, reloaded.Categories[0].Items.Select(x => x.Id).OrderBy(x => x).ToArray());
                Assert.Equal(
                    tiles.Items.Cast<LaunchToolView.TileVm>().Select(t => t.Item.Id).ToArray(),
                    reloaded.Categories[0].Items.Select(x => x.Id).ToArray());

                // SortByCount 模式下不允许手动重排且不丢项
                var sortBtn = FindControl<Button>(view, "SortBtn");
                sortBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                Assert.False(view.ReorderTileAtPoint((LaunchToolView.TileVm)tiles.Items[0], ptEnd));
                Assert.Equal(5, tiles.Items.Count);
            }
            finally
            {
                CloseHostWindow(win);
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task LaunchToolView_EditSaveValidation_RejectsInvalidAndSavesValidEdits()
    {
        using var scope = new LaunchViewScope();

        await RunOnWpfStaAsync(async () =>
        {
            var view = new LaunchToolView();
            var win = CreateHostWindow(view);
            try
            {
                var addBtn = FindControl<Button>(view, "AddBtn");
                var editPanel = FindControl<Border>(view, "EditPanel");
                var nameBox = FindControl<TextBox>(view, "NameBox");
                var pathBox = FindControl<TextBox>(view, "PathBox");
                var workDirBox = FindControl<TextBox>(view, "WorkDirBox");
                var tiles = FindControl<System.Windows.Controls.ListBox>(view, "Tiles");

                addBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Visible, editPanel.Visibility);

                // 1) 空目标直接拦截
                pathBox.Text = "   ";
                Assert.False(await view.SaveEditAsync());
                Assert.Equal(Visibility.Visible, editPanel.Visibility);
                Assert.Empty(tiles.Items);

                // 2) 无效目标弹出警告并停留编辑态
                pathBox.Text = "nonexistent_jeffbox_cmd_xyz_12345";
                var invalidTargetTask = view.SaveEditAsync();
                PumpUntil(() => ThemeDialog.IsOpen);
                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();
                Assert.False(await invalidTargetTask);
                Assert.Equal(Visibility.Visible, editPanel.Visibility);
                Assert.Empty(tiles.Items);

                // 3) 有效目标 + 不存在的工作目录弹出警告并拦截
                pathBox.Text = "notepad";
                workDirBox.Text = @"C:\__missing_jeffbox_workdir_99999__";
                var invalidWdTask = view.SaveEditAsync();
                PumpUntil(() => ThemeDialog.IsOpen);
                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();
                Assert.False(await invalidWdTask);
                Assert.Equal(Visibility.Visible, editPanel.Visibility);
                Assert.Empty(tiles.Items);

                // 4) 有效目标 + 留空名称自动推导默认名称并保存
                nameBox.Text = "";
                pathBox.Text = "https://github.com/trending";
                workDirBox.Text = "";
                Assert.True(await view.SaveEditAsync());
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Collapsed, editPanel.Visibility);
                Assert.Single(tiles.Items);
                Assert.Equal("github.com", ((LaunchToolView.TileVm)tiles.Items[0]).Name);

                // 5) 编辑已有项后刷新拼音缓存与持久化
                tiles.SelectedIndex = 0;
                var editBtn = FindControl<Button>(view, "EditBtn");
                editBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Visible, editPanel.Visibility);

                nameBox.Text = "记事本工具";
                pathBox.Text = "notepad";
                Assert.True(await view.SaveEditAsync());
                WpfStaHost.Pump();
                LauncherStorage.Flush();

                var reloaded = LauncherStorage.Load();
                Assert.Single(reloaded.Categories[0].Items);
                Assert.Equal("记事本工具", reloaded.Categories[0].Items[0].Name);
                Assert.Equal("notepad", reloaded.Categories[0].Items[0].Path);

                // 拼音缓存已失效，新名称首字母可直接搜到
                var searchBox = FindControl<TextBox>(view, "SearchBox");
                searchBox.Text = "jsbgj";
                WpfStaHost.Pump();
                Assert.Single(tiles.Items);
            }
            finally
            {
                CloseHostWindow(win);
            }
        });
    }

    [Fact]
    public async Task LaunchToolView_CorruptData_ShowsReadOnlyBannerKeeps5BackupsAndProtectsDisk()
    {
        using var scope = new LaunchViewScope();
        var toolsPath = scope.PathInData("tools.json");

        // 连续 7 次损坏加载验证最多保留 5 份 .corrupt-* 备份
        for (var i = 1; i <= 7; i++)
        {
            File.WriteAllText(toolsPath, $"{{ bad-v{i}");
            LauncherStorage.Load();
            Assert.True(LauncherStorage.LastLoadFailed);
        }
        Assert.Equal(5, Directory.GetFiles(scope.DataDir, "tools.json.corrupt-*").Length);

        const string corruptPayload = "{ broken tools json !!!";
        File.WriteAllText(toolsPath, corruptPayload);

        await RunOnWpfStaAsync(() =>
        {
            var view = new LaunchToolView();
            var win = CreateHostWindow(view);
            try
            {
                var banner = FindControl<Border>(view, "CorruptBanner");
                Assert.True(LauncherStorage.LastLoadFailed);
                Assert.Equal(Visibility.Visible, banner.Visibility);

                // OnShown 弹出一次损坏提醒，再次调用不重复弹窗
                view.OnShown();
                PumpUntil(() => ThemeDialog.IsOpen);
                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();

                view.OnShown();
                WpfStaHost.Pump();
                Assert.False(ThemeDialog.IsOpen);

                // 只读保护下即便添加/保存也不会覆写磁盘损坏文件
                var addBtn = FindControl<Button>(view, "AddBtn");
                addBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                FindControl<TextBox>(view, "PathBox").Text = "notepad";
                var _ = view.SaveEditAsync();
                WpfStaHost.Pump();
                LauncherStorage.Flush();
                Assert.Equal(corruptPayload, File.ReadAllText(toolsPath));
            }
            finally
            {
                CloseHostWindow(win);
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task LaunchToolView_LaunchCount_IncrementsAndSavesOnlyOnSuccess()
    {
        using var scope = new LaunchViewScope();
        LauncherStorage.Save(new LauncherData
        {
            SortByCount = true,
            Categories =
            [
                new LaunchCategory
                {
                    Id = "c1",
                    Name = "常用",
                    Items =
                    [
                        new LaunchItem { Name = "Missing", Path = @"C:\__missing_jeffbox_test_99999__.exe", LaunchCount = 2 },
                        new LaunchItem { Name = "CmdOk", Path = "cmd.exe", Arguments = "/c exit 0", LaunchCount = 1 },
                    ],
                },
            ],
        });

        await RunOnWpfStaAsync(async () =>
        {
            var view = new LaunchToolView();
            var launched = new List<bool>();
            view.Launched += keep => launched.Add(keep);
            var win = CreateHostWindow(view);
            try
            {
                var tiles = FindControl<System.Windows.Controls.ListBox>(view, "Tiles");
                var missingVm = tiles.Items.Cast<LaunchToolView.TileVm>().First(t => t.Name == "Missing");
                var cmdVm = tiles.Items.Cast<LaunchToolView.TileVm>().First(t => t.Name == "CmdOk");

                // 1) 启动失败：LaunchCount 不增、不触发 Launched、不改磁盘
                var failTask = view.LaunchCoreAsync(missingVm, keepOpen: false);
                PumpUntil(() => ThemeDialog.IsOpen);
                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();
                Assert.False(await failTask);
                Assert.Equal(2, missingVm.Item.LaunchCount);
                Assert.Empty(launched);
                LauncherStorage.Flush();
                Assert.Equal(2, LauncherStorage.Load().Categories[0].Items[0].LaunchCount);
                Assert.True(File.Exists(AppLog.LogPath));

                // 2) 启动成功：LaunchCount 增加、按热度重排并落盘
                Assert.True(await view.LaunchCoreAsync(cmdVm, keepOpen: false));
                Assert.Equal(2, cmdVm.Item.LaunchCount);
                Assert.Single(launched);

                Assert.True(await view.LaunchCoreAsync(cmdVm, keepOpen: true));
                Assert.Equal(3, cmdVm.Item.LaunchCount);
                Assert.Equal([false, true], launched);
                Assert.Equal("CmdOk", ((LaunchToolView.TileVm)tiles.Items[0]).Name);

                LauncherStorage.Flush();
                var persisted = LauncherStorage.Load();
                Assert.Equal(3, persisted.Categories[0].Items.First(i => i.Name == "CmdOk").LaunchCount);
                Assert.Equal(2, persisted.Categories[0].Items.First(i => i.Name == "Missing").LaunchCount);
            }
            finally
            {
                CloseHostWindow(win);
            }
        });
    }

    [Fact]
    public async Task LaunchToolView_ReentrancyGuards_And_IconFailureAppLog()
    {
        using var scope = new LaunchViewScope();
        var badPng = scope.PathInData("corrupt.png");
        File.WriteAllText(badPng, "this is not a valid png");

        LauncherStorage.Save(new LauncherData
        {
            Categories =
            [
                new LaunchCategory
                {
                    Id = "c1",
                    Name = "Cat1",
                    Items = [new LaunchItem { Name = "Cmd", Path = "cmd.exe" }],
                },
                new LaunchCategory
                {
                    Id = "c2",
                    Name = "Cat2",
                    Items = [new LaunchItem { Name = "Notepad", Path = "notepad" }],
                },
            ],
        });

        await RunOnWpfStaAsync(async () =>
        {
            var view = new LaunchToolView();
            var win = CreateHostWindow(view);
            try
            {
                var addCatBtn = FindControl<Button>(view, "AddCatBtn");
                var deleteBtn = FindControl<Button>(view, "DeleteBtn");
                var tiles = FindControl<System.Windows.Controls.ListBox>(view, "Tiles");

                // 连续两次点击新建分类，防重入只弹一次对话框
                addCatBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                addCatBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                PumpUntil(() => ThemeDialog.IsOpen);
                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();
                Assert.False(ThemeDialog.IsOpen);

                // 连续两次删除磁贴，防重入只弹一次确认框
                tiles.SelectedIndex = 0;
                deleteBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                deleteBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                PumpUntil(() => ThemeDialog.IsOpen);
                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();
                Assert.False(ThemeDialog.IsOpen);

                // 连续两次调用分类重命名 / 删除，防重入只弹一次框
                var cats = FindControl<System.Windows.Controls.ListBox>(view, "Cats");
                var ctxCatField = typeof(LaunchToolView).GetField("_ctxCat", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var catRenameMethod = typeof(LaunchToolView).GetMethod("CatRename_Click", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var catDeleteMethod = typeof(LaunchToolView).GetMethod("CatDelete_Click", BindingFlags.Instance | BindingFlags.NonPublic)!;

                ctxCatField.SetValue(view, cats.Items[0]);
                catRenameMethod.Invoke(view, [view, new RoutedEventArgs()]);
                catRenameMethod.Invoke(view, [view, new RoutedEventArgs()]);
                PumpUntil(() => ThemeDialog.IsOpen);
                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();
                Assert.False(ThemeDialog.IsOpen);

                catDeleteMethod.Invoke(view, [view, new RoutedEventArgs()]);
                catDeleteMethod.Invoke(view, [view, new RoutedEventArgs()]);
                PumpUntil(() => ThemeDialog.IsOpen);
                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();
                Assert.False(ThemeDialog.IsOpen);
                Assert.Equal(2, cats.Items.Count);

                // 异步自定义图标加载坏文件时记录 AppLog，不静默吞错
                Assert.Null(await IconExtract.GetCustomAsync(badPng));
                Assert.True(File.Exists(AppLog.LogPath));
                Assert.Contains("IconExtract.GetCustom", File.ReadAllText(AppLog.LogPath));
            }
            finally
            {
                CloseHostWindow(win);
            }
        });
    }

    [Fact]
    public async Task IconExtract_StaPool_OnDemandMax2_IdleRecycles_AndStopsOnExit()
    {
        using var scope = new LaunchViewScope();
        IconExtract.StaIdleTimeout = TimeSpan.FromMilliseconds(150);
        Assert.Equal(0, IconExtract.ActiveStaWorkerCount);

        var targets = new[]
        {
            "notepad",
            @"C:\Windows\System32\calc.exe",
            "https://example.com",
            "ms-settings:display",
            @"C:\Windows",
            @"C:\Windows\System32\cmd.exe",
        };
        var results = await Task.WhenAll(targets.Select(t => IconExtract.GetTileIconAsync(t, "")));
        Assert.All(results, bmp => Assert.NotNull(bmp));
        Assert.InRange(IconExtract.ActiveStaWorkerCount, 1, IconExtract.MaxStaWorkers);

        // 空闲超过 StaIdleTimeout 后自动回收至 0
        var deadline = Environment.TickCount64 + 2000;
        while (IconExtract.ActiveStaWorkerCount > 0 && Environment.TickCount64 < deadline)
            await Task.Delay(25);
        Assert.Equal(0, IconExtract.ActiveStaWorkerCount);

        // 回收后再次请求可按需重建，且 StopStaPool 显式停止
        IconExtract.ClearCache();
        IconExtract.StaIdleTimeout = TimeSpan.FromSeconds(30);
        Assert.NotNull(await IconExtract.GetTileIconAsync("notepad", ""));
        Assert.InRange(IconExtract.ActiveStaWorkerCount, 1, IconExtract.MaxStaWorkers);

        IconExtract.StopStaPool(waitMs: 500);
        Assert.Equal(0, IconExtract.ActiveStaWorkerCount);

        // UI 线程退出钩子可绑定与解绑
        WpfStaHost.Run(() =>
        {
            IconExtract.EnsureExitHook();
            Assert.True(IconExtract.IsExitHooked);
            IconExtract.DetachExitHook();
            Assert.False(IconExtract.IsExitHooked);
        });
    }

    [Fact]
    public void LauncherStorage_DisposesDebounceTimer_AndUnbindsExitHook()
    {
        using var scope = new LaunchViewScope();
        var data = new LauncherData
        {
            Categories = [new LaunchCategory { Name = "Test", Items = [new LaunchItem { Name = "N", Path = "notepad" }] }],
        };

        LauncherStorage.ScheduleSave(data);
        Assert.True(LauncherStorage.HasDebounceTimerForTests);
        LauncherStorage.Flush();
        Assert.False(LauncherStorage.HasDebounceTimerForTests);
        Assert.True(File.Exists(scope.PathInData("tools.json")));

        LauncherStorage.ScheduleSave(data);
        Assert.True(LauncherStorage.HasDebounceTimerForTests);
        LauncherStorage.CancelPendingSave();
        Assert.False(LauncherStorage.HasDebounceTimerForTests);

        LauncherStorage.ScheduleSave(data);
        Assert.True(LauncherStorage.HasDebounceTimerForTests);
        LauncherStorage.Save(data);
        Assert.False(LauncherStorage.HasDebounceTimerForTests);

        WpfStaHost.Run(() =>
        {
            LauncherStorage.EnsureExitHook();
            Assert.True(LauncherStorage.IsExitHooked);
            LauncherStorage.DetachExitHook();
            Assert.False(LauncherStorage.IsExitHooked);
        });
    }

    [Fact]
    public async Task LaunchToolView_DarkThemeIconBacking_FocusVisuals_AndAutomationNames()
    {
        using var scope = new LaunchViewScope(theme: Theme.Light);
        var customPng = scope.PathInData("custom.png");
        var iconBmp = CreateSolidIconBitmap(Color.FromArgb(255, 20, 20, 20));
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(iconBmp));
        using (var fs = File.Create(customPng))
            enc.Save(fs);

        LauncherStorage.Save(new LauncherData
        {
            Categories =
            [
                new LaunchCategory
                {
                    Id = "c1",
                    Name = "常用",
                    Items =
                    [
                        new LaunchItem { Name = "WithIcon", Path = "notepad" },
                        new LaunchItem { Name = "NoIcon", Path = "notepad" },
                    ],
                },
            ],
        });

        await RunOnWpfStaAsync(() =>
        {
            var view = new LaunchToolView();
            var win = CreateHostWindow(view);
            try
            {
                var tiles = FindControl<System.Windows.Controls.ListBox>(view, "Tiles");
                var cats = FindControl<System.Windows.Controls.ListBox>(view, "Cats");
                var searchBox = FindControl<TextBox>(view, "SearchBox");

                var vmWithIcon = (LaunchToolView.TileVm)tiles.Items[0];
                var vmNoIcon = (LaunchToolView.TileVm)tiles.Items[1];
                vmWithIcon.Icon = iconBmp;
                vmNoIcon.Icon = null;
                WpfStaHost.Pump();

                var lbiWithIcon = (System.Windows.Controls.ListBoxItem)tiles.ItemContainerGenerator.ContainerFromIndex(0);
                var lbiNoIcon = (System.Windows.Controls.ListBoxItem)tiles.ItemContainerGenerator.ContainerFromIndex(1);
                lbiWithIcon.ApplyTemplate();
                lbiNoIcon.ApplyTemplate();

                var frameWithIcon = FindDescendantByName<Border>(lbiWithIcon, "TileIconFrame");
                var frameNoIcon = FindDescendantByName<Border>(lbiNoIcon, "TileIconFrame");
                Assert.NotNull(frameWithIcon);
                Assert.NotNull(frameNoIcon);

                // 浅色主题下磁贴图标框保持透明
                Assert.Equal(Colors.Transparent, ((SolidColorBrush)frameWithIcon!.Background).Color);

                // 切换到深色主题：有图标磁贴垫浅色底，无图标占位保持透明
                Theme.Apply(Theme.Dark);
                WpfStaHost.Pump();

                var darkTileBg = ((SolidColorBrush)frameWithIcon.Background).Color;
                Assert.True(darkTileBg.A == 255 && RelativeLuminance(darkTileBg) > 0.7,
                    $"Expected light backing in dark mode, got {darkTileBg}");
                Assert.Equal(Colors.Transparent, ((SolidColorBrush)frameNoIcon!.Background).Color);

                // 编辑面板图标预览在深色模式下也垫浅色底
                var addBtn = FindControl<Button>(view, "AddBtn");
                addBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                var editIconPathField = typeof(LaunchToolView).GetField("_editIconPath", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var refreshEditIcon = typeof(LaunchToolView).GetMethod("RefreshEditIcon", BindingFlags.Instance | BindingFlags.NonPublic)!;
                editIconPathField.SetValue(view, customPng);
                refreshEditIcon.Invoke(view, null);
                PumpUntil(() => FindControl<System.Windows.Controls.Image>(view, "IconPreview").Visibility == Visibility.Visible);

                var previewFrame = FindControl<Border>(view, "IconPreviewFrame");
                var previewDarkBg = ((SolidColorBrush)previewFrame.Background).Color;
                Assert.True(RelativeLuminance(previewDarkBg) > 0.7,
                    $"Expected light preview backing in dark mode, got {previewDarkBg}");

                // 交互控件可获焦点、具备 FocusVisualStyle 与 AutomationProperties.Name
                string[] buttons =
                [
                    "AddBtn", "SortBtn", "EditBtn", "DeleteBtn", "SearchClearBtn", "AddCatBtn",
                    "BrowseAppBtn", "BrowseFolderBtn", "BrowseWorkDirBtn", "IconClearBtn",
                    "IconPickBtn", "EditCancelBtn", "EditOkBtn",
                ];
                foreach (var btnName in buttons)
                {
                    var btn = FindControl<Button>(view, btnName);
                    Assert.True(btn.Focusable, $"{btnName} should be focusable");
                    Assert.NotNull(btn.FocusVisualStyle);
                    Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(btn)),
                        $"{btnName} missing AutomationProperties.Name");
                }

                foreach (var name in new[] { "SearchBox", "Cats", "Tiles", "NameBox", "PathBox", "ArgsBox", "WorkDirBox" })
                {
                    var fe = FindControl<FrameworkElement>(view, name);
                    Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(fe)),
                        $"{name} missing AutomationProperties.Name");
                }

                var catItem = (System.Windows.Controls.ListBoxItem)cats.ItemContainerGenerator.ContainerFromIndex(0);
                Assert.True(catItem.Focusable);
                Assert.NotNull(catItem.FocusVisualStyle);
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(catItem)));

                Assert.True(lbiWithIcon.Focusable);
                Assert.NotNull(lbiWithIcon.FocusVisualStyle);
                Assert.Equal("WithIcon", AutomationProperties.GetName(lbiWithIcon));
                Assert.True(lbiWithIcon.Focus());
                WpfStaHost.Pump();
                Assert.True(lbiWithIcon.IsKeyboardFocused);
            }
            finally
            {
                CloseHostWindow(win);
            }
            return Task.CompletedTask;
        });
    }
}

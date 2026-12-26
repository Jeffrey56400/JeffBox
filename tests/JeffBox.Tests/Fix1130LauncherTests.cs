using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using Point = System.Windows.Point;
using ScrollBar = System.Windows.Controls.Primitives.ScrollBar;
using TextBox = System.Windows.Controls.TextBox;

namespace JeffBox.Tests;

/// <summary>发布前修复（快捷启动器组）的回归测试。</summary>
public class Fix1130LauncherTests
{
    sealed class LauncherUiScope : IDisposable
    {
        readonly SandboxScope _sandbox = new();
        readonly string _prevTheme;
        readonly string _prevLang;

        public string DataDir => _sandbox.DataDir;
        public string PathInData(string rel) => _sandbox.PathInData(rel);

        public LauncherUiScope(string lang = "zh", string theme = Theme.Light)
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

    static object? GetField(LaunchToolView view, string name) =>
        typeof(LaunchToolView).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(view);

    static void SetArgProp(object args, string name, object value)
    {
        var type = args.GetType();
        var prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (prop?.GetSetMethod(true) != null)
        {
            prop.SetValue(args, value);
            return;
        }
        // OriginalSource 等 WPF 参数属性没有 setter，退回写支持字段（基类私有字段需沿层级查找）
        var fieldName = $"_{char.ToLowerInvariant(name[0])}{name[1..]}";
        for (var t = type; t != null; t = t.BaseType)
        {
            var field = t.GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null)
            {
                field.SetValue(args, value);
                return;
            }
        }
        throw new MissingFieldException(type.Name, fieldName);
    }

    /// <summary>模拟真实输入：在 target（路由根）上引发鼠标事件，OriginalSource 指向命中测试元素。</summary>
    static void RaiseMouseButton(UIElement target, RoutedEvent routedEvent, MouseButton button,
        UIElement? originalSource = null, int clickCount = 1)
    {
        _ = PresentationSource.FromVisual(target) ?? throw new InvalidOperationException("Element has no PresentationSource");
        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, button)
        {
            RoutedEvent = routedEvent,
        };
        SetArgProp(args, "ClickCount", clickCount);
        if (originalSource != null) SetArgProp(args, "OriginalSource", originalSource);
        target.RaiseEvent(args);
    }

    static void RaiseKey(UIElement target, RoutedEvent routedEvent, Key key, bool isRepeat = false)
    {
        var src = PresentationSource.FromVisual(target) ?? throw new InvalidOperationException("Element has no PresentationSource");
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, src, Environment.TickCount, key)
        {
            RoutedEvent = routedEvent,
        };
        SetArgProp(args, "IsRepeat", isRepeat);
        target.RaiseEvent(args);
    }

    static List<string> CollectTexts(DependencyObject root)
    {
        var result = new List<string>();
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBlock tb && !string.IsNullOrEmpty(tb.Text))
                result.Add(tb.Text);
            result.AddRange(CollectTexts(child));
        }
        return result;
    }

    // ---------- 修复项 1：磁贴拖拽状态机残留 _dragTile/_potentialDrag ----------

    [Fact]
    public async Task LaunchToolView_TilePressState_ResetsOnEveryMouseUpPath()
    {
        using var scope = new LauncherUiScope();
        LauncherStorage.Save(new LauncherData
        {
            Categories =
            [
                new LaunchCategory
                {
                    Id = "c1",
                    Name = "常用",
                    Items = [new LaunchItem { Name = "Cmd", Path = "cmd.exe", Arguments = "/c exit 0" }],
                },
            ],
        });

        await RunOnWpfStaAsync(() =>
        {
            var view = new LaunchToolView();
            var launched = new List<bool>();
            view.Launched += keep => launched.Add(keep);
            var win = CreateHostWindow(view);
            try
            {
                var tiles = FindControl<System.Windows.Controls.ListBox>(view, "Tiles");
                var lbi = (System.Windows.Controls.ListBoxItem)tiles.ItemContainerGenerator.ContainerFromIndex(0);
                Assert.NotNull(lbi);

                // 1) 按下磁贴：进入拖拽预备态
                RaiseMouseButton(tiles, UIElement.PreviewMouseLeftButtonDownEvent, MouseButton.Left, lbi);
                Assert.Equal("Cmd", ((LaunchToolView.TileVm?)GetField(view, "_dragTile"))?.Name);
                Assert.True((bool?)GetField(view, "_potentialDrag"));

                // 2) 在磁贴间隙/磁贴区背景上抬起（Up 命中 Tiles 背景，HitTile==null）：状态必须复位且不启动
                RaiseMouseButton(tiles, UIElement.PreviewMouseLeftButtonUpEvent, MouseButton.Left);
                Assert.Null((LaunchToolView.TileVm?)GetField(view, "_dragTile"));
                Assert.False((bool?)GetField(view, "_potentialDrag"));
                Assert.False((bool?)GetField(view, "_tilePressActive"));
                Assert.Empty(launched);

                RaiseMouseButton(tiles, UIElement.PreviewMouseLeftButtonUpEvent, MouseButton.Left, lbi);
                Assert.Empty(launched);

                // 3) 单击磁贴正常启动：启动一次且抬起后状态同样复位
                RaiseMouseButton(tiles, UIElement.PreviewMouseLeftButtonDownEvent, MouseButton.Left, lbi);
                RaiseMouseButton(tiles, UIElement.PreviewMouseLeftButtonUpEvent, MouseButton.Left, lbi);
                PumpUntil(() => launched.Count == 1);
                Assert.Null((LaunchToolView.TileVm?)GetField(view, "_dragTile"));
                Assert.False((bool?)GetField(view, "_potentialDrag"));
                Assert.False((bool?)GetField(view, "_tilePressActive"));
                Assert.False((bool?)GetField(view, "_wasDragging"));
            }
            finally
            {
                CloseHostWindow(win);
            }
            return Task.CompletedTask;
        });
    }

    // ---------- 修复项 2：启动失败弹窗正文错用「导入失败」文案 ----------

    [Fact]
    public async Task LaunchToolView_LaunchFailureDialog_UsesDedicatedBodyNotImportFailed()
    {
        using var scope = new LauncherUiScope();
        const string missingPath = @"C:\__missing_jeffbox_test_9__.exe";
        LauncherStorage.Save(new LauncherData
        {
            Categories =
            [
                new LaunchCategory
                {
                    Id = "c1",
                    Name = "常用",
                    Items = [new LaunchItem { Name = "Missing", Path = missingPath }],
                },
            ],
        });

        await RunOnWpfStaAsync(async () =>
        {
            var view = new LaunchToolView();
            var win = CreateHostWindow(view);
            try
            {
                var tiles = FindControl<System.Windows.Controls.ListBox>(view, "Tiles");
                var vm = (LaunchToolView.TileVm)tiles.Items[0];

                var task = view.LaunchCoreAsync(vm, keepOpen: false);
                PumpUntil(() => ThemeDialog.IsOpen);

                var texts = CollectTexts(win);
                Assert.Contains(Loc.F("Launcher.LaunchFailedBody", missingPath), texts);
                Assert.DoesNotContain(Loc.Get("ImportFailed"), texts);

                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();
                Assert.False(await task);
            }
            finally
            {
                CloseHostWindow(win);
            }
        });
    }

    // ---------- 修复项 3：磁贴无连击/连按防护 ----------

    /// <summary>让启动尝试后弹窗出现（若本次尝试真的发生），返回是否出现</summary>
    static bool TryPumpDialog(int rounds = 14)
    {
        for (var i = 0; i < rounds && !ThemeDialog.IsOpen; i++)
        {
            WpfStaHost.Pump();
            Thread.Sleep(15);
        }
        return ThemeDialog.IsOpen;
    }

    [Fact]
    public async Task LaunchToolView_DoubleClickUp_AndEnterRepeat_LaunchOnlyOnce()
    {
        using var scope = new LauncherUiScope();
        const string missingPath = @"C:\__missing_jeffbox_test_9__.exe";
        LauncherStorage.Save(new LauncherData
        {
            Categories =
            [
                new LaunchCategory
                {
                    Id = "c1",
                    Name = "常用",
                    Items = [new LaunchItem { Name = "Missing", Path = missingPath }],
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
                var lbi = (System.Windows.Controls.ListBoxItem)tiles.ItemContainerGenerator.ContainerFromIndex(0);
                var searchBox = FindControl<TextBox>(view, "SearchBox");

                // 1) 双击磁贴：第二次抬起（ClickCount=2）不再发起启动
                RaiseMouseButton(tiles, UIElement.PreviewMouseLeftButtonDownEvent, MouseButton.Left, lbi, 1);
                RaiseMouseButton(tiles, UIElement.PreviewMouseLeftButtonUpEvent, MouseButton.Left, lbi, 1);
                Assert.True(TryPumpDialog(), "第一次单击应尝试启动并弹出失败提示");
                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();

                RaiseMouseButton(tiles, UIElement.PreviewMouseLeftButtonDownEvent, MouseButton.Left, lbi, 2);
                RaiseMouseButton(tiles, UIElement.PreviewMouseLeftButtonUpEvent, MouseButton.Left, lbi, 2);
                Assert.False(TryPumpDialog(), "双击的第二次抬起不应再次启动");
                WpfStaHost.Pump();

                // 2) 磁贴上按住 Enter（IsRepeat）：重复按键不再启动
                RaiseKey(lbi, UIElement.KeyDownEvent, Key.Enter);
                Assert.True(TryPumpDialog(), "首次 Enter 应尝试启动并弹出失败提示");
                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();

                RaiseKey(lbi, UIElement.KeyDownEvent, Key.Enter, isRepeat: true);
                Assert.False(TryPumpDialog(), "Enter 自动重复不应再次启动");
                WpfStaHost.Pump();

                // 3) 搜索框按住 Enter（IsRepeat）：重复按键不再启动
                searchBox.Focus();
                WpfStaHost.Pump();
                RaiseKey(searchBox, UIElement.PreviewKeyDownEvent, Key.Enter);
                Assert.True(TryPumpDialog(), "搜索框首次 Enter 应尝试启动并弹出失败提示");
                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();

                RaiseKey(searchBox, UIElement.PreviewKeyDownEvent, Key.Enter, isRepeat: true);
                Assert.False(TryPumpDialog(), "搜索框 Enter 自动重复不应再次启动");

                Assert.Equal(0, ((LaunchToolView.TileVm)tiles.Items[0]).Item.LaunchCount);
            }
            finally
            {
                CloseHostWindow(win);
            }
            return Task.CompletedTask;
        });
    }

    // ---------- 修复项 4：纯数字载荷的自定义协议目标被判 Invalid ----------

    [Theory]
    [InlineData("tel:10086")]
    [InlineData("itms:123456")]
    public void LauncherTarget_NumericPayloadProtocol_ClassifiesAsProtocol(string target)
    {
        Assert.Equal(LaunchTargetKind.Protocol, LauncherTarget.Classify(target, out _, out _));
    }

    [Theory]
    [InlineData("localhost:8080")]
    [InlineData("example.com:8080")]
    public void LauncherTarget_HostPortForm_StillInvalid(string target)
    {
        Assert.Equal(LaunchTargetKind.Invalid, LauncherTarget.Classify(target, out _, out _));
    }

    [Fact]
    public async Task LaunchToolView_SaveNumericPayloadProtocol_Succeeds()
    {
        using var scope = new LauncherUiScope();

        await RunOnWpfStaAsync(async () =>
        {
            var view = new LaunchToolView();
            var win = CreateHostWindow(view);
            try
            {
                var addBtn = FindControl<Button>(view, "AddBtn");
                var pathBox = FindControl<TextBox>(view, "PathBox");
                var tiles = FindControl<System.Windows.Controls.ListBox>(view, "Tiles");

                addBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                pathBox.Text = "tel:10086";

                // 若被判 Invalid 会弹「目标无效」并停留编辑态；先探测弹窗避免无限等待
                var saveTask = view.SaveEditAsync();
                Assert.False(TryPumpDialog(rounds: 20), "tel:10086 不应被判为无效目标而弹出提示");
                Assert.True(await saveTask);
                WpfStaHost.Pump();
                Assert.Single(tiles.Items);
                Assert.Equal("tel:10086", ((LaunchToolView.TileVm)tiles.Items[0]).Item.Path);

                LauncherStorage.Flush();
                Assert.Equal("tel:10086", LauncherStorage.Load().Categories[0].Items[0].Path);
            }
            finally
            {
                CloseHostWindow(win);
            }
        });
    }

    // ---------- 修复项 5：file:// UNC 形式的目标不支持 ----------

    [Fact]
    public void LauncherTarget_FileUriUncForm_LocalPathIsUncWithoutTouchingDisk()
    {
        // 纯逻辑（不触盘、不依赖网络）：file://host/share/x 的 LocalPath 即 \\host\share\x，
        // Classify 正是对这个 LocalPath 做 Directory/File.Exists 探测
        var uri = new Uri("file://host/share/x", UriKind.Absolute);
        Assert.True(uri.IsUnc);
        Assert.Equal(@"\\host\share\x", uri.LocalPath);
    }

    [Fact]
    public void LauncherTarget_FileUriWithUncHost_ClassifiesSameAsDirectUnc()
    {
        // 只探测本机的管理共享（环回 SMB），不访问网络上的其它主机。可达与否只决定预期值而非前置断言：
        // 非提升令牌（UAC 过滤）、关闭管理共享或 Server 服务停止的机器上它不可达，此时两种写法都应判 Invalid
        var machine = Environment.MachineName;
        var adminShareDir = $@"\\{machine}\C$\Windows";
        var reachable = System.IO.Directory.Exists(adminShareDir);

        // file://机器名/C$/Windows 与直接写 UNC 必须识别成同一结果（此前 file:// 形式被判 Invalid）
        var fileUriKind = LauncherTarget.Classify($"file://{machine}/C$/Windows", out _, out var fileUriResolved);
        var directKind = LauncherTarget.Classify(adminShareDir, out _, out var directResolved);
        var expected = reachable ? LaunchTargetKind.Directory : LaunchTargetKind.Invalid;
        Assert.Equal(expected, fileUriKind);
        Assert.Equal(directKind, fileUriKind);
        if (reachable)
        {
            // 注：Uri 会把主机名归一化为小写，路径比较按 Windows 惯例忽略大小写
            Assert.Equal(adminShareDir, fileUriResolved, ignoreCase: true);
            Assert.Equal(directResolved, fileUriResolved, ignoreCase: true);
        }
        else
        {
            Assert.Null(fileUriResolved);
            Assert.Null(directResolved);
        }

        // 不存在的 UNC 主机：file:// 形式与 UNC 直写判成一致（Invalid），不因写法不同而漂移
        Assert.Equal(LaunchTargetKind.Invalid, LauncherTarget.Classify(@"\\no-such-host-jeffbox\share\tool.exe", out _, out _));
        Assert.Equal(LaunchTargetKind.Invalid, LauncherTarget.Classify("file://no-such-host-jeffbox/share/tool.exe", out _, out _));
    }

    // ---------- 修复项 6：手动添加/编辑不去重目标 ----------

    [Fact]
    public async Task LaunchToolView_SaveEdit_DedupesTargetWithinCategory()
    {
        using var scope = new LauncherUiScope();
        // 尾部分隔符用例必须用目录：Directory.Exists 容忍尾部反斜杠，能真正走到 SameLaunchPath；
        // 文件路径带尾部反斜杠会被 Classify 判 Invalid，弹的是「目标无效」而非查重提示
        var probeDir = scope.PathInData("probe-dir");
        System.IO.Directory.CreateDirectory(probeDir);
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
                        new LaunchItem { Name = "NpFile", Path = @"C:\Windows\notepad.exe" },
                        new LaunchItem { Name = "ProbeDir", Path = probeDir },
                    ],
                },
                new LaunchCategory { Id = "c2", Name = "开发", Items = [] },
            ],
        });

        await RunOnWpfStaAsync(async () =>
        {
            var view = new LaunchToolView();
            var win = CreateHostWindow(view);
            try
            {
                var addBtn = FindControl<Button>(view, "AddBtn");
                var editBtn = FindControl<Button>(view, "EditBtn");
                var pathBox = FindControl<TextBox>(view, "PathBox");
                var nameBox = FindControl<TextBox>(view, "NameBox");
                var tiles = FindControl<System.Windows.Controls.ListBox>(view, "Tiles");
                var cats = FindControl<System.Windows.Controls.ListBox>(view, "Cats");

                // 1) 新增与已有目标同路径（忽略大小写）→ 弹重复提示，拒绝保存
                addBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                pathBox.Text = "NOTEPAD";
                var dupTask = view.SaveEditAsync();
                Assert.True(TryPumpDialog(), "同分类重复目标应弹出重复提示");
                var texts = CollectTexts(win);
                Assert.Contains(Loc.F("Launcher.DuplicateTarget", "NOTEPAD"), texts);
                Assert.DoesNotContain(Loc.F("Launcher.InvalidTarget", "NOTEPAD"), texts);
                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();
                Assert.False(await dupTask);
                Assert.Equal(3, tiles.Items.Count);

                // 2) 与拖入风格的原样路径重复（尾部反斜杠差异）→ 同样查重
                addBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                var dirWithSlash = probeDir + @"\";
                pathBox.Text = dirWithSlash;
                var dupTask2 = view.SaveEditAsync();
                Assert.True(TryPumpDialog(), "尾部分隔符差异的同目标也应弹出重复提示");
                texts = CollectTexts(win);
                Assert.Contains(Loc.F("Launcher.DuplicateTarget", dirWithSlash), texts);
                Assert.DoesNotContain(Loc.F("Launcher.InvalidTarget", dirWithSlash), texts);
                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();
                Assert.False(await dupTask2);
                Assert.Equal(3, tiles.Items.Count);

                // 3) 编辑改为同分类另一项的路径 → 拒绝
                tiles.SelectedIndex = 0;
                WpfStaHost.Pump();
                editBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                pathBox.Text = @"C:\Windows\notepad.exe";
                var dupTask3 = view.SaveEditAsync();
                Assert.True(TryPumpDialog(), "编辑为同分类他人路径应弹出重复提示");
                texts = CollectTexts(win);
                Assert.Contains(Loc.F("Launcher.DuplicateTarget", @"C:\Windows\notepad.exe"), texts);
                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();
                Assert.False(await dupTask3);

                // 4) 编辑保持自身路径不变（只改名）→ 允许
                pathBox.Text = "notepad";
                nameBox.Text = "记事本改名";
                var keepTask = view.SaveEditAsync();
                Assert.False(TryPumpDialog(), "保留自身路径的编辑不应弹重复提示");
                Assert.True(await keepTask);
                WpfStaHost.Pump();

                // 5) 跨分类同路径允许保存（查重仅限同分类）
                cats.SelectedIndex = 1;
                WpfStaHost.Pump();
                addBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                pathBox.Text = "notepad";
                var otherCatTask = view.SaveEditAsync();
                Assert.False(TryPumpDialog(), "不同分类的同路径不应弹重复提示");
                Assert.True(await otherCatTask);
                WpfStaHost.Pump();
                Assert.Single(tiles.Items);
            }
            finally
            {
                CloseHostWindow(win);
            }
        });
    }

    // ---------- 修复项 7：磁贴聚焦时 Backspace 总删搜索词末字符 ----------

    [Fact]
    public async Task LaunchToolView_TileBackspace_DeletesBeforeRecordedCaret()
    {
        using var scope = new LauncherUiScope();
        LauncherStorage.Save(new LauncherData
        {
            Categories =
            [
                new LaunchCategory
                {
                    Id = "c1",
                    Name = "常用",
                    Items = [new LaunchItem { Name = "Cmd", Path = "cmd.exe", Arguments = "/c exit 0" }],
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
                var searchBox = FindControl<TextBox>(view, "SearchBox");

                // 1) 光标停在搜索词中间：删除光标前字符而非末字符，光标保持位置
                searchBox.Text = "abcdef";
                searchBox.CaretIndex = 3;
                tiles.Focus();
                WpfStaHost.Pump();
                RaiseKey(tiles, UIElement.KeyDownEvent, Key.Back);
                WpfStaHost.Pump();
                Assert.Equal("abdef", searchBox.Text);
                Assert.Equal(2, searchBox.CaretIndex);
                Assert.True(searchBox.IsKeyboardFocusWithin);

                // 2) 有选区时删除选区
                searchBox.Text = "abcdef";
                searchBox.Select(1, 2);
                tiles.Focus();
                WpfStaHost.Pump();
                RaiseKey(tiles, UIElement.KeyDownEvent, Key.Back);
                WpfStaHost.Pump();
                Assert.Equal("adef", searchBox.Text);
                Assert.Equal(1, searchBox.CaretIndex);

                // 3) 光标已在开头：不删字符，仅回到搜索框
                searchBox.Text = "abc";
                searchBox.CaretIndex = 0;
                tiles.Focus();
                WpfStaHost.Pump();
                RaiseKey(tiles, UIElement.KeyDownEvent, Key.Back);
                WpfStaHost.Pump();
                Assert.Equal("abc", searchBox.Text);
                Assert.True(searchBox.IsKeyboardFocusWithin);
            }
            finally
            {
                CloseHostWindow(win);
            }
            return Task.CompletedTask;
        });
    }

    // ---------- 修复项 8：搜索态下把文件拖到分类页签后界面零反馈 ----------

    [Fact]
    public async Task LaunchToolView_DropFileOnCatTabWhileSearching_ClearsSearchForFeedback()
    {
        using var scope = new LauncherUiScope();
        var exePath = scope.PathInData("notes-app.exe");
        await System.IO.File.WriteAllTextAsync(exePath, "placeholder");

        LauncherStorage.Save(new LauncherData
        {
            Categories =
            [
                new LaunchCategory
                {
                    Id = "c1",
                    Name = "常用",
                    Items = [new LaunchItem { Name = "记事本", Path = "notepad" }],
                },
                new LaunchCategory
                {
                    Id = "c2",
                    Name = "开发",
                    Items = [new LaunchItem { Name = "VS Code", Path = "cmd.exe", Arguments = "/c exit 0" }],
                },
            ],
        });

        await RunOnWpfStaAsync(() =>
        {
            var view = new LaunchToolView();
            var win = CreateHostWindow(view);
            try
            {
                var cats = FindControl<System.Windows.Controls.ListBox>(view, "Cats");
                var searchBox = FindControl<TextBox>(view, "SearchBox");
                var scopeTb = FindControl<TextBlock>(view, "SearchScopeTb");

                // 进入跨分类搜索态
                searchBox.Text = "note";
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Visible, scopeTb.Visibility);

                // 把文件拖到第二个分类页签上（target != _curCat）
                var tab2 = (System.Windows.Controls.ListBoxItem)cats.ItemContainerGenerator.ContainerFromIndex(1);
                Assert.NotNull(tab2);
                var data = new DataObject();
                data.SetData(DataFormats.FileDrop, new[] { exePath });
                // .NET 9 起 DragEventArgs 的构造函数为 internal，测试经反射构造
                var args = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs),
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
                    [data, DragDropKeyStates.LeftMouseButton, DragDropEffects.Copy | DragDropEffects.Move, cats, new Point(20, 20)],
                    null)!;
                args.RoutedEvent = UIElement.DropEvent;
                SetArgProp(args, "OriginalSource", tab2);
                SetArgProp(args, "OriginalSource", tab2);
                cats.RaiseEvent(args);
                WpfStaHost.Pump();

                // 与拖到磁贴区同口径：清空搜索给出可见反馈
                Assert.Equal("", searchBox.Text);
                Assert.Equal(Visibility.Collapsed, scopeTb.Visibility);

                // 文件已写入目标分类并落盘
                LauncherStorage.Flush();
                var reloaded = LauncherStorage.Load();
                Assert.Contains(reloaded.Categories.First(c => c.Id == "c2").Items, i => i.Path == exePath);
            }
            finally
            {
                CloseHostWindow(win);
            }
            return Task.CompletedTask;
        });
    }

    // ---------- 修复项 9：慢校验期间切分类，新增磁贴落入另一分类 ----------

    [Fact]
    public async Task LaunchToolView_SaveEditSwitchCategoryDuringValidation_TileLandsInCategoryAtOkTime()
    {
        using var scope = new LauncherUiScope();
        LauncherStorage.Save(new LauncherData
        {
            Categories =
            [
                new LaunchCategory { Id = "c1", Name = "常用", Items = [] },
                new LaunchCategory
                {
                    Id = "c2",
                    Name = "开发",
                    Items = [new LaunchItem { Name = "VS Code", Path = "cmd.exe", Arguments = "/c exit 0" }],
                },
            ],
        });

        await RunOnWpfStaAsync(async () =>
        {
            var view = new LaunchToolView();
            var win = CreateHostWindow(view);
            try
            {
                var addBtn = FindControl<Button>(view, "AddBtn");
                var pathBox = FindControl<TextBox>(view, "PathBox");
                var cats = FindControl<System.Windows.Controls.ListBox>(view, "Cats");

                // 在分类 c1 打开「添加」面板
                addBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                pathBox.Text = "notepad";

                // SaveEditAsync 同步执行到 await（Task.Run 校验）；趁校验未回派发器，同步切到 c2
                var saveTask = view.SaveEditAsync();
                cats.SelectedIndex = 1;
                WpfStaHost.Pump();
                Assert.Equal(1, cats.SelectedIndex); // 校验期间已切到第二分类

                PumpUntil(() => saveTask.IsCompleted);
                Assert.True(await saveTask);

                // 新磁贴应落入点击确定时的分类 c1，而不是校验完成时的 c2
                LauncherStorage.Flush();
                var reloaded = LauncherStorage.Load();
                var c1 = reloaded.Categories.First(c => c.Id == "c1");
                var c2 = reloaded.Categories.First(c => c.Id == "c2");
                Assert.Single(c1.Items);
                Assert.Equal("notepad", c1.Items[0].Path);
                Assert.Single(c2.Items); // c2 保持原有内容
            }
            finally
            {
                CloseHostWindow(win);
            }
        });
    }

    // ---------- 修复项 10：PATH 命令启动应使用解析到的绝对路径，而非按当前目录优先的 ShellExecute ----------

    [Fact]
    public void LauncherTarget_ResolveCommandOnPath_IgnoresCurrentDirectory()
    {
        using var scope = new LauncherUiScope();
        var cwd = scope.PathInData("cwd");
        System.IO.Directory.CreateDirectory(cwd);
        // 当前目录放同名程序与 CWD 独有命令，解析都不应被其影响
        System.IO.File.WriteAllText(System.IO.Path.Combine(cwd, "cmd.exe"), "not a real pe");
        System.IO.File.WriteAllText(System.IO.Path.Combine(cwd, "jeffbox_cwd_probe"), "not on PATH");

        var prevCwd = Environment.CurrentDirectory;
        Environment.CurrentDirectory = cwd;
        try
        {
            // PATH 上的命令解析为绝对路径，且不是当前目录下的同名副本
            var resolvedCmd = LauncherTarget.ResolveCommandOnPath("cmd");
            Assert.NotNull(resolvedCmd);
            Assert.False(resolvedCmd.StartsWith(cwd, StringComparison.OrdinalIgnoreCase),
                "解析结果不应命中当前目录下的同名程序");

            // 只存在于当前目录的命令不参与解析（保存时的 PATH 语义如此，启动时保持一致）
            Assert.Null(LauncherTarget.ResolveCommandOnPath("jeffbox_cwd_probe"));
        }
        finally
        {
            Environment.CurrentDirectory = prevCwd;
        }
    }

    /// <summary>修复引入的启动目标解析入口（PATH 命令 → 绝对路径，解析不到退回原值）</summary>
    [Fact]
    public void LaunchToolView_ResolveLaunchTarget_ResolvesBareCommandsIgnoringCwd()
    {
        using var scope = new LauncherUiScope();
        var mi = typeof(LaunchToolView).GetMethod("ResolveLaunchTarget",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(mi);

        var cwd = scope.PathInData("cwd");
        System.IO.Directory.CreateDirectory(cwd);
        // 前提：powershell 在 PATH 上（Windows 标准配置）
        var realPs = LauncherTarget.ResolveCommandOnPath("powershell");
        Assert.NotNull(realPs);
        System.IO.File.Copy(realPs, System.IO.Path.Combine(cwd, "powershell.exe"), overwrite: true);

        var prevCwd = Environment.CurrentDirectory;
        Environment.CurrentDirectory = cwd;
        try
        {
            // PATH 命令解析为绝对可执行文件，绝不命中当前目录下的同名副本
            var resolved = (string)mi.Invoke(null, ["powershell"])!;
            Assert.Equal(realPs, resolved, ignoreCase: true);

            // 解析不到的裸命令退回原值；含路径分隔符/冒号的形式原样返回
            Assert.Equal("no_such_bare_cmd_jeffbox", mi.Invoke(null, ["no_such_bare_cmd_jeffbox"]));
            Assert.Equal(@"C:\Windows\notepad.exe", mi.Invoke(null, [@"C:\Windows\notepad.exe"]));
            Assert.Equal("https://example.com", mi.Invoke(null, ["https://example.com"]));
        }
        finally
        {
            Environment.CurrentDirectory = prevCwd;
        }
    }

    [Fact]
    public async Task LaunchToolView_LaunchPathCommand_UsesResolvedPathNotCwdDecoy()
    {
        using var scope = new LauncherUiScope();
        // 前提：powershell 在 PATH 上（Windows 标准配置），解析到真实可执行文件
        var realPs = LauncherTarget.ResolveCommandOnPath("powershell");
        Assert.NotNull(realPs);

        // 在 JeffBox 进程当前目录放一个 powershell.exe 的完整副本（合法 PE，避免系统错误弹窗）：
        // 若启动仍按 ShellExecute（当前目录优先），运行的就是这个副本
        var decoyDir = scope.PathInData("cwd");
        System.IO.Directory.CreateDirectory(decoyDir);
        var decoyPs = System.IO.Path.Combine(decoyDir, "powershell.exe");
        System.IO.File.Copy(realPs, decoyPs, overwrite: true);
        var marker = scope.PathInData("launched-from.txt");
        var arguments = $"-NoProfile -Command \"[System.Diagnostics.Process]::GetCurrentProcess().MainModule.FileName | Out-File '{marker}'\"";

        LauncherStorage.Save(new LauncherData
        {
            Categories =
            [
                new LaunchCategory
                {
                    Id = "c1",
                    Name = "常用",
                    Items = [new LaunchItem { Name = "PS", Path = "powershell", Arguments = arguments }],
                },
            ],
        });

        await RunOnWpfStaAsync(async () =>
        {
            var view = new LaunchToolView();
            var win = CreateHostWindow(view);
            var prevCwd = Environment.CurrentDirectory;
            // 本机设置了 NoDefaultCurrentDirectoryInExePath=1（已加固的特例环境），
            // 临时移除以复现普通用户机器上「当前目录参与 ShellExecute 解析」的真实场景
            var prevFlag = Environment.GetEnvironmentVariable("NoDefaultCurrentDirectoryInExePath");
            Environment.SetEnvironmentVariable("NoDefaultCurrentDirectoryInExePath", null);
            Environment.CurrentDirectory = decoyDir;
            try
            {
                var tiles = FindControl<System.Windows.Controls.ListBox>(view, "Tiles");
                var vm = (LaunchToolView.TileVm)tiles.Items[0];

                // 不能直接 await：启动失败会弹出模态提示且无人关闭，只能等 CI 的 25 秒挂起超时把整个测试宿主杀掉。
                // 与同文件其它启动用例一致，先探测「完成或弹窗」；弹窗打开时关闭它并给出明确失败
                var launchTask = view.LaunchCoreAsync(vm, keepOpen: false);
                try
                {
                    PumpUntil(() => launchTask.IsCompleted || ThemeDialog.IsOpen, timeoutMs: 10000);
                }
                catch (TimeoutException)
                {
                    Assert.Fail("启动在 10 秒内既未完成也未弹出失败提示（Process.Start 挂起）");
                }
                if (!launchTask.IsCompleted)
                {
                    var texts = CollectTexts(win);
                    Assert.True(ThemeDialog.TryHandleEscape(), "启动未完成但没有可关闭的弹窗");
                    WpfStaHost.Pump();
                    Assert.False(await launchTask, "启动失败后 LaunchCoreAsync 应返回 false");
                    Assert.Fail($"PATH 命令启动失败：{string.Join(" | ", texts)}");
                }
                Assert.True(await launchTask, "PATH 命令应能启动");
                Assert.Equal(1, vm.Item.LaunchCount);

                // 等待被启动进程写出自身镜像路径（powershell 启动约 1~2 秒）；上限 10 秒，不占满 CI 的挂起预算
                var deadline = Environment.TickCount64 + 10000;
                string? launchedFrom = null;
                while (Environment.TickCount64 < deadline)
                {
                    try
                    {
                        using var stream = System.IO.File.Open(marker, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.None);
                        using var reader = new System.IO.StreamReader(stream);
                        launchedFrom = reader.ReadToEnd().Trim().Trim('\'', '"');
                        if (!string.IsNullOrEmpty(launchedFrom)) break;
                    }
                    catch (System.IO.IOException) { }
                    Thread.Sleep(50);
                }
                Assert.False(string.IsNullOrEmpty(launchedFrom), "The marker file was not ready in time.");

                // 运行的必须是 PATH 解析到的绝对路径，而不是当前目录下的副本
                Assert.Equal(realPs, launchedFrom, ignoreCase: true);
                Assert.False(launchedFrom.StartsWith(decoyDir, StringComparison.OrdinalIgnoreCase),
                    $"启动命中了当前目录的副本：{launchedFrom}");
            }
            finally
            {
                Environment.CurrentDirectory = prevCwd;
                Environment.SetEnvironmentVariable("NoDefaultCurrentDirectoryInExePath", prevFlag);
                CloseHostWindow(win);
            }
        });
    }

    // ---------- 修复项 11：分类页签栏横向溢出后无法滚动 ----------

    [Fact]
    public async Task LaunchToolView_CatTabScroller_HasHorizontalScrollBarAndScrollsWhenOverflow()
    {
        using var scope = new LauncherUiScope();
        // 8 个长名分类在 620px 宽窗口内必然横向溢出
        var cats = Enumerable.Range(1, 8)
            .Select(i => new LaunchCategory { Id = $"c{i}", Name = $"分类页签{i}一二三四五六七", Items = new List<LaunchItem>() })
            .ToList();
        LauncherStorage.Save(new LauncherData { Categories = cats });

        await RunOnWpfStaAsync(() =>
        {
            var view = new LaunchToolView();
            var win = CreateHostWindow(view);
            try
            {
                var scroller = FindControl<ScrollViewer>(view, "CatScroller");
                scroller.ApplyTemplate();

                // 模板必须提供横向滚动条（App.xaml 全局模板只含纵向）
                var hbar = scroller.Template.FindName("PART_HorizontalScrollBar", scroller) as ScrollBar;
                Assert.NotNull(hbar);

                scroller.UpdateLayout();
                WpfStaHost.Pump();
                Assert.True(scroller.ScrollableWidth > 0, "8 个长名分类应超出窗口宽度产生横向溢出");
                Assert.Equal(Visibility.Visible, hbar.Visibility);

                // 可以横向滚动，且滚动条与视口同步
                scroller.ScrollToHorizontalOffset(scroller.ScrollableWidth);
                scroller.UpdateLayout();
                WpfStaHost.Pump();
                Assert.True(scroller.HorizontalOffset > 0, "应能横向滚动到末尾");
                Assert.True(hbar.Value > 0, "横向滚动条取值应随滚动同步");

                scroller.ScrollToHome();
                scroller.UpdateLayout();
                WpfStaHost.Pump();
                Assert.Equal(0, scroller.HorizontalOffset);
            }
            finally
            {
                CloseHostWindow(win);
            }
            return Task.CompletedTask;
        });
    }
}

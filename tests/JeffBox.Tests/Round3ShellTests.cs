using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace JeffBox.Tests;

public class Round3ShellTests
{
    static Native.RECT RectPx(int l, int t, int r, int b) =>
        new() { left = l, top = t, right = r, bottom = b };

    static Native.POINT PtPx(int x, int y) =>
        new() { x = x, y = y };

    // ---------- 1. ShutdownCoordinator & SaveWindowBounds ----------

    [Fact]
    public void ShutdownCoordinator_HandlesTrayConfirmVisibilityAndReentrancy()
    {
        var sc = new ShutdownCoordinator();

        // MinimizeToTray 且未强制退出 -> 隐藏到托盘
        var a1 = sc.BeginClosing(minimizeToTray: true, hasDirtyMd: true, isWindowVisibleAndNotMinimized: true, out var show1);
        Assert.Equal(CloseAction.HideToTray, a1);
        Assert.False(show1);

        // 托盘退出且窗口隐藏 + 未保存 MD -> 拦截关闭并要求先 ShowFromTray
        sc.ForceExit = true;
        var a2 = sc.BeginClosing(minimizeToTray: true, hasDirtyMd: true, isWindowVisibleAndNotMinimized: false, out var show2);
        Assert.Equal(CloseAction.PromptConfirm, a2);
        Assert.True(show2);
        Assert.True(sc.IsConfirming);

        // 确认弹窗期间再次点击退出或遇到 SessionEnding -> 重入锁直接拦截
        var a3 = sc.BeginClosing(minimizeToTray: true, hasDirtyMd: true, isWindowVisibleAndNotMinimized: true, out var show3);
        Assert.Equal(CloseAction.CancelInProgress, a3);
        Assert.False(show3);
        Assert.Equal(SessionEndingAction.CancelInProgress, sc.BeginSessionEnding(hasDirtyMd: true));

        // 用户取消退出 -> 解锁并复位 ForceExit
        sc.CompleteConfirmation(confirmed: false);
        Assert.False(sc.IsConfirming);
        Assert.False(sc.ForceExit);
        Assert.False(sc.MdCloseConfirmed);

        // 再次强制退出且用户确认保存/放弃 -> 下轮 BeginClosing 直接 AllowClose
        sc.ForceExit = true;
        var a4 = sc.BeginClosing(minimizeToTray: true, hasDirtyMd: true, isWindowVisibleAndNotMinimized: true, out var show4);
        Assert.Equal(CloseAction.PromptConfirm, a4);
        Assert.False(show4);

        sc.CompleteConfirmation(confirmed: true);
        Assert.False(sc.IsConfirming);
        Assert.True(sc.MdCloseConfirmed);

        var a5 = sc.BeginClosing(minimizeToTray: true, hasDirtyMd: true, isWindowVisibleAndNotMinimized: true, out _);
        Assert.Equal(CloseAction.AllowClose, a5);
    }

    [Fact]
    public void ShutdownCoordinator_SessionEnding_PromptsOnlyOnceWhenDirty()
    {
        var sc = new ShutdownCoordinator();
        Assert.Equal(SessionEndingAction.CancelAndPrompt, sc.BeginSessionEnding(hasDirtyMd: true));
        Assert.True(sc.ForceExit);

        var scClean = new ShutdownCoordinator();
        Assert.Equal(SessionEndingAction.AllowSessionEnd, scClean.BeginSessionEnding(hasDirtyMd: false));
        Assert.True(scClean.IsClosingCommitted);
    }

    [Fact]
    public void ShutdownCoordinator_ShouldSaveWindowBounds_SkipsMinimizedAndSentinel()
    {
        Assert.False(ShutdownCoordinator.ShouldSaveWindowBounds(WindowState.Minimized, new Rect(100, 100, 620, 680)));
        Assert.False(ShutdownCoordinator.ShouldSaveWindowBounds(WindowState.Normal, new Rect(-32000, -32000, 160, 28)));
        Assert.False(ShutdownCoordinator.ShouldSaveWindowBounds(WindowState.Normal, new Rect(double.NaN, 100, 620, 680)));
        Assert.False(ShutdownCoordinator.ShouldSaveWindowBounds(WindowState.Normal, new Rect(100, 100, 0, 680)));

        // 左侧副屏允许合法负坐标
        Assert.True(ShutdownCoordinator.ShouldSaveWindowBounds(WindowState.Normal, new Rect(-1920, 40, 620, 680)));
        Assert.True(ShutdownCoordinator.ShouldSaveWindowBounds(WindowState.Maximized, new Rect(100, 80, 620, 680)));
    }

    // ---------- 2. 窗口边界、多显示器与 DPI 纯函数 ----------

    [Fact]
    public void WindowBounds_ComputeOpenPosition_ScalesByTargetDpiBeforeClamping()
    {
        // 从 100% 屏 (96 DPI, 620x680) 呼出到右侧 150% 屏 (144 DPI, 1920..3840 x 0..1040)
        // 目标屏换算后窗口尺寸为 930x1020；光标靠近右下角 (3800, 1000) 时不应溢出或压任务栏
        var targetWork = RectPx(1920, 0, 3840, 1040);
        var posNear = WindowBounds.ComputeOpenPosition(
            targetWork, PtPx(3800, 1000),
            currentWidthPx: 620, currentHeightPx: 680,
            sourceDpi: 96, targetDpi: 144, mode: "near");

        Assert.Equal(930, posNear.Width);
        Assert.Equal(1020, posNear.Height);
        Assert.True(posNear.Left >= targetWork.left);
        Assert.True(posNear.Top >= targetWork.top);
        Assert.True(posNear.Left + posNear.Width <= targetWork.right);
        Assert.True(posNear.Top + posNear.Height <= targetWork.bottom);

        // screen 居中应按 930x1020 居中
        var posScreen = WindowBounds.ComputeOpenPosition(
            targetWork, PtPx(2000, 200),
            currentWidthPx: 620, currentHeightPx: 680,
            sourceDpi: 96, targetDpi: 144, mode: "screen");
        Assert.Equal(1920 + (1920 - 930) / 2, posScreen.Left);
        Assert.Equal((1040 - 1020) / 2, posScreen.Top);

        // 从 150% 屏回到 100% 屏按比例缩小
        var primaryWork = RectPx(0, 0, 1920, 1040);
        var posDown = WindowBounds.ComputeOpenPosition(
            primaryWork, PtPx(500, 500),
            currentWidthPx: 930, currentHeightPx: 1020,
            sourceDpi: 144, targetDpi: 96, mode: "screen");
        Assert.Equal(620, posDown.Width);
        Assert.Equal(680, posDown.Height);
    }

    [Fact]
    public void WindowBounds_ComputeMaximizedMargin_DividesDpiMetricsByScale()
    {
        var margin = WindowBounds.ComputeMaximizedMargin(
            cxSizeFrame: 6, cySizeFrame: 6, paddedBorder: 6,
            dpiScaleX: 1.5, dpiScaleY: 1.5);
        Assert.Equal(new Thickness(8, 8, 8, 8), margin);
    }

    [Fact]
    public void WindowBounds_ResolveRestoreBounds_RequiresTitleBarInWorkAreaOrCentersPrimary()
    {
        var primary = new Rect(0, 0, 1920, 1040);
        var secondary = new Rect(1920, 0, 1920, 1040);

        // 1) 正常位置可还原
        var ok = WindowBounds.ResolveRestoreBounds(
            200, 120, 700, 720, 440, 520, 620, 680,
            [primary, secondary], primary);
        Assert.True(ok.Restored);
        Assert.Equal(new Rect(200, 120, 700, 720), ok.Bounds);

        // 2) Top=-80 虽与屏幕在底部仍有交集，但标题栏已飞出顶部 -> 拒绝还原，居中主屏
        var offTop = WindowBounds.ResolveRestoreBounds(
            200, -80, 620, 680, 440, 520, 620, 680,
            [primary], primary);
        Assert.False(offTop.Restored);
        Assert.Equal((1920 - 620) / 2.0, offTop.Bounds.Left);
        Assert.Equal((1040 - 680) / 2.0, offTop.Bounds.Top);

        // 3) 拔掉副屏后，旧副屏坐标 (1919, 100) 只有 1px 交集 -> 拒绝还原，居中主屏
        var unplugged = WindowBounds.ResolveRestoreBounds(
            1919, 100, 620, 680, 440, 520, 620, 680,
            [primary], primary);
        Assert.False(unplugged.Restored);
        Assert.Equal((1920 - 620) / 2.0, unplugged.Bounds.Left);

        // 4) 历史遗留 -32000 最小化坐标 -> 拒绝还原并居中主屏
        var sentinel = WindowBounds.ResolveRestoreBounds(
            -32000, -32000, 620, 680, 440, 520, 620, 680,
            [primary], primary);
        Assert.False(sentinel.Restored);
        Assert.True(sentinel.Bounds.Left >= 0 && sentinel.Bounds.Top >= 0);
    }

    [Fact]
    public void WindowBounds_ComputeTrayMenuPlacement_ClampsInsideCursorMonitorWorkArea()
    {
        var secondWork = RectPx(1920, 0, 3840, 1032);
        // 光标在副屏右下角任务栏处 (3800, 1060)
        var pt = WindowBounds.ComputeTrayMenuPlacement(PtPx(3800, 1060), secondWork, 220, 280);
        Assert.True(pt.x >= secondWork.left);
        Assert.True(pt.x + 220 <= secondWork.right);
        Assert.True(pt.y >= secondWork.top);
        Assert.True(pt.y + 280 <= secondWork.bottom);
    }

    // ---------- 3. WindowZOrder.Decide 用于托盘左键切换 ----------

    [Fact]
    public void WindowZOrder_Decide_ForTrayLeftClick_MatchesMainHotkeyRule()
    {
        Assert.Equal(SummonAction.Hide, WindowZOrder.Decide(inFront: true, sameTab: true, isMainHotkey: true));
        Assert.Equal(SummonAction.BringToFront, WindowZOrder.Decide(inFront: false, sameTab: true, isMainHotkey: true));
    }

    // ---------- 4. UpdateChecker 解析与版本比较 ----------

    [Theory]
    [InlineData("1.0.6", "v1.0.7", true)]
    [InlineData("1.0.6", "V1.1.0", true)]
    [InlineData("1.0.6", "2.0.0", true)]
    [InlineData("1.0.6", "v1.0.6", false)]
    [InlineData("1.0.6", "1.0.5", false)]
    [InlineData("1.0.6", "v1.0.6-rc.1", false)]
    [InlineData("1.0.7-beta.1", "v1.0.7", true)]
    [InlineData("1.0.6", "invalid-tag", false)]
    [InlineData("1.0.6", null, false)]
    public void UpdateChecker_IsNewerVersion_ComparesCorrectly(string current, string? latest, bool expected)
    {
        Assert.Equal(expected, UpdateChecker.IsNewerVersion(current, latest));
    }

    [Fact]
    public void UpdateChecker_ParseReleaseJson_ExtractsTagAndSanitizesUrl()
    {
        var ok = UpdateChecker.ParseReleaseJson("""{"tag_name":"v1.0.8","html_url":"https://github.com/Jeffrey56400/JeffBox/releases/tag/v1.0.8"}""");
        Assert.NotNull(ok);
        Assert.Equal("v1.0.8", ok!.TagName);
        Assert.Equal("https://github.com/Jeffrey56400/JeffBox/releases/tag/v1.0.8", ok.ReleaseUrl);

        // 非 http(s) URL 回落到安全 Releases 页
        var badUrl = UpdateChecker.ParseReleaseJson("""{"tag_name":"v1.0.8","html_url":"javascript:alert(1)"}""");
        Assert.NotNull(badUrl);
        Assert.Equal(UpdateChecker.ReleasesPageUrl, badUrl!.ReleaseUrl);

        Assert.Null(UpdateChecker.ParseReleaseJson("{not json"));
        Assert.Null(UpdateChecker.ParseReleaseJson("""{"name":"no tag"}"""));
    }

    [Fact]
    public async Task UpdateChecker_CheckLatestAsync_HandlesSuccessAndFailures()
    {
        using var sb = new SandboxScope();
        Assert.Equal(TimeSpan.FromSeconds(10), UpdateChecker.HttpTimeout);

        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"tag_name":"v1.0.9","html_url":"https://github.com/Jeffrey56400/JeffBox/releases/tag/v1.0.9"}"""),
        });
        using var client1 = new HttpClient(handler) { Timeout = UpdateChecker.HttpTimeout };
        var r1 = await UpdateChecker.CheckLatestAsync("1.0.6", CancellationToken.None, client1);
        Assert.Equal(UpdateStatus.UpdateAvailable, r1.Status);
        Assert.Equal("1.0.9", r1.LatestVersion);

        var upToDateHandler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"tag_name":"v1.0.6"}"""),
        });
        using var client2 = new HttpClient(upToDateHandler);
        var r2 = await UpdateChecker.CheckLatestAsync("1.0.6", CancellationToken.None, client2);
        Assert.Equal(UpdateStatus.UpToDate, r2.Status);

        var failHandler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var client3 = new HttpClient(failHandler);
        var r3 = await UpdateChecker.CheckLatestAsync("1.0.6", CancellationToken.None, client3);
        Assert.Equal(UpdateStatus.Failed, r3.Status);
    }

    sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    // ---------- 5. SystemIntegration 注册表自愈判断与命令行解析 ----------

    [Fact]
    public void SystemIntegration_PathExtractionAndHealDecisions_AreAccurate()
    {
        Assert.Equal(@"C:\Program Files\JeffBox\JeffBox.exe",
            SystemIntegration.ExtractExePath("\"C:\\Program Files\\JeffBox\\JeffBox.exe\" --minimized"));
        Assert.Equal(@"C:\Tools\JeffBox.exe",
            SystemIntegration.ExtractExePath(@"C:\Tools\JeffBox.exe %1"));
        Assert.Null(SystemIntegration.ExtractExePath("   "));

        const string curExe = @"D:\Apps\JeffBox\JeffBox.exe";
        const string oldExe = @"C:\Users\me\Downloads\JeffBox.exe";

        Assert.True(SystemIntegration.ShouldHealAutoStart(true, null, curExe));
        Assert.True(SystemIntegration.ShouldHealAutoStart(true, $"\"{oldExe}\" --minimized", curExe));
        Assert.False(SystemIntegration.ShouldHealAutoStart(true, $"\"{curExe}\" --minimized", curExe));
        Assert.False(SystemIntegration.ShouldHealAutoStart(false, $"\"{oldExe}\" --minimized", curExe));

        Assert.True(SystemIntegration.ShouldHealMdAssociation(true, $"\"{oldExe}\" \"%1\"", $"\"{oldExe}\"", curExe));
        Assert.False(SystemIntegration.ShouldHealMdAssociation(true, $"\"{curExe}\" \"%1\"", $"\"{curExe}\"", curExe));
        // 未全局关联但已有旧 ProgId 路径 -> 自愈；全新无记录 -> 不写
        Assert.True(SystemIntegration.ShouldHealMdAssociation(false, $"\"{oldExe}\" \"%1\"", $"\"{oldExe}\"", curExe));
        Assert.False(SystemIntegration.ShouldHealMdAssociation(false, null, null, curExe));

        Assert.True(SystemIntegration.ShouldHealOpenWith($"\"{oldExe}\" \"%1\"", "JeffBox", curExe));
        Assert.True(SystemIntegration.ShouldHealOpenWith($"\"{curExe}\" \"%1\"", "OldName", curExe));
        Assert.False(SystemIntegration.ShouldHealOpenWith($"\"{curExe}\" \"%1\"", "JeffBox", curExe));
    }

    [Fact]
    public void App_ParseStartupArgs_ParsesUnregisterMinimizedWaitPidAndFiles()
    {
        var opts = App.ParseStartupArgs(
            ["--minimized", "--unregister", "--wait-pid", "4321", "note.md", "ignore.exe"],
            p => p == "note.md" || p == "ignore.exe");
        Assert.True(opts.StartMinimized);
        Assert.True(opts.Unregister);
        Assert.Equal(4321, opts.WaitPid);
        Assert.Single(opts.OpenFiles);
        Assert.EndsWith("note.md", opts.OpenFiles[0], StringComparison.OrdinalIgnoreCase);
    }

    // ---------- 6. RelayCommand ----------

    [Fact]
    public void RelayCommand_RespectsCanExecuteAndRaisesChanged()
    {
        bool can = false;
        int count = 0;
        var cmd = new RelayCommand(() => count++, () => can);
        int raised = 0;
        cmd.CanExecuteChanged += (_, _) => raised++;

        Assert.False(cmd.CanExecute(null));
        cmd.Execute(null);
        Assert.Equal(0, count);

        can = true;
        cmd.RaiseCanExecuteChanged();
        Assert.Equal(1, raised);
        Assert.True(cmd.CanExecute(null));
        cmd.Execute(null);
        Assert.Equal(1, count);
    }

    // ---------- 7. SingleInstanceIpc 生命周期与读写超时 ----------

    [Fact]
    public async Task SingleInstanceIpc_DisposeWaitsCleanlyEvenWithHangingClient()
    {
        using var sb = new SandboxScope();
        var suffix = ".r3hang." + Guid.NewGuid().ToString("N")[..8];
        int wakes = 0;
        var server = SingleInstanceIpc.StartServer(suffix, _ => Interlocked.Increment(ref wakes));

        using var silentClient = new NamedPipeClientStream(".", SingleInstanceIpc.GetPipeName(suffix), PipeDirection.Out);
        await silentClient.ConnectAsync(2000);
        // 客户端保持连接不写入任何行也不关闭，测试 Dispose 不会挂死或抛 ObjectDisposedException
        server.Dispose();
        Assert.Equal(0, wakes);
    }

    // ---------- 8. WPF STA 壳层集成测试 ----------

    [Fact]
    public void MainWindow_ModalSettingsFocus_EscPopups_MinimizeBounds_TrayAndAccessibility()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"),
            """{"Language":"zh","MinimizeToTray":true,"LastTool":"md","WinX":120,"WinY":100,"WinW":620,"WinH":680}""");

        WpfStaHost.Run(() =>
        {
            var win = new MainWindow();
            Application.Current.MainWindow = win;
            win.Show();
            WpfStaHost.Pump();

            try
            {
                // 1) ThemeDialog.EnsureOwnerVisible 绑定到 ShowFromTray
                Assert.NotNull(ThemeDialog.EnsureOwnerVisible);
                Assert.Same(win, ThemeDialog.EnsureOwnerVisible!.Target);

                // 2) 导航按钮与开关可获得焦点、有焦点框、有 AutomationProperties.Name
                var navTodo = (RadioButton)win.FindName("NavTodo");
                var navMd = (RadioButton)win.FindName("NavMd");
                var navLaunch = (RadioButton)win.FindName("NavLaunch");
                Assert.True(navTodo.Focusable);
                Assert.NotNull(navTodo.FocusVisualStyle);
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(navTodo)));
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName((Button)win.FindName("SettingsBtn"))));

                var autoStartToggle = (CheckBox)win.FindName("AutoStartToggle");
                Assert.True(autoStartToggle.Focusable);

                // 3) Ctrl+1 / Ctrl+2 / Ctrl+3 / Ctrl+Tab / Ctrl+Shift+Tab 切换工具页
                Assert.True(win.TryHandleToolSwitchShortcut(Key.D1, ModifierKeys.Control));
                Assert.True(navTodo.IsChecked);
                Assert.True(win.TryHandleToolSwitchShortcut(Key.Tab, ModifierKeys.Control));
                Assert.True(navMd.IsChecked);
                Assert.True(win.TryHandleToolSwitchShortcut(Key.D3, ModifierKeys.Control));
                Assert.True(navLaunch.IsChecked);
                Assert.True(win.TryHandleToolSwitchShortcut(Key.Tab, ModifierKeys.Control | ModifierKeys.Shift));
                Assert.True(navMd.IsChecked);
                Assert.True(MainWindow.IsWindowOrBehindShortcut(Key.S, ModifierKeys.Control));
                Assert.True(MainWindow.IsWindowOrBehindShortcut(Key.N, ModifierKeys.Control));

                var previewKeyDown = typeof(MainWindow).GetMethod("Window_PreviewKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!;
                using var src = new HwndSource(0, 0, 0, 0, 0, "r3key", IntPtr.Zero);

                // 确保 MD 视图已加载并写入文字
                var ensureMd = typeof(MainWindow).GetMethod("EnsureMdView", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var mdView = (MdToolView)ensureMd.Invoke(win, null)!;
                var editor = (TextBox)mdView.FindName("Editor");
                editor.Text = "hello";
                editor.Focus();
                WpfStaHost.Pump();

                // 4) 打开设置浮层：焦点移进浮层，且背景快捷键/按键被吞掉
                var showSettings = typeof(MainWindow).GetMethod("ShowSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;
                showSettings.Invoke(win, null);
                WpfStaHost.Pump();
                var settingsOverlay = (Grid)win.FindName("SettingsOverlay");
                Assert.Equal(Visibility.Visible, settingsOverlay.Visibility);
                Assert.True(settingsOverlay.IsKeyboardFocusWithin);
                Assert.Equal(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation(settingsOverlay));

                // 设置浮层打开期间，即使焦点切回背后编辑器，Window_PreviewKeyDown 也吞掉按键
                editor.Focus();
                WpfStaHost.Pump();
                var spaceArgs = new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, Key.Space)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent,
                };
                previewKeyDown.Invoke(win, [win, spaceArgs]);
                Assert.True(spaceArgs.Handled);
                var tabArgs = new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, Key.Tab)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent,
                };
                previewKeyDown.Invoke(win, [win, tabArgs]);
                Assert.True(tabArgs.Handled);
                Assert.True(settingsOverlay.IsKeyboardFocusWithin);

                // OpenPosCombo 下拉展开时按 Esc：收起下拉但不关闭 SettingsOverlay
                var openPosCombo = (ComboBox)win.FindName("OpenPosCombo");
                openPosCombo.IsDropDownOpen = true;
                WpfStaHost.Pump();
                var escComboArgs = new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, Key.Escape)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent,
                };
                previewKeyDown.Invoke(win, [win, escComboArgs]);
                Assert.Equal(Visibility.Visible, settingsOverlay.Visibility);
                openPosCombo.IsDropDownOpen = false;
                WpfStaHost.Pump();

                // 关闭设置后焦点回到打开前控件
                var closeSettings = typeof(MainWindow).GetMethod("CloseSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;
                closeSettings.Invoke(win, null);
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Collapsed, settingsOverlay.Visibility);
                Assert.True(editor.IsKeyboardFocusWithin || editor.IsFocused);

                // FirstRunGuideCard 首次启动显示，关闭后持久化 FirstRunGuideShown=true
                var guideCard = (FrameworkElement)win.FindName("FirstRunGuideCard");
                Assert.Equal(Visibility.Visible, guideCard.Visibility);
                var dismissBtn = (Button)win.FindName("FirstRunDismissBtn");
                dismissBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Collapsed, guideCard.Visibility);
                Assert.True(AppSettings.Current.FirstRunGuideShown);
                Assert.True(AppSettings.Load().FirstRunGuideShown);

                // 最大化边距补偿与还原归零
                win.WindowState = WindowState.Maximized;
                WpfStaHost.Pump();
                var rootGrid = (Grid)win.FindName("RootGrid");
                Assert.True(rootGrid.Margin.Left >= 0 && rootGrid.Margin.Top >= 0);
                win.WindowState = WindowState.Normal;
                WpfStaHost.Pump();
                Assert.Equal(new Thickness(0), rootGrid.Margin);

                // 5) 窗口 Title 变化自动同步托盘文本，ShowTrayInfo 执行 onClick，双击只调用一次 ShowFromTray
                var trayField = typeof(MainWindow).GetField("_tray", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var tray = (TrayIcon)trayField.GetValue(win)!;
                win.Title = "CustomNote.md · JeffBox";
                WpfStaHost.Pump();
                Assert.Contains("CustomNote.md", tray.Text);

                int clicked = 0;
                win.ShowTrayInfo("T", "M", () => clicked++);
                var onBalloon = typeof(MainWindow).GetMethod("OnTrayBalloonClicked", BindingFlags.Instance | BindingFlags.NonPublic)!;
                onBalloon.Invoke(win, null);
                Assert.Equal(1, clicked);

                // TrayIcon 双击序列不连发两次点击
                int lClicks = 0, dClicks = 0;
                using var testTray = new TrayIcon();
                testTray.LeftClick += () => lClicks++;
                testTray.DoubleClick += () => dClicks++;
                var wndProc = typeof(TrayIcon).GetMethod("WndProc", BindingFlags.Instance | BindingFlags.NonPublic)!;
                object[] p1 = [IntPtr.Zero, 0x8001, IntPtr.Zero, (IntPtr)0x0202, false]; // WM_LBUTTONUP
                object[] p2 = [IntPtr.Zero, 0x8001, IntPtr.Zero, (IntPtr)0x0203, false]; // WM_LBUTTONDBLCLK
                object[] p3 = [IntPtr.Zero, 0x8001, IntPtr.Zero, (IntPtr)0x0202, false]; // trailing WM_LBUTTONUP
                wndProc.Invoke(testTray, p1);
                wndProc.Invoke(testTray, p2);
                wndProc.Invoke(testTray, p3);
                Assert.Equal(1, lClicks);
                Assert.Equal(1, dClicks);

                // 6) 最小化时 SaveWindowBounds 不写入 -32000
                win.WindowState = WindowState.Minimized;
                WpfStaHost.Pump();
                var saveBounds = typeof(MainWindow).GetMethod("SaveWindowBounds", BindingFlags.Instance | BindingFlags.NonPublic)!;
                saveBounds.Invoke(win, null);
                Assert.Equal(120, AppSettings.Current.WinX);
                Assert.Equal(100, AppSettings.Current.WinY);
                win.WindowState = WindowState.Normal;
                WpfStaHost.Pump();

                // 7) DateField 下拉打开时 Esc 不关闭 DetailOverlay
                var todoVm = new TodoViewModel(new TodoApp.Models.TodoItem { Text = "Due test" });
                var openDetail = typeof(MainWindow).GetMethod("OpenDetail", BindingFlags.Instance | BindingFlags.NonPublic)!;
                openDetail.Invoke(win, [todoVm]);
                WpfStaHost.Pump();
                var detailOverlay = (Grid)win.FindName("DetailOverlay");
                Assert.Equal(Visibility.Visible, detailOverlay.Visibility);

                var duePicker = (DateField)win.FindName("DueDatePicker");
                var calPopup = (Popup)duePicker.FindName("CalPopup");
                calPopup.IsOpen = true;
                WpfStaHost.Pump();

                var escDetailArgs = new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, Key.Escape)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent,
                };
                previewKeyDown.Invoke(win, [win, escDetailArgs]);
                Assert.Equal(Visibility.Visible, detailOverlay.Visibility);

                var keyDownMethod = typeof(MainWindow).GetMethod("Window_KeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var escBubbleArgs = new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, Key.Escape)
                {
                    RoutedEvent = UIElement.KeyDownEvent,
                };
                keyDownMethod.Invoke(win, [win, escBubbleArgs]);
                Assert.False(calPopup.IsOpen);
                Assert.Equal(Visibility.Visible, detailOverlay.Visibility);

                var closeDetail = typeof(MainWindow).GetMethod("CloseDetail", BindingFlags.Instance | BindingFlags.NonPublic)!;
                closeDetail.Invoke(win, null);

                // 8) 隐藏状态下关闭未保存 MD：必须先 ShowFromTray() 再弹确认框，且连点退出不重入
                editor.Text = "dirty-for-close-test";
                Assert.True(mdView.IsDirty);
                win.Hide();
                Assert.False(win.IsVisible);

                var forceExitField = typeof(MainWindow).GetField("_forceExit", BindingFlags.Instance | BindingFlags.NonPublic)!;
                forceExitField.SetValue(win, true);
                win.Close();
                WpfStaHost.Pump();

                Assert.True(win.IsVisible);
                Assert.True(ThemeDialog.IsOpen);

                // 确认期间连点第二次 Close 不并发弹第二个确认框
                forceExitField.SetValue(win, true);
                win.Close();
                WpfStaHost.Pump();

                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();
                Assert.False(ThemeDialog.IsOpen);
            }
            finally
            {
                while (ThemeDialog.TryHandleEscape()) { }
                var mdViewField = typeof(MainWindow).GetField("_mdView", BindingFlags.Instance | BindingFlags.NonPublic);
                if (mdViewField?.GetValue(win) is MdToolView mv)
                {
                    var setDirty = typeof(MdToolView).GetMethod("SetDirty", BindingFlags.Instance | BindingFlags.NonPublic);
                    setDirty?.Invoke(mv, [false]);
                }
                var forceExitField = typeof(MainWindow).GetField("_forceExit", BindingFlags.Instance | BindingFlags.NonPublic);
                var mdConfField = typeof(MainWindow).GetField("_mdCloseConfirmed", BindingFlags.Instance | BindingFlags.NonPublic);
                forceExitField?.SetValue(win, true);
                mdConfField?.SetValue(win, true);
                if (win.IsLoaded)
                    win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    static Button? FindTopThemeDialogPrimaryButton(Window win)
    {
        if (win.Content is not Grid root || root.Children.Count == 0) return null;
        for (int i = root.Children.Count - 1; i >= 0; i--)
        {
            if (root.Children[i] is not Grid overlay) continue;
            var buttons = new List<Button>();
            CollectButtons(overlay, buttons);
            if (buttons.Count > 0)
                return buttons[^1];
        }
        return null;

        static void CollectButtons(DependencyObject parent, List<Button> list)
        {
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < n; i++)
            {
                var ch = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (ch is Button b) list.Add(b);
                else CollectButtons(ch, list);
            }
        }
    }

    [Fact]
    public void MainWindow_CorruptSettings_PromptsThemeDialogAndResetsOnConfirm()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), "{ invalid json !!!");

        WpfStaHost.Run(() =>
        {
            var win = new MainWindow();
            Application.Current.MainWindow = win;
            win.Show();
            WpfStaHost.Pump();

            try
            {
                Assert.True(AppSettings.LastLoadFailed);
                Assert.True(ThemeDialog.IsOpen);

                var resetBtn = FindTopThemeDialogPrimaryButton(win);
                Assert.NotNull(resetBtn);
                resetBtn!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                WpfStaHost.Pump();

                Assert.False(AppSettings.LastLoadFailed);
                Assert.False(ThemeDialog.IsOpen);
                // 重置后设置文件已恢复正常可写
                AppSettings.Current.FirstRunGuideShown = true;
                AppSettings.Current.Save();
                Assert.True(AppSettings.Load().FirstRunGuideShown);
            }
            finally
            {
                while (ThemeDialog.TryHandleEscape()) { }
                var forceExitField = typeof(MainWindow).GetField("_forceExit", BindingFlags.Instance | BindingFlags.NonPublic);
                var mdConfField = typeof(MainWindow).GetField("_mdCloseConfirmed", BindingFlags.Instance | BindingFlags.NonPublic);
                forceExitField?.SetValue(win, true);
                mdConfField?.SetValue(win, true);
                if (win.IsLoaded) win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public void MainWindow_PendingMdDraftOnTodoTab_PromptsAndRecoversOnConfirm()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"),
            """{"Language":"zh","MinimizeToTray":true,"LastTool":"todo","FirstRunGuideShown":true}""");
        MdDraftStore.Save(null, Encoding.UTF8, "# Recovered Crash Draft");

        WpfStaHost.Run(() =>
        {
            var win = new MainWindow();
            Application.Current.MainWindow = win;
            win.Show();
            WpfStaHost.Pump();

            try
            {
                Assert.True(ThemeDialog.IsOpen);
                var okBtn = FindTopThemeDialogPrimaryButton(win);
                Assert.NotNull(okBtn);
                okBtn!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                WpfStaHost.Pump();
                WpfStaHost.Pump();

                var mdViewField = typeof(MainWindow).GetField("_mdView", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var mdView = mdViewField.GetValue(win) as MdToolView;
                Assert.NotNull(mdView);
                Assert.Equal(Visibility.Visible, mdView!.Visibility);
                var editor = (TextBox)mdView.FindName("Editor");
                Assert.Equal("# Recovered Crash Draft", editor.Text);
            }
            finally
            {
                while (ThemeDialog.TryHandleEscape()) { }
                var mdViewField = typeof(MainWindow).GetField("_mdView", BindingFlags.Instance | BindingFlags.NonPublic);
                if (mdViewField?.GetValue(win) is MdToolView mv)
                {
                    var setDirty = typeof(MdToolView).GetMethod("SetDirty", BindingFlags.Instance | BindingFlags.NonPublic);
                    setDirty?.Invoke(mv, [false]);
                }
                var forceExitField = typeof(MainWindow).GetField("_forceExit", BindingFlags.Instance | BindingFlags.NonPublic);
                var mdConfField = typeof(MainWindow).GetField("_mdCloseConfirmed", BindingFlags.Instance | BindingFlags.NonPublic);
                forceExitField?.SetValue(win, true);
                mdConfField?.SetValue(win, true);
                if (win.IsLoaded) win.Close();
                WpfStaHost.Pump();
                MdDraftStore.Clear();
            }
        });
    }
}

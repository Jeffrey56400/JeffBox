using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;
using CheckBox = System.Windows.Controls.CheckBox;

namespace JeffBox.Tests;

public class SummonTests
{
    static Dispatcher EnsureWpfDispatcher()
    {
        if (Application.Current != null)
            return Application.Current.Dispatcher;

        var shellEnsure = typeof(ShellTests).GetMethod(
            "EnsureWpfDispatcher",
            BindingFlags.Static | BindingFlags.NonPublic);
        if (shellEnsure != null)
            return (Dispatcher)shellEnsure.Invoke(null, null)!;

        throw new InvalidOperationException("ShellTests.EnsureWpfDispatcher not found");
    }

    static T RunOnWpf<T>(Func<Task<T>> work) =>
        EnsureWpfDispatcher().InvokeAsync(work).Task.Unwrap().GetAwaiter().GetResult();

    static void RunOnWpf(Action work) =>
        EnsureWpfDispatcher().Invoke(work);

    static Native.RECT R(int left, int top, int right, int bottom) =>
        new() { left = left, top = top, right = right, bottom = bottom };

    // ---------- WindowZOrder.IsOccluded ----------

    [Fact]
    public void IsOccluded_EmptyOrDisjoint_ReturnsFalse()
    {
        var self = R(100, 100, 300, 300); // 200x200 = 40,000
        Assert.False(WindowZOrder.IsOccluded(self, Array.Empty<Native.RECT>()));
        Assert.False(WindowZOrder.IsOccluded(self, [R(0, 0, 100, 100), R(300, 100, 500, 300), R(100, 300, 300, 500)]));
    }

    [Fact]
    public void IsOccluded_ThresholdBoundary_25Percent()
    {
        var self = R(0, 0, 100, 100); // area = 10,000; 25% = 2,500

        // 2,450 < 2,500 -> false
        Assert.False(WindowZOrder.IsOccluded(self, [R(0, 0, 49, 50)]));

        // 2,500 == 2,500 -> true
        Assert.True(WindowZOrder.IsOccluded(self, [R(0, 0, 50, 50)]));

        // Full coverage -> true
        Assert.True(WindowZOrder.IsOccluded(self, [R(-20, -20, 200, 200)]));
    }

    [Fact]
    public void IsOccluded_PartialClipAndCumulativeSum()
    {
        var self = R(0, 0, 100, 100); // area = 10,000

        // Extending outside self only counts intersection inside self: 20x100 = 2,000 < 2,500
        Assert.False(WindowZOrder.IsOccluded(self, [R(-500, -500, 20, 400)]));

        // 25x100 = 2,500 >= 2,500 -> true
        Assert.True(WindowZOrder.IsOccluded(self, [R(-500, -500, 25, 400)]));

        // Two small windows totaling 2,400 < 2,500 -> false
        Assert.False(WindowZOrder.IsOccluded(self, [R(0, 0, 30, 40), R(60, 60, 100, 90)]));

        // Two overlapping windows: cumulative sum allows double counting (1,600 + 1,600 = 3,200 >= 2,500) -> true
        Assert.True(WindowZOrder.IsOccluded(self, [R(0, 0, 40, 40), R(0, 0, 40, 40)]));
    }

    [Fact]
    public void IsOccluded_DegenerateRectsAndCustomThreshold()
    {
        // 0-area self must never trigger 0 >= 0
        Assert.False(WindowZOrder.IsOccluded(R(10, 10, 10, 50), [R(0, 0, 100, 100)]));
        Assert.False(WindowZOrder.IsOccluded(R(10, 10, 50, 10), [R(0, 0, 100, 100)]));

        // 0-area or inverted above rects are ignored
        var self = R(0, 0, 100, 100);
        Assert.False(WindowZOrder.IsOccluded(self, [R(0, 0, 0, 100), R(50, 50, 10, 10)]));

        // Custom threshold 0.50: 40% false, 50% true
        Assert.False(WindowZOrder.IsOccluded(self, [R(0, 0, 40, 100)], threshold: 0.50));
        Assert.True(WindowZOrder.IsOccluded(self, [R(0, 0, 50, 100)], threshold: 0.50));
    }

    // ---------- WindowZOrder.Decide ----------

    [Theory]
    [InlineData(true, true, true, SummonAction.Hide)]
    [InlineData(true, false, true, SummonAction.Hide)]
    [InlineData(false, true, true, SummonAction.BringToFront)]
    [InlineData(false, false, true, SummonAction.BringToFront)]
    [InlineData(false, true, false, SummonAction.BringToFront)]
    [InlineData(false, false, false, SummonAction.BringToFront)]
    [InlineData(true, true, false, SummonAction.Hide)]
    [InlineData(true, false, false, SummonAction.SwitchTab)]
    public void Decide_AllTruthTableCases(bool inFront, bool sameTab, bool isMainHotkey, SummonAction expected)
    {
        Assert.Equal(expected, WindowZOrder.Decide(inFront, sameTab, isMainHotkey));
    }

    // ---------- AppSettings.HideAfterLaunch ----------

    [Fact]
    public void HideAfterLaunch_DefaultsTrue_WhenMissingFromLegacyJson_AndRoundTrips()
    {
        using var sb = new SandboxScope();

        Assert.True(new AppSettings().HideAfterLaunch);
        Assert.True(AppSettings.Load().HideAfterLaunch);

        // Legacy settings.json without HideAfterLaunch
        const string legacyJson = """
        {
          "MinimizeToTray": true,
          "Language": "zh",
          "Theme": "light",
          "OpenPosition": "remember"
        }
        """;
        var srcGenParsed = JsonSerializer.Deserialize(legacyJson, AppSettingsJsonContext.Default.AppSettings);
        Assert.NotNull(srcGenParsed);
        Assert.True(srcGenParsed!.HideAfterLaunch);

        File.WriteAllText(sb.PathInData("settings.json"), legacyJson);
        Assert.True(AppSettings.Load().HideAfterLaunch);

        // Round-trip false -> true
        var s = AppSettings.Current;
        s.HideAfterLaunch = false;
        s.Save();
        AppSettings.ResetCurrentForTests();
        Assert.False(AppSettings.Current.HideAfterLaunch);

        AppSettings.Current.HideAfterLaunch = true;
        AppSettings.Current.Save();
        AppSettings.ResetCurrentForTests();
        Assert.True(AppSettings.Current.HideAfterLaunch);
    }

    // ---------- LaunchToolView.Launched & CountTip ----------

    [Fact]
    public void LaunchToolView_LaunchedEvent_FiresOnlyOnSuccessWithKeepOpen_AndCountTipIncludesCtrlHint()
    {
        using var sb = new SandboxScope();
        LauncherStorage.ResetForTests();
        IconExtract.ClearCache();
        var prevLang = Loc.Lang;
        try
        {
            RunOnWpf(async () =>
            {
                var view = new LaunchToolView();
                var events = new List<bool>();
                view.Launched += keep => events.Add(keep);

                var badTile = new LaunchToolView.TileVm
                {
                    Category = new LaunchCategory { Name = "Test" },
                    Item = new LaunchItem { Name = "Missing", Path = @"C:\__missing_jeffbox_test_99999__.exe" },
                };

                // CountTip in Zh & En contains Ctrl keep-open hint
                Loc.Init("zh");
                Assert.Contains("Ctrl", badTile.CountTip);
                Assert.Contains("保留窗口", badTile.CountTip);
                Loc.Init("en");
                Assert.Contains("Ctrl", badTile.CountTip);
                Assert.Contains("keep window open", badTile.CountTip);

                // Failure must not trigger Launched
                var failOk = await view.LaunchCoreAsync(badTile, keepOpen: false);
                Assert.False(failOk);
                Assert.Empty(events);

                // Success with keepOpen=false and keepOpen=true triggers Launched with matching flag
                var okTile = new LaunchToolView.TileVm
                {
                    Category = new LaunchCategory { Name = "Test" },
                    Item = new LaunchItem { Name = "Cmd", Path = "cmd.exe", Arguments = "/c exit 0" },
                };

                var ok1 = await view.LaunchCoreAsync(okTile, keepOpen: false);
                var ok2 = await view.LaunchCoreAsync(okTile, keepOpen: true);

                Assert.True(ok1);
                Assert.True(ok2);
                Assert.Equal([false, true], events);
                return true;
            });
        }
        finally
        {
            Loc.Init(prevLang);
            LauncherStorage.ResetForTests();
            IconExtract.ClearCache();
        }
    }

    // ---------- MainWindow Settings Toggle + Auto-Hide Integration ----------

    [Fact]
    public void MainWindow_LaunchHideToggle_And_OnLaunchViewLaunched_BehaveAsExpected()
    {
        using var sb = new SandboxScope();
        LauncherStorage.ResetForTests();
        IconExtract.ClearCache();
        File.WriteAllText(sb.PathInData("settings.json"), "{\"Language\":\"zh\",\"MinimizeToTray\":true,\"LastTool\":\"todo\"}");

        try
        {
            RunOnWpf(async () =>
            {
                var win = new MainWindow();
                Application.Current.MainWindow = win;
                new WindowInteropHelper(win).EnsureHandle();
                try
                {
                    // EnsureLaunchView subscribes Launched
                    var ensureLaunch = typeof(MainWindow).GetMethod("EnsureLaunchView", BindingFlags.Instance | BindingFlags.NonPublic);
                    var launchView = ensureLaunch!.Invoke(win, null) as LaunchToolView;
                    Assert.NotNull(launchView);

                    // Settings overlay toggle syncs bidirectionally with AppSettings.Current and saves
                    var showSettings = typeof(MainWindow).GetMethod("ShowSettings", BindingFlags.Instance | BindingFlags.NonPublic);
                    showSettings!.Invoke(win, null);
                    var toggle = win.FindName("LaunchHideToggle") as CheckBox;
                    Assert.NotNull(toggle);
                    Assert.True(toggle!.IsChecked);

                    toggle.IsChecked = false;
                    Assert.False(AppSettings.Current.HideAfterLaunch);
                    Assert.False(AppSettings.Load().HideAfterLaunch);

                    AppSettings.Current.HideAfterLaunch = true;
                    showSettings.Invoke(win, null);
                    Assert.True(toggle.IsChecked);

                    // Show window then test LaunchCoreAsync -> Launched -> MainWindow auto-hide wiring
                    win.Show();
                    Assert.True(win.IsVisible);

                    var cmdTile = new LaunchToolView.TileVm
                    {
                        Category = new LaunchCategory { Name = "Test" },
                        Item = new LaunchItem { Name = "Cmd", Path = "cmd.exe", Arguments = "/c exit 0" },
                    };

                    // keepOpen=true keeps window visible even when HideAfterLaunch=true
                    Assert.True(await launchView!.LaunchCoreAsync(cmdTile, keepOpen: true));
                    Assert.True(win.IsVisible);

                    // HideAfterLaunch=false keeps window visible
                    AppSettings.Current.HideAfterLaunch = false;
                    Assert.True(await launchView.LaunchCoreAsync(cmdTile, keepOpen: false));
                    Assert.True(win.IsVisible);

                    // HideAfterLaunch=true && keepOpen=false hides to tray when _tray exists
                    AppSettings.Current.HideAfterLaunch = true;
                    Assert.True(await launchView.LaunchCoreAsync(cmdTile, keepOpen: false));
                    Assert.False(win.IsVisible);

                    // When _tray is null, falls back to minimizing window
                    win.Show();
                    win.WindowState = WindowState.Normal;
                    var disposeTray = typeof(MainWindow).GetMethod("DisposeTray", BindingFlags.Instance | BindingFlags.NonPublic);
                    disposeTray!.Invoke(win, null);
                    win.OnLaunchViewLaunched(keepOpen: false);
                    Assert.True(win.IsVisible);
                    Assert.Equal(WindowState.Minimized, win.WindowState);

                    // IsWindowInFront returns false when minimized or hidden
                    Assert.False(win.IsWindowInFront());
                    win.Hide();
                    Assert.False(win.IsWindowInFront());

                    // ShowFromTray does not reposition an already-visible Normal window even when OpenPosition="near"
                    win.Show();
                    win.WindowState = WindowState.Normal;
                    win.Left = 180;
                    win.Top = 190;
                    AppSettings.Current.OpenPosition = "near";
                    win.ShowFromTray();
                    Assert.Equal(180, win.Left);
                    Assert.Equal(190, win.Top);

                    // SummonTool switches tab, shows window from hidden, and closes SettingsOverlay
                    showSettings.Invoke(win, null);
                    var settingsOverlay = win.FindName("SettingsOverlay") as FrameworkElement;
                    Assert.Equal(Visibility.Visible, settingsOverlay!.Visibility);
                    win.Hide();
                    var summonTool = typeof(MainWindow).GetMethod("SummonTool", BindingFlags.Instance | BindingFlags.NonPublic);
                    var toolTabEnum = typeof(MainWindow).GetNestedType("ToolTab", BindingFlags.NonPublic)!;
                    var todoTab = Enum.Parse(toolTabEnum, "Todo");
                    summonTool!.Invoke(win, [todoTab]);
                    Assert.True(win.IsVisible);
                    Assert.Equal(Visibility.Collapsed, settingsOverlay.Visibility);
                }
                finally
                {
                    while (ThemeDialog.TryHandleEscape()) { }
                    var forceExitField = typeof(MainWindow).GetField("_forceExit", BindingFlags.Instance | BindingFlags.NonPublic);
                    var mdConfField = typeof(MainWindow).GetField("_mdCloseConfirmed", BindingFlags.Instance | BindingFlags.NonPublic);
                    forceExitField?.SetValue(win, true);
                    mdConfField?.SetValue(win, true);
                    win.Close();
                }
                return true;
            });
        }
        finally
        {
            LauncherStorage.ResetForTests();
            IconExtract.ClearCache();
        }
    }
}

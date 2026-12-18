using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace JeffBox.Tests;

public class HwMonitorSettingsAndHotkeyTests
{
    static MainWindow CreateOffscreenWindow()
    {
        var win = new MainWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
        };
        Application.Current.MainWindow = win;
        new WindowInteropHelper(win).EnsureHandle();
        return win;
    }

    static void ForceCloseWindow(MainWindow win)
    {
        while (ThemeDialog.TryHandleEscape()) { }
        typeof(MainWindow).GetField("_forceExit", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(win, true);
        typeof(MainWindow).GetField("_mdCloseConfirmed", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(win, true);
        win.Close();
        WpfStaHost.Pump();
    }

    [Fact]
    public void AppSettings_HwMonitorDefaults_AreExpected()
    {
        using var sb = new SandboxScope();
        var fresh = new AppSettings();
        Assert.False(fresh.HwMonitorEnabled);
        Assert.Equal("", fresh.HotkeyHwMonitor);
        Assert.Equal("", fresh.HwMonitorDevice);
        Assert.Equal("top-right", fresh.HwMonitorAnchor);
        Assert.Equal(16, fresh.HwMonitorOffsetX);
        Assert.Equal(16, fresh.HwMonitorOffsetY);
        Assert.Equal(0.72, fresh.HwMonitorOpacity, precision: 4);
        Assert.Equal("horizontal", fresh.HwMonitorLayout);
        Assert.Equal(1500, fresh.HwMonitorIntervalMs);
        Assert.Equal(12.0, fresh.HwMonitorFontSize, precision: 4);
        Assert.True(fresh.HwMonitorShowCpu);
        Assert.True(fresh.HwMonitorShowGpu);
        Assert.True(fresh.HwMonitorShowRam);
        Assert.True(fresh.HwMonitorShowVram);
        Assert.True(fresh.HwMonitorShowNet);
        Assert.True(fresh.HwMonitorShowDisk);

        var loaded = AppSettings.Load();
        Assert.False(loaded.HwMonitorEnabled);
        Assert.Equal("", loaded.HotkeyHwMonitor);
        Assert.Equal("", loaded.HwMonitorDevice);
        Assert.Equal("top-right", loaded.HwMonitorAnchor);
        Assert.Equal(16, loaded.HwMonitorOffsetX);
        Assert.Equal(16, loaded.HwMonitorOffsetY);
        Assert.Equal(0.72, loaded.HwMonitorOpacity, precision: 4);
        Assert.Equal("horizontal", loaded.HwMonitorLayout);
        Assert.Equal(1500, loaded.HwMonitorIntervalMs);
        Assert.Equal(12.0, loaded.HwMonitorFontSize, precision: 4);
        Assert.True(loaded.HwMonitorShowCpu);
        Assert.True(loaded.HwMonitorShowGpu);
        Assert.True(loaded.HwMonitorShowRam);
        Assert.True(loaded.HwMonitorShowVram);
        Assert.True(loaded.HwMonitorShowNet);
        Assert.True(loaded.HwMonitorShowDisk);
    }

    [Fact]
    public void AppSettings_HwMonitorFields_RoundTripViaJson()
    {
        using var sb = new SandboxScope();
        var s = new AppSettings
        {
            HwMonitorEnabled = true,
            HotkeyHwMonitor = "Ctrl+Alt+M",
            HwMonitorDevice = @"\\.\DISPLAY2",
            HwMonitorAnchor = "bottom-left",
            HwMonitorOffsetX = -120,
            HwMonitorOffsetY = 64,
            HwMonitorOpacity = 0.0,
            HwMonitorLayout = "vertical",
            HwMonitorIntervalMs = 2000,
            HwMonitorFontSize = 18.0,
            HwMonitorShowCpu = false,
            HwMonitorShowGpu = true,
            HwMonitorShowRam = false,
            HwMonitorShowVram = true,
            HwMonitorShowNet = false,
            HwMonitorShowDisk = true,
        };
        s.Save();

        var loaded = AppSettings.Load();
        Assert.True(loaded.HwMonitorEnabled);
        Assert.Equal("Ctrl+Alt+M", loaded.HotkeyHwMonitor);
        Assert.Equal(@"\\.\DISPLAY2", loaded.HwMonitorDevice);
        Assert.Equal("bottom-left", loaded.HwMonitorAnchor);
        Assert.Equal(-120, loaded.HwMonitorOffsetX);
        Assert.Equal(64, loaded.HwMonitorOffsetY);
        Assert.Equal(0.0, loaded.HwMonitorOpacity, precision: 4);
        Assert.Equal("vertical", loaded.HwMonitorLayout);
        Assert.Equal(2000, loaded.HwMonitorIntervalMs);
        Assert.Equal(18.0, loaded.HwMonitorFontSize, precision: 4);
        Assert.False(loaded.HwMonitorShowCpu);
        Assert.True(loaded.HwMonitorShowGpu);
        Assert.False(loaded.HwMonitorShowRam);
        Assert.True(loaded.HwMonitorShowVram);
        Assert.False(loaded.HwMonitorShowNet);
        Assert.True(loaded.HwMonitorShowDisk);
    }

    [Fact]
    public void AppSettings_Normalize_ClampsAndSanitizesHwMonitorFields()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("settings.json");

        File.WriteAllText(path, """
        {
          "HwMonitorEnabled": true,
          "HotkeyHwMonitor": "   ",
          "HwMonitorDevice": null,
          "HwMonitorAnchor": "INVALID-ANCHOR",
          "HwMonitorOffsetX": 99999,
          "HwMonitorOffsetY": -50000,
          "HwMonitorOpacity": 1.8,
          "HwMonitorLayout": "grid",
          "HwMonitorIntervalMs": 100
        }
        """);

        var clampedHigh = AppSettings.Load();
        Assert.True(clampedHigh.HwMonitorEnabled);
        Assert.Equal("", clampedHigh.HotkeyHwMonitor);
        Assert.Equal("", clampedHigh.HwMonitorDevice);
        Assert.Equal("top-right", clampedHigh.HwMonitorAnchor);
        Assert.Equal(4000, clampedHigh.HwMonitorOffsetX);
        Assert.Equal(-4000, clampedHigh.HwMonitorOffsetY);
        Assert.Equal(0.95, clampedHigh.HwMonitorOpacity, precision: 4);
        Assert.Equal("horizontal", clampedHigh.HwMonitorLayout);
        Assert.Equal(500, clampedHigh.HwMonitorIntervalMs);

        File.WriteAllText(path, """
        {
          "HotkeyHwMonitor": "  Ctrl+Alt+H  ",
          "HwMonitorDevice": "  \\\\.\\DISPLAY3  ",
          "HwMonitorAnchor": "  BOTTOM-CENTER ",
          "HwMonitorOffsetX": -4001,
          "HwMonitorOffsetY": 4001,
          "HwMonitorOpacity": -0.5,
          "HwMonitorLayout": "  VERTICAL ",
          "HwMonitorIntervalMs": 25000
        }
        """);

        var clampedLow = AppSettings.Load();
        Assert.Equal("Ctrl+Alt+H", clampedLow.HotkeyHwMonitor);
        Assert.Equal(@"\\.\DISPLAY3", clampedLow.HwMonitorDevice);
        Assert.Equal("bottom-center", clampedLow.HwMonitorAnchor);
        Assert.Equal(-4000, clampedLow.HwMonitorOffsetX);
        Assert.Equal(4000, clampedLow.HwMonitorOffsetY);
        Assert.Equal(0.0, clampedLow.HwMonitorOpacity, precision: 4);
        Assert.Equal("vertical", clampedLow.HwMonitorLayout);
        Assert.Equal(10000, clampedLow.HwMonitorIntervalMs);

        var nonFinite = new AppSettings { HwMonitorOpacity = double.NaN };
        AppSettings.Normalize(nonFinite);
        Assert.Equal(0.72, nonFinite.HwMonitorOpacity, precision: 4);

        var inf = new AppSettings { HwMonitorOpacity = double.PositiveInfinity };
        AppSettings.Normalize(inf);
        Assert.Equal(0.72, inf.HwMonitorOpacity, precision: 4);
    }

    [Theory]
    [InlineData("top-left", "top-left")]
    [InlineData("TOP-CENTER", "top-center")]
    [InlineData("top-right", "top-right")]
    [InlineData("bottom-left", "bottom-left")]
    [InlineData("Bottom-Center", "bottom-center")]
    [InlineData("bottom-right", "bottom-right")]
    [InlineData(" custom ", "custom")]
    public void AppSettings_Normalize_AcceptsAllSevenValidAnchors(string raw, string expected)
    {
        var s = new AppSettings { HwMonitorAnchor = raw };
        AppSettings.Normalize(s);
        Assert.Equal(expected, s.HwMonitorAnchor);
    }

    [Fact]
    public void MainWindow_HwMonitorHotkeySlot_RegistersDetectsConflictsAndTogglesOnWmHotkey()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "Hotkey": "Ctrl+Alt+T",
          "HotkeyHwMonitor": "",
          "HwMonitorEnabled": false
        }
        """);

        WpfStaHost.Run(() =>
        {
            var win = CreateOffscreenWindow();
            try
            {
                var hkBox = Assert.IsType<HotkeyBox>(win.FindName("HkHwMonitor"));
                Assert.Equal("HotkeyHwMonitorLabel", hkBox.LabelKey);

                // 与主热键冲突：拦截并返回包含主热键标签的冲突文案，且不改写设置
                var dupErr = win.TrySetSlot(MainWindow.HkSlot.HwMonitor, "Ctrl+Alt+T");
                Assert.NotNull(dupErr);
                Assert.Contains(MainWindow.SlotLabel(MainWindow.HkSlot.Main), dupErr);
                Assert.Equal("", win.SlotText(MainWindow.HkSlot.HwMonitor));

                // 绑定独立组合键成功并持久化
                var setErr = win.TrySetSlot(MainWindow.HkSlot.HwMonitor, "Ctrl+Alt+M");
                Assert.Null(setErr);
                Assert.Equal("Ctrl+Alt+M", win.SlotText(MainWindow.HkSlot.HwMonitor));
                Assert.Equal("Ctrl+Alt+M", AppSettings.Load().HotkeyHwMonitor);
                Assert.True(win.DupInOtherSlot(MainWindow.HkSlot.Todo, "ctrl+alt+m"));

                // 反向冲突检测：其他槽位不得重复绑定硬件监控热键
                var reverseDup = win.TrySetSlot(MainWindow.HkSlot.Todo, "Ctrl+Alt+M");
                Assert.NotNull(reverseDup);
                Assert.Contains(MainWindow.SlotLabel(MainWindow.HkSlot.HwMonitor), reverseDup);

                // WM_HOTKEY (0x0312) id=0x3234 触发 ToggleHwMonitor()
                int syncCount = 0;
                win.HwMonitorSyncHook = () => syncCount++;
                var wndProc = typeof(MainWindow).GetMethod("WndProc", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var trayHwItem = (MenuItem?)typeof(MainWindow)
                    .GetField("_trayHwMonitorItem", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(win);
                var check = Assert.IsType<CheckBox>(win.FindName("SetHwMonitorCheck"));
                Assert.NotNull(trayHwItem);

                object[] args1 = [IntPtr.Zero, 0x0312, new IntPtr(0x3234), IntPtr.Zero, false];
                wndProc.Invoke(win, args1);
                Assert.True((bool)args1[4]);
                Assert.True(AppSettings.Load().HwMonitorEnabled);
                Assert.True(check.IsChecked);
                Assert.True(trayHwItem!.IsChecked);
                Assert.Equal(1, syncCount);

                object[] args2 = [IntPtr.Zero, 0x0312, new IntPtr(0x3234), IntPtr.Zero, false];
                wndProc.Invoke(win, args2);
                Assert.True((bool)args2[4]);
                Assert.False(AppSettings.Load().HwMonitorEnabled);
                Assert.False(check.IsChecked);
                Assert.False(trayHwItem.IsChecked);
                Assert.Equal(2, syncCount);

                // 清空热键
                Assert.Null(win.TrySetSlot(MainWindow.HkSlot.HwMonitor, ""));
                Assert.Equal("", AppSettings.Load().HotkeyHwMonitor);
            }
            finally
            {
                ForceCloseWindow(win);
            }
        });
    }

    [Fact]
    public void MainWindow_HwMonitorTrayMenuItem_TogglesAndLocalizes()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "HwMonitorEnabled": false
        }
        """);

        WpfStaHost.Run(() =>
        {
            var win = CreateOffscreenWindow();
            try
            {
                int syncCount = 0;
                win.HwMonitorSyncHook = () => syncCount++;

                var trayField = typeof(MainWindow).GetField("_tray", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var tray = Assert.IsType<TrayIcon>(trayField.GetValue(win));
                var itemField = typeof(MainWindow).GetField("_trayHwMonitorItem", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var item = Assert.IsType<MenuItem>(itemField.GetValue(win));

                Assert.Contains(item, tray.ContextMenu!.Items.Cast<object>());
                Assert.Equal("硬件监控", item.Header);
                Assert.False(item.IsChecked);

                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.True(AppSettings.Load().HwMonitorEnabled);
                Assert.True(item.IsChecked);
                Assert.Equal(1, syncCount);

                // 切换为英文后托盘菜单项文案刷新且保留勾选态
                var switchLang = typeof(MainWindow).GetMethod("SwitchLanguage", BindingFlags.Instance | BindingFlags.NonPublic)!;
                switchLang.Invoke(win, ["en"]);
                var enItem = Assert.IsType<MenuItem>(itemField.GetValue(win));
                Assert.Equal("Hardware Monitor", enItem.Header);
                Assert.True(enItem.IsChecked);
            }
            finally
            {
                ForceCloseWindow(win);
            }
        });
    }

    [Fact]
    public void MainWindow_HwMonitorSettingsControls_UpdateSettingsSaveAndInvokeSync()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "HwMonitorEnabled": false
        }
        """);

        WpfStaHost.Run(() =>
        {
            var win = CreateOffscreenWindow();
            try
            {
                var showSettings = typeof(MainWindow).GetMethod("ShowSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;
                showSettings.Invoke(win, null);
                WpfStaHost.Pump();

                int syncCount = 0;
                win.HwMonitorSyncHook = () => syncCount++;

                // 1) 开关 Toggle
                var toggle = Assert.IsType<CheckBox>(win.FindName("SetHwMonitorCheck"));
                toggle.IsChecked = true;
                Assert.True(AppSettings.Load().HwMonitorEnabled);
                Assert.Equal(1, syncCount);

                // 2) 多显示器下拉列表
                var screenCombo = Assert.IsType<ComboBox>(win.FindName("SetHwMonitorScreenCombo"));
                win.PopulateHwMonitorScreenList([
                    (@"\\.\DISPLAY1", "显示器 1 (主屏 · 1920×1080)"),
                    (@"\\.\DISPLAY2", "显示器 2 (2560×1440)"),
                ]);
                Assert.Equal(3, screenCombo.Items.Count);
                Assert.Equal(0, screenCombo.SelectedIndex);
                screenCombo.SelectedIndex = 2;
                Assert.Equal(@"\\.\DISPLAY2", AppSettings.Load().HwMonitorDevice);
                Assert.Equal(2, syncCount);

                // 3) 停靠位置 7 选 1
                var anchors = new (string ControlName, string ExpectedValue)[]
                {
                    ("SetHwAnchorTopLeft", "top-left"),
                    ("SetHwAnchorTopCenter", "top-center"),
                    ("SetHwAnchorBottomLeft", "bottom-left"),
                    ("SetHwAnchorBottomCenter", "bottom-center"),
                    ("SetHwAnchorBottomRight", "bottom-right"),
                    ("SetHwAnchorCustom", "custom"),
                    ("SetHwAnchorTopRight", "top-right"),
                };
                foreach (var (name, expected) in anchors)
                {
                    int before = syncCount;
                    var rb = Assert.IsType<RadioButton>(win.FindName(name));
                    rb.IsChecked = true;
                    Assert.Equal(expected, AppSettings.Load().HwMonitorAnchor);
                    Assert.Equal(before + 1, syncCount);
                }

                // 4) 坐标偏移微调（+/-8px 与直接输入夹紧）
                var xBox = Assert.IsType<TextBox>(win.FindName("SetHwOffsetXBox"));
                var yBox = Assert.IsType<TextBox>(win.FindName("SetHwOffsetYBox"));
                var xInc = Assert.IsType<Button>(win.FindName("SetHwOffsetXIncBtn"));
                var xDec = Assert.IsType<Button>(win.FindName("SetHwOffsetXDecBtn"));
                var yInc = Assert.IsType<Button>(win.FindName("SetHwOffsetYIncBtn"));
                var yDec = Assert.IsType<Button>(win.FindName("SetHwOffsetYDecBtn"));

                xInc.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(24, AppSettings.Load().HwMonitorOffsetX);
                Assert.Equal("24", xBox.Text);

                xDec.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(16, AppSettings.Load().HwMonitorOffsetX);

                yInc.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(24, AppSettings.Load().HwMonitorOffsetY);
                yDec.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(16, AppSettings.Load().HwMonitorOffsetY);

                xBox.Text = "9999";
                Assert.True(win.HasPendingHwSettingsSave);
                win.FlushPendingHwSettingsSave();
                Assert.Equal(4000, AppSettings.Load().HwMonitorOffsetX);
                yBox.Text = "-9999";
                Assert.True(win.HasPendingHwSettingsSave);
                win.FlushPendingHwSettingsSave();
                Assert.Equal(-4000, AppSettings.Load().HwMonitorOffsetY);

                // 5) 透明度滑块（0% ~ 95%，防抖落盘 + 实时预览）
                var slider = Assert.IsType<Slider>(win.FindName("SetHwOpacitySlider"));
                var opacityTb = Assert.IsType<TextBlock>(win.FindName("SetHwOpacityValueTb"));
                slider.Value = 0;
                Assert.Equal("0%", opacityTb.Text);
                Assert.True(win.HasPendingHwSettingsSave);
                win.FlushPendingHwSettingsSave();
                Assert.Equal(0.0, AppSettings.Load().HwMonitorOpacity, precision: 4);

                slider.Value = 95;
                Assert.Equal("95%", opacityTb.Text);
                Assert.True(win.HasPendingHwSettingsSave);
                win.FlushPendingHwSettingsSave();
                Assert.Equal(0.95, AppSettings.Load().HwMonitorOpacity, precision: 4);

                // 6) 布局样式
                var vert = Assert.IsType<RadioButton>(win.FindName("SetHwLayoutVert"));
                var horiz = Assert.IsType<RadioButton>(win.FindName("SetHwLayoutHoriz"));
                vert.IsChecked = true;
                Assert.Equal("vertical", AppSettings.Load().HwMonitorLayout);
                horiz.IsChecked = true;
                Assert.Equal("horizontal", AppSettings.Load().HwMonitorLayout);

                // 7) 刷新间隔
                var i1000 = Assert.IsType<RadioButton>(win.FindName("SetHwInterval1000"));
                var i3000 = Assert.IsType<RadioButton>(win.FindName("SetHwInterval3000"));
                i1000.IsChecked = true;
                Assert.Equal(1000, AppSettings.Load().HwMonitorIntervalMs);
                i3000.IsChecked = true;
                Assert.Equal(3000, AppSettings.Load().HwMonitorIntervalMs);

                // 8) 传感器状态提示文本与语言切换
                var statusTb = Assert.IsType<TextBlock>(win.FindName("SetHwSensorStatusText"));
                Assert.Equal(Loc.Get("Shell.HwMonitorDefaultHint"), statusTb.Text);

                win.UpdateHwMonitorSensorStatus("CPU: ThermalZone · GPU: NVML");
                Assert.Equal("CPU: ThermalZone · GPU: NVML", statusTb.Text);

                win.UpdateHwMonitorSensorStatus(null);
                Assert.Equal(Loc.Get("Shell.HwMonitorDefaultHint"), statusTb.Text);

                var switchLang = typeof(MainWindow).GetMethod("SwitchLanguage", BindingFlags.Instance | BindingFlags.NonPublic)!;
                switchLang.Invoke(win, ["en"]);
                Assert.Equal("Hardware Monitor Overlay", Assert.IsType<TextBlock>(win.FindName("HwMonitorLabelTb")).Text);
                Assert.Equal("Vertical card", vert.Content);
                Assert.Equal(Loc.Get("Shell.HwMonitorDefaultHint"), statusTb.Text);
            }
            finally
            {
                ForceCloseWindow(win);
            }
        });
    }

    [Fact]
    public void MainWindow_HwMonitorLifecycle_DisplayChangeResumeAndShutdownHooksFire()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var win = CreateOffscreenWindow();
            int repositionCount = 0;
            int shutdownCount = 0;
            win.HwMonitorRepositionHook = () => repositionCount++;
            win.HwMonitorShutdownHook = () => shutdownCount++;

            try
            {
                var wndProc = typeof(MainWindow).GetMethod("WndProc", BindingFlags.Instance | BindingFlags.NonPublic)!;

                // WM_DISPLAYCHANGE (0x007E)
                object[] dispArgs = [IntPtr.Zero, 0x007E, IntPtr.Zero, IntPtr.Zero, false];
                wndProc.Invoke(win, dispArgs);
                WpfStaHost.Pump();
                Assert.Equal(1, repositionCount);

                // WM_POWERBROADCAST (0x0218) + PBT_APMRESUMESUSPEND (0x0007)
                object[] pwrArgs = [IntPtr.Zero, 0x0218, new IntPtr(0x0007), IntPtr.Zero, false];
                wndProc.Invoke(win, pwrArgs);
                WpfStaHost.Pump();
                Assert.Equal(2, repositionCount);
            }
            finally
            {
                ForceCloseWindow(win);
            }

            Assert.Equal(1, shutdownCount);
        });
    }

    [Fact]
    public void MainWindow_HwMonitorOffsetBoxes_RejectInvalidInputAndRollbackOnLostFocusAndEnter()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "HwMonitorEnabled": false,
          "HwMonitorOffsetX": 32,
          "HwMonitorOffsetY": -48
        }
        """);

        WpfStaHost.Run(() =>
        {
            var win = CreateOffscreenWindow();
            try
            {
                var showSettings = typeof(MainWindow).GetMethod("ShowSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;
                showSettings.Invoke(win, null);
                WpfStaHost.Pump();

                var xBox = Assert.IsType<TextBox>(win.FindName("SetHwOffsetXBox"));
                var yBox = Assert.IsType<TextBox>(win.FindName("SetHwOffsetYBox"));
                var lostFocus = typeof(MainWindow).GetMethod("SetHwOffsetBox_LostFocus", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var keyDown = typeof(MainWindow).GetMethod("SetHwOffsetBox_KeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!;

                // 非法文本 "abc" 不改写设置，按 Enter 回滚显示为原合法值 "32"
                xBox.Text = "abc";
                Assert.Equal(32, AppSettings.Current.HwMonitorOffsetX);
                using var dummySrc = new HwndSource(0, 0, 0, 0, 0, "offsetKey", IntPtr.Zero);
                var enterArgs = new KeyEventArgs(Keyboard.PrimaryDevice, dummySrc, 0, Key.Enter)
                {
                    RoutedEvent = UIElement.KeyDownEvent,
                };
                keyDown.Invoke(win, [xBox, enterArgs]);
                Assert.True(enterArgs.Handled);
                Assert.Equal("32", xBox.Text);
                Assert.Equal(32, AppSettings.Load().HwMonitorOffsetX);

                // 单独负号 "-" 与 Int32 溢出均不改写设置，LostFocus 回滚为原合法值 "-48"
                yBox.Text = "-";
                Assert.Equal(-48, AppSettings.Current.HwMonitorOffsetY);
                lostFocus.Invoke(win, [yBox, new RoutedEventArgs(UIElement.LostFocusEvent)]);
                Assert.Equal("-48", yBox.Text);

                xBox.Text = "999999999999999999";
                Assert.Equal(32, AppSettings.Current.HwMonitorOffsetX);
                lostFocus.Invoke(win, [xBox, new RoutedEventArgs(UIElement.LostFocusEvent)]);
                Assert.Equal("32", xBox.Text);

                // 越界整数 "9999" 夹紧为 4000，按 Enter 规范化显示并立即刷盘
                xBox.Text = "9999";
                Assert.Equal(4000, AppSettings.Current.HwMonitorOffsetX);
                var enterArgs2 = new KeyEventArgs(Keyboard.PrimaryDevice, dummySrc, 0, Key.Enter)
                {
                    RoutedEvent = UIElement.KeyDownEvent,
                };
                keyDown.Invoke(win, [xBox, enterArgs2]);
                Assert.Equal("4000", xBox.Text);
                Assert.False(win.HasPendingHwSettingsSave);
                Assert.Equal(4000, AppSettings.Load().HwMonitorOffsetX);
            }
            finally
            {
                ForceCloseWindow(win);
            }
        });
    }

    [Fact]
    public void MainWindow_HwMonitorOpacitySlider_DebouncesDiskSaveAndAppliesLivePreview()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "HwMonitorEnabled": true,
          "HwMonitorOpacity": 0.72
        }
        """);

        WpfStaHost.Run(() =>
        {
            var win = CreateOffscreenWindow();
            try
            {
                var showSettings = typeof(MainWindow).GetMethod("ShowSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;
                showSettings.Invoke(win, null);
                WpfStaHost.Pump();

                var overlay = Assert.IsType<HardwareMonitorWindow>(win.HwMonitorWindow);
                var slider = Assert.IsType<Slider>(win.FindName("SetHwOpacitySlider"));

                int syncCalls = 0;
                win.HwMonitorSyncHook = () => syncCalls++;

                // 连续拖动滑块 10 步：悬浮窗外观实时更新，但不触发全量 SyncHwMonitorFromSettings 重枚举，且尚未同步刷盘
                for (int pct = 10; pct <= 50; pct += 5)
                {
                    slider.Value = pct;
                    Assert.Equal(pct / 100.0, overlay.BackgroundOpacity, precision: 4);
                }

                Assert.Equal(0, syncCalls);
                Assert.True(win.HasPendingHwSettingsSave);
                Assert.Equal(0.72, AppSettings.Load().HwMonitorOpacity, precision: 4);

                // 关闭设置浮层立即刷出防抖挂起的保存
                var closeSettings = typeof(MainWindow).GetMethod("CloseSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;
                closeSettings.Invoke(win, null);
                Assert.False(win.HasPendingHwSettingsSave);
                Assert.Equal(0.50, AppSettings.Load().HwMonitorOpacity, precision: 4);
            }
            finally
            {
                ForceCloseWindow(win);
            }
        });
    }

    [Fact]
    public void MainWindow_HwMonitorScreenCombo_DisconnectedDeviceShowsOfflineEntryAndAllowsResetToAuto()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "HwMonitorEnabled": false,
          "HwMonitorDevice": "\\\\.\\DISPLAY_OFFLINE_7"
        }
        """);

        WpfStaHost.Run(() =>
        {
            var win = CreateOffscreenWindow();
            try
            {
                var screenCombo = Assert.IsType<ComboBox>(win.FindName("SetHwMonitorScreenCombo"));
                win.PopulateHwMonitorScreenList([
                    (@"\\.\DISPLAY1", "显示器 1 (主屏 · 1920×1080)"),
                ]);

                // 0=自动, 1=DISPLAY1, 2=已断开占位项（且默认选中占位项）
                Assert.Equal(3, screenCombo.Items.Count);
                Assert.Equal(2, screenCombo.SelectedIndex);
                var offlineItem = Assert.IsType<ComboBoxItem>(screenCombo.Items[2]);
                Assert.Equal(@"\\.\DISPLAY_OFFLINE_7", offlineItem.Tag);
                Assert.Contains("已断开", offlineItem.Content?.ToString() ?? "");

                // 用户可点选第 0 项「主显示器 (自动)」顺利触发 SelectionChanged 重置为空串，并清理占位项
                screenCombo.SelectedIndex = 0;
                Assert.Equal("", AppSettings.Load().HwMonitorDevice);
                Assert.Equal(2, screenCombo.Items.Count);
                Assert.Equal(0, screenCombo.SelectedIndex);
            }
            finally
            {
                ForceCloseWindow(win);
            }
        });
    }

    [Fact]
    public void AppSettings_ResetAfterCorruption_And_DataBackup_CoverAllHwMonitorFields()
    {
        using var sb = new SandboxScope();

        // 1) 损坏 settings.json 后调用 ResetAfterCorruption：所有 9 项 HwMonitor* 与 HotkeyHwMonitor 归零为默认值
        File.WriteAllText(sb.PathInData("settings.json"), "{ invalid-json");
        _ = AppSettings.Load();
        Assert.True(AppSettings.LastLoadFailed);

        var reset = AppSettings.ResetAfterCorruption();
        Assert.False(AppSettings.LastLoadFailed);
        Assert.False(reset.HwMonitorEnabled);
        Assert.Equal("", reset.HotkeyHwMonitor);
        Assert.Equal("", reset.HwMonitorDevice);
        Assert.Equal("top-right", reset.HwMonitorAnchor);
        Assert.Equal(16, reset.HwMonitorOffsetX);
        Assert.Equal(16, reset.HwMonitorOffsetY);
        Assert.Equal(0.72, reset.HwMonitorOpacity, precision: 4);
        Assert.Equal("horizontal", reset.HwMonitorLayout);
        Assert.Equal(1500, reset.HwMonitorIntervalMs);
        Assert.Equal(12.0, reset.HwMonitorFontSize, precision: 4);
        Assert.True(reset.HwMonitorShowCpu);
        Assert.True(reset.HwMonitorShowGpu);
        Assert.True(reset.HwMonitorShowRam);
        Assert.True(reset.HwMonitorShowVram);
        Assert.True(reset.HwMonitorShowNet);
        Assert.True(reset.HwMonitorShowDisk);

        // 2) DataBackup 导出与导入恢复完整保留全部 HwMonitor* 与 HotkeyHwMonitor
        var custom = new AppSettings
        {
            HwMonitorEnabled = true,
            HotkeyHwMonitor = "Ctrl+Alt+M",
            HwMonitorDevice = @"\\.\DISPLAY2",
            HwMonitorAnchor = "bottom-center",
            HwMonitorOffsetX = -88,
            HwMonitorOffsetY = 44,
            HwMonitorOpacity = 0.35,
            HwMonitorLayout = "vertical",
            HwMonitorIntervalMs = 2000,
            HwMonitorFontSize = 19.0,
            HwMonitorShowCpu = false,
            HwMonitorShowGpu = true,
            HwMonitorShowRam = true,
            HwMonitorShowVram = false,
            HwMonitorShowNet = true,
            HwMonitorShowDisk = false,
        };
        custom.Save();
        TodoStorage.Save([]);

        var exportDir = Path.Combine(Path.GetTempPath(), "jb-hw-backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(exportDir);
        try
        {
            var zipPath = Path.Combine(exportDir, "hw-backup.zip");
            DataBackup.Export(zipPath);

            // 用默认值覆写本地 settings.json 再执行恢复
            new AppSettings().Save();
            Assert.False(AppSettings.Load().HwMonitorEnabled);

            DataBackup.Restore(zipPath);
            var restored = AppSettings.Load();
            Assert.True(restored.HwMonitorEnabled);
            Assert.Equal("Ctrl+Alt+M", restored.HotkeyHwMonitor);
            Assert.Equal(@"\\.\DISPLAY2", restored.HwMonitorDevice);
            Assert.Equal("bottom-center", restored.HwMonitorAnchor);
            Assert.Equal(-88, restored.HwMonitorOffsetX);
            Assert.Equal(44, restored.HwMonitorOffsetY);
            Assert.Equal(0.35, restored.HwMonitorOpacity, precision: 4);
            Assert.Equal("vertical", restored.HwMonitorLayout);
            Assert.Equal(2000, restored.HwMonitorIntervalMs);
            Assert.Equal(19.0, restored.HwMonitorFontSize, precision: 4);
            Assert.False(restored.HwMonitorShowCpu);
            Assert.True(restored.HwMonitorShowGpu);
            Assert.True(restored.HwMonitorShowRam);
            Assert.False(restored.HwMonitorShowVram);
            Assert.True(restored.HwMonitorShowNet);
            Assert.False(restored.HwMonitorShowDisk);
        }
        finally
        {
            if (Directory.Exists(exportDir)) Directory.Delete(exportDir, true);
        }
    }

    [Fact]
    public void MainWindow_HkHwMonitorCapture_EscapeDoesNotCloseSettingsOverlay()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "HwMonitorEnabled": false,
          "FirstRunGuideShown": true
        }
        """);

        WpfStaHost.Run(() =>
        {
            var win = CreateOffscreenWindow();
            win.Show();
            WpfStaHost.Pump();
            try
            {
                var showSettings = typeof(MainWindow).GetMethod("ShowSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;
                showSettings.Invoke(win, null);
                WpfStaHost.Pump();

                var settingsOverlay = Assert.IsType<Grid>(win.FindName("SettingsOverlay"));
                Assert.Equal(Visibility.Visible, settingsOverlay.Visibility);

                var hkHw = Assert.IsType<HotkeyBox>(win.FindName("HkHwMonitor"));
                var captureBox = Assert.IsType<Border>(hkHw.FindName("Box"));
                captureBox.Focus();
                WpfStaHost.Pump();
                Assert.True(captureBox.IsKeyboardFocused, "Expected HkHwMonitor capture box to receive keyboard focus");
                Assert.True(hkHw.IsCapturing);

                var previewKeyDown = typeof(MainWindow).GetMethod("Window_PreviewKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!;
                using var src = new HwndSource(0, 0, 0, 0, 0, "hkEsc", IntPtr.Zero);
                var escWhileCapturing = new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, Key.Escape)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent,
                    Source = captureBox,
                };
                previewKeyDown.Invoke(win, [win, escWhileCapturing]);

                // 捕获态按 Esc 不得关闭 SettingsOverlay
                Assert.Equal(Visibility.Visible, settingsOverlay.Visibility);

                // 退出捕获态后按 Esc 正常关闭 SettingsOverlay
                var exitCapture = typeof(HotkeyBox).GetMethod("ExitCapture", BindingFlags.Instance | BindingFlags.NonPublic)!;
                exitCapture.Invoke(hkHw, null);
                WpfStaHost.Pump();
                Assert.False(hkHw.IsCapturing);

                var escAfterCapture = new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, Key.Escape)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent,
                };
                previewKeyDown.Invoke(win, [win, escAfterCapture]);
                Assert.Equal(Visibility.Collapsed, settingsOverlay.Visibility);
            }
            finally
            {
                ForceCloseWindow(win);
            }
        });
    }

    [Fact]
    public void AppSettings_Normalize_ClampsFontSizeAndEnforcesAtLeastOneVisibleMetric()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("settings.json");

        // 1) 超高字号夹紧为 22，全部 6 项指标为 false 时强制恢复 CPU = true
        File.WriteAllText(path, """
        {
          "HwMonitorFontSize": 48.0,
          "HwMonitorShowCpu": false,
          "HwMonitorShowGpu": false,
          "HwMonitorShowRam": false,
          "HwMonitorShowVram": false,
          "HwMonitorShowNet": false,
          "HwMonitorShowDisk": false
        }
        """);
        var high = AppSettings.Load();
        Assert.Equal(22.0, high.HwMonitorFontSize, precision: 4);
        Assert.True(high.HwMonitorShowCpu);
        Assert.False(high.HwMonitorShowGpu);
        Assert.False(high.HwMonitorShowRam);
        Assert.False(high.HwMonitorShowVram);
        Assert.False(high.HwMonitorShowNet);
        Assert.False(high.HwMonitorShowDisk);

        // 2) 超低正字号夹紧为 9；存在任一 true（仅 Disk=true）时不改写 CPU
        File.WriteAllText(path, """
        {
          "HwMonitorFontSize": 5.2,
          "HwMonitorShowCpu": false,
          "HwMonitorShowGpu": false,
          "HwMonitorShowRam": false,
          "HwMonitorShowVram": false,
          "HwMonitorShowNet": false,
          "HwMonitorShowDisk": true
        }
        """);
        var low = AppSettings.Load();
        Assert.Equal(9.0, low.HwMonitorFontSize, precision: 4);
        Assert.False(low.HwMonitorShowCpu);
        Assert.True(low.HwMonitorShowDisk);

        // 3) 0 / 负数 / NaN / Infinity 均回落默认 12.0；小数字号四舍五入为整数
        File.WriteAllText(path, """{ "HwMonitorFontSize": 0 }""");
        Assert.Equal(12.0, AppSettings.Load().HwMonitorFontSize, precision: 4);

        var neg = new AppSettings { HwMonitorFontSize = -4.0 };
        AppSettings.Normalize(neg);
        Assert.Equal(12.0, neg.HwMonitorFontSize, precision: 4);

        var nan = new AppSettings { HwMonitorFontSize = double.NaN };
        AppSettings.Normalize(nan);
        Assert.Equal(12.0, nan.HwMonitorFontSize, precision: 4);

        var inf = new AppSettings { HwMonitorFontSize = double.PositiveInfinity };
        AppSettings.Normalize(inf);
        Assert.Equal(12.0, inf.HwMonitorFontSize, precision: 4);

        var rounded = new AppSettings { HwMonitorFontSize = 14.6 };
        AppSettings.Normalize(rounded);
        Assert.Equal(15.0, rounded.HwMonitorFontSize, precision: 4);
    }

    [Fact]
    public void MainWindow_HwMonitorFontSizeSlider_PreservesLoadedValueDebouncesSaveAndLiveUpdates()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "HwMonitorEnabled": true,
          "HwMonitorFontSize": 16
        }
        """);

        WpfStaHost.Run(() =>
        {
            var win = CreateOffscreenWindow();
            try
            {
                // 确认 InitializeComponent 的 Minimum="9" 不会覆写已保存的 16 pt
                Assert.Equal(16.0, AppSettings.Current.HwMonitorFontSize, precision: 4);
                Assert.Equal(16.0, AppSettings.Load().HwMonitorFontSize, precision: 4);

                var showSettings = typeof(MainWindow).GetMethod("ShowSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;
                showSettings.Invoke(win, null);
                WpfStaHost.Pump();

                var slider = Assert.IsType<Slider>(win.FindName("SetHwFontSizeSlider"));
                var valueText = Assert.IsType<TextBlock>(win.FindName("SetHwFontSizeValueText"));
                Assert.Equal(9.0, slider.Minimum, precision: 4);
                Assert.Equal(22.0, slider.Maximum, precision: 4);
                Assert.Equal(16.0, slider.Value, precision: 4);
                Assert.Equal("16 pt", valueText.Text);

                int syncCalls = 0;
                var liveFontSizes = new List<double>();
                win.HwMonitorSyncHook = () => syncCalls++;
                win.HwMonitorFontSizeHook = size => liveFontSizes.Add(size);

                // 拖动字号滑块：立即更新文本与实时 HUD 钩子，不触发全量 SyncHwMonitorFromSettings，且防抖落盘
                slider.Value = 19;
                Assert.Equal("19 pt", valueText.Text);
                Assert.Equal([19.0], liveFontSizes);
                Assert.Equal(0, syncCalls);
                Assert.True(win.HasPendingHwSettingsSave);
                Assert.Equal(16.0, AppSettings.Load().HwMonitorFontSize, precision: 4);

                // Thumb.DragCompleted 立即刷盘
                slider.RaiseEvent(new DragCompletedEventArgs(0, 0, canceled: false)
                {
                    RoutedEvent = Thumb.DragCompletedEvent,
                });
                Assert.False(win.HasPendingHwSettingsSave);
                Assert.Equal(19.0, AppSettings.Load().HwMonitorFontSize, precision: 4);

                // 切换语言验证字号与指标标签本地化
                var switchLang = typeof(MainWindow).GetMethod("SwitchLanguage", BindingFlags.Instance | BindingFlags.NonPublic)!;
                switchLang.Invoke(win, ["en"]);
                Assert.Equal("Font Size", Assert.IsType<TextBlock>(win.FindName("HwMonitorFontSizeLabelTb")).Text);
                Assert.Equal("Visible Metrics", Assert.IsType<TextBlock>(win.FindName("HwMonitorMetricsLabelTb")).Text);
                Assert.Equal("RAM", Assert.IsType<CheckBox>(win.FindName("SetHwShowRam")).Content);
                Assert.Equal("VRAM", Assert.IsType<CheckBox>(win.FindName("SetHwShowVram")).Content);
                Assert.Equal("Net", Assert.IsType<CheckBox>(win.FindName("SetHwShowNet")).Content);
                Assert.Equal("Disk", Assert.IsType<CheckBox>(win.FindName("SetHwShowDisk")).Content);
            }
            finally
            {
                ForceCloseWindow(win);
            }
        });
    }

    [Fact]
    public void MainWindow_HwMonitorMetricCheckboxes_PersistAndEnforceLastMetricGuard()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "HwMonitorEnabled": false
        }
        """);

        WpfStaHost.Run(() =>
        {
            var win = CreateOffscreenWindow();
            try
            {
                var showSettings = typeof(MainWindow).GetMethod("ShowSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;
                showSettings.Invoke(win, null);
                WpfStaHost.Pump();

                var cpu = Assert.IsType<CheckBox>(win.FindName("SetHwShowCpu"));
                var gpu = Assert.IsType<CheckBox>(win.FindName("SetHwShowGpu"));
                var ram = Assert.IsType<CheckBox>(win.FindName("SetHwShowRam"));
                var vram = Assert.IsType<CheckBox>(win.FindName("SetHwShowVram"));
                var net = Assert.IsType<CheckBox>(win.FindName("SetHwShowNet"));
                var disk = Assert.IsType<CheckBox>(win.FindName("SetHwShowDisk"));

                Assert.True(cpu.IsChecked);
                Assert.True(gpu.IsChecked);
                Assert.True(ram.IsChecked);
                Assert.True(vram.IsChecked);
                Assert.True(net.IsChecked);
                Assert.True(disk.IsChecked);

                int syncCount = 0;
                win.HwMonitorSyncHook = () => syncCount++;

                // 依次取消前 5 项，全部立即落盘并触发同步
                cpu.IsChecked = false;
                gpu.IsChecked = false;
                ram.IsChecked = false;
                vram.IsChecked = false;
                net.IsChecked = false;
                Assert.Equal(5, syncCount);

                var persisted = AppSettings.Load();
                Assert.False(persisted.HwMonitorShowCpu);
                Assert.False(persisted.HwMonitorShowGpu);
                Assert.False(persisted.HwMonitorShowRam);
                Assert.False(persisted.HwMonitorShowVram);
                Assert.False(persisted.HwMonitorShowNet);
                Assert.True(persisted.HwMonitorShowDisk);

                // 尝试取消唯一剩余的 Disk：最后一项保护立即重新勾选，不落盘空配置
                disk.IsChecked = false;
                Assert.True(disk.IsChecked);
                Assert.Equal(5, syncCount);
                Assert.True(AppSettings.Load().HwMonitorShowDisk);

                // 重新勾选 CPU 后可以取消 Disk，但随后再尝试取消 CPU 会被拦截回弹
                cpu.IsChecked = true;
                disk.IsChecked = false;
                Assert.True(cpu.IsChecked);
                Assert.False(disk.IsChecked);
                Assert.True(AppSettings.Load().HwMonitorShowCpu);
                Assert.False(AppSettings.Load().HwMonitorShowDisk);

                cpu.IsChecked = false;
                Assert.True(cpu.IsChecked);
                Assert.True(AppSettings.Load().HwMonitorShowCpu);
            }
            finally
            {
                ForceCloseWindow(win);
            }
        });
    }

    [Fact]
    public void MainWindow_HwMonitorDragPositionCommitted_UpdatesSettingsAndRefreshesUiWithoutReentrancy()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "HwMonitorEnabled": true,
          "HwMonitorAnchor": "top-right",
          "HwMonitorOffsetX": 16,
          "HwMonitorOffsetY": 16
        }
        """);

        WpfStaHost.Run(() =>
        {
            var win = CreateOffscreenWindow();
            try
            {
                var showSettings = typeof(MainWindow).GetMethod("ShowSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;
                showSettings.Invoke(win, null);
                WpfStaHost.Pump();

                win.SetHwMonitorDragUnlock(true);
                Assert.True(win.IsHwMonitorDragUnlocked);

                int syncCalls = 0;
                win.HwMonitorSyncHook = () => syncCalls++;

                // 拖动提交新屏幕与坐标（含空白与超界值测试 Normalize）
                win.OnHwMonitorDragPositionCommitted(@"  \\.\DISPLAY_DRAG_2  ", 480, -9999);

                // 1) _settings 与磁盘持久化更新为 custom 与归一化后的坐标
                Assert.Equal(@"\\.\DISPLAY_DRAG_2", AppSettings.Current.HwMonitorDevice);
                Assert.Equal("custom", AppSettings.Current.HwMonitorAnchor);
                Assert.Equal(480, AppSettings.Current.HwMonitorOffsetX);
                Assert.Equal(-4000, AppSettings.Current.HwMonitorOffsetY);

                var loaded = AppSettings.Load();
                Assert.Equal(@"\\.\DISPLAY_DRAG_2", loaded.HwMonitorDevice);
                Assert.Equal("custom", loaded.HwMonitorAnchor);
                Assert.Equal(480, loaded.HwMonitorOffsetX);
                Assert.Equal(-4000, loaded.HwMonitorOffsetY);

                // 2) Settings UI 控件干净同步，且在 _hwUiSyncing 保护下不触发回流 SyncHwMonitorFromSettings
                Assert.Equal(0, syncCalls);
                var screenCombo = Assert.IsType<ComboBox>(win.FindName("SetHwMonitorScreenCombo"));
                var selectedItem = Assert.IsType<ComboBoxItem>(screenCombo.SelectedItem);
                Assert.Equal(@"\\.\DISPLAY_DRAG_2", selectedItem.Tag);
                Assert.True(Assert.IsType<RadioButton>(win.FindName("SetHwAnchorCustom")).IsChecked);
                Assert.False(Assert.IsType<RadioButton>(win.FindName("SetHwAnchorTopRight")).IsChecked);
                Assert.Equal("480", Assert.IsType<TextBox>(win.FindName("SetHwOffsetXBox")).Text);
                Assert.Equal("-4000", Assert.IsType<TextBox>(win.FindName("SetHwOffsetYBox")).Text);

                // 拖动提交位置后保持解锁状态，允许用户继续微调，直到显式锁定/Esc/关闭设置
                Assert.True(win.IsHwMonitorDragUnlocked);
            }
            finally
            {
                ForceCloseWindow(win);
            }
        });
    }

    [Fact]
    public void MainWindow_HwMonitorDragUnlock_AutoEnablesUpdatesUiAndAutoRelocksSafely()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "HwMonitorEnabled": false,
          "FirstRunGuideShown": true
        }
        """);

        WpfStaHost.Run(() =>
        {
            var win = CreateOffscreenWindow();
            win.Show();
            WpfStaHost.Pump();
            try
            {
                var showSettings = typeof(MainWindow).GetMethod("ShowSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var closeSettings = typeof(MainWindow).GetMethod("CloseSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var hideToTray = typeof(MainWindow).GetMethod("HideToTray", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var previewKeyDown = typeof(MainWindow).GetMethod("Window_PreviewKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var onDeactivated = typeof(Window).GetMethod("OnDeactivated", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var wndProc = typeof(MainWindow).GetMethod("WndProc", BindingFlags.Instance | BindingFlags.NonPublic)!;

                showSettings.Invoke(win, null);
                WpfStaHost.Pump();

                var unlockBtn = Assert.IsType<Button>(win.FindName("SetHwDragUnlockBtn"));
                var hintText = Assert.IsType<TextBlock>(win.FindName("SetHwDragHintText"));
                var settingsOverlay = Assert.IsType<Grid>(win.FindName("SettingsOverlay"));
                var monitorCheck = Assert.IsType<CheckBox>(win.FindName("SetHwMonitorCheck"));
                var trayItem = Assert.IsType<MenuItem>(typeof(MainWindow)
                    .GetField("_trayHwMonitorItem", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(win));

                var unlockEvents = new List<bool>();
                win.HwMonitorDragUnlockHook = unlocked => unlockEvents.Add(unlocked);

                // 初始处于锁定状态
                Assert.False(win.IsHwMonitorDragUnlocked);
                Assert.Equal(Loc.Get("Shell.HwMonitorDragUnlock"), unlockBtn.Content);
                Assert.Equal(Visibility.Collapsed, hintText.Visibility);

                // 1) 点击解锁按钮：监控原本关闭时自动开启监控、勾选复选框与托盘、高亮按钮并显示提示
                unlockBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(win.IsHwMonitorDragUnlocked);
                Assert.True(AppSettings.Load().HwMonitorEnabled);
                Assert.True(monitorCheck.IsChecked);
                Assert.True(trayItem.IsChecked);
                Assert.NotNull(win.HwMonitorWindow);
                Assert.Equal(Loc.Get("Shell.HwMonitorDragLock"), unlockBtn.Content);
                Assert.Same(win.TryFindResource("HwDragUnlockActiveBtn"), unlockBtn.Style);
                Assert.Equal(Visibility.Visible, hintText.Visibility);
                Assert.Equal(Loc.Get("Shell.HwMonitorDragHint"), hintText.Text);
                Assert.Equal([true], unlockEvents);

                // 2) MainWindow 失焦（点击悬浮窗准备拖动）绝不自动重新锁定
                onDeactivated.Invoke(win, [EventArgs.Empty]);
                Assert.True(win.IsHwMonitorDragUnlocked);

                // 3) 解锁状态下按 Esc：优先退出拖动解锁态，且保持 SettingsOverlay 打开；再按一次 Esc 才关闭设置
                using var src = new HwndSource(0, 0, 0, 0, 0, "dragEsc", IntPtr.Zero);
                var esc1 = new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, Key.Escape)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent,
                };
                previewKeyDown.Invoke(win, [win, esc1]);
                Assert.True(esc1.Handled);
                Assert.False(win.IsHwMonitorDragUnlocked);
                Assert.Equal(Visibility.Collapsed, hintText.Visibility);
                Assert.Equal(Visibility.Visible, settingsOverlay.Visibility);
                Assert.Same(win.TryFindResource("ChipBtn"), unlockBtn.Style);

                var esc2 = new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, Key.Escape)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent,
                };
                previewKeyDown.Invoke(win, [win, esc2]);
                Assert.True(esc2.Handled);
                Assert.Equal(Visibility.Collapsed, settingsOverlay.Visibility);

                // 4) CloseSettings() 自动重新锁定
                showSettings.Invoke(win, null);
                WpfStaHost.Pump();
                win.SetHwMonitorDragUnlock(true);
                Assert.True(win.IsHwMonitorDragUnlocked);
                closeSettings.Invoke(win, null);
                Assert.False(win.IsHwMonitorDragUnlocked);

                // 5) 关闭 HwMonitorEnabled（Settings 复选框 / 热键 / 托盘）均自动重新锁定
                showSettings.Invoke(win, null);
                win.SetHwMonitorDragUnlock(true);
                monitorCheck.IsChecked = false;
                Assert.False(win.IsHwMonitorDragUnlocked);

                win.SetHwMonitorDragUnlock(true);
                Assert.True(win.IsHwMonitorDragUnlocked);
                object[] hkArgs = [IntPtr.Zero, 0x0312, new IntPtr(0x3234), IntPtr.Zero, false];
                wndProc.Invoke(win, hkArgs);
                Assert.False(win.IsHwMonitorDragUnlocked);
                Assert.False(AppSettings.Current.HwMonitorEnabled);

                win.SetHwMonitorDragUnlock(true);
                Assert.True(win.IsHwMonitorDragUnlocked);
                trayItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.False(win.IsHwMonitorDragUnlocked);
                Assert.False(AppSettings.Current.HwMonitorEnabled);

                // 6) MainWindow 最小化自动重新锁定
                win.SetHwMonitorDragUnlock(true);
                Assert.True(win.IsHwMonitorDragUnlocked);
                win.WindowState = WindowState.Minimized;
                WpfStaHost.Pump();
                Assert.False(win.IsHwMonitorDragUnlocked);

                // 7) HideToTray 自动重新锁定
                win.WindowState = WindowState.Normal;
                WpfStaHost.Pump();
                win.SetHwMonitorDragUnlock(true);
                Assert.True(win.IsHwMonitorDragUnlocked);
                hideToTray.Invoke(win, [false]);
                Assert.False(win.IsHwMonitorDragUnlocked);

                // 8) ShutdownHwMonitor 自动重新锁定
                win.Show();
                WpfStaHost.Pump();
                win.SetHwMonitorDragUnlock(true);
                Assert.True(win.IsHwMonitorDragUnlocked);
            }
            finally
            {
                ForceCloseWindow(win);
            }

            Assert.False(win.IsHwMonitorDragUnlocked);
        });
    }

    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    static Button? FindButtonByContent(DependencyObject root, string expectedContent)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button btn && string.Equals(btn.Content?.ToString(), expectedContent, StringComparison.Ordinal))
                return btn;
            var found = FindButtonByContent(child, expectedContent);
            if (found != null)
                return found;
        }
        return null;
    }

    [Fact]
    public void MainWindow_HwMonitorDragUnlock_RelocksOnResetAfterCorruptionAndExternalWmClose()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "HwMonitorEnabled": true,
          "FirstRunGuideShown": true
        }
        """);

        WpfStaHost.Run(() =>
        {
            var win = CreateOffscreenWindow();
            win.Show();
            WpfStaHost.Pump();
            try
            {
                var showSettings = typeof(MainWindow).GetMethod("ShowSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;
                showSettings.Invoke(win, null);
                WpfStaHost.Pump();

                var unlockBtn = Assert.IsType<Button>(win.FindName("SetHwDragUnlockBtn"));
                var hintText = Assert.IsType<TextBlock>(win.FindName("SetHwDragHintText"));

                // 1) 解锁态收到外部 WM_CLOSE 关闭悬浮窗 -> 自动重锁、恢复按钮样式并停止后台采集服务
                win.SetHwMonitorDragUnlock(true);
                WpfStaHost.Pump();
                var overlay = Assert.IsType<HardwareMonitorWindow>(win.HwMonitorWindow);
                var overlayHwnd = new WindowInteropHelper(overlay).Handle;
                Assert.NotEqual(IntPtr.Zero, overlayHwnd);
                Assert.True(win.IsHwMonitorDragUnlocked);
                Assert.NotNull(win.HwMonitorService);

                const uint WM_CLOSE = 0x0010;
                SendMessage(overlayHwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                WpfStaHost.Pump();

                Assert.False(win.IsHwMonitorDragUnlocked);
                Assert.Null(win.HwMonitorWindow);
                Assert.Null(win.HwMonitorService);
                Assert.Equal(Visibility.Collapsed, hintText.Visibility);
                Assert.Same(win.TryFindResource("ChipBtn"), unlockBtn.Style);

                // 2) 解锁态下触发 settings.json 损坏重置（ResetAfterCorruption）-> 自动重锁并停用悬浮窗
                win.SetHwMonitorDragUnlock(true);
                WpfStaHost.Pump();
                Assert.True(win.IsHwMonitorDragUnlocked);
                Assert.NotNull(win.HwMonitorWindow);

                File.WriteAllText(sb.PathInData("settings.json"), "{ invalid-json");
                _ = AppSettings.Load();
                Assert.True(AppSettings.LastLoadFailed);

                var promptTask = win.HandleSettingsCorruptionPromptAsync();
                WpfStaHost.Pump();
                var resetBtn = FindButtonByContent(win, Loc.Get("Shell.SettingsCorruptReset"));
                Assert.NotNull(resetBtn);
                resetBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                for (int i = 0; i < 40 && !promptTask.IsCompleted; i++)
                {
                    WpfStaHost.Pump();
                    if (!promptTask.IsCompleted) Thread.Sleep(10);
                }
                Assert.True(promptTask.IsCompletedSuccessfully, "HandleSettingsCorruptionPromptAsync did not complete");
                Assert.False(AppSettings.LastLoadFailed);
                Assert.False(win.IsHwMonitorDragUnlocked);
                Assert.False(AppSettings.Current.HwMonitorEnabled);
                Assert.Null(win.HwMonitorWindow);
                Assert.Null(win.HwMonitorService);
                Assert.Equal(Visibility.Collapsed, hintText.Visibility);
            }
            finally
            {
                ForceCloseWindow(win);
            }
        });
    }

    [Fact]
    public void MainWindow_BackupExportAndImport_FlushesPendingDebouncedHwSettings()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "HwMonitorEnabled": true,
          "HwMonitorFontSize": 12,
          "HwMonitorOpacity": 0.72,
          "FirstRunGuideShown": true
        }
        """);
        TodoStorage.Save([]);

        WpfStaHost.Run(() =>
        {
            var win = CreateOffscreenWindow();
            try
            {
                var showSettings = typeof(MainWindow).GetMethod("ShowSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;
                showSettings.Invoke(win, null);
                WpfStaHost.Pump();

                var fontSlider = Assert.IsType<Slider>(win.FindName("SetHwFontSizeSlider"));
                var opacitySlider = Assert.IsType<Slider>(win.FindName("SetHwOpacitySlider"));

                // 1) ExportBackup 刷盘 250ms 防抖期内的字号与透明度修改
                fontSlider.Value = 17;
                opacitySlider.Value = 35;
                Assert.True(win.HasPendingHwSettingsSave);
                Assert.Equal(12.0, AppSettings.Load().HwMonitorFontSize, precision: 3);

                var exportZip = Path.Combine(sb.TempDir, "hw-flush-export.zip");
                win.ExportBackup(exportZip);

                Assert.False(win.HasPendingHwSettingsSave);
                using (var zip = ZipFile.OpenRead(exportZip))
                {
                    var entry = zip.GetEntry("settings.json");
                    Assert.NotNull(entry);
                    using var reader = new StreamReader(entry!.Open());
                    var packed = JsonSerializer.Deserialize(reader.ReadToEnd(), AppSettingsJsonContext.Default.AppSettings)!;
                    Assert.Equal(17.0, packed.HwMonitorFontSize, precision: 3);
                    Assert.Equal(0.35, packed.HwMonitorOpacity, precision: 3);
                }

                // 2) ImportBackupFromPathAsync 在 ExportToTemp() 前刷盘防抖硬件设置，确保导入前安全副本含最新修改
                fontSlider.Value = 21;
                opacitySlider.Value = 80;
                Assert.True(win.HasPendingHwSettingsSave);

                var importTask = win.ImportBackupFromPathAsync(exportZip, skipConfirm: true, shutdownApp: false);
                for (int i = 0; i < 60 && !importTask.IsCompleted; i++)
                {
                    WpfStaHost.Pump();
                    if (!importTask.IsCompleted) Thread.Sleep(10);
                }
                Assert.True(importTask.IsCompletedSuccessfully);
                Assert.True(importTask.Result);
                Assert.False(win.HasPendingHwSettingsSave);

                var preimports = Directory.GetFiles(sb.TempDir, "JeffBox-preimport-*.zip");
                Assert.NotEmpty(preimports);
                using (var preZip = ZipFile.OpenRead(preimports.OrderByDescending(File.GetLastWriteTimeUtc).First()))
                {
                    var entry = preZip.GetEntry("settings.json");
                    Assert.NotNull(entry);
                    using var reader = new StreamReader(entry!.Open());
                    var preSettings = JsonSerializer.Deserialize(reader.ReadToEnd(), AppSettingsJsonContext.Default.AppSettings)!;
                    Assert.Equal(21.0, preSettings.HwMonitorFontSize, precision: 3);
                    Assert.Equal(0.80, preSettings.HwMonitorOpacity, precision: 3);
                }
            }
            finally
            {
                ForceCloseWindow(win);
            }
        });
    }
}

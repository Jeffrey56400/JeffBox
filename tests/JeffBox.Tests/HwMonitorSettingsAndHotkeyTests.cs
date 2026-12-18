using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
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
                Assert.Equal(4000, AppSettings.Load().HwMonitorOffsetX);
                yBox.Text = "-9999";
                Assert.Equal(-4000, AppSettings.Load().HwMonitorOffsetY);

                // 5) 透明度滑块（0% ~ 95%）
                var slider = Assert.IsType<Slider>(win.FindName("SetHwOpacitySlider"));
                var opacityTb = Assert.IsType<TextBlock>(win.FindName("SetHwOpacityValueTb"));
                slider.Value = 0;
                Assert.Equal("0%", opacityTb.Text);
                Assert.Equal(0.0, AppSettings.Load().HwMonitorOpacity, precision: 4);

                slider.Value = 95;
                Assert.Equal("95%", opacityTb.Text);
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
}

using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;
using Xunit.Abstractions;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using RadioButton = System.Windows.Controls.RadioButton;
using Rectangle = System.Windows.Shapes.Rectangle;
using TextBox = System.Windows.Controls.TextBox;

namespace JeffBox.Tests;

public class HwMonitorIntegrationTests
{
    readonly ITestOutputHelper _output;

    public HwMonitorIntegrationTests(ITestOutputHelper output) => _output = output;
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
    public void DisabledByDefault_IsLazyZeroExtraWindows_And_SettingsPopulatesLiveMonitors()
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
                Assert.Null(win.HwMonitorWindow);
                Assert.Null(win.HwMonitorService);
                Assert.Empty(Application.Current.Windows.OfType<HardwareMonitorWindow>());

                var showSettings = typeof(MainWindow).GetMethod("ShowSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;
                showSettings.Invoke(win, null);
                WpfStaHost.Pump();

                var liveMonitors = MonitorPlacement.EnumerateMonitors();
                Assert.NotEmpty(liveMonitors);

                var screenCombo = Assert.IsType<ComboBox>(win.FindName("SetHwMonitorScreenCombo"));
                Assert.Equal(liveMonitors.Count + 1, screenCombo.Items.Count);
                Assert.Equal("", Assert.IsType<ComboBoxItem>(screenCombo.Items[0]).Tag);
                Assert.Equal(liveMonitors[0].DeviceName, Assert.IsType<ComboBoxItem>(screenCombo.Items[1]).Tag);
                Assert.Equal(liveMonitors[0].FormatLabel(zh: true), Assert.IsType<ComboBoxItem>(screenCombo.Items[1]).Content);

                // Still zero extra windows/services while disabled
                Assert.Null(win.HwMonitorWindow);
                Assert.Null(win.HwMonitorService);
            }
            finally
            {
                ForceCloseWindow(win);
            }
        });
    }

    [Fact]
    public void EnableDisableViaSettingsAndHotkey_EnforcesClickThroughStylesTopmostTelemetryThemeAndLiveConfig()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "Theme": "dark",
          "HwMonitorEnabled": false,
          "HotkeyHwMonitor": "Ctrl+Alt+M",
          "HwMonitorAnchor": "top-right",
          "HwMonitorOffsetX": 16,
          "HwMonitorOffsetY": 16,
          "HwMonitorOpacity": 0.72,
          "HwMonitorLayout": "horizontal",
          "HwMonitorIntervalMs": 1500
        }
        """);

        WpfStaHost.Run(() =>
        {
            var prevTheme = Theme.Current;
            var win = CreateOffscreenWindow();
            try
            {
                var showSettings = typeof(MainWindow).GetMethod("ShowSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;
                showSettings.Invoke(win, null);
                WpfStaHost.Pump();

                // 1) Enable via Settings CheckBox
                var toggle = Assert.IsType<CheckBox>(win.FindName("SetHwMonitorCheck"));
                toggle.IsChecked = true;
                WpfStaHost.Pump();

                var overlay = win.HwMonitorWindow;
                var service = win.HwMonitorService;
                Assert.NotNull(overlay);
                Assert.NotNull(service);
                Assert.True(service!.IsRunning);
                Assert.True(overlay!.IsVisible);
                Assert.True(overlay.Topmost);
                Assert.False(overlay.IsHitTestVisible);
                Assert.False(overlay.Focusable);
                Assert.False(overlay.ShowInTaskbar);
                Assert.False(overlay.ShowActivated);
                Assert.Equal(WindowStyle.None, overlay.WindowStyle);
                Assert.True(overlay.AllowsTransparency);

                var overlayHwnd = new WindowInteropHelper(overlay).Handle;
                Assert.NotEqual(IntPtr.Zero, overlayHwnd);
                long exStyle = (long)Native.GetWindowLongPtr(overlayHwnd, Native.GWL_EXSTYLE);
                Assert.True((exStyle & Native.WS_EX_TRANSPARENT) != 0, "Missing WS_EX_TRANSPARENT");
                Assert.True((exStyle & Native.WS_EX_LAYERED) != 0, "Missing WS_EX_LAYERED");
                Assert.True((exStyle & Native.WS_EX_TOOLWINDOW) != 0, "Missing WS_EX_TOOLWINDOW");
                Assert.True((exStyle & Native.WS_EX_NOACTIVATE) != 0, "Missing WS_EX_NOACTIVATE");
                Assert.True((exStyle & Native.WS_EX_TOPMOST) != 0, "Missing WS_EX_TOPMOST");

                // 2) Live telemetry propagation to overlay & Settings diagnostic label
                var snap = service.SampleNow();
                Assert.NotNull(snap.CpuUsagePercent);
                Assert.NotNull(snap.MemoryUsagePercent);
                WpfStaHost.Pump();

                Assert.True(win.LastHwMonitorSnapshot.HasValue);
                var cpuText = Assert.IsType<TextBlock>(overlay.FindName("HValCpuUsage")).Text;
                var ramText = Assert.IsType<TextBlock>(overlay.FindName("HValRamUsage")).Text;
                Assert.NotEqual("--%", cpuText);
                Assert.NotEqual("--%", ramText);

                var statusTb = Assert.IsType<TextBlock>(win.FindName("SetHwSensorStatusText"));
                Assert.Contains("CPU 温度:", statusTb.Text);
                Assert.Contains("GPU:", statusTb.Text);

                // Language switch updates both monitor dropdown & live diagnostic label
                var switchLang = typeof(MainWindow).GetMethod("SwitchLanguage", BindingFlags.Instance | BindingFlags.NonPublic)!;
                switchLang.Invoke(win, ["en"]);
                WpfStaHost.Pump();
                Assert.Contains("CPU Temp:", statusTb.Text);
                Assert.Contains("GPU:", statusTb.Text);

                // 3) Theme.Changed updates overlay surface color cleanly
                var border = Assert.IsType<Border>(overlay.FindName("SurfaceBorder"));
                var darkBg = Assert.IsType<SolidColorBrush>(border.Background).Color;
                Theme.Apply(Theme.Light);
                WpfStaHost.Pump();
                var lightBg = Assert.IsType<SolidColorBrush>(border.Background).Color;
                Assert.NotEqual(darkBg, lightBg);
                Theme.Apply(Theme.Dark);
                WpfStaHost.Pump();

                // 4) Live config updates (layout, opacity, anchor) without recreating HWND
                Assert.IsType<RadioButton>(win.FindName("SetHwLayoutVert")).IsChecked = true;
                Assert.IsType<Slider>(win.FindName("SetHwOpacitySlider")).Value = 0;
                Assert.IsType<RadioButton>(win.FindName("SetHwAnchorBottomLeft")).IsChecked = true;
                WpfStaHost.Pump();
                Assert.Equal(overlayHwnd, new WindowInteropHelper(overlay).Handle);
                Assert.True(overlay.IsVerticalLayout);
                Assert.Equal(0.0, overlay.BackgroundOpacity, precision: 4);
                Assert.Equal(HwMonitorAnchor.BottomLeft, overlay.Anchor);

                // 5) Toggle OFF via WM_HOTKEY (0x0312, id 0x3234) -> clean disposal & default hint restored
                var wndProc = typeof(MainWindow).GetMethod("WndProc", BindingFlags.Instance | BindingFlags.NonPublic)!;
                object[] hkOffArgs = [IntPtr.Zero, 0x0312, new IntPtr(0x3234), IntPtr.Zero, false];
                wndProc.Invoke(win, hkOffArgs);
                WpfStaHost.Pump();

                Assert.True((bool)hkOffArgs[4]);
                Assert.False(AppSettings.Load().HwMonitorEnabled);
                Assert.Null(win.HwMonitorWindow);
                Assert.Null(win.HwMonitorService);
                Assert.False(service.IsRunning);
                Assert.Empty(Application.Current.Windows.OfType<HardwareMonitorWindow>());
                Assert.Equal(Loc.Get("Shell.HwMonitorDefaultHint"), statusTb.Text);

                // 6) Toggle ON again via WM_HOTKEY -> fresh overlay + service with ghost styles intact
                object[] hkOnArgs = [IntPtr.Zero, 0x0312, new IntPtr(0x3234), IntPtr.Zero, false];
                wndProc.Invoke(win, hkOnArgs);
                WpfStaHost.Pump();

                Assert.True((bool)hkOnArgs[4]);
                Assert.NotNull(win.HwMonitorWindow);
                Assert.NotNull(win.HwMonitorService);
                Assert.NotSame(overlay, win.HwMonitorWindow);
                Assert.NotSame(service, win.HwMonitorService);
                Assert.True(win.HwMonitorService!.IsRunning);
                var freshHwnd = new WindowInteropHelper(win.HwMonitorWindow!).Handle;
                long freshEx = (long)Native.GetWindowLongPtr(freshHwnd, Native.GWL_EXSTYLE);
                Assert.True((freshEx & (Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE))
                    == (Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));

                // 7) Disable via Settings CheckBox
                toggle.IsChecked = false;
                WpfStaHost.Pump();
                Assert.Null(win.HwMonitorWindow);
                Assert.Null(win.HwMonitorService);
                Assert.Empty(Application.Current.Windows.OfType<HardwareMonitorWindow>());
            }
            finally
            {
                ForceCloseWindow(win);
                Theme.Apply(prevTheme);
            }
        });
    }

    [Fact]
    public void MultiMonitorPlacement_UnplugFallback_DisplayChange_And_PowerResume_KeepOverlayAnchoredAndRunning()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "HwMonitorEnabled": true,
          "HwMonitorDevice": "\\\\.\\DISPLAY_UNPLUGGED_99",
          "HwMonitorAnchor": "bottom-right",
          "HwMonitorOffsetX": 24,
          "HwMonitorOffsetY": 24,
          "HwMonitorOpacity": 0.72,
          "HwMonitorLayout": "horizontal",
          "HwMonitorIntervalMs": 1500
        }
        """);

        WpfStaHost.Run(() =>
        {
            var win = CreateOffscreenWindow();
            try
            {
                WpfStaHost.Pump();
                var overlay = win.HwMonitorWindow;
                var service = win.HwMonitorService;
                Assert.NotNull(overlay);
                Assert.NotNull(service);
                Assert.True(service!.IsRunning);

                var monitors = MonitorPlacement.EnumerateMonitors();
                var primary = MonitorPlacement.SelectTarget(monitors, "");
                Assert.True(primary.IsPrimary);

                var overlayHwnd = new WindowInteropHelper(overlay!).Handle;
                Assert.NotEqual(IntPtr.Zero, overlayHwnd);
                Assert.True(Native.GetWindowRect(overlayHwnd, out var rect));
                int primaryRight = primary.WorkArea.Left + primary.WorkArea.Width;
                int primaryBottom = primary.WorkArea.Top + primary.WorkArea.Height;
                Assert.True(rect.left >= primary.WorkArea.Left, $"Expected left {rect.left} >= {primary.WorkArea.Left}");
                Assert.True(rect.top >= primary.WorkArea.Top, $"Expected top {rect.top} >= {primary.WorkArea.Top}");
                Assert.True(rect.left < primaryRight, $"Expected left {rect.left} < {primaryRight}");
                Assert.True(rect.top < primaryBottom, $"Expected top {rect.top} < {primaryBottom}");
                Assert.True(rect.right <= primaryRight, $"Expected right {rect.right} <= {primaryRight}");
                Assert.True(rect.bottom <= primaryBottom, $"Expected bottom {rect.bottom} <= {primaryBottom}");

                // Unplugged device preference must remain preserved in settings (not clobbered by fallback)
                Assert.Equal(@"\\.\DISPLAY_UNPLUGGED_99", AppSettings.Current.HwMonitorDevice);

                // WM_DISPLAYCHANGE refreshes monitor list & keeps overlay positioned on primary
                var wndProc = typeof(MainWindow).GetMethod("WndProc", BindingFlags.Instance | BindingFlags.NonPublic)!;
                object[] dispArgs = [IntPtr.Zero, 0x007E, IntPtr.Zero, IntPtr.Zero, false];
                wndProc.Invoke(win, dispArgs);
                WpfStaHost.Pump();

                var screenCombo = Assert.IsType<ComboBox>(win.FindName("SetHwMonitorScreenCombo"));
                // 0=Auto + connected monitors + 1 labelled disconnected entry (selected)
                Assert.Equal(monitors.Count + 2, screenCombo.Items.Count);
                Assert.Equal(monitors.Count + 1, screenCombo.SelectedIndex);
                Assert.True(Native.GetWindowRect(overlayHwnd, out var rectAfterDisp));
                Assert.True(rectAfterDisp.left >= primary.WorkArea.Left && rectAfterDisp.right <= primaryRight);
                Assert.True(rectAfterDisp.top >= primary.WorkArea.Top && rectAfterDisp.bottom <= primaryBottom);

                // WM_POWERBROADCAST resume keeps overlay topmost and service running smoothly
                service.Stop();
                Assert.False(service.IsRunning);
                object[] pwrArgs = [IntPtr.Zero, 0x0218, new IntPtr(0x0007), IntPtr.Zero, false];
                wndProc.Invoke(win, pwrArgs);
                WpfStaHost.Pump();

                Assert.True(service.IsRunning);
                long exAfterResume = (long)Native.GetWindowLongPtr(overlayHwnd, Native.GWL_EXSTYLE);
                Assert.True((exAfterResume & Native.WS_EX_TOPMOST) != 0, "Expected WS_EX_TOPMOST after resume");
            }
            finally
            {
                ForceCloseWindow(win);
            }
        });
    }

    [Fact]
    public void WindowClose_And_HandleExternalQuitRequest_CleanlyDisposeServiceAndCloseOverlay()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "HwMonitorEnabled": true
        }
        """);

        // Case 1: Normal MainWindow close (OnClosed)
        WpfStaHost.Run(() =>
        {
            var win = CreateOffscreenWindow();
            WpfStaHost.Pump();
            var overlay = win.HwMonitorWindow;
            var service = win.HwMonitorService;
            Assert.NotNull(overlay);
            Assert.NotNull(service);
            Assert.True(service!.IsRunning);
            Assert.True(overlay!.IsVisible);

            ForceCloseWindow(win);

            Assert.Null(win.HwMonitorWindow);
            Assert.Null(win.HwMonitorService);
            Assert.False(service.IsRunning);
            Assert.False(overlay.IsVisible);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(overlay).Handle);
            Assert.Empty(Application.Current.Windows.OfType<HardwareMonitorWindow>());
        });

        // Case 2: External IPC quit request (HandleExternalQuitRequest)
        WpfStaHost.Run(() =>
        {
            var win = CreateOffscreenWindow();
            WpfStaHost.Pump();
            var overlay = win.HwMonitorWindow;
            var service = win.HwMonitorService;
            Assert.NotNull(overlay);
            Assert.NotNull(service);
            Assert.True(service!.IsRunning);

            int shutdownCount = 0;
            win.HwMonitorShutdownHook = () => shutdownCount++;

            win.HandleExternalQuitRequest(shutdownApplication: false);
            WpfStaHost.Pump();

            Assert.Equal(1, shutdownCount);
            Assert.Null(win.HwMonitorWindow);
            Assert.Null(win.HwMonitorService);
            Assert.False(service.IsRunning);
            Assert.False(overlay!.IsVisible);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(overlay).Handle);
            Assert.Empty(Application.Current.Windows.OfType<HardwareMonitorWindow>());
        });
    }

    [Fact]
    public void FormatHwMonitorSensorStatus_FormatsDetectedSourcesAndFallbacksInZhAndEn()
    {
        var prevLang = Loc.Lang;
        try
        {
            var full = new HardwareSnapshot(25, 55, 12, 48, 50, 16, 32, 10, 1.6, 16, "RTX 3080 Ti", "ThermalZone", "NVML");
            var fallback = new HardwareSnapshot(25, null, null, null, 50, 16, 32, null, null, null, null, null, null);

            Loc.SetLang("zh");
            Assert.Equal("传感器：CPU 温度: ThermalZone / GPU: NVML", MainWindow.FormatHwMonitorSensorStatus(full));
            Assert.Contains("CPU 温度: 不可用", MainWindow.FormatHwMonitorSensorStatus(fallback));
            Assert.Contains("GPU: 不可用", MainWindow.FormatHwMonitorSensorStatus(fallback));

            Loc.SetLang("en");
            Assert.Equal("Sensors: CPU Temp: ThermalZone / GPU: NVML", MainWindow.FormatHwMonitorSensorStatus(full));
            Assert.Contains("CPU Temp: N/A", MainWindow.FormatHwMonitorSensorStatus(fallback));
            Assert.Contains("GPU: N/A", MainWindow.FormatHwMonitorSensorStatus(fallback));

            // 隐藏对应指标时自动省略未启用传感器，避免出现误导性「不可用 / N/A」
            var fullWithDisk = new HardwareSnapshot(25, 55, 12, 48, 50, 16, 32, 10, 1.6, 16, "RTX 3080 Ti", "ThermalZone", "NVML", 1024, 512, 8.5, "PDH");
            var hiddenAll = new HardwareSnapshot(null, null, null, null, 50, 16, 32, null, null, null, null, null, null, 1024, 512, 8.5, "PDH");

            Loc.SetLang("zh");
            Assert.Equal("传感器：GPU: NVML / 磁盘: PDH", MainWindow.FormatHwMonitorSensorStatus(fullWithDisk, HwMetricMask.Gpu | HwMetricMask.Disk));
            Assert.Equal("传感器：CPU 温度: ThermalZone / 磁盘: PDH", MainWindow.FormatHwMonitorSensorStatus(fullWithDisk, HwMetricMask.Cpu | HwMetricMask.Disk));
            Assert.Equal("传感器：GPU: NVML", MainWindow.FormatHwMonitorSensorStatus(fullWithDisk, HwMetricMask.Vram));
            Assert.Equal("传感器：CPU 温度: ThermalZone / GPU: NVML", MainWindow.FormatHwMonitorSensorStatus(fullWithDisk, HwMetricMask.Cpu | HwMetricMask.Gpu));
            Assert.Equal("传感器：磁盘: PDH", MainWindow.FormatHwMonitorSensorStatus(hiddenAll, HwMetricMask.Disk));
            Assert.Equal(string.Empty, MainWindow.FormatHwMonitorSensorStatus(hiddenAll, HwMetricMask.Ram | HwMetricMask.Net));

            Loc.SetLang("en");
            Assert.Equal("Sensors: GPU: NVML / Disk: PDH", MainWindow.FormatHwMonitorSensorStatus(fullWithDisk, HwMetricMask.Gpu | HwMetricMask.Disk));
            Assert.Equal("Sensors: Disk: PDH", MainWindow.FormatHwMonitorSensorStatus(hiddenAll, HwMetricMask.Disk));
            Assert.Equal(string.Empty, MainWindow.FormatHwMonitorSensorStatus(hiddenAll, HwMetricMask.Ram | HwMetricMask.Net));
        }
        finally
        {
            Loc.SetLang(prevLang);
        }
    }

    [Fact]
    public void LiveTelemetryAndOverlayOverheadDiagnostic_ReportsRealHostSensorsAndLowFootprint()
    {
        WpfStaHost.Run(() =>
        {
            var monitors = MonitorPlacement.EnumerateMonitors();
            Assert.NotEmpty(monitors);

            using var svc = new HardwareMonitorService();
            var overlay = new HardwareMonitorWindow();
            try
            {
                overlay.ApplyConfig("", HwMonitorAnchor.TopRight, 16, 16, 0.72, verticalLayout: false);
                overlay.Show();
                WpfStaHost.Pump();

                // Warm-up sample so native DLLs/PDH/DXGI/Net/Disk are initialized
                var warm = svc.SampleNow();
                overlay.UpdateMetrics(
                    warm.CpuUsagePercent, warm.CpuTempCelsius,
                    warm.GpuUsagePercent, warm.GpuTempCelsius,
                    warm.MemoryUsagePercent, warm.VramUsagePercent,
                    warm.NetDownBytesPerSec, warm.NetUpBytesPerSec,
                    warm.DiskUsagePercent);
                WpfStaHost.Pump();

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                long memBefore = GC.GetTotalMemory(forceFullCollection: true);

                HardwareSnapshot last = warm;
                const int ticks = 4;
                var sampleDurationsMs = new double[ticks];
                var uiUpdateDurationsMs = new double[ticks];
                var totalSw = Stopwatch.StartNew();

                for (int i = 0; i < ticks; i++)
                {
                    Thread.Sleep(100);
                    var swSample = Stopwatch.StartNew();
                    last = svc.SampleNow();
                    swSample.Stop();
                    sampleDurationsMs[i] = swSample.Elapsed.TotalMilliseconds;

                    var swUi = Stopwatch.StartNew();
                    overlay.UpdateMetrics(
                        last.CpuUsagePercent, last.CpuTempCelsius,
                        last.GpuUsagePercent, last.GpuTempCelsius,
                        last.MemoryUsagePercent, last.VramUsagePercent,
                        last.NetDownBytesPerSec, last.NetUpBytesPerSec,
                        last.DiskUsagePercent);
                    WpfStaHost.Pump();
                    swUi.Stop();
                    uiUpdateDurationsMs[i] = swUi.Elapsed.TotalMilliseconds;
                }

                totalSw.Stop();
                long memAfter = GC.GetTotalMemory(forceFullCollection: false);
                long allocDeltaKb = Math.Max(0, memAfter - memBefore) / 1024;
                Array.Sort(sampleDurationsMs);
                Array.Sort(uiUpdateDurationsMs);
                double medianSampleMs = sampleDurationsMs[ticks / 2];
                double medianUiMs = uiUpdateDurationsMs[ticks / 2];

                Assert.NotNull(last.CpuUsagePercent);
                Assert.NotNull(last.MemoryUsagePercent);
                Assert.NotNull(last.NetDownBytesPerSec);
                Assert.NotNull(last.NetUpBytesPerSec);
                Assert.NotNull(last.DiskUsagePercent);
                Assert.NotEqual("--%", Assert.IsType<TextBlock>(overlay.FindName("HValCpuUsage")).Text);
                Assert.NotEqual("↓--", Assert.IsType<TextBlock>(overlay.FindName("HValNetDown")).Text);
                Assert.NotEqual("↑--", Assert.IsType<TextBlock>(overlay.FindName("HValNetUp")).Text);
                Assert.NotEqual("--%", Assert.IsType<TextBlock>(overlay.FindName("HValDiskUsage")).Text);
                Assert.True(medianSampleMs < 500.0, $"Warm SampleNow() median took {medianSampleMs:F1}ms (expected < 500ms)");
                Assert.True(medianUiMs < 250.0, $"Warm overlay UpdateMetrics() median took {medianUiMs:F1}ms (expected < 250ms)");

                _output.WriteLine(
                    $"[LIVE HOST] CPU={last.CpuUsagePercent}% Temp={last.CpuTempCelsius}°C ({last.CpuTempSource ?? "N/A"}) | " +
                    $"GPU={last.GpuUsagePercent}% Temp={last.GpuTempCelsius}°C ({last.GpuSource ?? "N/A"}, {last.GpuName ?? "N/A"}) | " +
                    $"RAM={last.MemoryUsagePercent}% ({last.MemoryUsedGb}/{last.MemoryTotalGb} GB) | " +
                    $"VRAM={last.VramUsagePercent}% ({last.VramUsedGb}/{last.VramTotalGb} GB) | " +
                    $"NET=↓{HardwareMonitorWindow.FormatNetSpeed(last.NetDownBytesPerSec)} ↑{HardwareMonitorWindow.FormatNetSpeed(last.NetUpBytesPerSec)} | " +
                    $"DISK={last.DiskUsagePercent:F1}% ({last.DiskSource ?? "N/A"})");
                _output.WriteLine(
                    $"[LIVE MONITORS] Count={monitors.Count} | " +
                    string.Join("; ", monitors.Select(m => $"{m.DeviceName}={m.FormatLabel(zh: false)}")));
                _output.WriteLine(
                    $"[LIVE OVERHEAD] {ticks} warm ticks over {totalSw.ElapsedMilliseconds}ms: " +
                    $"median SampleNow={medianSampleMs:F2}ms, median UI Update={medianUiMs:F2}ms, managed heap delta={allocDeltaKb} KB");
            }
            finally
            {
                overlay.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public void MainWindow_HideToTrayAndMinimize_LeavesOwnerlessHwMonitorOverlayVisible()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "HwMonitorEnabled": true,
          "MinimizeToTray": true,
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
                const int GWL_STYLE = -16;
                const long WS_VISIBLE = 0x10000000L;

                var overlay = Assert.IsType<HardwareMonitorWindow>(win.HwMonitorWindow);
                Assert.Null(overlay.Owner);
                var overlayHwnd = new WindowInteropHelper(overlay).Handle;
                Assert.NotEqual(IntPtr.Zero, overlayHwnd);
                Assert.True(overlay.IsVisible);
                Assert.True(((long)Native.GetWindowLongPtr(overlayHwnd, GWL_STYLE) & WS_VISIBLE) != 0);

                // HideToTray hides MainWindow while overlay remains visible
                var hideToTray = typeof(MainWindow).GetMethod("HideToTray", BindingFlags.Instance | BindingFlags.NonPublic)!;
                hideToTray.Invoke(win, [false]);
                WpfStaHost.Pump();
                Assert.False(win.IsVisible);
                Assert.True(overlay.IsVisible);
                Assert.True(((long)Native.GetWindowLongPtr(overlayHwnd, GWL_STYLE) & WS_VISIBLE) != 0);

                // Restore & Minimize MainWindow: overlay still remains visible
                win.Show();
                win.WindowState = WindowState.Minimized;
                WpfStaHost.Pump();
                Assert.True(overlay.IsVisible);
                Assert.True(((long)Native.GetWindowLongPtr(overlayHwnd, GWL_STYLE) & WS_VISIBLE) != 0);
            }
            finally
            {
                ForceCloseWindow(win);
            }
        });
    }

    [Fact]
    public void Consecutive20xToggle_ZeroThemeChangedAndHwndSourceLeaks_AndExternalCloseStopsService()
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
            static int GetThemeSubscriberCount()
            {
                var ev = (Delegate?)typeof(Theme).GetField("Changed", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null);
                return ev?.GetInvocationList().Length ?? 0;
            }

            var win = CreateOffscreenWindow();
            try
            {
                int baselineSubs = GetThemeSubscriberCount();
                var hwndSourceField = typeof(HardwareMonitorWindow).GetField("_hwndSource", BindingFlags.Instance | BindingFlags.NonPublic)!;

                for (int i = 0; i < 20; i++)
                {
                    win.SetHwMonitorEnabled(true);
                    WpfStaHost.Pump();
                    var ov = Assert.IsType<HardwareMonitorWindow>(win.HwMonitorWindow);
                    // Only HardwareMonitorWindow itself subscribes to Theme.Changed (no duplicate MainWindow subscription)
                    Assert.Equal(baselineSubs + 1, GetThemeSubscriberCount());
                    Assert.NotNull(hwndSourceField.GetValue(ov));

                    win.SetHwMonitorEnabled(false);
                    WpfStaHost.Pump();
                    Assert.Null(win.HwMonitorWindow);
                    Assert.Null(win.HwMonitorService);
                    Assert.Null(hwndSourceField.GetValue(ov));
                    Assert.Equal(baselineSubs, GetThemeSubscriberCount());
                }

                Assert.True(win.PendingHwMonitorDisposeTask.Wait(TimeSpan.FromSeconds(10)), "Pending async dispose tasks did not complete");
                Assert.Empty(Application.Current.Windows.OfType<HardwareMonitorWindow>());
                Assert.Equal(baselineSubs, GetThemeSubscriberCount());

                // External WM_CLOSE on overlay must stop and clear _hwMonitorService so it cannot spin headlessly
                win.SetHwMonitorEnabled(true);
                WpfStaHost.Pump();
                var extOverlay = Assert.IsType<HardwareMonitorWindow>(win.HwMonitorWindow);
                var extSvc = Assert.IsType<HardwareMonitorService>(win.HwMonitorService);
                Assert.True(extSvc.IsRunning);

                extOverlay.Close();
                WpfStaHost.Pump();
                Assert.Null(win.HwMonitorWindow);
                Assert.Null(win.HwMonitorService);
                Assert.False(extSvc.IsRunning);
                Assert.False(AppSettings.Current.HwMonitorEnabled);
                Assert.True(win.PendingHwMonitorDisposeTask.Wait(TimeSpan.FromSeconds(5)));
                win.ToggleHwMonitor();
                var reopened = Assert.IsType<HardwareMonitorWindow>(win.HwMonitorWindow);
                reopened.UpdateMetrics(null, null, null, null, null, null, diskUsage: 80, diskSource: "DriveSpace");
                Assert.Equal("USED", ((TextBlock)reopened.FindName("HLblDisk")).Text);
                reopened.UpdateMetrics(null, null, null, null, null, null, diskUsage: 2, diskSource: "PDH");
                Assert.Equal("DISK", ((TextBlock)reopened.FindName("VLblDisk")).Text);
            }
            finally
            {
                ForceCloseWindow(win);
            }
        });
    }

    [Fact]
    public void NonBlockingUiStopAndDispose_DoesNotFreezeUiThread_AndSessionEndingShutsDownOverlay()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "HwMonitorEnabled": true
        }
        """);

        WpfStaHost.Run(() =>
        {
            var win = CreateOffscreenWindow();
            WpfStaHost.Pump();
            try
            {
                var svc = Assert.IsType<HardwareMonitorService>(win.HwMonitorService);
                using var sampleEntered = new ManualResetEventSlim(false);
                using var releaseSample = new ManualResetEventSlim(false);

                svc.SampleTestHook = () =>
                {
                    sampleEntered.Set();
                    releaseSample.Wait(TimeSpan.FromSeconds(5));
                };

                // Kick a background sample that holds _sampleGate
                var bgSampleTask = Task.Run(() => svc.SampleNow());
                Assert.True(sampleEntered.Wait(TimeSpan.FromSeconds(5)), "Sample did not enter _sampleGate");

                try
                {
                    // Disabling on UI thread must return immediately without blocking on _sampleGate
                    var sw = Stopwatch.StartNew();
                    win.SetHwMonitorEnabled(false);
                    sw.Stop();

                    Assert.True(sw.ElapsedMilliseconds < 250, $"UI thread blocked for {sw.ElapsedMilliseconds}ms while stopping hardware monitor");
                    Assert.False(svc.IsRunning);
                    Assert.Null(win.HwMonitorService);
                    Assert.Null(win.HwMonitorWindow);
                }
                finally
                {
                    releaseSample.Set();
                }

                Assert.True(bgSampleTask.Wait(TimeSpan.FromSeconds(5)));
                Assert.True(win.PendingHwMonitorDisposeTask.Wait(TimeSpan.FromSeconds(5)));

                // Re-enable and verify App_SessionEnding (AllowSessionEnd) shuts down overlay & service
                win.SetHwMonitorEnabled(true);
                WpfStaHost.Pump();
                var overlay2 = Assert.IsType<HardwareMonitorWindow>(win.HwMonitorWindow);
                var svc2 = Assert.IsType<HardwareMonitorService>(win.HwMonitorService);
                Assert.True(overlay2.IsVisible);
                Assert.True(svc2.IsRunning);

                var appSessionEnding = typeof(MainWindow).GetMethod("App_SessionEnding", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var ctor = typeof(SessionEndingCancelEventArgs).GetConstructor(
                    BindingFlags.Instance | BindingFlags.NonPublic,
                    binder: null,
                    types: [typeof(ReasonSessionEnding)],
                    modifiers: null)!;
                var sessionArgs = (SessionEndingCancelEventArgs)ctor.Invoke([ReasonSessionEnding.Shutdown]);
                appSessionEnding.Invoke(win, [Application.Current, sessionArgs]);
                WpfStaHost.Pump();

                Assert.False(sessionArgs.Cancel);
                Assert.Null(win.HwMonitorWindow);
                Assert.Null(win.HwMonitorService);
                Assert.False(svc2.IsRunning);
                Assert.False(overlay2.IsVisible);
            }
            finally
            {
                ForceCloseWindow(win);
            }
        });
    }

    [Fact]
    public void FontSizeScaling_UpdatesLiveOverlayTypographyWithoutRecreatingHwnd_AndPersistsAcrossRestart()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "HwMonitorEnabled": true,
          "HwMonitorFontSize": 12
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
                var overlayHwnd = new WindowInteropHelper(overlay).Handle;
                Assert.NotEqual(IntPtr.Zero, overlayHwnd);
                Assert.Equal(12.0, overlay.MetricFontSize, precision: 3);

                var slider = Assert.IsType<Slider>(win.FindName("SetHwFontSizeSlider"));
                var valCpu = Assert.IsType<TextBlock>(overlay.FindName("HValCpuUsage"));
                var lblCpu = Assert.IsType<TextBlock>(overlay.FindName("HLblCpu"));
                var valNetDown = Assert.IsType<TextBlock>(overlay.FindName("HValNetDown"));
                var vValDisk = Assert.IsType<TextBlock>(overlay.FindName("VValDiskUsage"));

                int syncCalls = 0;
                win.HwMonitorSyncHook = () => syncCalls++;

                // 缩放到最小值 9pt：标签下限 8.5pt，不重建窗口、不触发全量重枚举同步
                slider.Value = 9;
                WpfStaHost.Pump();
                Assert.Equal(overlayHwnd, new WindowInteropHelper(overlay).Handle);
                Assert.Equal(0, syncCalls);
                Assert.Equal(9.0, overlay.MetricFontSize, precision: 3);
                Assert.Equal(9.0, valCpu.FontSize, precision: 3);
                Assert.Equal(8.5, lblCpu.FontSize, precision: 3);
                Assert.Equal(9.0, vValDisk.FontSize, precision: 3);
                double smallNetMinW = valNetDown.MinWidth;

                // 缩放到 20pt：数值与标签等比放大，Net 列宽同步扩容防抖动
                slider.Value = 20;
                WpfStaHost.Pump();
                Assert.Equal(overlayHwnd, new WindowInteropHelper(overlay).Handle);
                Assert.Equal(0, syncCalls);
                Assert.Equal(20.0, overlay.MetricFontSize, precision: 3);
                Assert.Equal(20.0, valCpu.FontSize, precision: 3);
                Assert.Equal(18.5, lblCpu.FontSize, precision: 3);
                Assert.Equal(20.0, vValDisk.FontSize, precision: 3);
                Assert.True(valNetDown.MinWidth > smallNetMinW * 1.8, $"Expected Net MinWidth to scale up ({smallNetMinW} -> {valNetDown.MinWidth})");

                // 拖动结束立即刷盘
                slider.RaiseEvent(new DragCompletedEventArgs(0, 0, canceled: false) { RoutedEvent = Thumb.DragCompletedEvent });
                Assert.Equal(20.0, AppSettings.Load().HwMonitorFontSize, precision: 3);

                // 关闭并重启悬浮窗后 ApplyConfig 直接以 20pt 生效
                win.SetHwMonitorEnabled(false);
                WpfStaHost.Pump();
                win.SetHwMonitorEnabled(true);
                WpfStaHost.Pump();

                var freshOverlay = Assert.IsType<HardwareMonitorWindow>(win.HwMonitorWindow);
                Assert.NotSame(overlay, freshOverlay);
                Assert.Equal(20.0, freshOverlay.MetricFontSize, precision: 3);
                Assert.Equal(20.0, Assert.IsType<TextBlock>(freshOverlay.FindName("HValCpuUsage")).FontSize, precision: 3);
            }
            finally
            {
                ForceCloseWindow(win);
            }
        });
    }

    [Fact]
    public void MetricVisibilityToggles_EnforceLastItemGuardSmartSeparatorsAndSelectiveSamplingMask()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "HwMonitorEnabled": true,
          "HwMonitorIntervalMs": 10000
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
                var service = Assert.IsType<HardwareMonitorService>(win.HwMonitorService);
                Assert.Equal(HwMetricMask.All, service.EnabledMetrics);

                var cbCpu = Assert.IsType<CheckBox>(win.FindName("SetHwShowCpu"));
                var cbGpu = Assert.IsType<CheckBox>(win.FindName("SetHwShowGpu"));
                var cbRam = Assert.IsType<CheckBox>(win.FindName("SetHwShowRam"));
                var cbVram = Assert.IsType<CheckBox>(win.FindName("SetHwShowVram"));
                var cbNet = Assert.IsType<CheckBox>(win.FindName("SetHwShowNet"));
                var cbDisk = Assert.IsType<CheckBox>(win.FindName("SetHwShowDisk"));

                int syncCalls = 0;
                int visCalls = 0;
                win.HwMonitorSyncHook = () => syncCalls++;
                win.HwMonitorVisibilityHook = () => visCalls++;

                // 关闭 GPU / RAM / VRAM / NET，仅留 CPU + DISK（轻量更新不触发全量重枚举）
                cbGpu.IsChecked = false;
                cbRam.IsChecked = false;
                cbVram.IsChecked = false;
                cbNet.IsChecked = false;
                WpfStaHost.Pump();

                // 排空创建窗口时 t=0 首帧可能仍持有 _sampleGate（旧 mask == All）的在途采样，消除慢机竞态
                _ = service.SampleNow();

                Assert.Equal(0, syncCalls);
                Assert.Equal(4, visCalls);
                Assert.Equal(HwMetricMask.Cpu | HwMetricMask.Disk, service.EnabledMetrics);
                Assert.True(overlay.ShowCpu);
                Assert.False(overlay.ShowGpu);
                Assert.False(overlay.ShowRam);
                Assert.False(overlay.ShowVram);
                Assert.False(overlay.ShowNet);
                Assert.True(overlay.ShowDisk);

                // 智能分隔线：仅 CPU 与 DISK 可见时只有 HDiv1 显示，绝无首尾或连续分隔线
                Assert.Equal(Visibility.Visible, Assert.IsType<Border>(overlay.FindName("HDiv1")).Visibility);
                Assert.Equal(Visibility.Collapsed, Assert.IsType<Border>(overlay.FindName("HDiv2")).Visibility);
                Assert.Equal(Visibility.Collapsed, Assert.IsType<Border>(overlay.FindName("HDiv3")).Visibility);
                Assert.Equal(Visibility.Collapsed, Assert.IsType<Border>(overlay.FindName("HDiv4")).Visibility);
                Assert.Equal(Visibility.Collapsed, Assert.IsType<Border>(overlay.FindName("HDiv5")).Visibility);

                // 选择性采样：停用项不执行任何探针采样工作（计数不增且快照返回 null），启用项正常采样并更新到 HUD
                int gpuBefore = service.GpuSampleCount;
                int ramBefore = service.RamSampleCount;
                int netBefore = service.NetSampleCount;
                int cpuBefore = service.CpuSampleCount;
                int diskBefore = service.DiskSampleCount;

                _ = service.SampleNow();
                Thread.Sleep(50);
                var snap = service.SampleNow();
                WpfStaHost.Pump();

                Assert.Equal(gpuBefore, service.GpuSampleCount);
                Assert.Equal(ramBefore, service.RamSampleCount);
                Assert.Equal(netBefore, service.NetSampleCount);
                Assert.True(service.CpuSampleCount >= cpuBefore + 2);
                Assert.True(service.DiskSampleCount >= diskBefore + 2);

                Assert.NotNull(snap.CpuUsagePercent);
                Assert.NotNull(snap.DiskUsagePercent);
                Assert.Null(snap.GpuUsagePercent);
                Assert.Null(snap.MemoryUsagePercent);
                Assert.Null(snap.VramUsagePercent);
                Assert.Null(snap.NetDownBytesPerSec);
                Assert.Null(snap.NetUpBytesPerSec);
                Assert.NotEqual("--%", Assert.IsType<TextBlock>(overlay.FindName("HValDiskUsage")).Text);

                // 诊断文案仅展示启用传感器（GPU 已隐藏，绝不显示「GPU: 不可用」；隐藏 CPU 后即时刷新且不显示「CPU 温度: 不可用」）
                var statusTb = Assert.IsType<TextBlock>(win.FindName("SetHwSensorStatusText"));
                Assert.DoesNotContain("GPU:", statusTb.Text);
                Assert.Null(statusTb.ToolTip);

                // 再关闭 CPU，仅剩 DISK：全部 5 条分隔线隐藏，且传感器文案实时省略 CPU
                cbCpu.IsChecked = false;
                WpfStaHost.Pump();
                Assert.DoesNotContain("CPU", statusTb.Text);
                Assert.Equal(HwMetricMask.Disk, service.EnabledMetrics);
                for (int i = 1; i <= 5; i++)
                    Assert.Equal(Visibility.Collapsed, Assert.IsType<Border>(overlay.FindName($"HDiv{i}")).Visibility);

                // 最后一项保护：尝试关闭唯一剩余的 DISK 时自动回弹，保持 DISK 开启
                cbDisk.IsChecked = false;
                WpfStaHost.Pump();
                Assert.True(cbDisk.IsChecked);
                Assert.True(overlay.ShowDisk);
                Assert.Equal(HwMetricMask.Disk, service.EnabledMetrics);

                // 重新勾选 NET：掩码恢复 Net|Disk，仅 HDiv5 可见，且真实网速传播到 HUD
                cbNet.IsChecked = true;
                WpfStaHost.Pump();
                Assert.Equal(HwMetricMask.Net | HwMetricMask.Disk, service.EnabledMetrics);
                Assert.Equal(Visibility.Visible, Assert.IsType<Border>(overlay.FindName("HDiv5")).Visibility);
                for (int i = 1; i <= 4; i++)
                    Assert.Equal(Visibility.Collapsed, Assert.IsType<Border>(overlay.FindName($"HDiv{i}")).Visibility);

                _ = service.SampleNow();
                Thread.Sleep(60);
                var netSnap = service.SampleNow();
                WpfStaHost.Pump();
                Assert.NotNull(netSnap.NetDownBytesPerSec);
                Assert.NotNull(netSnap.NetUpBytesPerSec);
                Assert.True(netSnap.NetDownBytesPerSec >= 0);
                Assert.True(netSnap.NetUpBytesPerSec >= 0);
                Assert.NotEqual("↓--", Assert.IsType<TextBlock>(overlay.FindName("HValNetDown")).Text);
                Assert.NotEqual("↑--", Assert.IsType<TextBlock>(overlay.FindName("HValNetUp")).Text);

                // 关闭后重建监控：新服务直接携带持久化掩码 Net|Disk，新悬浮窗仅展示 Net|Disk
                win.SetHwMonitorEnabled(false);
                WpfStaHost.Pump();
                win.SetHwMonitorEnabled(true);
                WpfStaHost.Pump();
                Assert.Equal(HwMetricMask.Net | HwMetricMask.Disk, Assert.IsType<HardwareMonitorService>(win.HwMonitorService).EnabledMetrics);
                var restartedOverlay = Assert.IsType<HardwareMonitorWindow>(win.HwMonitorWindow);
                Assert.False(restartedOverlay.ShowCpu);
                Assert.True(restartedOverlay.ShowNet);
                Assert.True(restartedOverlay.ShowDisk);
            }
            finally
            {
                ForceCloseWindow(win);
            }
        });
    }

    [Fact]
    public void TemporaryDragUnlock_FullLifecycle_TogglesWin32ClickThroughCommitsCustomPositionAndRestoresOnAllExitPaths()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "HwMonitorEnabled": false,
          "HwMonitorOpacity": 0.0,
          "HwMonitorAnchor": "top-right",
          "HwMonitorOffsetX": 16,
          "HwMonitorOffsetY": 16,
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

                showSettings.Invoke(win, null);
                WpfStaHost.Pump();

                var unlockBtn = Assert.IsType<Button>(win.FindName("SetHwDragUnlockBtn"));

                static void AssertUnlockedState(HardwareMonitorWindow overlay, IntPtr hwnd)
                {
                    Assert.True(overlay.IsDragUnlocked);
                    Assert.True(overlay.IsHitTestVisible);
                    long ex = (long)Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE);
                    Assert.True((ex & Native.WS_EX_TRANSPARENT) == 0, "WS_EX_TRANSPARENT must be cleared while unlocked");
                    Assert.True((ex & Native.WS_EX_NOACTIVATE) == 0, "WS_EX_NOACTIVATE must be cleared while unlocked");
                    Assert.True((ex & Native.WS_EX_LAYERED) != 0, "WS_EX_LAYERED must remain set");
                    Assert.True((ex & Native.WS_EX_TOOLWINDOW) != 0, "WS_EX_TOOLWINDOW must remain set");
                    Assert.True((ex & Native.WS_EX_TOPMOST) != 0, "WS_EX_TOPMOST must remain set");

                    bool htHandled = false;
                    IntPtr htRes = overlay.ProcessWindowMessage(Native.WM_NCHITTEST, ref htHandled);
                    Assert.False(htHandled);
                    Assert.NotEqual(new IntPtr(Native.HTTRANSPARENT), htRes);

                    bool actHandled = false;
                    _ = overlay.ProcessWindowMessage(Native.WM_MOUSEACTIVATE, ref actHandled);
                    Assert.False(actHandled);

                    var guide = Assert.IsType<Rectangle>(overlay.FindName("DragGuideBorder"));
                    Assert.Equal(Visibility.Visible, guide.Visibility);
                    var surfaceBg = Assert.IsType<SolidColorBrush>(Assert.IsType<Border>(overlay.FindName("SurfaceBorder")).Background);
                    Assert.True(surfaceBg.Color.A > 0, "0% transparent HUD must show translucent grab backdrop while unlocked");
                }

                static void AssertLockedClickThroughState(HardwareMonitorWindow overlay, IntPtr hwnd)
                {
                    Assert.False(overlay.IsDragUnlocked);
                    Assert.False(overlay.IsHitTestVisible);
                    long ex = (long)Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE);
                    Assert.True((ex & Native.WS_EX_TRANSPARENT) != 0, "WS_EX_TRANSPARENT must be restored when locked");
                    Assert.True((ex & Native.WS_EX_NOACTIVATE) != 0, "WS_EX_NOACTIVATE must be restored when locked");
                    Assert.True((ex & Native.WS_EX_LAYERED) != 0, "WS_EX_LAYERED must remain set");
                    Assert.True((ex & Native.WS_EX_TOOLWINDOW) != 0, "WS_EX_TOOLWINDOW must remain set");
                    Assert.True((ex & Native.WS_EX_TOPMOST) != 0, "WS_EX_TOPMOST must remain set");

                    bool htHandled = false;
                    IntPtr htRes = overlay.ProcessWindowMessage(Native.WM_NCHITTEST, ref htHandled);
                    Assert.True(htHandled);
                    Assert.Equal(new IntPtr(Native.HTTRANSPARENT), htRes);

                    bool actHandled = false;
                    IntPtr actRes = overlay.ProcessWindowMessage(Native.WM_MOUSEACTIVATE, ref actHandled);
                    Assert.True(actHandled);
                    Assert.Equal(new IntPtr(Native.MA_NOACTIVATE), actRes);

                    var guide = Assert.IsType<Rectangle>(overlay.FindName("DragGuideBorder"));
                    Assert.Equal(Visibility.Collapsed, guide.Visibility);
                    var surfaceBg = Assert.IsType<SolidColorBrush>(Assert.IsType<Border>(overlay.FindName("SurfaceBorder")).Background);
                    Assert.Equal(0, surfaceBg.Color.A);
                }

                // 1) 点击「解锁拖动定位」：自动开启悬浮窗并进入可拖拽态（清除 WS_EX_TRANSPARENT 与 HTTRANSPARENT）
                unlockBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();

                var overlay = Assert.IsType<HardwareMonitorWindow>(win.HwMonitorWindow);
                var overlayHwnd = new WindowInteropHelper(overlay).Handle;
                Assert.NotEqual(IntPtr.Zero, overlayHwnd);
                Assert.True(win.IsHwMonitorDragUnlocked);
                AssertUnlockedState(overlay, overlayHwnd);

                // EnsureTopmost() 在解锁态下绝不偷偷回写 WS_EX_TRANSPARENT
                overlay.EnsureTopmost();
                AssertUnlockedState(overlay, overlayHwnd);

                // 2) 模拟拖拽到副屏并松手提交：DragPositionCommitted 回流更新 Settings 的 Device/Anchor/X/Y 与设置页控件
                var monitors = new MonitorDisplayInfo[]
                {
                    new(@"\\.\DISPLAY1", 1, true, new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1040), 96, 96),
                    new(@"\\.\DISPLAY2", 2, false, new PixelRect(1920, 0, 2560, 1440), new PixelRect(1920, 0, 2560, 1400), 144, 144),
                };
                overlay.CommitDraggedWindowRect(new PixelRect(2120, 180, 420, 36), monitors);
                WpfStaHost.Pump();

                Assert.Equal(@"\\.\DISPLAY2", AppSettings.Current.HwMonitorDevice);
                Assert.Equal("custom", AppSettings.Current.HwMonitorAnchor);
                Assert.Equal(200, AppSettings.Current.HwMonitorOffsetX);
                Assert.Equal(180, AppSettings.Current.HwMonitorOffsetY);

                var persisted = AppSettings.Load();
                Assert.Equal(@"\\.\DISPLAY2", persisted.HwMonitorDevice);
                Assert.Equal("custom", persisted.HwMonitorAnchor);
                Assert.Equal(200, persisted.HwMonitorOffsetX);
                Assert.Equal(180, persisted.HwMonitorOffsetY);

                Assert.True(Assert.IsType<RadioButton>(win.FindName("SetHwAnchorCustom")).IsChecked);
                Assert.Equal("200", Assert.IsType<TextBox>(win.FindName("SetHwOffsetXBox")).Text);
                Assert.Equal("180", Assert.IsType<TextBox>(win.FindName("SetHwOffsetYBox")).Text);
                var selectedScreen = Assert.IsType<ComboBoxItem>(Assert.IsType<ComboBox>(win.FindName("SetHwMonitorScreenCombo")).SelectedItem);
                Assert.Equal(@"\\.\DISPLAY2", selectedScreen.Tag);

                // 3) 悬浮窗右键请求退出解锁（DragUnlockExitRequested）-> 100% 恢复穿透与 0% 透明背景
                overlay.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                {
                    RoutedEvent = UIElement.MouseRightButtonUpEvent,
                });
                WpfStaHost.Pump();
                Assert.False(win.IsHwMonitorDragUnlocked);
                AssertLockedClickThroughState(overlay, overlayHwnd);

                // 4) 再次解锁后关闭设置浮层（CloseSettings）-> 100% 恢复穿透
                win.SetHwMonitorDragUnlock(true);
                WpfStaHost.Pump();
                AssertUnlockedState(overlay, overlayHwnd);
                closeSettings.Invoke(win, null);
                WpfStaHost.Pump();
                Assert.False(win.IsHwMonitorDragUnlocked);
                AssertLockedClickThroughState(overlay, overlayHwnd);

                // 5) 再次解锁后 HideToTray -> 100% 恢复穿透且悬浮窗保持可见
                showSettings.Invoke(win, null);
                win.SetHwMonitorDragUnlock(true);
                WpfStaHost.Pump();
                AssertUnlockedState(overlay, overlayHwnd);
                hideToTray.Invoke(win, [false]);
                WpfStaHost.Pump();
                Assert.False(win.IsHwMonitorDragUnlocked);
                Assert.True(overlay.IsVisible);
                AssertLockedClickThroughState(overlay, overlayHwnd);

                // 6) 再次显示并解锁后最小化主窗口 -> 100% 恢复穿透
                win.Show();
                win.WindowState = WindowState.Normal;
                WpfStaHost.Pump();
                win.SetHwMonitorDragUnlock(true);
                WpfStaHost.Pump();
                AssertUnlockedState(overlay, overlayHwnd);
                win.WindowState = WindowState.Minimized;
                WpfStaHost.Pump();
                Assert.False(win.IsHwMonitorDragUnlocked);
                AssertLockedClickThroughState(overlay, overlayHwnd);

                // 7) 停用悬浮窗后事件订阅全部解绑（零泄漏）
                win.SetHwMonitorEnabled(false);
                WpfStaHost.Pump();
                Assert.Null(typeof(HardwareMonitorWindow).GetField("DragPositionCommitted", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(overlay));
                Assert.Null(typeof(HardwareMonitorWindow).GetField("DragUnlockExitRequested", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(overlay));
            }
            finally
            {
                ForceCloseWindow(win);
            }
        });
    }

    [Fact]
    public void TemporaryDragUnlock_OverlaySideExitRestoresActivationAwayFromOverlay_AndNeverActivatesOnHideMinimizeOrShutdown()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"), """
        {
          "Language": "zh",
          "HwMonitorEnabled": true,
          "HwMonitorOpacity": 0.0,
          "FirstRunGuideShown": true
        }
        """);

        WpfStaHost.Run(() =>
        {
            var win = CreateOffscreenWindow();
            win.Show();
            WpfStaHost.Pump();

            int focusRestoredCount = 0;
            win.HwMonitorFocusRestoredHook = () => focusRestoredCount++;

            try
            {
                var showSettings = typeof(MainWindow).GetMethod("ShowSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var hideToTray = typeof(MainWindow).GetMethod("HideToTray", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var clickCountSetter = typeof(MouseButtonEventArgs).GetProperty("ClickCount", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetSetMethod(nonPublic: true)!;

                showSettings.Invoke(win, null);
                WpfStaHost.Pump();

                var overlay = Assert.IsType<HardwareMonitorWindow>(win.HwMonitorWindow);
                var overlayHwnd = new WindowInteropHelper(overlay).Handle;
                Assert.NotEqual(IntPtr.Zero, overlayHwnd);

                static void ActivateOverlayForDrag(HardwareMonitorWindow target, IntPtr hwnd)
                {
                    target.Activate();
                    if (!target.IsActive)
                        Native.SetActiveWindow(hwnd);
                    WpfStaHost.Pump();
                }

                // 1) 解锁并激活悬浮窗（模拟点击/拖拽悬浮窗使其成为前台窗口），按 Esc 从悬浮窗侧退出 ->
                //    必须恢复穿透并把激活焦点从幽灵悬浮窗归还给主窗口
                win.SetHwMonitorDragUnlock(true);
                WpfStaHost.Pump();
                ActivateOverlayForDrag(overlay, overlayHwnd);
                Assert.True(overlay.IsActive, "Unlocked overlay must be activatable for dragging");

                var ovSrc = PresentationSource.FromVisual(overlay)!;
                overlay.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, ovSrc, 0, Key.Escape)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent,
                });
                WpfStaHost.Pump();

                Assert.False(win.IsHwMonitorDragUnlocked);
                Assert.False(overlay.IsDragUnlocked);
                Assert.Equal(1, focusRestoredCount);
                Assert.False(overlay.IsActive, "Relocked click-through overlay must NOT remain active foreground window");
                Assert.True(win.IsActive, "MainWindow should regain activation after overlay-side unlock exit");
                long exAfterEsc = (long)Native.GetWindowLongPtr(overlayHwnd, Native.GWL_EXSTYLE);
                Assert.True((exAfterEsc & Native.WS_EX_TRANSPARENT) != 0);
                Assert.True((exAfterEsc & Native.WS_EX_NOACTIVATE) != 0);

                // 2) 双击悬浮窗退出（ClickCount >= 2）-> 同样归还焦点且恢复穿透
                win.SetHwMonitorDragUnlock(true);
                WpfStaHost.Pump();
                ActivateOverlayForDrag(overlay, overlayHwnd);
                Assert.True(overlay.IsActive);

                var dblClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonDownEvent,
                };
                clickCountSetter.Invoke(dblClick, [2]);
                overlay.RaiseEvent(dblClick);
                WpfStaHost.Pump();

                Assert.False(win.IsHwMonitorDragUnlocked);
                Assert.Equal(2, focusRestoredCount);
                Assert.False(overlay.IsActive);
                Assert.True(win.IsActive);

                // 3) 右键悬浮窗退出 -> 同样归还焦点且恢复穿透
                win.SetHwMonitorDragUnlock(true);
                WpfStaHost.Pump();
                ActivateOverlayForDrag(overlay, overlayHwnd);
                Assert.True(overlay.IsActive);

                overlay.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                {
                    RoutedEvent = UIElement.MouseRightButtonUpEvent,
                });
                WpfStaHost.Pump();

                Assert.False(win.IsHwMonitorDragUnlocked);
                Assert.Equal(3, focusRestoredCount);
                Assert.False(overlay.IsActive);
                Assert.True(win.IsActive);

                // 4) 主窗口自身已处于激活态（悬浮窗未激活）时退出解锁 -> 不触发多余重激活
                win.SetHwMonitorDragUnlock(true);
                WpfStaHost.Pump();
                Assert.False(overlay.IsActive);
                win.SetHwMonitorDragUnlock(false);
                WpfStaHost.Pump();
                Assert.Equal(3, focusRestoredCount);

                // 5) 负向断言：HideToTray 时严禁激活主窗口
                win.SetHwMonitorDragUnlock(true);
                WpfStaHost.Pump();
                ActivateOverlayForDrag(overlay, overlayHwnd);
                Assert.True(overlay.IsActive);

                hideToTray.Invoke(win, [false]);
                WpfStaHost.Pump();
                Assert.False(win.IsHwMonitorDragUnlocked);
                Assert.False(win.IsVisible);
                Assert.Equal(3, focusRestoredCount);

                // 6) 负向断言：最小化主窗口时严禁激活主窗口
                win.Show();
                win.WindowState = WindowState.Normal;
                WpfStaHost.Pump();
                win.SetHwMonitorDragUnlock(true);
                WpfStaHost.Pump();
                ActivateOverlayForDrag(overlay, overlayHwnd);
                Assert.True(overlay.IsActive);

                win.WindowState = WindowState.Minimized;
                WpfStaHost.Pump();
                Assert.False(win.IsHwMonitorDragUnlocked);
                Assert.Equal(WindowState.Minimized, win.WindowState);
                Assert.Equal(3, focusRestoredCount);

                // 7) 负向断言：关闭/ShutdownHwMonitor 时严禁激活主窗口
                win.WindowState = WindowState.Normal;
                WpfStaHost.Pump();
                win.SetHwMonitorDragUnlock(true);
                WpfStaHost.Pump();
                ActivateOverlayForDrag(overlay, overlayHwnd);
                Assert.True(overlay.IsActive);
            }
            finally
            {
                ForceCloseWindow(win);
            }

            Assert.Equal(3, focusRestoredCount);
        });
    }
}

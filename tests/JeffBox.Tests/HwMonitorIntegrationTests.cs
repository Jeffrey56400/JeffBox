using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;
using Xunit.Abstractions;
using Application = System.Windows.Application;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using RadioButton = System.Windows.Controls.RadioButton;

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

                // Unplugged device preference must remain preserved in settings (not clobbered by fallback)
                Assert.Equal(@"\\.\DISPLAY_UNPLUGGED_99", AppSettings.Current.HwMonitorDevice);

                // WM_DISPLAYCHANGE refreshes monitor list & keeps overlay positioned on primary
                var wndProc = typeof(MainWindow).GetMethod("WndProc", BindingFlags.Instance | BindingFlags.NonPublic)!;
                object[] dispArgs = [IntPtr.Zero, 0x007E, IntPtr.Zero, IntPtr.Zero, false];
                wndProc.Invoke(win, dispArgs);
                WpfStaHost.Pump();

                var screenCombo = Assert.IsType<ComboBox>(win.FindName("SetHwMonitorScreenCombo"));
                Assert.Equal(monitors.Count + 1, screenCombo.Items.Count);
                Assert.True(Native.GetWindowRect(overlayHwnd, out var rectAfterDisp));
                Assert.True(rectAfterDisp.left >= primary.WorkArea.Left && rectAfterDisp.left < primaryRight);
                Assert.True(rectAfterDisp.top >= primary.WorkArea.Top && rectAfterDisp.top < primaryBottom);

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

                // Warm-up sample so native DLLs/PDH/DXGI are initialized
                var warm = svc.SampleNow();
                overlay.UpdateMetrics(warm.CpuUsagePercent, warm.CpuTempCelsius, warm.GpuUsagePercent, warm.GpuTempCelsius, warm.MemoryUsagePercent, warm.VramUsagePercent);
                WpfStaHost.Pump();

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                long memBefore = GC.GetTotalMemory(forceFullCollection: true);
                var proc = Process.GetCurrentProcess();
                var cpuBefore = proc.TotalProcessorTime;
                var sw = Stopwatch.StartNew();

                HardwareSnapshot last = warm;
                const int ticks = 3;
                for (int i = 0; i < ticks; i++)
                {
                    Thread.Sleep(250);
                    last = svc.SampleNow();
                    overlay.UpdateMetrics(last.CpuUsagePercent, last.CpuTempCelsius, last.GpuUsagePercent, last.GpuTempCelsius, last.MemoryUsagePercent, last.VramUsagePercent);
                    WpfStaHost.Pump();
                }

                sw.Stop();
                var cpuDeltaMs = (proc.TotalProcessorTime - cpuBefore).TotalMilliseconds;
                long memAfter = GC.GetTotalMemory(forceFullCollection: false);
                long allocDeltaKb = Math.Max(0, memAfter - memBefore) / 1024;
                double workingSetMb = proc.WorkingSet64 / (1024.0 * 1024.0);

                Assert.NotNull(last.CpuUsagePercent);
                Assert.NotNull(last.MemoryUsagePercent);

                _output.WriteLine(
                    $"[LIVE HOST] CPU={last.CpuUsagePercent}% Temp={last.CpuTempCelsius}°C ({last.CpuTempSource ?? "N/A"}) | " +
                    $"GPU={last.GpuUsagePercent}% Temp={last.GpuTempCelsius}°C ({last.GpuSource ?? "N/A"}, {last.GpuName ?? "N/A"}) | " +
                    $"RAM={last.MemoryUsagePercent}% ({last.MemoryUsedGb}/{last.MemoryTotalGb} GB) | " +
                    $"VRAM={last.VramUsagePercent}% ({last.VramUsedGb}/{last.VramTotalGb} GB)");
                _output.WriteLine(
                    $"[LIVE MONITORS] Count={monitors.Count} | " +
                    string.Join("; ", monitors.Select(m => $"{m.DeviceName}={m.FormatLabel(zh: false)}")));
                _output.WriteLine(
                    $"[LIVE OVERHEAD] {ticks} sample+render ticks over {sw.ElapsedMilliseconds}ms: " +
                    $"CPU time={cpuDeltaMs:F1}ms ({cpuDeltaMs / ticks:F2}ms/tick), managed heap delta={allocDeltaKb} KB, process WorkingSet={workingSetMb:F1} MB");
            }
            finally
            {
                overlay.Close();
                WpfStaHost.Pump();
            }
        });
    }
}

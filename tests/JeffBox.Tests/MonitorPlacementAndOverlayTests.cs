using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;
using Color = System.Windows.Media.Color;

namespace JeffBox.Tests;

public class MonitorPlacementAndOverlayTests
{
    static IReadOnlyList<MonitorDisplayInfo> CreateDualMonitorSetup() => new[]
    {
        new MonitorDisplayInfo(
            DeviceName: @"\\.\DISPLAY1",
            Index: 1,
            IsPrimary: true,
            WorkArea: new PixelRect(0, 0, 1920, 1040),
            Bounds: new PixelRect(0, 0, 1920, 1080),
            DpiX: 120,
            DpiY: 120),
        new MonitorDisplayInfo(
            DeviceName: @"\\.\DISPLAY2",
            Index: 2,
            IsPrimary: false,
            WorkArea: new PixelRect(-2560, 100, 2560, 1400),
            Bounds: new PixelRect(-2560, 100, 2560, 1440),
            DpiX: 144,
            DpiY: 144),
    };

    [Theory]
    [InlineData(HwMonitorAnchor.TopLeft, "top-left")]
    [InlineData(HwMonitorAnchor.TopCenter, "top-center")]
    [InlineData(HwMonitorAnchor.TopRight, "top-right")]
    [InlineData(HwMonitorAnchor.BottomLeft, "bottom-left")]
    [InlineData(HwMonitorAnchor.BottomCenter, "bottom-center")]
    [InlineData(HwMonitorAnchor.BottomRight, "bottom-right")]
    [InlineData(HwMonitorAnchor.Custom, "custom")]
    public void ParseAndFormatAnchor_RoundTripsAllSevenAnchors(HwMonitorAnchor anchor, string wire)
    {
        Assert.Equal(wire, MonitorPlacement.FormatAnchor(anchor));
        Assert.Equal(anchor, MonitorPlacement.ParseAnchor(wire));
        Assert.Equal(anchor, MonitorPlacement.ParseAnchor($"  {wire.ToUpperInvariant()}  "));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("unknown-anchor")]
    public void ParseAnchor_DefaultsToTopRightOnInvalidOrEmpty(string? raw)
    {
        Assert.Equal(HwMonitorAnchor.TopRight, MonitorPlacement.ParseAnchor(raw));
    }

    [Fact]
    public void MonitorDisplayInfo_FormatLabel_FormatsZhAndEnForPrimaryAndSecondary()
    {
        var monitors = CreateDualMonitorSetup();
        Assert.Equal("显示器 1 (主屏 · 1920×1080 · 125%)", monitors[0].FormatLabel(zh: true));
        Assert.Equal("Display 1 (Primary · 1920×1080 · 125%)", monitors[0].FormatLabel(zh: false));
        Assert.Equal("显示器 2 (2560×1440 · 150%)", monitors[1].FormatLabel(zh: true));
        Assert.Equal("Display 2 (2560×1440 · 150%)", monitors[1].FormatLabel(zh: false));
    }

    [Theory]
    [InlineData(HwMonitorAnchor.TopLeft, 16, 20, 16, 20)]
    [InlineData(HwMonitorAnchor.TopCenter, 10, 20, 770, 20)]
    [InlineData(HwMonitorAnchor.TopRight, 16, 20, 1504, 20)]
    [InlineData(HwMonitorAnchor.BottomLeft, 16, 20, 16, 980)]
    [InlineData(HwMonitorAnchor.BottomCenter, -10, 20, 750, 980)]
    [InlineData(HwMonitorAnchor.BottomRight, 16, 20, 1504, 980)]
    [InlineData(HwMonitorAnchor.Custom, 123, 456, 123, 456)]
    public void ComputePlacement_AllSevenAnchors_ProduceExactPhysicalCoordinates(
        HwMonitorAnchor anchor, int offsetX, int offsetY, int expectedX, int expectedY)
    {
        var monitors = CreateDualMonitorSetup();
        // Primary WorkArea: (0, 0, 1920, 1040), window: 400 x 40
        var (x, y, target) = MonitorPlacement.ComputePlacement(
            monitors, @"\\.\DISPLAY1", anchor, offsetX, offsetY, windowWidthPx: 400, windowHeightPx: 40);

        Assert.Equal(@"\\.\DISPLAY1", target.DeviceName);
        Assert.Equal(expectedX, x);
        Assert.Equal(expectedY, y);
    }

    [Fact]
    public void ComputePlacement_SelectsSecondaryMonitorCaseInsensitively_WithNegativeWorkArea()
    {
        var monitors = CreateDualMonitorSetup();
        // DISPLAY2 WorkArea: (-2560, 100, 2560, 1400), right=0, bottom=1500
        var (x, y, target) = MonitorPlacement.ComputePlacement(
            monitors,
            @"\\.\display2",
            HwMonitorAnchor.BottomRight,
            offsetX: 24,
            offsetY: 30,
            windowWidthPx: 500,
            windowHeightPx: 50);

        Assert.Equal(@"\\.\DISPLAY2", target.DeviceName);
        Assert.Equal(-2560 + 2560 - 500 - 24, x); // -524
        Assert.Equal(100 + 1400 - 50 - 30, y);    // 1420
    }

    [Fact]
    public void ComputePlacement_DisconnectedOrEmptyDevice_FallsBackToPrimary()
    {
        var secondaryFirst = new[]
        {
            new MonitorDisplayInfo(@"\\.\DISPLAY2", 2, false, new PixelRect(1920, 0, 1920, 1040), new PixelRect(1920, 0, 1920, 1080), 96, 96),
            new MonitorDisplayInfo(@"\\.\DISPLAY1", 1, true, new PixelRect(0, 0, 1920, 1040), new PixelRect(0, 0, 1920, 1080), 96, 96),
        };

        var disconnected = MonitorPlacement.ComputePlacement(
            secondaryFirst, @"\\.\DISPLAY9", HwMonitorAnchor.TopLeft, 16, 16, 300, 40);
        Assert.Equal(@"\\.\DISPLAY1", disconnected.Target.DeviceName);
        Assert.True(disconnected.Target.IsPrimary);
        Assert.Equal(16, disconnected.X);
        Assert.Equal(16, disconnected.Y);

        var empty = MonitorPlacement.ComputePlacement(
            secondaryFirst, "", HwMonitorAnchor.TopRight, 16, 16, 300, 40);
        Assert.Equal(@"\\.\DISPLAY1", empty.Target.DeviceName);
        Assert.Equal(1920 - 300 - 16, empty.X);
    }

    [Fact]
    public void ComputePlacement_ClampsExtremeNegativeAndLargeOffsetsAndSmallScreens()
    {
        var monitors = CreateDualMonitorSetup();

        // Extreme negative offset on TopLeft -> clamped to work.Left, work.Top
        var neg = MonitorPlacement.ComputePlacement(
            monitors, @"\\.\DISPLAY2", HwMonitorAnchor.TopLeft, -99999, -99999, 400, 40);
        Assert.Equal(-2560, neg.X);
        Assert.Equal(100, neg.Y);

        // Extreme positive offset on TopLeft -> clamped to right - w, bottom - h
        var pos = MonitorPlacement.ComputePlacement(
            monitors, @"\\.\DISPLAY2", HwMonitorAnchor.TopLeft, 99999, 99999, 400, 40);
        Assert.Equal(-2560 + 2560 - 400, pos.X);
        Assert.Equal(100 + 1400 - 40, pos.Y);

        // Extreme negative offset on BottomRight (pushes past right/bottom edge) -> clamped inside WorkArea
        var negBr = MonitorPlacement.ComputePlacement(
            monitors, @"\\.\DISPLAY1", HwMonitorAnchor.BottomRight, -5000, -5000, 400, 40);
        Assert.Equal(1920 - 400, negBr.X);
        Assert.Equal(1040 - 40, negBr.Y);

        // Overflow-safe with int.MaxValue / int.MinValue
        var overflow = MonitorPlacement.ComputePlacement(
            monitors, @"\\.\DISPLAY1", HwMonitorAnchor.Custom, int.MaxValue, int.MinValue, 400, 40);
        Assert.Equal(1920 - 400, overflow.X);
        Assert.Equal(0, overflow.Y);

        // Tiny screen smaller than overlay -> clamps cleanly to work.Left, work.Top without throwing
        var tiny = new[]
        {
            new MonitorDisplayInfo(@"\\.\DISPLAY1", 1, true, new PixelRect(10, 20, 200, 30), new PixelRect(10, 20, 200, 30), 96, 96),
        };
        var tinyRes = MonitorPlacement.ComputePlacement(
            tiny, @"\\.\DISPLAY1", HwMonitorAnchor.BottomRight, 16, 16, 450, 120);
        Assert.Equal(10, tinyRes.X);
        Assert.Equal(20, tinyRes.Y);
    }

    [Fact]
    public void EnumerateMonitors_ReturnsAtLeastOneValidMonitorWithPrimaryFirst()
    {
        var monitors = MonitorPlacement.EnumerateMonitors();
        Assert.NotEmpty(monitors);
        Assert.True(monitors[0].IsPrimary);
        Assert.Equal(1, monitors[0].Index);
        Assert.False(string.IsNullOrWhiteSpace(monitors[0].DeviceName));
        Assert.True(monitors[0].WorkArea.Width > 0);
        Assert.True(monitors[0].WorkArea.Height > 0);
        Assert.True(monitors[0].DpiX >= 96);
        Assert.True(monitors[0].DpiY >= 96);
    }

    [Fact]
    public void HardwareMonitorWindow_GhostStyles_Topmost_Layout_Opacity_And_Metrics()
    {
        WpfStaHost.Run(() =>
        {
            var prevTheme = Theme.Current;
            Theme.Apply(Theme.Dark);
            var win = new HardwareMonitorWindow();
            try
            {
                // 1. Core borderless transparent non-activating click-through window properties
                Assert.Equal(WindowStyle.None, win.WindowStyle);
                Assert.True(win.AllowsTransparency);
                Assert.Equal(Brushes.Transparent, win.Background);
                Assert.Equal(ResizeMode.NoResize, win.ResizeMode);
                Assert.True(win.Topmost);
                Assert.False(win.IsHitTestVisible);
                Assert.False(win.Focusable);
                Assert.False(win.ShowInTaskbar);
                Assert.False(win.ShowActivated);
                Assert.Equal(SizeToContent.WidthAndHeight, win.SizeToContent);

                win.ApplyConfig("", HwMonitorAnchor.TopRight, 16, 16, 0.72, verticalLayout: false);
                win.Show();
                WpfStaHost.Pump();

                // 2. Win32 extended style guarantees (click-through, layered, toolwindow, no-activate, topmost)
                var hwnd = new WindowInteropHelper(win).Handle;
                Assert.NotEqual(IntPtr.Zero, hwnd);
                long exStyle = (long)Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE);
                Assert.True((exStyle & Native.WS_EX_TRANSPARENT) != 0, "Missing WS_EX_TRANSPARENT");
                Assert.True((exStyle & Native.WS_EX_LAYERED) != 0, "Missing WS_EX_LAYERED");
                Assert.True((exStyle & Native.WS_EX_TOOLWINDOW) != 0, "Missing WS_EX_TOOLWINDOW");
                Assert.True((exStyle & Native.WS_EX_NOACTIVATE) != 0, "Missing WS_EX_NOACTIVATE");
                Assert.True((exStyle & Native.WS_EX_TOPMOST) != 0, "Missing WS_EX_TOPMOST");

                // 3. WndProc belt-and-suspenders click-through & non-activation handlers
                bool handled = false;
                Assert.Equal(new IntPtr(Native.HTTRANSPARENT), win.ProcessWindowMessage(Native.WM_NCHITTEST, ref handled));
                Assert.True(handled);

                handled = false;
                Assert.Equal(new IntPtr(Native.MA_NOACTIVATE), win.ProcessWindowMessage(Native.WM_MOUSEACTIVATE, ref handled));
                Assert.True(handled);

                handled = false;
                win.ProcessWindowMessage(Native.WM_DPICHANGED, ref handled);
                Assert.False(handled);

                handled = false;
                win.ProcessWindowMessage(Native.WM_DISPLAYCHANGE, ref handled);
                Assert.False(handled);

                // 4. Layout switching (horizontal <-> vertical) without recreating window handle
                var hPanel = (StackPanel)win.FindName("HorizontalPanel");
                var vPanel = (Grid)win.FindName("VerticalPanel");
                Assert.Equal(Visibility.Visible, hPanel.Visibility);
                Assert.Equal(Visibility.Collapsed, vPanel.Visibility);
                Assert.False(win.IsVerticalLayout);

                win.ApplyConfig("", HwMonitorAnchor.BottomRight, 16, 16, 0.72, verticalLayout: true);
                WpfStaHost.Pump();
                Assert.Equal(hwnd, new WindowInteropHelper(win).Handle);
                Assert.Equal(Visibility.Collapsed, hPanel.Visibility);
                Assert.Equal(Visibility.Visible, vPanel.Visibility);
                Assert.True(win.IsVerticalLayout);

                win.ApplyConfig("", HwMonitorAnchor.TopLeft, 16, 16, 0.72, verticalLayout: false);
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Visible, hPanel.Visibility);
                Assert.Equal(Visibility.Collapsed, vPanel.Visibility);

                // 5. Opacity range (0.0 pure transparent floating text vs 0.95 glass pill) + theme adaptation
                var surfaceBorder = (Border)win.FindName("SurfaceBorder");
                var contentHost = (Grid)win.FindName("ContentHost");
                var hCpuUsage = (TextBlock)win.FindName("HValCpuUsage");
                var hCpuTemp = (TextBlock)win.FindName("HValCpuTemp");
                var hGpuUsage = (TextBlock)win.FindName("HValGpuUsage");
                var hGpuTemp = (TextBlock)win.FindName("HValGpuTemp");
                var hRamUsage = (TextBlock)win.FindName("HValRamUsage");
                var hVramUsage = (TextBlock)win.FindName("HValVramUsage");
                var vCpuUsage = (TextBlock)win.FindName("VValCpuUsage");
                var vCpuTemp = (TextBlock)win.FindName("VValCpuTemp");
                var vGpuUsage = (TextBlock)win.FindName("VValGpuUsage");
                var vGpuTemp = (TextBlock)win.FindName("VValGpuTemp");
                var vRamUsage = (TextBlock)win.FindName("VValRamUsage");
                var vVramUsage = (TextBlock)win.FindName("VValVramUsage");

                // Pure transparent (0.0) respects Light vs Dark theme with tight contrasting halo
                Theme.Apply(Theme.Light);
                win.ApplyConfig("", HwMonitorAnchor.TopRight, 16, 16, 0.0, verticalLayout: false);
                win.UpdateMetrics(24.2, 51.8, 18.0, 46.4, 48.1, 31.0);
                WpfStaHost.Pump();

                Assert.Equal(0.0, win.BackgroundOpacity);
                Assert.Equal(0, ((SolidColorBrush)surfaceBorder.Background).Color.A);
                Assert.Null(surfaceBorder.Child); // Card background border is a static sibling behind text
                Assert.Null(surfaceBorder.Effect);
                var lightHalo = Assert.IsType<DropShadowEffect>(contentHost.Effect);
                Assert.Equal(Color.FromRgb(0xFF, 0xFF, 0xFF), lightHalo.Color);
                Assert.Equal(Color.FromRgb(0x11, 0x18, 0x27), ((SolidColorBrush)hCpuUsage.Foreground).Color);

                // Pure transparent (0.0) in Dark theme uses crisp white ink + tight dark shadow
                Theme.Apply(Theme.Dark);
                WpfStaHost.Pump();
                var darkShadow = Assert.IsType<DropShadowEffect>(contentHost.Effect);
                Assert.Equal(Color.FromRgb(0x00, 0x00, 0x00), darkShadow.Color);
                Assert.Equal(Color.FromRgb(0xFF, 0xFF, 0xFF), ((SolidColorBrush)hCpuUsage.Foreground).Color);

                // Switch back to Light for translucent pill verification below
                Theme.Apply(Theme.Light);
                WpfStaHost.Pump();

                // Verify formatted valid values across both horizontal and vertical layouts
                Assert.Equal("24%", hCpuUsage.Text);
                Assert.Equal("52°C", hCpuTemp.Text);
                Assert.Equal("18%", hGpuUsage.Text);
                Assert.Equal("46°C", hGpuTemp.Text);
                Assert.Equal("48%", hRamUsage.Text);
                Assert.Equal("31%", hVramUsage.Text);
                Assert.Equal("24%", vCpuUsage.Text);
                Assert.Equal("52°C", vCpuTemp.Text);
                Assert.Equal("18%", vGpuUsage.Text);
                Assert.Equal("46°C", vGpuTemp.Text);
                Assert.Equal("48%", vRamUsage.Text);
                Assert.Equal("31%", vVramUsage.Text);

                // Frosted pill at max opacity (1.5 clamps to 0.95), respecting Light vs Dark theme
                win.ApplyConfig("", HwMonitorAnchor.TopRight, 16, 16, 1.5, verticalLayout: false);
                WpfStaHost.Pump();
                Assert.Equal(0.95, win.BackgroundOpacity);
                Assert.Equal((byte)Math.Round(0.95 * 255.0), ((SolidColorBrush)surfaceBorder.Background).Color.A);
                Assert.Null(contentHost.Effect);
                Assert.IsType<DropShadowEffect>(surfaceBorder.Effect);
                Assert.Equal(Theme.Color("TextMain", Theme.Light), ((SolidColorBrush)hCpuUsage.Foreground).Color);

                Theme.Apply(Theme.Dark);
                win.RefreshTheme();
                WpfStaHost.Pump();
                Assert.Equal(Theme.Color("TextMain", Theme.Dark), ((SolidColorBrush)hCpuUsage.Foreground).Color);

                // 6. Threshold coloring (normal -> warm amber >= 75% / >= 75°C -> coral red >= 90% / >= 85°C)
                win.UpdateMetrics(40, 60, 78, 76, 92, 100);
                var normalColor = ((SolidColorBrush)hCpuUsage.Foreground).Color;
                var warnUsageColor = ((SolidColorBrush)hGpuUsage.Foreground).Color;
                var warnTempColor = ((SolidColorBrush)hGpuTemp.Foreground).Color;
                var critUsageColor = ((SolidColorBrush)hRamUsage.Foreground).Color;
                Assert.Equal(warnUsageColor, warnTempColor);
                Assert.NotEqual(normalColor, warnUsageColor);
                Assert.NotEqual(warnUsageColor, critUsageColor);

                win.UpdateMetrics(20, 86, null, null, double.NaN, double.PositiveInfinity);
                Assert.Equal(critUsageColor, ((SolidColorBrush)hCpuTemp.Foreground).Color);
                Assert.Equal("20%", hCpuUsage.Text);
                Assert.Equal("86°C", hCpuTemp.Text);
                Assert.Equal("--%", hGpuUsage.Text);
                Assert.Equal("--°C", hGpuTemp.Text);
                Assert.Equal("--%", hRamUsage.Text);
                Assert.Equal("--%", hVramUsage.Text);
                Assert.Equal("--%", vGpuUsage.Text);
                Assert.Equal("--°C", vGpuTemp.Text);

                // 7. Zero visual-tree allocations: same TextBlock references after updates
                Assert.Same(hCpuUsage, win.FindName("HValCpuUsage"));
                Assert.Same(vCpuTemp, win.FindName("VValCpuTemp"));

                // 8. Reposition across anchors & EnsureTopmost stay inside target monitor work area & topmost
                win.ApplyConfig("", HwMonitorAnchor.TopLeft, 16, 16, 0.24, verticalLayout: false);
                WpfStaHost.Pump();
                Assert.IsType<DropShadowEffect>(contentHost.Effect); // < 0.25 stays in high-contrast floating text mode
                Assert.True(Native.GetWindowRect(hwnd, out var tlRect));

                win.ApplyConfig("", HwMonitorAnchor.BottomRight, 16, 16, 0.25, verticalLayout: false);
                WpfStaHost.Pump();
                Assert.Null(contentHost.Effect); // >= 0.25 switches to themed translucent pill mode
                Assert.IsType<DropShadowEffect>(surfaceBorder.Effect);
                Assert.True(Native.GetWindowRect(hwnd, out var brRect));

                var primary = MonitorPlacement.EnumerateMonitors()[0];
                Assert.InRange(tlRect.left, primary.WorkArea.Left, primary.WorkArea.Left + primary.WorkArea.Width);
                Assert.InRange(tlRect.top, primary.WorkArea.Top, primary.WorkArea.Top + primary.WorkArea.Height);
                Assert.InRange(brRect.left, primary.WorkArea.Left, primary.WorkArea.Left + primary.WorkArea.Width);
                Assert.InRange(brRect.top, primary.WorkArea.Top, primary.WorkArea.Top + primary.WorkArea.Height);
                if (primary.WorkArea.Width > (brRect.right - brRect.left) + 64)
                    Assert.True(brRect.left > tlRect.left, $"Expected BottomRight.left ({brRect.left}) > TopLeft.left ({tlRect.left})");
                if (primary.WorkArea.Height > (brRect.bottom - brRect.top) + 64)
                    Assert.True(brRect.top > tlRect.top, $"Expected BottomRight.top ({brRect.top}) > TopLeft.top ({tlRect.top})");

                // 9. Hide -> Show cycle preserves Win32 ghost & topmost extended styles
                win.Hide();
                WpfStaHost.Pump();
                win.Show();
                win.Reposition();
                win.EnsureTopmost();
                WpfStaHost.Pump();
                long exStyleAfterReShow = (long)Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE);
                Assert.True((exStyleAfterReShow & Native.WS_EX_TRANSPARENT) != 0);
                Assert.True((exStyleAfterReShow & Native.WS_EX_LAYERED) != 0);
                Assert.True((exStyleAfterReShow & Native.WS_EX_TOOLWINDOW) != 0);
                Assert.True((exStyleAfterReShow & Native.WS_EX_NOACTIVATE) != 0);
                Assert.True((exStyleAfterReShow & Native.WS_EX_TOPMOST) != 0);
            }
            finally
            {
                Theme.Apply(prevTheme);
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Theory]
    [InlineData(192u, 96u, true)]
    [InlineData(240u, 96u, true)]
    [InlineData(96u, 144u, true)]
    [InlineData(120u, 120u, false)]
    [InlineData(96u, 0u, false)]
    [InlineData(0u, 96u, false)]
    public void HardwareMonitorWindow_ShouldResizeOnMove_DetectsMixedDpiMigration(
        uint currentWindowDpi, uint targetMonitorDpi, bool expectedResize)
    {
        Assert.Equal(expectedResize, HardwareMonitorWindow.ShouldResizeOnMove(currentWindowDpi, targetMonitorDpi));
    }

    [Fact]
    public void HardwareMonitorWindow_SetBackgroundOpacity_UpdatesAppearanceInPlaceWithoutRecreatingHwnd()
    {
        WpfStaHost.Run(() =>
        {
            var prevTheme = Theme.Current;
            Theme.Apply(Theme.Light);
            var win = new HardwareMonitorWindow();
            try
            {
                win.ApplyConfig("", HwMonitorAnchor.TopRight, 16, 16, 0.72, verticalLayout: false);
                win.Show();
                WpfStaHost.Pump();

                var hwnd = new WindowInteropHelper(win).Handle;
                var surfaceBorder = (Border)win.FindName("SurfaceBorder");
                var contentHost = (Grid)win.FindName("ContentHost");

                win.SetBackgroundOpacity(0.0);
                Assert.Equal(hwnd, new WindowInteropHelper(win).Handle);
                Assert.Equal(0.0, win.BackgroundOpacity, precision: 4);
                Assert.Equal(0, ((SolidColorBrush)surfaceBorder.Background).Color.A);
                Assert.Null(surfaceBorder.Effect);
                Assert.IsType<DropShadowEffect>(contentHost.Effect);

                win.SetBackgroundOpacity(0.85);
                Assert.Equal(hwnd, new WindowInteropHelper(win).Handle);
                Assert.Equal(0.85, win.BackgroundOpacity, precision: 4);
                Assert.Equal((byte)Math.Round(0.85 * 255.0), ((SolidColorBrush)surfaceBorder.Background).Color.A);
                Assert.Null(contentHost.Effect);
                Assert.IsType<DropShadowEffect>(surfaceBorder.Effect);
            }
            finally
            {
                Theme.Apply(prevTheme);
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }
}

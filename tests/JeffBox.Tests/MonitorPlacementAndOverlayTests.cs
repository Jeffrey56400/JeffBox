using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using Rectangle = System.Windows.Shapes.Rectangle;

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

    [Fact]
    public void ComputeCustomOffsetFromWindowRect_MultiMonitorMixedDpi_RoundTripsAndSelectsCorrectMonitor()
    {
        var monitors = CreateDualMonitorSetup();

        // 1. Center inside primary monitor (125% DPI)
        var winOnPrimary = new PixelRect(320, 210, 480, 48);
        var (pTarget, pOx, pOy) = MonitorPlacement.ComputeCustomOffsetFromWindowRect(monitors, winOnPrimary);
        Assert.Equal(@"\\.\DISPLAY1", pTarget.DeviceName);
        Assert.Equal(320, pOx);
        Assert.Equal(210, pOy);
        var roundPrimary = MonitorPlacement.ComputePlacement(
            monitors, pTarget.DeviceName, HwMonitorAnchor.Custom, pOx, pOy, winOnPrimary.Width, winOnPrimary.Height);
        Assert.Equal(winOnPrimary.Left, roundPrimary.X);
        Assert.Equal(winOnPrimary.Top, roundPrimary.Y);

        // 2. Center inside secondary negative-coordinate monitor (150% DPI, WorkArea: -2560, 100, 2560, 1400)
        var winOnSecondary = new PixelRect(-2100, 420, 600, 56);
        var (sTarget, sOx, sOy) = MonitorPlacement.ComputeCustomOffsetFromWindowRect(monitors, winOnSecondary);
        Assert.Equal(@"\\.\DISPLAY2", sTarget.DeviceName);
        Assert.Equal(460, sOx); // -2100 - (-2560)
        Assert.Equal(320, sOy); // 420 - 100
        var roundSecondary = MonitorPlacement.ComputePlacement(
            monitors, sTarget.DeviceName, HwMonitorAnchor.Custom, sOx, sOy, winOnSecondary.Width, winOnSecondary.Height);
        Assert.Equal(winOnSecondary.Left, roundSecondary.X);
        Assert.Equal(winOnSecondary.Top, roundSecondary.Y);

        // 3. Center on secondary taskbar (outside WorkArea y=1500..1540, inside Bounds) -> selects DISPLAY2 & clamps Y inside WorkArea
        var onTaskbar = new PixelRect(-1200, 1495, 400, 40);
        var (tbTarget, tbOx, tbOy) = MonitorPlacement.ComputeCustomOffsetFromWindowRect(monitors, onTaskbar);
        Assert.Equal(@"\\.\DISPLAY2", tbTarget.DeviceName);
        Assert.Equal(1360, tbOx);
        Assert.Equal(1400 - 40, tbOy); // clamped inside WorkArea height
    }

    [Fact]
    public void ComputeCustomOffsetFromWindowRect_OutOfBoundsIntersectionNearestAndExtremeClamping()
    {
        var monitors = CreateDualMonitorSetup();

        // 1. Center outside all monitors (0, 1500), overlaps DISPLAY2 by 200x40 and DISPLAY1 by 0 -> picks DISPLAY2 & clamps
        var partialOverlap = new PixelRect(-200, 1480, 400, 40);
        var (ovTarget, ovOx, ovOy) = MonitorPlacement.ComputeCustomOffsetFromWindowRect(monitors, partialOverlap);
        Assert.Equal(@"\\.\DISPLAY2", ovTarget.DeviceName);
        Assert.Equal(2560 - 400, ovOx);
        Assert.Equal(1400 - 40, ovOy);

        // 2. Completely outside to the far left of DISPLAY2 -> picks nearest (DISPLAY2) & clamps to (0, 0)
        var farLeft = new PixelRect(-4500, -300, 400, 40);
        var (flTarget, flOx, flOy) = MonitorPlacement.ComputeCustomOffsetFromWindowRect(monitors, farLeft);
        Assert.Equal(@"\\.\DISPLAY2", flTarget.DeviceName);
        Assert.Equal(0, flOx);
        Assert.Equal(0, flOy);

        // 3. Completely outside to the far right of DISPLAY1 -> picks nearest (DISPLAY1) & clamps to (maxOx, maxOy)
        var farRight = new PixelRect(5000, 3000, 400, 40);
        var (frTarget, frOx, frOy) = MonitorPlacement.ComputeCustomOffsetFromWindowRect(monitors, farRight);
        Assert.Equal(@"\\.\DISPLAY1", frTarget.DeviceName);
        Assert.Equal(1920 - 400, frOx);
        Assert.Equal(1040 - 40, frOy);

        // 4. Ultrawide > 4000px monitor clamps OffsetX to [-4000, 4000]
        var ultrawide = new[]
        {
            new MonitorDisplayInfo(@"\\.\DISPLAY1", 1, true, new PixelRect(0, 0, 5120, 1440), new PixelRect(0, 0, 5120, 1440), 96, 96),
        };
        var (uwTarget, uwOx, uwOy) = MonitorPlacement.ComputeCustomOffsetFromWindowRect(ultrawide, new PixelRect(4600, 100, 400, 40));
        Assert.Equal(@"\\.\DISPLAY1", uwTarget.DeviceName);
        Assert.Equal(4000, uwOx);
        Assert.Equal(100, uwOy);

        // 5. Tiny monitor smaller than overlay -> clamps cleanly to (0, 0)
        var tiny = new[]
        {
            new MonitorDisplayInfo(@"\\.\DISPLAY1", 1, true, new PixelRect(10, 20, 120, 20), new PixelRect(10, 20, 120, 20), 96, 96),
        };
        var (tinyTarget, tinyOx, tinyOy) = MonitorPlacement.ComputeCustomOffsetFromWindowRect(tiny, new PixelRect(50, 50, 400, 80));
        Assert.Equal(@"\\.\DISPLAY1", tinyTarget.DeviceName);
        Assert.Equal(0, tinyOx);
        Assert.Equal(0, tinyOy);

        // 6. Empty monitor list -> safe fallback without throwing
        var (emptyTarget, emptyOx, emptyOy) = MonitorPlacement.ComputeCustomOffsetFromWindowRect(Array.Empty<MonitorDisplayInfo>(), new PixelRect(100, 100, 300, 40));
        Assert.Equal(string.Empty, emptyTarget.DeviceName);
        Assert.Equal(0, emptyOx);
        Assert.Equal(0, emptyOy);
    }

    [Theory]
    [InlineData(null, "--")]
    [InlineData(double.NaN, "--")]
    [InlineData(double.PositiveInfinity, "--")]
    [InlineData(double.NegativeInfinity, "--")]
    [InlineData(-42.0, "0B")]
    [InlineData(0.0, "0B")]
    [InlineData(1.0, "1B")]
    [InlineData(512.0, "512B")]
    [InlineData(1023.4, "1023B")]
    [InlineData(1023.6, "1K")]
    [InlineData(1024.0, "1K")]
    [InlineData(1536.0, "1.5K")]
    [InlineData(9.9 * 1024.0, "9.9K")]
    [InlineData(10.0 * 1024.0, "10K")]
    [InlineData(850.0 * 1024.0, "850K")]
    [InlineData(1023.6 * 1024.0, "1.0M")]
    [InlineData(1024.0 * 1024.0, "1.0M")]
    [InlineData(12.4 * 1024.0 * 1024.0, "12.4M")]
    [InlineData(1023.96 * 1024.0 * 1024.0, "1.00G")]
    [InlineData(1024.0 * 1024.0 * 1024.0, "1.00G")]
    [InlineData(1.25 * 1024.0 * 1024.0 * 1024.0, "1.25G")]
    public void FormatNetSpeed_FormatsNullZeroBytesKbMbGbAndRoundingBoundaries(double? bytesPerSec, string expected)
    {
        Assert.Equal(expected, HardwareMonitorWindow.FormatNetSpeed(bytesPerSec));
    }

    [Fact]
    public void ComputeVisibleMetricLayout_All64Subsets_NeverProduceLeadingTrailingOrDoubleDividers()
    {
        for (int mask = 0; mask < 64; mask++)
        {
            bool cpu = (mask & 1) != 0;
            bool gpu = (mask & 2) != 0;
            bool ram = (mask & 4) != 0;
            bool vram = (mask & 8) != 0;
            bool net = (mask & 16) != 0;
            bool disk = (mask & 32) != 0;

            var (groups, dividers) = HardwareMonitorWindow.ComputeVisibleMetricLayout(cpu, gpu, ram, vram, net, disk);
            Assert.Equal(6, groups.Length);
            Assert.Equal(5, dividers.Length);

            if (mask == 0)
            {
                // All-false guard forces CPU visible with zero dividers
                Assert.True(groups[0]);
                Assert.All(groups.Skip(1), g => Assert.False(g));
                Assert.All(dividers, d => Assert.False(d));
                continue;
            }

            // Build visible token sequence ("G" for group, "|" for divider)
            var tokens = new List<char>(11);
            for (int i = 0; i < 6; i++)
            {
                if (groups[i]) tokens.Add('G');
                if (i < 5 && dividers[i]) tokens.Add('|');
            }

            Assert.NotEmpty(tokens);
            Assert.Equal('G', tokens[0]);  // Never a leading separator
            Assert.Equal('G', tokens[^1]); // Never a trailing separator
            for (int i = 1; i < tokens.Count; i++)
            {
                // Strictly alternating G | G | G (never double | | and never adjacent G G without |)
                Assert.NotEqual(tokens[i - 1], tokens[i]);
            }

            int visibleGroups = groups.Count(g => g);
            int visibleDividers = dividers.Count(d => d);
            Assert.Equal(visibleGroups - 1, visibleDividers);
        }
    }

    [Fact]
    public void HardwareMonitorWindow_SmartSeparators_NetAndDiskMetrics_AndThresholds()
    {
        WpfStaHost.Run(() =>
        {
            var prevTheme = Theme.Current;
            Theme.Apply(Theme.Dark);
            var win = new HardwareMonitorWindow();
            try
            {
                win.ApplyConfig("", HwMonitorAnchor.TopRight, 16, 16, 0.72, verticalLayout: false);
                win.Show();
                WpfStaHost.Pump();

                var hwnd = new WindowInteropHelper(win).Handle;
                var hGroups = new[]
                {
                    (FrameworkElement)win.FindName("HGroupCpu"),
                    (FrameworkElement)win.FindName("HGroupGpu"),
                    (FrameworkElement)win.FindName("HGroupRam"),
                    (FrameworkElement)win.FindName("HGroupVram"),
                    (FrameworkElement)win.FindName("HGroupNet"),
                    (FrameworkElement)win.FindName("HGroupDisk"),
                };
                var hDivs = new[]
                {
                    (Border)win.FindName("HDiv1"),
                    (Border)win.FindName("HDiv2"),
                    (Border)win.FindName("HDiv3"),
                    (Border)win.FindName("HDiv4"),
                    (Border)win.FindName("HDiv5"),
                };

                // 1. All 6 visible -> all 5 dividers visible
                Assert.All(hGroups, g => Assert.Equal(Visibility.Visible, g.Visibility));
                Assert.All(hDivs, d => Assert.Equal(Visibility.Visible, d.Visibility));

                // 2. Only CPU + Disk -> only HDiv1 visible
                win.SetVisibleMetrics(true, false, false, false, false, true);
                WpfStaHost.Pump();
                Assert.Equal(hwnd, new WindowInteropHelper(win).Handle);
                Assert.Equal(Visibility.Visible, hGroups[0].Visibility);
                Assert.Equal(Visibility.Collapsed, hGroups[1].Visibility);
                Assert.Equal(Visibility.Collapsed, hGroups[2].Visibility);
                Assert.Equal(Visibility.Collapsed, hGroups[3].Visibility);
                Assert.Equal(Visibility.Collapsed, hGroups[4].Visibility);
                Assert.Equal(Visibility.Visible, hGroups[5].Visibility);
                Assert.Equal(Visibility.Visible, hDivs[0].Visibility);
                Assert.Equal(Visibility.Collapsed, hDivs[1].Visibility);
                Assert.Equal(Visibility.Collapsed, hDivs[2].Visibility);
                Assert.Equal(Visibility.Collapsed, hDivs[3].Visibility);
                Assert.Equal(Visibility.Collapsed, hDivs[4].Visibility);

                // 3. Only NET -> 0 dividers
                win.SetVisibleMetrics(false, false, false, false, true, false);
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Visible, hGroups[4].Visibility);
                Assert.All(hDivs, d => Assert.Equal(Visibility.Collapsed, d.Visibility));

                // 4. Only GPU + VRAM -> only HDiv2 visible
                win.SetVisibleMetrics(false, true, false, true, false, false);
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Collapsed, hDivs[0].Visibility);
                Assert.Equal(Visibility.Visible, hDivs[1].Visibility);
                Assert.Equal(Visibility.Collapsed, hDivs[2].Visibility);
                Assert.Equal(Visibility.Collapsed, hDivs[3].Visibility);
                Assert.Equal(Visibility.Collapsed, hDivs[4].Visibility);

                // 5. All-false guard -> forces CPU visible, 0 dividers
                win.SetVisibleMetrics(false, false, false, false, false, false);
                WpfStaHost.Pump();
                Assert.True(win.ShowCpu);
                Assert.Equal(Visibility.Visible, hGroups[0].Visibility);
                Assert.All(hGroups.Skip(1), g => Assert.Equal(Visibility.Collapsed, g.Visibility));
                Assert.All(hDivs, d => Assert.Equal(Visibility.Collapsed, d.Visibility));

                // 6. Vertical mode with only RAM + Disk collapses 3rd column MinWidth & clears bottom margin on last visible row
                win.ApplyConfig("", HwMonitorAnchor.TopRight, 16, 16, 0.72, verticalLayout: true,
                    fontSize: 12.0, showCpu: false, showGpu: false, showRam: true, showVram: false, showNet: false, showDisk: true);
                WpfStaHost.Pump();
                var vColSecondary = (ColumnDefinition)win.FindName("VColSecondary");
                Assert.Equal(0.0, vColSecondary.MinWidth);
                var vLblRam = (TextBlock)win.FindName("VLblRam");
                var vLblDisk = (TextBlock)win.FindName("VLblDisk");
                Assert.True(vLblRam.Margin.Bottom > 0);
                Assert.Equal(0.0, vLblDisk.Margin.Bottom);

                // 7. Net & Disk values + Disk threshold coloring (warn >= 80%, crit >= 95%, null -> --%)
                win.SetVisibleMetrics(true, true, true, true, true, true);
                var hNetDown = (TextBlock)win.FindName("HValNetDown");
                var hNetUp = (TextBlock)win.FindName("HValNetUp");
                var hDisk = (TextBlock)win.FindName("HValDiskUsage");
                var vNetDown = (TextBlock)win.FindName("VValNetDown");
                var vNetUp = (TextBlock)win.FindName("VValNetUp");
                var vDisk = (TextBlock)win.FindName("VValDiskUsage");

                win.UpdateMetrics(10, 40, 20, 45, 30, 25,
                    netDownBytesPerSec: 12.4 * 1024 * 1024,
                    netUpBytesPerSec: 850 * 1024,
                    diskUsage: 12.0);
                Assert.Equal("↓12.4M", hNetDown.Text);
                Assert.Equal("↑850K", hNetUp.Text);
                Assert.Equal("12%", hDisk.Text);
                Assert.Equal("↓12.4M", vNetDown.Text);
                Assert.Equal("↑850K", vNetUp.Text);
                Assert.Equal("12%", vDisk.Text);

                var diskNormalColor = ((SolidColorBrush)hDisk.Foreground).Color;

                // 79% is still normal for Disk (unlike CPU/RAM which warn at 75%)
                win.UpdateMetrics(10, 40, 20, 45, 30, 25, 0, 0, diskUsage: 79.0);
                Assert.Equal("↓0B", hNetDown.Text);
                Assert.Equal("↑0B", hNetUp.Text);
                Assert.Equal("79%", hDisk.Text);
                Assert.Equal(diskNormalColor, ((SolidColorBrush)hDisk.Foreground).Color);

                // 80% triggers Disk warn color
                win.UpdateMetrics(10, 40, 20, 45, 30, 25, null, null, diskUsage: 80.0);
                var diskWarnColor = ((SolidColorBrush)hDisk.Foreground).Color;
                Assert.NotEqual(diskNormalColor, diskWarnColor);
                Assert.Equal("↓--", hNetDown.Text);
                Assert.Equal("↑--", hNetUp.Text);

                // 95% triggers Disk crit color
                win.UpdateMetrics(10, 40, 20, 45, 30, 25, null, null, diskUsage: 95.0);
                var diskCritColor = ((SolidColorBrush)hDisk.Foreground).Color;
                Assert.NotEqual(diskWarnColor, diskCritColor);

                // null Disk -> "--%" with muted brush
                win.UpdateMetrics(10, 40, 20, 45, 30, 25, null, null, diskUsage: null);
                Assert.Equal("--%", hDisk.Text);
                Assert.Equal("--%", vDisk.Text);
                Assert.Same(hNetDown, win.FindName("HValNetDown"));
                Assert.Same(vDisk, win.FindName("VValDiskUsage"));
            }
            finally
            {
                Theme.Apply(prevTheme);
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public void HardwareMonitorWindow_SetFontSize_ScalesTypographyProportionallyWithoutClipping()
    {
        WpfStaHost.Run(() =>
        {
            var win = new HardwareMonitorWindow();
            try
            {
                win.ApplyConfig("", HwMonitorAnchor.TopRight, 16, 16, 0.72, verticalLayout: false, fontSize: 12.0);
                win.UpdateMetrics(100, 100, 100, 100, 100, 100, 999.9 * 1024 * 1024, 999.9 * 1024 * 1024, 100);
                win.Show();
                WpfStaHost.Pump();

                var hwnd = new WindowInteropHelper(win).Handle;
                var surfaceBorder = (Border)win.FindName("SurfaceBorder");
                var contentBorder = (Border)win.FindName("ContentBorder");
                var dragGuide = (Rectangle)win.FindName("DragGuideBorder");
                var hLblCpu = (TextBlock)win.FindName("HLblCpu");
                var hValCpu = (TextBlock)win.FindName("HValCpuUsage");
                var hValNetDown = (TextBlock)win.FindName("HValNetDown");
                var vLblCpu = (TextBlock)win.FindName("VLblCpu");
                var vValCpu = (TextBlock)win.FindName("VValCpuUsage");

                // Measure at 9pt
                win.SetFontSize(9.0);
                WpfStaHost.Pump();
                Assert.Equal(hwnd, new WindowInteropHelper(win).Handle);
                Assert.Equal(9.0, win.MetricFontSize);
                Assert.Equal(9.0, hValCpu.FontSize);
                Assert.Equal(8.5, hLblCpu.FontSize);
                Assert.Equal(9.0, vValCpu.FontSize);
                Assert.Equal(8.5, vLblCpu.FontSize);
                double w9 = win.ActualWidth;
                double h9 = win.ActualHeight;
                double minWNet9 = hValNetDown.MinWidth;

                // Measure at 12pt
                win.SetFontSize(12.0);
                WpfStaHost.Pump();
                Assert.Equal(12.0, win.MetricFontSize);
                Assert.Equal(12.0, hValCpu.FontSize);
                Assert.Equal(10.5, hLblCpu.FontSize);
                double w12 = win.ActualWidth;
                double h12 = win.ActualHeight;
                double minWNet12 = hValNetDown.MinWidth;

                // Measure at 20pt
                win.SetFontSize(20.0);
                WpfStaHost.Pump();
                Assert.Equal(20.0, win.MetricFontSize);
                Assert.Equal(20.0, hValCpu.FontSize);
                Assert.Equal(18.5, hLblCpu.FontSize);
                double w20 = win.ActualWidth;
                double h20 = win.ActualHeight;
                double minWNet20 = hValNetDown.MinWidth;

                Assert.True(w9 < w12 && w12 < w20, $"Expected monotonic width growth: {w9} < {w12} < {w20}");
                Assert.True(h9 < h12 && h12 < h20, $"Expected monotonic height growth: {h9} < {h12} < {h20}");
                Assert.True(minWNet9 < minWNet12 && minWNet12 < minWNet20);
                Assert.True(hValNetDown.ActualWidth >= hValNetDown.DesiredSize.Width - 0.5, "NetDown clipped at 20pt");
                Assert.True(hValCpu.ActualWidth >= hValCpu.DesiredSize.Width - 0.5, "CpuUsage clipped at 20pt");

                // Shadow margin=10 always preserved at all font sizes & SurfaceBorder uses BitmapCache for 1Hz perf
                Assert.Equal(new Thickness(10), surfaceBorder.Margin);
                Assert.Equal(new Thickness(10), contentBorder.Margin);
                Assert.Equal(new Thickness(10), dragGuide.Margin);
                Assert.IsType<BitmapCache>(surfaceBorder.CacheMode);

                // Measure at max 22pt (and verify over-max 30pt clamps to 22pt + placement stays clamped inside monitor WorkArea)
                // Note: on 1024px virtual displays, 6-metric 20pt/22pt horizontal bar hits SM_CXMAXTRACK (1044px),
                // so verify height + MinWidth monotonic growth AND right-edge clamping with a narrower subset as well as vertical 22pt.
                win.SetFontSize(30.0);
                WpfStaHost.Pump();
                Assert.Equal(22.0, win.MetricFontSize);
                Assert.Equal(22.0, hValCpu.FontSize);
                Assert.Equal(20.5, hLblCpu.FontSize);
                Assert.True(hValNetDown.MinWidth > minWNet20, $"Expected 22pt Net MinWidth ({hValNetDown.MinWidth}) > 20pt ({minWNet20})");
                Assert.True(win.ActualHeight > h20, $"Expected 22pt height ({win.ActualHeight}) > 20pt height ({h20})");
                Assert.True(hValNetDown.ActualWidth >= hValNetDown.DesiredSize.Width - 0.5, "NetDown clipped at 22pt");
                Assert.True(hValCpu.ActualWidth >= hValCpu.DesiredSize.Width - 0.5, "CpuUsage clipped at 22pt");

                var liveMonitors = MonitorPlacement.EnumerateMonitors();
                var primaryMon = MonitorPlacement.SelectTarget(liveMonitors, "");
                int workRight = primaryMon.WorkArea.Left + primaryMon.WorkArea.Width;
                int workBottom = primaryMon.WorkArea.Top + primaryMon.WorkArea.Height;

                // TopRight with 3 metrics at 22pt fits inside even a 1024px display and must clamp cleanly against WorkArea right/top edges
                win.SetVisibleMetrics(true, true, true, false, false, false);
                WpfStaHost.Pump();
                Assert.True(Native.GetWindowRect(hwnd, out var rect22H));
                Assert.True(rect22H.left >= primaryMon.WorkArea.Left, $"22pt horizontal left {rect22H.left} < WorkArea.Left {primaryMon.WorkArea.Left}");
                Assert.True(rect22H.top >= primaryMon.WorkArea.Top, $"22pt horizontal top {rect22H.top} < WorkArea.Top {primaryMon.WorkArea.Top}");
                Assert.True(rect22H.right <= workRight + 2, $"22pt horizontal right {rect22H.right} overflows WorkArea.Right {workRight}");

                // Vertical layout all 6 metrics at 9pt vs 22pt grows cleanly without clipping and stays within WorkArea bottom
                win.ApplyConfig("", HwMonitorAnchor.BottomRight, 16, 16, 0.72, verticalLayout: true, fontSize: 9.0);
                WpfStaHost.Pump();
                double vh9 = win.ActualHeight;
                win.SetFontSize(22.0);
                WpfStaHost.Pump();
                double vh22 = win.ActualHeight;
                Assert.True(vh22 > vh9, $"Expected vertical height growth: {vh22} > {vh9}");
                Assert.True(vValCpu.ActualWidth >= vValCpu.DesiredSize.Width - 0.5, "Vertical CpuUsage clipped at 22pt");
                Assert.True(Native.GetWindowRect(hwnd, out var rect22V));
                Assert.True(rect22V.left >= primaryMon.WorkArea.Left);
                Assert.True(rect22V.top >= primaryMon.WorkArea.Top);
                Assert.True(rect22V.right <= workRight + 2, $"22pt vertical right {rect22V.right} overflows WorkArea.Right {workRight}");
                Assert.True(rect22V.bottom <= workBottom + 2, $"22pt vertical bottom {rect22V.bottom} overflows WorkArea.Bottom {workBottom}");

                // Out-of-range font sizes clamp cleanly to [9, 22], NaN/0 default to 12
                Assert.Equal(9.0, HardwareMonitorWindow.NormalizeFontSize(4.0));
                Assert.Equal(22.0, HardwareMonitorWindow.NormalizeFontSize(40.0));
                Assert.Equal(12.0, HardwareMonitorWindow.NormalizeFontSize(double.NaN));
                Assert.Equal(12.0, HardwareMonitorWindow.NormalizeFontSize(0.0));
            }
            finally
            {
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public void HardwareMonitorWindow_SetDragUnlockMode_TogglesWin32ClickThroughVisualGuideCommitAndExit()
    {
        WpfStaHost.Run(() =>
        {
            var prevTheme = Theme.Current;
            Theme.Apply(Theme.Dark);
            var win = new HardwareMonitorWindow();
            try
            {
                // Start at 0% pure-transparent opacity to verify temporary grab backdrop & exact restore
                win.ApplyConfig("", HwMonitorAnchor.TopRight, 16, 16, 0.0, verticalLayout: false);
                win.Show();
                WpfStaHost.Pump();

                var hwnd = new WindowInteropHelper(win).Handle;
                Assert.NotEqual(IntPtr.Zero, hwnd);
                var surfaceBorder = (Border)win.FindName("SurfaceBorder");
                var contentHost = (Grid)win.FindName("ContentHost");
                var dragGuide = (Rectangle)win.FindName("DragGuideBorder");

                // 1. Initially locked: click-through enabled, pure transparent halo active
                Assert.False(win.IsDragUnlocked);
                Assert.False(win.IsHitTestVisible);
                Assert.Equal(Visibility.Collapsed, dragGuide.Visibility);
                Assert.Equal(0, ((SolidColorBrush)surfaceBorder.Background).Color.A);
                Assert.IsType<DropShadowEffect>(contentHost.Effect);

                // 2. Unlock drag mode
                win.SetDragUnlockMode(true);
                WpfStaHost.Pump();

                Assert.True(win.IsDragUnlocked);
                Assert.True(win.IsHitTestVisible);
                Assert.True(win.Focusable);
                Assert.Equal(Cursors.SizeAll, win.Cursor);
                Assert.Equal(Visibility.Visible, dragGuide.Visibility);
                Assert.Equal(0.0, win.BackgroundOpacity); // Configured opacity preserved
                Assert.Equal((byte)Math.Round(0.58 * 255.0), ((SolidColorBrush)surfaceBorder.Background).Color.A);

                long unlockedEx = (long)Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE);
                Assert.True((unlockedEx & Native.WS_EX_TRANSPARENT) == 0, "WS_EX_TRANSPARENT must be cleared while unlocked");
                Assert.True((unlockedEx & Native.WS_EX_NOACTIVATE) == 0, "WS_EX_NOACTIVATE must be cleared while unlocked");
                Assert.True((unlockedEx & Native.WS_EX_LAYERED) != 0);
                Assert.True((unlockedEx & Native.WS_EX_TOOLWINDOW) != 0);
                Assert.True((unlockedEx & Native.WS_EX_TOPMOST) != 0);

                bool handled = false;
                var hitRes = win.ProcessWindowMessage(Native.WM_NCHITTEST, ref handled);
                Assert.False(handled);
                Assert.NotEqual(new IntPtr(Native.HTTRANSPARENT), hitRes);

                handled = false;
                var actRes = win.ProcessWindowMessage(Native.WM_MOUSEACTIVATE, ref handled);
                Assert.False(handled);
                Assert.NotEqual(new IntPtr(Native.MA_NOACTIVATE), actRes);

                // EnsureTopmost & UpdateMetrics while unlocked MUST preserve unlocked state (never silently re-add WS_EX_TRANSPARENT)
                win.EnsureTopmost();
                win.UpdateMetrics(45, 55, 30, 50, 60, 40, 1024, 2048, 15);
                WpfStaHost.Pump();
                long exAfterTicks = (long)Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE);
                Assert.True((exAfterTicks & Native.WS_EX_TRANSPARENT) == 0, "EnsureTopmost/UpdateMetrics must not re-add WS_EX_TRANSPARENT while unlocked");
                Assert.True((exAfterTicks & Native.WS_EX_TOPMOST) != 0);

                // CommitDraggedWindowRect updates internal state & fires DragPositionCommitted
                string? committedDev = null;
                int committedX = -1, committedY = -1;
                win.DragPositionCommitted += (dev, ox, oy) =>
                {
                    committedDev = dev;
                    committedX = ox;
                    committedY = oy;
                };
                var fakeMonitors = CreateDualMonitorSetup();
                win.CommitDraggedWindowRect(new PixelRect(-2200, 350, 480, 48), fakeMonitors);
                Assert.Equal(@"\\.\DISPLAY2", committedDev);
                Assert.Equal(360, committedX);
                Assert.Equal(250, committedY);
                Assert.Equal(@"\\.\DISPLAY2", win.MonitorDevice);
                Assert.Equal(HwMonitorAnchor.Custom, win.Anchor);
                Assert.Equal(360, win.OffsetX);
                Assert.Equal(250, win.OffsetY);

                // Esc key, Right-click & Double-click (ClickCount >= 2) while unlocked raise DragUnlockExitRequested
                int exitRequestedCount = 0;
                win.DragUnlockExitRequested += () => exitRequestedCount++;
                var src = PresentationSource.FromVisual(win)!;
                win.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, Key.Escape)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent,
                });
                Assert.Equal(1, exitRequestedCount);

                win.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                {
                    RoutedEvent = UIElement.MouseRightButtonUpEvent,
                });
                Assert.Equal(2, exitRequestedCount);

                var clickCountSetter = typeof(MouseButtonEventArgs)
                    .GetProperty("ClickCount", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                    .GetSetMethod(nonPublic: true)!;
                var dblClickArgs = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonDownEvent,
                };
                clickCountSetter.Invoke(dblClickArgs, [2]);
                win.RaiseEvent(dblClickArgs);
                Assert.Equal(3, exitRequestedCount);

                // Theme.Changed while 0% unlocked updates grab backdrop to new theme & stays unlocked
                var horizPanel = (StackPanel)win.FindName("HorizontalPanel");
                var vertPanel = (Grid)win.FindName("VerticalPanel");
                var contentBorder = (Border)win.FindName("ContentBorder");

                Theme.Apply(Theme.Light);
                WpfStaHost.Pump();
                var lightCard = Theme.Color("Card");
                var unlockedLightBg = ((SolidColorBrush)surfaceBorder.Background).Color;
                Assert.Equal((byte)Math.Round(0.58 * 255.0), unlockedLightBg.A);
                Assert.Equal(lightCard.R, unlockedLightBg.R);
                Assert.Equal(lightCard.G, unlockedLightBg.G);
                Assert.Equal(lightCard.B, unlockedLightBg.B);
                Assert.Equal(Visibility.Visible, dragGuide.Visibility);
                Assert.Null(contentHost.Effect);

                // 3. Re-lock drag mode: click-through & exact 0% transparent 3-pass Light floating halo restored 100%
                win.SetDragUnlockMode(false);
                WpfStaHost.Pump();

                Assert.False(win.IsDragUnlocked);
                Assert.False(win.IsHitTestVisible);
                Assert.False(win.Focusable);
                Assert.Equal(Cursors.Arrow, win.Cursor);
                Assert.Equal(Visibility.Collapsed, dragGuide.Visibility);
                Assert.Equal(0, ((SolidColorBrush)surfaceBorder.Background).Color.A);
                Assert.Null(surfaceBorder.Effect);
                Assert.Equal(Color.FromRgb(255, 255, 255), Assert.IsType<DropShadowEffect>(horizPanel.Effect).Color);
                Assert.Equal(Color.FromRgb(255, 255, 255), Assert.IsType<DropShadowEffect>(vertPanel.Effect).Color);
                Assert.Equal(Color.FromRgb(255, 255, 255), Assert.IsType<DropShadowEffect>(contentHost.Effect).Color);
                Assert.Equal(Color.FromRgb(255, 255, 255), Assert.IsType<DropShadowEffect>(contentBorder.Effect).Color);

                // Unlock -> switch back to Dark -> re-lock restores 3-pass Dark floating halo
                win.SetDragUnlockMode(true);
                Theme.Apply(Theme.Dark);
                win.SetDragUnlockMode(false);
                WpfStaHost.Pump();
                Assert.Equal(0, ((SolidColorBrush)surfaceBorder.Background).Color.A);
                Assert.Equal(Color.FromRgb(0, 0, 0), Assert.IsType<DropShadowEffect>(contentHost.Effect).Color);

                long relockedEx = (long)Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE);
                Assert.True((relockedEx & Native.WS_EX_TRANSPARENT) != 0, "WS_EX_TRANSPARENT must be restored on lock");
                Assert.True((relockedEx & Native.WS_EX_LAYERED) != 0);
                Assert.True((relockedEx & Native.WS_EX_TOOLWINDOW) != 0);
                Assert.True((relockedEx & Native.WS_EX_NOACTIVATE) != 0, "WS_EX_NOACTIVATE must be restored on lock");
                Assert.True((relockedEx & Native.WS_EX_TOPMOST) != 0, "WS_EX_TOPMOST must be restored on lock");

                handled = false;
                Assert.Equal(new IntPtr(Native.HTTRANSPARENT), win.ProcessWindowMessage(Native.WM_NCHITTEST, ref handled));
                Assert.True(handled);

                handled = false;
                Assert.Equal(new IntPtr(Native.MA_NOACTIVATE), win.ProcessWindowMessage(Native.WM_MOUSEACTIVATE, ref handled));
                Assert.True(handled);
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

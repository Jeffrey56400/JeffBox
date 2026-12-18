using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using TodoApp.Services;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Size = System.Windows.Size;

namespace TodoApp.Views;

/// <summary>
/// 独立无边框、透明、鼠标穿透、全局置顶、多屏混合 DPI 自适应的硬件监控悬浮窗。
/// 不抢焦点、不在任务栏或 Alt+Tab 出现，所有指标原地刷新零视觉树分配。
/// </summary>
public partial class HardwareMonitorWindow : Window
{
    const double DefaultBackgroundOpacity = 0.72;
    const double FloatingContrastOpacityThreshold = 0.25;
    const double UsageWarnThreshold = 75.0;
    const double UsageCritThreshold = 90.0;
    const double TempWarnThreshold = 75.0;
    const double TempCritThreshold = 85.0;
    const long RequiredGhostExStyle =
        Native.WS_EX_TRANSPARENT
        | Native.WS_EX_LAYERED
        | Native.WS_EX_TOOLWINDOW
        | Native.WS_EX_NOACTIVATE;

    static readonly string[] CachedPercentStrings = BuildRangeStrings(0, 100, "%");
    static readonly string[] CachedTempStrings = BuildRangeStrings(0, 125, "°C");

    static readonly DropShadowEffect FloatingDarkOutlinePass1 = CreateFrozenShadow(
        Color.FromRgb(0, 0, 0), blurRadius: 2.0, shadowDepth: 0, direction: 0, opacity: 1.0);
    static readonly DropShadowEffect FloatingDarkOutlinePass2 = CreateFrozenShadow(
        Color.FromRgb(0, 0, 0), blurRadius: 2.0, shadowDepth: 0, direction: 0, opacity: 1.0);
    static readonly DropShadowEffect FloatingDarkOutlinePass3 = CreateFrozenShadow(
        Color.FromRgb(0, 0, 0), blurRadius: 2.2, shadowDepth: 0, direction: 0, opacity: 1.0);
    static readonly DropShadowEffect FloatingLightOutlinePass1 = CreateFrozenShadow(
        Color.FromRgb(255, 255, 255), blurRadius: 2.0, shadowDepth: 0, direction: 0, opacity: 1.0);
    static readonly DropShadowEffect FloatingLightOutlinePass2 = CreateFrozenShadow(
        Color.FromRgb(255, 255, 255), blurRadius: 2.0, shadowDepth: 0, direction: 0, opacity: 1.0);
    static readonly DropShadowEffect FloatingLightOutlinePass3 = CreateFrozenShadow(
        Color.FromRgb(255, 255, 255), blurRadius: 2.2, shadowDepth: 0, direction: 0, opacity: 1.0);

    static readonly Thickness HorizontalPadding = new(12, 6, 12, 6);
    static readonly Thickness VerticalPadding = new(12, 9, 12, 9);
    static readonly CornerRadius HorizontalRadius = new(10);
    static readonly CornerRadius VerticalRadius = new(11);

    IntPtr _hwnd;
    HwndSource? _hwndSource;
    bool _isClosed;
    bool _repositionScheduled;

    string _monitorDevice = string.Empty;
    HwMonitorAnchor _anchor = HwMonitorAnchor.TopRight;
    int _offsetX = 16;
    int _offsetY = 16;
    double _backgroundOpacity = DefaultBackgroundOpacity;
    bool _verticalLayout;

    // 最近一次指标缓存：用于切换主题/透明度时立刻重算阈值前景色，无需外部重推
    double? _cpuUsage;
    double? _cpuTemp;
    double? _gpuUsage;
    double? _gpuTemp;
    double? _ramUsage;
    double? _vramUsage;

    // 当前主题/透明度下的冻结画刷（仅在 ApplyThemeAndOpacity 时更新，指标刷新零分配）
    Brush _labelBrush = FreezeBrush(Color.FromRgb(0xA6, 0xAD, 0xBF));
    Brush _normalBrush = FreezeBrush(Color.FromRgb(0xEE, 0xF0, 0xF6));
    Brush _mutedBrush = FreezeBrush(Color.FromRgb(0x95, 0x9C, 0xB0));
    Brush _warnBrush = FreezeBrush(Color.FromRgb(0xFB, 0xBF, 0x24));
    Brush _critBrush = FreezeBrush(Color.FromRgb(0xFF, 0x75, 0x79));
    Brush _dividerBrush = FreezeBrush(Color.FromArgb(0x90, 0x38, 0x3E, 0x4E));

    public string MonitorDevice => _monitorDevice;
    public HwMonitorAnchor Anchor => _anchor;
    public int OffsetX => _offsetX;
    public int OffsetY => _offsetY;
    public double BackgroundOpacity => _backgroundOpacity;
    public bool IsVerticalLayout => _verticalLayout;

    public HardwareMonitorWindow()
    {
        InitializeComponent();

        Theme.Changed += OnThemeChanged;
        Loaded += (_, _) => ApplyPlacement();
        SizeChanged += (_, _) =>
        {
            if (!_isClosed && _hwnd != IntPtr.Zero && IsVisible)
                ApplyPlacement();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!_isClosed && IsVisible && _hwnd != IntPtr.Zero)
            {
                ApplyGhostExtendedStyles();
                EnsureTopmost();
                ScheduleReposition();
            }
        };

        ApplyLayoutVisuals();
        ApplyThemeAndOpacity();
    }

    /// <summary>
    /// 应用显示器目标、停靠锚点、偏移、背景透明度与布局方向，立即生效且不重建窗口。
    /// </summary>
    public void ApplyConfig(
        string? monitorDevice,
        HwMonitorAnchor anchor,
        int offsetX,
        int offsetY,
        double opacity,
        bool verticalLayout)
    {
        if (_isClosed) return;
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
                _ = Dispatcher.BeginInvoke(() => ApplyConfig(monitorDevice, anchor, offsetX, offsetY, opacity, verticalLayout));
            return;
        }

        bool layoutChanged = _verticalLayout != verticalLayout;
        _monitorDevice = monitorDevice?.Trim() ?? string.Empty;
        _anchor = anchor;
        _offsetX = offsetX;
        _offsetY = offsetY;
        _backgroundOpacity = double.IsFinite(opacity)
            ? Math.Clamp(opacity, 0.0, 0.95)
            : DefaultBackgroundOpacity;
        _verticalLayout = verticalLayout;

        if (layoutChanged)
            ApplyLayoutVisuals();

        ApplyThemeAndOpacity();

        if (_hwnd != IntPtr.Zero)
        {
            if (layoutChanged && IsVisible)
                UpdateLayout();
            ApplyPlacement();
        }
    }

    /// <summary>
    /// 仅更新背景透明度并重刷外观，不重枚举显示器或重新定位窗口（供透明度滑块拖动时无卡顿实时预览）。
    /// </summary>
    public void SetBackgroundOpacity(double opacity)
    {
        if (_isClosed) return;
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
                _ = Dispatcher.BeginInvoke(() => SetBackgroundOpacity(opacity));
            return;
        }

        double clamped = double.IsFinite(opacity)
            ? Math.Clamp(opacity, 0.0, 0.95)
            : DefaultBackgroundOpacity;
        if (Math.Abs(_backgroundOpacity - clamped) < 0.0001)
            return;
        _backgroundOpacity = clamped;
        ApplyThemeAndOpacity();
    }

    /// <summary>
    /// 原地更新 6 项硬件指标（零视觉树分配、稳态零字符串分配）。
    /// </summary>
    public void UpdateMetrics(
        double? cpuUsage,
        double? cpuTemp,
        double? gpuUsage,
        double? gpuTemp,
        double? ramUsage,
        double? vramUsage)
    {
        if (_isClosed) return;
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
                _ = Dispatcher.BeginInvoke(() => UpdateMetrics(cpuUsage, cpuTemp, gpuUsage, gpuTemp, ramUsage, vramUsage));
            return;
        }

        _cpuUsage = cpuUsage;
        _cpuTemp = cpuTemp;
        _gpuUsage = gpuUsage;
        _gpuTemp = gpuTemp;
        _ramUsage = ramUsage;
        _vramUsage = vramUsage;

        ApplyMetricValuesToControls();
        CheckGhostAndTopmostLightly();
    }

    /// <summary>
    /// 按当前应用主题与透明度刷新背景、边框、文字阴影与指标阈值配色。
    /// </summary>
    public void RefreshTheme()
    {
        if (_isClosed) return;
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
                _ = Dispatcher.BeginInvoke(RefreshTheme);
            return;
        }

        ApplyThemeAndOpacity();
    }

    /// <summary>
    /// 按目标显示器与锚点重新计算物理像素位置并定位。
    /// </summary>
    public void Reposition()
    {
        if (_isClosed) return;
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
                _ = Dispatcher.BeginInvoke(Reposition);
            return;
        }

        ApplyPlacement();
    }

    /// <summary>
    /// 确保窗口保持 HWND_TOPMOST 置顶且绝不抢占前台焦点。
    /// </summary>
    public void EnsureTopmost()
    {
        if (_isClosed) return;
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
                _ = Dispatcher.BeginInvoke(EnsureTopmost);
            return;
        }

        if (!Topmost)
            Topmost = true;

        if (_hwnd != IntPtr.Zero)
        {
            Native.SetWindowPos(
                _hwnd,
                Native.HWND_TOPMOST,
                0,
                0,
                0,
                0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        if (_hwnd == IntPtr.Zero) return;

        ApplyGhostExtendedStyles();

        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        EnsureTopmost();
        ApplyPlacement();
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        Theme.Changed -= OnThemeChanged;
        if (_hwndSource != null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }
        _hwnd = IntPtr.Zero;
        base.OnClosed(e);
    }

    void OnThemeChanged(string mode)
    {
        if (_isClosed) return;
        if (Dispatcher.CheckAccess())
            ApplyThemeAndOpacity();
        else if (!Dispatcher.HasShutdownStarted)
            _ = Dispatcher.BeginInvoke(ApplyThemeAndOpacity);
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        ProcessWindowMessage(msg, ref handled);

    internal IntPtr ProcessWindowMessage(int msg, ref bool handled)
    {
        if (msg == Native.WM_NCHITTEST)
        {
            handled = true;
            return new IntPtr(Native.HTTRANSPARENT);
        }
        if (msg == Native.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(Native.MA_NOACTIVATE);
        }
        if (msg == Native.WM_DISPLAYCHANGE || msg == Native.WM_DPICHANGED)
        {
            // 保留 handled = false 让 WPF 完成自身 DPI 缩放，再异步重定位夹紧至目标工作区
            ScheduleReposition();
            return IntPtr.Zero;
        }
        return IntPtr.Zero;
    }

    void ApplyGhostExtendedStyles()
    {
        if (_hwnd == IntPtr.Zero) return;
        long exStyle = (long)Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE);
        long desired = exStyle | RequiredGhostExStyle;
        if (desired != exStyle)
        {
            Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (nint)desired);
            Native.SetWindowPos(
                _hwnd,
                IntPtr.Zero,
                0,
                0,
                0,
                0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER | Native.SWP_FRAMECHANGED);
        }
    }

    void CheckGhostAndTopmostLightly()
    {
        if (_hwnd == IntPtr.Zero || !IsVisible) return;
        long exStyle = (long)Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE);
        if ((exStyle & RequiredGhostExStyle) != RequiredGhostExStyle)
        {
            Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (nint)(exStyle | RequiredGhostExStyle));
            Native.SetWindowPos(
                _hwnd,
                IntPtr.Zero,
                0,
                0,
                0,
                0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER | Native.SWP_FRAMECHANGED);
        }

        if ((exStyle & Native.WS_EX_TOPMOST) == 0)
            EnsureTopmost();
    }

    void ScheduleReposition()
    {
        if (_isClosed || _repositionScheduled || Dispatcher.HasShutdownStarted) return;
        _repositionScheduled = true;
        _ = Dispatcher.BeginInvoke(() =>
        {
            _repositionScheduled = false;
            if (!_isClosed)
                ApplyPlacement();
        }, DispatcherPriority.Loaded);
    }

    internal static bool ShouldResizeOnMove(uint currentWindowDpi, uint targetMonitorDpi)
    {
        uint cur = currentWindowDpi > 0 ? currentWindowDpi : 96u;
        uint tgt = targetMonitorDpi > 0 ? targetMonitorDpi : 96u;
        return cur != tgt;
    }

    void ApplyPlacement()
    {
        if (_isClosed || _hwnd == IntPtr.Zero) return;

        var monitors = MonitorPlacement.EnumerateMonitors();
        if (monitors.Count == 0) return;

        var target = MonitorPlacement.SelectTarget(monitors, _monitorDevice);
        var (wPx, hPx) = ComputeTargetPixelSize(target);
        var (px, py, _) = MonitorPlacement.ComputePlacement(
            monitors,
            _monitorDevice,
            _anchor,
            _offsetX,
            _offsetY,
            wPx,
            hPx);

        uint currentDpi = Native.GetDpiForWindowSafe(_hwnd);
        bool dpiChanged = ShouldResizeOnMove(currentDpi, target.DpiX);

        if (!dpiChanged && Native.GetWindowRect(_hwnd, out var cur) && cur.left == px && cur.top == py)
        {
            CheckGhostAndTopmostLightly();
            return;
        }

        if (dpiChanged)
        {
            // 跨不同 DPI 屏迁移时去掉 SWP_NOSIZE 并直接传入目标物理宽高，
            // 避免高 DPI 大尺寸窗口跨屏骑线导致 WM_DPICHANGED 永不触发；随后异步复校精确位置。
            Native.SetWindowPos(
                _hwnd,
                Native.HWND_TOPMOST,
                px,
                py,
                wPx,
                hPx,
                Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
            ScheduleReposition();
        }
        else
        {
            Native.SetWindowPos(
                _hwnd,
                Native.HWND_TOPMOST,
                px,
                py,
                0,
                0,
                Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
        }
    }

    (int WidthPx, int HeightPx) ComputeTargetPixelSize(MonitorDisplayInfo target)
    {
        double targetScaleX = (target.DpiX > 0 ? target.DpiX : 96u) / 96.0;
        double targetScaleY = (target.DpiY > 0 ? target.DpiY : 96u) / 96.0;

        double logicalW = ActualWidth;
        double logicalH = ActualHeight;

        if (logicalW <= 0 || logicalH <= 0)
        {
            RootGrid.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (RootGrid.DesiredSize.Width > 0 && RootGrid.DesiredSize.Height > 0)
            {
                logicalW = RootGrid.DesiredSize.Width;
                logicalH = RootGrid.DesiredSize.Height;
            }
            else if (_hwnd != IntPtr.Zero && Native.GetWindowRect(_hwnd, out var wr))
            {
                double srcScale = Native.GetDpiForWindowSafe(_hwnd) / 96.0;
                logicalW = Math.Max(0, wr.right - wr.left) / srcScale;
                logicalH = Math.Max(0, wr.bottom - wr.top) / srcScale;
            }
        }

        int wPx = Math.Max(1, (int)Math.Round(logicalW * targetScaleX));
        int hPx = Math.Max(1, (int)Math.Round(logicalH * targetScaleY));
        return (wPx, hPx);
    }

    void ApplyLayoutVisuals()
    {
        HorizontalPanel.Visibility = _verticalLayout ? Visibility.Collapsed : Visibility.Visible;
        VerticalPanel.Visibility = _verticalLayout ? Visibility.Visible : Visibility.Collapsed;
        ContentBorder.Padding = _verticalLayout ? VerticalPadding : HorizontalPadding;
        SurfaceBorder.CornerRadius = _verticalLayout ? VerticalRadius : HorizontalRadius;
    }

    void ApplyThemeAndOpacity()
    {
        bool dark = Theme.IsDark;
        bool floatingContrast = _backgroundOpacity < FloatingContrastOpacityThreshold;

        var surfaceBase = Theme.Color("Card");
        byte bgAlpha = (byte)Math.Round(_backgroundOpacity * 255.0);
        SurfaceBorder.Background = FreezeBrush(Color.FromArgb(bgAlpha, surfaceBase.R, surfaceBase.G, surfaceBase.B));

        var lineBase = Theme.Color("Line");
        byte borderAlpha = floatingContrast
            ? (byte)Math.Round(_backgroundOpacity * 110.0)
            : (byte)Math.Round(_backgroundOpacity * (dark ? 215.0 : 230.0));
        SurfaceBorder.BorderBrush = FreezeBrush(Color.FromArgb(borderAlpha, lineBase.R, lineBase.G, lineBase.B));

        if (floatingContrast)
        {
            // 纯透明/低透明度浮字模式：跟随浅/深色主题并渲染 1px 全向实心轮廓描边 + 柔化外缘，
            // 在同色背景上隐形无痕，在反色（纯白/纯黑）背景上提供清晰锐利的广播级字幕轮廓。
            SurfaceBorder.Effect = null;
            if (dark)
            {
                HorizontalPanel.Effect = FloatingDarkOutlinePass1;
                VerticalPanel.Effect = FloatingDarkOutlinePass1;
                ContentHost.Effect = FloatingDarkOutlinePass2;
                ContentBorder.Effect = FloatingDarkOutlinePass3;
                _labelBrush = FreezeBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
                _normalBrush = FreezeBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
                _mutedBrush = FreezeBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));
                _warnBrush = FreezeBrush(Color.FromRgb(0xFF, 0xD1, 0x66));
                _critBrush = FreezeBrush(Color.FromRgb(0xFF, 0x6B, 0x72));
                _dividerBrush = FreezeBrush(Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF));
            }
            else
            {
                HorizontalPanel.Effect = FloatingLightOutlinePass1;
                VerticalPanel.Effect = FloatingLightOutlinePass1;
                ContentHost.Effect = FloatingLightOutlinePass2;
                ContentBorder.Effect = FloatingLightOutlinePass3;
                _labelBrush = FreezeBrush(Color.FromRgb(0x37, 0x41, 0x51));
                _normalBrush = FreezeBrush(Color.FromRgb(0x11, 0x18, 0x27));
                _mutedBrush = FreezeBrush(Color.FromRgb(0x4B, 0x55, 0x63));
                _warnBrush = FreezeBrush(Color.FromRgb(0xB4, 0x53, 0x09));
                _critBrush = FreezeBrush(Color.FromRgb(0xDC, 0x26, 0x26));
                _dividerBrush = FreezeBrush(Color.FromArgb(0xC0, 0x11, 0x18, 0x27));
            }
        }
        else
        {
            // 半透明玻璃胶囊模式：完整跟随应用浅/深色主题；阴影仅挂在静态背景 Border 上，指标刷新零模糊重算
            HorizontalPanel.Effect = null;
            VerticalPanel.Effect = null;
            ContentHost.Effect = null;
            ContentBorder.Effect = null;
            var shadowColor = Theme.Color("ShadowColor");
            SurfaceBorder.Effect = CreateFrozenShadow(
                shadowColor,
                blurRadius: 7,
                shadowDepth: 2,
                direction: 270,
                opacity: (dark ? 0.36 : 0.16) * _backgroundOpacity);

            _labelBrush = FreezeBrush(Theme.Color("TextSub"));
            _normalBrush = FreezeBrush(Theme.Color("TextMain"));
            _mutedBrush = FreezeBrush(Theme.Color("TextFaint"));
            _warnBrush = dark
                ? FreezeBrush(Color.FromRgb(0xFB, 0xBF, 0x24))
                : FreezeBrush(Color.FromRgb(0xB4, 0x53, 0x09));
            _critBrush = FreezeBrush(Theme.Color("Danger"));
            _dividerBrush = FreezeBrush(Color.FromArgb(dark ? (byte)0xB0 : (byte)0xC0, lineBase.R, lineBase.G, lineBase.B));
        }

        HLblCpu.Foreground = _labelBrush;
        HLblGpu.Foreground = _labelBrush;
        HLblRam.Foreground = _labelBrush;
        HLblVram.Foreground = _labelBrush;
        VLblCpu.Foreground = _labelBrush;
        VLblGpu.Foreground = _labelBrush;
        VLblRam.Foreground = _labelBrush;
        VLblVram.Foreground = _labelBrush;

        HDiv1.Background = _dividerBrush;
        HDiv2.Background = _dividerBrush;
        HDiv3.Background = _dividerBrush;

        ApplyMetricValuesToControls();
    }

    void ApplyMetricValuesToControls()
    {
        ApplyUsagePair(HValCpuUsage, VValCpuUsage, _cpuUsage);
        ApplyTempPair(HValCpuTemp, VValCpuTemp, _cpuTemp);
        ApplyUsagePair(HValGpuUsage, VValGpuUsage, _gpuUsage);
        ApplyTempPair(HValGpuTemp, VValGpuTemp, _gpuTemp);
        ApplyUsagePair(HValRamUsage, VValRamUsage, _ramUsage);
        ApplyUsagePair(HValVramUsage, VValVramUsage, _vramUsage);
    }

    void ApplyUsagePair(TextBlock hTb, TextBlock vTb, double? value)
    {
        string text;
        Brush brush;
        if (!value.HasValue || !double.IsFinite(value.Value))
        {
            text = "--%";
            brush = _mutedBrush;
        }
        else
        {
            double raw = value.Value;
            int pct = Math.Clamp((int)Math.Round(raw), 0, 100);
            text = CachedPercentStrings[pct];
            brush = raw >= UsageCritThreshold
                ? _critBrush
                : raw >= UsageWarnThreshold
                    ? _warnBrush
                    : _normalBrush;
        }

        SetTextAndBrushInPlace(hTb, text, brush);
        SetTextAndBrushInPlace(vTb, text, brush);
    }

    void ApplyTempPair(TextBlock hTb, TextBlock vTb, double? value)
    {
        string text;
        Brush brush;
        if (!value.HasValue || !double.IsFinite(value.Value))
        {
            text = "--°C";
            brush = _mutedBrush;
        }
        else
        {
            double raw = value.Value;
            int temp = Math.Clamp((int)Math.Round(raw), -99, 999);
            text = temp >= 0 && temp < CachedTempStrings.Length
                ? CachedTempStrings[temp]
                : $"{temp}°C";
            brush = raw >= TempCritThreshold
                ? _critBrush
                : raw >= TempWarnThreshold
                    ? _warnBrush
                    : _normalBrush;
        }

        SetTextAndBrushInPlace(hTb, text, brush);
        SetTextAndBrushInPlace(vTb, text, brush);
    }

    static void SetTextAndBrushInPlace(TextBlock tb, string text, Brush brush)
    {
        if (!string.Equals(tb.Text, text, StringComparison.Ordinal))
            tb.Text = text;
        if (!ReferenceEquals(tb.Foreground, brush))
            tb.Foreground = brush;
    }

    static SolidColorBrush FreezeBrush(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    static DropShadowEffect CreateFrozenShadow(Color color, double blurRadius, double shadowDepth, double direction, double opacity)
    {
        var fx = new DropShadowEffect
        {
            Color = color,
            BlurRadius = blurRadius,
            ShadowDepth = shadowDepth,
            Direction = direction,
            Opacity = opacity,
        };
        fx.Freeze();
        return fx;
    }

    static string[] BuildRangeStrings(int min, int max, string suffix)
    {
        var arr = new string[max - min + 1];
        for (int i = 0; i < arr.Length; i++)
            arr[i] = $"{min + i}{suffix}";
        return arr;
    }
}

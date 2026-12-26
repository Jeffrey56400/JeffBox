using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using TodoApp.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Size = System.Windows.Size;

namespace TodoApp.Views;

/// <summary>
/// 独立无边框、透明、鼠标穿透、全局置顶、多屏混合 DPI 自适应的硬件监控悬浮窗。
/// 不抢焦点、不在任务栏或 Alt+Tab 出现，所有指标原地刷新零视觉树分配；
/// 支持网速/磁盘显示、字体缩放、自定义显示项智能分隔线，以及临时解锁鼠标拖动定位。
/// </summary>
public partial class HardwareMonitorWindow : Window
{
    const double DefaultBackgroundOpacity = 0.72;
    const double FloatingContrastOpacityThreshold = 0.25;
    const double DragUnlockMinBackdropOpacity = 0.30;
    const double DragUnlockGrabBackdropOpacity = 0.58;

    const double DefaultMetricFontSize = 12.0;
    const double MinMetricFontSize = 9.0;
    const double MaxMetricFontSize = 22.0;

    const double UsageWarnThreshold = 75.0;
    const double UsageCritThreshold = 90.0;
    const double DiskWarnThreshold = 80.0;
    const double DiskCritThreshold = 95.0;
    const double TempWarnThreshold = 75.0;
    const double TempCritThreshold = 85.0;

    const long RequiredGhostExStyle =
        Native.WS_EX_TRANSPARENT
        | Native.WS_EX_LAYERED
        | Native.WS_EX_TOOLWINDOW
        | Native.WS_EX_NOACTIVATE;

    const long DragUnlockClearExStyle =
        Native.WS_EX_TRANSPARENT
        | Native.WS_EX_NOACTIVATE;

    const long DragUnlockKeepExStyle =
        Native.WS_EX_LAYERED
        | Native.WS_EX_TOOLWINDOW;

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

    IntPtr _hwnd;
    HwndSource? _hwndSource;
    bool _isClosed;
    bool _repositionScheduled;
    bool _repositionNeedsReEnumerate;
    bool _suppressSizeReposition;
    bool _isDragging;
    IReadOnlyList<MonitorDisplayInfo>? _cachedMonitors;

    string _monitorDevice = string.Empty;
    HwMonitorAnchor _anchor = HwMonitorAnchor.TopRight;
    int _offsetX = 16;
    int _offsetY = 16;
    double _backgroundOpacity = DefaultBackgroundOpacity;
    bool _verticalLayout;
    double _fontSize = DefaultMetricFontSize;
    bool _showCpu = true;
    bool _showGpu = true;
    bool _showRam = true;
    bool _showVram = true;
    bool _showNet = true;
    bool _showDisk = true;
    bool _dragUnlocked;

    // 最近一次指标缓存：用于切换主题/透明度时立刻重算阈值前景色，无需外部重推
    double? _cpuUsage;
    double? _cpuTemp;
    double? _gpuUsage;
    double? _gpuTemp;
    double? _ramUsage;
    double? _vramUsage;
    double? _netDownBytesPerSec;
    double? _netUpBytesPerSec;
    double? _diskUsage;
    bool _diskSpace;

    string? _lastNetDownSpeed;
    string _lastNetDownDisplay = "↓--";
    string? _lastNetUpSpeed;
    string _lastNetUpDisplay = "↑--";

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
    public double MetricFontSize => _fontSize;
    public bool ShowCpu => _showCpu;
    public bool ShowGpu => _showGpu;
    public bool ShowRam => _showRam;
    public bool ShowVram => _showVram;
    public bool ShowNet => _showNet;
    public bool ShowDisk => _showDisk;
    public bool IsDragUnlocked => _dragUnlocked;
    internal IntPtr WindowHandle => _hwnd;

    /// <summary>拖动松手后提交的新定位：(monitorDeviceName, customOffsetX, customOffsetY)。</summary>
    public event Action<string, int, int>? DragPositionCommitted;

    /// <summary>处于解锁拖动状态时，用户按 Esc、双击或右键请求退出解锁模式。</summary>
    public event Action? DragUnlockExitRequested;

    public HardwareMonitorWindow()
    {
        InitializeComponent();

        Theme.Changed += OnThemeChanged;
        Loaded += (_, _) => ApplyPlacement(reEnumerateMonitors: true);
        SizeChanged += (_, _) =>
        {
            if (!_isClosed && !_suppressSizeReposition && !_isDragging && _hwnd != IntPtr.Zero && IsVisible)
                ApplyPlacement(reEnumerateMonitors: false);
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!_isClosed && IsVisible && _hwnd != IntPtr.Zero)
            {
                ApplyExtendedStylesForCurrentMode();
                EnsureTopmost();
                ScheduleReposition(reEnumerateMonitors: true);
            }
        };

        MouseLeftButtonDown += OnOverlayMouseLeftButtonDown;
        MouseRightButtonUp += OnOverlayMouseRightButtonUp;
        PreviewKeyDown += OnOverlayPreviewKeyDown;

        ApplyLayoutVisuals();
        ApplyTypographyAndLayoutSpacing();
        ApplyMetricVisibility();
        ApplyThemeAndOpacity();
    }

    internal static double NormalizeFontSize(double fontSize) =>
        double.IsFinite(fontSize) && fontSize > 0
            ? Math.Clamp(fontSize, MinMetricFontSize, MaxMetricFontSize)
            : DefaultMetricFontSize;

    /// <summary>
    /// 格式化网络字节速率（紧凑、固定文化、边界平滑不出现 1024B/1024K/1024.0M）。
    /// </summary>
    internal static string FormatNetSpeed(double? bytesPerSec)
    {
        if (!bytesPerSec.HasValue || !double.IsFinite(bytesPerSec.Value))
            return "--";

        double bps = Math.Max(0.0, bytesPerSec.Value);
        if (bps < 1024.0)
        {
            int b = (int)Math.Round(bps);
            if (b < 1024)
                return b == 0 ? "0B" : $"{b}B";
        }

        double kb = bps / 1024.0;
        if (kb < 1024.0)
        {
            if (kb < 10.0)
            {
                double rounded1 = Math.Round(kb, 1);
                return rounded1.ToString("0.#", CultureInfo.InvariantCulture) + "K";
            }

            int roundedKb = (int)Math.Round(kb);
            if (roundedKb < 1024)
                return $"{roundedKb}K";
        }

        double mb = bps / (1024.0 * 1024.0);
        if (mb < 1024.0)
        {
            double roundedMb = Math.Round(mb, 1);
            if (roundedMb < 1024.0)
                return roundedMb.ToString("0.0", CultureInfo.InvariantCulture) + "M";
        }

        double gb = bps / (1024.0 * 1024.0 * 1024.0);
        return gb.ToString("0.00", CultureInfo.InvariantCulture) + "G";
    }

    /// <summary>
    /// 计算 6 项指标与 5 条横向分隔线的可见性（全关兜底强制开启 CPU；保证永不出现首尾或连续分隔线）。
    /// </summary>
    internal static (bool[] Groups, bool[] Dividers) ComputeVisibleMetricLayout(
        bool showCpu,
        bool showGpu,
        bool showRam,
        bool showVram,
        bool showNet,
        bool showDisk)
    {
        if (!showCpu && !showGpu && !showRam && !showVram && !showNet && !showDisk)
            showCpu = true;

        bool[] groups = [showCpu, showGpu, showRam, showVram, showNet, showDisk];
        bool[] dividers = new bool[5];
        bool anyLaterVisible = groups[5];
        for (int i = 4; i >= 0; i--)
        {
            dividers[i] = groups[i] && anyLaterVisible;
            if (groups[i])
                anyLaterVisible = true;
        }
        return (groups, dividers);
    }

    /// <summary>
    /// 应用显示器目标、停靠锚点、偏移、背景透明度、布局方向、字号与显示项目，立即生效且不重建窗口。
    /// </summary>
    public void ApplyConfig(
        string? monitorDevice,
        HwMonitorAnchor anchor,
        int offsetX,
        int offsetY,
        double opacity,
        bool verticalLayout,
        double fontSize = 12.0,
        bool showCpu = true,
        bool showGpu = true,
        bool showRam = true,
        bool showVram = true,
        bool showNet = true,
        bool showDisk = true)
    {
        if (_isClosed) return;
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
            {
                _ = Dispatcher.BeginInvoke(() => ApplyConfig(
                    monitorDevice, anchor, offsetX, offsetY, opacity, verticalLayout,
                    fontSize, showCpu, showGpu, showRam, showVram, showNet, showDisk));
            }
            return;
        }

        if (!showCpu && !showGpu && !showRam && !showVram && !showNet && !showDisk)
            showCpu = true;

        double normalizedFontSize = NormalizeFontSize(fontSize);

        bool layoutChanged = _verticalLayout != verticalLayout;
        bool fontChanged = Math.Abs(_fontSize - normalizedFontSize) >= 0.001;
        bool visibilityChanged =
            _showCpu != showCpu
            || _showGpu != showGpu
            || _showRam != showRam
            || _showVram != showVram
            || _showNet != showNet
            || _showDisk != showDisk;

        _monitorDevice = monitorDevice?.Trim() ?? string.Empty;
        _anchor = anchor;
        _offsetX = offsetX;
        _offsetY = offsetY;
        _backgroundOpacity = double.IsFinite(opacity)
            ? Math.Clamp(opacity, 0.0, 0.95)
            : DefaultBackgroundOpacity;
        _verticalLayout = verticalLayout;
        _fontSize = normalizedFontSize;
        _showCpu = showCpu;
        _showGpu = showGpu;
        _showRam = showRam;
        _showVram = showVram;
        _showNet = showNet;
        _showDisk = showDisk;

        if (layoutChanged)
            ApplyLayoutVisuals();
        if (layoutChanged || fontChanged)
            ApplyTypographyAndLayoutSpacing();
        if (visibilityChanged || fontChanged || layoutChanged)
            ApplyMetricVisibility();

        ApplyThemeAndOpacity();

        if (_hwnd != IntPtr.Zero)
        {
            if ((layoutChanged || fontChanged || visibilityChanged) && IsVisible)
                RefreshLayoutAndReposition(reEnumerateMonitors: true);
            else
                ApplyPlacement(reEnumerateMonitors: true);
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
    /// 轻量更新字号（9..22pt），按比例缩放排版与列宽并基于缓存显示器信息重新夹紧定位。
    /// </summary>
    public void SetFontSize(double fontSize)
    {
        if (_isClosed) return;
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
                _ = Dispatcher.BeginInvoke(() => SetFontSize(fontSize));
            return;
        }

        double normalized = NormalizeFontSize(fontSize);
        if (Math.Abs(_fontSize - normalized) < 0.001)
            return;

        _fontSize = normalized;
        ApplyTypographyAndLayoutSpacing();
        ApplyMetricVisibility();
        RefreshLayoutAndReposition(reEnumerateMonitors: false);
    }

    /// <summary>
    /// 轻量更新 6 项指标的显示开关与智能分隔线，不重枚举显示器直接复校定位。
    /// </summary>
    public void SetVisibleMetrics(
        bool showCpu,
        bool showGpu,
        bool showRam,
        bool showVram,
        bool showNet,
        bool showDisk)
    {
        if (_isClosed) return;
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
                _ = Dispatcher.BeginInvoke(() => SetVisibleMetrics(showCpu, showGpu, showRam, showVram, showNet, showDisk));
            return;
        }

        if (!showCpu && !showGpu && !showRam && !showVram && !showNet && !showDisk)
            showCpu = true;

        if (_showCpu == showCpu
            && _showGpu == showGpu
            && _showRam == showRam
            && _showVram == showVram
            && _showNet == showNet
            && _showDisk == showDisk)
        {
            return;
        }

        _showCpu = showCpu;
        _showGpu = showGpu;
        _showRam = showRam;
        _showVram = showVram;
        _showNet = showNet;
        _showDisk = showDisk;

        ApplyMetricVisibility();
        RefreshLayoutAndReposition(reEnumerateMonitors: false);
    }

    /// <summary>
    /// 切换临时解锁拖动定位模式：
    /// 解锁时移除 WS_EX_TRANSPARENT/WS_EX_NOACTIVATE、允许拖拽与 Esc/右键/双击退出，并显示虚线指引与抓手底衬；
    /// 锁定时立即 100% 恢复穿透扩展样式、不可命中状态与原始透明度外观。
    /// </summary>
    public void SetDragUnlockMode(bool unlocked)
    {
        if (_isClosed) return;
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
                _ = Dispatcher.BeginInvoke(() => SetDragUnlockMode(unlocked));
            return;
        }

        _dragUnlocked = unlocked;

        if (!unlocked && IsKeyboardFocusWithin)
            Keyboard.ClearFocus();

        IsHitTestVisible = unlocked;
        Focusable = unlocked;
        RootGrid.IsHitTestVisible = unlocked;
        SurfaceBorder.IsHitTestVisible = unlocked;
        ContentBorder.IsHitTestVisible = unlocked;
        Cursor = unlocked ? Cursors.SizeAll : Cursors.Arrow;
        DragGuideBorder.Visibility = unlocked ? Visibility.Visible : Visibility.Collapsed;

        ApplyThemeAndOpacity();

        if (_hwnd != IntPtr.Zero)
        {
            ApplyExtendedStylesForCurrentMode();
            EnsureTopmost();
        }
    }

    /// <summary>
    /// 原地更新硬件指标（CPU/GPU/RAM/VRAM/NET/DISK，零视觉树分配、稳态零字符串分配）。
    /// </summary>
    public void UpdateMetrics(
        double? cpuUsage,
        double? cpuTemp,
        double? gpuUsage,
        double? gpuTemp,
        double? ramUsage,
        double? vramUsage,
        double? netDownBytesPerSec = null,
        double? netUpBytesPerSec = null,
        double? diskUsage = null, string? diskSource = null)
    {
        if (_isClosed) return;
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
            {
                _ = Dispatcher.BeginInvoke(() => UpdateMetrics(
                    cpuUsage, cpuTemp, gpuUsage, gpuTemp, ramUsage, vramUsage,
                    netDownBytesPerSec, netUpBytesPerSec, diskUsage, diskSource));
            }
            return;
        }

        _cpuUsage = cpuUsage;
        _cpuTemp = cpuTemp;
        _gpuUsage = gpuUsage;
        _gpuTemp = gpuTemp;
        _ramUsage = ramUsage;
        _vramUsage = vramUsage;
        _netDownBytesPerSec = netDownBytesPerSec;
        _netUpBytesPerSec = netUpBytesPerSec;
        _diskUsage = diskUsage;
        var space = diskSource == "DriveSpace";
        if (_diskSpace != space)
        {
            _trends?[5].Clear();
            _diskSpace = space;
            HLblDisk.Text = VLblDisk.Text = space ? "USED" : "DISK";
        }

        ApplyMetricValuesToControls();
        RecordTrends();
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

        ApplyPlacement(reEnumerateMonitors: true);
    }

    /// <summary>
    /// 确保窗口保持 HWND_TOPMOST 置顶且绝不抢占前台焦点；
    /// 锁定状态下同步校验 WS_EX_TRANSPARENT 穿透，解锁拖动状态下保留解锁状态不回写穿透标志。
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
            if (!_dragUnlocked)
                ApplyExtendedStylesForCurrentMode();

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

        ApplyExtendedStylesForCurrentMode();

        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        EnsureTopmost();
        ApplyPlacement(reEnumerateMonitors: true);
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        _dragUnlocked = false;
        _isDragging = false;
        _cachedMonitors = null;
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

    void OnOverlayMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isClosed || !_dragUnlocked) return;

        if (e.ClickCount >= 2)
        {
            e.Handled = true;
            DragUnlockExitRequested?.Invoke();
            return;
        }

        if (_hwnd == IntPtr.Zero) return;
        e.Handled = true;

        bool hadBefore = Native.GetWindowRect(_hwnd, out var beforeRect);
        _isDragging = true;
        try
        {
            DragMove();
        }
        catch
        {
            // 鼠标按键状态瞬变导致 DragMove 抛出 InvalidOperationException 时静默忽略
        }
        finally
        {
            _isDragging = false;
        }

        if (_isClosed || _hwnd == IntPtr.Zero) return;
        if (!_dragUnlocked)
        {
            ApplyPlacement(reEnumerateMonitors: false);
            return;
        }
        if (!IsKeyboardFocusWithin)
            Focus();
        if (!Native.GetWindowRect(_hwnd, out var afterRect)) return;

        // 未产生位移的单击（例如双击退出时的首击）不覆盖原有预设锚点
        if (hadBefore && afterRect.left == beforeRect.left && afterRect.top == beforeRect.top)
            return;

        var rect = new PixelRect(
            afterRect.left,
            afterRect.top,
            Math.Max(0, afterRect.right - afterRect.left),
            Math.Max(0, afterRect.bottom - afterRect.top));
        CommitDraggedWindowRect(rect);
    }

    internal void CommitDraggedWindowRect(PixelRect windowRect, IReadOnlyList<MonitorDisplayInfo>? monitors = null)
    {
        if (_isClosed) return;
        var effectiveMonitors = monitors ?? (_cachedMonitors = MonitorPlacement.EnumerateMonitors());
        if (effectiveMonitors.Count == 0) return;

        var (target, ox, oy) = MonitorPlacement.ComputeCustomOffsetFromWindowRect(effectiveMonitors, windowRect);
        _monitorDevice = target.DeviceName;
        _anchor = HwMonitorAnchor.Custom;
        _offsetX = ox;
        _offsetY = oy;

        if (_hwnd != IntPtr.Zero && monitors == null)
            ApplyPlacement(reEnumerateMonitors: false);

        DragPositionCommitted?.Invoke(target.DeviceName, ox, oy);
    }

    void OnOverlayMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isClosed || !_dragUnlocked) return;
        e.Handled = true;
        DragUnlockExitRequested?.Invoke();
    }

    void OnOverlayPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_isClosed || !_dragUnlocked) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DragUnlockExitRequested?.Invoke();
        }
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        ProcessWindowMessage(msg, ref handled);

    internal IntPtr ProcessWindowMessage(int msg, ref bool handled)
    {
        if (msg == Native.WM_NCHITTEST)
        {
            if (_dragUnlocked)
                return IntPtr.Zero;
            handled = true;
            return new IntPtr(Native.HTTRANSPARENT);
        }
        if (msg == Native.WM_MOUSEACTIVATE)
        {
            if (_dragUnlocked)
                return IntPtr.Zero;
            handled = true;
            return new IntPtr(Native.MA_NOACTIVATE);
        }
        if (msg == Native.WM_DISPLAYCHANGE || msg == Native.WM_DPICHANGED)
        {
            // 拖动跨 DPI 屏过程中不打断 DragMove；松手后统一按目标显示器提交并复校。
            if (!_isDragging)
                ScheduleReposition(reEnumerateMonitors: true);
            return IntPtr.Zero;
        }
        return IntPtr.Zero;
    }

    void ApplyExtendedStylesForCurrentMode()
    {
        if (_hwnd == IntPtr.Zero) return;
        long exStyle = (long)Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE);
        long desired = _dragUnlocked
            ? (exStyle | DragUnlockKeepExStyle) & ~DragUnlockClearExStyle
            : exStyle | RequiredGhostExStyle;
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
        ApplyExtendedStylesForCurrentMode();
        long exStyle = (long)Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE);
        if ((exStyle & Native.WS_EX_TOPMOST) == 0)
            EnsureTopmost();
    }

    void ScheduleReposition(bool reEnumerateMonitors)
    {
        if (_isClosed || Dispatcher.HasShutdownStarted) return;
        if (reEnumerateMonitors)
            _repositionNeedsReEnumerate = true;
        if (_repositionScheduled) return;
        _repositionScheduled = true;
        _ = Dispatcher.BeginInvoke(() =>
        {
            _repositionScheduled = false;
            bool reEnum = _repositionNeedsReEnumerate;
            _repositionNeedsReEnumerate = false;
            if (!_isClosed && !_isDragging)
                ApplyPlacement(reEnum);
        }, DispatcherPriority.Loaded);
    }

    void RefreshLayoutAndReposition(bool reEnumerateMonitors)
    {
        if (_hwnd == IntPtr.Zero) return;
        if (IsVisible)
        {
            _suppressSizeReposition = true;
            try
            {
                UpdateLayout();
            }
            finally
            {
                _suppressSizeReposition = false;
            }
        }
        ApplyPlacement(reEnumerateMonitors);
    }

    internal static bool ShouldResizeOnMove(uint currentWindowDpi, uint targetMonitorDpi)
    {
        uint cur = currentWindowDpi > 0 ? currentWindowDpi : 96u;
        uint tgt = targetMonitorDpi > 0 ? targetMonitorDpi : 96u;
        return cur != tgt;
    }

    void ApplyPlacement(bool reEnumerateMonitors)
    {
        if (_isClosed || _hwnd == IntPtr.Zero || _isDragging) return;

        IReadOnlyList<MonitorDisplayInfo> monitors;
        if (!reEnumerateMonitors && _cachedMonitors is { Count: > 0 })
            monitors = _cachedMonitors;
        else
            monitors = _cachedMonitors = MonitorPlacement.EnumerateMonitors();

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
            ScheduleReposition(reEnumerateMonitors: false);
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
    }

    void ApplyTypographyAndLayoutSpacing()
    {
        double valueSize = _fontSize;
        double labelSize = Math.Max(8.5, valueSize - 1.5);
        double scale = valueSize / DefaultMetricFontSize;

        double hLabelGap = Math.Round(5.0 * scale);
        double hPairGap = Math.Round(5.0 * scale);
        double hNetGap = Math.Round(6.0 * scale);
        double divMarginX = Math.Round(9.0 * scale);
        double divHeight = Math.Round(11.0 * scale);
        double divWidth = scale >= 1.5 ? 1.5 : 1.0;

        double usageMinW = Math.Ceiling(32.0 * scale);
        double tempMinW = Math.Ceiling(38.0 * scale);
        double netMinW = Math.Ceiling(54.0 * scale);

        double padX = Math.Round(12.0 * scale);
        double padY = Math.Round((_verticalLayout ? 9.0 : 6.0) * scale);
        ContentBorder.Padding = new Thickness(padX, padY, padX, padY);

        double radius = Math.Clamp(Math.Round(8.0 * scale), 6.0, 14.0);
        SurfaceBorder.CornerRadius = new CornerRadius(radius);
        DragGuideBorder.RadiusX = radius;
        DragGuideBorder.RadiusY = radius;

        var hLabelMargin = new Thickness(0, 0, hLabelGap, 0);
        var hPairMargin = new Thickness(hPairGap, 0, 0, 0);
        var hNetMargin = new Thickness(hNetGap, 0, 0, 0);
        var divMargin = new Thickness(divMarginX, 0, divMarginX, 0);

        ApplyLabelTypography(HLblCpu, labelSize, hLabelMargin);
        ApplyLabelTypography(HLblGpu, labelSize, hLabelMargin);
        ApplyLabelTypography(HLblRam, labelSize, hLabelMargin);
        ApplyLabelTypography(HLblVram, labelSize, hLabelMargin);
        ApplyLabelTypography(HLblNet, labelSize, hLabelMargin);
        ApplyLabelTypography(HLblDisk, labelSize, hLabelMargin);

        ApplyHorizontalValueTypography(HValCpuUsage, valueSize, usageMinW, default);
        ApplyHorizontalValueTypography(HValCpuTemp, valueSize, tempMinW, hPairMargin);
        ApplyHorizontalValueTypography(HValGpuUsage, valueSize, usageMinW, default);
        ApplyHorizontalValueTypography(HValGpuTemp, valueSize, tempMinW, hPairMargin);
        ApplyHorizontalValueTypography(HValRamUsage, valueSize, usageMinW, default);
        ApplyHorizontalValueTypography(HValVramUsage, valueSize, usageMinW, default);
        ApplyHorizontalValueTypography(HValNetDown, valueSize, netMinW, default);
        ApplyHorizontalValueTypography(HValNetUp, valueSize, netMinW, hNetMargin);
        ApplyHorizontalValueTypography(HValDiskUsage, valueSize, usageMinW, default);

        ApplyDividerGeometry(HDiv1, divWidth, divHeight, divMargin);
        ApplyDividerGeometry(HDiv2, divWidth, divHeight, divMargin);
        ApplyDividerGeometry(HDiv3, divWidth, divHeight, divMargin);
        ApplyDividerGeometry(HDiv4, divWidth, divHeight, divMargin);
        ApplyDividerGeometry(HDiv5, divWidth, divHeight, divMargin);

        VLblCpu.FontSize = labelSize;
        VLblGpu.FontSize = labelSize;
        VLblRam.FontSize = labelSize;
        VLblVram.FontSize = labelSize;
        VLblNet.FontSize = labelSize;
        VLblDisk.FontSize = labelSize;

        VValCpuUsage.FontSize = valueSize;
        VValCpuTemp.FontSize = valueSize;
        VValGpuUsage.FontSize = valueSize;
        VValGpuTemp.FontSize = valueSize;
        VValRamUsage.FontSize = valueSize;
        VValVramUsage.FontSize = valueSize;
        VValNetDown.FontSize = valueSize;
        VValNetDown.MinWidth = netMinW;
        VValNetUp.FontSize = valueSize;
        VValNetUp.MinWidth = netMinW;
        VValDiskUsage.FontSize = valueSize;

        VColLabel.MinWidth = Math.Ceiling(38.0 * scale);
        VColPrimary.MinWidth = Math.Ceiling(38.0 * scale);
    }

    void ApplyMetricVisibility()
    {
        var (groups, dividers) = ComputeVisibleMetricLayout(
            _showCpu, _showGpu, _showRam, _showVram, _showNet, _showDisk);

        // 同步安全兜底结果（全关时强制显示 CPU）
        _showCpu = groups[0];
        _showGpu = groups[1];
        _showRam = groups[2];
        _showVram = groups[3];
        _showNet = groups[4];
        _showDisk = groups[5];

        HGroupCpu.Visibility = groups[0] ? Visibility.Visible : Visibility.Collapsed;
        HGroupGpu.Visibility = groups[1] ? Visibility.Visible : Visibility.Collapsed;
        HGroupRam.Visibility = groups[2] ? Visibility.Visible : Visibility.Collapsed;
        HGroupVram.Visibility = groups[3] ? Visibility.Visible : Visibility.Collapsed;
        HGroupNet.Visibility = groups[4] ? Visibility.Visible : Visibility.Collapsed;
        HGroupDisk.Visibility = groups[5] ? Visibility.Visible : Visibility.Collapsed;
        LayoutTrends(groups);

        HDiv1.Visibility = dividers[0] ? Visibility.Visible : Visibility.Collapsed;
        HDiv2.Visibility = dividers[1] ? Visibility.Visible : Visibility.Collapsed;
        HDiv3.Visibility = dividers[2] ? Visibility.Visible : Visibility.Collapsed;
        HDiv4.Visibility = dividers[3] ? Visibility.Visible : Visibility.Collapsed;
        HDiv5.Visibility = dividers[4] ? Visibility.Visible : Visibility.Collapsed;

        double scale = _fontSize / DefaultMetricFontSize;
        double colGap = Math.Round(6.0 * scale);
        double rowGap = Math.Round(4.0 * scale);

        int lastVisibleRow = 0;
        for (int i = groups.Length - 1; i >= 0; i--)
        {
            if (groups[i])
            {
                lastVisibleRow = i;
                break;
            }
        }

        ApplyVerticalRow(groups[0], isLast: lastVisibleRow == 0, colGap, rowGap, VLblCpu, VValCpuUsage, VValCpuTemp);
        ApplyVerticalRow(groups[1], isLast: lastVisibleRow == 1, colGap, rowGap, VLblGpu, VValGpuUsage, VValGpuTemp);
        ApplyVerticalRow(groups[2], isLast: lastVisibleRow == 2, colGap, rowGap, VLblRam, VValRamUsage, null);
        ApplyVerticalRow(groups[3], isLast: lastVisibleRow == 3, colGap, rowGap, VLblVram, VValVramUsage, null);
        ApplyVerticalRow(groups[4], isLast: lastVisibleRow == 4, colGap, rowGap, VLblNet, VValNetDown, VValNetUp);
        ApplyVerticalRow(groups[5], isLast: lastVisibleRow == 5, colGap, rowGap, VLblDisk, VValDiskUsage, null);

        // 当 CPU/GPU/NET 全部隐藏时折叠第 3 列 MinWidth，避免右侧出现多余留白
        VColSecondary.MinWidth = (groups[0] || groups[1] || groups[4])
            ? Math.Ceiling(44.0 * scale)
            : 0;
    }

    static void ApplyLabelTypography(TextBlock tb, double fontSize, Thickness margin)
    {
        tb.FontSize = fontSize;
        tb.Margin = margin;
    }

    static void ApplyHorizontalValueTypography(TextBlock tb, double fontSize, double minWidth, Thickness margin)
    {
        tb.FontSize = fontSize;
        tb.MinWidth = minWidth;
        tb.Margin = margin;
    }

    static void ApplyDividerGeometry(Border div, double width, double height, Thickness margin)
    {
        div.Width = width;
        div.Height = height;
        div.Margin = margin;
    }

    static void ApplyVerticalRow(
        bool visible,
        bool isLast,
        double colGap,
        double rowGap,
        TextBlock label,
        TextBlock primary,
        TextBlock? secondary)
    {
        var vis = visible ? Visibility.Visible : Visibility.Collapsed;
        double bottom = isLast ? 0 : rowGap;

        label.Visibility = vis;
        label.Margin = new Thickness(0, 0, colGap, bottom);

        primary.Visibility = vis;
        primary.Margin = new Thickness(0, 0, 0, bottom);

        if (secondary != null)
        {
            secondary.Visibility = vis;
            secondary.Margin = new Thickness(colGap, 0, 0, bottom);
        }
    }

    internal void RefreshDecoration() => ApplyThemeAndOpacity();

    void ApplyThemeAndOpacity()
    {
        if (_trends != null) foreach (var chart in _trends) chart.InvalidateVisual();
        bool dark = Theme.IsDark;
        double effectiveOpacity = (_dragUnlocked && _backgroundOpacity < DragUnlockMinBackdropOpacity)
            ? DragUnlockGrabBackdropOpacity
            : _backgroundOpacity;
        bool floatingContrast = effectiveOpacity < FloatingContrastOpacityThreshold;

        var surfaceBase = Theme.Color("Card");
        byte bgAlpha = (byte)Math.Round(effectiveOpacity * 255.0);
        SurfaceBorder.Background = FreezeBrush(Color.FromArgb(bgAlpha, surfaceBase.R, surfaceBase.G, surfaceBase.B));

        var lineBase = Theme.Color("Line");
        if (_dragUnlocked)
        {
            SurfaceBorder.BorderBrush = Brushes.Transparent;
            DragGuideBorder.Stroke = FreezeBrush(Theme.Color("Accent"));
            DragGuideBorder.Visibility = Visibility.Visible;
        }
        else if (floatingContrast)
        {
            byte borderAlpha = (byte)Math.Round(effectiveOpacity * 100.0);
            SurfaceBorder.BorderBrush = borderAlpha == 0
                ? Brushes.Transparent
                : FreezeBrush(Color.FromArgb(borderAlpha, lineBase.R, lineBase.G, lineBase.B));
            DragGuideBorder.Visibility = Visibility.Collapsed;
        }
        else
        {
            // Win11 Fluent 亚克力胶囊顶边高光渐变描边（静态冻结并缓存于 SurfaceBorder.BitmapCache，每帧采样零分配）
            byte topAlpha = (byte)Math.Clamp((int)Math.Round(effectiveOpacity * (dark ? 235.0 : 245.0)), 0, 255);
            byte bottomAlpha = (byte)Math.Clamp((int)Math.Round(effectiveOpacity * (dark ? 185.0 : 220.0)), 0, 255);
            var topRgb = dark ? Color.FromRgb(0x55, 0x5F, 0x78) : Color.FromRgb(0xDC, 0xE1, 0xEE);
            var bottomRgb = dark ? Color.FromRgb(0x2D, 0x33, 0x44) : Color.FromRgb(0xC5, 0xCD, 0xDF);
            var pillStroke = new LinearGradientBrush(
                Color.FromArgb(topAlpha, topRgb.R, topRgb.G, topRgb.B),
                Color.FromArgb(bottomAlpha, bottomRgb.R, bottomRgb.G, bottomRgb.B),
                new System.Windows.Point(0, 0),
                new System.Windows.Point(0, 1));
            pillStroke.Freeze();
            SurfaceBorder.BorderBrush = pillStroke;
            DragGuideBorder.Visibility = Visibility.Collapsed;
        }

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
            SurfaceBorder.Effect = AppSettings.Current.LowPowerMode ? null : CreateFrozenShadow(
                shadowColor,
                blurRadius: 7,
                shadowDepth: 2,
                direction: 270,
                opacity: (dark ? 0.36 : 0.16) * effectiveOpacity);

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
        HLblNet.Foreground = _labelBrush;
        HLblDisk.Foreground = _labelBrush;
        VLblCpu.Foreground = _labelBrush;
        VLblGpu.Foreground = _labelBrush;
        VLblRam.Foreground = _labelBrush;
        VLblVram.Foreground = _labelBrush;
        VLblNet.Foreground = _labelBrush;
        VLblDisk.Foreground = _labelBrush;

        HDiv1.Background = _dividerBrush;
        HDiv2.Background = _dividerBrush;
        HDiv3.Background = _dividerBrush;
        HDiv4.Background = _dividerBrush;
        HDiv5.Background = _dividerBrush;

        ApplyMetricValuesToControls();
    }

    void ApplyMetricValuesToControls()
    {
        ApplyUsagePair(HValCpuUsage, VValCpuUsage, _cpuUsage, UsageWarnThreshold, UsageCritThreshold);
        ApplyTempPair(HValCpuTemp, VValCpuTemp, _cpuTemp);
        ApplyUsagePair(HValGpuUsage, VValGpuUsage, _gpuUsage, UsageWarnThreshold, UsageCritThreshold);
        ApplyTempPair(HValGpuTemp, VValGpuTemp, _gpuTemp);
        ApplyUsagePair(HValRamUsage, VValRamUsage, _ramUsage, UsageWarnThreshold, UsageCritThreshold);
        ApplyUsagePair(HValVramUsage, VValVramUsage, _vramUsage, UsageWarnThreshold, UsageCritThreshold);
        ApplyNetPair(HValNetDown, VValNetDown, _netDownBytesPerSec, "↓", "↓--", "↓0B", ref _lastNetDownSpeed, ref _lastNetDownDisplay);
        ApplyNetPair(HValNetUp, VValNetUp, _netUpBytesPerSec, "↑", "↑--", "↑0B", ref _lastNetUpSpeed, ref _lastNetUpDisplay);
        ApplyUsagePair(HValDiskUsage, VValDiskUsage, _diskUsage,
            _diskSpace ? 90 : DiskWarnThreshold, _diskSpace ? 97 : DiskCritThreshold);
    }

    void ApplyUsagePair(TextBlock hTb, TextBlock vTb, double? value, double warnThreshold, double critThreshold)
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
            brush = raw >= critThreshold
                ? _critBrush
                : raw >= warnThreshold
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

    void ApplyNetPair(
        TextBlock hTb,
        TextBlock vTb,
        double? value,
        string arrowPrefix,
        string nullDisplay,
        string zeroDisplay,
        ref string? lastRawSpeed,
        ref string lastDisplay)
    {
        string text;
        Brush brush;
        if (!value.HasValue || !double.IsFinite(value.Value))
        {
            text = nullDisplay;
            brush = _mutedBrush;
            lastRawSpeed = null;
            lastDisplay = nullDisplay;
        }
        else
        {
            brush = _normalBrush;
            double bps = Math.Max(0.0, value.Value);
            if (bps < 0.5)
            {
                text = zeroDisplay;
                lastRawSpeed = "0B";
                lastDisplay = zeroDisplay;
            }
            else
            {
                string speed = FormatNetSpeed(bps);
                if (!string.Equals(lastRawSpeed, speed, StringComparison.Ordinal))
                {
                    lastRawSpeed = speed;
                    lastDisplay = arrowPrefix + speed;
                }
                text = lastDisplay;
            }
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

using System.Runtime.InteropServices;
using System.Windows;

namespace TodoApp.Services;

/// <summary>
/// 硬件监控悬浮窗的停靠锚点。
/// </summary>
public enum HwMonitorAnchor
{
    TopLeft,
    TopCenter,
    TopRight,
    BottomLeft,
    BottomCenter,
    BottomRight,
    Custom,
}

/// <summary>
/// 单个物理显示器的描述信息（均为物理像素坐标与实际有效 DPI）。
/// </summary>
public readonly record struct MonitorDisplayInfo(
    string DeviceName,
    int Index,
    bool IsPrimary,
    PixelRect WorkArea,
    PixelRect Bounds,
    uint DpiX,
    uint DpiY)
{
    public string FormatLabel(bool zh)
    {
        int w = Bounds.Width > 0 ? Bounds.Width : WorkArea.Width;
        int h = Bounds.Height > 0 ? Bounds.Height : WorkArea.Height;
        int scalePct = (int)Math.Round((DpiX > 0 ? DpiX : 96u) * 100.0 / 96.0);
        if (zh)
        {
            return IsPrimary
                ? $"显示器 {Index} (主屏 · {w}×{h} · {scalePct}%)"
                : $"显示器 {Index} ({w}×{h} · {scalePct}%)";
        }

        return IsPrimary
            ? $"Display {Index} (Primary · {w}×{h} · {scalePct}%)"
            : $"Display {Index} ({w}×{h} · {scalePct}%)";
    }
}

/// <summary>
/// 多显示器枚举、锚点解析与物理像素坐标计算引擎。
/// </summary>
public static class MonitorPlacement
{
    public static HwMonitorAnchor ParseAnchor(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return HwMonitorAnchor.TopRight;

        return raw.Trim().ToLowerInvariant() switch
        {
            "top-left" or "topleft" => HwMonitorAnchor.TopLeft,
            "top-center" or "topcenter" => HwMonitorAnchor.TopCenter,
            "top-right" or "topright" => HwMonitorAnchor.TopRight,
            "bottom-left" or "bottomleft" => HwMonitorAnchor.BottomLeft,
            "bottom-center" or "bottomcenter" => HwMonitorAnchor.BottomCenter,
            "bottom-right" or "bottomright" => HwMonitorAnchor.BottomRight,
            "custom" => HwMonitorAnchor.Custom,
            _ => HwMonitorAnchor.TopRight,
        };
    }

    public static string FormatAnchor(HwMonitorAnchor anchor) => anchor switch
    {
        HwMonitorAnchor.TopLeft => "top-left",
        HwMonitorAnchor.TopCenter => "top-center",
        HwMonitorAnchor.TopRight => "top-right",
        HwMonitorAnchor.BottomLeft => "bottom-left",
        HwMonitorAnchor.BottomCenter => "bottom-center",
        HwMonitorAnchor.BottomRight => "bottom-right",
        HwMonitorAnchor.Custom => "custom",
        _ => "top-right",
    };

    /// <summary>
    /// 通过 EnumDisplayMonitors + GetMonitorInfoW(MONITORINFOEXW) + GetDpiForMonitor
    /// 枚举所有在线显示器。主屏固定排在首位，其余按空间坐标（左→右、上→下）稳定编号。
    /// </summary>
    public static IReadOnlyList<MonitorDisplayInfo> EnumerateMonitors()
    {
        var raw = new List<(string DeviceName, bool IsPrimary, PixelRect WorkArea, PixelRect Bounds, uint DpiX, uint DpiY)>();

        Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref Native.RECT lprc, IntPtr dwData) =>
        {
            var mi = new Native.MONITORINFOEXW
            {
                cbSize = Marshal.SizeOf<Native.MONITORINFOEXW>(),
            };
            if (Native.GetMonitorInfoW(hMon, ref mi))
            {
                bool isPrimary = (mi.dwFlags & Native.MONITORINFOF_PRIMARY) != 0;
                var (dpiX, dpiY) = Native.GetMonitorDpiPairSafe(hMon);
                var work = new PixelRect(
                    mi.rcWork.left,
                    mi.rcWork.top,
                    Math.Max(0, mi.rcWork.right - mi.rcWork.left),
                    Math.Max(0, mi.rcWork.bottom - mi.rcWork.top));
                var bounds = new PixelRect(
                    mi.rcMonitor.left,
                    mi.rcMonitor.top,
                    Math.Max(0, mi.rcMonitor.right - mi.rcMonitor.left),
                    Math.Max(0, mi.rcMonitor.bottom - mi.rcMonitor.top));
                var device = (mi.szDevice ?? string.Empty).Trim();
                raw.Add((device, isPrimary, work, bounds, dpiX, dpiY));
            }
            return true;
        }, IntPtr.Zero);

        if (raw.Count == 0)
        {
            try
            {
                var wa = SystemParameters.WorkArea;
                int sw = Math.Max(1, (int)Math.Round(SystemParameters.PrimaryScreenWidth));
                int sh = Math.Max(1, (int)Math.Round(SystemParameters.PrimaryScreenHeight));
                var work = new PixelRect(
                    (int)Math.Round(wa.Left),
                    (int)Math.Round(wa.Top),
                    Math.Max(0, (int)Math.Round(wa.Width)),
                    Math.Max(0, (int)Math.Round(wa.Height)));
                var bounds = new PixelRect(0, 0, sw, sh);
                return new[]
                {
                    new MonitorDisplayInfo(@"\\.\DISPLAY1", 1, true, work, bounds, 96, 96),
                };
            }
            catch
            {
                return Array.Empty<MonitorDisplayInfo>();
            }
        }

        raw.Sort((a, b) =>
        {
            int cmp = b.IsPrimary.CompareTo(a.IsPrimary);
            if (cmp != 0) return cmp;
            cmp = a.Bounds.Left.CompareTo(b.Bounds.Left);
            if (cmp != 0) return cmp;
            cmp = a.Bounds.Top.CompareTo(b.Bounds.Top);
            if (cmp != 0) return cmp;
            return StringComparer.OrdinalIgnoreCase.Compare(a.DeviceName, b.DeviceName);
        });

        var result = new MonitorDisplayInfo[raw.Count];
        for (int i = 0; i < raw.Count; i++)
        {
            var m = raw[i];
            var dev = string.IsNullOrEmpty(m.DeviceName) ? $@"\\.\DISPLAY{i + 1}" : m.DeviceName;
            result[i] = new MonitorDisplayInfo(dev, i + 1, m.IsPrimary, m.WorkArea, m.Bounds, m.DpiX, m.DpiY);
        }
        return result;
    }

    /// <summary>
    /// 按设备名（忽略大小写）匹配目标显示器；为空或显示器已断开时自动回退到主屏或首个显示器。
    /// </summary>
    public static MonitorDisplayInfo SelectTarget(
        IReadOnlyList<MonitorDisplayInfo> monitors,
        string? preferredDevice)
    {
        if (monitors == null || monitors.Count == 0)
            return new MonitorDisplayInfo(string.Empty, 1, true, new PixelRect(0, 0, 0, 0), new PixelRect(0, 0, 0, 0), 96, 96);

        var trimmed = preferredDevice?.Trim();
        if (!string.IsNullOrEmpty(trimmed))
        {
            for (int i = 0; i < monitors.Count; i++)
            {
                if (string.Equals(monitors[i].DeviceName, trimmed, StringComparison.OrdinalIgnoreCase))
                    return monitors[i];
            }
        }

        for (int i = 0; i < monitors.Count; i++)
        {
            if (monitors[i].IsPrimary)
                return monitors[i];
        }

        return monitors[0];
    }

    /// <summary>
    /// 计算悬浮窗在目标显示器工作区内的精确物理像素坐标 (X, Y)，
    /// 并始终夹紧在 Target.WorkArea 范围内，防止极小屏幕或极端偏移导致窗口跑出视野。
    /// </summary>
    public static (int X, int Y, MonitorDisplayInfo Target) ComputePlacement(
        IReadOnlyList<MonitorDisplayInfo> monitors,
        string? preferredDevice,
        HwMonitorAnchor anchor,
        int offsetX,
        int offsetY,
        int windowWidthPx,
        int windowHeightPx)
    {
        var target = SelectTarget(monitors, preferredDevice);
        var work = target.WorkArea;
        long w = Math.Max(0, windowWidthPx);
        long h = Math.Max(0, windowHeightPx);
        long ox = offsetX;
        long oy = offsetY;

        long rawX;
        long rawY;
        switch (anchor)
        {
            case HwMonitorAnchor.TopLeft:
                rawX = work.Left + ox;
                rawY = work.Top + oy;
                break;
            case HwMonitorAnchor.TopCenter:
                rawX = work.Left + (work.Width - w) / 2 + ox;
                rawY = work.Top + oy;
                break;
            case HwMonitorAnchor.TopRight:
                rawX = work.Left + work.Width - w - ox;
                rawY = work.Top + oy;
                break;
            case HwMonitorAnchor.BottomLeft:
                rawX = work.Left + ox;
                rawY = work.Top + work.Height - h - oy;
                break;
            case HwMonitorAnchor.BottomCenter:
                rawX = work.Left + (work.Width - w) / 2 + ox;
                rawY = work.Top + work.Height - h - oy;
                break;
            case HwMonitorAnchor.BottomRight:
                rawX = work.Left + work.Width - w - ox;
                rawY = work.Top + work.Height - h - oy;
                break;
            case HwMonitorAnchor.Custom:
                rawX = work.Left + ox;
                rawY = work.Top + oy;
                break;
            default:
                rawX = work.Left + work.Width - w - ox;
                rawY = work.Top + oy;
                break;
        }

        long minX = work.Left;
        long maxX = work.Left + Math.Max(0L, work.Width - w);
        long minY = work.Top;
        long maxY = work.Top + Math.Max(0L, work.Height - h);

        int clampedX = (int)Math.Clamp(rawX, minX, maxX);
        int clampedY = (int)Math.Clamp(rawY, minY, maxY);
        return (clampedX, clampedY, target);
    }
}

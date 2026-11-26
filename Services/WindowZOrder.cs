using System.Runtime.InteropServices;
using System.Windows;

namespace TodoApp.Services;

public enum SummonAction
{
    Hide,
    BringToFront,
    SwitchTab,
}

public readonly record struct PixelRect(int Left, int Top, int Width, int Height);

/// <summary>
/// 窗口 Z 序遮挡检测与热键呼出决策纯函数。
/// </summary>
internal static class WindowZOrder
{
    public static SummonAction Decide(bool inFront, bool sameTab, bool isMainHotkey)
    {
        if (!inFront) return SummonAction.BringToFront;
        if (isMainHotkey || sameTab) return SummonAction.Hide;
        return SummonAction.SwitchTab;
    }

    internal static bool IsForegroundShellTray() =>
        Native.IsWindowTrayShell(Native.GetForegroundWindow());

    /// <summary>
    /// 累加所有位于其上窗口与 self 的交集面积（允许重复计算），
    /// 占比达到或超过 threshold（默认 25%）即视为被显著遮挡。
    /// </summary>
    public static bool IsOccluded(Native.RECT self, IReadOnlyList<Native.RECT> above, double threshold = 0.25)
    {
        if (above == null || above.Count == 0) return false;

        long selfW = (long)self.right - self.left;
        long selfH = (long)self.bottom - self.top;
        if (selfW <= 0 || selfH <= 0) return false;

        long selfArea = selfW * selfH;
        double limit = selfArea * threshold;
        long occluded = 0;

        for (int i = 0; i < above.Count; i++)
        {
            var r = above[i];
            int ix1 = Math.Max(self.left, r.left);
            int iy1 = Math.Max(self.top, r.top);
            int ix2 = Math.Min(self.right, r.right);
            int iy2 = Math.Min(self.bottom, r.bottom);
            if (ix2 <= ix1 || iy2 <= iy1) continue;

            occluded += (long)(ix2 - ix1) * (iy2 - iy1);
            if (occluded >= limit) return true;
        }
        return false;
    }

    internal static bool IsForegroundOwnedByCurrentProcess()
    {
        var fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        uint fgPid = 0;
        Native.GetWindowThreadProcessId(fg, ref fgPid);
        return fgPid == (uint)Environment.ProcessId;
    }

    internal static bool TryGetWindowBounds(IntPtr hwnd, out Native.RECT rect)
    {
        if (Native.DwmGetWindowAttribute(
                hwnd,
                Native.DWMWA_EXTENDED_FRAME_BOUNDS,
                out rect,
                Marshal.SizeOf<Native.RECT>()) == 0)
            return true;
        return Native.GetWindowRect(hwnd, out rect);
    }

    internal static List<Native.RECT> GetVisibleBoundsAbove(IntPtr hwnd)
    {
        var result = new List<Native.RECT>();
        if (hwnd == IntPtr.Zero) return result;

        uint selfPid = (uint)Environment.ProcessId;
        var classBuf = new char[256];
        var seen = new HashSet<IntPtr>();
        var cur = Native.GetWindow(hwnd, Native.GW_HWNDPREV);
        int steps = 0;

        while (cur != IntPtr.Zero && steps++ < 4096 && seen.Add(cur))
        {
            if (TryGetOccludingRect(cur, selfPid, classBuf, out var rect))
                result.Add(rect);
            cur = Native.GetWindow(cur, Native.GW_HWNDPREV);
        }

        return result;
    }

    static bool TryGetOccludingRect(IntPtr cur, uint selfPid, char[] classBuf, out Native.RECT rect)
    {
        rect = default;
        if (!Native.IsWindowVisible(cur) || Native.IsIconic(cur))
            return false;

        if (Native.DwmGetWindowAttribute(cur, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0
            && cloaked != 0)
            return false;

        uint pid = 0;
        Native.GetWindowThreadProcessId(cur, ref pid);
        if (pid == 0 || pid == selfPid)
            return false;

        var exStyle = (long)Native.GetWindowLongPtr(cur, Native.GWL_EXSTYLE);
        if ((exStyle & Native.WS_EX_TRANSPARENT) != 0)
            return false;

        int len = Native.GetClassNameW(cur, classBuf, classBuf.Length);
        if (len > 0 && IsIgnoredShellClass(classBuf.AsSpan(0, len)))
            return false;

        return TryGetWindowBounds(cur, out rect) && rect.right > rect.left && rect.bottom > rect.top;
    }

    static bool IsIgnoredShellClass(ReadOnlySpan<char> className) =>
        className.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase)
        || className.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase)
        || className.Equals("Progman", StringComparison.OrdinalIgnoreCase)
        || className.Equals("WorkerW", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 多显示器 / 混合 DPI 窗口边界与托盘菜单定位纯函数（无窗体句柄依赖，可纯单测）。
/// </summary>
internal static class WindowBounds
{
    public static PixelRect ComputeOpenPosition(
        Native.RECT workArea,
        Native.POINT cursor,
        int currentWidthPx,
        int currentHeightPx,
        double sourceDpi,
        double targetDpi,
        string mode)
    {
        double src = sourceDpi > 0 ? sourceDpi : 96.0;
        double dst = targetDpi > 0 ? targetDpi : 96.0;
        double scale = dst / src;

        int scaledW = Math.Max(1, (int)Math.Round(currentWidthPx * scale));
        int scaledH = Math.Max(1, (int)Math.Round(currentHeightPx * scale));

        int waW = workArea.right - workArea.left;
        int waH = workArea.bottom - workArea.top;
        int w = waW > 0 ? Math.Min(scaledW, waW) : scaledW;
        int h = waH > 0 ? Math.Min(scaledH, waH) : scaledH;

        int x = mode == "near" ? cursor.x - w / 2 : workArea.left + (waW - w) / 2;
        int y = mode == "near" ? cursor.y - h / 2 : workArea.top + (waH - h) / 2;
        if (waW > 0)
            x = Math.Clamp(x, workArea.left, Math.Max(workArea.left, workArea.right - w));
        if (waH > 0)
            y = Math.Clamp(y, workArea.top, Math.Max(workArea.top, workArea.bottom - h));

        return new PixelRect(x, y, w, h);
    }

    public static Thickness ComputeMaximizedMargin(
        int cxSizeFrame,
        int cySizeFrame,
        int paddedBorder,
        double dpiScaleX,
        double dpiScaleY)
    {
        double sx = dpiScaleX > 0 ? dpiScaleX : 1.0;
        double sy = dpiScaleY > 0 ? dpiScaleY : 1.0;
        double mx = Math.Max(0, (cxSizeFrame + paddedBorder) / sx);
        double my = Math.Max(0, (cySizeFrame + paddedBorder) / sy);
        return new Thickness(mx, my, mx, my);
    }

    /// <summary>
    /// 判断窗口标题栏区域是否有效落在任一显示器工作区内（防止拔掉副屏或 Top=-80 导致标题栏与关闭按钮不可见/不可拖）。
    /// </summary>
    public static bool IsTitleBarVisibleInAnyWorkArea(
        Rect windowBounds,
        IReadOnlyList<Rect> monitorWorkAreas,
        double titleBarHeight = 44.0,
        double minVisibleWidth = 80.0,
        double minVisibleHeight = 24.0)
    {
        if (!double.IsFinite(windowBounds.X) || !double.IsFinite(windowBounds.Y) ||
            !double.IsFinite(windowBounds.Width) || !double.IsFinite(windowBounds.Height))
            return false;
        if (windowBounds.Width <= 0 || windowBounds.Height <= 0)
            return false;
        if (monitorWorkAreas == null || monitorWorkAreas.Count == 0)
            return false;

        double tbH = Math.Min(titleBarHeight, windowBounds.Height);
        var titleBar = new Rect(windowBounds.X, windowBounds.Y, windowBounds.Width, tbH);
        double reqW = Math.Min(minVisibleWidth, windowBounds.Width * 0.5);
        double reqH = Math.Min(minVisibleHeight, tbH);

        for (int i = 0; i < monitorWorkAreas.Count; i++)
        {
            var wa = monitorWorkAreas[i];
            if (wa.Width <= 0 || wa.Height <= 0) continue;
            var inter = Rect.Intersect(titleBar, wa);
            if (inter.IsEmpty) continue;
            if (inter.Width >= reqW &&
                inter.Height >= reqH &&
                titleBar.Top >= wa.Top - 8.0 &&
                titleBar.Top <= wa.Bottom - reqH)
            {
                return true;
            }
        }
        return false;
    }

    public static (bool Restored, Rect Bounds) ResolveRestoreBounds(
        double winX,
        double winY,
        double winW,
        double winH,
        double minW,
        double minH,
        double defaultW,
        double defaultH,
        IReadOnlyList<Rect> monitorWorkAreas,
        Rect primaryWorkArea)
    {
        if (double.IsFinite(winX) && double.IsFinite(winY) &&
            double.IsFinite(winW) && double.IsFinite(winH) &&
            winW >= minW && winH >= minH)
        {
            var candidate = new Rect(winX, winY, winW, winH);
            if (IsTitleBarVisibleInAnyWorkArea(candidate, monitorWorkAreas))
                return (true, candidate);
        }

        double w = (double.IsFinite(winW) && winW >= minW) ? winW : defaultW;
        double h = (double.IsFinite(winH) && winH >= minH) ? winH : defaultH;
        if (primaryWorkArea.Width > 0)
            w = Math.Clamp(w, Math.Min(minW, primaryWorkArea.Width), primaryWorkArea.Width);
        if (primaryWorkArea.Height > 0)
            h = Math.Clamp(h, Math.Min(minH, primaryWorkArea.Height), primaryWorkArea.Height);

        double left = primaryWorkArea.Left + Math.Max(0, (primaryWorkArea.Width - w) / 2.0);
        double top = primaryWorkArea.Top + Math.Max(0, (primaryWorkArea.Height - h) / 2.0);
        return (false, new Rect(left, top, w, h));
    }

    public static Native.POINT ComputeTrayMenuPlacement(
        Native.POINT cursor,
        Native.RECT workArea,
        int menuWidthPx,
        int menuHeightPx)
    {
        int w = Math.Max(0, menuWidthPx);
        int h = Math.Max(0, menuHeightPx);
        int waW = workArea.right - workArea.left;
        int waH = workArea.bottom - workArea.top;

        int x = cursor.x;
        if (waW > 0 && x + w > workArea.right)
            x = cursor.x - w;
        if (waW > 0)
            x = Math.Clamp(x, workArea.left, Math.Max(workArea.left, workArea.right - w));

        int y = (waH > 0 && (cursor.y >= workArea.bottom || cursor.y + h > workArea.bottom))
            ? cursor.y - h
            : cursor.y;
        if (waH > 0)
            y = Math.Clamp(y, workArea.top, Math.Max(workArea.top, workArea.bottom - h));

        return new Native.POINT { x = x, y = y };
    }
}

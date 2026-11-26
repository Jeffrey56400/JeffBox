using System.Runtime.InteropServices;

namespace TodoApp.Services;

public enum SummonAction
{
    Hide,
    BringToFront,
    SwitchTab,
}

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

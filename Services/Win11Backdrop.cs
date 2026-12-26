using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Win32;
using Color = System.Windows.Media.Color;

namespace TodoApp.Services;

/// <summary>
/// 窗口外壳材质层级：
/// Win11Mica（Build ≥ 22621 且开启透明）-> 原生 DWM 云母 + 系统圆角；
/// Win11RoundSolid（Build 22000..22620 或关闭透明）-> 系统圆角 + ShellBg 实色；
/// Win10Solid（Build &lt; 22000）-> Fluent 三阶实色分层 + 1px WindowStroke 窗口描边。
/// </summary>
public enum BackdropTier
{
    Win10Solid,
    Win11RoundSolid,
    Win11Mica,
}

public static class Win11Backdrop
{
    public const int DWMWA_CAPTION_BUTTON_BOUNDS = 5;
    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    public const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    public const int DWMWCP_DONOTROUND = 1;
    public const int DWMWCP_ROUND = 2;

    public const int DWMSBT_NONE = 1;
    public const int DWMSBT_MAINWINDOW = 2;

    public const int GWL_STYLE = -16;
    public const long WS_SYSMENU = 0x00080000L;

    const uint SWP_NOSIZE = 0x0001;
    const uint SWP_NOMOVE = 0x0002;
    const uint SWP_NOZORDER = 0x0004;
    const uint SWP_NOACTIVATE = 0x0010;
    const uint SWP_FRAMECHANGED = 0x0020;

    const uint TPM_RETURNCMD = 0x0100;
    const int WM_SYSCOMMAND = 0x0112;

    const int WTA_NONCLIENT = 1;
    const uint WTNCA_NODRAWCAPTION = 0x00000001;
    const uint WTNCA_NODRAWICON = 0x00000002;
    const uint WTNCA_NOSYSMENU = 0x00000004;
    const uint WTNCA_NOMIRRORHELP = 0x00000008;
    const uint WTNCA_ALL = WTNCA_NODRAWCAPTION | WTNCA_NODRAWICON | WTNCA_NOSYSMENU | WTNCA_NOMIRRORHELP;

    public const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    public const string EnableTransparencyValueName = "EnableTransparency";

    /// <summary>单元测试注入点：覆盖 OS Build 号探测</summary>
    internal static Func<int>? OsBuildOverride;

    /// <summary>单元测试注入点：覆盖系统透明效果开关探测</summary>
    internal static Func<bool>? TransparencyEnabledOverride;

    [StructLayout(LayoutKind.Sequential)]
    struct WTA_OPTIONS
    {
        public uint dwFlags;
        public uint dwMask;
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("uxtheme.dll", PreserveSig = true)]
    static extern int SetWindowThemeAttribute(IntPtr hwnd, int eAttribute, ref WTA_OPTIONS pvAttribute, uint cbAttribute);

    [DllImport("user32.dll")]
    static extern IntPtr GetSystemMenu(IntPtr hWnd, bool bRevert);

    [DllImport("user32.dll")]
    static extern uint TrackPopupMenuEx(IntPtr hmenu, uint fuFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool PostMessageW(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern nint GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    static extern nint SetWindowLongPtr64(IntPtr hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    static nint GetWindowLongPtrSafe(IntPtr hWnd, int nIndex) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : GetWindowLong32(hWnd, nIndex);

    static nint SetWindowLongPtrSafe(IntPtr hWnd, int nIndex, nint dwNewLong) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : SetWindowLong32(hWnd, nIndex, (int)dwNewLong);

    public static int GetOsBuild() =>
        OsBuildOverride?.Invoke() ?? Environment.OSVersion.Version.Build;

    public static bool IsTransparencyEnabled()
    {
        if (TransparencyEnabledOverride != null)
            return TransparencyEnabledOverride();

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath, writable: false);
            var raw = key?.GetValue(EnableTransparencyValueName);
            return raw switch
            {
                null => true,
                int i => i != 0,
                long l => l != 0,
                byte[] bytes when bytes.Length > 0 => bytes[0] != 0,
                string s when int.TryParse(s, out var parsed) => parsed != 0,
                _ => true,
            };
        }
        catch
        {
            return true;
        }
    }

    public static BackdropTier ResolveTier()
    {
        int build = GetOsBuild();
        if (build >= 22621 && IsTransparencyEnabled())
            return BackdropTier.Win11Mica;
        if (build >= 22000)
            return BackdropTier.Win11RoundSolid;
        return BackdropTier.Win10Solid;
    }

    internal static Thickness MaximizedMargin(DpiScale dpi)
    {
        uint x = (uint)Math.Max(96, Math.Round(dpi.PixelsPerInchX));
        uint y = (uint)Math.Max(96, Math.Round(dpi.PixelsPerInchY));
        int horizontal = Native.GetSystemMetricsForDpiSafe(32, x);
        int vertical = Native.GetSystemMetricsForDpiSafe(33, y);
        int padding = Native.GetSystemMetricsForDpiSafe(92, x);
        return WindowBounds.ComputeMaximizedMargin(horizontal, vertical, padding, dpi.DpiScaleX, dpi.DpiScaleY);
    }

    public static BackdropTier Apply(Window window, IntPtr hwnd, bool isDark, bool solid = false)
    {
        var tier = ResolveTier();
        if (tier == BackdropTier.Win11Mica && (solid || SystemParameters.HighContrast))
            tier = BackdropTier.Win11RoundSolid;
        if (window == null)
            return tier;

        bool isMica = tier == BackdropTier.Win11Mica;
        string mode = isDark ? Theme.Dark : Theme.Light;

        try
        {
            var chrome = WindowChrome.GetWindowChrome(window);
            if (chrome != null && !chrome.IsFrozen)
            {
                var desiredGlass = tier switch
                {
                    BackdropTier.Win11Mica => new Thickness(-1),
                    BackdropTier.Win11RoundSolid => new Thickness(1),
                    _ => new Thickness(0),
                };
                if (chrome.GlassFrameThickness != desiredGlass)
                    chrome.GlassFrameThickness = desiredGlass;
            }
        }
        catch
        {
            // Headless / custom chrome safety
        }

        if (hwnd == IntPtr.Zero)
        {
            try { hwnd = new WindowInteropHelper(window).Handle; }
            catch { hwnd = IntPtr.Zero; }
        }

        if (hwnd == IntPtr.Zero)
            return tier;

        // 当 GlassFrameThickness != 0（Win11Mica = -1 / Win11RoundSolid = 1）时，WPF WindowChrome 仅在 WM_NCHITTEST 跳过 DwmDefWindowProc，
        // 若 HWND 仍保留 WS_SYSMENU，Windows DWM 仍会在非客户区帧层绘制原生最小化/最大化/关闭按钮，导致与自定义标题栏按钮重叠显示两份。
        // 剥离 WS_SYSMENU（保留 WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX）并禁用非客户区主题标题/图标绘制，彻底消除原生重复按钮。
        SuppressNativeCaptionChrome(hwnd);

        try
        {
            var src = HwndSource.FromHwnd(hwnd);
            if (src?.CompositionTarget != null)
            {
                Color targetBg = isMica ? Colors.Transparent : Theme.Color("ShellBg", mode);
                src.CompositionTarget.BackgroundColor = targetBg;
            }
        }
        catch
        {
            // Disposed or offscreen HwndSource safety
        }

        int build = GetOsBuild();
        int realBuild = Environment.OSVersion.Version.Build;

        // Immersive dark mode border/caption (supported on Win10 2004+ & Win11; older Win10 silently ignores HRESULT)
        TrySetDwmInt(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, isDark ? 1 : 0);

        if (build >= 22000)
        {
            int corner = window.WindowState != WindowState.Maximized
                ? DWMWCP_ROUND
                : DWMWCP_DONOTROUND;
            TrySetDwmInt(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, corner);
        }

        if (build >= 22621)
        {
            int backdrop = isMica ? DWMSBT_MAINWINDOW : DWMSBT_NONE;
            TrySetDwmInt(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, backdrop);
        }
        else if (realBuild >= 22621)
        {
            // 若在真机 Win11 22H2+ 上从 Mica 模拟切换到低版本 Tier，主动复位宿主 HWND 云母属性
            TrySetDwmInt(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, DWMSBT_NONE);
        }

        return tier;
    }

    /// <summary>
    /// 抑制 DWM / uxtheme 在扩展玻璃帧上绘制原生 Win32 标题栏按钮、标题文字与左上角系统图标，
    /// 同时预先实例化系统菜单 HMENU 并完整保留 WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX，
    /// 确保 Win+方向键分屏贴靠、边缘缩放、任务栏点击最小化/还原与标题栏右键菜单均正常工作。
    /// </summary>
    public static void SuppressNativeCaptionChrome(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return;

        try
        {
            // 在剥离 WS_SYSMENU 前确保系统已为该 HWND 分配 HMENU，供标题栏右键与 Alt+Space 弹出系统菜单使用
            _ = GetSystemMenu(hwnd, false);
        }
        catch
        {
            // Headless / non-interactive safety
        }

        try
        {
            var wta = new WTA_OPTIONS { dwFlags = WTNCA_ALL, dwMask = WTNCA_ALL };
            _ = SetWindowThemeAttribute(hwnd, WTA_NONCLIENT, ref wta, (uint)Marshal.SizeOf<WTA_OPTIONS>());
        }
        catch
        {
            // Ignore if uxtheme is unavailable
        }

        try
        {
            long style = GetWindowLongPtrSafe(hwnd, GWL_STYLE);
            if ((style & WS_SYSMENU) != 0)
            {
                SetWindowLongPtrSafe(hwnd, GWL_STYLE, (nint)(style & ~WS_SYSMENU));
                _ = SetWindowPos(
                    hwnd,
                    IntPtr.Zero,
                    0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            }
        }
        catch
        {
            // Never throw on restricted environments
        }
    }

    public static void ShowSystemMenuAtPhysicalPoint(IntPtr hwnd, int physicalX, int physicalY)
    {
        if (hwnd == IntPtr.Zero)
            return;
        try
        {
            IntPtr hMenu = GetSystemMenu(hwnd, false);
            if (hMenu == IntPtr.Zero)
                return;
            uint cmd = TrackPopupMenuEx(hMenu, TPM_RETURNCMD, physicalX, physicalY, hwnd, IntPtr.Zero);
            if (cmd != 0)
                _ = PostMessageW(hwnd, WM_SYSCOMMAND, (IntPtr)cmd, IntPtr.Zero);
        }
        catch
        {
            // Ignore in headless environments
        }
    }

    static void TrySetDwmInt(IntPtr hwnd, int attribute, int value)
    {
        if (hwnd == IntPtr.Zero)
            return;
        try
        {
            _ = DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));
        }
        catch
        {
            // Never throw on Win10 or restricted environments
        }
    }
}

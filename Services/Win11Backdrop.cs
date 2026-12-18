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
    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    public const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    public const int DWMWCP_DONOTROUND = 1;
    public const int DWMWCP_ROUND = 2;

    public const int DWMSBT_NONE = 1;
    public const int DWMSBT_MAINWINDOW = 2;

    public const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    public const string EnableTransparencyValueName = "EnableTransparency";

    /// <summary>单元测试注入点：覆盖 OS Build 号探测</summary>
    internal static Func<int>? OsBuildOverride;

    /// <summary>单元测试注入点：覆盖系统透明效果开关探测</summary>
    internal static Func<bool>? TransparencyEnabledOverride;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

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

    public static BackdropTier Apply(Window window, IntPtr hwnd, bool isDark)
    {
        var tier = ResolveTier();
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

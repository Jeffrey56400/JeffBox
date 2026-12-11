using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Color = System.Windows.Media.Color;
using Brush = System.Windows.Media.Brush;
using Application = System.Windows.Application;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace TodoApp.Services;

/// <summary>
/// 主题服务：把命名画刷注册到 Application.Resources（冻结的 SolidColorBrush），
/// 切换主题时替换资源键对应的画刷实例，所有 DynamicResource / SetResourceReference 引用自动跟随更新。
/// </summary>
public static class Theme
{
    public const string Light = "light";
    public const string Dark = "dark";
    public const string System = "system";

    public const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    public const string AppsUseLightThemeValueName = "AppsUseLightTheme";

    /// <summary>测试注入点：覆盖系统深浅色探测（true = 系统深色，false = 系统浅色；null = 读 HKCU 注册表）</summary>
    internal static Func<bool>? SystemUsesDarkOverride;

    static readonly Dictionary<string, (Color Light, Color Dark)> Palette = new()
    {
        ["Bg"] = (FromHex("#F4F5F8"), FromHex("#171A22")),
        ["Card"] = (FromHex("#FFFFFF"), FromHex("#222633")),
        ["SegCheckedBg"] = (FromHex("#FFFFFF"), FromHex("#323848")),
        ["Surface2"] = (FromHex("#F3F4FA"), FromHex("#2A2F3C")),
        ["Pill"] = (FromHex("#ECEEF5"), FromHex("#2C3140")),
        ["Line"] = (FromHex("#E6E8F1"), FromHex("#383E4E")),
        ["HoverBg"] = (FromHex("#EAECF4"), FromHex("#2C3140")),
        ["ChipBg"] = (FromHex("#F1F3FA"), FromHex("#272B38")),
        ["CalEmptyBg"] = (FromHex("#EAEDF5"), FromHex("#1D212B")),
        ["CalTaskBg"] = (FromHex("#FFFFFF"), FromHex("#2A3040")),
        ["TrackOff"] = (FromHex("#DCE0EC"), FromHex("#3A4050")),
        ["ScrollThumb"] = (FromHex("#D4D8E6"), FromHex("#3E4456")),
        ["TextMain"] = (FromHex("#262B3B"), FromHex("#EEF0F6")),
        ["TextBody"] = (FromHex("#3A3F55"), FromHex("#C9CDDA")),
        ["TextSub"] = (FromHex("#51576E"), FromHex("#A6ADBF")),
        ["TextFaint"] = (FromHex("#636A82"), FromHex("#959CB0")),
        ["Accent"] = (FromHex("#3C5AE4"), FromHex("#849DFF")),
        ["AccentHover"] = (FromHex("#314DD0"), FromHex("#97ADFF")),
        ["AccentPress"] = (FromHex("#2740B8"), FromHex("#718CF7")),
        ["OnAccent"] = (FromHex("#FFFFFF"), FromHex("#111521")),
        ["AccentDisabledBg"] = (FromHex("#DFE4F6"), FromHex("#2C3349")),
        ["AccentDisabledFg"] = (FromHex("#515B7D"), FromHex("#9CA8D4")),
        ["Danger"] = (FromHex("#C4282E"), FromHex("#FF7579")),
        ["DangerHover"] = (FromHex("#AE2026"), FromHex("#FF8B8E")),
        ["DangerPress"] = (FromHex("#961A1F"), FromHex("#F06065")),
        ["OnDanger"] = (FromHex("#FFFFFF"), FromHex("#111521")),
        ["DangerDisabledBg"] = (FromHex("#F7DFE0"), FromHex("#412B32")),
        ["DangerDisabledFg"] = (FromHex("#8B4246"), FromHex("#E49A9D")),
        ["DangerBg"] = (FromHex("#FFECEC"), FromHex("#3A2730")),
        ["Success"] = (FromHex("#207A55"), FromHex("#43C896")),
        ["DueChipBg"] = (FromHex("#F1F2F8"), FromHex("#2C3140")),
        ["DueChipFg"] = (FromHex("#5D637C"), FromHex("#9EA5B8")),
        ["OverdueBg"] = (FromHex("#FFE9EA"), FromHex("#3B2730")),
        ["OverdueFg"] = (FromHex("#C4282E"), FromHex("#FF8084")),
        ["SubPillBg"] = (FromHex("#EEF7F1"), FromHex("#24332C")),
        ["SubPillFg"] = (FromHex("#207A55"), FromHex("#43C896")),
        ["HighlightBg"] = (FromHex("#FFE58A"), FromHex("#5C4D14")),
        ["FocusRing"] = (FromHex("#1E2438"), FromHex("#EEF0F6")),
        ["OverlayMask"] = (FromHex("#73161C2E"), FromHex("#99080A10")),
    };

    static readonly Dictionary<string, (Color Light, Color Dark)> ColorPalette = new()
    {
        ["ShadowColor"] = (FromHex("#1A2038"), FromHex("#000000")),
        ["AccentShadowColor"] = (FromHex("#3C5AE4"), FromHex("#849DFF")),
    };

    /// <summary>当前实际生效的主题（始终为 "light" 或 "dark"）</summary>
    public static string Current { get; private set; } = Light;

    /// <summary>用户请求的主题模式（"light" / "dark" / "system"）</summary>
    public static string RequestedMode { get; private set; } = Light;

    public static bool IsSystemMode => RequestedMode == System;

    public static bool IsDark => Current == Dark;

    public static IReadOnlyCollection<string> Keys => Palette.Keys;

    public static IReadOnlyCollection<string> ColorKeys => ColorPalette.Keys;

    public static event Action<string>? Changed;

    public static bool HasBrush(string key) => Palette.ContainsKey(key);

    public static bool HasColor(string key) => ColorPalette.ContainsKey(key);

    public static bool IsSystemDark(RegistryKey? root = null)
    {
        if (SystemUsesDarkOverride != null)
            return SystemUsesDarkOverride();

        try
        {
            root ??= Registry.CurrentUser;
            using var key = root.OpenSubKey(PersonalizeKeyPath, writable: false);
            var raw = key?.GetValue(AppsUseLightThemeValueName);
            return raw switch
            {
                int i => i == 0,
                long l => l == 0,
                byte[] bytes when bytes.Length > 0 => bytes[0] == 0,
                string s when int.TryParse(s, out var parsed) => parsed == 0,
                _ => false,
            };
        }
        catch
        {
            return false;
        }
    }

    public static string DetectSystemTheme(RegistryKey? root = null) =>
        IsSystemDark(root) ? Dark : Light;

    public static string ResolveEffectiveTheme(string? mode)
    {
        if (string.Equals(mode, Dark, StringComparison.OrdinalIgnoreCase)) return Dark;
        if (string.Equals(mode, System, StringComparison.OrdinalIgnoreCase)) return DetectSystemTheme();
        return Light;
    }

    public static Color Color(string key, string? mode = null)
    {
        var effective = mode == null ? Current : ResolveEffectiveTheme(mode);
        var dark = effective == Dark;
        if (Palette.TryGetValue(key, out var c) || ColorPalette.TryGetValue(key, out c))
            return dark ? c.Dark : c.Light;
        return Colors.Gray;
    }

    public static double RelativeLuminance(Color c)
    {
        static double Linearize(byte v)
        {
            var s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linearize(c.R) + 0.7152 * Linearize(c.G) + 0.0722 * Linearize(c.B);
    }

    /// <summary>WCAG 2.1 相对对比度（1:1 ~ 21:1）</summary>
    public static double ContrastRatio(Color a, Color b)
    {
        var l1 = RelativeLuminance(a);
        var l2 = RelativeLuminance(b);
        if (l1 < l2) (l1, l2) = (l2, l1);
        return (l1 + 0.05) / (l2 + 0.05);
    }

    /// <summary>在窗口创建前注册全部画刷（冻结实例，供 DynamicResource / SetResourceReference 解析）</summary>
    public static void EnsureRegistered()
    {
        if (Application.Current is not { } app) return;
        var res = app.Resources;
        var dark = Current == Dark;
        foreach (var kv in Palette)
        {
            if (!res.Contains(kv.Key))
            {
                var brush = new SolidColorBrush(dark ? kv.Value.Dark : kv.Value.Light);
                brush.Freeze();
                res[kv.Key] = brush;
            }
        }
        foreach (var kv in ColorPalette)
        {
            if (!res.Contains(kv.Key))
                res[kv.Key] = dark ? kv.Value.Dark : kv.Value.Light;
        }
    }

    public static void Apply(string mode)
    {
        var normalizedMode = string.Equals(mode, Dark, StringComparison.OrdinalIgnoreCase)
            ? Dark
            : string.Equals(mode, System, StringComparison.OrdinalIgnoreCase)
                ? System
                : Light;
        var effective = normalizedMode == System ? DetectSystemTheme() : normalizedMode;
        ApplyCore(normalizedMode, effective);
    }

    /// <summary>
    /// 当处于跟随系统主题（"system"）时重新读取 Windows AppsUseLightTheme，
    /// 若系统深浅色已变化则立即重刷全局资源并触发 Changed；返回是否发生了主题切换。
    /// </summary>
    public static bool RefreshSystemThemeIfNeeded()
    {
        if (RequestedMode != System)
            return false;
        var next = DetectSystemTheme();
        if (next == Current)
            return false;
        ApplyCore(System, next);
        return true;
    }

    static void ApplyCore(string requestedMode, string effectiveMode)
    {
        RequestedMode = requestedMode;
        Current = effectiveMode == Dark ? Dark : Light;
        if (Application.Current is { } app)
        {
            var res = app.Resources;
            var dark = Current == Dark;
            foreach (var kv in Palette)
            {
                // 画刷在资源字典里会被 WPF 冻结，不能原地改色；
                // XAML 用 DynamicResource / 代码层用 SetResourceReference，替换实例即可全局生效
                var target = dark ? kv.Value.Dark : kv.Value.Light;
                var brush = new SolidColorBrush(target);
                brush.Freeze();
                res[kv.Key] = brush;
            }
            foreach (var kv in ColorPalette)
                res[kv.Key] = dark ? kv.Value.Dark : kv.Value.Light;
        }
        Changed?.Invoke(Current);
    }

    /// <summary>给静态场景（如非元素画刷读取）取当前主题画刷；UI 元素建议直接用 SetResourceReference</summary>
    public static Brush Brush(string key)
    {
        var brush = Application.Current?.TryFindResource(key) as SolidColorBrush;
        if (brush != null) return brush;
        var fallback = Palette.TryGetValue(key, out var c)
            ? (Current == Dark ? c.Dark : c.Light)
            : Colors.Gray;
        var b = new SolidColorBrush(fallback);
        b.Freeze();
        return b;
    }

    public static void Bind(FrameworkElement element, DependencyProperty property, string key) =>
        element.SetResourceReference(property, key);

    public static void Bind(FrameworkContentElement element, DependencyProperty property, string key) =>
        element.SetResourceReference(property, key);

    static Color FromHex(string hex) =>
        (Color)ColorConverter.ConvertFromString(hex);
}

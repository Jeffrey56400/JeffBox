using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Color = System.Windows.Media.Color;
using Brush = System.Windows.Media.Brush;
using Application = System.Windows.Application;
using ColorConverter = System.Windows.Media.ColorConverter;
using Point = System.Windows.Point;

namespace TodoApp.Services;

/// <summary>
/// 主题与 Fluent 设计令牌服务：把命名画刷注册到 Application.Resources（冻结的 SolidColorBrush / LinearGradientBrush），
/// 切换深浅色或强调色时替换资源键对应的画刷实例，所有 DynamicResource / SetResourceReference 引用自动跟随更新。
/// </summary>
public static partial class Theme
{
    public const string Light = "light";
    public const string Dark = "dark";
    public const string System = "system";

    public const string AccentBlue = "blue";
    public const string AccentSystem = "system";
    public const string AccentEmerald = "emerald";
    public const string AccentViolet = "violet";
    public const string AccentAmber = "amber";
    public const string AccentAurora = "aurora";
    public const string AccentForest = "forest";
    public const string AccentGraphite = "graphite";

    public const string CardBorderBrushKey = "CardBorderBrush";

    public const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    public const string AppsUseLightThemeValueName = "AppsUseLightTheme";
    public const string DwmKeyPath = @"Software\Microsoft\Windows\DWM";
    public const string DwmAccentColorValueName = "AccentColor";
    public const string DwmColorizationColorValueName = "ColorizationColor";

    public static IReadOnlyList<string> AccentPresets { get; } =
    [
        AccentBlue,
        AccentSystem,
        AccentEmerald,
        AccentViolet,
        AccentAmber,
        AccentAurora,
        AccentForest,
        AccentGraphite,
    ];

    /// <summary>测试注入点：覆盖系统深浅色探测（true = 系统深色，false = 系统浅色；null = 读 HKCU 注册表）</summary>
    internal static Func<bool>? SystemUsesDarkOverride;

    /// <summary>测试注入点：覆盖 Windows DWM 强调色读取（返回 null 模拟不可用并回退 AccentBlue）</summary>
    internal static Func<Color?>? SystemAccentOverride;

    readonly record struct AccentTokenPair(
        Color Accent,
        Color AccentHover,
        Color AccentPress,
        Color OnAccent,
        Color AccentDisabledBg,
        Color AccentDisabledFg);

    readonly record struct AccentTokenSet(AccentTokenPair Light, AccentTokenPair Dark);

    static readonly Color LightCardBorderColor = FromHex("#E1E5F0");
    static readonly Color DarkCardBorderTopColor = FromHex("#434A5E");
    static readonly Color DarkCardBorderBottomColor = FromHex("#2E3444");

    static readonly Color LightOnAccentColor = FromHex("#FFFFFF");
    static readonly Color DarkOnAccentColor = FromHex("#111521");

    static readonly Dictionary<string, (Color Light, Color Dark)> Palette = CreateInitialPalette();

    static readonly Dictionary<string, (Color Light, Color Dark)> ColorPalette = CreateInitialColorPalette();

    static Dictionary<string, (Color Light, Color Dark)> CreateInitialPalette()
    {
        var blue = ResolveAccentTokenSet(AccentBlue);
        return new Dictionary<string, (Color Light, Color Dark)>
        {
            ["ShellBg"] = (FromHex("#EEF1F6"), FromHex("#14161D")),
            ["Bg"] = (FromHex("#F7F8FB"), FromHex("#1A1D24")),
            ["Card"] = (FromHex("#FFFFFF"), FromHex("#232732")),
            ["SegCheckedBg"] = (FromHex("#FFFFFF"), FromHex("#323848")),
            ["Surface2"] = (FromHex("#F1F3F9"), FromHex("#2A2F3C")),
            ["Pill"] = (FromHex("#E9ECF4"), FromHex("#2C3140")),
            ["Line"] = (FromHex("#E1E5F0"), FromHex("#363C4D")),
            ["WindowStroke"] = (FromHex("#CFD5E4"), FromHex("#3A4052")),
            ["SubtleFill"] = (FromHex("#E8ECF6"), FromHex("#2A303E")),
            ["InputBottomIdle"] = (FromHex("#B9C0D4"), FromHex("#4A5268")),
            ["HoverBg"] = (FromHex("#EAECF4"), FromHex("#2C3140")),
            ["ChipBg"] = (FromHex("#F1F3FA"), FromHex("#272B38")),
            ["CalEmptyBg"] = (FromHex("#EAEDF5"), FromHex("#1D212B")),
            ["CalTaskBg"] = (FromHex("#FFFFFF"), FromHex("#2A3040")),
            ["TrackOff"] = (FromHex("#DCE0EC"), FromHex("#3A4050")),
            ["ScrollThumb"] = (FromHex("#C9CFDF"), FromHex("#434A5E")),
            ["TextMain"] = (FromHex("#1F2433"), FromHex("#EEF0F6")),
            ["TextBody"] = (FromHex("#353B50"), FromHex("#C9CDDA")),
            ["TextSub"] = (FromHex("#4D546B"), FromHex("#A6ADBF")),
            ["TextFaint"] = (FromHex("#5E657E"), FromHex("#9BA2B8")),
            ["Accent"] = (blue.Light.Accent, blue.Dark.Accent),
            ["AccentHover"] = (blue.Light.AccentHover, blue.Dark.AccentHover),
            ["AccentPress"] = (blue.Light.AccentPress, blue.Dark.AccentPress),
            ["OnAccent"] = (blue.Light.OnAccent, blue.Dark.OnAccent),
            ["AccentDisabledBg"] = (blue.Light.AccentDisabledBg, blue.Dark.AccentDisabledBg),
            ["AccentDisabledFg"] = (blue.Light.AccentDisabledFg, blue.Dark.AccentDisabledFg),
            ["Danger"] = (FromHex("#C4282E"), FromHex("#FF7579")),
            ["DangerHover"] = (FromHex("#AE2026"), FromHex("#FF8B8E")),
            ["DangerPress"] = (FromHex("#961A1F"), FromHex("#F06065")),
            ["OnDanger"] = (FromHex("#FFFFFF"), FromHex("#111521")),
            ["DangerDisabledBg"] = (FromHex("#F7DFE0"), FromHex("#412B32")),
            ["DangerDisabledFg"] = (FromHex("#8B4246"), FromHex("#E49A9D")),
            ["DangerBg"] = (FromHex("#FFECEC"), FromHex("#3A2730")),
            ["Success"] = (FromHex("#1E7753"), FromHex("#43C896")),
            ["DueChipBg"] = (FromHex("#F1F2F8"), FromHex("#2C3140")),
            ["DueChipFg"] = (FromHex("#585F78"), FromHex("#9EA5B8")),
            ["OverdueBg"] = (FromHex("#FFE9EA"), FromHex("#3B2730")),
            ["OverdueFg"] = (FromHex("#C4282E"), FromHex("#FF8084")),
            ["SubPillBg"] = (FromHex("#EEF7F1"), FromHex("#24332C")),
            ["SubPillFg"] = (FromHex("#1E7753"), FromHex("#43C896")),
            ["HighlightBg"] = (FromHex("#FFE58A"), FromHex("#5C4D14")),
            ["FocusRing"] = (FromHex("#1E2438"), FromHex("#EEF0F6")),
            ["OverlayMask"] = (FromHex("#73161C2E"), FromHex("#99080A10")),
        };
    }

    static Dictionary<string, (Color Light, Color Dark)> CreateInitialColorPalette()
    {
        var blue = ResolveAccentTokenSet(AccentBlue);
        return new Dictionary<string, (Color Light, Color Dark)>
        {
            ["ShadowColor"] = (FromHex("#1A2038"), FromHex("#000000")),
            ["AccentShadowColor"] = (blue.Light.Accent, blue.Dark.Accent),
        };
    }

    /// <summary>当前实际生效的主题（始终为 "light" 或 "dark"）</summary>
    public static string Current { get; private set; } = Light;

    /// <summary>用户请求的主题模式（"light" / "dark" / "system"）</summary>
    public static string RequestedMode { get; private set; } = Light;

    /// <summary>用户请求的强调色预设（"blue" / "system" / "emerald" / "violet" / "amber"）</summary>
    public static string RequestedAccent { get; private set; } = AccentBlue;

    public static bool IsSystemMode => RequestedMode == System;

    public static bool IsSystemAccent => RequestedAccent == AccentSystem;

    public static bool IsDark => Current == Dark;

    public static IReadOnlyCollection<string> Keys => Palette.Keys;

    public static IReadOnlyCollection<string> ColorKeys => ColorPalette.Keys;

    public static event Action<string>? Changed;

    public static bool HasBrush(string key) =>
        Palette.ContainsKey(key) || string.Equals(key, CardBorderBrushKey, StringComparison.Ordinal);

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

    public static Color? DetectSystemAccentColor(RegistryKey? root = null)
    {
        if (SystemAccentOverride != null)
            return SystemAccentOverride();

        try
        {
            root ??= Registry.CurrentUser;
            using var key = root.OpenSubKey(DwmKeyPath, writable: false);
            if (key == null)
                return null;

            // HKCU\Software\Microsoft\Windows\DWM\AccentColor 为 ABGR (COLORREF: 0xAABBGGRR)
            if (TryToUInt32(key.GetValue(DwmAccentColorValueName), out uint abgr))
            {
                byte r = (byte)(abgr & 0xFF);
                byte g = (byte)((abgr >> 8) & 0xFF);
                byte b = (byte)((abgr >> 16) & 0xFF);
                return global::System.Windows.Media.Color.FromRgb(r, g, b);
            }

            // HKCU\Software\Microsoft\Windows\DWM\ColorizationColor 为 ARGB (0xAARRGGBB)
            if (TryToUInt32(key.GetValue(DwmColorizationColorValueName), out uint argb))
            {
                byte r = (byte)((argb >> 16) & 0xFF);
                byte g = (byte)((argb >> 8) & 0xFF);
                byte b = (byte)(argb & 0xFF);
                return global::System.Windows.Media.Color.FromRgb(r, g, b);
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    static bool TryToUInt32(object? raw, out uint value)
    {
        switch (raw)
        {
            case int i:
                value = unchecked((uint)i);
                return true;
            case uint u:
                value = u;
                return true;
            case long l:
                value = unchecked((uint)l);
                return true;
            case ulong ul:
                value = unchecked((uint)ul);
                return true;
            case byte[] bytes when bytes.Length >= 4:
                value = BitConverter.ToUInt32(bytes, 0);
                return true;
            default:
                value = 0;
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

    public static Color GetAccentPreviewColor(string? accent, string? mode = null)
    {
        var normalized = AppSettings.NormalizeAccentColor(accent);
        var tokens = ResolveAccentTokenSet(normalized);
        var effective = mode == null ? Current : ResolveEffectiveTheme(mode);
        return effective == Dark ? tokens.Dark.Accent : tokens.Light.Accent;
    }

    public static Color Color(string key, string? mode = null)
    {
        var effective = mode == null ? Current : ResolveEffectiveTheme(mode);
        var dark = effective == Dark;
        if (Palette.TryGetValue(key, out var c) || ColorPalette.TryGetValue(key, out c))
            return dark ? c.Dark : c.Light;
        if (string.Equals(key, CardBorderBrushKey, StringComparison.Ordinal))
            return dark ? DarkCardBorderTopColor : LightCardBorderColor;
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
        if (!res.Contains("PanelBackdrop")) RegisterSurface(res,dark);
        foreach (var kv in Palette)
        {
            if (!res.Contains(kv.Key))
            {
                var brush = new SolidColorBrush(dark ? kv.Value.Dark : kv.Value.Light);
                brush.Freeze();
                res[kv.Key] = brush;
            }
        }
        if (!res.Contains(CardBorderBrushKey))
        {
            res[CardBorderBrushKey] = CreateCardBorderBrush(dark);
        }
        foreach (var kv in ColorPalette)
        {
            if (!res.Contains(kv.Key))
                res[kv.Key] = dark ? kv.Value.Dark : kv.Value.Light;
        }
    }

    public static void Apply(string mode) =>
        Apply(mode, RequestedAccent);

    public static void Apply(string mode, string? accent)
    {
        var normalizedMode = NormalizeMode(mode);
        var normalizedAccent = AppSettings.NormalizeAccentColor(accent);
        var effective = normalizedMode == System ? DetectSystemTheme() : normalizedMode;
        var accentTokens = ResolveAccentTokenSet(normalizedAccent);
        ApplyCore(normalizedMode, effective, normalizedAccent, accentTokens);
    }

    public static void ApplyAccent(string accent) =>
        Apply(RequestedMode, accent);

    static string NormalizeMode(string? mode) =>
        string.Equals(mode, Dark, StringComparison.OrdinalIgnoreCase)
            ? Dark
            : string.Equals(mode, System, StringComparison.OrdinalIgnoreCase)
                ? System
                : Light;

    /// <summary>
    /// 当处于跟随系统主题（RequestedMode == "system"）或跟随系统强调色（RequestedAccent == "system"）时，
    /// 重新探测系统深浅色与 DWM 强调色；若实际生效配色发生变化则立即重刷全局资源并触发 Changed。
    /// </summary>
    public static bool RefreshSystemThemeIfNeeded()
    {
        if (RequestedMode != System && RequestedAccent != AccentSystem)
            return false;

        var nextEffective = RequestedMode == System ? DetectSystemTheme() : Current;
        var nextAccentTokens = ResolveAccentTokenSet(RequestedAccent);

        bool modeChanged = nextEffective != Current;
        bool accentChanged = RequestedAccent == AccentSystem && !MatchesCurrentAccentPalette(nextAccentTokens);

        if (!modeChanged && !accentChanged)
            return false;

        ApplyCore(RequestedMode, nextEffective, RequestedAccent, nextAccentTokens);
        return true;
    }

    static bool MatchesCurrentAccentPalette(AccentTokenSet tokens)
    {
        return Palette["Accent"] == (tokens.Light.Accent, tokens.Dark.Accent)
            && Palette["AccentHover"] == (tokens.Light.AccentHover, tokens.Dark.AccentHover)
            && Palette["AccentPress"] == (tokens.Light.AccentPress, tokens.Dark.AccentPress)
            && Palette["OnAccent"] == (tokens.Light.OnAccent, tokens.Dark.OnAccent)
            && Palette["AccentDisabledBg"] == (tokens.Light.AccentDisabledBg, tokens.Dark.AccentDisabledBg)
            && Palette["AccentDisabledFg"] == (tokens.Light.AccentDisabledFg, tokens.Dark.AccentDisabledFg);
    }

    static void UpdateAccentPaletteEntries(AccentTokenSet tokens)
    {
        Palette["Accent"] = (tokens.Light.Accent, tokens.Dark.Accent);
        Palette["AccentHover"] = (tokens.Light.AccentHover, tokens.Dark.AccentHover);
        Palette["AccentPress"] = (tokens.Light.AccentPress, tokens.Dark.AccentPress);
        Palette["OnAccent"] = (tokens.Light.OnAccent, tokens.Dark.OnAccent);
        Palette["AccentDisabledBg"] = (tokens.Light.AccentDisabledBg, tokens.Dark.AccentDisabledBg);
        Palette["AccentDisabledFg"] = (tokens.Light.AccentDisabledFg, tokens.Dark.AccentDisabledFg);
        ColorPalette["AccentShadowColor"] = (tokens.Light.Accent, tokens.Dark.Accent);
    }

    static void ApplyCore(string requestedMode, string effectiveMode, string requestedAccent, AccentTokenSet accentTokens)
    {
        RequestedMode = requestedMode;
        RequestedAccent = requestedAccent;
        Current = effectiveMode == Dark ? Dark : Light;
        UpdateAccentPaletteEntries(accentTokens);

        if (Application.Current is { } app)
        {
            var res = app.Resources;
            var dark = Current == Dark;
            RegisterSurface(res,dark);
            foreach (var kv in Palette)
            {
                var target = dark ? kv.Value.Dark : kv.Value.Light;
                var brush = new SolidColorBrush(target);
                brush.Freeze();
                res[kv.Key] = brush;
            }
            res[CardBorderBrushKey] = CreateCardBorderBrush(dark);
            foreach (var kv in ColorPalette)
                res[kv.Key] = dark ? kv.Value.Dark : kv.Value.Light;
        }
        Changed?.Invoke(Current);
    }

    static Brush CreateCardBorderBrush(bool dark)
    {
        if (!dark)
        {
            var solid = new SolidColorBrush(LightCardBorderColor);
            solid.Freeze();
            return solid;
        }

        var grad = new LinearGradientBrush(
            DarkCardBorderTopColor,
            DarkCardBorderBottomColor,
            new Point(0, 0),
            new Point(0, 1));
        grad.Freeze();
        return grad;
    }

    /// <summary>给静态场景（如非元素画刷读取）取当前主题画刷；支持 SolidColorBrush 与 LinearGradientBrush（如 CardBorderBrush）</summary>
    public static Brush Brush(string key)
    {
        if (Application.Current?.TryFindResource(key) is Brush brush)
            return brush;
        if (string.Equals(key, CardBorderBrushKey, StringComparison.Ordinal))
            return CreateCardBorderBrush(Current == Dark);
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

    // ---------- 强调色预设与任意 RGB 自动亮度夹逼（保证全表面 WCAG AA >= 4.5:1） ----------

    static AccentTokenSet ResolveAccentTokenSet(string normalizedAccent)
    {
        var (lightSeed, darkSeed) = normalizedAccent switch
        {
            AccentEmerald => (FromHex("#0F6D4D"), FromHex("#4AD2A0")),
            AccentViolet => (FromHex("#653DC2"), FromHex("#B496FF")),
            AccentAmber => (FromHex("#945400"), FromHex("#F2B441")),
            AccentAurora => (FromHex("#006882"), FromHex("#55D3EF")),
            AccentForest => (FromHex("#406527"), FromHex("#A0D778")),
            AccentGraphite => (FromHex("#414653"), FromHex("#CED2D9")),
            { Length: 7 } hex when hex[0] == '#' => (FromHex(hex), FromHex(hex)),
            AccentSystem => ResolveSystemSeeds(),
            _ => (FromHex("#005FB8"), FromHex("#6CB0FF")),
        };

        return new AccentTokenSet(
            DeriveClampedAccentForLight(lightSeed),
            DeriveClampedAccentForDark(darkSeed));
    }

    static (Color LightSeed, Color DarkSeed) ResolveSystemSeeds()
    {
        if (DetectSystemAccentColor() is { } sys)
            return (sys, sys);
        return (FromHex("#005FB8"), FromHex("#6CB0FF"));
    }

    static AccentTokenPair DeriveClampedAccentForLight(Color seed)
    {
        var (h, rawS, _) = RgbToHsl(seed);
        if (rawS < 0.04)
        {
            h = 220.0;
            rawS = 0.08;
        }
        double s = Math.Min(rawS, 0.96);

        // 浅色最深交互底色 SubtleFill (#E8ECF6, L≈0.8380)：L <= 0.132 保证对全部表面 >= 4.88:1 且对 #FFFFFF OnAccent >= 5.77:1
        double rawLum = RelativeLuminance(seed);
        double targetLum = Math.Clamp(rawLum, 0.062, 0.128);
        Color accent = ColorAtRelativeLuminance(h, s, targetLum);
        double aLum = RelativeLuminance(accent);

        Color hover = ColorAtRelativeLuminance(h, s, Math.Clamp(aLum * 0.76, 0.038, 0.102));
        Color press = ColorAtRelativeLuminance(h, s, Math.Clamp(aLum * 0.55, 0.022, 0.078));

        double disS = Math.Min(s * 0.45, 0.35);
        Color disabledBg = ColorAtRelativeLuminance(h, disS, 0.795);
        Color disabledFg = ColorAtRelativeLuminance(h, disS, 0.105);

        return new AccentTokenPair(accent, hover, press, LightOnAccentColor, disabledBg, disabledFg);
    }

    static AccentTokenPair DeriveClampedAccentForDark(Color seed)
    {
        var (h, rawS, _) = RgbToHsl(seed);
        if (rawS < 0.04)
        {
            h = 220.0;
            rawS = 0.08;
        }
        double s = Math.Min(rawS, 0.88);

        // 深色最亮交互底色 SegCheckedBg (#323848, L≈0.0398)：L >= 0.415 保证对全部表面 >= 5.10:1 且对 #111521 OnAccent >= 7.9:1
        double rawLum = RelativeLuminance(seed);
        double targetLum = Math.Clamp(rawLum, 0.415, 0.650);
        Color accent = ColorAtRelativeLuminance(h, s, targetLum);
        double aLum = RelativeLuminance(accent);

        Color hover = ColorAtRelativeLuminance(h, s, Math.Clamp(aLum + 0.085, 0.490, 0.760));
        Color press = ColorAtRelativeLuminance(h, s, Math.Clamp(aLum - 0.090, 0.305, 0.560));

        double disBgS = Math.Min(s * 0.40, 0.30);
        double disFgS = Math.Min(s * 0.45, 0.38);
        Color disabledBg = ColorAtRelativeLuminance(h, disBgS, 0.033);
        Color disabledFg = ColorAtRelativeLuminance(h, disFgS, 0.435);

        return new AccentTokenPair(accent, hover, press, DarkOnAccentColor, disabledBg, disabledFg);
    }

    /// <summary>
    /// 保持色相 H 与饱和度 S 不变，在 HSL 明度 L ∈ [0,1] 上二分求解达到目标 WCAG 相对亮度 targetLuminance 的 RGB 颜色。
    /// </summary>
    static Color ColorAtRelativeLuminance(double h, double s, double targetLuminance)
    {
        targetLuminance = Math.Clamp(targetLuminance, 0.0, 1.0);
        double lo = 0.0;
        double hi = 1.0;
        for (int i = 0; i < 24; i++)
        {
            double mid = (lo + hi) * 0.5;
            var candidate = HslToRgb(h, s, mid);
            if (RelativeLuminance(candidate) < targetLuminance)
                lo = mid;
            else
                hi = mid;
        }
        return HslToRgb(h, s, (lo + hi) * 0.5);
    }

    static (double H, double S, double L) RgbToHsl(Color c)
    {
        double r = c.R / 255.0;
        double g = c.G / 255.0;
        double b = c.B / 255.0;

        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) * 0.5;
        double d = max - min;

        if (d < 1e-7)
            return (0.0, 0.0, l);

        double s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        double h;
        if (max == r)
            h = ((g - b) / d) + (g < b ? 6.0 : 0.0);
        else if (max == g)
            h = ((b - r) / d) + 2.0;
        else
            h = ((r - g) / d) + 4.0;

        return (h * 60.0, Math.Clamp(s, 0.0, 1.0), Math.Clamp(l, 0.0, 1.0));
    }

    static Color HslToRgb(double h, double s, double l)
    {
        h = ((h % 360.0) + 360.0) % 360.0;
        s = Math.Clamp(s, 0.0, 1.0);
        l = Math.Clamp(l, 0.0, 1.0);

        double c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        double x = c * (1.0 - Math.Abs(((h / 60.0) % 2.0) - 1.0));
        double m = l - c * 0.5;

        double r1, g1, b1;
        if (h < 60.0) (r1, g1, b1) = (c, x, 0.0);
        else if (h < 120.0) (r1, g1, b1) = (x, c, 0.0);
        else if (h < 180.0) (r1, g1, b1) = (0.0, c, x);
        else if (h < 240.0) (r1, g1, b1) = (0.0, x, c);
        else if (h < 300.0) (r1, g1, b1) = (x, 0.0, c);
        else (r1, g1, b1) = (c, 0.0, x);

        byte r = (byte)Math.Clamp((int)Math.Round((r1 + m) * 255.0), 0, 255);
        byte g = (byte)Math.Clamp((int)Math.Round((g1 + m) * 255.0), 0, 255);
        byte b = (byte)Math.Clamp((int)Math.Round((b1 + m) * 255.0), 0, 255);
        return global::System.Windows.Media.Color.FromRgb(r, g, b);
    }

    static Color FromHex(string hex) =>
        (Color)ColorConverter.ConvertFromString(hex);
}

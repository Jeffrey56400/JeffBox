using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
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

    static readonly Dictionary<string, (Color Light, Color Dark)> Palette = new()
    {
        ["Bg"] = (FromHex("#F4F5F8"), FromHex("#171A22")),
        ["Card"] = (FromHex("#FFFFFF"), FromHex("#222633")),
        ["SegCheckedBg"] = (FromHex("#FFFFFF"), FromHex("#323848")),
        ["Surface2"] = (FromHex("#F3F4FA"), FromHex("#2A2F3C")),
        ["Pill"] = (FromHex("#ECEEF5"), FromHex("#2C3140")),
        ["Line"] = (FromHex("#E6E8F1"), FromHex("#383E4E")),
        ["HoverBg"] = (FromHex("#EAECF4"), FromHex("#2C3140")),
        ["ChipBg"] = (FromHex("#F1F3FA"), FromHex("#2C3140")),
        ["TrackOff"] = (FromHex("#DCE0EC"), FromHex("#3A4050")),
        ["ScrollThumb"] = (FromHex("#D4D8E6"), FromHex("#3E4456")),
        ["TextMain"] = (FromHex("#262B3B"), FromHex("#EEF0F6")),
        ["TextBody"] = (FromHex("#3A3F55"), FromHex("#C9CDDA")),
        ["TextSub"] = (FromHex("#8B90A6"), FromHex("#8F96AB")),
        ["TextFaint"] = (FromHex("#A2A7BC"), FromHex("#6A7186")),
        ["Accent"] = (FromHex("#5B7CFF"), FromHex("#7B95FF")),
        ["AccentHover"] = (FromHex("#4968F2"), FromHex("#6B87F5")),
        ["AccentPress"] = (FromHex("#3D5AE0"), FromHex("#5A78E8")),
        ["Danger"] = (FromHex("#FF5A5F"), FromHex("#FF6B6F")),
        ["DangerBg"] = (FromHex("#FFECEC"), FromHex("#3A2730")),
        ["DueChipBg"] = (FromHex("#F1F2F8"), FromHex("#2C3140")),
        ["DueChipFg"] = (FromHex("#6A7089"), FromHex("#9BA1B5")),
        ["OverdueBg"] = (FromHex("#FFE9EA"), FromHex("#3B2730")),
        ["OverdueFg"] = (FromHex("#E5484D"), FromHex("#FF7B7F")),
        ["SubPillBg"] = (FromHex("#EEF7F1"), FromHex("#24332C")),
        ["SubPillFg"] = (FromHex("#3DA97B"), FromHex("#43C896")),
        ["HighlightBg"] = (FromHex("#FFE58A"), FromHex("#6B5A18")),
    };

    public static string Current { get; private set; } = Light;

    public static IReadOnlyCollection<string> Keys => Palette.Keys;

    public static event Action<string>? Changed;

    public static bool HasBrush(string key) => Palette.ContainsKey(key);

    public static Color Color(string key, string? mode = null)
    {
        var dark = (mode ?? Current) == Dark;
        return Palette.TryGetValue(key, out var c)
            ? (dark ? c.Dark : c.Light)
            : Colors.Gray;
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
    }

    public static void Apply(string mode)
    {
        Current = mode == Dark ? Dark : Light;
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

using System.Windows;
using System.Windows.Media;

namespace TodoApp.Services;

public sealed record SurfacePreferences
{
    internal static readonly SurfacePreferences Default = new();
    internal static readonly string[] Tones = ["classic", "mist", "grove", "sand", "ink"];
    public string Tone { get; init; } = "classic";
    public int Radius { get; init; } = 9;
    public int Spacing { get; init; } = 8;
    public int Opacity { get; init; } = 100;
    public bool Animations { get; init; } = true;

    internal SurfacePreferences Normalize()
    {
        if (Tones.Contains(Tone) && Radius is >= 0 and <= 16 && Spacing is >= 4 and <= 12 && Opacity is >= 84 and <= 100)
            return this;
        return this with
        {
            Tone = Tones.Contains(Tone) ? Tone : "classic",
            Radius = Math.Clamp(Radius, 0, 16),
            Spacing = Math.Clamp(Spacing, 4, 12),
            Opacity = Math.Clamp(Opacity, 84, 100)
        };
    }
}

public static partial class Theme
{
    internal static SurfacePreferences Surface { get; private set; } = SurfacePreferences.Default;
    static readonly Lazy<Dictionary<string, (Color Light, Color Dark)>> Original = new(CreateInitialPalette);
    static readonly string[] TintedKeys = ["ShellBg","Bg","Card","SegCheckedBg","Surface2","Pill","Line","WindowStroke",
        "SubtleFill","HoverBg","ChipBg","CalTaskBg","CalEmptyBg","TrackOff","ScrollThumb","InputBottomIdle"];

    internal static void ApplyAppearance(AppearancePreferences appearance, bool lowPower, string mode, string accent)
    {
        var selected = appearance.Style;
        bool accessible = SystemParameters.HighContrast;
        if (accessible) selected = selected with { Tone = "classic" };
        if (lowPower || accessible) selected = selected with { Opacity = 100, Animations = false };
        if (Surface == selected && RequestedMode == mode && RequestedAccent == accent &&
            Application.Current?.TryFindResource("PanelBackdrop") != null) return;
        if (Surface.Tone != selected.Tone)
        {
            var (light, dark) = selected.Tone switch
            {
                "mist" => ("#CDDEFF", "#0A2450"),
                "grove" => ("#CAE9DC", "#0A352E"),
                "sand" => ("#FFE1BE", "#47291D"),
                "ink" => ("#E5E6EA", "#000000"),
                _ => ("#FFFFFF", "#000000")
            };
            var tintA = FromHex(light);
            var tintB = FromHex(dark);
            foreach (var key in TintedKeys)
            {
                var original = Original.Value[key];
                int amount = key switch { "ShellBg" => 43, "Card" or "CalTaskBg" => 10, "Bg" => 22, _ => 18 };
                Palette[key] = selected.Tone == "classic" ? original :
                    (BlendSurface(original.Light, tintA, amount), BlendSurface(original.Dark, tintB, amount));
            }
        }
        Surface = selected;
        Apply(mode, accent);
    }

    static Color BlendSurface(Color a, Color b, int weight)
    {
        byte Blend(byte from, byte to) => (byte)((from * (100 - weight) + to * weight + 50) / 100);
        return global::System.Windows.Media.Color.FromRgb(Blend(a.R, b.R), Blend(a.G, b.G), Blend(a.B, b.B));
    }

    internal static double Radius(int standard) =>
        Math.Round(standard * Surface.Radius / 9d, MidpointRounding.AwayFromZero);

    static void RegisterSurface(ResourceDictionary resources, bool dark)
    {
        foreach (var size in new[] { 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 16 })
            resources["Shape" + size] = new CornerRadius(Radius(size));
        resources["ToolFrameCorners"] = new CornerRadius(Radius(10), Radius(10), 0, 0);
        resources["ToolControlGap"] = new Thickness(0, 0, Surface.Spacing, Surface.Spacing);
        resources["ToolGroupGap"] = new Thickness(0, 0, Surface.Spacing, Surface.Spacing + 3);
        var fill = Palette["Bg"];
        var background = new SolidColorBrush(dark ? fill.Dark : fill.Light) { Opacity = Surface.Opacity / 100d };
        background.Freeze();
        resources["PanelBackdrop"] = background;
    }
}

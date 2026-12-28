namespace TodoApp.Services;

public sealed record AppearancePreferences
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SurfacePreferences? Surface { get; init; }
    internal SurfacePreferences Style => (Surface ?? SurfacePreferences.Default).Normalize();
    public int IconSize { get; init; } = 36;
    public int IconGap { get; init; } = 5;
    public bool DenseGrid { get; init; }
    public bool SimpleTasks { get; init; }
    public bool MinimalLauncher { get; init; }
    public bool Scenery { get; init; } = true;
    public bool Adaptive { get; init; } = true;
    public int ReadingWidth { get; init; } = 820;
    public int ParagraphGap { get; init; }
    public string Paper { get; init; } = "theme";

    internal AppearancePreferences Normalize() => this with
    {
        Surface = Style == SurfacePreferences.Default ? null : Style,
        IconSize = Math.Clamp(IconSize, 28, 52),
        IconGap = Math.Clamp(IconGap, 0, 15),
        ReadingWidth = Math.Clamp(ReadingWidth, 440, 1080),
        ParagraphGap = Math.Clamp(ParagraphGap, 0, 24),
        Paper = Paper is "warm" or "sage" ? Paper : "theme"
    };

    internal int ColumnWidth => (DenseGrid ? 90 : 106) + IconGap - 5 + Math.Max(0,IconSize-40);
    internal int TileHeight => (DenseGrid ? 91 : 100) + IconSize - 36;
    internal int Top => DenseGrid ? 9 : 17;

    internal void ApplyPaper(System.Windows.Controls.Control page, bool reading)
    {
        if (!reading || Paper == "theme" || System.Windows.SystemParameters.HighContrast)
        {
            page.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty,"Card");
            page.Resources.Remove("TextBody");
            page.Resources.Remove("TextMain");
            page.Resources.Remove("TextSub");
            return;
        }
        bool warm = Paper == "warm", dark = Theme.IsDark;
        static System.Windows.Media.SolidColorBrush Brush(string color)
        {
            var brush = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }
        page.Background = Brush(warm ? dark ? "#29251F" : "#FAF2DE" : dark ? "#1D2A26" : "#E9F2E9");
        page.Resources["TextBody"] = Brush(warm ? dark ? "#E3D6BF" : "#514536" : dark ? "#D4E4DA" : "#30493E");
        page.Resources["TextMain"] = Brush(warm ? dark ? "#F2E6D2" : "#342C23" : dark ? "#ECF6F0" : "#1D332B");
        page.Resources["TextSub"] = Brush(warm ? dark ? "#C6B89E" : "#675640" : dark ? "#ADC6B9" : "#4B6458");
    }
}

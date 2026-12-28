using System.Windows;
using System.Windows.Controls;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class AppearanceWindow : ToolWindowBase
{
    readonly MainWindow _host;
    readonly AppSettings _settings;
    bool _saved;
    bool _ready;
    static readonly string[] Modes = [Theme.Light, Theme.Dark, Theme.System];
    static readonly string[] Papers = ["theme","warm","sage"];

    internal AppearanceWindow(MainWindow host)
    {
        _host = host;
        _settings = AppSettings.Current;
        InitializeComponent();
        ModeBox.ItemsSource = new[] { Loc.Get("ThemeLight"),Loc.Get("ThemeDark"),Loc.Get("Shell.ThemeSystem") };
        AccentBox.ItemsSource = new[] { "Shell.AccentBlue","Shell.AccentSystem","Shell.AccentEmerald","Shell.AccentViolet",
            "Shell.AccentAmber","Style.Aurora","Style.Forest","Style.Graphite","Style.Color" }.Select(Loc.Get).ToArray();
        PaperBox.ItemsSource = new[] { Loc.Get("Look.Default"),Loc.Get("Look.Warm"),Loc.Get("Look.Sage") };
        ToneBox.ItemsSource = new[]{"Look.Classic","Look.Mist","Look.Grove","Look.Sand","Look.Ink"}.Select(Loc.Get).ToArray();
        Read(_settings.Appearance, _settings.Theme, _settings.AccentColor);
        Closed += (_,_) =>
        {
            if (_saved) return;
            Theme.ApplyAppearance(_settings.Appearance,_settings.LowPowerMode,_settings.Theme,_settings.AccentColor);
            _host.PreviewAppearance(_settings.Appearance);
        };
    }

    void Surface_Changed(object sender, SizeChangedEventArgs e)
    {
        if (Sample == null) return;
        bool narrow = e.NewSize.Width < 616;
        SmallPreview.Visibility=narrow && ActualHeight>=440 ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumn(Sample,narrow ? 0 : 1);
        Grid.SetRow(Sample,narrow ? 1 : 0);
        Sample.Width = narrow ? double.NaN : Math.Min(325,e.NewSize.Width * .46);
        Sample.Margin = narrow ? new Thickness(0,14,0,0) : new Thickness(22,0,0,0);
    }

    static void SetValues(ComboBox box,int current,params int[] options)
    {
        box.ItemsSource = options.Append(current).Distinct().Order().ToArray();
        box.SelectedItem = current;
    }

    void Read(AppearancePreferences p, string mode, string accent)
    {
        _ready = false;
        ModeBox.SelectedIndex = Math.Max(0,Array.IndexOf(Modes,mode));
        int i = Theme.AccentPresets.ToList().IndexOf(accent);
        AccentBox.SelectedIndex = i < 0 ? Theme.AccentPresets.Count : i;
        Hex.Text = accent.StartsWith('#') ? accent : Theme.GetAccentPreviewColor(accent,mode).ToString().Remove(1,2);
        SetValues(IconBox,p.IconSize,28,32,36,40,44,48,52);
        SetValues(GapBox,p.IconGap,0,3,5,8,12,15);
        var style=p.Style;
        ToneBox.SelectedIndex=Array.IndexOf(SurfacePreferences.Tones,style.Tone);
        SetValues(ShapeBox,style.Radius,0,4,7,9,12,16);
        SetValues(SpaceBox,style.Spacing,4,6,8,10,12);
        SetValues(AlphaBox,style.Opacity,84,88,92,96,100);
        MotionToggle.IsChecked=style.Animations;
        Dense.IsChecked = p.DenseGrid;
        SimpleTasks.IsChecked = p.SimpleTasks;
        MinimalLauncher.IsChecked = p.MinimalLauncher;
        Mountains.IsChecked = p.Scenery;
        AutoFit.IsChecked = p.Adaptive;
        SetValues(ColumnBox,p.ReadingWidth,440,520,640,720,820,940,1080);
        SetValues(ParagraphBox,p.ParagraphGap,0,4,8,12,16,20,24);
        PaperBox.SelectedIndex = Math.Max(0,Array.IndexOf(Papers,p.Paper));
        _ready = true;
        Preview();
    }

    AppearancePreferences Suggested => new()
    {
        Surface=new SurfacePreferences
        {
            Tone=SurfacePreferences.Tones[ToneBox.SelectedIndex],
            Radius=(int)ShapeBox.SelectedItem, Spacing=(int)SpaceBox.SelectedItem,
            Opacity=(int)AlphaBox.SelectedItem, Animations=MotionToggle.IsChecked==true
        },
        IconSize = (int)IconBox.SelectedItem, IconGap = (int)GapBox.SelectedItem,
        SimpleTasks = SimpleTasks.IsChecked == true, MinimalLauncher = MinimalLauncher.IsChecked == true,
        Adaptive = AutoFit.IsChecked == true, Scenery = Mountains.IsChecked == true,
        DenseGrid = Dense.IsChecked == true, ParagraphGap = (int)ParagraphBox.SelectedItem,
        ReadingWidth = (int)ColumnBox.SelectedItem, Paper = Papers[PaperBox.SelectedIndex]
    };

    string SelectedMode => Modes[ModeBox.SelectedIndex];
    string SelectedAccent => AccentBox.SelectedIndex == Theme.AccentPresets.Count
        ? AppSettings.NormalizeAccentColor(Hex.Text) : Theme.AccentPresets[AccentBox.SelectedIndex];

    void Preference_Changed(object sender, SelectionChangedEventArgs e) => Preview();
    void Density_Click(object sender, RoutedEventArgs e) => Preview();
    void Reset_Click(object sender, RoutedEventArgs e) => Read(new(),_settings.Theme,_settings.AccentColor);
    void Hex_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_ready) return;
        AccentBox.SelectedIndex = Theme.AccentPresets.Count;
        Preview();
    }

    void Preview()
    {
        if (!_ready) return;
        bool custom = AccentBox.SelectedIndex == Theme.AccentPresets.Count;
        CustomColor.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        if (!custom)
        {
            _ready = false;
            Hex.Text = Theme.GetAccentPreviewColor(SelectedAccent,SelectedMode).ToString().Remove(1,2);
            _ready = true;
        }
        SaveLook.IsEnabled = !custom || SelectedAccent.StartsWith('#');
        Message.Text = SaveLook.IsEnabled ? "" : Loc.Get("Style.Invalid");
        if (!SaveLook.IsEnabled) return;
        var p = Suggested;
        SmallScenery.Visibility=SampleScenery.Visibility = p.Scenery && !_settings.LowPowerMode && !SystemParameters.HighContrast
            ? Visibility.Visible : Visibility.Collapsed;
        Theme.ApplyAppearance(p,_settings.LowPowerMode,SelectedMode,SelectedAccent);
        _host.PreviewAppearance(p);
        Resources["SampleSize"] = (double)p.IconSize;
        Resources["SampleGap"] = new Thickness(5 + p.IconGap/2, p.DenseGrid ? 3 : 11, 5 + p.IconGap/2,p.DenseGrid ? 3 : 11);
        SampleParagraphs.MaxWidth = p.ReadingWidth / 4d;
        NextParagraph.Margin = new Thickness(0,6 + p.ParagraphGap,0,0);
        p.ApplyPaper(PaperSample,true);
    }

    void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (!SaveLook.IsEnabled) return;
        var old = (_settings.Theme, _settings.AccentColor, _settings.Appearance);
        _settings.Appearance = Suggested.Normalize();
        _settings.Theme = SelectedMode;
        _settings.AccentColor = SelectedAccent;
        if (!_settings.TrySave().Success)
        {
            (_settings.Theme,_settings.AccentColor,_settings.Appearance) = old;
            Message.Text = Loc.Get("Lists.NoChanges");
            return;
        }
        _saved = true;
        Close();
    }
}

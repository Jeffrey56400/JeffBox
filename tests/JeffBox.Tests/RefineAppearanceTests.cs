using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class RefineAppearanceTests
{
    [Fact]
    public void DefaultsKeepTheLegacyPreferenceShape()
    {
        Assert.Null(new AppearancePreferences { Surface = new() }.Normalize().Surface);
        var normalized = new SurfacePreferences { Tone = "unknown", Opacity = 0, Spacing = 120, Radius = -1 }.Normalize();
        Assert.Equal("classic", normalized.Tone);
        Assert.Equal(84, normalized.Opacity);
        Assert.Equal(12, normalized.Spacing);
        Assert.Equal(0, normalized.Radius);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancelOrPersistALiveSurface(bool save)
    {
        using var sb = new SandboxScope();
        new AppSettings { FirstRunGuideShown = true, Language = "zh" }.Save();
        TestWindow.With((host, _) =>
        {
            var settings = host.ToolSettings;
            var previous = settings.Appearance;
            var mode = settings.Theme;
            var accent = settings.AccentColor;
            var dialog = new AppearanceWindow(host) { Opacity = 0, ShowActivated = false };
            try
            {
                dialog.Show();
                dialog.ModeBox.SelectedIndex = 1;
                dialog.ToneBox.SelectedIndex = 2;
                dialog.ShapeBox.SelectedItem = 4;
                dialog.SpaceBox.SelectedItem = 6;
                dialog.AlphaBox.SelectedItem = 92;
                WpfStaHost.Pump();
                Assert.Same(previous, settings.Appearance);
                Assert.Equal(4, Theme.Surface.Radius);
                Assert.Equal(6, Theme.Surface.Spacing);
                Assert.Equal(new CornerRadius(4), Application.Current.FindResource("Shape9"));
                if (!SystemParameters.HighContrast)
                {
                    Assert.Equal("grove", Theme.Surface.Tone);
                    Assert.Equal(.92, Theme.Brush("PanelBackdrop").Opacity, 3);
                }
                if (save) dialog.SaveLook.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else dialog.Close();
                WpfStaHost.Pump();
                Assert.Equal(save ? 4 : 9, Theme.Surface.Radius);
                var disk = AppSettings.Load().Appearance;
                Assert.Equal(save ? "grove" : "classic", disk.Style.Tone);
                Assert.Equal(save ? 6 : 8, disk.Style.Spacing);
            }
            finally
            {
                if (dialog.IsVisible) dialog.Close();
                Theme.ApplyAppearance(previous, false, mode, accent);
            }
        });
    }

    [Fact]
    public void AllToneCombinationsKeepContrastAndRespectPowerMode()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var settings = host.ToolSettings;
            var original = settings.Appearance;
            try
            {
                foreach (string mode in new[] { Theme.Light, Theme.Dark })
                    foreach (string tone in SurfacePreferences.Tones)
                    {
                        var appearance = new AppearancePreferences { Surface = new() { Tone = tone, Opacity = 88 } };
                        Theme.ApplyAppearance(appearance, false, mode, Theme.AccentBlue);
                        foreach (var key in new[] { "Bg", "Card", "Surface2", "Pill" })
                        {
                            var bg = Theme.Color(key);
                            Assert.True(Theme.ContrastRatio(Theme.Color("TextBody"), bg) >= 4.5, key + " " + tone + " body");
                            Assert.True(Theme.ContrastRatio(Theme.Color("TextSub"), bg) >= 4.5, key + " " + tone + " secondary");
                            Assert.True(Theme.ContrastRatio(Theme.Color("Accent"), bg) >= 4.5, key + " " + tone + " accent");
                        }
                        Theme.ApplyAppearance(appearance, true, mode, Theme.AccentBlue);
                        Assert.False(Motion.Enabled);
                        Assert.Equal(1, Theme.Brush("PanelBackdrop").Opacity);
                    }
                Theme.ApplyAppearance(new() { Surface = new() { Animations = false } }, false, Theme.Dark, Theme.AccentBlue);
                Assert.False(Motion.Enabled);
            }
            finally { Theme.ApplyAppearance(original, settings.LowPowerMode, settings.Theme, settings.AccentColor); }
        });
    }
}

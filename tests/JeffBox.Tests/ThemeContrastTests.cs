using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shell;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Point = System.Windows.Point;

namespace JeffBox.Tests;

public class ThemeContrastTests
{
    public static IEnumerable<object[]> ThemeModes()
    {
        yield return new object[] { Theme.Light };
        yield return new object[] { Theme.Dark };
    }

    static double PairContrast(string fgKey, string bgKey, string mode) =>
        Theme.ContrastRatio(Theme.Color(fgKey, mode), Theme.Color(bgKey, mode));

    [Theory]
    [MemberData(nameof(ThemeModes))]
    public void TextAndSurfacePairs_MeetWcagAaContrast(string mode)
    {
        var surfaces = new[] { "ShellBg", "Bg", "Card", "Surface2", "Pill", "HoverBg", "SubtleFill", "CalTaskBg", "CalEmptyBg" };
        var textKeys = new[] { "TextMain", "TextBody", "TextSub", "TextFaint" };

        foreach (var fg in textKeys)
        {
            foreach (var bg in surfaces)
            {
                var ratio = PairContrast(fg, bg, mode);
                Assert.True(ratio >= 4.5,
                    $"[{mode}] {fg} on {bg} contrast {ratio:F2}:1 < 4.50:1");
            }
        }

        Assert.True(PairContrast("TextMain", "SegCheckedBg", mode) >= 4.5);
        Assert.True(PairContrast("TextMain", "HighlightBg", mode) >= 4.5);
        Assert.True(PairContrast("TextBody", "HighlightBg", mode) >= 4.5);
    }

    [Theory]
    [MemberData(nameof(ThemeModes))]
    public void AccentDangerDisabledAndChips_MeetContrastThresholds(string mode)
    {
        // Primary & danger buttons: OnAccent / OnDanger on normal, hover, press
        Assert.True(PairContrast("OnAccent", "Accent", mode) >= 4.5);
        Assert.True(PairContrast("OnAccent", "AccentHover", mode) >= 4.5);
        Assert.True(PairContrast("OnAccent", "AccentPress", mode) >= 4.5);
        Assert.True(PairContrast("OnDanger", "Danger", mode) >= 4.5);
        Assert.True(PairContrast("OnDanger", "DangerHover", mode) >= 4.5);
        Assert.True(PairContrast("OnDanger", "DangerPress", mode) >= 4.5);

        // Disabled button states: readable foreground on theme-adapted disabled background
        Assert.True(PairContrast("AccentDisabledFg", "AccentDisabledBg", mode) >= 4.5);
        Assert.True(PairContrast("DangerDisabledFg", "DangerDisabledBg", mode) >= 4.5);

        // Accent & Danger used as text/icons on interactive surfaces
        foreach (var bg in new[] { "Bg", "Card", "Surface2", "Pill", "HoverBg", "ChipBg", "SegCheckedBg", "CalTaskBg", "CalEmptyBg" })
        {
            Assert.True(PairContrast("Accent", bg, mode) >= 4.5,
                $"[{mode}] Accent on {bg} contrast {PairContrast("Accent", bg, mode):F2}:1 < 4.50:1");
        }
        foreach (var bg in new[] { "Bg", "Card", "DangerBg", "HoverBg", "CalTaskBg", "CalEmptyBg" })
        {
            Assert.True(PairContrast("Danger", bg, mode) >= 4.5,
                $"[{mode}] Danger on {bg} contrast {PairContrast("Danger", bg, mode):F2}:1 < 4.50:1");
        }

        // Status chips & FocusRing
        Assert.True(PairContrast("Success", "Bg", mode) >= 4.5);
        Assert.True(PairContrast("Success", "Card", mode) >= 4.5);
        Assert.True(PairContrast("Success", "Surface2", mode) >= 4.5);
        Assert.True(PairContrast("DueChipFg", "DueChipBg", mode) >= 4.5);
        Assert.True(PairContrast("OverdueFg", "OverdueBg", mode) >= 4.5);
        Assert.True(PairContrast("SubPillFg", "SubPillBg", mode) >= 4.5);
        Assert.True(PairContrast("FocusRing", "Bg", mode) >= 4.5);
        Assert.True(PairContrast("FocusRing", "Card", mode) >= 4.5);
        Assert.True(PairContrast("FocusRing", "Pill", mode) >= 4.5);
    }

    [Theory]
    [MemberData(nameof(ThemeModes))]
    public void CalendarTaskCells_AreVisuallyBrighterThanEmptyCells(string mode)
    {
        var taskLum = Theme.RelativeLuminance(Theme.Color("CalTaskBg", mode));
        var emptyLum = Theme.RelativeLuminance(Theme.Color("CalEmptyBg", mode));
        Assert.True(taskLum > emptyLum,
            $"[{mode}] CalTaskBg luminance ({taskLum:F4}) must exceed CalEmptyBg ({emptyLum:F4})");
    }

    [Fact]
    public void ColorResources_UpdateOnThemeApply_IncludingDropShadowEffect()
    {
        WpfStaHost.Run(() =>
        {
            var prev = Theme.Current;
            var win = new Window { Width = 300, Height = 200, ShowActivated = false, Content = new Grid() };
            try
            {
                Theme.Apply(Theme.Light);
                foreach (var key in Theme.ColorKeys)
                    Assert.IsType<Color>(Application.Current.Resources[key]);

                var bd = new Border();
                var fx = new DropShadowEffect();
                bd.Effect = fx;
                ((Grid)win.Content).Children.Add(bd);
                bd.Resources["ShadowRef"] = Application.Current.Resources["ShadowColor"];
                win.Show();
                WpfStaHost.Pump();

                // Verify XAML DynamicResource on DropShadowEffect updates when theme switches
                var xaml = """
                    <Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                        <Border.Effect>
                            <DropShadowEffect BlurRadius="12" Color="{DynamicResource ShadowColor}" />
                        </Border.Effect>
                    </Border>
                    """;
                var parsed = (Border)System.Windows.Markup.XamlReader.Parse(xaml);
                ((Grid)win.Content).Children.Add(parsed);
                WpfStaHost.Pump();

                var shadow = Assert.IsType<DropShadowEffect>(parsed.Effect);
                Assert.Equal(Theme.Color("ShadowColor", Theme.Light), shadow.Color);

                Theme.Apply(Theme.Dark);
                WpfStaHost.Pump();
                Assert.Equal(Theme.Color("ShadowColor", Theme.Dark), shadow.Color);
                Assert.Equal(Theme.Color("ShadowColor", Theme.Dark), Assert.IsType<Color>(Application.Current.Resources["ShadowColor"]));
            }
            finally
            {
                Theme.Apply(prev);
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public void Styles_GhostBtnAndSegButton_AreFocusableWithFocusVisualStyle()
    {
        WpfStaHost.Run(() =>
        {
            var ghost = new Button { Style = (Style)Application.Current.FindResource("GhostBtn"), Content = "Cancel" };
            var seg = new RadioButton { Style = (Style)Application.Current.FindResource("SegButton"), Content = "Tab1" };
            var add = new Button { Style = (Style)Application.Current.FindResource("AddBtn"), Content = "Add" };
            var danger = new Button { Style = (Style)Application.Current.FindResource("DangerBtn"), Content = "Del" };

            Assert.True(ghost.Focusable);
            Assert.NotNull(ghost.FocusVisualStyle);
            Assert.True(seg.Focusable);
            Assert.NotNull(seg.FocusVisualStyle);
            Assert.NotNull(add.FocusVisualStyle);
            Assert.NotNull(danger.FocusVisualStyle);
        });
    }

    [Fact]
    public void ThemeDialog_TabCyclesInsideDialog_CancelDiscardReachable_AndRestoresHiddenOwner()
    {
        WpfStaHost.Run(() =>
        {
            var prevMain = Application.Current.MainWindow;
            var prevEnsure = ThemeDialog.EnsureOwnerVisible;
            var root = new Grid();
            var behindBtn = new Button { Content = "Behind", Width = 80, Height = 30 };
            root.Children.Add(behindBtn);
            var win = new Window
            {
                Width = 480,
                Height = 360,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
                Content = root,
            };
            Application.Current.MainWindow = win;
            try
            {
                ThemeDialog.EnsureOwnerVisible = () =>
                {
                    if (!win.IsVisible) win.Show();
                    if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
                };

                // Hidden window becomes visible when ConfirmSaveAsync is called
                var task = ThemeDialog.ConfirmSaveAsync("Save changes?");
                WpfStaHost.Pump();

                Assert.True(win.IsVisible);
                Assert.Equal(WindowState.Normal, win.WindowState);
                Assert.True(ThemeDialog.IsOpen);

                // Overlay must cycle Tab internally without escaping to behindBtn
                var overlay = root.Children.OfType<Grid>().Last();
                Assert.Equal(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation(overlay));

                var dlgButtons = FindVisualChildren<Button>(overlay).ToList();
                Assert.Equal(3, dlgButtons.Count); // cancel, discard, save
                foreach (var btn in dlgButtons)
                {
                    Assert.True(btn.Focusable);
                    Assert.NotNull(btn.FocusVisualStyle);
                }

                // Focus starts on save; moving Tab forward cycles inside overlay and never lands on behindBtn
                var focused = new HashSet<Button>();
                for (int i = 0; i < 4; i++)
                {
                    var cur = Keyboard.FocusedElement as Button;
                    Assert.NotNull(cur);
                    Assert.NotSame(behindBtn, cur);
                    Assert.Contains(cur!, dlgButtons);
                    focused.Add(cur!);
                    cur!.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                    WpfStaHost.Pump();
                }
                Assert.Equal(3, focused.Count);

                // Activate the "DontSave" button (false result)
                var dontSaveBtn = dlgButtons.First(b => Equals(b.Content, Loc.Get("DontSave")));
                dontSaveBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                Assert.True(task.IsCompletedSuccessfully);
                Assert.False(task.Result);
            }
            finally
            {
                while (ThemeDialog.TryHandleEscape()) { }
                ThemeDialog.EnsureOwnerVisible = prevEnsure;
                Application.Current.MainWindow = prevMain;
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public void HotkeyBox_RegisteredStatus_TracksThemeSuccessBrush()
    {
        WpfStaHost.Run(() =>
        {
            var prev = Theme.Current;
            var win = new Window { Width = 360, Height = 200, ShowActivated = false, Content = new Grid() };
            try
            {
                Theme.Apply(Theme.Light);
                var hb = new HotkeyBox();
                ((Grid)win.Content).Children.Add(hb);
                win.Show();
                hb.SetHotkey("Ctrl+Alt+T", registered: true);
                WpfStaHost.Pump();

                var statusTb = (TextBlock)hb.FindName("StatusText");
                Assert.Equal(Theme.Color("Success", Theme.Light), ((SolidColorBrush)statusTb.Foreground).Color);

                Theme.Apply(Theme.Dark);
                WpfStaHost.Pump();
                Assert.Equal(Theme.Color("Success", Theme.Dark), ((SolidColorBrush)statusTb.Foreground).Color);
            }
            finally
            {
                Theme.Apply(prev);
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public void DateField_ButtonsAreFocusable_ShadowTracksTheme_AndEscClosesPopup()
    {
        WpfStaHost.Run(() =>
        {
            var prev = Theme.Current;
            var prevLang = Loc.Lang;
            Loc.Init("zh");
            var win = new Window { Width = 420, Height = 360, ShowActivated = false, Content = new Grid() };
            try
            {
                Theme.Apply(Theme.Light);
                var df = new DateField();
                ((Grid)win.Content).Children.Add(df);
                win.Show();
                WpfStaHost.Pump();

                var field = (Button)df.FindName("Field");
                var prevBtn = (Button)df.FindName("PrevBtn");
                var titleBtn = (Button)df.FindName("TitleBtn");
                var nextBtn = (Button)df.FindName("NextBtn");
                var popup = (System.Windows.Controls.Primitives.Popup)df.FindName("CalPopup");

                Assert.True(field.Focusable);
                Assert.True(prevBtn.Focusable);
                Assert.True(titleBtn.Focusable);
                Assert.True(nextBtn.Focusable);

                var popupBorder = (Border)popup.Child;
                var shadow = Assert.IsType<DropShadowEffect>(popupBorder.Effect);
                Assert.Equal(Theme.Color("ShadowColor", Theme.Light), shadow.Color);

                Theme.Apply(Theme.Dark);
                WpfStaHost.Pump();
                Assert.Equal(Theme.Color("ShadowColor", Theme.Dark), shadow.Color);

                // Open popup, verify day buttons are focusable, then Esc closes popup and returns focus to Field
                field.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                Assert.True(popup.IsOpen);

                var daysGrid = (System.Windows.Controls.Primitives.UniformGrid)df.FindName("Days");
                var dayBtn = daysGrid.Children.OfType<Button>().First();
                Assert.True(dayBtn.Focusable);

                var escArgs = new KeyEventArgs(
                    Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(field)!,
                    0,
                    Key.Escape)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent,
                };
                field.RaiseEvent(escArgs);
                WpfStaHost.Pump();
                Assert.False(popup.IsOpen);
                Assert.True(escArgs.Handled);
            }
            finally
            {
                Loc.Init(prevLang);
                Theme.Apply(prev);
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public void AllAccentPresets_AndAdversarialSystemAccents_MeetWcagAaInLightAndDark()
    {
        var prevMode = Theme.RequestedMode;
        var prevAccent = Theme.RequestedAccent;
        var prevSysAccent = Theme.SystemAccentOverride;
        var surfaces = new[]
        {
            "ShellBg", "Bg", "Card", "Surface2", "Pill", "HoverBg",
            "SubtleFill", "ChipBg", "SegCheckedBg", "CalTaskBg", "CalEmptyBg",
        };

        try
        {
            Assert.Equal(5, Theme.AccentPresets.Count);
            Assert.Contains(Theme.AccentBlue, Theme.AccentPresets);
            Assert.Contains(Theme.AccentSystem, Theme.AccentPresets);
            Assert.Contains(Theme.AccentEmerald, Theme.AccentPresets);
            Assert.Contains(Theme.AccentViolet, Theme.AccentPresets);
            Assert.Contains(Theme.AccentAmber, Theme.AccentPresets);

            void AssertCurrentAccentMeetsWcag(string label)
            {
                foreach (var mode in new[] { Theme.Light, Theme.Dark })
                {
                    Assert.True(PairContrast("OnAccent", "Accent", mode) >= 4.5,
                        $"[{label}/{mode}] OnAccent on Accent contrast {PairContrast("OnAccent", "Accent", mode):F2}:1 < 4.50:1");
                    Assert.True(PairContrast("OnAccent", "AccentHover", mode) >= 4.5,
                        $"[{label}/{mode}] OnAccent on AccentHover contrast {PairContrast("OnAccent", "AccentHover", mode):F2}:1 < 4.50:1");
                    Assert.True(PairContrast("OnAccent", "AccentPress", mode) >= 4.5,
                        $"[{label}/{mode}] OnAccent on AccentPress contrast {PairContrast("OnAccent", "AccentPress", mode):F2}:1 < 4.50:1");
                    Assert.True(PairContrast("AccentDisabledFg", "AccentDisabledBg", mode) >= 4.5,
                        $"[{label}/{mode}] AccentDisabledFg on AccentDisabledBg contrast {PairContrast("AccentDisabledFg", "AccentDisabledBg", mode):F2}:1 < 4.50:1");

                    foreach (var bg in surfaces)
                    {
                        var ratio = PairContrast("Accent", bg, mode);
                        Assert.True(ratio >= 4.5,
                            $"[{label}/{mode}] Accent on {bg} contrast {ratio:F2}:1 < 4.50:1");
                    }
                }
            }

            // 1. All 5 presets (including "system" when DWM accent is unavailable -> falls back to blue)
            Theme.SystemAccentOverride = () => null;
            foreach (var preset in Theme.AccentPresets)
            {
                Theme.Apply(Theme.Light, preset);
                Assert.Equal(preset, Theme.RequestedAccent);
                AssertCurrentAccentMeetsWcag($"preset:{preset}");
            }

            // 2. Adversarial system RGB colors (yellow, white, black, neon cyan, Win11 blue, lime, red, magenta)
            var adversarialHexes = new[]
            {
                "#FFFF00", "#FFFFFF", "#000000", "#00FFFF",
                "#0078D4", "#00FF00", "#FF0000", "#FF00FF", "#808080",
            };
            foreach (var hex in adversarialHexes)
            {
                var raw = (Color)ColorConverter.ConvertFromString(hex);
                Theme.SystemAccentOverride = () => raw;
                Theme.Apply(Theme.Light, Theme.AccentSystem);
                AssertCurrentAccentMeetsWcag($"system:{hex}");
            }
        }
        finally
        {
            Theme.SystemAccentOverride = prevSysAccent;
            Theme.Apply(prevMode, prevAccent);
        }
    }

    [Fact]
    public void FluentSurfaceTokens_CardBorderBrush_AndSystemAccentRefresh_UpdateDynamically()
    {
        WpfStaHost.Run(() =>
        {
            var prevMode = Theme.RequestedMode;
            var prevAccent = Theme.RequestedAccent;
            var prevSysDark = Theme.SystemUsesDarkOverride;
            var prevSysAccent = Theme.SystemAccentOverride;
            var win = new Window { Width = 300, Height = 200, ShowActivated = false, Content = new Grid() };
            try
            {
                var newTokenKeys = new[] { "ShellBg", "WindowStroke", "SubtleFill", "InputBottomIdle" };
                foreach (var key in newTokenKeys)
                {
                    Assert.True(Theme.HasBrush(key), $"Expected HasBrush('{key}')");
                    Assert.True(Application.Current.Resources.Contains(key), $"Expected resource '{key}'");
                }
                Assert.True(Theme.HasBrush("CardBorderBrush"));
                Assert.True(Application.Current.Resources.Contains("CardBorderBrush"));

                var cardBd = new Border { BorderThickness = new Thickness(1) };
                cardBd.SetResourceReference(Border.BackgroundProperty, "ShellBg");
                cardBd.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
                ((Grid)win.Content).Children.Add(cardBd);
                win.Show();

                // Light mode: CardBorderBrush is frozen SolidColorBrush #E1E5F0
                Theme.Apply(Theme.Light, Theme.AccentBlue);
                WpfStaHost.Pump();

                var lightCardBorder = Assert.IsType<SolidColorBrush>(Theme.Brush("CardBorderBrush"));
                Assert.True(lightCardBorder.IsFrozen);
                Assert.Equal((Color)ColorConverter.ConvertFromString("#E1E5F0"), lightCardBorder.Color);
                Assert.Same(lightCardBorder, cardBd.BorderBrush);
                Assert.Equal((Color)ColorConverter.ConvertFromString("#EEF1F6"), ((SolidColorBrush)cardBd.Background).Color);

                // Dark mode: CardBorderBrush updates dynamically to frozen vertical LinearGradientBrush (#434A5E -> #2E3444)
                Theme.Apply(Theme.Dark, Theme.AccentEmerald);
                WpfStaHost.Pump();

                var darkCardBorder = Assert.IsType<LinearGradientBrush>(Theme.Brush("CardBorderBrush"));
                Assert.True(darkCardBorder.IsFrozen);
                Assert.Equal(new Point(0, 0), darkCardBorder.StartPoint);
                Assert.Equal(new Point(0, 1), darkCardBorder.EndPoint);
                Assert.Equal((Color)ColorConverter.ConvertFromString("#434A5E"), darkCardBorder.GradientStops[0].Color);
                Assert.Equal((Color)ColorConverter.ConvertFromString("#2E3444"), darkCardBorder.GradientStops[^1].Color);
                Assert.Same(darkCardBorder, cardBd.BorderBrush);
                Assert.Equal((Color)ColorConverter.ConvertFromString("#14161D"), ((SolidColorBrush)cardBd.Background).Color);

                // ApplyAccent updates Accent and AccentShadowColor live without changing mode
                var emeraldAccent = Theme.Color("Accent");
                Theme.ApplyAccent(Theme.AccentViolet);
                WpfStaHost.Pump();
                Assert.Equal(Theme.Dark, Theme.Current);
                Assert.Equal(Theme.AccentViolet, Theme.RequestedAccent);
                Assert.NotEqual(emeraldAccent, Theme.Color("Accent"));
                Assert.Equal(Theme.Color("Accent"), Assert.IsType<Color>(Application.Current.Resources["AccentShadowColor"]));

                // RefreshSystemThemeIfNeeded reacts when RequestedAccent == "system" and OS accent changes
                Color sysColor = Color.FromRgb(0x00, 0x78, 0xD4);
                Theme.SystemAccentOverride = () => sysColor;
                Theme.Apply(Theme.Light, Theme.AccentSystem);
                Assert.False(Theme.RefreshSystemThemeIfNeeded());

                var beforeChange = Theme.Color("Accent");
                sysColor = Color.FromRgb(0x10, 0x89, 0x3E);
                Assert.True(Theme.RefreshSystemThemeIfNeeded());
                Assert.NotEqual(beforeChange, Theme.Color("Accent"));
            }
            finally
            {
                Theme.SystemUsesDarkOverride = prevSysDark;
                Theme.SystemAccentOverride = prevSysAccent;
                Theme.Apply(prevMode, prevAccent);
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public void Win11Backdrop_ResolvesTiers_AndAppliesSafelyAcrossWin10AndWin11()
    {
        var prevBuild = Win11Backdrop.OsBuildOverride;
        var prevTrans = Win11Backdrop.TransparencyEnabledOverride;
        var prevMode = Theme.RequestedMode;
        var prevAccent = Theme.RequestedAccent;

        try
        {
            // 1. Tier matrix across Win10 (19045), Win11 21H2 (22000), Win11 22H2+ (22621 / 26100)
            Win11Backdrop.OsBuildOverride = () => 19045;
            Win11Backdrop.TransparencyEnabledOverride = () => true;
            Assert.Equal(BackdropTier.Win10Solid, Win11Backdrop.ResolveTier());

            Win11Backdrop.OsBuildOverride = () => 22000;
            Win11Backdrop.TransparencyEnabledOverride = () => true;
            Assert.Equal(BackdropTier.Win11RoundSolid, Win11Backdrop.ResolveTier());

            Win11Backdrop.OsBuildOverride = () => 22621;
            Win11Backdrop.TransparencyEnabledOverride = () => true;
            Assert.Equal(BackdropTier.Win11Mica, Win11Backdrop.ResolveTier());

            Win11Backdrop.OsBuildOverride = () => 22621;
            Win11Backdrop.TransparencyEnabledOverride = () => false;
            Assert.Equal(BackdropTier.Win11RoundSolid, Win11Backdrop.ResolveTier());

            Win11Backdrop.OsBuildOverride = () => 26100;
            Win11Backdrop.TransparencyEnabledOverride = () => true;
            Assert.Equal(BackdropTier.Win11Mica, Win11Backdrop.ResolveTier());

            Win11Backdrop.OsBuildOverride = () => 26100;
            Win11Backdrop.TransparencyEnabledOverride = () => false;
            Assert.Equal(BackdropTier.Win11RoundSolid, Win11Backdrop.ResolveTier());

            // 2. Safe no-throw Apply on offscreen window (before & after HWND creation, across tiers & WindowState)
            WpfStaHost.Run(() =>
            {
                var chrome = new WindowChrome { CaptionHeight = 0, GlassFrameThickness = new Thickness(0) };
                var win = new Window
                {
                    Width = 360,
                    Height = 240,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -20000,
                    Top = -20000,
                    Content = new Grid(),
                };
                WindowChrome.SetWindowChrome(win, chrome);
                try
                {
                    // Pre-HWND call with IntPtr.Zero must not throw and still updates WindowChrome
                    Win11Backdrop.OsBuildOverride = () => 26100;
                    Win11Backdrop.TransparencyEnabledOverride = () => true;
                    Assert.Equal(BackdropTier.Win11Mica, Win11Backdrop.Apply(win, IntPtr.Zero, isDark: false));
                    Assert.Equal(new Thickness(-1), WindowChrome.GetWindowChrome(win).GlassFrameThickness);

                    var hwnd = new WindowInteropHelper(win).EnsureHandle();
                    var src = HwndSource.FromHwnd(hwnd);
                    Assert.NotNull(src?.CompositionTarget);

                    // Win11Mica -> Transparent composition background + GlassFrameThickness(-1)
                    Assert.Equal(BackdropTier.Win11Mica, Win11Backdrop.Apply(win, hwnd, isDark: true));
                    Assert.Equal(Colors.Transparent, src!.CompositionTarget!.BackgroundColor);
                    Assert.Equal(new Thickness(-1), WindowChrome.GetWindowChrome(win).GlassFrameThickness);
                    AssertNoDuplicateNativeCaptionButtons(hwnd);

                    // Win11RoundSolid (transparency disabled) -> ShellBg composition background + GlassFrameThickness(1) to preserve Win11 DWM rounded corners & shadow
                    Win11Backdrop.TransparencyEnabledOverride = () => false;
                    Assert.Equal(BackdropTier.Win11RoundSolid, Win11Backdrop.Apply(win, hwnd, isDark: true));
                    Assert.Equal(Theme.Color("ShellBg", Theme.Dark), src.CompositionTarget.BackgroundColor);
                    Assert.Equal(new Thickness(1), WindowChrome.GetWindowChrome(win).GlassFrameThickness);
                    AssertNoDuplicateNativeCaptionButtons(hwnd);

                    // Win10Solid -> ShellBg composition background + GlassFrameThickness(0)
                    Win11Backdrop.OsBuildOverride = () => 19045;
                    Assert.Equal(BackdropTier.Win10Solid, Win11Backdrop.Apply(win, hwnd, isDark: false));
                    Assert.Equal(Theme.Color("ShellBg", Theme.Light), src.CompositionTarget.BackgroundColor);
                    Assert.Equal(new Thickness(0), WindowChrome.GetWindowChrome(win).GlassFrameThickness);
                    AssertNoDuplicateNativeCaptionButtons(hwnd);
                }
                finally
                {
                    win.Close();
                    WpfStaHost.Pump();
                }
            });
        }
        finally
        {
            Win11Backdrop.OsBuildOverride = prevBuild;
            Win11Backdrop.TransparencyEnabledOverride = prevTrans;
            Theme.Apply(prevMode, prevAccent);
        }
    }

    const int GWL_STYLE = -16;
    const int DWMWA_CAPTION_BUTTON_BOUNDS = 5;
    const long WS_CAPTION = 0x00C00000L;
    const long WS_SYSMENU = 0x00080000L;
    const long WS_THICKFRAME = 0x00040000L;
    const long WS_MINIMIZEBOX = 0x00020000L;
    const long WS_MAXIMIZEBOX = 0x00010000L;

    [StructLayout(LayoutKind.Sequential)]
    struct Win32Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern nint GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    static extern IntPtr GetSystemMenu(IntPtr hWnd, bool bRevert);

    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out Win32Rect pvAttribute, int cbAttribute);

    static long GetHwndStyle(IntPtr hwnd) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, GWL_STYLE) : GetWindowLong32(hwnd, GWL_STYLE);

    static void AssertNoDuplicateNativeCaptionButtons(IntPtr hwnd)
    {
        long style = GetHwndStyle(hwnd);
        // WS_SYSMENU must be stripped so DWM never paints duplicate native Min/Max/Close buttons over GlassFrameThickness (-1 / 1)
        Assert.Equal(0L, style & WS_SYSMENU);
        // WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX must remain intact for Win+Arrow snapping, resize, and taskbar minimize/restore
        const long expectedFrameFlags = WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX;
        Assert.Equal(expectedFrameFlags, style & expectedFrameFlags);
        // System menu HMENU must still be materialized for titlebar right-click & Alt+Space accessibility
        Assert.NotEqual(IntPtr.Zero, GetSystemMenu(hwnd, false));
        // DWMWA_CAPTION_BUTTON_BOUNDS must report zero native caption button area when DWM is active
        int hr = DwmGetWindowAttribute(hwnd, DWMWA_CAPTION_BUTTON_BOUNDS, out var rc, Marshal.SizeOf<Win32Rect>());
        if (hr == 0)
        {
            Assert.True(rc.Right - rc.Left <= 0 || rc.Bottom - rc.Top <= 0,
                $"Expected empty DWMWA_CAPTION_BUTTON_BOUNDS, got ({rc.Left},{rc.Top})-({rc.Right},{rc.Bottom})");
        }
    }

    [Fact]
    public void AppSettings_AccentColorAndLauncherViewMode_NormalizeAndPersist()
    {
        Assert.Equal("blue", AppSettings.NormalizeAccentColor(null));
        Assert.Equal("blue", AppSettings.NormalizeAccentColor(""));
        Assert.Equal("blue", AppSettings.NormalizeAccentColor("neon-pink"));
        Assert.Equal("system", AppSettings.NormalizeAccentColor(" System "));
        Assert.Equal("emerald", AppSettings.NormalizeAccentColor("EMERALD"));
        Assert.Equal("violet", AppSettings.NormalizeAccentColor("Violet"));
        Assert.Equal("amber", AppSettings.NormalizeAccentColor("amber"));

        Assert.Equal("grid", AppSettings.NormalizeLauncherViewMode(null));
        Assert.Equal("grid", AppSettings.NormalizeLauncherViewMode(""));
        Assert.Equal("grid", AppSettings.NormalizeLauncherViewMode("cards"));
        Assert.Equal("grid", AppSettings.NormalizeLauncherViewMode("GRID"));
        Assert.Equal("list", AppSettings.NormalizeLauncherViewMode(" List "));

        using var sb = new SandboxScope();
        var s = new AppSettings
        {
            AccentColor = "  VIOLET ",
            LauncherViewMode = " LIST ",
        };
        s.Save();

        var loaded = AppSettings.Load();
        Assert.Equal("violet", loaded.AccentColor);
        Assert.Equal("list", loaded.LauncherViewMode);
    }

    [Fact]
    public void HardwareMonitorWindow_UsesFluent8pxPillRadius_AndGradientHighlightBorder_WhileKeepingBitmapCache()
    {
        WpfStaHost.Run(() =>
        {
            var prevMode = Theme.RequestedMode;
            var prevAccent = Theme.RequestedAccent;
            var win = new HardwareMonitorWindow();
            try
            {
                Theme.Apply(Theme.Dark);
                win.ApplyConfig("", HwMonitorAnchor.TopRight, 16, 16, 0.72, verticalLayout: false, fontSize: 12.0);
                win.Show();
                WpfStaHost.Pump();

                var surface = (Border)win.FindName("SurfaceBorder");
                Assert.Equal(new CornerRadius(8), surface.CornerRadius);
                Assert.IsType<BitmapCache>(surface.CacheMode);
                Assert.Null(surface.Child);

                var stroke = Assert.IsType<LinearGradientBrush>(surface.BorderBrush);
                Assert.True(stroke.IsFrozen);
                Assert.True(stroke.GradientStops[0].Color.A > stroke.GradientStops[^1].Color.A);

                // Pure 0% transparent floating mode clears pill border to Transparent
                win.SetBackgroundOpacity(0.0);
                Assert.Same(Brushes.Transparent, surface.BorderBrush);
            }
            finally
            {
                Theme.Apply(prevMode, prevAccent);
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var sub in FindVisualChildren<T>(child))
                yield return sub;
        }
    }
}

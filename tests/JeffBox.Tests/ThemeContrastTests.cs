using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;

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
        var surfaces = new[] { "Bg", "Card", "Surface2", "Pill", "HoverBg", "CalTaskBg", "CalEmptyBg" };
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

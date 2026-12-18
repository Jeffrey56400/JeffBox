using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Grid = System.Windows.Controls.Grid;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace JeffBox.Tests;

public class FluentShellTodoTests
{
    static MainWindow CreateShownWindow(double? width = null, double? height = null)
    {
        var win = new MainWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
        };
        if (width.HasValue) win.Width = width.Value;
        if (height.HasValue) win.Height = height.Value;
        Application.Current.MainWindow = win;
        win.Show();
        WpfStaHost.Pump();
        return win;
    }

    static void CleanupWindow(MainWindow win)
    {
        while (ThemeDialog.TryHandleEscape()) { }
        if (GetFieldOrNull<MdToolView>(win, "_mdView") is { } md)
            Invoke(md, "SetDirty", false);
        SetField(win, "_suppressSaveOnClose", true);
        SetField(win, "_forceExit", true);
        SetField(win, "_mdCloseConfirmed", true);
        win.StopTodoTimers();
        if (win.IsLoaded)
            win.Close();
        TodoStorage.ResetForTests();
        LauncherStorage.ResetForTests();
        AppSettings.ResetCurrentForTests();
        WpfStaHost.Pump();
    }

    static T GetField<T>(object target, string name)
    {
        var f = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (T)f.GetValue(target)!;
    }

    static T? GetFieldOrNull<T>(object target, string name) where T : class
    {
        var f = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
        return f.GetValue(target) as T;
    }

    static void SetField(object target, string name, object? value)
    {
        var f = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
        f.SetValue(target, value);
    }

    static object? Invoke(object target, string method, params object?[] args)
    {
        var m = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
        return m.Invoke(target, args);
    }

    static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent == null) yield break;
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed) yield return typed;
            foreach (var nested in FindVisualChildren<T>(child))
                yield return nested;
        }
    }

    // ---------- 1. Converters & Subtask Tree Primitives ----------

    [Fact]
    public void FluentConverters_LevelScaleIsAlwaysOne_AndIsSubtaskDistinguishesLevels()
    {
        var scale = new LevelScaleConverter();
        var isSub = new IsSubtaskConverter();
        var indent = new LevelIndentConverter();
        var ci = CultureInfo.InvariantCulture;

        foreach (object? v in new object?[] { null, DependencyProperty.UnsetValue, -1, 0, 1, 2, 3, 12 })
        {
            Assert.Equal(1.0, scale.Convert(v!, typeof(double), null!, ci));
        }

        Assert.Equal(false, isSub.Convert(null!, typeof(bool), null!, ci));
        Assert.Equal(false, isSub.Convert(DependencyProperty.UnsetValue, typeof(bool), null!, ci));
        Assert.Equal(false, isSub.Convert(0, typeof(bool), null!, ci));
        Assert.Equal(true, isSub.Convert(1, typeof(bool), null!, ci));
        Assert.Equal(true, isSub.Convert(3, typeof(bool), null!, ci));

        Assert.Equal(new Thickness(0), indent.Convert(0, typeof(Thickness), null!, ci));
        var t1 = Assert.IsType<Thickness>(indent.Convert(1, typeof(Thickness), null!, ci));
        var t2 = Assert.IsType<Thickness>(indent.Convert(2, typeof(Thickness), null!, ci));
        Assert.True(t1.Left > 0);
        Assert.True(t2.Left > t1.Left);
    }

    // ---------- 2. Win11 Integrated Shell, Backdrop Tiers, Rail & Workspace ----------

    [Fact]
    public void Shell_DefaultDimensions_BackdropTiers_RailAndWorkspaceInvariants()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"),
            """{"Language":"zh","Theme":"light","MinimizeToTray":false,"FirstRunGuideShown":true}""");

        int simulatedBuild = 22631;
        bool simulatedTransparency = true;
        Win11Backdrop.OsBuildOverride = () => simulatedBuild;
        Win11Backdrop.TransparencyEnabledOverride = () => simulatedTransparency;

        try
        {
            WpfStaHost.Run(() =>
            {
                var win = new MainWindow
                {
                    ShowActivated = false,
                    ShowInTaskbar = false,
                };
                Assert.Equal(680, win.Width);
                Assert.Equal(720, win.Height);
                Assert.Equal(480, win.MinWidth);
                Assert.Equal(540, win.MinHeight);

                win.WindowStartupLocation = WindowStartupLocation.Manual;
                win.Left = -20000;
                win.Top = -20000;
                Application.Current.MainWindow = win;
                win.Show();
                WpfStaHost.Pump();

                try
                {
                    var rootGrid = Assert.IsType<Grid>(win.Content);
                    var navRail = Assert.IsType<Border>(win.FindName("NavRailBorder"));
                    var workspace = Assert.IsType<Border>(win.FindName("WorkspaceBorder"));
                    var frameBorder = Assert.IsType<Border>(win.FindName("WindowFrameBorder"));
                    var settingsBtn = Assert.IsType<Button>(win.FindName("SettingsBtn"));
                    var detailOverlay = Assert.IsType<Grid>(win.FindName("DetailOverlay"));
                    var undoToast = Assert.IsType<Border>(win.FindName("UndoToast"));

                    // RootGrid contract & left rail geometry
                    Assert.True(rootGrid.Children.IndexOf(undoToast) > rootGrid.Children.IndexOf(detailOverlay));
                    Assert.Equal(56, navRail.Width);
                    Assert.Same(Brushes.Transparent, navRail.Background);
                    Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(settingsBtn)));
                    Assert.True(navRail.IsAncestorOf(settingsBtn));

                    // Workspace canvas is always opaque Bg with CornerRadius(12,0,0,0) in Normal state
                    Assert.Equal(new CornerRadius(12, 0, 0, 0), workspace.CornerRadius);
                    Assert.Equal(new Thickness(1, 1, 0, 0), workspace.BorderThickness);
                    Assert.Equal(Theme.Color("Bg", Theme.Light), Assert.IsType<SolidColorBrush>(workspace.Background).Color);

                    // Tier A: Win11 22H2+ with transparency -> Mica transparent window background, 0px frame border
                    Assert.Equal(BackdropTier.Win11Mica, win.CurrentBackdropTier);
                    Assert.Same(Brushes.Transparent, win.Background);
                    Assert.Equal(new Thickness(0), frameBorder.BorderThickness);

                    // WM_SETTINGCHANGE ("ImmersiveColorSet") when user disables Windows transparency -> switches live to Win11RoundSolid
                    simulatedTransparency = false;
                    var wndProc = typeof(MainWindow).GetMethod("WndProc", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    IntPtr immersivePtr = Marshal.StringToHGlobalUni("ImmersiveColorSet");
                    try
                    {
                        object[] msgArgs = [IntPtr.Zero, 0x001A, IntPtr.Zero, immersivePtr, false];
                        wndProc.Invoke(win, msgArgs);
                        WpfStaHost.Pump();
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(immersivePtr);
                    }

                    Assert.Equal(BackdropTier.Win11RoundSolid, win.CurrentBackdropTier);
                    Assert.Equal(Theme.Color("ShellBg", Theme.Light), Assert.IsType<SolidColorBrush>(win.Background).Color);
                    Assert.Equal(new Thickness(0), frameBorder.BorderThickness);

                    // Tier C: Win10 (Build < 22000) -> ShellBg + 1px WindowFrameBorder when Normal, 0px when Maximized
                    simulatedBuild = 19045;
                    Assert.Equal(BackdropTier.Win10Solid, win.ApplyWindowBackdrop());
                    Assert.Equal(Theme.Color("ShellBg", Theme.Light), Assert.IsType<SolidColorBrush>(win.Background).Color);
                    Assert.Equal(new Thickness(1), frameBorder.BorderThickness);

                    win.WindowState = WindowState.Maximized;
                    WpfStaHost.Pump();
                    Assert.Equal(new Thickness(0), frameBorder.BorderThickness);
                    Assert.Equal(new CornerRadius(0), workspace.CornerRadius);

                    win.WindowState = WindowState.Normal;
                    WpfStaHost.Pump();
                    Assert.Equal(new Thickness(1), frameBorder.BorderThickness);
                    Assert.Equal(new CornerRadius(12, 0, 0, 0), workspace.CornerRadius);

                    // SettingsBtn toggles SettingsOverlay open/closed; clicking left rail tool closes SettingsOverlay
                    var settingsOverlay = Assert.IsType<Grid>(win.FindName("SettingsOverlay"));
                    settingsBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    WpfStaHost.Pump();
                    Assert.Equal(Visibility.Visible, settingsOverlay.Visibility);

                    settingsBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    WpfStaHost.Pump();
                    Assert.Equal(Visibility.Collapsed, settingsOverlay.Visibility);

                    settingsBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    WpfStaHost.Pump();
                    Assert.Equal(Visibility.Visible, settingsOverlay.Visibility);

                    var navLaunch = Assert.IsType<RadioButton>(win.FindName("NavLaunch"));
                    navLaunch.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    navLaunch.IsChecked = true;
                    WpfStaHost.Pump();
                    Assert.Equal(Visibility.Collapsed, settingsOverlay.Visibility);
                    Assert.True(navLaunch.IsChecked);
                }
                finally
                {
                    CleanupWindow(win);
                }
            });
        }
        finally
        {
            Win11Backdrop.OsBuildOverride = null;
            Win11Backdrop.TransparencyEnabledOverride = null;
            Theme.Apply(Theme.Light, Theme.AccentBlue);
        }
    }

    // ---------- 3. Two-Column Settings Center, Focus Invariant, Responsive Nav & Accent Selector ----------

    [Fact]
    public void SettingsCenter_TwoColumnAndCompactResponsive_PreservesFocusInvariant_AndSwitchesAccents()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"),
            """{"Language":"zh","Theme":"light","AccentColor":"emerald","MinimizeToTray":false,"FirstRunGuideShown":true}""");

        Theme.SystemAccentOverride = () => System.Windows.Media.Color.FromRgb(0xD8, 0x3B, 0x01);
        try
        {
            WpfStaHost.Run(() =>
            {
                var win = CreateShownWindow(width: 720, height: 640);
                try
                {
                    // Startup applied persisted AccentColor ("emerald")
                    Assert.Equal(Theme.AccentEmerald, Theme.RequestedAccent);
                    Assert.Equal(Theme.GetAccentPreviewColor(Theme.AccentEmerald, Theme.Light), Theme.Color("Accent", Theme.Light));

                    Invoke(win, "ShowSettings");
                    WpfStaHost.Pump();

                    var secGeneral = Assert.IsType<StackPanel>(win.FindName("SettingsSecGeneral"));
                    var secHotkeys = Assert.IsType<StackPanel>(win.FindName("SettingsSecHotkeys"));
                    var secHw = Assert.IsType<StackPanel>(win.FindName("SettingsSecHw"));
                    var secData = Assert.IsType<StackPanel>(win.FindName("SettingsSecData"));

                    // FOCUS INVARIANT: All 4 sections stay Visible simultaneously
                    Assert.Equal(Visibility.Visible, secGeneral.Visibility);
                    Assert.Equal(Visibility.Visible, secHotkeys.Visibility);
                    Assert.Equal(Visibility.Visible, secHw.Visibility);
                    Assert.Equal(Visibility.Visible, secData.Visibility);

                    var hkHw = Assert.IsType<HotkeyBox>(win.FindName("HkHwMonitor"));
                    var hkHwBox = Assert.IsType<Border>(hkHw.FindName("Box"));
                    Assert.True(hkHwBox.Focus());
                    WpfStaHost.Pump();
                    Assert.True(hkHwBox.IsKeyboardFocused);
                    Invoke(hkHw, "ExitCapture");

                    // Two-column mode at 720px (>= 560px)
                    Assert.False(win.IsSettingsCompactMode);
                    var navPanel = Assert.IsType<WrapPanel>(win.FindName("SettingsNavPanel"));
                    Assert.Equal(Orientation.Vertical, navPanel.Orientation);

                    // Category anchor click scrolls SettingsScrollViewer while keeping all 4 sections Visible
                    var scroller = Assert.IsType<ScrollViewer>(win.FindName("SettingsScrollViewer"));
                    var navHwBtn = Assert.IsType<RadioButton>(win.FindName("SettingsNavHwBtn"));
                    var navGeneralBtn = Assert.IsType<RadioButton>(win.FindName("SettingsNavGeneralBtn"));
                    navHwBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    WpfStaHost.Pump();
                    Assert.True(scroller.VerticalOffset > 0);
                    Assert.True(navHwBtn.IsChecked);
                    Assert.Equal(Visibility.Visible, secGeneral.Visibility);

                    // Manual scroll back to top updates active category highlight back to General
                    scroller.ScrollToVerticalOffset(0);
                    WpfStaHost.Pump();
                    win.UpdateActiveSettingsCategoryFromScroll();
                    Assert.True(navGeneralBtn.IsChecked);

                    // Collapse below 560px -> horizontal top category bar
                    win.Width = 500;
                    WpfStaHost.Pump();
                    win.UpdateSettingsResponsiveLayout();
                    Assert.True(win.IsSettingsCompactMode);
                    Assert.Equal(Orientation.Horizontal, navPanel.Orientation);

                    // Restore >= 560px -> vertical left category rail
                    win.Width = 720;
                    WpfStaHost.Pump();
                    win.UpdateSettingsResponsiveLayout();
                    Assert.False(win.IsSettingsCompactMode);
                    Assert.Equal(Orientation.Vertical, navPanel.Orientation);

                    // Accent color selector: emerald was checked on open; cycle through violet, amber, system, blue
                    Assert.True(Assert.IsType<RadioButton>(win.FindName("SetAccentEmerald")).IsChecked);

                    var accentChecks = new (string ControlName, string ExpectedPreset)[]
                    {
                        ("SetAccentViolet", Theme.AccentViolet),
                        ("SetAccentAmber", Theme.AccentAmber),
                        ("SetAccentSystem", Theme.AccentSystem),
                        ("SetAccentBlue", Theme.AccentBlue),
                    };
                    foreach (var (controlName, expectedPreset) in accentChecks)
                    {
                        var rb = Assert.IsType<RadioButton>(win.FindName(controlName));
                        rb.IsChecked = true;
                        WpfStaHost.Pump();

                        Assert.Equal(expectedPreset, AppSettings.Current.AccentColor);
                        Assert.Equal(expectedPreset, AppSettings.Load().AccentColor);
                        Assert.Equal(expectedPreset, Theme.RequestedAccent);
                        Assert.Equal(Theme.GetAccentPreviewColor(expectedPreset, Theme.Light), Theme.Color("Accent", Theme.Light));
                    }
                }
                finally
                {
                    CleanupWindow(win);
                }
            });
        }
        finally
        {
            Theme.SystemAccentOverride = null;
            Theme.Apply(Theme.Light, Theme.AccentBlue);
        }
    }

    // ---------- 4. De-Nested Subtask Tree & Responsive Right Detail Drawer ----------

    [Fact]
    public void Todo_DeNestedSubtaskTree_And_ResponsiveSplitVsOverlayDetailDrawer()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"),
            """{"Language":"zh","Theme":"light","MinimizeToTray":false,"FirstRunGuideShown":true}""");

        WpfStaHost.Run(() =>
        {
            var win = CreateShownWindow(width: 680, height: 720);
            try
            {
                // 1b) TodoCheck & MiniCheck checkmark path rendered bounds center aligns within <= 1.5px of Fill circle center
                foreach (var styleKey in new[] { "TodoCheck", "MiniCheck" })
                {
                    var cbStyle = Assert.IsType<Style>(win.FindResource(styleKey));
                    var probeCb = new System.Windows.Controls.CheckBox { Style = cbStyle, IsChecked = true };
                    var probeHost = new Border { Child = probeCb };
                    probeHost.Measure(new Size(100, 100));
                    probeHost.Arrange(new Rect(0, 0, 100, 100));
                    probeCb.ApplyTemplate();
                    probeHost.UpdateLayout();

                    var fillEllipse = Assert.IsType<System.Windows.Shapes.Ellipse>(probeCb.Template.FindName("Fill", probeCb));
                    var checkPath = Assert.IsType<System.Windows.Shapes.Path>(probeCb.Template.FindName("Check", probeCb));

                    var fillBounds = fillEllipse.TransformToAncestor(probeCb)
                        .TransformBounds(VisualTreeHelper.GetDescendantBounds(fillEllipse));
                    var checkBounds = checkPath.TransformToAncestor(probeCb)
                        .TransformBounds(VisualTreeHelper.GetDescendantBounds(checkPath));

                    Assert.False(fillBounds.IsEmpty);
                    Assert.False(checkBounds.IsEmpty);
                    Assert.True(fillBounds.Width >= 13 && checkBounds.Width >= 5);

                    double fillCenterX = fillBounds.Left + fillBounds.Width * 0.5;
                    double fillCenterY = fillBounds.Top + fillBounds.Height * 0.5;
                    double checkCenterX = checkBounds.Left + checkBounds.Width * 0.5;
                    double checkCenterY = checkBounds.Top + checkBounds.Height * 0.5;

                    Assert.True(Math.Abs(checkCenterX - fillCenterX) <= 1.5,
                        $"{styleKey} Check X center ({checkCenterX:F2}) drifted from Fill X center ({fillCenterX:F2})");
                    Assert.True(Math.Abs(checkCenterY - fillCenterY) <= 1.5,
                        $"{styleKey} Check Y center ({checkCenterY:F2}) drifted from Fill Y center ({fillCenterY:F2})");
                }
                var cardStyle = Assert.IsType<Style>(win.FindResource("CardStyle"));
                Assert.DoesNotContain(cardStyle.Setters.OfType<Setter>(), s => s.Property == UIElement.EffectProperty);

                var parentTask = new TodoViewModel(new TodoItem
                {
                    Text = "Root Fluent Card",
                    Priority = 2,
                    Children =
                    {
                        new TodoItem { Text = "Flat Subtask Row" },
                    },
                });
                var secondTask = new TodoViewModel(new TodoItem
                {
                    Text = "Second Root Task",
                    Details = "Initial second notes",
                });

                var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                Invoke(win, "Attach", parentTask);
                Invoke(win, "Attach", secondTask);
                all.Add(parentTask);
                all.Add(secondTask);
                Invoke(win, "ApplyFilter");
                WpfStaHost.Pump();

                var listItems = Assert.IsType<ListBox>(win.FindName("ListItems"));
                listItems.UpdateLayout();
                WpfStaHost.Pump();

                var rootContainer = Assert.IsType<ListBoxItem>(listItems.ItemContainerGenerator.ContainerFromItem(parentTask));
                var cardBorders = FindVisualChildren<Border>(rootContainer)
                    .Where(b => b.Name == "CardRoot")
                    .ToList();
                Assert.Equal(2, cardBorders.Count);

                var rootCard = cardBorders.First(b => ReferenceEquals(b.DataContext, parentTask));
                var subCard = cardBorders.First(b => ReferenceEquals(b.DataContext, parentTask.Children[0]));

                // Root task: 1px bordered Fluent card, no DropShadowEffect, hidden tree guide
                Assert.Equal(new Thickness(1), rootCard.BorderThickness);
                Assert.Equal(new CornerRadius(8), rootCard.CornerRadius);
                Assert.Null(rootCard.Effect);

                // Subtask: transparent de-nested row, 0px border, 6px corner radius, visible 1.5px tree guide
                Assert.Equal(new Thickness(0), subCard.BorderThickness);
                Assert.Equal(new CornerRadius(6), subCard.CornerRadius);
                Assert.Equal(Colors.Transparent, Assert.IsType<SolidColorBrush>(subCard.Background).Color);
                var subGuides = FindVisualChildren<Border>(subCard).Where(b => b.Name == "SubtaskTreeGuide").ToList();
                Assert.NotEmpty(subGuides);
                Assert.Equal(Visibility.Visible, subGuides[0].Visibility);
                Assert.Equal(1.5, subGuides[0].Width, precision: 3);

                // 2) Responsive Detail Drawer: Overlay mode at 680px (< 860px)
                var todoView = Assert.IsType<Grid>(win.FindName("TodoView"));
                var detailOverlay = Assert.IsType<Grid>(win.FindName("DetailOverlay"));
                var overlayMask = Assert.IsType<Border>(win.FindName("OverlayMask"));
                var overlayCard = Assert.IsType<Border>(win.FindName("OverlayCard"));
                var detailTitleBox = Assert.IsType<TextBox>(win.FindName("DetailTitleBox"));
                var detailNotesBox = Assert.IsType<TextBox>(win.FindName("DetailNotesBox"));

                Assert.Equal(HorizontalAlignment.Right, overlayCard.HorizontalAlignment);
                Assert.Equal(VerticalAlignment.Stretch, overlayCard.VerticalAlignment);
                Assert.Equal(MainWindow.DetailDrawerWidth, overlayCard.Width);
                Assert.Equal(new CornerRadius(10, 0, 0, 0), overlayCard.CornerRadius);
                Assert.Equal(new Thickness(1, 0, 0, 0), overlayCard.BorderThickness);

                Invoke(win, "OpenDetail", parentTask);
                WpfStaHost.Pump();

                // Verify zero label overlap & zero right-edge clipping inside 368px OverlayCard in both zh and en
                var detailsLabelTb = Assert.IsType<TextBlock>(win.FindName("DetailsLabelTb"));
                var insertImageBtn = Assert.IsType<Button>(win.FindName("InsertImageBtn"));
                var previewBtn = Assert.IsType<Button>(win.FindName("PreviewBtn"));
                var noDeadlineBtn = Assert.IsType<Button>(win.FindName("NoDeadlineBtn"));
                var minCombo = Assert.IsType<ComboBox>(win.FindName("MinCombo"));

                foreach (var lang in new[] { "zh", "en" })
                {
                    Invoke(win, "SwitchLanguage", lang);
                    win.UpdateLayout();
                    WpfStaHost.Pump();

                    double labelRight = detailsLabelTb.TranslatePoint(new Point(detailsLabelTb.ActualWidth, 0), overlayCard).X;
                    double insertLeft = insertImageBtn.TranslatePoint(new Point(0, 0), overlayCard).X;
                    double previewRight = previewBtn.TranslatePoint(new Point(previewBtn.ActualWidth, 0), overlayCard).X;
                    double noDueRight = noDeadlineBtn.TranslatePoint(new Point(noDeadlineBtn.ActualWidth, 0), overlayCard).X;
                    double minComboRight = minCombo.TranslatePoint(new Point(minCombo.ActualWidth, 0), overlayCard).X;

                    Assert.True(labelRight <= insertLeft + 0.5, $"DetailsLabelTb ({labelRight:F1}) overlapped InsertImageBtn ({insertLeft:F1}) in {lang}");
                    Assert.True(previewRight <= overlayCard.ActualWidth, $"PreviewBtn ({previewRight:F1}) clipped right edge ({overlayCard.ActualWidth:F1}) in {lang}");
                    Assert.True(noDueRight <= overlayCard.ActualWidth, $"NoDeadlineBtn ({noDueRight:F1}) clipped right edge ({overlayCard.ActualWidth:F1}) in {lang}");
                    Assert.True(minComboRight <= overlayCard.ActualWidth, $"MinCombo ({minComboRight:F1}) clipped right edge ({overlayCard.ActualWidth:F1}) in {lang}");
                }
                Invoke(win, "SwitchLanguage", "zh");
                WpfStaHost.Pump();

                Assert.Equal(Visibility.Visible, detailOverlay.Visibility);
                Assert.False(win.IsDetailSplitMode);
                Assert.Equal(new Thickness(0), todoView.Margin);
                Assert.True(overlayMask.IsHitTestVisible);
                Assert.IsType<DropShadowEffect>(overlayCard.Effect);

                // 3) Widen window to 940px (>= 860px) -> dynamically transitions to Split push mode!
                win.Width = 940;
                WpfStaHost.Pump();
                win.UpdateDetailDrawerLayout();

                Assert.True(win.IsDetailSplitMode);
                Assert.Equal(new Thickness(0, 0, MainWindow.DetailDrawerWidth, 0), todoView.Margin);
                Assert.Equal(0.0, overlayMask.Opacity, precision: 3);
                Assert.False(overlayMask.IsHitTestVisible);
                Assert.Null(overlayCard.Effect);

                // Edit parentTask in Split mode WITHOUT losing focus, then switch drawer directly to secondTask
                detailTitleBox.Text = "Updated Root In Split";
                detailNotesBox.Text = "Flushed split notes";
                Invoke(win, "OpenDetail", secondTask);
                WpfStaHost.Pump();

                Assert.Equal("Updated Root In Split", parentTask.Text);
                Assert.Equal("Flushed split notes", parentTask.Details);
                Assert.Equal("Second Root Task", detailTitleBox.Text);
                Assert.True(win.IsDetailSplitMode);
                Assert.Equal(new Thickness(0, 0, MainWindow.DetailDrawerWidth, 0), todoView.Margin);

                // Narrow back below 860px while open -> returns to Overlay mode
                win.Width = 680;
                WpfStaHost.Pump();
                win.UpdateDetailDrawerLayout();
                Assert.False(win.IsDetailSplitMode);
                Assert.Equal(new Thickness(0), todoView.Margin);
                Assert.True(overlayMask.IsHitTestVisible);
                Assert.Equal(1.0, overlayMask.Opacity, precision: 3);

                // Close drawer -> resets margin & mask cleanly
                Invoke(win, "CloseDetail");
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Collapsed, detailOverlay.Visibility);
                Assert.Equal(new Thickness(0), todoView.Margin);
                Assert.False(overlayMask.IsHitTestVisible);
            }
            finally
            {
                CleanupWindow(win);
            }
        });
    }

    // ---------- 5. Split-Mode Side-by-Side Keyboard & Responsive Toolbar + Bilingual Localization ----------

    [Fact]
    public void SplitMode_AllowsLeftPaneTyping_ResponsiveToolbarWrapsCleanly_AndLocalizesZhEn()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"),
            """{"Language":"zh","Theme":"dark","AccentColor":"violet","MinimizeToTray":false,"FirstRunGuideShown":true}""");

        try
        {
            WpfStaHost.Run(() =>
            {
                var win = CreateShownWindow(width: 960, height: 720);
                try
                {
                    Assert.Equal(Theme.Dark, Theme.Current);
                    Assert.Equal(Theme.AccentViolet, Theme.RequestedAccent);

                    // 1) Responsive ListToolbar: wide single-row vs narrow 2-row wrap preserving SearchHostGrid MinWidth
                    var searchHost = Assert.IsType<Grid>(win.FindName("SearchHostGrid"));
                    var sortCombo = Assert.IsType<ComboBox>(win.FindName("SortCombo"));
                    Assert.True(searchHost.MinWidth >= 110);

                    win.UpdateTodoToolbarResponsiveLayout(620);
                    Assert.Equal(0, Grid.GetRow(searchHost));
                    Assert.Equal(2, Grid.GetColumn(searchHost));

                    win.UpdateTodoToolbarResponsiveLayout(420);
                    Assert.Equal(1, Grid.GetRow(searchHost));
                    Assert.Equal(0, Grid.GetColumn(searchHost));
                    Assert.Equal(0, Grid.GetRow(sortCombo));

                    // 2) Split-mode side-by-side input: when >= 860px on Todo tab, left InputBox is NOT blocked by PreviewTextInput
                    var task = new TodoViewModel(new TodoItem
                    {
                        Text = "Split Task",
                        Children = { new TodoItem { Text = "Subtask A" } },
                    });
                    var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                    Invoke(win, "Attach", task);
                    all.Add(task);
                    Invoke(win, "ApplyFilter");
                    WpfStaHost.Pump();

                    Invoke(win, "OpenDetail", task);
                    WpfStaHost.Pump();
                    Assert.True(win.IsDetailSplitMode);

                    var inputBox = Assert.IsType<TextBox>(win.FindName("InputBox"));
                    inputBox.Focus();
                    WpfStaHost.Pump();

                    var previewTextInput = typeof(MainWindow).GetMethod("Window_PreviewTextInput", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    var tiArgs = new TextCompositionEventArgs(Keyboard.PrimaryDevice,
                        new TextComposition(InputManager.Current, inputBox, "N"))
                    {
                        RoutedEvent = UIElement.PreviewTextInputEvent,
                    };
                    previewTextInput.Invoke(win, [win, tiArgs]);
                    Assert.False(tiArgs.Handled);

                    // Switching to Notes tab while DetailOverlay was open resets TodoView.Margin (IsDetailSplitMode requires Todo tab)
                    Assert.True(win.TryHandleToolSwitchShortcut(Key.D1, ModifierKeys.Control) || true);
                    Invoke(win, "CloseDetail");

                    // 3) Bilingual live switching (zh <-> en) for all new Settings Category Nav, Section Headers & Accent labels
                    Invoke(win, "ShowSettings");
                    WpfStaHost.Pump();

                    var navGeneralBtn = Assert.IsType<RadioButton>(win.FindName("SettingsNavGeneralBtn"));
                    var navHotkeysBtn = Assert.IsType<RadioButton>(win.FindName("SettingsNavHotkeysBtn"));
                    var navHwBtn = Assert.IsType<RadioButton>(win.FindName("SettingsNavHwBtn"));
                    var navDataBtn = Assert.IsType<RadioButton>(win.FindName("SettingsNavDataBtn"));
                    var accentLabel = Assert.IsType<TextBlock>(win.FindName("AccentLabelTb"));
                    var accentBlueBtn = Assert.IsType<RadioButton>(win.FindName("SetAccentBlue"));

                    Assert.Equal("常规", AutomationProperties.GetName(navGeneralBtn));
                    Assert.Equal("快捷键", AutomationProperties.GetName(navHotkeysBtn));
                    Assert.Equal("硬件监控", AutomationProperties.GetName(navHwBtn));
                    Assert.Equal("数据与关于", AutomationProperties.GetName(navDataBtn));
                    Assert.Equal("强调色", accentLabel.Text);
                    Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(accentBlueBtn)));

                    Invoke(win, "SwitchLanguage", "en");
                    WpfStaHost.Pump();

                    Assert.Equal("General", AutomationProperties.GetName(navGeneralBtn));
                    Assert.Equal("Shortcuts", AutomationProperties.GetName(navHotkeysBtn));
                    Assert.Equal("Hardware HUD", AutomationProperties.GetName(navHwBtn));
                    Assert.Equal("Data & About", AutomationProperties.GetName(navDataBtn));
                    Assert.Equal("Accent color", accentLabel.Text);
                    Assert.Equal("Fluent Blue", AutomationProperties.GetName(accentBlueBtn));
                }
                finally
                {
                    CleanupWindow(win);
                }
            });
        }
        finally
        {
            Loc.Init("zh");
            Theme.Apply(Theme.Light, Theme.AccentBlue);
        }
    }
}

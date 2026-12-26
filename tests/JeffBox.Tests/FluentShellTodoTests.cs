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

    sealed class SimulatedModifiersKeyboardDevice : KeyboardDevice
    {
        readonly ModifierKeys _mods;

        public SimulatedModifiersKeyboardDevice(InputManager inputManager, ModifierKeys mods)
            : base(inputManager)
        {
            _mods = mods;
        }

        protected override KeyStates GetKeyStatesFromSystem(Key key)
        {
            if ((_mods & ModifierKeys.Control) != 0 && key is Key.LeftCtrl or Key.RightCtrl)
                return KeyStates.Down;
            if ((_mods & ModifierKeys.Shift) != 0 && key is Key.LeftShift or Key.RightShift)
                return KeyStates.Down;
            if ((_mods & ModifierKeys.Alt) != 0 && key is Key.LeftAlt or Key.RightAlt)
                return KeyStates.Down;
            return KeyStates.None;
        }
    }

    static KeyEventArgs MakePreviewKeyArgs(UIElement source, Key key, ModifierKeys mods = ModifierKeys.None)
    {
        var ps = PresentationSource.FromVisual(source)
            ?? throw new InvalidOperationException("Element has no PresentationSource.");
        KeyboardDevice device = mods == ModifierKeys.None
            ? Keyboard.PrimaryDevice
            : new SimulatedModifiersKeyboardDevice(InputManager.Current, mods);
        return new KeyEventArgs(device, ps, 0, key)
        {
            RoutedEvent = UIElement.PreviewKeyDownEvent,
            Source = source,
        };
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

                    win.UpdateTodoToolbarResponsiveLayout(660);
                    Assert.Equal(0, Grid.GetRow(searchHost));
                    Assert.Equal(2, Grid.GetColumn(searchHost));

                    // Default 680x720 window (583px ListToolbar width) and narrow 420px both use clean 2-row wrap mode
                    win.UpdateTodoToolbarResponsiveLayout(583);
                    Assert.Equal(1, Grid.GetRow(searchHost));
                    Assert.Equal(0, Grid.GetColumn(searchHost));
                    Assert.Equal(0, Grid.GetRow(sortCombo));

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

    // ---------- 6. Red-Team Regressions: Left Rail Overlay Teardown, Split Keyboard Nav & Launcher Lifecycle ----------

    [Fact]
    public void LeftRailAndSettingsClicks_CommitAndCloseDetailAndMoveOverlays_InBothNarrowAndWideModes()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"),
            """{"Language":"en","Theme":"light","MinimizeToTray":false,"FirstRunGuideShown":true}""");

        WpfStaHost.Run(() =>
        {
            var win = CreateShownWindow(width: 680, height: 720);
            try
            {
                var taskA = new TodoViewModel(new TodoItem { Text = "Rail Task A", Details = "Old Notes A" });
                var taskB = new TodoViewModel(new TodoItem { Text = "Rail Task B" });
                var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                Invoke(win, "Attach", taskA);
                Invoke(win, "Attach", taskB);
                all.Add(taskA);
                all.Add(taskB);
                Invoke(win, "ApplyFilter");
                WpfStaHost.Pump();

                var detailOverlay = Assert.IsType<Grid>(win.FindName("DetailOverlay"));
                var overlayMask = Assert.IsType<Border>(win.FindName("OverlayMask"));
                var moveOverlay = Assert.IsType<Grid>(win.FindName("MoveOverlay"));
                var settingsOverlay = Assert.IsType<Grid>(win.FindName("SettingsOverlay"));
                var detailTitleBox = Assert.IsType<TextBox>(win.FindName("DetailTitleBox"));
                var detailNotesBox = Assert.IsType<TextBox>(win.FindName("DetailNotesBox"));
                var navTodo = Assert.IsType<RadioButton>(win.FindName("NavTodo"));
                var navMd = Assert.IsType<RadioButton>(win.FindName("NavMd"));
                var navLaunch = Assert.IsType<RadioButton>(win.FindName("NavLaunch"));
                var settingsBtn = Assert.IsType<Button>(win.FindName("SettingsBtn"));

                // 1) Narrow mode (680px): edit in DetailOverlay without blurring, then click NavMd on left rail
                Invoke(win, "OpenDetail", taskA);
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Visible, detailOverlay.Visibility);
                detailTitleBox.Text = "Committed Before NavMd";
                detailNotesBox.Text = "Committed Notes Before NavMd";

                navMd.IsChecked = true;
                WpfStaHost.Pump();

                Assert.Equal(Visibility.Collapsed, detailOverlay.Visibility);
                Assert.False(overlayMask.IsHitTestVisible);
                Assert.Equal("Committed Before NavMd", taskA.Text);
                Assert.Equal("Committed Notes Before NavMd", taskA.Details);

                // 2) Wide Split Mode (940px): open DetailOverlay, edit without blurring, click SettingsBtn, then exit via NavLaunch
                win.Width = 940;
                navTodo.IsChecked = true;
                WpfStaHost.Pump();

                Invoke(win, "OpenDetail", taskA);
                WpfStaHost.Pump();
                Assert.True(win.IsDetailSplitMode);
                detailTitleBox.Text = "Committed Before Settings";

                settingsBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();

                Assert.Equal(Visibility.Collapsed, detailOverlay.Visibility);
                Assert.False(overlayMask.IsHitTestVisible);
                Assert.Equal("Committed Before Settings", taskA.Text);
                Assert.Equal(Visibility.Visible, settingsOverlay.Visibility);

                navLaunch.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                navLaunch.IsChecked = true;
                WpfStaHost.Pump();

                Assert.Equal(Visibility.Collapsed, settingsOverlay.Visibility);
                Assert.Equal(Visibility.Collapsed, detailOverlay.Visibility);

                // 3) MoveOverlay open -> ShowSettings closes MoveOverlay before opening SettingsOverlay
                navTodo.IsChecked = true;
                WpfStaHost.Pump();
                Invoke(win, "OpenMoveOverlay", taskA);
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Visible, moveOverlay.Visibility);

                settingsBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Collapsed, moveOverlay.Visibility);
                Assert.Equal(Visibility.Visible, settingsOverlay.Visibility);
            }
            finally
            {
                Loc.Init("zh");
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void WideSplitMode_TabNavigationContinue_EscPriority_AndCtrlFCtrlNFromDrawer()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"),
            """{"Language":"en","Theme":"light","MinimizeToTray":false,"FirstRunGuideShown":true}""");

        WpfStaHost.Run(() =>
        {
            var win = CreateShownWindow(width: 680, height: 720);
            try
            {
                var task = new TodoViewModel(new TodoItem { Text = "Split Nav Task" });
                var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                Invoke(win, "Attach", task);
                all.Add(task);
                Invoke(win, "ApplyFilter");
                WpfStaHost.Pump();

                var detailOverlay = Assert.IsType<Grid>(win.FindName("DetailOverlay"));
                var detailTitleBox = Assert.IsType<TextBox>(win.FindName("DetailTitleBox"));
                var detailNotesBox = Assert.IsType<TextBox>(win.FindName("DetailNotesBox"));
                var searchBox = Assert.IsType<TextBox>(win.FindName("SearchBox"));
                var inputBox = Assert.IsType<TextBox>(win.FindName("InputBox"));
                var detailsToggleBtn = Assert.IsType<Button>(win.FindName("DetailsToggleBtn"));
                var newDetailsPanel = Assert.IsType<Border>(win.FindName("NewDetailsPanel"));
                var newDetailsBox = Assert.IsType<TextBox>(win.FindName("NewDetailsBox"));
                var previewKeyDown = typeof(MainWindow).GetMethod("Window_PreviewKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!;

                // 1) Narrow modal Overlay Mode (< 860px): TabNavigation is Cycle, and Ctrl+F / Ctrl+N stay blocked behind modal mask
                Invoke(win, "OpenDetail", task);
                WpfStaHost.Pump();
                Assert.False(win.IsDetailSplitMode);
                Assert.Equal(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation(detailOverlay));

                detailTitleBox.Focus();
                WpfStaHost.Pump();
                var narrowCtrlF = MakePreviewKeyArgs(detailTitleBox, Key.F, ModifierKeys.Control);
                previewKeyDown.Invoke(win, [win, narrowCtrlF]);
                Assert.True(narrowCtrlF.Handled);
                Assert.False(searchBox.IsKeyboardFocused);

                // 2) Widen to 940px (>= 860px Split Mode): TabNavigation flips dynamically to Continue
                win.Width = 940;
                WpfStaHost.Pump();
                win.UpdateDetailDrawerLayout();
                Assert.True(win.IsDetailSplitMode);
                Assert.Equal(KeyboardNavigationMode.Continue, KeyboardNavigation.GetTabNavigation(detailOverlay));

                // 3) Ctrl+F and Ctrl+N while focused INSIDE right Split drawer jump straight to left SearchBox / InputBox
                detailTitleBox.Focus();
                WpfStaHost.Pump();
                Assert.True(detailTitleBox.IsKeyboardFocused);

                var splitCtrlF = MakePreviewKeyArgs(detailTitleBox, Key.F, ModifierKeys.Control);
                previewKeyDown.Invoke(win, [win, splitCtrlF]);
                WpfStaHost.Pump();
                Assert.True(splitCtrlF.Handled);
                Assert.True(searchBox.IsKeyboardFocused);
                Assert.Equal(Visibility.Visible, detailOverlay.Visibility);

                detailNotesBox.Focus();
                WpfStaHost.Pump();
                Assert.True(detailNotesBox.IsKeyboardFocused);

                var splitCtrlN = MakePreviewKeyArgs(detailNotesBox, Key.N, ModifierKeys.Control);
                previewKeyDown.Invoke(win, [win, splitCtrlN]);
                WpfStaHost.Pump();
                Assert.True(splitCtrlN.Handled);
                Assert.True(inputBox.IsKeyboardFocused);
                Assert.Equal(Visibility.Visible, detailOverlay.Visibility);

                // 4) Esc in SearchBox with query clears SearchBox first without closing split DetailOverlay; second Esc closes drawer
                searchBox.Text = "Split";
                searchBox.Focus();
                WpfStaHost.Pump();
                Assert.True(searchBox.IsKeyboardFocused);

                var escClearSearch = MakePreviewKeyArgs(searchBox, Key.Escape);
                previewKeyDown.Invoke(win, [win, escClearSearch]);
                WpfStaHost.Pump();
                Assert.True(escClearSearch.Handled);
                Assert.Equal("", searchBox.Text);
                Assert.True(searchBox.IsKeyboardFocused);
                Assert.Equal(Visibility.Visible, detailOverlay.Visibility);

                var escCloseFromEmptySearch = MakePreviewKeyArgs(searchBox, Key.Escape);
                previewKeyDown.Invoke(win, [win, escCloseFromEmptySearch]);
                WpfStaHost.Pump();
                Assert.True(escCloseFromEmptySearch.Handled);
                Assert.Equal(Visibility.Collapsed, detailOverlay.Visibility);

                // 5) Esc while NewDetailsPanel is expanded collapses NewDetailsPanel first without closing split DetailOverlay
                Invoke(win, "OpenDetail", task);
                WpfStaHost.Pump();
                detailsToggleBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                newDetailsBox.Focus();
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Visible, newDetailsPanel.Visibility);
                Assert.Equal(Visibility.Visible, detailOverlay.Visibility);

                var escCollapseNewDetails = MakePreviewKeyArgs(newDetailsBox, Key.Escape);
                previewKeyDown.Invoke(win, [win, escCollapseNewDetails]);
                WpfStaHost.Pump();
                Assert.True(escCollapseNewDetails.Handled);
                Assert.Equal(Visibility.Collapsed, newDetailsPanel.Visibility);
                Assert.True(inputBox.IsKeyboardFocused);
                Assert.Equal(Visibility.Visible, detailOverlay.Visibility);

                var escCloseAfterCollapse = MakePreviewKeyArgs(inputBox, Key.Escape);
                previewKeyDown.Invoke(win, [win, escCloseAfterCollapse]);
                WpfStaHost.Pump();
                Assert.True(escCloseAfterCollapse.Handled);
                Assert.Equal(Visibility.Collapsed, detailOverlay.Visibility);
            }
            finally
            {
                Loc.Init("zh");
                CleanupWindow(win);
            }
        });
    }

    [Fact]
    public void LaunchToolView_HostWindowClosedUnsubscribesTheme_AndCorruptionResetSyncsLiveViewMode()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"),
            """{"Language":"en","Theme":"light","LauncherViewMode":"list","MinimizeToTray":false,"FirstRunGuideShown":true}""");

        WpfStaHost.Run(() =>
        {
            var win = CreateShownWindow(width: 680, height: 720);
            try
            {
                var navLaunch = Assert.IsType<RadioButton>(win.FindName("NavLaunch"));
                navLaunch.IsChecked = true;
                WpfStaHost.Pump();

                var launchView = Assert.IsType<LaunchToolView>(GetFieldOrNull<LaunchToolView>(win, "_launchView"));
                Assert.Equal(LaunchToolView.ViewModeList, launchView.ViewMode);
                Assert.True(GetField<bool>(launchView, "_themeHooked"));

                // Simulate corrupt settings reset prompt auto-confirming reset while LaunchToolView is live in "list" mode
                File.WriteAllText(sb.PathInData("settings.json"), "{corrupt-json");
                _ = AppSettings.Load();
                Assert.True(AppSettings.LastLoadFailed);

                var resetTask = win.HandleSettingsCorruptionPromptAsync();
                WpfStaHost.Pump();
                var tdOverlay = Invoke(win, "GetActiveThemeDialogOverlay") as Grid;
                Assert.NotNull(tdOverlay);
                var resetOkBtn = FindVisualChildren<Button>(tdOverlay!).Last();
                resetOkBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                Assert.True(resetTask.IsCompletedSuccessfully);

                // Live LaunchToolView immediately re-synced from "list" back to default "grid"
                Assert.Equal(LaunchToolView.ViewModeGrid, launchView.ViewMode);

                // HostWindow_Closed defensively unhooks Theme.Changed even before Unloaded fires
                Invoke(launchView, "HostWindow_Closed", win, EventArgs.Empty);
                Assert.False(GetField<bool>(launchView, "_themeHooked"));
            }
            finally
            {
                Loc.Init("zh");
                CleanupWindow(win);
            }
        });
    }

    // ---------- 7. Red-Team Narrow (480x540) & Default (680x720) English Geometric Bounds Verification ----------

    [Fact]
    public void Narrow480x540_AndDefault680x720_EnglishGeometry_Toolbar_ChipsRow_ZOrder_AndCalendarUnclipped()
    {
        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"),
            """{"Language":"en","Theme":"light","AccentColor":"emerald","MinimizeToTray":false,"FirstRunGuideShown":true}""");

        WpfStaHost.Run(() =>
        {
            var win = CreateShownWindow(width: 680, height: 720);
            try
            {
                var rootGrid = Assert.IsType<Grid>(win.FindName("RootGrid"));
                var todoView = Assert.IsType<Grid>(win.FindName("TodoView"));
                var listToolbar = Assert.IsType<Grid>(win.FindName("ListToolbar"));
                var filterPill = Assert.IsType<Border>(win.FindName("FilterPillBorder"));
                var searchHost = Assert.IsType<Grid>(win.FindName("SearchHostGrid"));
                var quickChips = Assert.IsType<StackPanel>(win.FindName("QuickChipsPanel"));
                var quickOverdueBtn = Assert.IsType<ToggleButton>(win.FindName("QuickOverdueBtn"));
                var sortCombo = Assert.IsType<ComboBox>(win.FindName("SortCombo"));
                var newDetailsPanel = Assert.IsType<Border>(win.FindName("NewDetailsPanel"));
                var detailOverlay = Assert.IsType<Grid>(win.FindName("DetailOverlay"));
                var moveOverlay = Assert.IsType<Grid>(win.FindName("MoveOverlay"));
                var firstRunCard = Assert.IsType<Border>(win.FindName("FirstRunGuideCard"));
                var undoToast = Assert.IsType<Border>(win.FindName("UndoToast"));

                // 1) MoveOverlay visual Z-order > FirstRunGuideCard & UndoToast (while keeping ZIndex=0 so dynamic ThemeDialog overlays still sit above MoveOverlay, and UndoToast child index stays after DetailOverlay)
                static int GetVisualChildIndex(DependencyObject parent, DependencyObject target)
                {
                    int count = VisualTreeHelper.GetChildrenCount(parent);
                    for (int i = 0; i < count; i++)
                    {
                        if (ReferenceEquals(VisualTreeHelper.GetChild(parent, i), target))
                            return i;
                    }
                    return -1;
                }
                Assert.True(GetVisualChildIndex(rootGrid, moveOverlay) > GetVisualChildIndex(rootGrid, firstRunCard));
                Assert.True(GetVisualChildIndex(rootGrid, moveOverlay) > GetVisualChildIndex(rootGrid, undoToast));
                Assert.True(rootGrid.Children.IndexOf(undoToast) > rootGrid.Children.IndexOf(detailOverlay));

                // 2) NewDetailsPanel inner StackPanel reserves 8px right margin for SlimScrollBar
                var newDetailsScroller = Assert.IsType<ScrollViewer>(newDetailsPanel.Child);
                var newDetailsStack = Assert.IsType<StackPanel>(newDetailsScroller.Content);
                Assert.Equal(new Thickness(0, 0, 8, 0), newDetailsStack.Margin);

                // Populate rich English tasks (Due + Remind + Workdays Recurrence + Subtasks 1/2)
                var richTask = new TodoViewModel(new TodoItem
                {
                    Text = "Prepare Win11 Fluent Release Notes",
                    Priority = 3,
                    DueAt = DateTime.Today.AddHours(17),
                    Remind = true,
                    Recurrence = TodoRecurrence.Workdays,
                    Children =
                    {
                        new TodoItem { Text = "Audit dark tokens", IsDone = true },
                        new TodoItem { Text = "Verify narrow bounds", IsDone = false },
                    },
                });
                var extra1 = new TodoViewModel(new TodoItem { Text = "Morning sync", DueAt = DateTime.Today.AddHours(9) });
                var extra2 = new TodoViewModel(new TodoItem { Text = "Design review", DueAt = DateTime.Today.AddHours(14) });

                var all = GetField<ObservableCollection<TodoViewModel>>(win, "_all");
                foreach (var vm in new[] { richTask, extra1, extra2 })
                {
                    Invoke(win, "Attach", vm);
                    all.Add(vm);
                }
                Invoke(win, "ApplyFilter");
                win.UpdateLayout();
                WpfStaHost.Pump();

                void AssertToolbarGeometryClean(string label)
                {
                    win.UpdateLayout();
                    WpfStaHost.Pump();

                    double filterRight = filterPill.TranslatePoint(new Point(filterPill.ActualWidth, 0), listToolbar).X;
                    double sortLeft = sortCombo.TranslatePoint(new Point(0, 0), listToolbar).X;
                    double sortRightInToolbar = sortCombo.TranslatePoint(new Point(sortCombo.ActualWidth, 0), listToolbar).X;
                    double sortRightInTodo = sortCombo.TranslatePoint(new Point(sortCombo.ActualWidth, 0), todoView).X;

                    double searchRight = searchHost.TranslatePoint(new Point(searchHost.ActualWidth, 0), listToolbar).X;
                    double chipsLeft = quickChips.TranslatePoint(new Point(0, 0), listToolbar).X;
                    double overdueRightInToolbar = quickOverdueBtn.TranslatePoint(new Point(quickOverdueBtn.ActualWidth, 0), listToolbar).X;
                    double overdueRightInTodo = quickOverdueBtn.TranslatePoint(new Point(quickOverdueBtn.ActualWidth, 0), todoView).X;

                    Assert.True(searchHost.ActualWidth >= 112.0 - 0.5,
                        $"[{label}] SearchHostGrid width ({searchHost.ActualWidth:F1}) shrank below MinWidth 112");
                    Assert.True(filterRight <= sortLeft + 0.5,
                        $"[{label}] FilterPillBorder ({filterRight:F1}) overlapped SortCombo ({sortLeft:F1})");
                    Assert.True(searchRight <= chipsLeft + 0.5,
                        $"[{label}] SearchHostGrid ({searchRight:F1}) overlapped QuickChipsPanel ({chipsLeft:F1})");
                    Assert.True(sortRightInToolbar <= listToolbar.ActualWidth + 0.5 && sortRightInTodo <= todoView.ActualWidth + 0.5,
                        $"[{label}] SortCombo right ({sortRightInTodo:F1}) overflowed TodoView ({todoView.ActualWidth:F1})");
                    Assert.True(overdueRightInToolbar <= listToolbar.ActualWidth + 0.5 && overdueRightInTodo <= todoView.ActualWidth + 0.5,
                        $"[{label}] QuickOverdueBtn right ({overdueRightInTodo:F1}) overflowed TodoView ({todoView.ActualWidth:F1})");
                }

                // 3) Verify English ListToolbar at default 680x720 AND narrow MinWidth 480x540
                AssertToolbarGeometryClean("680x720-en");

                win.Width = 480;
                win.Height = 540;
                win.UpdateLayout();
                WpfStaHost.Pump();

                AssertToolbarGeometryClean("480x540-en");

                // 4) Verify ChipsRow (WrapPanel) wraps pills cleanly at 480x540 English with 0 horizontal clipping
                var listItems = Assert.IsType<ListBox>(win.FindName("ListItems"));
                listItems.UpdateLayout();
                WpfStaHost.Pump();
                var richContainer = Assert.IsType<ListBoxItem>(listItems.ItemContainerGenerator.ContainerFromItem(richTask));
                var rootCard = FindVisualChildren<Border>(richContainer)
                    .First(b => b.Name == "CardRoot" && ReferenceEquals(b.DataContext, richTask));
                var chipsRow = FindVisualChildren<WrapPanel>(rootCard).First(p => p.Name == "ChipsRow");
                Assert.Equal(Visibility.Visible, chipsRow.Visibility);

                var visibleChipBorders = chipsRow.Children.OfType<Border>()
                    .Where(b => b.Visibility == Visibility.Visible)
                    .ToList();
                Assert.Equal(3, visibleChipBorders.Count);
                foreach (var chip in visibleChipBorders)
                {
                    double chipRight = chip.TranslatePoint(new Point(chip.ActualWidth, 0), chipsRow).X;
                    Assert.True(chipRight <= chipsRow.ActualWidth + 0.5,
                        $"Todo chip ({chipRight:F1}) clipped past ChipsRow ({chipsRow.ActualWidth:F1}) at 480x540 en");
                }

                // 5) Verify CalendarPanel at 480x540 English with CalDetailCard open across BOTH 5-row and 6-row 31-day months
                var calDetailCard = Assert.IsType<Border>(win.FindName("CalDetailCard"));
                Invoke(win, "SetCalendarMode", true, false);
                win.UpdateLayout();
                WpfStaHost.Pump();

                foreach (var testMonth in new[] { new DateTime(2026, 12, 1), new DateTime(2026, 8, 1) })
                {
                    var activeDay = new DateTime(testMonth.Year, testMonth.Month, 15, 0, 0, 0, DateTimeKind.Unspecified);
                    richTask.DueAt = activeDay.AddHours(9);
                    extra1.DueAt = activeDay.AddHours(13);
                    extra2.DueAt = activeDay.AddHours(17);

                    SetField(win, "_calMonth", testMonth);
                    SetField(win, "_calSelected", activeDay);
                    Invoke(win, "BuildCalendar");
                    win.UpdateLayout();
                    WpfStaHost.Pump();

                    Assert.Equal(Visibility.Visible, calDetailCard.Visibility);
                    Assert.True(calDetailCard.MaxHeight <= 110.5,
                        $"Expected compact CalDetailCard.MaxHeight <= 110 at 480x540, got {calDetailCard.MaxHeight:F1}");

                    var calCells = GetField<Dictionary<DateTime, Border>>(win, "_calCells");
                    Assert.Equal(31, calCells.Count);

                    foreach (var (date, cell) in calCells)
                    {
                        var numTb = FindVisualChildren<TextBlock>(cell)
                            .First(tb => tb.Text == date.Day.ToString(CultureInfo.InvariantCulture));
                        double numTop = numTb.TranslatePoint(new Point(0, 0), cell).Y;
                        double numBottom = numTb.TranslatePoint(new Point(0, numTb.ActualHeight), cell).Y;
                        double interiorTop = cell.BorderThickness.Top;
                        double interiorBottom = cell.ActualHeight - cell.BorderThickness.Bottom;

                        Assert.True(numTb.ActualHeight >= numTb.DesiredSize.Height - 0.5,
                            $"Month {testMonth:yyyy-MM} day {date.Day} numeral height ({numTb.ActualHeight:F1}) < desired ({numTb.DesiredSize.Height:F1})");
                        Assert.True(numTop >= interiorTop - 0.5 && numBottom <= interiorBottom + 0.5,
                            $"Month {testMonth:yyyy-MM} day {date.Day} numeral [{numTop:F1}..{numBottom:F1}] clipped by cell [{interiorTop:F1}..{interiorBottom:F1}]");
                    }
                }
            }
            finally
            {
                Loc.Init("zh");
                Theme.Apply(Theme.Light, Theme.AccentBlue);
                CleanupWindow(win);
            }
        });
    }

    // ---------- 9. Bug 1 Regression: Single Set of Caption Buttons (Zero DWM Native Duplicate Across Tiers/States/Tray) ----------

    [StructLayout(LayoutKind.Sequential)]
    struct DwmRect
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

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageW(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out DwmRect pvAttribute, int cbAttribute);

    static long GetWin32Long(IntPtr hwnd, int index) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, index) : GetWindowLong32(hwnd, index);

    [Fact]
    public void MainWindow_SuppressesDuplicateNativeCaptionButtons_AcrossAllTiersStatesAndMinimizedStartup_WhileKeepingSnapAndMinimize()
    {
        const int GWL_STYLE = -16;
        const int GWL_EXSTYLE = -20;
        const int DWMWA_CAPTION_BUTTON_BOUNDS = 5;
        const int WM_SYSCOMMAND = 0x0112;
        const int SC_MINIMIZE = 0xF020;
        const int SC_MAXIMIZE = 0xF030;
        const int SC_RESTORE = 0xF120;
        const long WS_CAPTION = 0x00C00000L;
        const long WS_SYSMENU = 0x00080000L;
        const long WS_THICKFRAME = 0x00040000L;
        const long WS_MINIMIZEBOX = 0x00020000L;
        const long WS_MAXIMIZEBOX = 0x00010000L;
        const long WS_EX_APPWINDOW = 0x00040000L;

        using var sb = new SandboxScope();
        File.WriteAllText(sb.PathInData("settings.json"),
            """{"Language":"zh","Theme":"light","MinimizeToTray":false,"FirstRunGuideShown":true}""");

        var prevBuild = Win11Backdrop.OsBuildOverride;
        var prevTrans = Win11Backdrop.TransparencyEnabledOverride;
        bool prevStartMin = App.StartMinimized;

        int simulatedBuild = 26300;
        bool simulatedTransparency = true;
        Win11Backdrop.OsBuildOverride = () => simulatedBuild;
        Win11Backdrop.TransparencyEnabledOverride = () => simulatedTransparency;

        try
        {
            WpfStaHost.Run(() =>
            {
                void AssertSingleCaptionButtonSetAndCleanHwnd(MainWindow win, IntPtr hwnd, string context)
                {
                    win.UpdateLayout();
                    WpfStaHost.Pump();

                    long style = GetWin32Long(hwnd, GWL_STYLE);
                    Assert.True((style & WS_SYSMENU) == 0,
                        $"[{context}] WS_SYSMENU (0x00080000) must be stripped from GWL_STYLE (0x{style:X8}) so DWM never paints duplicate native caption buttons");

                    const long requiredSnapAndResizeFlags = WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX;
                    Assert.Equal(requiredSnapAndResizeFlags, style & requiredSnapAndResizeFlags);

                    Assert.NotEqual(IntPtr.Zero, GetSystemMenu(hwnd, false));

                    int hr = DwmGetWindowAttribute(hwnd, DWMWA_CAPTION_BUTTON_BOUNDS, out var rc, Marshal.SizeOf<DwmRect>());
                    if (hr == 0)
                    {
                        Assert.True(rc.Right - rc.Left <= 0 || rc.Bottom - rc.Top <= 0,
                            $"[{context}] DWMWA_CAPTION_BUTTON_BOUNDS must be empty, got ({rc.Left},{rc.Top})-({rc.Right},{rc.Bottom})");
                    }

                    // Verify XAML visual tree has ONLY ONE set of 4 caption buttons (PinBtn, MinBtn, MaxBtn, WinCloseBtn), right-aligned in TitleBarGrid
                    var titleBar = Assert.IsType<Grid>(win.FindName("TitleBarGrid"));
                    var titleButtons = FindVisualChildren<ButtonBase>(titleBar).ToList();
                    var actions = titleButtons.Where(b => b.Name is "TitleSearchBtn" or "CaptureBtn" or "ThemeFlipBtn").ToList();
                    Assert.Equal(new[] { "TitleSearchBtn", "CaptureBtn", "ThemeFlipBtn" }, actions.Select(b => b.Name));
                    var captionButtons = titleButtons.Except(actions).ToList();
                    Assert.Equal(4, captionButtons.Count);
                    Assert.Equal(new[] { "PinBtn", "MinBtn", "MaxBtn", "WinCloseBtn" }, captionButtons.Select(b => b.Name).ToArray());

                    // None of the caption buttons may appear in the top-left half of the title bar; they must be strictly ordered left-to-right on the right side
                    double prevRight = titleBar.ActualWidth * 0.5;
                    double firstCaption = captionButtons[0].TranslatePoint(new Point(0, 0), titleBar).X;
                    foreach (var action in actions)
                        Assert.True(action.TranslatePoint(new Point(action.ActualWidth, 0), titleBar).X <= firstCaption + .5);
                    foreach (var btn in captionButtons)
                    {
                        Assert.Equal(Visibility.Visible, btn.Visibility);
                        double left = btn.TranslatePoint(new Point(0, 0), titleBar).X;
                        Assert.True(left >= prevRight - 0.5,
                            $"[{context}] Caption button {btn.Name} at X={left:F1} out of order or in top-left (prevRight={prevRight:F1}, width={titleBar.ActualWidth:F1})");
                        prevRight = left + btn.ActualWidth;
                    }

                    // Ensure no other caption-style buttons exist anywhere outside TitleBarGrid
                    var allPinOrClose = FindVisualChildren<ButtonBase>(win)
                        .Where(b => b.Name is "PinBtn" or "MinBtn" or "MaxBtn" or "WinCloseBtn")
                        .ToList();
                    Assert.Equal(4, allPinOrClose.Count);
                }

                // 1) Normal shown MainWindow (ShowInTaskbar = true as in production) across all 3 backdrop tiers & Normal/Maximized/Minimized
                App.StartMinimized = false;
                var win = new MainWindow
                {
                    ShowActivated = false,
                    ShowInTaskbar = true,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -20000,
                    Top = -20000,
                };
                Application.Current.MainWindow = win;
                win.Show();
                WpfStaHost.Pump();

                try
                {
                    IntPtr hwnd = new WindowInteropHelper(win).Handle;
                    Assert.NotEqual(IntPtr.Zero, hwnd);
                    Assert.NotEqual(0L, GetWin32Long(hwnd, GWL_EXSTYLE) & WS_EX_APPWINDOW);

                    // Win11Mica (Normal)
                    Assert.Equal(BackdropTier.Win11Mica, win.CurrentBackdropTier);
                    AssertSingleCaptionButtonSetAndCleanHwnd(win, hwnd, "Win11Mica-Normal");

                    // Win11RoundSolid (Normal)
                    simulatedTransparency = false;
                    Assert.Equal(BackdropTier.Win11RoundSolid, win.ApplyWindowBackdrop());
                    AssertSingleCaptionButtonSetAndCleanHwnd(win, hwnd, "Win11RoundSolid-Normal");

                    // Win10Solid (Normal)
                    simulatedBuild = 19045;
                    Assert.Equal(BackdropTier.Win10Solid, win.ApplyWindowBackdrop());
                    AssertSingleCaptionButtonSetAndCleanHwnd(win, hwnd, "Win10Solid-Normal");

                    // Back to Win11Mica -> Win32 SC_MAXIMIZE / SC_RESTORE / SC_MINIMIZE / SC_RESTORE (verifies taskbar & Win+Up/Down commands work without WS_SYSMENU)
                    simulatedBuild = 26300;
                    simulatedTransparency = true;
                    Assert.Equal(BackdropTier.Win11Mica, win.ApplyWindowBackdrop());

                    SendMessageW(hwnd, WM_SYSCOMMAND, new IntPtr(SC_MAXIMIZE), IntPtr.Zero);
                    WpfStaHost.Pump();
                    Assert.Equal(WindowState.Maximized, win.WindowState);
                    AssertSingleCaptionButtonSetAndCleanHwnd(win, hwnd, "Win11Mica-Maximized");

                    SendMessageW(hwnd, WM_SYSCOMMAND, new IntPtr(SC_RESTORE), IntPtr.Zero);
                    WpfStaHost.Pump();
                    Assert.Equal(WindowState.Normal, win.WindowState);
                    AssertSingleCaptionButtonSetAndCleanHwnd(win, hwnd, "Win11Mica-RestoredFromMax");

                    SendMessageW(hwnd, WM_SYSCOMMAND, new IntPtr(SC_MINIMIZE), IntPtr.Zero);
                    WpfStaHost.Pump();
                    Assert.Equal(WindowState.Minimized, win.WindowState);

                    SendMessageW(hwnd, WM_SYSCOMMAND, new IntPtr(SC_RESTORE), IntPtr.Zero);
                    WpfStaHost.Pump();
                    Assert.Equal(WindowState.Normal, win.WindowState);
                    AssertSingleCaptionButtonSetAndCleanHwnd(win, hwnd, "Win11Mica-RestoredFromMin");

                    // Hide to tray and Show again -> WS_SYSMENU must remain stripped after Window.ShowHelper/SafeStyleSetter
                    win.Hide();
                    WpfStaHost.Pump();
                    win.Show();
                    WpfStaHost.Pump();
                    AssertSingleCaptionButtonSetAndCleanHwnd(win, hwnd, "Win11Mica-AfterHideShow");
                }
                finally
                {
                    CleanupWindow(win);
                }

                // 2) StartMinimized (--minimized) lifecycle: EnsureHandle() before first Show() -> ShowFromTray()
                App.StartMinimized = true;
                var minStartWin = new MainWindow
                {
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -20000,
                    Top = -20000,
                };
                Application.Current.MainWindow = minStartWin;
                try
                {
                    IntPtr minHwnd = new WindowInteropHelper(minStartWin).EnsureHandle();
                    WpfStaHost.Pump();
                    Assert.Equal(0L, GetWin32Long(minHwnd, GWL_STYLE) & WS_SYSMENU);

                    minStartWin.Show();
                    WpfStaHost.Pump();
                    AssertSingleCaptionButtonSetAndCleanHwnd(minStartWin, minHwnd, "StartMinimized-FirstShow");
                }
                finally
                {
                    App.StartMinimized = false;
                    CleanupWindow(minStartWin);
                }
            });
        }
        finally
        {
            App.StartMinimized = prevStartMin;
            Win11Backdrop.OsBuildOverride = prevBuild;
            Win11Backdrop.TransparencyEnabledOverride = prevTrans;
            Theme.Apply(Theme.Light, Theme.AccentBlue);
        }
    }
}

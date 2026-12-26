using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using DataFormats = System.Windows.DataFormats;
using DataObject = System.Windows.DataObject;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ListBox = System.Windows.Controls.ListBox;
using ListBoxItem = System.Windows.Controls.ListBoxItem;
using Point = System.Windows.Point;
using TextBox = System.Windows.Controls.TextBox;

namespace JeffBox.Tests;

public class FluentLauncherTests
{
    sealed class FluentLauncherScope : IDisposable
    {
        readonly SandboxScope _sandbox = new();
        readonly string _prevMode;
        readonly string _prevAccent;
        readonly string _prevLang;

        public string DataDir => _sandbox.DataDir;
        public string tempDir => _sandbox.TempDir;
        public string PathInData(string rel) => _sandbox.PathInData(rel);

        public FluentLauncherScope(string lang = "zh", string theme = Theme.Light)
        {
            _prevMode = Theme.RequestedMode;
            _prevAccent = Theme.RequestedAccent;
            _prevLang = Loc.Lang;
            LauncherStorage.ResetForTests();
            IconExtract.ResetForTests();
            AppSettings.ResetCurrentForTests();
            Loc.Init(lang);
            WpfStaHost.Run(() =>
            {
                Theme.EnsureRegistered();
                Theme.Apply(theme, Theme.AccentBlue);
            });
        }

        public void Dispose()
        {
            LaunchToolView.StartProcessForTests = null;
            WpfStaHost.Run(() =>
            {
                while (ThemeDialog.TryHandleEscape()) { }
                Theme.Apply(_prevMode, _prevAccent);
                WpfStaHost.Pump();
            });
            Loc.Init(_prevLang);
            LauncherStorage.ResetForTests();
            IconExtract.ResetForTests();
            AppSettings.ResetCurrentForTests();
            _sandbox.Dispose();
        }
    }

    static Window CreateHostWindow(LaunchToolView view, double width = 640, double height = 680)
    {
        var win = new Window
        {
            Width = width,
            Height = height,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
            Content = new Grid(),
        };
        ((Grid)win.Content).Children.Add(view);
        Application.Current.MainWindow = win;
        win.Show();
        WpfStaHost.Pump();
        view.UpdateLayout();
        return win;
    }

    static void CloseHostWindow(Window win)
    {
        while (ThemeDialog.TryHandleEscape()) { }
        win.Close();
        WpfStaHost.Pump();
    }

    static T FindControl<T>(LaunchToolView view, string name) where T : class
    {
        var obj = view.FindName(name) as T;
        Assert.NotNull(obj);
        return obj!;
    }

    static T? FindDescendantByName<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T fe && fe.Name == name)
                return fe;
            var nested = FindDescendantByName<T>(child, name);
            if (nested != null)
                return nested;
        }
        return null;
    }

    static void SetArgProp(object args, string name, object value)
    {
        var type = args.GetType();
        var prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (prop?.GetSetMethod(true) != null)
        {
            prop.SetValue(args, value);
            return;
        }
        var fieldName = $"_{char.ToLowerInvariant(name[0])}{name[1..]}";
        for (var t = type; t != null; t = t.BaseType)
        {
            var field = t.GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null)
            {
                field.SetValue(args, value);
                return;
            }
        }
        throw new MissingFieldException(type.Name, fieldName);
    }

    static void RaiseKey(UIElement target, RoutedEvent routedEvent, Key key)
    {
        var src = PresentationSource.FromVisual(target) ?? throw new InvalidOperationException("Element has no PresentationSource");
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, src, Environment.TickCount, key)
        {
            RoutedEvent = routedEvent,
        };
        target.RaiseEvent(args);
    }

    static void RaiseMouseButton(UIElement target, RoutedEvent routedEvent, MouseButton button,
        UIElement? originalSource = null, int clickCount = 1)
    {
        _ = PresentationSource.FromVisual(target) ?? throw new InvalidOperationException("Element has no PresentationSource");
        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, button)
        {
            RoutedEvent = routedEvent,
        };
        SetArgProp(args, "ClickCount", clickCount);
        if (originalSource != null)
            SetArgProp(args, "OriginalSource", originalSource);
        target.RaiseEvent(args);
    }

    static DragEventArgs CreateDragEventArgs(DataObject data, RoutedEvent routedEvent, DependencyObject target, UIElement originalSource)
    {
        var args = (DragEventArgs)Activator.CreateInstance(
            typeof(DragEventArgs),
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null,
            [data, DragDropKeyStates.LeftMouseButton, DragDropEffects.Copy | DragDropEffects.Move, target, new Point(16, 16)],
            null)!;
        args.RoutedEvent = routedEvent;
        SetArgProp(args, "OriginalSource", originalSource);
        return args;
    }

    static BitmapSource CreateSolidIconBitmap(Color color)
    {
        var wb = new WriteableBitmap(32, 32, 96, 96, PixelFormats.Bgra32, null);
        var pixels = new byte[32 * 32 * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = color.A;
        }
        wb.WritePixels(new Int32Rect(0, 0, 32, 32), pixels, 32 * 4, 0);
        wb.Freeze();
        return wb;
    }

    [Fact]
    public void SearchFirstHeader_CommandBar_AndFluentEditInputs_HonorTokensFocusBarAndA11y()
    {
        using var scope = new FluentLauncherScope();

        WpfStaHost.Run(() =>
        {
            var view = new LaunchToolView();
            var win = CreateHostWindow(view);
            try
            {
                var searchBorder = FindControl<Border>(view, "SearchBarBorder");
                var searchFocusBar = FindControl<Border>(view, "SearchFocusBar");
                var searchIcon = FindControl<TextBlock>(view, "SearchIconTb");
                var searchBox = FindControl<TextBox>(view, "SearchBox");
                var cmdBar = FindControl<Border>(view, "CommandBarBorder");
                var addBtn = FindControl<Button>(view, "AddBtn");
                var sortBtn = FindControl<Button>(view, "SortBtn");
                var editBtn = FindControl<Button>(view, "EditBtn");
                var deleteBtn = FindControl<Button>(view, "DeleteBtn");
                var gridBtn = FindControl<Button>(view, "ViewGridBtn");
                var listBtn = FindControl<Button>(view, "ViewListBtn");

                // Search-first hierarchy: SearchBarBorder sits at row 0 above CommandBarBorder at row 1
                Assert.Equal(0, Grid.GetRow(searchBorder));
                Assert.Equal(1, Grid.GetRow(cmdBar));
                Assert.Equal(new CornerRadius(8), searchBorder.CornerRadius);
                Assert.Equal(new Thickness(1), searchBorder.BorderThickness);
                Assert.Equal(Colors.Transparent, Assert.IsType<SolidColorBrush>(cmdBar.Background).Color);
                Assert.Equal(new Thickness(0), cmdBar.BorderThickness);

                // Unfocused SearchFocusBar is Transparent; focusing SearchBox lights up 2px Accent bar & Accent search glyph
                Assert.True(addBtn.Focus());
                WpfStaHost.Pump();
                Assert.False(searchBorder.IsKeyboardFocusWithin);
                Assert.Equal(Colors.Transparent, ((SolidColorBrush)searchFocusBar.Background).Color);

                Assert.True(searchBox.Focus());
                WpfStaHost.Pump();
                Assert.True(searchBorder.IsKeyboardFocusWithin);
                Assert.Equal(2.0, searchFocusBar.Height);
                Assert.Equal(Theme.Color("Accent", Theme.Light), ((SolidColorBrush)searchFocusBar.Background).Color);
                Assert.Equal(Theme.Color("Accent", Theme.Light), ((SolidColorBrush)searchIcon.Foreground).Color);

                // Verified Win10 + Win11 shared IconFont glyphs
                Assert.Equal("\uE721", searchIcon.Text);
                Assert.Equal("\uE710", addBtn.Tag);
                Assert.Equal("\uE8CB", sortBtn.Tag);
                Assert.Equal("\uE70F", editBtn.Tag);
                Assert.Equal("\uE74D", deleteBtn.Tag);
                Assert.Equal("\uF0E2", gridBtn.Uid);
                Assert.Equal("\uE8FD", listBtn.Uid);

                // Full button accessibility in both zh and en
                string[] allButtons =
                [
                    "AddBtn", "SortBtn", "EditBtn", "DeleteBtn", "ViewGridBtn", "ViewListBtn",
                    "SearchClearBtn", "AddCatBtn", "BrowseAppBtn", "BrowseFolderBtn",
                    "BrowseWorkDirBtn", "IconClearBtn", "IconPickBtn", "EditCancelBtn", "EditOkBtn",
                ];
                foreach (var lang in new[] { "zh", "en" })
                {
                    Loc.SetLang(lang);
                    view.RefreshLocale();
                    WpfStaHost.Pump();

                    foreach (var btnName in allButtons)
                    {
                        var btn = FindControl<Button>(view, btnName);
                        Assert.True(btn.Focusable, $"{btnName} ({lang}) must be focusable");
                        Assert.NotNull(btn.FocusVisualStyle);
                        Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(btn)),
                            $"{btnName} ({lang}) must have AutomationProperties.Name");
                    }
                }

                // EditPanel inputs use Fluent 1px border + 2px bottom Accent FocusBar when focused
                addBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                var editPanel = FindControl<Border>(view, "EditPanel");
                Assert.Equal(Visibility.Visible, editPanel.Visibility);
                Assert.Equal(new CornerRadius(8), editPanel.CornerRadius);
                Assert.Equal(new Thickness(1), editPanel.BorderThickness);

                var pathBox = FindControl<TextBox>(view, "PathBox");
                pathBox.ApplyTemplate();
                var inputBd = (Border)pathBox.Template.FindName("Bd", pathBox);
                var inputFocusBar = (Border)pathBox.Template.FindName("FocusBar", pathBox);
                Assert.Equal(new Thickness(1), inputBd.BorderThickness);
                Assert.Equal(Colors.Transparent, ((SolidColorBrush)inputFocusBar.Background).Color);

                Assert.True(pathBox.Focus());
                WpfStaHost.Pump();
                Assert.Equal(2.0, inputFocusBar.Height);
                Assert.Equal(Theme.Color("Accent", Theme.Light), ((SolidColorBrush)inputFocusBar.Background).Color);
            }
            finally
            {
                CloseHostWindow(win);
            }
        });
    }

    [Fact]
    public void FluentCategoryTabs_ShowSelectedPillIndicator_AndAccentHighlightOnDragOver()
    {
        using var scope = new FluentLauncherScope();
        LauncherStorage.Save(new LauncherData
        {
            Categories =
            [
                new LaunchCategory { Id = "c1", Name = "常用", Items = [new LaunchItem { Name = "NP", Path = "notepad" }] },
                new LaunchCategory { Id = "c2", Name = "开发", Items = [] },
            ],
        });

        WpfStaHost.Run(() =>
        {
            var view = new LaunchToolView();
            var win = CreateHostWindow(view);
            try
            {
                var cats = FindControl<ListBox>(view, "Cats");
                var tab0 = (ListBoxItem)cats.ItemContainerGenerator.ContainerFromIndex(0);
                var tab1 = (ListBoxItem)cats.ItemContainerGenerator.ContainerFromIndex(1);
                tab0.ApplyTemplate();
                tab1.ApplyTemplate();
                WpfStaHost.Pump();

                var bd0 = (Border)tab0.Template.FindName("Bd", tab0);
                var bar0 = (Border)tab0.Template.FindName("ActiveBar", tab0);
                var bd1 = (Border)tab1.Template.FindName("Bd", tab1);
                var bar1 = (Border)tab1.Template.FindName("ActiveBar", tab1);

                Assert.Equal(Visibility.Visible, bar0.Visibility);
                Assert.Equal(Theme.Color("SegCheckedBg", Theme.Light), ((SolidColorBrush)bd0.Background).Color);
                Assert.Equal(new Thickness(1), bd0.BorderThickness);
                Assert.Equal(Visibility.Collapsed, bar1.Visibility);

                // Dragging a file/tile over tab1 highlights tab1 with Accent border and SubtleFill background
                var dropFile = scope.PathInData("demo.exe");
                File.WriteAllText(dropFile, "stub");
                var dragData = new DataObject();
                dragData.SetData(DataFormats.FileDrop, new[] { dropFile });

                cats.RaiseEvent(CreateDragEventArgs(dragData, UIElement.DragOverEvent, cats, tab1));
                WpfStaHost.Pump();

                Assert.True(LaunchToolView.GetIsDragTarget(tab1));
                Assert.Equal(Theme.Color("Accent", Theme.Light), ((SolidColorBrush)bd1.BorderBrush).Color);
                Assert.Equal(Theme.Color("SubtleFill", Theme.Light), ((SolidColorBrush)bd1.Background).Color);

                cats.RaiseEvent(CreateDragEventArgs(dragData, UIElement.DragLeaveEvent, cats, tab1));
                WpfStaHost.Pump();

                Assert.False(LaunchToolView.GetIsDragTarget(tab1));
                Assert.NotEqual(Theme.Color("Accent", Theme.Light), ((SolidColorBrush)bd1.BorderBrush).Color);
            }
            finally
            {
                CloseHostWindow(win);
            }
        });
    }

    [Fact]
    public void GridAndList_ViewMode_PersistsToAppSettings_SwitchesLive_AndMaintainsDarkIconLegibility()
    {
        using var scope = new FluentLauncherScope();
        LauncherStorage.Save(new LauncherData
        {
            Categories =
            [
                new LaunchCategory
                {
                    Id = "c1",
                    Name = "常用",
                    Items =
                    [
                        new LaunchItem { Name = "VS Code", Path = @"C:\Tools\Code.exe", Arguments = "--reuse-window" },
                        new LaunchItem { Name = "Docs", Path = "https://github.com/Jeffrey56400/JeffBox" },
                        new LaunchItem { Name = "SystemDisplay", Path = "ms-settings:display" },
                    ],
                },
            ],
        });

        WpfStaHost.Run(() =>
        {
            var iconBmp = CreateSolidIconBitmap(Color.FromArgb(255, 24, 24, 24));
            var view = new LaunchToolView();
            var win = CreateHostWindow(view, width: 640, height: 680);
            try
            {
                var tiles = FindControl<ListBox>(view, "Tiles");
                var gridBtn = FindControl<Button>(view, "ViewGridBtn");
                var listBtn = FindControl<Button>(view, "ViewListBtn");

                var vm0 = (LaunchToolView.TileVm)tiles.Items[0];
                var vm1 = (LaunchToolView.TileVm)tiles.Items[1];
                // Freeze asynchronous icon discovery before installing the test images.
                view.Field<CancellationTokenSource?>("_renderCts")?.Cancel();
                vm0.Icon = iconBmp;
                vm1.Icon = null;
                WpfStaHost.Pump();

                // Grid items share a responsive hit area without adding idle chrome.
                Assert.Equal("grid", view.ViewMode);
                Assert.False(view.IsListView);
                Assert.Equal("Active", gridBtn.Tag);
                Assert.Null(listBtn.Tag);

                var gridLbi0 = (ListBoxItem)tiles.ItemContainerGenerator.ContainerFromIndex(0);
                gridLbi0.ApplyTemplate();
                var gridCard0 = FindDescendantByName<Border>(gridLbi0, "Tile")!;
                Assert.InRange(gridCard0.ActualWidth, 96, 150);
                Assert.Equal(100.0, gridCard0.Height);
                Assert.Equal(new Thickness(0), gridCard0.BorderThickness);
                Assert.Equal(Colors.Transparent, Assert.IsType<SolidColorBrush>(gridCard0.Background).Color);
                Assert.Null(gridCard0.Effect);

                // Select 2nd item, then switch live to "list" mode via ViewListBtn
                tiles.SelectedIndex = 1;
                listBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                view.UpdateLayout();

                Assert.Equal("list", view.ViewMode);
                Assert.True(view.IsListView);
                Assert.Null(gridBtn.Tag);
                Assert.Equal("Active", listBtn.Tag);
                Assert.Equal(1, tiles.SelectedIndex); // Selection preserved across view mode switch
                Assert.Equal("list", AppSettings.Current.LauncherViewMode);
                Assert.Equal("list", AppSettings.Load().LauncherViewMode);

                // List rows share accessible names, source icons and the same shortcut order.
                var listLbi0 = (ListBoxItem)tiles.ItemContainerGenerator.ContainerFromIndex(0);
                var listLbi1 = (ListBoxItem)tiles.ItemContainerGenerator.ContainerFromIndex(1);
                listLbi0.ApplyTemplate();
                listLbi1.ApplyTemplate();
                WpfStaHost.Pump();

                var listRow0 = FindDescendantByName<Border>(listLbi0, "Tile")!;
                var artwork = FindDescendantByName<LauncherIcon>(listLbi0, "TileIcon")!;
                var placeholder = FindDescendantByName<TextBlock>(listLbi1, "TilePlaceholder")!;
                var titleTb0 = FindDescendantByName<TextBlock>(listLbi0, "TileTitleText")!;
                var targetTb0 = FindDescendantByName<TextBlock>(listLbi0, "TileTargetText")!;

                Assert.Equal(44.0, listRow0.Height);
                Assert.Equal(new CornerRadius(7), listRow0.CornerRadius);
                Assert.Equal(new Thickness(0), listRow0.BorderThickness);
                Assert.Equal(new Thickness(0, 0, 0, 2), listLbi0.Margin);
                Assert.True(listRow0.ActualWidth > 450, $"Expected full-width list row, got {listRow0.ActualWidth}");
                Assert.Null(listRow0.Effect);

                Assert.Equal(24.0, artwork.Width);
                Assert.Equal(24.0, artwork.Height);
                Assert.Equal("VS Code", titleTb0.Text);
                Assert.Equal(@"C:\Tools\Code.exe --reuse-window", targetTb0.Text);
                Assert.Equal(TextTrimming.CharacterEllipsis, targetTb0.TextTrimming);

                Assert.False(artwork.DarkSurface);
                Theme.Apply(Theme.Dark);
                WpfStaHost.Pump();
                Assert.True(artwork.DarkSurface);
                Assert.Same(iconBmp, artwork.Source);
                Assert.Equal(Visibility.Visible, placeholder.Visibility);
                Theme.Apply(Theme.Light);
                WpfStaHost.Pump();
            }
            finally
            {
                CloseHostWindow(win);
            }

            // 3. Reloading a fresh LaunchToolView restores persisted "list" mode from settings.json
            AppSettings.ResetCurrentForTests();
            var reloadedView = new LaunchToolView();
            var reloadedWin = CreateHostWindow(reloadedView);
            try
            {
                Assert.Equal("list", reloadedView.ViewMode);
                Assert.True(reloadedView.IsListView);
                Assert.Equal("Active", FindControl<Button>(reloadedView, "ViewListBtn").Tag);
                Assert.Null(FindControl<Button>(reloadedView, "ViewGridBtn").Tag);

                var reloadedTiles = FindControl<ListBox>(reloadedView, "Tiles");
                var row = FindDescendantByName<Border>((ListBoxItem)reloadedTiles.ItemContainerGenerator.ContainerFromIndex(0), "Tile")!;
                Assert.Equal(44.0, row.Height);

                // Switch back to "grid" and verify persistence
                FindControl<Button>(reloadedView, "ViewGridBtn").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                Assert.Equal("grid", reloadedView.ViewMode);
                Assert.Equal("grid", AppSettings.Load().LauncherViewMode);
            }
            finally
            {
                CloseHostWindow(reloadedWin);
            }
        });
    }

    [Fact]
    public void Alt1To9_KeycapBadges_ShowOnFirstNineItemsOnly_AndReindexLiveOnReorderSearchAndViewSwitch()
    {
        using var scope = new FluentLauncherScope();
        var items = Enumerable.Range(1, 12)
            .Select(i => new LaunchItem
            {
                Id = $"item-{i}",
                Name = $"Tool-{i:D2}",
                Path = $"https://example.com/tool-{i}",
                LaunchCount = i,
            })
            .ToList();
        LauncherStorage.Save(new LauncherData
        {
            Categories =
            [
                new LaunchCategory { Id = "c1", Name = "AllTools", Items = items },
                new LaunchCategory
                {
                    Id = "c2",
                    Name = "Extra",
                    Items = [new LaunchItem { Id = "extra-1", Name = "SpecialAlpha", Path = "ms-settings:about" }],
                },
            ],
        });

        WpfStaHost.Run(() =>
        {
            var view = new LaunchToolView();
            var win = CreateHostWindow(view);
            try
            {
                var tiles = FindControl<ListBox>(view, "Tiles");
                Assert.Equal(12, tiles.Items.Count);

                void AssertVisibleBadgesMatchOrder(string modeName)
                {
                    RaiseKey(tiles, UIElement.PreviewKeyDownEvent, Key.LeftAlt);
                    view.UpdateLayout();
                    WpfStaHost.Pump();
                    for (int i = 0; i < tiles.Items.Count; i++)
                    {
                        var vm = (LaunchToolView.TileVm)tiles.Items[i];
                        var lbi = (ListBoxItem)tiles.ItemContainerGenerator.ContainerFromIndex(i);
                        lbi.ApplyTemplate();
                        var badge = FindDescendantByName<TextBlock>(lbi, "HotkeyBadge")!;

                        Assert.Equal(vm.Name, System.Windows.Automation.AutomationProperties.GetName(lbi));
                        Assert.Equal(vm.Name, FindDescendantByName<TextBlock>(lbi, "TileTitleText")!.Text);
                        Assert.Equal(vm.ShortcutBadge, System.Windows.Automation.AutomationProperties.GetAcceleratorKey(lbi));
                        if (i < 9)
                        {
                            Assert.True(vm.HasShortcutBadge, $"[{modeName}] index {i} should have badge");
                            Assert.Equal(i + 1, vm.ShortcutIndex);
                            Assert.Equal($"Alt+{i + 1}", vm.ShortcutBadge);
                            Assert.Equal(Visibility.Visible, badge.Visibility);
                            Assert.Equal(1, badge.Opacity);
                            Assert.Equal($"Alt+{i + 1}", badge.Text);
                        }
                        else
                        {
                            Assert.False(vm.HasShortcutBadge, $"[{modeName}] index {i} must not have badge");
                            Assert.Equal(0, vm.ShortcutIndex);
                            Assert.Equal("", vm.ShortcutBadge);
                            Assert.Equal(Visibility.Collapsed, badge.Visibility);
                        }
                    }
                    RaiseKey(tiles, UIElement.PreviewKeyUpEvent, Key.LeftAlt);
                    WpfStaHost.Pump();
                    Assert.False(view.ShowKeyHints);
                    for (int i = 0; i < Math.Min(9, tiles.Items.Count); i++)
                    {
                        var item = (ListBoxItem)tiles.ItemContainerGenerator.ContainerFromIndex(i);
                        var hint = FindDescendantByName<TextBlock>(item, "HotkeyBadge")!;
                        Assert.Equal(item.IsSelected || item.IsMouseOver ? 1d : 0d, hint.Opacity);
                    }
                }

                // 1. Grid mode: first 9 show Alt+1..Alt+9, items 10..12 hide badge
                AssertVisibleBadgesMatchOrder("grid-initial");

                // 2. Switch to List mode: first 9 show Alt+1..Alt+9 on right side, items 10..12 hide badge
                view.SetViewMode("list");
                AssertVisibleBadgesMatchOrder("list-initial");

                // 3. Reorder item 0 down to index 2 in List mode -> badges immediately re-index to match Alt+1..9 launch indices
                var firstVm = (LaunchToolView.TileVm)tiles.Items[0];
                var lbi2 = (ListBoxItem)tiles.ItemContainerGenerator.ContainerFromIndex(2);
                var ptBelowMid2 = lbi2.TranslatePoint(new Point(40, lbi2.RenderSize.Height - 4), tiles);
                Assert.True(view.ReorderTileAtPoint(firstVm, ptBelowMid2));
                Assert.Equal("Tool-02", ((LaunchToolView.TileVm)tiles.Items[0]).Name);
                Assert.Equal("Tool-01", ((LaunchToolView.TileVm)tiles.Items[2]).Name);
                AssertVisibleBadgesMatchOrder("list-after-reorder");

                // Verify Alt+3 actually launches the newly re-indexed 3rd item ("Tool-01")
                var started = new List<ProcessStartInfo>();
                LaunchToolView.StartProcessForTests = psi => started.Add(psi);
                Assert.True(view.TryHandleLauncherShortcut(Key.D3, ModifierKeys.Alt));
                WpfStaHost.Pump();
                Assert.Single(started);
                Assert.Equal("https://example.com/tool-1", started[0].FileName);

                // 4. Cross-category search filters to 2 items -> badges re-index to Alt+1 and Alt+2
                var searchBox = FindControl<TextBox>(view, "SearchBox");
                searchBox.Text = "SpecialAlpha";
                WpfStaHost.Pump();
                Assert.Single(tiles.Items);
                AssertVisibleBadgesMatchOrder("search-filtered");
                Assert.True(view.TryHandleLauncherShortcut(Key.D1, ModifierKeys.Alt));
                WpfStaHost.Pump();
                Assert.Equal(2, started.Count);
                Assert.Equal("ms-settings:about", started[1].FileName);
            }
            finally
            {
                CloseHostWindow(win);
            }
        });
    }

    [Fact]
    public void KeyboardArrowNavigation_AdaptsBetweenMultiColumnWrapGrid_AndOneColumnVerticalList()
    {
        using var scope = new FluentLauncherScope();
        var items = Enumerable.Range(1, 8)
            .Select(i => new LaunchItem { Id = $"nav-{i}", Name = $"Item-{i}", Path = "notepad" })
            .ToList();
        LauncherStorage.Save(new LauncherData
        {
            Categories = [new LaunchCategory { Id = "c1", Name = "Nav", Items = items }],
        });

        WpfStaHost.Run(() =>
        {
            var view = new LaunchToolView();
            var win = CreateHostWindow(view, width: 640, height: 680);
            try
            {
                var tiles = FindControl<ListBox>(view, "Tiles");
                view.UpdateLayout();
                WpfStaHost.Pump();

                // 1. Multi-column Grid mode: Left/Right moves ±1, Down/Up moves ±cols across visual rows
                int cols = view.GetGridColumnCount();
                Assert.True(cols >= 4, $"Expected multi-column wrap grid (>=4 cols), got {cols}");

                tiles.SelectedIndex = 0;
                ((ListBoxItem)tiles.ItemContainerGenerator.ContainerFromIndex(0)).Focus();
                WpfStaHost.Pump();

                RaiseKey(tiles, UIElement.PreviewKeyDownEvent, Key.Right);
                Assert.Equal(1, tiles.SelectedIndex);

                RaiseKey(tiles, UIElement.PreviewKeyDownEvent, Key.Left);
                Assert.Equal(0, tiles.SelectedIndex);

                RaiseKey(tiles, UIElement.PreviewKeyDownEvent, Key.Down);
                Assert.Equal(cols, tiles.SelectedIndex);

                RaiseKey(tiles, UIElement.PreviewKeyDownEvent, Key.Up);
                Assert.Equal(0, tiles.SelectedIndex);

                // Moving Down from rightmost column of row 0 lands on last item of partial row 1
                tiles.SelectedIndex = cols - 1;
                RaiseKey(tiles, UIElement.PreviewKeyDownEvent, Key.Down);
                Assert.Equal(7, tiles.SelectedIndex);

                // Pressing Down again on bottom row stays put
                RaiseKey(tiles, UIElement.PreviewKeyDownEvent, Key.Down);
                Assert.Equal(7, tiles.SelectedIndex);

                // 2. Compact List mode (1-column vertical list): Down/Up moves ±1 row-by-row
                view.SetViewMode("list");
                view.UpdateLayout();
                WpfStaHost.Pump();
                Assert.Equal(1, view.GetGridColumnCount());

                tiles.SelectedIndex = 0;
                ((ListBoxItem)tiles.ItemContainerGenerator.ContainerFromIndex(0)).Focus();
                WpfStaHost.Pump();

                RaiseKey(tiles, UIElement.PreviewKeyDownEvent, Key.Down);
                Assert.Equal(1, tiles.SelectedIndex);

                RaiseKey(tiles, UIElement.PreviewKeyDownEvent, Key.Down);
                Assert.Equal(2, tiles.SelectedIndex);

                RaiseKey(tiles, UIElement.PreviewKeyDownEvent, Key.Up);
                Assert.Equal(1, tiles.SelectedIndex);

                RaiseKey(tiles, UIElement.PreviewKeyDownEvent, Key.Right);
                Assert.Equal(2, tiles.SelectedIndex);

                RaiseKey(tiles, UIElement.PreviewKeyDownEvent, Key.Left);
                Assert.Equal(1, tiles.SelectedIndex);
            }
            finally
            {
                CloseHostWindow(win);
            }
        });
    }

    [Fact]
    public void CompactListMode_SupportsFullInteractionParity_ClickAdminF2DragCatMoveFileDropAndContextMenu()
    {
        using var scope = new FluentLauncherScope();
        var scriptA = scope.PathInData("alpha.cmd");
        var scriptB = scope.PathInData("beta.cmd");
        var droppedFile = scope.PathInData("dropped-tool.cmd");
        File.WriteAllText(scriptA, "@echo off");
        File.WriteAllText(scriptB, "@echo off");
        File.WriteAllText(droppedFile, "@echo off");

        LauncherStorage.Save(new LauncherData
        {
            Categories =
            [
                new LaunchCategory
                {
                    Id = "c1",
                    Name = "Main",
                    Items =
                    [
                        new LaunchItem { Id = "a", Name = "AlphaScript", Path = scriptA, Arguments = "--fast" },
                        new LaunchItem { Id = "b", Name = "BetaScript", Path = scriptB },
                        new LaunchItem { Id = "w", Name = "WebDocs", Path = "https://example.com/docs" },
                    ],
                },
                new LaunchCategory { Id = "c2", Name = "Secondary", Items = [] },
            ],
        });

        var started = new List<ProcessStartInfo>();
        LaunchToolView.StartProcessForTests = psi => started.Add(psi);

        WpfStaHost.Run(() =>
        {
            // Boot directly in List mode
            AppSettings.Current.LauncherViewMode = "list";
            AppSettings.Current.Save();

            var view = new LaunchToolView();
            var win = CreateHostWindow(view);
            try
            {
                Assert.True(view.IsListView);
                var tiles = FindControl<ListBox>(view, "Tiles");
                var cats = FindControl<ListBox>(view, "Cats");

                // 1. Single-click launch on list row 0
                var row0 = (ListBoxItem)tiles.ItemContainerGenerator.ContainerFromIndex(0);
                RaiseMouseButton(tiles, UIElement.PreviewMouseLeftButtonDownEvent, MouseButton.Left, row0);
                RaiseMouseButton(tiles, UIElement.PreviewMouseLeftButtonUpEvent, MouseButton.Left, row0);
                WpfStaHost.Pump();
                Assert.Single(started);
                Assert.Equal(scriptA, started[0].FileName);
                Assert.Equal("--fast", started[0].Arguments);
                Assert.Equal(1, ((LaunchToolView.TileVm)tiles.Items[0]).Item.LaunchCount);

                // 2. Enter launch & Ctrl+Shift+Enter Run as Administrator on list row 1
                tiles.SelectedIndex = 1;
                var row1 = (ListBoxItem)tiles.ItemContainerGenerator.ContainerFromIndex(1);
                row1.Focus();
                WpfStaHost.Pump();
                RaiseKey(row1, UIElement.KeyDownEvent, Key.Enter);
                WpfStaHost.Pump();
                Assert.Equal(2, started.Count);
                Assert.Equal(scriptB, started[1].FileName);
                Assert.Equal("", started[1].Verb);

                Assert.True(view.TryHandleLauncherShortcut(Key.Enter, ModifierKeys.Control | ModifierKeys.Shift));
                WpfStaHost.Pump();
                Assert.Equal(3, started.Count);
                Assert.Equal(scriptB, started[2].FileName);
                Assert.Equal("runas", started[2].Verb);

                // 3. F2 opens EditPanel for selected list row; Esc closes EditPanel
                RaiseKey(row1, UIElement.KeyDownEvent, Key.F2);
                WpfStaHost.Pump();
                var editPanel = FindControl<Border>(view, "EditPanel");
                Assert.Equal(Visibility.Visible, editPanel.Visibility);
                Assert.Equal("BetaScript", FindControl<TextBox>(view, "NameBox").Text);

                RaiseKey(view, UIElement.PreviewKeyDownEvent, Key.Escape);
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Collapsed, editPanel.Visibility);

                // 4. Right-click context menu in List mode populates capabilities and move targets
                tiles.SelectedIndex = 0;
                var menuOpened = typeof(LaunchToolView).GetMethod("TileMenu_Opened", BindingFlags.Instance | BindingFlags.NonPublic)!;
                menuOpened.Invoke(view, [tiles.ContextMenu!, new RoutedEventArgs()]);
                Assert.True(FindControl<MenuItem>(view, "TileRunAsAdminItem").IsEnabled);
                Assert.True(FindControl<MenuItem>(view, "TileOpenLocationItem").IsEnabled);
                Assert.True(FindControl<MenuItem>(view, "TileMoveUpItem").IsEnabled);
                Assert.True(FindControl<MenuItem>(view, "TileMoveDownItem").IsEnabled);
                Assert.Single(FindControl<MenuItem>(view, "TileMoveMenu").Items);

                // 5. Drag list row 2 ("WebDocs") onto category tab 1 ("Secondary") -> moves across categories
                var webVm = (LaunchToolView.TileVm)tiles.Items[2];
                var tab1 = (ListBoxItem)cats.ItemContainerGenerator.ContainerFromIndex(1);
                var tileDrag = new DataObject();
                tileDrag.SetData("TodoApp_LaunchTile", webVm);
                cats.RaiseEvent(CreateDragEventArgs(tileDrag, UIElement.DropEvent, cats, tab1));
                WpfStaHost.Pump();
                Assert.Equal(2, tiles.Items.Count);

                // 6. Drop external file onto Tiles in List mode -> adds shortcut & renders as 44px row
                var fileDrop = new DataObject();
                fileDrop.SetData(DataFormats.FileDrop, new[] { droppedFile });
                tiles.RaiseEvent(CreateDragEventArgs(fileDrop, UIElement.DropEvent, tiles, tiles));
                WpfStaHost.Pump();
                Assert.Equal(3, tiles.Items.Count);
                Assert.Contains(tiles.Items.Cast<LaunchToolView.TileVm>(), t => t.Path == droppedFile);

                // 7. Ctrl keep-open launch event & Delete key prompt work identically in List mode
                var keepEvents = new List<bool>();
                view.Launched += keep => keepEvents.Add(keep);
                var droppedVm = tiles.Items.Cast<LaunchToolView.TileVm>().First(t => t.Path == droppedFile);
                Assert.True(view.LaunchCoreAsync(droppedVm, keepOpen: true).GetAwaiter().GetResult());
                Assert.Equal([true], keepEvents);

                tiles.SelectedItem = droppedVm;
                var droppedRow = (ListBoxItem)tiles.ItemContainerGenerator.ContainerFromItem(droppedVm);
                RaiseKey(droppedRow, UIElement.KeyDownEvent, Key.Delete);
                WpfStaHost.Pump();
                Assert.True(ThemeDialog.IsOpen);
                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();
            }
            finally
            {
                CloseHostWindow(win);
            }
        });
    }
}

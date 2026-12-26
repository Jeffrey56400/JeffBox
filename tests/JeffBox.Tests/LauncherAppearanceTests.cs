using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class LauncherAppearanceTests
{
    static bool Unpainted(Brush? b) => b == null || b is SolidColorBrush { Color.A: 0 };
    static T Part<T>(ListBoxItem item, string name) where T : FrameworkElement =>
        Assert.IsAssignableFrom<T>(item.Template.FindName(name, item));

    [Theory]
    [InlineData("grid", "light")]
    [InlineData("grid", "dark")]
    [InlineData("list", "light")]
    [InlineData("list", "dark")]
    public void Shortcuts_SitDirectlyOnSurface_AndSelectionHasASingleAccent(string mode, string theme)
    {
        using var sb = new SandboxScope();
        new AppSettings { Theme = theme, LauncherViewMode = mode, FirstRunGuideShown = true }.Save();
        LauncherStorage.Save(new LauncherData
        {
            Categories = [new LaunchCategory
            {
                Items = [
                    new LaunchItem { Name = "Work", Path = "https://example.org/doc" },
                    new LaunchItem { Name = "Other", Path = "https://example.org/other" }
                ]
            }]
        });
        TestWindow.With((host, _) =>
        {
            host.Show();
            host.SwitchLaunchCommand.Execute(null);
            WpfStaHost.Pump();
            var view = host.Field<LaunchToolView>("_launchView");
            var list = (ListBox)view.FindName("Tiles");
            list.SelectedIndex = -1;
            var item = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(1));
            var tile = Part<Border>(item, "Tile");
            Assert.True(Unpainted(tile.Background));
            Assert.True(Unpainted(tile.BorderBrush));
            Assert.Null(tile.Effect);
            Assert.Null(item.Template.FindName("TileIconFrame", item));
            var icon = Part<LauncherIcon>(item, "TileIcon");
            var initialMode = Theme.RequestedMode;
            try
            {
                foreach (string value in new[] { Theme.Dark, Theme.Light, Theme.Dark })
                {
                    Theme.Apply(value);
                    WpfStaHost.Pump();
                    Assert.Equal(value == Theme.Dark, icon.DarkSurface);
                }
            }
            finally { Theme.Apply(initialMode); }
            Assert.True(icon.Width >= (mode == "grid" ? 32 : 22));
            var badge = Part<TextBlock>(item, "HotkeyBadge");
            Assert.Equal(0, badge.Opacity);
            list.SelectedIndex = 1;
            WpfStaHost.Pump();
            Assert.False(Unpainted(tile.Background));
            Assert.Equal(Visibility.Visible, Part<Border>(item, "SelectionMark").Visibility);
            Assert.Equal(1, badge.Opacity);
            Assert.Equal("Alt+2", badge.Text);
            list.SelectedIndex = -1;
            WpfStaHost.Pump();
            Assert.True(Unpainted(tile.Background));
            Assert.Equal(Visibility.Collapsed, Part<Border>(item, "SelectionMark").Visibility);
            Assert.Equal(0, badge.Opacity);
        });
    }

    [Fact]
    public void ViewSwitch_ReflowsExistingIconsWithoutLosingSelectionOrWrappingLabelsIntoOtherRows()
    {
        using var sb = new SandboxScope();
        new AppSettings { LauncherViewMode = "grid", FirstRunGuideShown = true }.Save();
        LauncherStorage.Save(new LauncherData
        {
            Categories = [new LaunchCategory { Items = Enumerable.Range(1, 15).Select(i => new LaunchItem
            {
                Name = $"Editor {i} for a very long project name with optional details",
                Path = $"https://example.org/workspaces/{i}"
            }).ToList() }]
        });

        TestWindow.With((host, _) =>
        {
            host.Width = 780;
            host.Show();
            host.SwitchLaunchCommand.Execute(null);
            WpfStaHost.Pump();
            var launcher = host.Field<LaunchToolView>("_launchView");
            var tiles = (ListBox)launcher.FindName("Tiles");
            tiles.SelectedIndex = 1;
            var item = Assert.IsType<ListBoxItem>(tiles.ItemContainerGenerator.ContainerFromIndex(1));
            var icon = Part<LauncherIcon>(item, "TileIcon");
            var title = Part<TextBlock>(item, "TileTitleText");

            foreach (double width in new[] { 480d, 780d })
                foreach (var mode in new[] { "list", "grid" })
                {
                    host.Width = width;
                    launcher.SetViewMode(mode, save: false);
                    WpfStaHost.Pump();
                    Assert.Same(item, tiles.ItemContainerGenerator.ContainerFromIndex(1));
                    Assert.Same(icon, Part<LauncherIcon>(item, "TileIcon"));
                    Assert.True(item.IsSelected);
                    Assert.True(title.IsVisible);
                    var label = new Rect(title.TranslatePoint(new Point(), item), title.RenderSize);
                    var image = new Rect(icon.TranslatePoint(new Point(), item), icon.RenderSize);
                    Assert.False(label.IntersectsWith(image));
                    Assert.True(label.Right <= item.ActualWidth + 1);
                    Assert.True(label.Bottom <= item.ActualHeight + 1);
                    var path = Part<TextBlock>(item, "TileTargetText");
                    Assert.Equal(mode == "list", path.IsVisible);
                    if (path.IsVisible)
                    {
                        var hint = Part<TextBlock>(item, "HotkeyBadge");
                        var target = new Rect(path.TranslatePoint(new Point(), item), path.RenderSize);
                        var badge = new Rect(hint.TranslatePoint(new Point(), item), hint.RenderSize);
                        Assert.True(target.Width > 20);
                        Assert.False(target.IntersectsWith(label));
                        Assert.False(target.IntersectsWith(badge));
                    }
                    Assert.Equal(mode == "list", launcher.GetGridColumnCount() == 1);
                }
        });
    }

    [Fact]
    public void LargeCategory_DrawsNearRowsAndRevealsItemsAfterJumpsAndFilterChanges()
    {
        using var sb = new SandboxScope();
        new AppSettings { LauncherViewMode = "grid", FirstRunGuideShown = true }.Save();
        LauncherStorage.Save(new LauncherData
        {
            Categories = [new LaunchCategory { Items = Enumerable.Range(0, 150).Select(i =>
                new LaunchItem { Name = $"App{i:D3}", Path = $"https://example.org/a/{i}" }).ToList() }]
        });
        TestWindow.With((host, _) =>
        {
            host.Width = 780;
            host.Height = 660;
            host.Show();
            host.SwitchLaunchCommand.Execute(null);
            WpfStaHost.Pump();
            var view = host.Field<LaunchToolView>("_launchView");
            var scroller = (ScrollViewer)view.FindName("TileScroller");
            var tiles = (ListBox)view.FindName("Tiles");

            ListBoxItem Item(int index) =>
                Assert.IsType<ListBoxItem>(tiles.ItemContainerGenerator.ContainerFromIndex(index));
            void AssertVisible(int index, string expected)
            {
                WpfStaHost.Pump();
                var item = Item(index);
                var y = item.TranslatePoint(new Point(), scroller).Y;
                Assert.True(y + item.ActualHeight > 0 && y < scroller.ViewportHeight, $"Offscreen row {index} at {y}");
                Assert.NotNull(item.Template);
                Assert.Equal(expected, Part<TextBlock>(item, "TileTitleText").Text);
            }

            AssertVisible(0, "App000");
            Assert.True(scroller.ScrollableHeight > 500);
            Assert.Null(Item(149).Template);
            Assert.Equal("App149", System.Windows.Automation.AutomationProperties.GetName(Item(149)));
            scroller.ScrollToBottom();
            AssertVisible(149, "App149");
            tiles.SelectedIndex = 77;
            tiles.ScrollIntoView(tiles.SelectedItem);
            AssertVisible(77, "App077");
            view.SetViewMode("list", save: false);
            AssertVisible(77, "App077");
            view.SetViewMode("grid", save: false);
            AssertVisible(77, "App077");
            view.SetViewMode("list", save: false);
            AssertVisible(77, "App077");
            host.Width = host.MinWidth;
            scroller.ScrollToTop();
            AssertVisible(0, "App000");
            var search = (TextBox)view.FindName("SearchBox");
            search.Text = "App149";
            AssertVisible(0, "App149");
            search.Text = "";
            WpfStaHost.Pump();
            Assert.Equal(150, tiles.Items.Count);
            scroller.ScrollToBottom();
            AssertVisible(149, "App149");
        });
    }

    [Fact]
    public void AdaptiveOutline_KeepsOriginalAndTransparentCornersAndOnlyHelpsLowContrast()
    {
        WpfStaHost.Run(() =>
        {
            const int edge = 32;
            BitmapSource Make(byte value)
            {
                byte[] pixels = new byte[edge * edge * 4];
                for (int y = 6; y < 26; y++)
                    for (int x = 6; x < 26; x++)
                    {
                        int off = (y * edge + x) * 4;
                        pixels[off] = pixels[off + 1] = pixels[off + 2] = value;
                        pixels[off + 3] = 255;
                    }
                var frame = BitmapSource.Create(edge, edge, 96, 96, PixelFormats.Bgra32, null, pixels, edge * 4);
                frame.Freeze();
                return frame;
            }
            var icon = new LauncherIcon();
            icon.Width = icon.Height = edge;
            icon.Measure(new Size(edge, edge)); icon.Arrange(new Rect(0, 0, edge, edge));
            byte[] Snapshot(BitmapSource source, string mode)
            {
                icon.DarkSurface = mode == Theme.Dark;
                icon.Source = source;
                icon.Measure(new Size(edge, edge)); icon.Arrange(new Rect(0, 0, edge, edge)); icon.UpdateLayout();
                var bmp = new RenderTargetBitmap(edge, edge, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(icon);
                var pixels = new byte[edge * edge * 4]; bmp.CopyPixels(pixels, edge * 4, 0);
                Assert.Same(source, icon.Source); Assert.Equal(0, pixels[3]);
                return pixels;
            }
            int near = (16 * edge + 5) * 4, center = (16 * edge + 16) * 4;
            var black = Make(10);
            var dark = Snapshot(black, Theme.Dark);
            Assert.True(dark[near + 3] > 50 && dark[near] > 40);
            Assert.Equal(10, dark[center]);
            Assert.Equal(0, Snapshot(black, Theme.Light)[near + 3]);
            var white = Make(250);
            Assert.Equal(0, Snapshot(white, Theme.Dark)[near + 3]);
            Assert.True(Snapshot(white, Theme.Light)[near + 3] > 50);
            Assert.Equal(0, Snapshot(Make(140), Theme.Light)[near + 3]);
        });
    }
}

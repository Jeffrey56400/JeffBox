using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public sealed class RefineVirtualTilesTests
{
    [Theory]
    [InlineData("grid")]
    [InlineData("list")]
    public void LargeViewsOnlyCreateNearbyContainersAndNavigateToUnrealizedItems(string mode)
    {
        using var sb = new SandboxScope();
        new AppSettings { LauncherViewMode = mode, FirstRunGuideShown = true }.Save();
        var category = new LaunchCategory
        {
            Name = "Samples",
            Items = Enumerable.Range(0, 1800)
            .Select(n => new LaunchItem { Name = $"App{n:0000}", Path = "https://example.invalid" }).ToList()
        };
        LauncherStorage.Save(new LauncherData { Categories = [category], SelectedCategory = category.Id });
        TestWindow.With((host, _) =>
        {
            host.Width = 800; host.Height = 690; host.Show();
            host.SwitchLaunchCommand.Execute(null);
            var view = host.Field<LaunchToolView>("_launchView");
            var scroll = view.TileScroller;
            var list = view.Tiles;
            void Settle()
            {
                for (int i = 0; i < 3; i++) { WpfStaHost.Pump(); host.UpdateLayout(); }
            }
            ListBoxItem? Get(int n) => list.ItemContainerGenerator.ContainerFromIndex(n) as ListBoxItem;
            void Visible(int n)
            {
                Settle();
                var tile = Assert.IsType<ListBoxItem>(Get(n));
                var y = tile.TranslatePoint(new Point(), scroll).Y;
                Assert.True(y + tile.ActualHeight > 0 && y < scroll.ViewportHeight, $"Entry {n} at {y}, viewport {scroll.ViewportHeight}, offset {scroll.VerticalOffset}");
                Assert.True(LauncherGrid.GetReady(tile));
                Assert.NotNull(tile.Template);
                Assert.Equal(((LaunchToolView.TileVm)list.Items[n]).Item.Name, AutomationProperties.GetName(tile));
            }
            Assert.Equal(1800, list.Items.Count);
            Visible(0); Assert.Null(Get(900));
            scroll.ScrollToBottom(); Visible(1799); Assert.Null(Get(880));
            list.SelectedIndex = 850;
            list.ScrollIntoView(list.SelectedItem);
            Visible(850);
            view.SetViewMode(mode == "grid" ? "list" : "grid", save: false);
            Visible(850);
            host.Width = 620; Settle();
            list.ScrollIntoView(list.SelectedItem);
            Visible(850);
            view.SearchBox.Text = "App1723"; Settle();
            Visible(0);
            Assert.Equal("App1723", ((LaunchToolView.TileVm)list.Items[0]).Item.Name);
            view.SearchBox.Clear(); Settle();
            Assert.Equal(850, list.SelectedIndex);
            Visible(850);
            var retained = view.Field<HashSet<ListBoxItem>>("_viewportTiles");
            Assert.InRange(retained.Count, 1, 130);
            scroll.ScrollToHome(); Visible(0);
            var rows = view.Field<VisibleRows<LaunchToolView.TileVm>>("_tiles");
            rows.Move(0, 4); Visible(4);
            Assert.Equal("App0000", AutomationProperties.GetName(Get(4)!));
            rows.Move(4, 1770); Visible(0);
            list.SelectedIndex = 1770; list.ScrollIntoView(list.SelectedItem); Visible(1770);
            Assert.Equal("App0000", AutomationProperties.GetName(Get(1770)!));
            Assert.InRange(retained.Count, 1, 130);
            for (int i = 0; i < 10; i++)
            {
                scroll.ScrollToVerticalOffset(scroll.ScrollableHeight * ((i * 7) % 10) / 10);
                Settle();
                Assert.InRange(retained.Count, 1, 130);
                Assert.InRange(rows.Count(x => x.Icon != null), 0, 140);
            }
            scroll.ScrollToBottom(); Visible(1799);
            host.SwitchTodoCommand.Execute(null); Settle();
            Assert.DoesNotContain(rows, x => x.Icon != null);
            host.SwitchLaunchCommand.Execute(null); Settle();
            scroll.ScrollToHome(); Visible(0);
            ActionRegressionTests.Until(() => rows[0].Icon != null);
        });
    }
}

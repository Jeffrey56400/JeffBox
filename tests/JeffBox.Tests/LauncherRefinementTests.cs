using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class LauncherRefinementTests
{
    static void Seed(string layout)
    {
        new AppSettings { FirstRunGuideShown = true, HideAfterLaunch = false, LauncherLayout = layout }.Save();
        LauncherStorage.Save(new LauncherData
        {
            SelectedCategory = "one",
            Categories = [
                new LaunchCategory { Id = "one", Name = "Main", Items = [
                    new LaunchItem { Id = "a", Path = "https://example.org/a", Name = "Alpha", LaunchCount = 7, DockPinned = true },
                    new LaunchItem { Id = "b", Path = "https://example.org/b", Name = "Beta", LaunchCount = 7, DockPinned = true },
                    new LaunchItem { Id = "c", Path = "https://example.org/c", Name = "Copper", LaunchCount = 10 }
                ] },
                new LaunchCategory { Id = "two", Name = "Tools", Items = [
                    new LaunchItem { Id = "d", Path = "https://example.org/d", Name = "Delta", LaunchCount = 2 }
                ] }
            ]
        });
    }

    static void WithView(Action<LaunchToolView, ListBox> action)
    {
        TestWindow.With((host, _) =>
        {
            host.Width = 1044;
            host.Height = 680;
            host.Show();
            host.SwitchLaunchCommand.Execute(null);
            WpfStaHost.Pump();
            var view = host.Field<LaunchToolView>("_launchView");
            action(view, (ListBox)view.FindName("Tiles"));
        });
    }

    static string[] Ids(ItemsControl rows) => rows.Items.OfType<LaunchToolView.TileVm>().Select(t => t.Item.Id).ToArray();

    static void Click(LaunchToolView view, string name)
    {
        var b = Assert.IsAssignableFrom<ButtonBase>(view.FindName(name));
        Assert.True(b.IsVisible, name);
        b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        WpfStaHost.Pump();
    }

    [Fact]
    public void PinnedNumbers_KeepTheirFirstOrderWhenUsageChangesAndAfterRestart()
    {
        using var sb = new SandboxScope();
        Seed("focus");
        WithView((view, tiles) =>
        {
            var launches = new List<string>();
            LaunchToolView.StartProcessForTests = psi => launches.Add(psi.FileName);
            try
            {
                Assert.Equal(["a", "b"], Ids(tiles).Take(2));
                Assert.True(view.TryQuickLaunchByIndex(1));
                Assert.True(view.TryQuickLaunchByIndex(1));
                Assert.Equal(["https://example.org/b", "https://example.org/b"], launches);
                Assert.Equal(["a", "b"], Ids(tiles).Take(2));
                Assert.True(LauncherStorage.TryFlush().Success);
            }
            finally { LaunchToolView.StartProcessForTests = null; }
        });
        WithView((view, tiles) =>
        {
            Assert.Equal(["a", "b"], Ids(tiles).Take(2));
            Assert.Equal(9, ((LaunchToolView.TileVm)tiles.Items[1]).Item.LaunchCount);
            Click(view, "LayoutSidebar");
            Click(view, "SidePinned");
            Assert.Equal(["a", "b"], Ids(tiles));
        });
    }

    [Fact]
    public void Focus_RecommendationsKeepNumbersDuringTheVisitAndResortOnReturn()
    {
        using var sb = new SandboxScope();
        Seed("focus");
        var data = LauncherStorage.Load();
        foreach (var item in data.Categories.SelectMany(c => c.Items))
        {
            item.DockPinned = false;
            item.LaunchCount = 0;
        }
        LauncherStorage.Save(data);
        WithView((view, tiles) =>
        {
            var launched = new List<string>();
            LaunchToolView.StartProcessForTests = psi => launched.Add(psi.FileName);
            try
            {
                Assert.True(view.TryQuickLaunchByIndex(2));
                Assert.True(view.TryQuickLaunchByIndex(2));
                Assert.Equal(["https://example.org/c", "https://example.org/c"], launched);
                Assert.Equal(["a", "b", "c", "d"], Ids(tiles));
                var host = (MainWindow)Window.GetWindow(view);
                host.SwitchTodoCommand.Execute(null);
                host.SwitchLaunchCommand.Execute(null);
                WpfStaHost.Pump();
                Assert.Equal("c", Ids(tiles)[0]);
            }
            finally { LaunchToolView.StartProcessForTests = null; }
        });
    }

    [Fact]
    public void ExplicitPinOrder_DoesNotTouchManualOrderOrLoseOriginalItems()
    {
        using var sb = new SandboxScope();
        Seed("focus");
        WithView((view, tiles) =>
        {
            var b = ((LaunchToolView.TileVm)tiles.Items[1]).Item;
            view.Call("MovePinned", b, 0);
            Assert.Equal(["b", "a"], Ids(tiles).Take(2));
            Assert.Equal(["a", "b", "c"], view.Data.Categories[0].Items.Select(i => i.Id));
            Assert.True(LauncherStorage.TryFlush().Success);
        });
        WithView((view, tiles) =>
        {
            Assert.Equal(["b", "a"], Ids(tiles).Take(2));
            tiles.SelectedIndex = 0;
            view.Call("ToggleDockPin", view, new RoutedEventArgs());
            Assert.Equal("a", Ids(tiles)[0]);
            Assert.Equal(4, tiles.Items.Count);
        });
    }

    [Theory]
    [InlineData("smart", "d")]
    [InlineData("pins", "a,b,d")]
    [InlineData("full", "a,b,c,d")]
    [InlineData("hidden", "")]
    public void DockModes_CanBeChangedWithoutChangingCategoryMembershipOrAltNumbers(string mode, string ids)
    {
        using var sb = new SandboxScope();
        Seed("tabs");
        WithView((view, tiles) =>
        {
            var dock = (ItemsControl)view.FindName("QuickDock");
            var bar = (Border)view.FindName("DockSurface");
            var selected = tiles.Items[1];
            tiles.SelectedItem = selected;
            var option = Assert.IsType<MenuItem>(view.FindName("DockOption" + char.ToUpperInvariant(mode[0]) + mode[1..]));
            option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            WpfStaHost.Pump();
            Assert.Equal(ids, string.Join(",", Ids(dock)));
            Assert.Equal(ids.Length > 0, bar.IsVisible);
            Assert.Equal(["a","b","c"], Ids(tiles));
            Assert.Same(selected, tiles.SelectedItem);
            Assert.Equal("Alt+2", ((LaunchToolView.TileVm)selected).ShortcutBadge);
            Assert.Equal(3, view.Data.Categories[0].Items.Count);
            var tile = (ListBoxItem)tiles.ItemContainerGenerator.ContainerFromIndex(0);
            var marker = Assert.IsType<TextBlock>(tile.Template.FindName("PinMarker", tile));
            Assert.True(marker.IsVisible);
        });
        WithView((view, tiles) =>
        {
            var dock = (ItemsControl)view.FindName("QuickDock");
            Assert.Equal(ids, string.Join(",", Ids(dock)));
            Assert.Equal(3, tiles.Items.Count);
        });
    }

    [Fact]
    public void DockDescriptionFollowsLiveLanguageChangesAndKeepsTheChosenMode()
    {
        using var sb = new SandboxScope();
        Seed("tabs");
        WithView((view, _) =>
        {
            var button = (Button)view.FindName("DockModeButton");
            var choice = (MenuItem)view.FindName("DockOptionPins");
            string initial = Loc.Lang;
            try
            {
                choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                foreach (string lang in new[] { "zh", "en", "zh" })
                {
                    Loc.SetLang(lang);
                    view.RefreshLocale();
                    WpfStaHost.Pump();
                    Assert.Equal(Loc.Get("Dock.Options") + " · " + Loc.Get("Dock.Pins"), button.ToolTip);
                    Assert.True(choice.IsChecked);
                }
            }
            finally { Loc.SetLang(initial); }
        });
    }

    [Fact]
    public void DockPreference_HandlesMissingOrUnknownValuesAndPreservesExplicitChoices()
    {
        var defaults = new AppSettings();
        Assert.Equal("smart", defaults.LauncherDockMode);
        Assert.Equal(defaults.LauncherDockMode, AppSettings.NormalizeDockMode(null));
        Assert.Equal(defaults.LauncherDockMode, AppSettings.NormalizeDockMode("unknown"));
        foreach (var mode in new[] { "smart", "pins", "full", "hidden" })
            Assert.Equal(mode, AppSettings.NormalizeDockMode(" " + mode.ToUpperInvariant() + " "));
    }

    [Fact]
    public void OldSettingsStartWithSmartBarAndCanReturnToFullAcrossRestart()
    {
        using var sb = new SandboxScope();
        Seed("tabs");
        System.IO.File.WriteAllText(sb.PathInData("settings.json"),
            """{"FirstRunGuideShown":true,"LauncherLayout":"tabs","LauncherViewMode":"grid","Theme":"dark"}""");
        WithView((view, tiles) =>
        {
            var dock = (ItemsControl)view.FindName("QuickDock");
            Assert.True(((MenuItem)view.FindName("DockOptionSmart")).IsChecked);
            Assert.Equal(["d"], Ids(dock));
            ((MenuItem)view.FindName("DockOptionFull")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(["a", "b", "c", "d"], Ids(dock));
            Assert.Equal(["a", "b", "c"], Ids(tiles));
        });
        WithView((view, _) =>
        {
            Assert.True(((MenuItem)view.FindName("DockOptionFull")).IsChecked);
            Assert.Equal(["a", "b", "c", "d"], Ids((ItemsControl)view.FindName("QuickDock")));
            Assert.Equal("grid", AppSettings.Current.LauncherViewMode);
            Assert.Equal("tabs", AppSettings.Current.LauncherLayout);
        });
    }

    [Fact]
    public void WideToolbarSharesARowAndGivesSpaceBackWhenNarrow()
    {
        using var sb = new SandboxScope();
        Seed("tabs");
        WithView((view, tiles) =>
        {
            var search = (Border)view.FindName("SearchBarBorder");
            var commands = (Border)view.FindName("CommandBarBorder");
            var host = Window.GetWindow(view);
            double Top(FrameworkElement el) => el.TranslatePoint(new Point(), view).Y;
            Assert.InRange(Math.Abs(Top(search) - Top(commands)), 0, 4);
            Assert.True(search.ActualWidth > 350);
            Assert.True(Top(tiles) < 255);
            host.Width = 480;
            WpfStaHost.Pump();
            Assert.True(Top(commands) >= Top(search) + search.ActualHeight);
            Assert.InRange(commands.ActualHeight, 26, 46);
            host.Width = 1044;
            WpfStaHost.Pump();
            Assert.InRange(Math.Abs(Top(search) - Top(commands)), 0, 4);
        });
    }

    [Fact]
    public void SmartDock_MatchesTargetArgumentsAndFolderAcrossCategories()
    {
        using var sb = new SandboxScope();
        Seed("tabs");
        var data = LauncherStorage.Load();
        data.Categories[1].Items.AddRange([
            new() { Id = "copy", Name = "Also Alpha", Path = "https://EXAMPLE.ORG/a", LaunchCount = 100 },
            new() { Id = "alt", Name = "Profile", Path = "https://example.org/a", Arguments = "--profile", LaunchCount = 15 },
            new() { Id = "dir", Name = "Different", Path = "https://example.org/a", WorkingDir = @"D:\Work", LaunchCount = 12 }
        ]);
        LauncherStorage.Save(data);
        WithView((view, _) =>
        {
            var dock = (ItemsControl)view.FindName("QuickDock");
            ((MenuItem)view.FindName("DockOptionSmart")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(["alt", "dir", "d"], Ids(dock));
            ((ListBox)view.FindName("Cats")).SelectedIndex = 1;
            WpfStaHost.Pump();
            Assert.Equal(["b", "c"], Ids(dock));
        });
    }

    [Theory]
    [InlineData("SidePinned")]
    [InlineData("SideRecent")]
    public void SearchingAVirtualGroup_RespectsItsScopeAndOffersASafeExpansion(string group)
    {
        using var sb = new SandboxScope();
        Seed("sidebar");
        LaunchHistory.Record(AppSettings.Current, LaunchHistory.App, "a");
        WithView((view, tiles) =>
        {
            Click(view, group);
            var box = (TextBox)view.FindName("SearchBox");
            box.Text = "Copper";
            WpfStaHost.Pump();
            Assert.Empty(tiles.Items);
            Assert.False(view.TryQuickLaunchByIndex(0));
            Click(view, "ExpandScope");
            Assert.Equal("Copper", box.Text);
            Assert.Equal(["c"], Ids(tiles));
            Assert.Equal("Active", ((Button)view.FindName("SideAll")).Tag);
            Click(view, group);
            Assert.Equal("Copper", box.Text);
            Assert.Empty(tiles.Items);
            box.Text = "Alpha";
            Assert.Equal(["a"], Ids(tiles));
            box.Clear();
            Assert.Equal(group == "SidePinned" ? 2 : 1, tiles.Items.Count);
        });
    }
}

using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class LauncherLayoutTests
{
    static T Part<T>(FrameworkElement host, string name) where T : FrameworkElement =>
        Assert.IsAssignableFrom<T>(host.FindName(name));

    static void Click(FrameworkElement host, string name)
    {
        var button = Part<Button>(host, name);
        Assert.True(button.IsVisible, name);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        WpfStaHost.Pump();
    }

    static void WithLauncher(string layout, Action<MainWindow, LaunchToolView, ListBox> check, string lang = "zh")
    {
        using var sb = new SandboxScope();
        new AppSettings
        {
            FirstRunGuideShown = true, LauncherLayout = layout, LauncherViewMode = "list", Language = lang,
            HideAfterLaunch = false, RecentLaunchesEnabled = true
        }.Save();
        var apps = Enumerable.Range(1, 12).Select(i => new LaunchItem
        {
            Id = $"app{i}", Name = $"Application {i}", Path = $"https://example.org/{i}",
            DockPinned = i == 9, LaunchCount = 12 - i
        }).ToList();
        LauncherStorage.Save(new LauncherData
        {
            SelectedCategory = "a", Categories = [
                new LaunchCategory { Id = "a", Name = "Apps", Items = apps.Take(8).ToList() },
                new LaunchCategory { Id = "b", Name = "Web", Items = apps.Skip(8).ToList() }
            ]
        });
        TestWindow.With((host, _) =>
        {
            host.Width = 820;
            host.Height = 680;
            host.Show();
            host.SwitchLaunchCommand.Execute(null);
            WpfStaHost.Pump();
            var launch = host.Field<LaunchToolView>("_launchView");
            check(host, launch, Part<ListBox>(launch, "Tiles"));
        });
    }

    [Fact]
    public void Focus_UsesTheVisibleSixForAltAndReturnsFromSearchWithoutChangingListPreference()
    {
        WithLauncher("focus", (_, launcher, tiles) =>
        {
            Assert.Equal(6, tiles.Items.Count);
            Assert.Equal("app9", ((LaunchToolView.TileVm)tiles.Items[0]).Item.Id);
            Assert.False(launcher.IsListView);
            Assert.False(Part<Border>(launcher, "DockSurface").IsVisible);
            Assert.True(Part<FrameworkElement>(launcher, "RecentPanel").IsVisible);
            string? launched = null;
            LaunchToolView.StartProcessForTests = process => launched = process.FileName;
            try
            {
                Assert.True(launcher.TryQuickLaunchByIndex(0));
                Assert.False(launcher.TryQuickLaunchByIndex(6));
                Assert.Equal("https://example.org/9", launched);
                Assert.Equal("app9", AppSettings.Current.LaunchVisits[0].Key);
            }
            finally { LaunchToolView.StartProcessForTests = null; }

            var search = Part<TextBox>(launcher, "SearchBox");
            search.Text = "Application 12";
            WpfStaHost.Pump();
            Assert.Equal("app12", ((LaunchToolView.TileVm)tiles.Items[0]).Item.Id);
            Assert.False(Part<FrameworkElement>(launcher, "RecentPanel").IsVisible);
            search.Clear();
            WpfStaHost.Pump();
            Assert.Equal(6, tiles.Items.Count);
            Click(launcher, "LayoutTabs");
            Assert.True(launcher.IsListView);
            Assert.Equal(8, tiles.Items.Count);
            Assert.Equal("tabs", AppSettings.Load().LauncherLayout);
            Click(launcher, "LayoutFocus");
            Assert.Equal("focus", AppSettings.Load().LauncherLayout);
            Assert.Equal("list", AppSettings.Load().LauncherViewMode);
        });
    }

    [Fact]
    public void Sidebar_ReflowsAtNarrowWidthsWithoutChangingTheSelectedCategory()
    {
        WithLauncher("sidebar", (host, launcher, tiles) =>
        {
            var categories = Part<ListBox>(launcher, "Cats");
            var group = Part<FrameworkElement>(launcher, "SideGroups");
            Assert.True(group.IsVisible);
            Assert.Equal("12", Part<TextBlock>(launcher, "AllCount").Text);
            Assert.Equal("1", Part<TextBlock>(launcher, "PinnedCount").Text);
            Click(launcher, "SideAll");
            Assert.Equal(12, tiles.Items.Count);
            launcher.Call("SyncTilesOrderToItems");
            Assert.Equal(8, launcher.Data.Categories[0].Items.Count);
            Assert.Equal(4, launcher.Data.Categories[1].Items.Count);
            Click(launcher, "SidePinned");
            Assert.Single(tiles.Items);
            Assert.Equal("app9", ((LaunchToolView.TileVm)tiles.Items[0]).Item.Id);
            categories.SelectedIndex = 1;
            WpfStaHost.Pump();
            Assert.Equal(4, tiles.Items.Count);
            host.Width = host.MinWidth;
            WpfStaHost.Pump();
            Assert.False(group.IsVisible);
            Assert.True(categories.IsVisible);
            Assert.Equal(1, categories.SelectedIndex);
            host.Width = 820;
            WpfStaHost.Pump();
            Assert.True(group.IsVisible);
            Assert.Equal(1, categories.SelectedIndex);
            Assert.Equal("sidebar", AppSettings.Load().LauncherLayout);
            Assert.Equal("b", launcher.Data.SelectedCategory);
        }, "en");
    }

    [Fact]
    public void Sidebar_RecentLaunchesFollowSuccessfulRunsAndCanBeTurnedOff()
    {
        WithLauncher("sidebar", (_, launcher, tiles) =>
        {
            LaunchToolView.StartProcessForTests = _ => { };
            try
            {
                launcher.TryQuickLaunchByIndex(2);
                launcher.TryQuickLaunchByIndex(3);
                Click(launcher, "SideRecent");
                Assert.Equal(["app4", "app3"], tiles.Items.Cast<LaunchToolView.TileVm>().Select(t => t.Item.Id));
                Click(launcher, "LayoutFocus");
                var toggle = Part<CheckBox>(launcher, "RecordVisits");
                Assert.True(toggle.IsChecked);
                toggle.IsChecked = false;
                WpfStaHost.Pump();
                Assert.False(AppSettings.Load().RecentLaunchesEnabled);
                launcher.TryQuickLaunchByIndex(0);
                Assert.Equal(2, AppSettings.Current.LaunchVisits.Count);
                Assert.False(Part<ItemsControl>(launcher, "RecentItems").IsVisible);
                toggle.IsChecked = true;
                WpfStaHost.Pump();
                Assert.True(AppSettings.Load().RecentLaunchesEnabled);
                Assert.Equal(2, Part<ItemsControl>(launcher, "RecentItems").Items.Count);
            }
            finally { LaunchToolView.StartProcessForTests = null; }
        });
    }

    [Fact]
    public void Sidebar_DefaultWidthSupportsTheRailAndNarrowModeRetainsVirtualSelection()
    {
        WithLauncher("sidebar", (host, view, tiles) =>
        {
            host.Width = 680;
            WpfStaHost.Pump();
            Assert.True(Part<FrameworkElement>(view, "SideGroups").IsVisible);
            Click(view, "SidePinned");
            host.Width = 480;
            WpfStaHost.Pump();
            Assert.True(Part<Button>(view, "CompactGroups").IsVisible);
            Assert.Single(tiles.Items);
            host.Width = 820;
            WpfStaHost.Pump();
            Assert.Equal("Active", Part<Button>(view, "SidePinned").Tag);
            tiles.SelectedIndex = 0;
            view.Call("ToggleDockPin", view, new RoutedEventArgs());
            WpfStaHost.Pump();
            Assert.Empty(tiles.Items);
            Assert.Equal("0", Part<TextBlock>(view, "PinnedCount").Text);
            Assert.Equal(12, view.Data.Categories.Sum(c => c.Items.Count));
        });
    }

    [Fact]
    public void Recents_PreferredNonDuplicatesAndConfirmedClearPreserveApplicationData()
    {
        WithLauncher("focus", (host, view, tiles) =>
        {
            var settings = AppSettings.Current;
            string saved = QuickCapture.SaveNote("Project notes");
            string workspace = "plan";
            view.Data.Workspaces.Add(new LaunchWorkspace { Id = workspace, Name = "Example", Steps = [new("app1")] });
            LaunchHistory.Record(settings, LaunchHistory.Plan, workspace);
            LaunchHistory.Record(settings, LaunchHistory.App, "app10");
            LaunchHistory.Record(settings, LaunchHistory.App, "app9");
            settings.Save();
            view.RefreshLaunchHistory();
            WpfStaHost.Pump();
            var list = Part<ItemsControl>(view, "RecentItems");
            Assert.Equal(["app10", workspace, saved], list.Items.OfType<VisitRow>().Select(r => r.Key));
            Click(view, "ShowAllVisits");
            Assert.Equal(4, list.Items.Count);
            Click(view, "ClearVisits");
            Assert.True(ThemeDialog.TryHandleEscape());
            WaitFor(() => !view.Field<bool>("_modalOpBusy"));
            Assert.Equal(4, settings.LaunchVisits.Count);

            Click(view, "ClearVisits");
            var overlay = (Grid)((Grid)host.Content).Children.Cast<UIElement>().Last();
            var confirm = FindButton(overlay, Loc.Get("Layout.Clear"));
            Assert.NotNull(confirm);
            confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(() => !view.Field<bool>("_modalOpBusy"));
            Assert.Empty(AppSettings.Load().LaunchVisits);
            Assert.Empty(list.Items);
            Assert.Contains(saved, AppSettings.Load().RecentFiles);
            Assert.True(System.IO.File.Exists(saved));
            Assert.Equal(6, tiles.Items.Count);
            Assert.True(view.Data.Categories[1].Items[0].DockPinned);
        });
    }

    static Button? FindButton(DependencyObject root, string text)
    {
        if (root is Button b && Equals(b.Content, text)) return b;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var result = FindButton(VisualTreeHelper.GetChild(root, i), text);
            if (result != null) return result;
        }
        return null;
    }

    static void WaitFor(Func<bool> predicate)
    {
        long end = Environment.TickCount64 + 4000;
        do
        {
            WpfStaHost.Pump();
            if (predicate()) return;
            Thread.Sleep(5);
        } while (Environment.TickCount64 < end);
        Assert.True(predicate());
    }

    [Fact]
    public void SuccessfulWorkspaceRecordsOnePlanWithoutAddingAllItsSteps()
    {
        WithLauncher("focus", (host, view, tiles) =>
        {
            var plan = new LaunchWorkspace { Id = "daily", Name = "Example", Steps = [new("app1"), new("app2")] };
            view.Data.Workspaces.Add(plan);
            var dialog = new WorkspaceWindow(view, plan.Id) { Owner = host, ShowActivated = false, Opacity = 0 };
            LaunchToolView.StartProcessForTests = _ => { };
            try
            {
                dialog.Show();
                var operation = dialog.RunAsync(false);
                WaitFor(() => operation.IsCompleted);
                operation.GetAwaiter().GetResult();
                var visit = Assert.Single(AppSettings.Load().LaunchVisits);
                Assert.Equal(LaunchHistory.Plan, visit.Kind);
                Assert.Equal("daily", visit.Key);
            }
            finally
            {
                dialog.Close();
                LaunchToolView.StartProcessForTests = null;
            }
        });
    }

    [Fact]
    public void TabsToSidebar_ReusesExistingShortcutsAndKeepsTheSelection()
    {
        WithLauncher("tabs", (_, view, tiles) =>
        {
            tiles.SelectedIndex = 2;
            var current = tiles.SelectedItem;
            var container = Assert.IsType<ListBoxItem>(tiles.ItemContainerGenerator.ContainerFromIndex(2));
            Click(view, "LayoutSidebar");
            Assert.Same(current, tiles.SelectedItem);
            Assert.Same(container, tiles.ItemContainerGenerator.ContainerFromIndex(2));
            Click(view, "LayoutTabs");
            Assert.Same(current, tiles.SelectedItem);
            Assert.Same(container, tiles.ItemContainerGenerator.ContainerFromIndex(2));
        });
    }

    [Fact]
    public void Focus_AddAndCancelDoesNotChangeLayout_AndNewItemsAreReachable()
    {
        WithLauncher("focus", (host, launcher, tiles) =>
        {
            Click(launcher, "FocusAddBtn");
            Click(launcher, "EditCancelBtn");
            Assert.Equal("focus", AppSettings.Load().LauncherLayout);
            Click(launcher, "FocusAddBtn");
            Part<TextBox>(launcher, "NameBox").Text = "ReadTheDocs";
            Part<TextBox>(launcher, "PathBox").Text = "https://example.org/new";
            var result = launcher.SaveEditAsync();
            WaitFor(() => result.IsCompleted);
            Assert.True(result.GetAwaiter().GetResult());
            Assert.Equal("focus", AppSettings.Load().LauncherLayout);
            Assert.Contains(tiles.Items.Cast<LaunchToolView.TileVm>(), t => t.Name == "ReadTheDocs");
            Assert.Equal(9, launcher.Data.Categories[0].Items.Count);
            Part<TextBox>(launcher, "SearchBox").Clear();
            WpfStaHost.Pump();
            Assert.Equal(6, tiles.Items.Count);
        });
    }

    [Theory]
    [InlineData("zh")]
    [InlineData("en")]
    public void SearchCommands_ReachAllLayoutsInBothLanguages(string language)
    {
        WithLauncher("tabs", (host, view, tiles) =>
        {
            var palette = new QuickSearch([], view.Data, [], new MdFolderIndex());
            void Run(string key)
            {
                var command = Assert.Single(palette.Query("> " + Loc.Get(key)), r => r.Key == key);
                Assert.False(string.IsNullOrWhiteSpace(command.Detail));
                Assert.NotEqual("\uE713", command.Glyph);
                var done = host.ActivateSearchResultAsync(command);
                WaitFor(() => done.IsCompleted);
                done.GetAwaiter().GetResult();
            }
            Run("Layout.GoFocus");
            Assert.Equal(6, tiles.Items.Count);
            Assert.True(Part<FrameworkElement>(view, "RecentPanel").IsVisible);
            Run("Layout.GoSide");
            Assert.True(Part<FrameworkElement>(view, "SideGroups").IsVisible);
            Run("Timeline.Go");
            Assert.True(Part<ListBox>(host, "TimelineList").IsVisible);
            Run("Layout.GoTabs");
            Assert.True(Part<ListBox>(view, "Cats").IsVisible);
            Assert.False(Part<FrameworkElement>(view, "SideGroups").IsVisible);
            Assert.True(AppSettings.Current.TodoTimelineView);
        }, language);
    }

    [Theory]
    [InlineData("focus", "zh")]
    [InlineData("focus", "en")]
    [InlineData("sidebar", "zh")]
    [InlineData("sidebar", "en")]
    public void LayoutSwitcher_RemainsReachableAtMinimumWidth(string layout, string lang)
    {
        WithLauncher(layout, (host, launcher, tiles) =>
        {
            host.Width = host.MinWidth;
            host.Height = host.MinHeight;
            WpfStaHost.Pump();
            var switcher=Part<Button>(launcher,"CompactViewMenu");
            Assert.True(switcher.IsVisible && switcher.ActualWidth>25);
            var x=switcher.TranslatePoint(new Point(),launcher).X;
            Assert.InRange(x,0,launcher.ActualWidth-switcher.ActualWidth+1);
            var menu=launcher.CompactOptions();
            menu.PlacementTarget=switcher;menu.IsOpen=true;WpfStaHost.Pump();
            Assert.True(menu.IsOpen);
            menu.IsOpen=false;
            var options=menu.Items.OfType<MenuItem>().Where(o=>o.Tag is string).ToList();
            Assert.Equal(new[]{"tabs","sidebar","focus","grid","list"},options.Select(o=>o.Tag as string));
            Assert.False(Part<Border>(launcher,"ViewSegments").IsVisible);
            if (layout == "focus")
            {
                var last = Assert.IsType<ListBoxItem>(tiles.ItemContainerGenerator.ContainerFromIndex(5));
                Assert.True(last.TranslatePoint(new Point(), launcher).Y + last.ActualHeight < launcher.ActualHeight);
                Assert.True(Part<FrameworkElement>(launcher, "RecentPanel").ActualHeight > 50);
            }
            foreach(var choice in options){
                choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));WpfStaHost.Pump();
                var tag=(string)choice.Tag;
                if(tag is "grid" or "list")Assert.Equal(tag,AppSettings.Load().LauncherViewMode);
                else Assert.Equal(tag,AppSettings.Load().LauncherLayout);
            }
        }, lang);
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class SurfaceTests
{
    [Fact]
    public void EmptyRecovery_UsesWholeSurfaceUntilAnArchiveAppears()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var window = new RecoveryWindow(host) { Opacity = 0, ShowActivated = false };
            try
            {
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                window.Show();
                WpfStaHost.Pump();
                var items = (ListBox)window.FindName("Items");
                var empty = Assert.IsAssignableFrom<FrameworkElement>(window.FindName("EmptyState"));
                var preview = (TextBox)window.FindName("PreviewText");
                Assert.False(items.HasItems);
                Assert.True(empty.IsVisible);
                Assert.False(items.IsVisible);
                Assert.False(preview.IsVisible);
                Assert.False(((Button)window.FindName("RestoreButton")).IsEnabled);

                TodoStorage.Save([new TodoItem { Text = "Archived" }]);
                Assert.True(DataBackup.TryCreateDailyAutoBackup());
                window.Call("RefreshItems");
                WpfStaHost.Pump();
                Assert.True(items.HasItems);
                Assert.False(empty.IsVisible);
                Assert.True(items.IsVisible);
                Assert.True(preview.IsVisible);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void NarrowLauncher_SearchHintFitsInBothLanguages()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var initial = Loc.Lang;
            try
            {
                host.Width = host.MinWidth;
                host.Show();
                host.SwitchLaunchCommand.Execute(null);
                var launcher = host.Field<LaunchToolView>("_launchView");
                foreach (var lang in new[] { "zh", "en" })
                {
                    Loc.SetLang(lang);
                    WpfStaHost.Pump();
                    var hint = Assert.IsType<TextBlock>(launcher.FindName("SearchHint"));
                    var measure = new TextBlock { Text = hint.Text, FontFamily = hint.FontFamily, FontSize = hint.FontSize };
                    measure.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    Assert.True(hint.IsVisible);
                    Assert.True(hint.ActualWidth >= measure.DesiredSize.Width - 1, $"{lang} {hint.ActualWidth} < {measure.DesiredSize.Width}");
                }
            }
            finally { Loc.SetLang(initial); }
        });
    }

    [Fact]
    public void QuickSearch_RendersOnlyVisibleResultsAndScrollsSelectionAcrossPages()
    {
        using var sb = new SandboxScope();
        TestWindow.With((_, _) =>
        {
            var index = new MdFolderIndex();
            var tasks = Enumerable.Range(1, 50).Select(n => new TodoItem { Text = $"Example {n}" }).ToList();
            var win = new PaletteWindow(new QuickSearch(tasks, new(), [], index), index)
            {
                Opacity = 0, ShowActivated = false, Height = 390, Width = 735
            };
            try
            {
                win.Show();
                var query = (TextBox)win.FindName("Query");
                var list = (ListBox)win.FindName("Results");
                var preview = (TextBlock)win.FindName("PreviewTitle");
                query.Text = "t:Example";
                var end = Environment.TickCount64 + 5000;
                while ((list.Items.Count < 20 || list.SelectedIndex != 0) && Environment.TickCount64 < end)
                {
                    WpfStaHost.Pump();
                    Thread.Sleep(5);
                }
                WpfStaHost.Pump();
                Assert.True(list.Items.Count >= 20);
                Assert.True(VirtualizingPanel.GetIsVirtualizing(list));
                Assert.Equal(0, VirtualizingPanel.GetCacheLength(list).CacheAfterViewport);
                Assert.Null(list.ItemContainerGenerator.ContainerFromIndex(18));
                void Navigate(Key key, int steps)
                {
                    for (int i = 0; i < steps; i++)
                    {
                        var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(query)!, Environment.TickCount, key)
                            { RoutedEvent = UIElement.PreviewKeyDownEvent };
                        query.RaiseEvent(e);
                        Assert.True(e.Handled);
                        WpfStaHost.Pump();
                        var item = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex));
                        var top = item.TranslatePoint(new Point(), list).Y;
                        Assert.True(top + item.ActualHeight > 0 && top < list.ActualHeight);
                        Assert.Equal(Assert.IsType<SearchResult>(list.SelectedItem).Title, preview.Text);
                    }
                }
                Navigate(Key.Down, 18);
                Assert.Equal(18, list.SelectedIndex);
                Navigate(Key.Up, 18);
                Assert.Equal(0, list.SelectedIndex);
            }
            finally { win.Close(); }
        });
    }

    [Fact]
    public void SelectedSnippet_FollowsThemeWithoutRetyping()
    {
        using var sb = new SandboxScope();
        TestWindow.With((_, _) =>
        {
            var index = new MdFolderIndex();
            var search = new QuickSearch([new() { Text = "read book", Details = "read next" }], new(), [], index);
            var win = new PaletteWindow(search, index) { Opacity = 0, ShowActivated = false };
            var originalMode = Theme.RequestedMode;
            var originalAccent = Theme.RequestedAccent;
            try
            {
                Theme.Apply(Theme.Light, Theme.AccentBlue);
                win.Show();
                var query = (TextBox)win.FindName("Query");
                query.Text = "t:read";
                var title = (TextBlock)win.FindName("PreviewTitle");
                var end = Environment.TickCount64 + 4000;
                while (title.Text != "read book" && Environment.TickCount64 < end)
                {
                    WpfStaHost.Pump();
                    Thread.Sleep(5);
                }
                Assert.Equal("read book", title.Text);
                Theme.Apply(Theme.Dark, Theme.AccentEmerald);
                WpfStaHost.Pump();
                foreach (var name in new[] { "PreviewTitle", "PreviewDetail" })
                {
                    var hit = ((TextBlock)win.FindName(name)).TextEffects[0];
                    Assert.Equal(4, hit.PositionCount);
                    Assert.Equal(Theme.Color("Accent"), Assert.IsType<SolidColorBrush>(hit.Foreground).Color);
                }
            }
            finally { win.Close(); Theme.Apply(originalMode, originalAccent); }
        });
    }

    [Fact]
    public void SearchScopePicker_PreservesWordsAndTracksTypedPrefix()
    {
        using var sb = new SandboxScope();
        TestWindow.With((_, _) =>
        {
            var index = new MdFolderIndex();
            var win = new PaletteWindow(new QuickSearch([], new(), [], index), index) { Opacity = 0, ShowActivated = false };
            try
            {
                win.Show(); WpfStaHost.Pump();
                var q = (TextBox)win.FindName("Query");
                q.Text = "N: annual report";
                var notes = Assert.IsAssignableFrom<ToggleButton>(win.FindName("ScopeNotes"));
                var tasks = Assert.IsAssignableFrom<ToggleButton>(win.FindName("ScopeTasks"));
                Assert.True(notes.IsChecked);
                tasks.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal("t: annual report", q.Text);
                Assert.Equal(q.Text.Length, q.CaretIndex);
                Assert.False(notes.IsChecked);
                Assert.True(tasks.IsChecked);
                tasks.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal("annual report", q.Text);
                Assert.False(tasks.IsChecked);
                q.Text = "D:\\reports";
                notes.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal("n: D:\\reports", q.Text);
            }
            finally { win.Close(); }
        });
    }

    [Fact]
    public void ToolResults_RestingRowsUseNoCardAndSelectionMovesTheIndicator()
    {
        using var sb = new SandboxScope();
        LauncherStorage.Save(new LauncherData
        {
            Categories = [new LaunchCategory { Items = [new() { Id = "a", Name = "Alpha", Path = "notepad" },
                new() { Id = "b", Name = "Beta", Path = "calc" }] }],
            Workspaces = [new LaunchWorkspace { Name = "Work", Steps = [new("a"), new("b")] }]
        });
        TestWindow.With((_, _) =>
        {
            var window = new WorkspaceWindow(new LaunchToolView(), null) { Opacity = 0, ShowActivated = false };
            try
            {
                window.Show();
                var list = (ListBox)window.FindName("Steps");
                list.SelectedIndex = 1;
                WpfStaHost.Pump();
                var row = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(0));
                row.ApplyTemplate();
                var cell = (Border)row.Template.FindName("Cell", row);
                Assert.Equal(0, ((SolidColorBrush)cell.Background).Color.A);
                Assert.Equal(new Thickness(0), cell.BorderThickness);
                var indicator = Assert.IsType<Border>(row.Template.FindName("RowIndicator", row));
                Assert.False(indicator.IsVisible);
                list.SelectedIndex = 0;
                WpfStaHost.Pump();
                Assert.True(indicator.IsVisible);
                list.SelectedIndex = 1;
                WpfStaHost.Pump();
                Assert.False(indicator.IsVisible);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void ActivityAtMinimumSize_ShowsScrollbarAndAtLeastOneCompleteTask()
    {
        using var sb = new SandboxScope();
        TestWindow.With((_, _) =>
        {
            var win = new ActivityWindow([new TodoViewModel(new TodoItem { Text = "check", IsDone = true, CompletedAt = DateTime.Today })])
            { Opacity = 0, ShowActivated = false };
            try
            {
                win.Height = win.MinHeight; win.Width = win.MinWidth;
                win.Show(); WpfStaHost.Pump(); win.UpdateLayout();
                var scroll = (ScrollViewer)win.FindName("Viewport");
                var tasks = (ListBox)win.FindName("DayTasks");
                Assert.True(scroll.ScrollableWidth > 0);
                var bar = Assert.IsType<ScrollBar>(scroll.Template.FindName("PART_HorizontalScrollBar", scroll));
                Assert.True(bar.IsVisible);
                Assert.InRange(bar.ActualHeight, 5, 12);
                var row = Assert.IsType<ListBoxItem>(tasks.ItemContainerGenerator.ContainerFromIndex(0));
                Assert.True(tasks.ActualHeight >= row.ActualHeight + 2, "Day tasks must have room for a full row");
            }
            finally { win.Close(); }
        });
    }

    [Fact]
    public void Launcher_OneResultStaysAtTheTop_AndEnglishToolbarFitsNarrowWindow()
    {
        using var sb = new SandboxScope();
        new AppSettings { Language = "en", FirstRunGuideShown = true }.Save();
        LauncherStorage.Save(new LauncherData
        {
            Categories = [new LaunchCategory
            {
                Name = "daily",
                Items = [new LaunchItem { Name = "Code", Path = "https://example.org/code" }]
            }]
        });
        TestWindow.With((host, _) =>
        {
            host.Width = 480; host.Height = 720; host.Show();
            host.SwitchLaunchCommand.Execute(null); WpfStaHost.Pump();
            var view = host.Field<LaunchToolView>("_launchView");
            var list = (ListBox)view.FindName("Tiles");
            var row = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(0));
            var surface = (Border)row.Template.FindName("Tile", row);
            Assert.True(surface.TranslatePoint(new Point(), list).Y < 12);
            Assert.True(((Border)view.FindName("CommandBarBorder")).ActualHeight < 48);
        });
    }
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class LaunchToolView
{
    internal const double SidebarMinWidth = 568;
    string _layout = "tabs";
    string? _scope;
    bool _sidebar;
    bool _showAllVisits;
    bool _syncVisits;
    bool _openingVisit;

    // Layout and presentation are independent. Searching restores the user's grid/list choice.
    public static readonly DependencyProperty FocusGridProperty =
        DependencyProperty.RegisterAttached("FocusGrid", typeof(bool), typeof(LaunchToolView),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetFocusGrid(DependencyObject target) => (bool)target.GetValue(FocusGridProperty);
    bool FocusHome => _layout == "focus" && !IsSearching;
    bool MixedItems => FocusHome || _scope != null;

    internal void ApplyAppearance(AppearancePreferences input)
    {
        var p = input.Normalize();
        Resources["LauncherArtSize"] = (double)p.IconSize;
        Resources["LauncherFocusSize"] = (double)Math.Min(54,p.IconSize+6);
        Resources["LauncherCellHeight"] = (double)p.TileHeight;
        Resources["LauncherTileGap"] = new Thickness(Math.Ceiling(p.IconGap/2d),0,Math.Ceiling(p.IconGap/2d),p.IconGap);
        Resources["LauncherArtworkMargin"] = new Thickness(0,p.Top,0,0);
        Resources["LauncherFocusMargin"] = new Thickness(0,p.Top-2,0,0);
        Resources["LauncherPinGap"] = new Thickness(-Math.Max(54,p.IconSize+18),p.Top-3,0,0);
        Resources["LauncherRowSize"] = (double)Math.Clamp(p.IconSize-12,20,36);
        Resources["LauncherRowHeight"] = (double)Math.Max(p.DenseGrid ? 38 : 44,p.IconSize+2);
        Resources["LauncherRowGap"] = new Thickness(0,0,0,p.IconGap/2);
        Tiles.SetValue(LauncherGrid.CellWidthProperty,p.ColumnWidth);
    }

    void InitializeLayouts()
    {
        _layout = AppSettings.NormalizeLauncherLayout(AppSettings.Current.LauncherLayout);
        LayoutShell.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) ApplyLayoutWidth(e.NewSize.Width);
        };
    }

    void Layout_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { CommandParameter: string mode }) SelectLayout(mode);
    }

    internal void SelectLayout(string mode)
    {
        if (_savingEdit || _modalOpBusy || EditPanel.IsVisible || ThemeDialog.IsOpen) return;
        mode = AppSettings.NormalizeLauncherLayout(mode);
        if (mode == _layout && !IsSearching && _scope == null) return;
        bool sameCategory = mode != "focus" && _layout != "focus" && !IsSearching && _scope == null;
        _layout = mode;
        _showAllVisits = false;
        _scope = null;
        SelectRealCategory();
        ClearLayoutQuery();
        var settings = AppSettings.Current;
        settings.LauncherLayout = mode;
        settings.Save();
        if (sameCategory)
        {
            SyncLayoutChrome();
            UpdateSearchChrome();
            UpdateDock();
            if (Tiles.SelectedItem != null)
            {
                Tiles.UpdateLayout();
                Tiles.ScrollIntoView(Tiles.SelectedItem);
            }
        }
        else
        {
            RenderTiles();
            TileScroller.ScrollToHome();
        }
        ScheduleFocusSearch();
    }

    void SelectRealCategory()
    {
        _suppressCatEvent = true;
        try { Cats.SelectedItem = _scope == null ? _cats.FirstOrDefault(c => c.Cat == _curCat) : null; }
        finally { _suppressCatEvent = false; }
    }

    void ClearLayoutQuery()
    {
        _suppressSearch = true;
        try { SearchBox.Clear(); }
        finally { _suppressSearch = false; }
    }

    void FocusAdd_Click(object sender, RoutedEventArgs e)
    {
        if (_savingEdit || _modalOpBusy || EditPanel.IsVisible || ThemeDialog.IsOpen) return;
        AddBtn_Click(sender, e);
    }

    void ApplyLayoutWidth(double width)
    {
        bool wide = _layout == "sidebar" && width >= SidebarMinWidth;
        if (_sidebar != wide)
        {
            _sidebar = wide;
            ClearTabHighlight();
            Grid.SetColumn(CategoryRail, wide ? 0 : 1);
            Grid.SetColumnSpan(CategoryRail, wide ? 1 : 2);
            Grid.SetRow(CategoryRail, wide ? 0 : 3);
            Grid.SetRowSpan(CategoryRail, wide ? 6 : 1);
            CategoryRail.Width = wide ? 150 : double.NaN;
            CategoryRail.Margin = wide ? new Thickness(0, 0, 18, 0) : new Thickness(0, 0, 0, 10);
            CategoryRail.Padding = wide ? new Thickness(0, 0, 8, 0) : new Thickness();
            CategoryRail.BorderThickness = wide ? new Thickness(0, 0, 1, 0) : new Thickness();
            SideGroups.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
            DockPanel.SetDock(WorkspacesBtn, wide ? Dock.Bottom : Dock.Right);
            AddCatBtn.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
            WorkspacesBtn.Margin = wide ? new Thickness(0, 6, 4, 0) : new Thickness(6, 0, 0, 0);
            if (wide) CatScroller.ClearValue(StyleProperty);
            else CatScroller.Style = (Style)Resources["CatScrollerStyle"];
            CatScroller.HorizontalScrollBarVisibility = wide ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            CatScroller.VerticalScrollBarVisibility = wide ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            Cats.ItemsPanel = (ItemsPanelTemplate)Resources[wide ? "CatStack" : "CatStrip"];
            Cats.ItemContainerStyle = (Style)Resources[wide ? "SideCategory" : "CatTab"];
            if (Cats.SelectedItem != null) Cats.ScrollIntoView(Cats.SelectedItem);
        }
        CompactGroups.Visibility = _layout == "sidebar" && !wide ? Visibility.Visible : Visibility.Collapsed;
        var available = width - (wide ? 168 : 0);
        bool inline = _layout != "focus" && available >= 770;
        Grid.SetRow(CommandBarBorder, inline ? 0 : 1);
        Grid.SetColumn(CommandBarBorder, inline ? 2 : 1);
        CommandBarBorder.Width = inline ? available >= 862 ? 494 : 386 : double.NaN;
        CommandBarBorder.Margin = inline ? new Thickness(12, 0, 0, 9) : new Thickness(0, 0, 0, 10);
        SearchBarBorder.Margin = inline ? new Thickness(0, 0, 0, 9) : new Thickness(0, 0, 0, 8);
        DockModeLabel.Visibility = width < 475 ? Visibility.Collapsed : Visibility.Visible;
        bool quiet = _layout == "focus" && EditPanel.Visibility != Visibility.Visible;
        bool focus = quiet && !IsSearching;
        double inset = quiet ? Math.Max(0, (width - Math.Clamp(width - 96, 628, 840)) / 2) : 0;
        var h = quiet && width >= 600 ? 18 : 0;
        LayoutHeader.Margin = new Thickness(inset, h, inset, quiet ? 17 : 12);
        LayoutBody.Margin = new Thickness(inset, 0, inset, 0);
        LayoutTitle.FontSize = width < 490 ? 15 : quiet ? 22 : 19;
        SearchInner.Margin = quiet ? new Thickness(15, 11, 12, 11) : new Thickness(11, 6, 8, 5);
        TileBody.Margin = focus ? new Thickness(0, width >= 600 ? 17 : 3, 0, width >= 600 ? 19 : 6) : new Thickness();
        TileBody.MinHeight = focus ? 85 : 0;
    }

    void SyncLayoutChrome()
    {
        bool editing = EditPanel.Visibility == Visibility.Visible;
        bool focus = FocusHome;
        if (focus != GetFocusGrid(this))
        {
            SetValue(FocusGridProperty, focus);
            ApplyViewMode(focus ? ViewModeGrid : AppSettings.Current.LauncherViewMode, save: false);
        }
        LayoutTitle.Text = Loc.Get(_layout == "focus" ? "Layout.Title" : "NavLaunch");
        LayoutFocus.Tag = _layout == "focus" ? "Active" : null;
        LayoutTabs.Tag = _layout == "tabs" ? "Active" : null;
        LayoutSidebar.Tag = _layout == "sidebar" ? "Active" : null;
        LayoutHeader.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        SortBtn.IsEnabled = !ConstrainedScope && !IsSearching;
        FocusAddBtn.Visibility = focus ? Visibility.Visible : Visibility.Collapsed;
        DockModeButton.Visibility = _layout == "tabs" ? Visibility.Visible : Visibility.Collapsed;
        CategoryRail.Visibility = _layout == "focus" ? Visibility.Collapsed : Visibility.Visible;
        CommandBarBorder.Visibility = focus ? Visibility.Collapsed : Visibility.Visible;
        RecentPanel.Visibility = focus && !editing ? Visibility.Visible : Visibility.Collapsed;
        ItemsHeight.Height = new GridLength(1, focus && !editing ? GridUnitType.Auto : GridUnitType.Star);
        VisitsHeight.Height = new GridLength(1, focus && !editing ? GridUnitType.Star : GridUnitType.Auto);
        ApplyLayoutWidth(LayoutShell.ActualWidth);
        string cat = string.IsNullOrWhiteSpace(_curCat.Name) ? Loc.Get("CatDefaultName") : _curCat.Name;
        AddBtn.ToolTip = FocusAddBtn.ToolTip = Loc.F("Layout.AddTo", cat);
        if (IsSearching) SyncScopeSelection();
        else SyncSidebar();
        if (focus && !editing) RefreshRecentItems();
        else RecentItems.ItemsSource = null;
    }

    void SyncSidebar()
    {
        if (_layout != "sidebar") return;
        foreach (var vm in _cats) vm.RefreshCount();
        AllCount.Text = _data.Categories.Sum(c => c.Items.Count).ToString();
        PinnedCount.Text = _data.Categories.Sum(c => c.Items.Count(i => i.DockPinned)).ToString();
        var settings = AppSettings.Current;
        RecentCount.Text = settings.RecentLaunchesEnabled
            ? LaunchHistory.Resolve(settings, _data).Count(r => r.Shortcut != null).ToString() : "–";
        SyncScopeSelection();
    }

    bool ConstrainedScope => _scope is "pinned" or "recent";

    void SyncScopeSelection()
    {
        if (_layout != "sidebar") return;
        SideAll.Tag = _scope == "all" ? "Active" : null;
        SidePinned.Tag = _scope == "pinned" ? "Active" : null;
        SideRecent.Tag = _scope == "recent" ? "Active" : null;
        CompactGroups.Content = Loc.Get(ScopeLabel(_scope)) + "  ▾";
    }

    static string ScopeLabel(string? scope) => scope switch
    {
        "all" => "Layout.All",
        "pinned" => "Layout.Fixed",
        "recent" => "Layout.Recent",
        _ => "Layout.Cats"
    };

    void Scope_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { CommandParameter: string key }) SelectScope(key);
    }

    void SelectScope(string key)
    {
        if (_savingEdit || _modalOpBusy || EditPanel.IsVisible || ThemeDialog.IsOpen || _layout != "sidebar") return;
        _scope = key is "all" or "pinned" or "recent" ? key : null;
        SelectRealCategory();
        RenderTiles();
        TileScroller.ScrollToHome();
        ScheduleFocusSearch();
    }

    void CompactGroups_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = CompactGroups, Placement = PlacementMode.Bottom };
        foreach (var key in new[] { "all", "pinned", "recent" })
        {
            var item = new MenuItem { Header = Loc.Get(ScopeLabel(key)), IsChecked = key == _scope };
            item.Click += (_, _) => SelectScope(key);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    IEnumerable<LaunchPick> MixedRows()
    {
        if (FocusHome) return LaunchCatalog.Focus(_data);
        if (_scope == "recent")
            return LaunchHistory.Resolve(AppSettings.Current, _data).Where(x => x.Shortcut != null).Select(x => x.Shortcut!);
        if (_scope == "pinned") return LaunchCatalog.Pinned(_data);
        var items = LaunchCatalog.All(_data);
        return _data.SortByCount ? items.OrderByDescending(x => x.Item.LaunchCount) : items;
    }

    void RevealAdded(LaunchItem item)
    {
        if (!FocusHome) return;
        // Show an addition outside the top six without pinning it or changing the saved layout.
        if (!_tiles.Any(t => ReferenceEquals(t.Item, item)))
            SearchBox.Text = item.Name;
        var match = _tiles.FirstOrDefault(t => ReferenceEquals(t.Item, item));
        if (match != null)
        {
            Tiles.SelectedItem = match;
            Tiles.ScrollIntoView(match);
        }
    }

    void AddToCurrentCategory(string[] files)
    {
        int before = _curCat.Items.Count;
        AddDroppedFiles(files, _curCat);
        bool added = before != _curCat.Items.Count;
        if (added && _scope is "recent" or "pinned")
        {
            _scope = null;
            SelectRealCategory();
        }
        ClearLayoutQuery();
        RenderTiles();
        if (added) RevealAdded(_curCat.Items[before]);
        SaveData();
    }

    void RefreshRecentItems()
    {
        var s = AppSettings.Current;
        _syncVisits = true;
        try { RecordVisits.IsChecked = s.RecentLaunchesEnabled; }
        finally { _syncVisits = false; }
        var all = LaunchHistory.Resolve(s, _data);
        // Prefer other useful entries in the preview while keeping the full chronological list.
        var preview = all.Where(r => r.Shortcut == null ||
            !_tiles.Any(t => ReferenceEquals(t.Item, r.Shortcut.Item))).Take(3).ToList();
        if (preview.Count == 0) preview = all.Take(3).ToList();
        if (preview.Count == all.Count) _showAllVisits = false;
        ResumeHeading.Text = Loc.Get(_showAllVisits ? "Layout.Active" : "Layout.Resume");
        ClearVisits.IsEnabled = s.LaunchVisits.Count > 0;
        ShowAllVisits.Visibility = all.Count > preview.Count ? Visibility.Visible : Visibility.Collapsed;
        ShowAllVisits.Content = Loc.Get(_showAllVisits ? "Layout.ShowLess" : "Layout.ShowMore");
        RecentItems.ItemsSource = _showAllVisits ? all : preview;
        RecentItems.Visibility = all.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        VisitEmpty.Visibility = all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        VisitEmpty.Text = Loc.Get(s.RecentLaunchesEnabled ? "Layout.NoHistory" : "Layout.Disabled");
    }

    void ShowVisits_Click(object sender, RoutedEventArgs e)
    {
        _showAllVisits = !_showAllVisits;
        RefreshRecentItems();
        VisitScroller.ScrollToHome();
    }

    internal void RefreshLaunchHistory()
    {
        if (FocusHome) RefreshRecentItems();
        if (_scope == "recent" && !IsSearching) RenderTiles();
        else SyncSidebar();
    }

    void RecordVisits_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncVisits || !IsLoaded) return;
        var s = AppSettings.Current;
        if (s.RecentLaunchesEnabled == (RecordVisits.IsChecked == true)) return;
        s.RecentLaunchesEnabled = RecordVisits.IsChecked == true;
        s.Save();
        RefreshLaunchHistory();
    }

    async void ClearVisits_Click(object sender, RoutedEventArgs e)
    {
        if (_modalOpBusy || ThemeDialog.IsOpen) return;
        _modalOpBusy = true;
        try
        {
            if (await ConfirmClearHistoryAsync()) RefreshLaunchHistory();
        }
        finally { _modalOpBusy = false; }
    }

    internal static async Task<bool> ConfirmClearHistoryAsync()
    {
        var s = AppSettings.Current;
        if (s.LaunchVisits.Count == 0 || !await ThemeDialog.ConfirmAsync(
                Loc.Get("Layout.Confirm"), Loc.Get("Layout.Clear"), danger: true)) return false;
        s.LaunchVisits.Clear();
        if (!s.TrySave().Success)
            await ThemeDialog.AlertAsync(Loc.Get("Layout.History"), Loc.Get("Shell.SaveFailedMsg"));
        return true;
    }

    async void Recent_Click(object sender, RoutedEventArgs e)
    {
        if (_openingVisit || _modalOpBusy || ThemeDialog.IsOpen || !FocusHome ||
            sender is not Button { DataContext: VisitRow visit }) return;
        _openingVisit = true;
        try
        {
            var current = LaunchHistory.Resolve(AppSettings.Current, _data)
                .FirstOrDefault(x => x.Kind == visit.Kind && x.Key == visit.Key);
            if (current == null)
            {
                RefreshRecentItems();
                await WarnAsync(Loc.Get("Layout.Unavailable"));
                return;
            }
            if (current.Shortcut is { } shortcut)
                await LaunchCoreAsync(new TileVm { Item = shortcut.Item, Category = shortcut.Category },
                    (Keyboard.Modifiers & ModifierKeys.Control) != 0);
            else if (current.Kind == LaunchHistory.Plan) ShowWorkspaces(current.Key);
            else if (current.Kind == LaunchHistory.Note && Window.GetWindow(this) is MainWindow host)
                await host.ActivateSearchResultAsync(new SearchResult(SearchKind.Note, current.Key, current.Title, ""));
        }
        catch (Exception ex)
        {
            AppLog.Error("Launcher.Recent", ex);
            await WarnAsync(Loc.Get("Layout.Unavailable"));
        }
        finally { _openingVisit = false; }
    }
}

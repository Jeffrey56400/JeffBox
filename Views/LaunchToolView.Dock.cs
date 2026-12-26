using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class LaunchToolView
{
    void Look_Click(object sender, RoutedEventArgs e) =>
        (Window.GetWindow(this) as MainWindow)?.ShowAppearance();

    sealed class SameShortcut : IEqualityComparer<LaunchItem>
    {
        public bool Equals(LaunchItem? x, LaunchItem? y) => ReferenceEquals(x, y) ||
            x != null && y != null && LaunchCatalog.SameTarget(x, y.Path, y.Arguments, y.WorkingDir);

        public int GetHashCode(LaunchItem item) => HashCode.Combine(
            LaunchCatalog.TargetHash(item.Path),
            StringComparer.Ordinal.GetHashCode(item.Arguments.Trim()),
            StringComparer.OrdinalIgnoreCase.GetHashCode(item.WorkingDir.Trim().TrimEnd('\\', '/')));
    }

    static readonly SameShortcut ShortcutEquality = new();

    void DockMode_Click(object sender, RoutedEventArgs e)
    {
        DockModeButton.ContextMenu.PlacementTarget = DockModeButton;
        DockModeButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        DockModeButton.ContextMenu.IsOpen = true;
    }

    void SelectDockMode(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { CommandParameter: string value }) return;
        var settings = AppSettings.Current;
        settings.LauncherDockMode = AppSettings.NormalizeDockMode(value);
        settings.Save();
        UpdateDock();
    }

    string SyncDockOptions()
    {
        var mode = AppSettings.NormalizeDockMode(AppSettings.Current.LauncherDockMode);
        foreach (MenuItem option in DockModeButton.ContextMenu.Items)
        {
            option.IsChecked = Equals(option.CommandParameter, mode);
            if (option.IsChecked)
                DockModeButton.ToolTip = $"{Loc.Get("Dock.Options")} · {option.Header}";
        }
        return mode;
    }

    void UpdateDock()
    {
        var mode = SyncDockOptions();
        if (_layout != "tabs" || IsSearching || EditPanel.Visibility == Visibility.Visible || mode == "hidden")
        {
            if (mode == "hidden") QuickDock.ItemsSource = null;
            DockSurface.Visibility = Visibility.Collapsed;
            return;
        }
        // Only filter the supplemental bar. The grid order and its Alt shortcuts stay untouched.
        var seen = mode == "full" ? null : new HashSet<LaunchItem>(_curCat.Items, ShortcutEquality);
        var candidates = _data.Categories.SelectMany(c => c.Items
            .Where(i => i.DockPinned || i.LaunchCount > 0).Select(i => (Item: i, Category:c)))
            .OrderByDescending(pair => pair.Item.DockPinned)
            .ThenBy(pair => LaunchCatalog.PinKey(pair.Item))
            .ThenByDescending(pair => pair.Item.LaunchCount)
            .Where(pair => seen == null || seen.Add(pair.Item) || mode == "pins" && pair.Item.DockPinned)
            .Take(8).ToArray();
        var rows = new List<TileVm>(candidates.Length);
        var pending = new List<TileVm>();
        foreach (var pair in candidates)
        {
            var visible = _tiles.FirstOrDefault(x => ReferenceEquals(x.Item, pair.Item));
            rows.Add(visible ?? CreateTileVm(pair.Item, pair.Category, pending));
        }
        QuickDock.ItemsSource = rows;
        DockSurface.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_renderCts is { IsCancellationRequested: false } cts)
            foreach (var vm in pending) _ = LoadTileIconAsync(vm, cts.Token);
    }

    internal bool SetSearchPin(LaunchItem item, bool pinned, int position = 0)
    {
        if (FindOwnerCategory(item) == null || LauncherStorage.LastLoadFailed ||
            LauncherStorage.SuppressSaveForRestore || _savingEdit || _modalOpBusy) return false;
        var old = LaunchCatalog.Pinned(_data).Select(p => p.Item).ToList();
        if (pinned && !item.DockPinned && old.Count >= 8) return false;
        var next = old.Where(x => x != item).ToList();
        if (pinned) next.Insert(position > 0 ? Math.Min(position - 1, next.Count) : next.Count, item);
        void Apply(List<LaunchItem> order)
        {
            item.DockPinned = order.Contains(item);
            item.PinOrder = 0;
            for (int i = 0; i < order.Count; i++) order[i].PinOrder = i + 1;
            SaveData();
        }
        Apply(next);
        if (!LauncherStorage.TryFlush().Success)
        {
            Apply(old);
            return false;
        }
        _tiles.FirstOrDefault(t => t.Item == item)?.RefreshTip(nameof(TileVm.Pinned));
        if (MixedItems) RenderTiles();
        else { SyncSidebar(); UpdateDock(); }
        return true;
    }

    void ToggleDockPin(object sender, RoutedEventArgs e)
    {
        var vm = _ctxTile ?? Selected;
        _ctxTile = null;
        if (vm == null || FindOwnerCategory(vm.Item) == null || LauncherStorage.LastLoadFailed) return;
        if (!vm.Item.DockPinned && _data.Categories.Sum(c => c.Items.Count(i => i.DockPinned)) >= 8)
        {
            _ = WarnAsync(Loc.Get("Dock.Full"), Loc.Get("Dock.Title"));
            return;
        }
        vm.Item.DockPinned = !vm.Item.DockPinned;
        vm.Item.PinOrder = 0;
        LaunchCatalog.NormalizePins(_data);
        vm.RefreshTip(nameof(TileVm.Pinned));
        SaveData();
        if (MixedItems) RenderTiles();
        else { SyncSidebar(); UpdateDock(); }
    }

    void BuildPinMenu(TileVm? vm)
    {
        PinOrderMenu.Items.Clear();
        bool available = vm?.Item.DockPinned == true && !LauncherStorage.LastLoadFailed;
        PinOrderMenu.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        if (!available || vm == null) return;
        int index = 0;
        foreach (var pick in LaunchCatalog.Pinned(_data))
        {
            int slot = index++;
            var target = new MenuItem
            {
                Header = Loc.F("Dock.Slot", slot + 1, pick.Item.Name),
                IsEnabled = pick.Item != vm.Item,
                IsChecked = pick.Item == vm.Item
            };
            target.Click += (_, _) => MovePinned(vm.Item, slot);
            PinOrderMenu.Items.Add(target);
        }
        PinOrderMenu.IsEnabled = index > 1;
    }

    void MovePinned(LaunchItem item, int slot)
    {
        if (LauncherStorage.LastLoadFailed || !item.DockPinned) return;
        var pins = LaunchCatalog.Pinned(_data).Select(p => p.Item).ToList();
        if (slot < 0 || slot >= pins.Count || !pins.Remove(item)) return;
        pins.Insert(slot, item);
        for (int i = 0; i < pins.Count; i++) pins[i].PinOrder = i + 1;
        SaveData();
        if (FocusHome || _scope == "pinned")
        {
            RenderTiles();
            Tiles.SelectedItem = _tiles.FirstOrDefault(t => t.Item == item);
        }
        else UpdateDock();
    }

    async void LaunchDockItem(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TileVm vm } button || _modalOpBusy ||
            ThemeDialog.IsOpen || FindOwnerCategory(vm.Item) == null || EditPanel.IsVisible) return;
        button.IsEnabled = false;
        try { await LaunchCoreAsync(vm, (Keyboard.Modifiers & ModifierKeys.Control) != 0); }
        finally { button.IsEnabled = true; }
    }

    void DockHover(object sender, MouseEventArgs e)
    {
        if (sender is not Button { Content: FrameworkElement content } button ||
            content.FindName("DockGlyph") is not Grid glyph) return;
        double target = Motion.Enabled && button.IsMouseOver ? 1.2 : 1;
        if (glyph.RenderTransform is not ScaleTransform { IsFrozen: false } scale)
            glyph.RenderTransform = scale = new ScaleTransform();
        double from = scale.ScaleX;
        scale.ScaleX = scale.ScaleY = target;
        var animation = Motion.Enabled ? Motion.Transition(from, target, 130) : null;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
    }
}

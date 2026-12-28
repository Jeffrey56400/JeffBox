using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class LaunchToolView
{
    AppearancePreferences _appearance = new();

    void Organize_Click(object sender, RoutedEventArgs e)
    {
        if (_modalOpBusy || _savingEdit || ThemeDialog.IsOpen || EditPanel.Visibility == Visibility.Visible ||
            Window.GetWindow(this) is not Window owner || LauncherStorage.LastLoadFailed) return;
        var window = new OrganizerWindow(this, MixedItems || IsSearching ? null : _curCat.Id) { Owner = owner };
        _modalOpBusy = true;
        try { window.ShowDialog(); }
        finally { _modalOpBusy = false; }
        if (window.EditId is string id)
        {
            var candidates = AllShortcuts().Where(t => t.Item.Id == id).Take(2).ToList();
            if (candidates.Count == 1) StartEdit(candidates[0]);
        }
    }

    internal bool ApplyOrganization(LauncherData replacement)
    {
        if (_savingEdit || LauncherStorage.LastLoadFailed || LauncherStorage.SuppressSaveForRestore ||
            replacement.Categories.Count == 0) return false;
        replacement.SelectedCategory = _curCat.Id;
        LauncherStorage.ScheduleSave(replacement);
        if (!LauncherStorage.TryFlush().Success)
        {
            LauncherStorage.ScheduleSave(_data);
            return false;
        }
        _data = replacement;
        _curCat = _data.Categories.FirstOrDefault(c => c.Id == replacement.SelectedCategory) ?? _data.Categories[0];
        _pinyinCache.Clear();
        _suppressCatEvent = true;
        try
        {
            _cats.Clear();
            foreach (var category in _data.Categories) _cats.Add(new CatVm { Cat = category });
            Cats.SelectedItem = _scope == null ? _cats.FirstOrDefault(c => c.Cat == _curCat) : null;
        }
        finally { _suppressCatEvent = false; }
        UpdateSortBtn();
        RefreshProject();
        RenderTiles();
        return true;
    }

    void HoverArt(object sender, MouseEventArgs e)
    {
        if (sender is not ListBoxItem tile || tile.Template?.FindName("Artwork", tile) is not FrameworkElement art) return;
        if (!Motion.Enabled || IsListView)
        {
            if (art.RenderTransform is TranslateTransform) art.ClearValue(RenderTransformProperty);
            return;
        }
        var move = art.RenderTransform as TranslateTransform ?? new TranslateTransform();
        double old = move.Y;
        art.RenderTransform = move;
        move.Y = tile.IsMouseOver ? -2 : 0;
        move.BeginAnimation(TranslateTransform.YProperty, Motion.Transition(old, move.Y, 125));
    }

    void SlideCategory(int from, int to)
    {
        if (!Motion.Enabled || !Cats.IsVisible || _sidebar || to < 0 || from < 0 ||
            Cats.ItemContainerGenerator.ContainerFromIndex(to) is not ListBoxItem current ||
            Cats.ItemContainerGenerator.ContainerFromIndex(from) is not ListBoxItem old ||
            current.Template?.FindName("ActiveBar", current) is not FrameworkElement bar) return;
        var dx = old.TranslatePoint(new Point(old.ActualWidth * .5, 0), current).X - current.ActualWidth * .5;
        var shift = new TranslateTransform();
        bar.RenderTransform = shift;
        shift.BeginAnimation(TranslateTransform.XProperty, Motion.Transition(Math.Clamp(dx, -160, 160), 0, 145));
    }
}

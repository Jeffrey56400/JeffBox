using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

public partial class ToolboxWindow
{
    sealed record Tile(Button Button, TextBlock Icon, TextBlock Title, TextBlock Detail, TextBlock Star);
    readonly Dictionary<string, Tile> _tiles = [];
    readonly Dictionary<string, Button> _shortcuts = [];
    readonly UniformGrid _catalog = new(), _extra = new();
    readonly TextBlock _noMatch = Hint("");
    bool _actionQueued;
    bool _managingGrid;

    void SetupCatalog()
    {
        _catalog.Columns = ColumnCount;
        _grids.Add(_catalog);
        _home.Children.Add(_catalog);
        _home.Children.Add(_extra); _grids.Add(_extra);
        _home.Children.Add(_noMatch);
        Theme.Changed += CatalogTheme;
        Loc.Instance.PropertyChanged += CatalogLanguage;
        Viewport.ScrollChanged += (_, _) => QueueActions();
        Body.SizeChanged += (_, _) => QueueActions();
        SizeChanged += (_, _) => SizeCatalog();
        foreach (var item in ToolCatalog.All)
        {
            var icon = Label(item.Icon, 20, false, "Accent");
            icon.FontFamily = (FontFamily)FindResource("IconFont");
            icon.VerticalAlignment = VerticalAlignment.Center;
            var star = Label("\uE735", 12, false, "Accent", new Thickness(4, 0, 0, 0));
            star.FontFamily = icon.FontFamily;
            star.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(star, Dock.Right);
            var name = Label(item.Name, 14, true);
            var detail = Label(item.Subtitle, 12, false, "TextSub");
            var text = Stack(name, detail);
            text.VerticalAlignment = VerticalAlignment.Center;
            var button = new Button
            {
                Style = (Style)FindResource("ToolCard"),
                Tag = item.Id,
                Content = new DockPanel { Children = { star, icon, text } }
            };
            var tile = new Tile(button, icon, name, detail, star);
            _tiles.Add(item.Id, tile);
            AutomationProperties.SetAutomationId(button, "Tool" + item.Id);
            button.Click += (_, _) => Open(item.Id);
            button.GotKeyboardFocus += (_, _) => Report(item.Summary);
            button.MouseEnter += (_, _) => Report(item.Summary);
            button.MouseLeave += (_, _) => { if (_active == null) Report(Loc.Get("Kit.Local")); };
            _catalog.Children.Add(button);
        }
        CatalogTheme("");
        UpdateCaptions();
        SizeCatalog();
    }

    void CatalogTheme(string _)
    {
        SizeCatalog();
        var colors = new Dictionary<string,Brush>();
        foreach (var item in ToolCatalog.All)
        {
            var icon = _tiles[item.Id].Icon;
            var accent = item.Section switch { "Life" => "amber", "Files" => "emerald", "Make" => "violet", "Data" => "blue", _ => Theme.RequestedAccent };
            if (SystemParameters.HighContrast) icon.SetResourceReference(ForegroundProperty, "TextMain");
            else
            {
                if(!colors.TryGetValue(accent,out var brush))
                {
                    brush = new SolidColorBrush(Theme.GetAccentPreviewColor(accent));
                    brush.Freeze();
                    colors[accent]=brush;
                }
                icon.Foreground = brush;
            }
        }
    }
    void CatalogLanguage(object? sender, PropertyChangedEventArgs e)
    {
        if (ClosedForWork) return;
        UpdateCaptions();
        Status.Text = ToolLabels.Translate(Status.Text);
        Status.ToolTip = Status.Text;
        foreach (var tool in _pages.Values.ToArray()) tool.RefreshLabels();
        ShowStep();
        if (_active == null) RefreshHome();
        else
        {
            PageTitle.Text = _active.Item.Name;
            Summary.Text = _active.Item.Summary;
            Summary.ToolTip = Summary.Text;
            UpdateStar();
            QueueActions();
        }
        NavigationLabels();
    }
    void UpdateCaptions()
    {
        foreach (RadioButton b in Groups.Children) b.Content = Loc.Get((string)b.Tag switch { "" => "Kit.All", "*" => "Kit.Favs", var key => "Kit.Group" + key });
        foreach (var item in ToolCatalog.All)
        {
            var tile = _tiles[item.Id];
            tile.Title.Text = item.Name; tile.Detail.Text = item.Subtitle; tile.Button.ToolTip = item.Summary;
            AutomationProperties.SetName(tile.Button, item.Name);
            AutomationProperties.SetHelpText(tile.Button, item.Summary);
        }
        if (_managing) _managingGrid = false;
        foreach (var pair in _shortcuts)
        {
            var item = ToolCatalog.Find(pair.Key)!;
            pair.Value.Content = item.Name;
            pair.Value.ToolTip = item.Summary;
        }
    }
    (bool Small,bool Dense,int Gap)? _tileSize;
    void SizeCatalog()
    {
        if (!_ready) return;
        bool small = Preferences.Density == "compact" || Preferences.Density == "auto" && ActualHeight is > 0 and < 500;
        bool dense = small || Preferences.Density == "auto" && ActualHeight is > 0 and < 670;
        int gap=Theme.Surface.Spacing;
        if(_tileSize==(small,dense,gap))return;
        _tileSize=(small,dense,gap);
        foreach (var tile in _tiles.Values)
        {
            tile.Button.Margin = dense ? new(0, 0, Math.Max(4,gap-2), small ? 3 : 4) : new(0, 0, gap+1, gap+1);
            tile.Button.Padding = small ? new(9, 4, 9, 4) : dense ? new(9, 2, 9, 2) : new(12, 9, 12, 9);
            tile.Button.MinHeight = small ? 40 : dense ? 49 : 75;
            tile.Icon.FontSize = dense ? 17 : 20;
            tile.Icon.Width = dense ? 19 : 23;
            tile.Icon.TextAlignment = TextAlignment.Center;
            tile.Icon.Margin = new Thickness(0, 0, dense ? 9 : 11, 0);
            tile.Title.FontSize = dense ? 13 : 14;
            tile.Detail.Margin = new Thickness(0, dense ? 1 : 4, 0, 0);
            tile.Detail.Visibility = Vis(!small);
        }
    }
    void Density_Click(object sender, RoutedEventArgs e)
    {
        string next = Preferences.Density switch { "auto" => "compact", "compact" => "roomy", _ => "auto" };
        if (!Persist(Preferences with { Density = next })) return;
        SizeCatalog(); RefreshHome();
    }
    void ManageTiles()
    {
        _catalog.Children.Clear();
        foreach (var item in ToolCatalog.All)
        {
            var toggle = new CheckBox
            {
                Style = (Style)FindResource("ProjectCheck"),
                Tag = item.Id,
                Content = item.Name,
                ToolTip = item.Summary,
                Margin = new Thickness(4, 12, 10, 14),
                IsChecked = !Preferences.Disabled.Contains(item.Id)
            };
            AutomationProperties.SetName(toggle, item.Name);
            toggle.Click += (_, _) =>
            {
                var off = new HashSet<string>(Preferences.Disabled);
                if (toggle.IsChecked == true) off.Remove(item.Id);
                else if (_pages.TryGetValue(item.Id, out var page) && page.HasDraft)
                {
                    toggle.IsChecked = true; Report(L("请先处理未保存的草稿。", "Finish the draft before hiding this tool."), true); return;
                }
                else off.Add(item.Id);
                if (!Persist(Preferences with { Disabled = off })) toggle.IsChecked = !Preferences.Disabled.Contains(item.Id);
            };
            _catalog.Children.Add(toggle);
        }
    }
    void RefreshHome()
    {
        if (!_ready || _active != null) return;
        Placeholder.Visibility = Vis(Query.Text.Length == 0);
        ClearQuery.Visibility = Vis(Query.Text.Length > 0);
        var pending = Drafts.Concat(Reviews).Distinct().Count() + _host.Observers.Count(x => x.Active);
        Resume.Content = pending > 0 ? L($"继续 · {pending}", $"Resume · {pending}") : L("工作台", "Desk");
        Resume.ToolTip = Loc.Get("Kit.DescDesk");
        Manage.Content = _managing ? Loc.Get("Done") : L("管理工具", "Manage");
        Density.Content = Preferences.Density switch { "compact" => L("紧凑", "Compact"), "roomy" => L("舒展", "Roomy"), _ => L("自动", "Auto") };
        Density.ToolTip = L("切换工具密度 · 自动 / 紧凑 / 舒展", "Tool density · Auto / Compact / Roomy");
        var matches = ToolCatalog.Ordered(Query.Text, Preferences).Where(t =>
            (_filter.Length == 0 || _filter == "*" && Preferences.Favorites.Contains(t.Id) || t.Section == _filter)
            && (_managing || !Preferences.Disabled.Contains(t.Id))).ToList();
        if (_managing)
        {
            if (!_managingGrid) ManageTiles();
            foreach (CheckBox toggle in _catalog.Children) toggle.Visibility = Vis(matches.Contains(ToolCatalog.Find((string)toggle.Tag)!));
        }
        else
        {
            if (_managingGrid) { _catalog.Children.Clear(); foreach (var t in _tiles.Values) _catalog.Children.Add(t.Button); }
            foreach (var item in ToolCatalog.All)
            {
                var tile = _tiles[item.Id]; bool starred = Preferences.Favorites.Contains(item.Id);
                tile.Button.Visibility = Vis(matches.Contains(item));
                if ((tile.Star.Visibility == Visibility.Visible) != starred || !tile.Button.IsInitialized)
                {
                    tile.Star.Visibility = Vis(starred);
                    tile.Button.SetResourceReference(BackgroundProperty, starred ? "Card" : "Bg");
                }
            }
            int index = 0;
            foreach (var item in matches)
            {
                var btn = _tiles[item.Id].Button;
                while (index < _catalog.Children.Count && _catalog.Children[index].Visibility != Visibility.Visible)
                    index++;
                if (_catalog.Children[index] != btn)
                {
                    _catalog.Children.Remove(btn);
                    _catalog.Children.Insert(index, btn);
                }
                index++;
            }
        }
        _managingGrid = _managing;
        int extraCount = 0;
        string[] terms = Query.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (var extra in ToolCatalog.More)
        {
            bool visible = !_managing && _filter == "" && terms.Length > 0 && extra.Score(terms) >= 0 &&
                !Preferences.Disabled.Contains(extra.Id);
            if (!_shortcuts.TryGetValue(extra.Id, out var command))
            {
                if (!visible) continue;
                command = new Button { Content = extra.Name, Tag = extra.Id, Style = StyleOf("ChipBtn"), ToolTip = extra.Summary, Margin = Gap };
                command.Click += (_, _) => Open(extra.Id);
                int at = ToolCatalog.More.TakeWhile(t => t != extra).Count(t => _shortcuts.ContainsKey(t.Id));
                _shortcuts[extra.Id] = command;
                _extra.Children.Insert(at, command);
            }
            command.Visibility = Vis(visible);
            if (visible) extraCount++;
        }
        _extra.Visibility = Vis(extraCount != 0);
        _noMatch.Text = _filter == "*" ? L("打开工具后点星标收藏。", "Use the star in a tool to add a favorite.") : Loc.Get("Kit.Empty");
        _noMatch.Visibility = Vis(matches.Count + extraCount == 0);
        Viewport.ScrollToHome();
        Report(_managing ? L("取消勾选会隐藏入口。活动任务需单独停止。", "Uncheck to hide a tool. Stop active jobs separately.") :
            (matches.Count + extraCount) + " · " + Loc.Get("Kit.Local"));
    }
}

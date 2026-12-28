using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using TodoApp.Services;
using TodoApp.Views;

namespace TodoApp;

public partial class MainWindow
{
    SmartList[] _shownLists = [];
    TodoQueryOptions? _smartOptions;
    string? _smartLocale;

    internal SmartList SnapshotRule(string name) => new()
    {
        Name = name.Trim(), Query = _searchQuery.Trim(),
        Filter = TodoQuery.FormatTodoFilter(_filter, _quickFilter), Sort = TodoQuery.FormatTodoSort(_sortMode)
    };

    internal bool ChangeList(SmartList row, bool remove = false)
    {
        if (AppSettings.LastLoadFailed || _shutdown.IsClosingCommitted || _saveSuppressedByRestore) return false;
        var before = _settings.SmartLists;
        var next = before.ToList();
        int at = next.FindIndex(r => r.Id == row.Id);
        if (remove)
        {
            if (at < 0) return false;
            next.RemoveAt(at);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(row.Name) || next.Any(r => r.Id != row.Id &&
                r.Name.Equals(row.Name.Trim(), StringComparison.OrdinalIgnoreCase))) return false;
            if (at < 0) next.Add(row); else next[at] = row;
        }
        _settings.SmartLists = SmartList.Normalize(next);
        if (!_settings.TrySave().Success)
        {
            _settings.SmartLists = before;
            return false;
        }
        _smartOptions = null;
        _launchView?.RefreshProject();
        RefreshSmartBar(new(_filter, _quickFilter, _searchQuery, _sortMode));
        return true;
    }

    internal void UseSmartList(TodoQueryOptions options)
    {
        if (!_ready || _shutdown.IsClosingCommitted) return;
        if (_tab != ToolTab.Todo) SwitchTool(ToolTab.Todo);
        if (_timelineMode || _calMode) SetTodoPresentation(calendar: false, timeline: false, save: true);
        _ready = false;
        _suppressQuickFilterEvent = true;
        try
        {
            _quickFilter = options.Quick;
            _filter = options.Status;
            _sortMode = options.Sort;
            _searchQuery = options.Search ?? "";
            SearchBox.Text = _searchQuery;
            FilterAll.IsChecked = _filter == TodoStatusFilter.All;
            FilterDone.IsChecked = _filter == TodoStatusFilter.Done;
            FilterActive.IsChecked = _filter == TodoStatusFilter.Active;
            QuickTodayBtn.IsChecked = _quickFilter == TodoQuickFilter.Today;
            QuickOverdueBtn.IsChecked = _quickFilter == TodoQuickFilter.Overdue;
            QuickUpcomingBtn.IsChecked = _quickFilter == TodoQuickFilter.Upcoming;
            SortCombo.SelectedIndex = (int)_sortMode;
        }
        finally { _ready = true; _suppressQuickFilterEvent = false; }
        ApplyFilter();
        if (_view.Count > 0) ListItems.ScrollIntoView(_view[0]);
    }

    void ClearSmart_Click(object sender, RoutedEventArgs e) => UseSmartList(new(Sort: _sortMode));

    void RefreshSmartBar(TodoQueryOptions options)
    {
        if (PinnedLists == null || _smartOptions == options && _smartLocale == Loc.Lang &&
            _shownLists.SequenceEqual(_settings.SmartLists)) return;
        _shownLists = _settings.SmartLists.ToArray();
        _smartOptions = options;
        _smartLocale = Loc.Lang;
        PinnedLists.Children.Clear();
        bool active = false;
        foreach (var rule in _shownLists.OrderByDescending(x => x.Pinned))
        {
            bool current = rule.Options == options;
            if (!rule.Pinned && !current) continue;
            active |= current;
            var button = new Button
            {
                Content = new TextBlock { Text = rule.Name, MaxWidth = 170, TextTrimming = TextTrimming.CharacterEllipsis },
                Style = (Style)FindResource("GhostBtn"), ToolTip = rule.Name,
                FontSize = 12, Padding = new Thickness(9,4,9,4), Margin = new Thickness(0,0,5,0),
                FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal,
                ContextMenu = ListTools(rule)
            };
            button.SetResourceReference(ForegroundProperty, current ? "Accent" : "TextBody");
            System.Windows.Automation.AutomationProperties.SetName(button, rule.Name);
            button.Click += (_, _) => UseSmartList(rule.Options);
            PinnedLists.Children.Add(button);
        }
        if (!active && options.Quick is TodoQuickFilter.Tomorrow or TodoQuickFilter.Unscheduled)
        {
            var text = new TextBlock { Text = Loc.Get(options.Quick == TodoQuickFilter.Tomorrow ? "Lists.Tomorrow" : "Lists.Undated"),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2,0,5,0) };
            text.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            PinnedLists.Children.Insert(0, text);
            active = true;
        }
        SavedListBar.Visibility = PinnedLists.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearSmart.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
    }

    static MenuItem RuleCommand(string title, Action action)
    {
        var item = new MenuItem { Header = title.Replace("_","__") };
        item.Click += (_, _) => action();
        return item;
    }

    ContextMenu ListTools(SmartList list)
    {
        var tools = new ContextMenu();
        tools.Items.Add(RuleCommand(Loc.Get("Lists.Rename"), () => EditSmartList(list)));
        tools.Items.Add(RuleCommand(Loc.Get(list.Pinned ? "Lists.Unpin" : "Lists.Pin"), () =>
        {
            if (!ChangeList(list with { Pinned = !list.Pinned })) ReportSmartFailure();
        }));
        tools.Items.Add(RuleCommand(Loc.Get("Lists.Delete"), () => DeleteSmartList(list)));
        return tools;
    }

    void ReportSmartFailure() => _ = ThemeDialog.AlertAsync(Loc.Get("Lists.Title"), Loc.Get("Lists.NoChanges"));

    async void EditSmartList(SmartList? existing)
    {
        var rule = existing ?? SnapshotRule(_searchQuery);
        string? name = (await ThemeDialog.PromptAsync(Loc.Get("Lists.Title"), Loc.Get("Lists.Name"), rule.Name))?.Trim();
        if (string.IsNullOrEmpty(name) || _shutdown.IsClosingCommitted) return;
        if (_settings.SmartLists.Any(r => r.Id != rule.Id && r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            await ThemeDialog.AlertAsync(Loc.Get("Lists.Title"), Loc.Get("Lists.Exists"));
            return;
        }
        if (!ChangeList(rule with { Name = name })) ReportSmartFailure();
    }

    async void DeleteSmartList(SmartList rule)
    {
        if (await ThemeDialog.ConfirmAsync(Loc.F("Lists.Remove", rule.Name)) && !ChangeList(rule,true)) ReportSmartFailure();
    }

    void SmartLists_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = SmartListsButton, Placement = PlacementMode.Bottom };
        menu.Items.Add(RuleCommand(Loc.Get("Lists.Save"), () => EditSmartList(null)));
        menu.Items.Add(RuleCommand(Loc.Get("Lists.Reset"), () => UseSmartList(new(Sort: _sortMode))));
        menu.Items.Add(new Separator());
        menu.Items.Add(RuleCommand(Loc.Get("Lists.Tomorrow"), () => UseSmartList(new(TodoStatusFilter.Active, TodoQuickFilter.Tomorrow, _searchQuery, _sortMode))));
        menu.Items.Add(RuleCommand(Loc.Get("Lists.Undated"), () => UseSmartList(new(TodoStatusFilter.Active, TodoQuickFilter.Unscheduled, _searchQuery, _sortMode))));
        if (_settings.SmartLists.Count > 0)
        {
            menu.Items.Add(new Separator());
            var admin = new MenuItem { Header = Loc.Get("Lists.Manage") };
            foreach (var list in _settings.SmartLists.OrderByDescending(s => s.Pinned))
            {
                var entry = RuleCommand(list.Name, () => UseSmartList(list.Options));
                entry.IsChecked = list.Options == _smartOptions;
                entry.ToolTip = string.IsNullOrWhiteSpace(list.Query) ? list.Name : list.Query;
                menu.Items.Add(entry);
                var actions = new MenuItem { Header = list.Name.Replace("_","__") };
                var sub = ListTools(list);
                while (sub.Items.Count > 0)
                {
                    var command = sub.Items[0];
                    sub.Items.RemoveAt(0);
                    actions.Items.Add(command);
                }
                admin.Items.Add(actions);
            }
            menu.Items.Add(new Separator());
            menu.Items.Add(admin);
        }
        menu.IsOpen = true;
    }
}

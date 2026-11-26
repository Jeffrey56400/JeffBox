using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TodoApp.Services;

namespace TodoApp.Views;
using UserControl = System.Windows.Controls.UserControl;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using DragEventArgs = System.Windows.DragEventArgs;
using DataFormats = System.Windows.DataFormats;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using DragDropEffects = System.Windows.DragDropEffects;
using Brushes = System.Windows.Media.Brushes;
using DataObject = System.Windows.DataObject;

/// <summary>
/// 快捷启动：多分类磁贴墙。单击启动，拖动磁贴排序或拖到分类页签移动，
/// 拖入程序 / 快捷方式 / 文件 / 文件夹即可添加；支持跨分类实时模糊与拼音首字母搜索。
/// </summary>
public partial class LaunchToolView : UserControl
{
    const string TileDragFmt = "TodoApp_LaunchTile";

    /// <summary>快捷方式启动成功后触发；参数 keepOpen 为 true 表示按住了 Ctrl 临时保留窗口</summary>
    public event Action<bool>? Launched;

    public class TileVm : System.ComponentModel.INotifyPropertyChanged
    {
        public required LaunchItem Item { get; init; }
        public required LaunchCategory Category { get; init; }
        public string Name => Item.Name;
        public string Path => Item.Path;

        ImageSource? _icon;
        public ImageSource? Icon
        {
            get => _icon;
            set
            {
                if (ReferenceEquals(_icon, value)) return;
                _icon = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Icon)));
            }
        }

        public string CountTip =>
            (Item.LaunchCount > 0
                ? Loc.F("LaunchCountFmt", Item.LaunchCount)
                : Loc.Get("LaunchCountZero"))
            + "\n" + Loc.Get("Launcher.CtrlKeepTip");

        public void RefreshTip(string prop = nameof(CountTip)) =>
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(prop));

        public override string ToString() => Name;

        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    }

    public class CatVm
    {
        public required LaunchCategory Cat { get; init; }
        public string Name => string.IsNullOrEmpty(Cat.Name) ? Loc.Get("CatDefaultName") : Cat.Name;
        public override string ToString() => Name;
    }

    readonly ObservableCollection<CatVm> _cats = new();
    readonly ObservableCollection<TileVm> _tiles = new();
    readonly Dictionary<LaunchItem, (string Name, string Initials)> _pinyinCache = new();
    LauncherData _data = new();
    LaunchCategory _curCat = new();
    LaunchItem? _editItem;            // null = 新增
    CatVm? _ctxCat;                   // 右键的分类
    TileVm? _ctxTile;                 // 右键的磁贴
    bool _suppressCatEvent;
    bool _suppressSearch;
    bool _corruptWarned;
    bool _savingEdit;
    ListBoxItem? _dropTab;            // 拖拽悬停高亮的页签
    CancellationTokenSource? _renderCts;
    CancellationTokenSource? _editIconCts;

    // 磁贴拖拽状态
    Point _dragStart;
    TileVm? _dragTile;
    bool _potentialDrag;
    bool _wasDragging;

    public LaunchToolView()
    {
        InitializeComponent();
        LauncherStorage.EnsureExitHook();
        Tiles.ItemsSource = _tiles;
        Cats.ItemsSource = _cats;
        IsVisibleChanged += LaunchToolView_IsVisibleChanged;
        PreviewKeyDown += LaunchToolView_PreviewKeyDown;
        PreviewTextInput += LaunchToolView_PreviewTextInput;
        LoadData();
    }

    public void OnShown()
    {
        WarnIfCorruptOnce();
        ScheduleFocusSearch();
    }

    void LaunchToolView_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            WarnIfCorruptOnce();
            ScheduleFocusSearch();
        }
    }

    void ScheduleFocusSearch() =>
        Dispatcher.BeginInvoke(FocusSearch, DispatcherPriority.Input);

    void FocusSearch()
    {
        if (!IsVisible) return;
        if (EditPanel.Visibility == Visibility.Visible)
        {
            NameBox.Focus();
            return;
        }
        var alreadyInSearch = SearchBox.IsKeyboardFocusWithin;
        SearchBox.Focus();
        if (!alreadyInSearch && SearchBox.Text.Length > 0)
            SearchBox.SelectAll();
    }

    void WarnIfCorruptOnce()
    {
        if (!LauncherStorage.LastLoadFailed || _corruptWarned) return;
        CorruptBanner.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() =>
        {
            if (_corruptWarned || !IsVisible) return;
            var win = Window.GetWindow(this);
            if (win == null || !win.IsVisible) return;
            _corruptWarned = true;
            _ = WarnAsync(Loc.Get("Launcher.DataCorruptHint"), Loc.Get("Launcher.DataCorruptTitle"));
        }, DispatcherPriority.Loaded);
    }

    public void RefreshLocale()
    {
        if (_cats.Count == 0) return;
        UpdateSortBtn();
        var selCat = (Cats.SelectedItem as CatVm)?.Cat;
        _cats.Clear();
        foreach (var c in _data.Categories) _cats.Add(new CatVm { Cat = c });
        // 恢复选中而不触发切换保存
        _suppressCatEvent = true;
        Cats.SelectedItem = _cats.FirstOrDefault(c => c.Cat == selCat) ?? _cats.FirstOrDefault();
        _suppressCatEvent = false;
        foreach (var t in _tiles) t.RefreshTip();
        UpdateSearchChrome();
    }

    // ---------- 数据 ----------

    void LoadData()
    {
        _data = LauncherStorage.Load();
        _curCat = _data.Categories[0];
        foreach (var c in _data.Categories) _cats.Add(new CatVm { Cat = c });

        var idx = _data.Categories.FindIndex(c => c.Id == _data.SelectedCategory);
        _suppressCatEvent = true;
        Cats.SelectedIndex = idx >= 0 ? idx : 0;
        _suppressCatEvent = false;
        _curCat = _data.Categories[Math.Max(0, Cats.SelectedIndex)];
        if (LauncherStorage.LastLoadFailed)
            CorruptBanner.Visibility = Visibility.Visible;
        RenderTiles();
        UpdateSortBtn();
    }

    void SaveData()
    {
        _data.SelectedCategory = _curCat.Id;
        LauncherStorage.ScheduleSave(_data);
    }

    bool IsSearching => !string.IsNullOrWhiteSpace(SearchBox.Text);

    string GetCachedInitials(LaunchItem item)
    {
        if (_pinyinCache.TryGetValue(item, out var entry) && entry.Name == item.Name)
            return entry.Initials;
        var initials = Pinyin.GetInitials(item.Name);
        _pinyinCache[item] = (item.Name, initials);
        return initials;
    }

    void RenderTiles()
    {
        _ctxTile = null;
        _renderCts?.Cancel();
        _renderCts?.Dispose();
        var cts = _renderCts = new CancellationTokenSource();

        _tiles.Clear();
        var query = SearchBox.Text.Trim();
        var searching = query.Length > 0;
        var pendingIcons = new List<TileVm>();

        if (searching)
        {
            var hits = new List<(LaunchItem Item, LaunchCategory Cat, int Score)>();
            foreach (var cat in _data.Categories)
            {
                foreach (var it in cat.Items)
                {
                    var score = Pinyin.ScoreItem(query, it.Name, GetCachedInitials(it), it.Path, it.Arguments);
                    if (score.HasValue)
                        hits.Add((it, cat, score.Value));
                }
            }
            var orderedHits = hits
                .OrderByDescending(h => h.Score)
                .ThenByDescending(h => h.Item.LaunchCount);
            foreach (var h in orderedHits)
            {
                var vm = CreateTileVm(h.Item, h.Cat, pendingIcons);
                _tiles.Add(vm);
            }
        }
        else
        {
            // 最常用排序：次数降序（稳定），并列时保持手动顺序；手动模式按列表原序
            var ordered = _data.SortByCount
                ? _curCat.Items.OrderByDescending(it => it.LaunchCount)
                : _curCat.Items.AsEnumerable();
            foreach (var it in ordered)
            {
                var vm = CreateTileVm(it, _curCat, pendingIcons);
                _tiles.Add(vm);
            }
        }

        UpdateSearchChrome();
        if (searching && _tiles.Count > 0)
        {
            Tiles.SelectedIndex = 0;
            Tiles.ScrollIntoView(_tiles[0]);
        }

        foreach (var vm in pendingIcons)
            _ = LoadTileIconAsync(vm, cts.Token);
    }

    TileVm CreateTileVm(LaunchItem item, LaunchCategory ownerCat, List<TileVm> pendingIcons)
    {
        var hasCached = IconExtract.TryGetTileIconCached(item.Path, item.IconPath, out var cachedIcon);
        var vm = new TileVm
        {
            Item = item,
            Category = ownerCat,
            Icon = hasCached ? cachedIcon : null,
        };
        if (!hasCached)
            pendingIcons.Add(vm);
        return vm;
    }

    async Task LoadTileIconAsync(TileVm vm, CancellationToken ct)
    {
        try
        {
            var icon = await IconExtract.GetTileIconAsync(vm.Item.Path, vm.Item.IconPath, ct);
            if (!ct.IsCancellationRequested && icon != null)
                vm.Icon = icon;
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    void UpdateSearchChrome()
    {
        var searching = IsSearching;
        Cats.Opacity = searching ? 0.45 : 1.0;
        if (searching)
        {
            SearchScopeTb.Text = Loc.F("Launcher.SearchScope", _tiles.Count);
            SearchScopeTb.Visibility = Visibility.Visible;
            EmptyStateText.Text = Loc.Get("Launcher.SearchEmpty");
        }
        else
        {
            SearchScopeTb.Visibility = Visibility.Collapsed;
            EmptyStateText.Text = Loc.Get("LaunchEmpty");
        }
        EmptyState.Visibility = _tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>排序或搜索模式下顺序自动决定，不能把展示顺序写回手动排序列表</summary>
    bool ManualOrder => !_data.SortByCount && !IsSearching;

    void SyncTilesOrderToItems()
    {
        if (!ManualOrder) return;
        _curCat.Items = _tiles.Select(t => t.Item).ToList();
    }

    void UpdateSortBtn() =>
        SortBtn.Content = Loc.Get(_data.SortByCount ? "LaunchSortCount" : "LaunchSortManual");

    void SortBtn_Click(object sender, RoutedEventArgs e)
    {
        _data.SortByCount = !_data.SortByCount;
        UpdateSortBtn();
        SaveData();
        RenderTiles();
    }

    TileVm? Selected => Tiles.SelectedItem as TileVm;

    void ClearSearch(bool focus = true)
    {
        if (SearchBox.Text.Length > 0)
        {
            _suppressSearch = true;
            SearchBox.Text = "";
            _suppressSearch = false;
            RenderTiles();
        }
        if (focus) FocusSearch();
    }

    // ---------- 搜索与键盘流 ----------

    void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressSearch) return;
        RenderTiles();
    }

    void SearchClearBtn_Click(object sender, RoutedEventArgs e) => ClearSearch(focus: true);

    void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ThemeDialog.IsOpen) return;
        if (e.Key == Key.Down)
        {
            MoveTileSelection(+1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            MoveTileSelection(-1);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            var target = Selected ?? _tiles.FirstOrDefault();
            if (target != null)
            {
                Launch(target);
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Escape)
        {
            if (SearchBox.Text.Length > 0)
            {
                ClearSearch(focus: true);
                e.Handled = true;
            }
            else if (EditPanel.Visibility == Visibility.Visible)
            {
                CloseEditPanel();
                e.Handled = true;
            }
        }
    }

    void MoveTileSelection(int delta)
    {
        if (_tiles.Count == 0) return;
        var idx = Tiles.SelectedIndex;
        int next = idx < 0
            ? (delta > 0 ? 0 : _tiles.Count - 1)
            : Math.Clamp(idx + delta, 0, _tiles.Count - 1);
        Tiles.SelectedIndex = next;
        Tiles.ScrollIntoView(_tiles[next]);
    }

    void LaunchToolView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ThemeDialog.IsOpen) return;
        if (e.Key != Key.Escape) return;
        if (EditPanel.Visibility == Visibility.Visible)
        {
            CloseEditPanel();
            FocusSearch();
            e.Handled = true;
        }
        else if (SearchBox.Text.Length > 0)
        {
            ClearSearch(focus: true);
            e.Handled = true;
        }
    }

    void LaunchToolView_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (ThemeDialog.IsOpen || EditPanel.Visibility == Visibility.Visible) return;
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase) return;
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return;
        if (string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;

        SearchBox.Focus();
        var caret = SearchBox.CaretIndex;
        var text = SearchBox.Text;
        if (SearchBox.SelectionLength > 0)
        {
            var start = SearchBox.SelectionStart;
            text = text.Remove(start, SearchBox.SelectionLength);
            caret = start;
        }
        SearchBox.Text = text.Insert(caret, e.Text);
        SearchBox.CaretIndex = caret + e.Text.Length;
        e.Handled = true;
    }

    // ---------- 分类页签 ----------

    void Cats_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsSearching) return;
        var hit = HitCat(e.OriginalSource);
        if (hit == null) return;
        // 搜索状态下点击分类页签：退出搜索并回到对应分类（即使点的是当前已选中页签）
        if (hit.Cat == _curCat)
        {
            ClearSearch(focus: false);
            e.Handled = true;
        }
    }

    void Cats_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressCatEvent) return;
        if (Cats.SelectedItem is not CatVm vm) return;
        _curCat = vm.Cat;
        if (IsSearching)
        {
            _suppressSearch = true;
            SearchBox.Text = "";
            _suppressSearch = false;
        }
        RenderTiles();
        SaveData();
    }

    async void AddCatBtn_Click(object sender, RoutedEventArgs e)
    {
        var name = await AskCategoryNameAsync(Loc.Get("LaunchNewCat"), "");
        if (name == null) return;
        var cat = new LaunchCategory { Name = name };
        var at = Math.Max(0, _data.Categories.IndexOf(_curCat) + 1);
        _data.Categories.Insert(at, cat);
        _cats.Insert(at, new CatVm { Cat = cat });
        _suppressCatEvent = true;
        Cats.SelectedIndex = at;
        _suppressCatEvent = false;
        _curCat = cat;
        ClearSearch(focus: false);
        RenderTiles();
        SaveData();
    }

    async Task<string?> AskCategoryNameAsync(string title, string initial)
    {
        // 空输入时确定按钮本就禁用，返回 null 即取消
        return await ThemeDialog.PromptAsync(title, Loc.Get("CatNamePlaceholder"), initial);
    }

    void Cats_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        _ctxCat = HitCat(e.OriginalSource) ?? Cats.SelectedItem as CatVm;
    }

    CatVm? HitCat(object src)
    {
        var d = src as DependencyObject;
        while (d != null && d != Cats)
        {
            if (d is ListBoxItem lbi && lbi.Content is CatVm vm) return vm;
            d = VisualTreeHelper.GetParent(d);
        }
        return null;
    }

    async void CatRename_Click(object sender, RoutedEventArgs e)
    {
        if (_ctxCat == null) return;
        var name = await AskCategoryNameAsync(Loc.Get("LaunchRenameCat"),
            string.IsNullOrEmpty(_ctxCat.Cat.Name) ? Loc.Get("CatDefaultName") : _ctxCat.Cat.Name);
        if (name == null) return;
        _ctxCat.Cat.Name = name;
        RefreshLocale();
        SaveData();
    }

    async void CatDelete_Click(object sender, RoutedEventArgs e)
    {
        var vm = _ctxCat;
        if (vm == null) return;
        if (_data.Categories.Count <= 1)
        {
            await WarnAsync(Loc.Get("LaunchLastCat"));
            return;
        }
        if (vm.Cat.Items.Count > 0)
        {
            if (!await ThemeDialog.ConfirmAsync(
                    Loc.F("ConfirmDeleteCatFmt", vm.Name, vm.Cat.Items.Count),
                    Loc.Get("Delete"), danger: true))
                return;
        }
        var idx = _data.Categories.IndexOf(vm.Cat);
        _data.Categories.RemoveAt(idx);
        _cats.RemoveAt(idx);
        if (vm.Cat == _curCat)
        {
            var next = Math.Min(idx, _data.Categories.Count - 1);
            _suppressCatEvent = true;
            Cats.SelectedIndex = next;
            _suppressCatEvent = false;
            _curCat = _data.Categories[next];
            RenderTiles();
        }
        else if (IsSearching)
        {
            RenderTiles();
        }
        SaveData();
    }

    void CatMoveUp_Click(object sender, RoutedEventArgs e) => MoveCat(_ctxCat, -1);
    void CatMoveDown_Click(object sender, RoutedEventArgs e) => MoveCat(_ctxCat, +1);

    void MoveCat(CatVm? vm, int delta)
    {
        if (vm == null) return;
        var idx = _data.Categories.IndexOf(vm.Cat);
        var to = idx + delta;
        if (to < 0 || to >= _data.Categories.Count) return;
        (_data.Categories[idx], _data.Categories[to]) = (_data.Categories[to], _data.Categories[idx]);
        (_cats[idx], _cats[to]) = (_cats[to], _cats[idx]);
        _suppressCatEvent = true;
        var sel = Cats.SelectedItem;
        Cats.SelectedItem = null;
        Cats.SelectedItem = sel;
        _suppressCatEvent = false;
        SaveData();
    }

    // 磁贴拖到页签上 → 移动到该分类；拖文件到页签 → 加进该分类
    void CatTab_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(TileDragFmt) || e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            var lbi = HitCatItem(e.OriginalSource);
            if (!ReferenceEquals(lbi, _dropTab))
            {
                ClearTabHighlight();
                _dropTab = lbi;
                if (_dropTab != null)
                {
                    if (_dropTab.Template.FindName("Bd", _dropTab) is Border bd)
                        bd.Background = Theme.Brush("Accent");
                    if (_dropTab.Template.FindName("Txt", _dropTab) is TextBlock txt)
                        txt.Foreground = Brushes.White;
                }
            }
        }
        else e.Effects = DragDropEffects.None;
    }

    ListBoxItem? HitCatItem(object src)
    {
        var d = src as DependencyObject;
        while (d != null && d != Cats)
        {
            if (d is ListBoxItem lbi) return lbi;
            d = VisualTreeHelper.GetParent(d);
        }
        return null;
    }

    void ClearTabHighlight()
    {
        if (_dropTab != null)
        {
            if (_dropTab.Template.FindName("Bd", _dropTab) is Border bd)
                bd.SetValue(Border.BackgroundProperty, DependencyProperty.UnsetValue);
            if (_dropTab.Template.FindName("Txt", _dropTab) is TextBlock txt)
                txt.SetValue(TextBlock.ForegroundProperty, DependencyProperty.UnsetValue);
        }
        _dropTab = null;
    }

    void CatTab_DragLeave(object sender, DragEventArgs e) => ClearTabHighlight();

    void CatTab_Drop(object sender, DragEventArgs e)
    {
        ClearTabHighlight();
        var target = HitCat(e.OriginalSource)?.Cat ?? _curCat;
        if (e.Data.GetDataPresent(TileDragFmt))
        {
            e.Handled = true;
            var vm = _dragTile;
            if (vm == null || vm.Item.Path == "") return;
            if (target == vm.Category) return; // 已在目标分类，无需处理
            _data.Categories.ForEach(c => c.Items.RemoveAll(i => ReferenceEquals(i, vm.Item)));
            target.Items.Add(vm.Item);
            RenderTiles();
            SaveData();
        }
        else if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                 e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            e.Handled = true;
            AddDroppedFiles(files, target);
            if (target == _curCat && !IsSearching) RenderTiles();
            SaveData();
        }
    }

    // ---------- 增删改 ----------

    void AddBtn_Click(object sender, RoutedEventArgs e)
    {
        _editItem = null;
        NameBox.Text = "";
        PathBox.Text = "";
        ArgsBox.Text = "";
        WorkDirBox.Text = "";
        _editIconPath = "";
        RefreshEditIcon();
        OpenEditPanel();
    }

    void EditBtn_Click(object sender, RoutedEventArgs e)
    {
        var sel = _ctxTile ?? Selected;
        _ctxTile = null;
        if (sel == null) return;
        StartEdit(sel);
    }

    void StartEdit(TileVm vm)
    {
        _editItem = vm.Item;
        NameBox.Text = vm.Item.Name;
        PathBox.Text = vm.Item.Path;
        ArgsBox.Text = vm.Item.Arguments;
        WorkDirBox.Text = vm.Item.WorkingDir;
        _editIconPath = vm.Item.IconPath;
        RefreshEditIcon();
        Tiles.SelectedItem = vm;
        OpenEditPanel();
    }

    async void DeleteBtn_Click(object sender, RoutedEventArgs e)
    {
        var sel = _ctxTile ?? Selected;
        _ctxTile = null;
        if (sel == null) return;
        if (!await ThemeDialog.ConfirmAsync(Loc.F("ConfirmDelete", sel.Item.Name),
                Loc.Get("Delete"), danger: true))
            return;
        var owner = FindOwnerCategory(sel.Item) ?? sel.Category;
        owner.Items.Remove(sel.Item);
        _pinyinCache.Remove(sel.Item);
        SaveData();
        RenderTiles();
    }

    LaunchCategory? FindOwnerCategory(LaunchItem item) =>
        _data.Categories.FirstOrDefault(c => c.Items.Contains(item));

    void OpenEditPanel()
    {
        EditPanel.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() => NameBox.Focus(), DispatcherPriority.Input);
    }

    void CloseEditPanel() => EditPanel.Visibility = Visibility.Collapsed;

    void EditField_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            EditOkBtn_Click(sender, e);
        }
    }

    async void EditOkBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_savingEdit) return;
        var rawPath = PathBox.Text.Trim();
        var name = NameBox.Text.Trim();
        var args = ArgsBox.Text.Trim();
        var rawWorkDir = LauncherTarget.UnwrapOuterQuotes(WorkDirBox.Text.Trim());
        if (rawPath.Length == 0)
        {
            PathBox.Focus();
            return;
        }

        _savingEdit = true;
        EditOkBtn.IsEnabled = false;
        try
        {
            var (kind, normalizedPath, workDirOk) = await Task.Run(() =>
            {
                var k = LauncherTarget.Classify(rawPath, out var norm, out _);
                var wdOk = true;
                if (rawWorkDir.Length > 0)
                {
                    var expandedWd = Environment.ExpandEnvironmentVariables(rawWorkDir);
                    wdOk = Directory.Exists(expandedWd);
                }
                return (k, norm, wdOk);
            });

            if (kind is LaunchTargetKind.Empty or LaunchTargetKind.Invalid)
            {
                await WarnAsync(Loc.F("Launcher.InvalidTarget", normalizedPath));
                PathBox.Focus();
                return;
            }
            if (!workDirOk)
            {
                await WarnAsync(Loc.F("Launcher.InvalidWorkDir", rawWorkDir));
                WorkDirBox.Focus();
                return;
            }

            if (name.Length == 0)
                name = LauncherTarget.SuggestName(normalizedPath);

            if (_editItem != null)
            {
                _editItem.Name = name;
                _editItem.Path = normalizedPath;
                _editItem.Arguments = args;
                _editItem.WorkingDir = rawWorkDir;
                _editItem.IconPath = _editIconPath;
                _pinyinCache.Remove(_editItem);
            }
            else
            {
                var item = new LaunchItem
                {
                    Name = name,
                    Path = normalizedPath,
                    Arguments = args,
                    WorkingDir = rawWorkDir,
                    IconPath = _editIconPath,
                };
                _curCat.Items.Add(item);
                if (IsSearching)
                {
                    _suppressSearch = true;
                    SearchBox.Text = "";
                    _suppressSearch = false;
                }
            }

            SaveData();
            RenderTiles();
            CloseEditPanel();
            FocusSearch();
        }
        finally
        {
            _savingEdit = false;
            EditOkBtn.IsEnabled = true;
        }
    }

    void EditCancelBtn_Click(object sender, RoutedEventArgs e)
    {
        CloseEditPanel();
        FocusSearch();
    }

    string _editIconPath = "";

    async void RefreshEditIcon()
    {
        _editIconCts?.Cancel();
        _editIconCts?.Dispose();
        var cts = _editIconCts = new CancellationTokenSource();

        var hasIcon = _editIconPath.Length > 0;
        IconClearBtn.IsEnabled = hasIcon;
        if (!hasIcon)
        {
            IconPreview.Source = null;
            IconPreview.Visibility = Visibility.Collapsed;
            IconPlaceholder.Visibility = Visibility.Visible;
            return;
        }

        if (IconExtract.TryGetCustomCached(_editIconPath, out var cached))
        {
            IconPreview.Source = cached;
            IconPreview.Visibility = cached != null ? Visibility.Visible : Visibility.Collapsed;
            IconPlaceholder.Visibility = cached != null ? Visibility.Collapsed : Visibility.Visible;
            return;
        }

        IconPreview.Source = null;
        IconPreview.Visibility = Visibility.Collapsed;
        IconPlaceholder.Visibility = Visibility.Visible;
        try
        {
            var icon = await IconExtract.GetCustomAsync(_editIconPath, cts.Token);
            if (cts.IsCancellationRequested) return;
            IconPreview.Source = icon;
            IconPreview.Visibility = icon != null ? Visibility.Visible : Visibility.Collapsed;
            IconPlaceholder.Visibility = icon != null ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    void IconPickBtn_Click(object sender, RoutedEventArgs e)
    {
        var ofd = new Microsoft.Win32.OpenFileDialog
        {
            Filter = Loc.Get("FilterIcon"),
            Title = Loc.Get("LaunchIconPick"),
        };
        if (ofd.ShowDialog(Window.GetWindow(this)) != true) return;
        if (!File.Exists(ofd.FileName)) return;
        _editIconPath = ofd.FileName;
        RefreshEditIcon();
    }

    void IconClearBtn_Click(object sender, RoutedEventArgs e)
    {
        _editIconPath = "";
        RefreshEditIcon();
    }

    void BrowseAppBtn_Click(object sender, RoutedEventArgs e)
    {
        var ofd = new Microsoft.Win32.OpenFileDialog
        {
            Filter = Loc.Get("FilterApp"),
            Title = Loc.Get("LaunchPickApp"),
            CheckFileExists = false,
        };
        if (ofd.ShowDialog(Window.GetWindow(this)) != true) return;
        PathBox.Text = ofd.FileName;
        if (NameBox.Text.Trim().Length == 0)
            NameBox.Text = Path.GetFileNameWithoutExtension(ofd.FileName);
    }

    void BrowseFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = Loc.Get("LaunchBrowse") };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        PathBox.Text = dlg.FolderName;
        if (NameBox.Text.Trim().Length == 0)
            NameBox.Text = Path.GetFileName(dlg.FolderName.TrimEnd('\\', '/'));
    }

    void BrowseWorkDirBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = Loc.Get("Launcher.WorkDirLabel") };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        WorkDirBox.Text = dlg.FolderName;
    }

    // ---------- 磁贴右键菜单 ----------

    void Tiles_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _ctxTile = null;
    }

    void Tiles_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var vm = HitTile(e.OriginalSource, out var lbi);
        if (vm == null)
        {
            _ctxTile = null;
            Tiles.SelectedItem = null;
            return;
        }
        if (lbi != null) lbi.IsSelected = true;
        _ctxTile = vm;
    }

    void Tiles_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var vm = HitTile(e.OriginalSource, out var lbi);
        if (vm == null)
        {
            _ctxTile = null;
            Tiles.SelectedItem = null;
            return;
        }
        if (lbi != null) lbi.IsSelected = true;
        _ctxTile = vm;
    }

    void Tiles_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (e.CursorLeft >= 0 || e.CursorTop >= 0)
        {
            // 鼠标右键：只有点在磁贴上才弹出右键菜单，点空白处清空选择并阻止弹框
            var vm = HitTile(e.OriginalSource, out _);
            if (vm == null)
            {
                _ctxTile = null;
                Tiles.SelectedItem = null;
                e.Handled = true;
            }
        }
        else
        {
            // 键盘菜单键：必须有当前选中磁贴
            _ctxTile = null;
            if (Selected == null) e.Handled = true;
        }
    }

    void TileMenu_Opened(object sender, RoutedEventArgs e)
    {
        var vm = _ctxTile ?? Selected;
        TileMoveMenu.Items.Clear();
        TileMoveUpItem.IsEnabled = ManualOrder;
        TileMoveDownItem.IsEnabled = ManualOrder;
        if (vm == null) return;
        var owner = FindOwnerCategory(vm.Item) ?? vm.Category;
        var others = _data.Categories.Where(c => c != owner).ToList();
        if (others.Count == 0)
        {
            var none = new MenuItem { Header = Loc.Get("LaunchNoOtherCat"), IsEnabled = false };
            TileMoveMenu.Items.Add(none);
            return;
        }
        foreach (var cat in others)
        {
            var target = cat; // 闭包捕获
            var label = string.IsNullOrEmpty(cat.Name) ? Loc.Get("CatDefaultName") : cat.Name;
            var mi = new MenuItem { Header = label };
            mi.Click += (_, _) => MoveTileTo(vm, target);
            TileMoveMenu.Items.Add(mi);
        }
    }

    void TileMenu_Closed(object sender, RoutedEventArgs e)
    {
        // 延迟到 MenuItem.Click 派发之后再清空 _ctxTile，避免 Esc 取消菜单后残留
        Dispatcher.BeginInvoke(() => _ctxTile = null, DispatcherPriority.Background);
    }

    void MoveTileTo(TileVm vm, LaunchCategory target)
    {
        _ctxTile = null;
        _data.Categories.ForEach(c => c.Items.RemoveAll(i => ReferenceEquals(i, vm.Item)));
        target.Items.Add(vm.Item);
        SaveData();
        RenderTiles();
    }

    void TileOpen_Click(object sender, RoutedEventArgs e)
    {
        var vm = _ctxTile ?? Selected;
        _ctxTile = null;
        if (vm != null) Launch(vm);
    }

    void TileEdit_Click(object sender, RoutedEventArgs e)
    {
        var vm = _ctxTile ?? Selected;
        _ctxTile = null;
        if (vm != null) StartEdit(vm);
    }

    void TileDelete_Click(object sender, RoutedEventArgs e) => DeleteBtn_Click(sender, e);

    void TileMoveUp_Click(object sender, RoutedEventArgs e)
    {
        var vm = _ctxTile ?? Selected;
        _ctxTile = null;
        MoveTile(vm, -1);
    }

    void TileMoveDown_Click(object sender, RoutedEventArgs e)
    {
        var vm = _ctxTile ?? Selected;
        _ctxTile = null;
        MoveTile(vm, +1);
    }

    void MoveTile(TileVm? vm, int delta)
    {
        if (vm == null || !ManualOrder) return;
        var idx = _tiles.IndexOf(vm);
        var to = idx + delta;
        if (idx < 0 || to < 0 || to >= _tiles.Count) return;
        _tiles.Move(idx, to);
        SyncTilesOrderToItems();
        SaveData();
    }

    // ---------- 单击启动 / 拖动排序 ----------

    void Tiles_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _ctxTile = null;
        _wasDragging = false;
        _potentialDrag = false;
        var vm = HitTile(e.OriginalSource, out _);
        if (vm == null)
        {
            Tiles.SelectedItem = null;
            return;
        }
        _dragTile = vm;
        _dragStart = e.GetPosition(Tiles);
        _potentialDrag = true;
    }

    void Tiles_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_potentialDrag || e.LeftButton != MouseButtonState.Pressed || _dragTile == null) return;
        var pos = e.GetPosition(Tiles);
        if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _potentialDrag = false;
        _wasDragging = true;
        var tile = _dragTile;
        var data = new DataObject();
        data.SetData(TileDragFmt, tile);
        try
        {
            DragDrop.DoDragDrop(Tiles, data, DragDropEffects.Move);
        }
        finally
        {
            _dragTile = null;
            // 拖到页签的场景已在 CatTab_Drop 处理；这里统一把当前磁贴顺序防抖落盘
            SyncTilesOrderToItems();
            SaveData();
        }
    }

    void Tiles_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_wasDragging) { _wasDragging = false; return; } // 刚完成拖动，不当作单击
        var vm = HitTile(e.OriginalSource, out var lbi);
        if (vm == null) return;
        if (lbi != null) lbi.IsSelected = true;
        Launch(vm);
    }

    TileVm? HitTile(object src, out ListBoxItem? lbi)
    {
        var d = src as DependencyObject;
        while (d != null && d != Tiles)
        {
            if (d is ListBoxItem item)
            {
                lbi = item;
                return Tiles.ItemContainerGenerator.ItemFromContainer(item) as TileVm;
            }
            d = VisualTreeHelper.GetParent(d);
        }
        lbi = null;
        return null;
    }

    void Tiles_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(TileDragFmt))
        {
            e.Effects = ManualOrder ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;

            // 拖到边缘时自动滚动
            var sp = e.GetPosition(TileScroller);
            if (sp.Y <= 24) TileScroller.ScrollToVerticalOffset(TileScroller.VerticalOffset - 20);
            else if (sp.Y >= TileScroller.ActualHeight - 24)
                TileScroller.ScrollToVerticalOffset(TileScroller.VerticalOffset + 20);

            if (!ManualOrder) return; // 次数排序或搜索模式下顺序自动决定，不做拖动重排
            var vm = _dragTile;
            if (vm == null) return;
            var idx = TileInsertIndexFromPoint(e.GetPosition(Tiles));
            if (idx < 0) return;
            var from = _tiles.IndexOf(vm);
            // idx 是"插入位置"(0..Count)；Move 需要移除后的目标下标，右移要 -1，
            // 否则 Move 先 Remove 再 Insert 越界，条目会从集合中丢失
            var to = idx > from ? idx - 1 : idx;
            if (from >= 0 && to >= 0 && to < _tiles.Count && to != from)
            {
                try
                {
                    _tiles.Move(from, to);
                    Tiles.UpdateLayout(); // 让后续命中测试用新布局
                }
                catch
                {
                    if (!_tiles.Contains(vm))
                        _tiles.Insert(Math.Clamp(to, 0, _tiles.Count), vm); // 兜底防丢失
                }
            }
        }
        else if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else e.Effects = DragDropEffects.None;
    }

    /// <summary>光标处应插入的磁贴下标；-1 表示位置无效不移动</summary>
    int TileInsertIndexFromPoint(Point p)
    {
        var lastBottom = 0.0;
        for (var i = 0; i < _tiles.Count; i++)
        {
            if (Tiles.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem lbi) continue;
            var r = new Rect(lbi.TranslatePoint(new Point(), Tiles), lbi.RenderSize);
            lastBottom = Math.Max(lastBottom, r.Bottom);
            if (r.Contains(p)) return p.X <= r.Left + r.Width / 2 ? i : i + 1;
        }
        // 空白区域：低于最后一行才允许追加到末尾
        return p.Y > lastBottom ? _tiles.Count : -1;
    }

    void Tiles_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(TileDragFmt))
        {
            e.Handled = true;
            SyncTilesOrderToItems();
            SaveData();
        }
        else if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                 e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            e.Handled = true;
            AddDroppedFiles(files, _curCat);
            if (IsSearching) ClearSearch(focus: false);
            else RenderTiles();
            SaveData();
        }
    }

    void Tiles_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; if (Selected != null) Launch(Selected); }
        else if (e.Key == Key.F2) { e.Handled = true; EditBtn_Click(sender, e); }
        else if (e.Key == Key.Delete) { e.Handled = true; DeleteBtn_Click(sender, e); }
        else if (e.Key == Key.Back && SearchBox.Text.Length > 0)
        {
            e.Handled = true;
            SearchBox.Focus();
            SearchBox.Text = SearchBox.Text[..^1];
            SearchBox.CaretIndex = SearchBox.Text.Length;
        }
    }

    void Launch(TileVm vm) =>
        _ = LaunchCoreAsync(vm, (Keyboard.Modifiers & ModifierKeys.Control) != 0);

    internal async Task<bool> LaunchCoreAsync(TileVm vm, bool keepOpen)
    {
        vm.Item.LaunchCount++;
        vm.RefreshTip();
        SaveData();
        if (_data.SortByCount && !IsSearching) RenderTiles(); // 次数变化后立即按热度重排

        try
        {
            var rawTarget = LauncherTarget.UnwrapOuterQuotes(vm.Item.Path.Trim());
            var target = Environment.ExpandEnvironmentVariables(rawTarget);
            var psi = new ProcessStartInfo(target) { UseShellExecute = true };
            if (!string.IsNullOrWhiteSpace(vm.Item.Arguments))
                psi.Arguments = Environment.ExpandEnvironmentVariables(vm.Item.Arguments.Trim());
            if (!string.IsNullOrWhiteSpace(vm.Item.WorkingDir))
                psi.WorkingDirectory = Environment.ExpandEnvironmentVariables(
                    LauncherTarget.UnwrapOuterQuotes(vm.Item.WorkingDir.Trim()));

            // 允许即将启动的子进程拿到前台焦点（尤其配合后续主窗口隐藏）
            Native.AllowSetForegroundWindow(Native.ASFW_ANY);
            await Task.Run(() =>
            {
                using var _ = Process.Start(psi);
            });
            Launched?.Invoke(keepOpen);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("LaunchToolView.Launch", ex);
            await WarnAsync(Loc.Get("ImportFailed") + " · " + vm.Item.Path, Loc.Get("Launcher.LaunchFailedTitle"));
            return false;
        }
    }

    // ---------- 外部拖入添加 ----------

    void View_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else e.Effects = DragDropEffects.None;
    }

    void View_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
        e.Handled = true;
        AddDroppedFiles(files, _curCat);
        if (IsSearching) ClearSearch(focus: false);
        else RenderTiles();
        SaveData();
    }

    void AddDroppedFiles(string[] files, LaunchCategory cat)
    {
        foreach (var f in files)
        {
            if (!Directory.Exists(f) && !File.Exists(f)) continue;
            if (cat.Items.Any(i => i.Path.Equals(f, StringComparison.OrdinalIgnoreCase))) continue;
            var trimmed = f.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var name = Path.GetFileNameWithoutExtension(trimmed);
            if (string.IsNullOrEmpty(name)) name = trimmed;
            cat.Items.Add(new LaunchItem { Name = name, Path = f });
        }
    }

    static Task WarnAsync(string msg, string? title = null) =>
        ThemeDialog.AlertAsync(title ?? Loc.Get("AppTitle"), msg);
}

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

    public const string ViewModeGrid = "grid";
    public const string ViewModeList = "list";

    /// <summary>测试注入点：拦截进程启动（含 runas 提权与 explorer /select），为 null 时执行真实 Process.Start</summary>
    internal static Action<ProcessStartInfo>? StartProcessForTests;

    public class TileVm : System.ComponentModel.INotifyPropertyChanged
    {
        public required LaunchItem Item { get; init; }
        public required LaunchCategory Category { get; init; }
        public string Name => Alias == null ? Item.Name : Item.Name + " · " + Alias;
        public string? Alias { get; init; }
        public string Path => Item.Path;
        public bool Pinned => Item.DockPinned;
        public string DockTip => Name + Environment.NewLine + TargetSummary;

        public string TargetSummary =>
            string.IsNullOrWhiteSpace(Item.Arguments)
                ? Item.Path
                : $"{Item.Path} {Item.Arguments.Trim()}";

        int _shortcutIndex;
        public int ShortcutIndex
        {
            get => _shortcutIndex;
            internal set
            {
                if (_shortcutIndex == value) return;
                _shortcutIndex = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ShortcutIndex)));
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasShortcutBadge)));
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ShortcutBadge)));
            }
        }

        public bool HasShortcutBadge => _shortcutIndex is >= 1 and <= 9;

        public string ShortcutBadge => HasShortcutBadge ? $"Alt+{_shortcutIndex}" : "";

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
            Name + " · " + (string.IsNullOrWhiteSpace(Category.Name) ? Loc.Get("CatDefaultName") : Category.Name) + "\n" +
            (Item.LaunchCount > 0
                ? Loc.F("LaunchCountFmt", Item.LaunchCount)
                : Loc.Get("LaunchCountZero"))
            + "\n" + Loc.Get("Launcher.CtrlKeepTip");

        public void RefreshTip(string prop = nameof(CountTip)) =>
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(prop));

        public override string ToString() => Name;

        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    }

    public class CatVm : System.ComponentModel.INotifyPropertyChanged
    {
        public required LaunchCategory Cat { get; init; }
        int _count;
        public int Count => Cat.Items.Count;
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        internal void RefreshCount()
        {
            if (_count == Count) return;
            _count = Count;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
        }
        public string Name => string.IsNullOrEmpty(Cat.Name) ? Loc.Get("CatDefaultName") : Cat.Name;
        public override string ToString() => Name;
    }

    // Keep one resource per page instead of a tree-walking binding on every launcher item.
    public bool ShowKeyHints
    {
        get;
        private set
        {
            if (field == value) return;
            field = value;
            Resources["ShortcutHintOpacity"] = value ? 1d : 0d;
        }
    }

    public static readonly DependencyProperty CompactCommandsProperty =
        DependencyProperty.Register(nameof(CompactCommands), typeof(bool), typeof(LaunchToolView));

    public bool CompactCommands
    {
        get => (bool)GetValue(CompactCommandsProperty);
        private set => SetValue(CompactCommandsProperty, value);
    }

    public static readonly DependencyProperty ViewModeProperty =
        DependencyProperty.RegisterAttached(nameof(ViewMode), typeof(string), typeof(LaunchToolView),
            new FrameworkPropertyMetadata(ViewModeGrid, FrameworkPropertyMetadataOptions.Inherits));

    public static string GetViewMode(DependencyObject target) => (string)target.GetValue(ViewModeProperty);

    public string ViewMode
    {
        get => (string)GetValue(ViewModeProperty);
        private set => SetValue(ViewModeProperty, value);
    }

    public bool IsListView => string.Equals(ViewMode, ViewModeList, StringComparison.Ordinal);

    public static readonly DependencyProperty IsDragTargetProperty =
        DependencyProperty.RegisterAttached("IsDragTarget", typeof(bool), typeof(LaunchToolView),
            new PropertyMetadata(false));

    public static bool GetIsDragTarget(DependencyObject obj) =>
        (bool)obj.GetValue(IsDragTargetProperty);

    public static void SetIsDragTarget(DependencyObject obj, bool value) =>
        obj.SetValue(IsDragTargetProperty, value);

    readonly ObservableCollection<CatVm> _cats = new();
    readonly VisibleRows<TileVm> _tiles = new();
    readonly HashSet<ListBoxItem> _viewportTiles = [];
    HashSet<TileVm> _visibleArt = [];
    CancellationTokenSource? _viewportIcons;
    bool _largeTiles;
    bool _pendingVisibleIcons;
    LaunchItem? _beforeSearch;
    bool _showingResults;
    readonly Dictionary<LaunchItem, (string Name, string Path, string Initials, string Leaf)> _pinyinCache = new();
    LauncherData _data = new();
    LaunchCategory _curCat = new();
    LaunchItem? _editItem;            // null = 新增
    CatVm? _ctxCat;                   // 右键的分类
    TileVm? _ctxTile;                 // 右键的磁贴
    bool _suppressCatEvent;
    bool _suppressSearch;
    bool _suppressBadgeSync;
    bool _launchOrderDirty;
    bool _corruptWarned;
    bool _savingEdit;
    bool _modalOpBusy;
    bool _themeHooked;
    int _editSessionId;
    Window? _hookedWindow;
    ListBoxItem? _dropTab;            // 拖拽悬停高亮的页签
    CancellationTokenSource? _renderCts;
    CancellationTokenSource? _editIconCts;

    // 磁贴拖拽状态
    Point _dragStart;
    TileVm? _dragTile;
    bool _tilePressActive;           // 本次按下确实命中磁贴；发起拖拽的前置条件
    bool _potentialDrag;
    bool _wasDragging;

    public LaunchToolView()
    {
        InitializeComponent();
        LauncherStorage.EnsureExitHook();
        IconExtract.EnsureExitHook();
        Resources["ShortcutHintOpacity"] = 0d;
        SyncThemeProps();
        _tiles.CollectionChanged += (_, _) => RefreshShortcutBadges();
        Tiles.ItemsSource = _tiles;
        Cats.ItemsSource = _cats;
        Loaded += LaunchToolView_Loaded;
        Unloaded += LaunchToolView_Unloaded;
        IsVisibleChanged += LaunchToolView_IsVisibleChanged;
        PreviewKeyDown += LaunchToolView_PreviewKeyDown;
        CommandBarBorder.SizeChanged += (_, e) => CompactCommands = e.NewSize.Width < 488;
        PreviewKeyUp += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.LeftAlt or Key.RightAlt) ShowKeyHints = false;
        };
        IsKeyboardFocusWithinChanged += (_, _) =>
        {
            if (!IsKeyboardFocusWithin) ShowKeyHints = false;
        };
        PreviewTextInput += LaunchToolView_PreviewTextInput;
        InitializeLayouts();
        ApplyAppearance(AppSettings.Current.Appearance);
        LoadData();
    }

    void LaunchToolView_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_themeHooked)
        {
            Theme.Changed += OnThemeChanged;
            _themeHooked = true;
        }
        SyncThemeProps();

        var win = Window.GetWindow(this);
        if (win != null && !ReferenceEquals(_hookedWindow, win))
        {
            if (_hookedWindow != null)
            {
                _hookedWindow.Closed -= HostWindow_Closed;
                _hookedWindow.Deactivated -= ClearHints;
            }
            _hookedWindow = win;
            win.Closed += HostWindow_Closed;
            win.Deactivated += ClearHints;
        }
    }

    void LaunchToolView_Unloaded(object sender, RoutedEventArgs e)
    {
        if (_themeHooked)
        {
            Theme.Changed -= OnThemeChanged;
            _themeHooked = false;
        }
        if (_hookedWindow != null)
        {
            _hookedWindow.Closed -= HostWindow_Closed;
            _hookedWindow.Deactivated -= ClearHints;
            _hookedWindow = null;
        }
    }

    void HostWindow_Closed(object? sender, EventArgs e)
    {
        if (sender is Window w)
        {
            w.Closed -= HostWindow_Closed;
            w.Deactivated -= ClearHints;
        }
        _hookedWindow = null;
        if (_themeHooked)
        {
            Theme.Changed -= OnThemeChanged;
            _themeHooked = false;
        }
        _renderCts?.Cancel();
        _renderCts?.Dispose();
        _renderCts = null;
        _viewportIcons?.Dispose();
        _viewportIcons = null;
        _visibleArt.Clear();
        _viewportTiles.Clear();
        _editIconCts?.Cancel();
        _editIconCts?.Dispose();
        _editIconCts = null;
        IconExtract.StopStaPool(waitMs: 100);
    }

    void OnThemeChanged(string _)
    {
        if (Dispatcher.CheckAccess()) SyncThemeProps();
        else Dispatcher.BeginInvoke(SyncThemeProps);
    }

    void SyncThemeProps()
    {
        if (Resources["LauncherDarkSurface"] is not bool current || current != Theme.IsDark)
            Resources["LauncherDarkSurface"] = Theme.IsDark;
        if (LayoutShell.IsLoaded) ApplyLayoutWidth(LayoutShell.ActualWidth);
    }

    void ClearHints(object? sender, EventArgs e) => ShowKeyHints = false;

    public void OnShown()
    {
        RefreshProject();
        var savedMode = FocusHome ? ViewModeGrid : AppSettings.NormalizeLauncherViewMode(AppSettings.Current.LauncherViewMode);
        if (_launchOrderDirty) RenderTiles();
        else RefreshLaunchHistory();
        if (!string.Equals(savedMode, ViewMode, StringComparison.Ordinal))
            ApplyViewMode(savedMode, save: false);
        WarnIfCorruptOnce();
        ScheduleFocusSearch();
    }

    void LaunchToolView_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            WarnIfCorruptOnce();
            ScheduleFocusSearch();
            if (_largeTiles) QueueVisibleIcons();
        }
        else
        {
            ShowKeyHints = false;
            if (_largeTiles)
            {
                _renderCts?.Cancel();
                _visibleArt.Clear();
                foreach(var tile in _tiles)tile.Icon=null;
            }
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
        Dispatcher.BeginInvoke(async () =>
        {
            if (_corruptWarned || !IsVisible) return;
            var win = Window.GetWindow(this);
            if (win == null || !win.IsVisible) return;
            _corruptWarned = true;
            try
            {
                await WarnAsync(Loc.Get("Launcher.DataCorruptHint"), Loc.Get("Launcher.DataCorruptTitle"));
            }
            catch (Exception ex)
            {
                AppLog.Error("LaunchToolView.CorruptWarn", ex);
            }
        }, DispatcherPriority.Loaded);
    }

    public void RefreshLocale()
    {
        if (_cats.Count == 0) return;
        UpdateSortBtn();
        var selCat = _curCat;
        _ctxCat = null;
        _cats.Clear();
        foreach (var c in _data.Categories) _cats.Add(new CatVm { Cat = c });
        // 恢复选中而不触发切换保存
        _suppressCatEvent = true;
        Cats.SelectedItem = _scope == null ? _cats.FirstOrDefault(c => c.Cat == selCat) ?? _cats.FirstOrDefault() : null;
        _suppressCatEvent = false;
        foreach (var t in _tiles) t.RefreshTip();
        SyncLayoutChrome();
        SyncDockOptions();
        RefreshProject();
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
        ApplyViewMode(AppSettings.Current.LauncherViewMode, save: false);
        RefreshProject();
        RenderTiles();
        UpdateSortBtn();
    }

    void ViewGridBtn_Click(object sender, RoutedEventArgs e) => SetViewMode(ViewModeGrid);

    void ViewListBtn_Click(object sender, RoutedEventArgs e) => SetViewMode(ViewModeList);

    public void SetViewMode(string mode, bool save = true) => ApplyViewMode(mode, save);

    void ApplyViewMode(string? rawMode, bool save)
    {
        var normalized = AppSettings.NormalizeLauncherViewMode(rawMode);
        bool layoutChanged = ViewMode != normalized;
        ViewMode = normalized;
        var isList = normalized == ViewModeList;

        ViewGridBtn.Tag = isList ? null : "Active";
        ViewListBtn.Tag = isList ? "Active" : null;
        UpdateCompactView();

        if (save)
        {
            AppSettings.Current.LauncherViewMode = normalized;
            AppSettings.Current.Save();
        }

        if (IsLoaded && layoutChanged)
        {
            Tiles.UpdateLayout();
            if (Tiles.SelectedItem != null)
                Tiles.ScrollIntoView(Tiles.SelectedItem);
        }
    }

    void RefreshShortcutBadges()
    {
        if (_suppressBadgeSync) return;
        for (int i = 0; i < _tiles.Count; i++)
            _tiles[i].ShortcutIndex = i < 9 ? i + 1 : 0;
    }

    internal void SaveData()
    {
        _data.SelectedCategory = _curCat.Id;
        LauncherStorage.ScheduleSave(_data);
    }

    bool IsSearching => !string.IsNullOrWhiteSpace(SearchBox.Text);
    bool _aliasCollision;

    (string Initials, string Leaf) SearchFields(LaunchItem item)
    {
        if (!_pinyinCache.TryGetValue(item, out var entry) || entry.Name != item.Name || entry.Path != item.Path)
            _pinyinCache[item] = entry = (item.Name, item.Path, Pinyin.GetInitials(item.Name), Pinyin.ExtractPathLeaf(item.Path));
        return (entry.Initials, entry.Leaf);
    }

    void RenderTiles() => RebuildTiles(false);

    void RebuildTiles(bool typing)
    {
        _launchOrderDirty = false;
        _ctxTile = null;
        _renderCts?.Cancel();
        _renderCts?.Dispose();
        var cts = _renderCts = new CancellationTokenSource();

        var query = SearchBox.Text.Trim();
        var searching = query.Length > 0;
        if(!searching && !MixedItems)EnsureTileLayout(_curCat.Items.Count);
        var pendingIcons = new List<TileVm>();
        var rows = new List<TileVm>();
        var visible = new Dictionary<LaunchItem,TileVm>(ReferenceEqualityComparer.Instance);
        if (typing)
            foreach(var vm in _tiles) visible[vm.Item] = vm;
        if (!_showingResults && searching) _beforeSearch = Selected?.Item;
        var restore = _showingResults && !searching && typing ? _beforeSearch : null;
        if (!searching) _beforeSearch = null;
        _showingResults = searching;

        void Include(LaunchItem item, LaunchCategory category)
        {
            if (visible.TryGetValue(item,out var prev) && ReferenceEquals(prev.Category,category) &&
                prev.Alias == (item.AliasList.Length == 0 ? null : item.FindAlias(query)))
            {
                if (!_largeTiles && prev.Icon == null)
                {
                    if (IconExtract.TryGetTileIconCached(item.Path,item.IconPath,out var icon)) prev.Icon = icon;
                    else pendingIcons.Add(prev);
                }
                rows.Add(prev);
            }
            else rows.Add(CreateTileVm(item,category,pendingIcons,_largeTiles));
        }

        _suppressBadgeSync = true;
        try
        {
            if (searching)
            {
                var hits = new List<(LaunchItem Item, LaunchCategory Cat, int Score)>();
                var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                void Match(LaunchItem item, LaunchCategory owner)
                {
                    var (initials, leaf) = SearchFields(item);
                    var score = Pinyin.ScoreTerms(terms, item.Name, initials, item.Path, leaf, item.Arguments,item);
                    if (item.FindAlias(query) != null) score = int.MaxValue;
                    if (score.HasValue) hits.Add((item, owner, score.Value));
                }
                if (ConstrainedScope)
                {
                    foreach (var pick in MixedRows()) Match(pick.Item, pick.Category);
                }
                else
                {
                    foreach (var cat in _data.Categories)
                        foreach (var item in cat.Items) Match(item, cat);
                }
                var orderedHits = hits
                    .OrderByDescending(h => h.Score)
                    .ThenByDescending(h => h.Item.LaunchCount);
                foreach (var h in orderedHits)
                {
                    Include(h.Item,h.Cat);
                }
            }
            else if (MixedItems)
            {
                foreach (var pick in MixedRows())
                    Include(pick.Item,pick.Category);
            }
            else
            {
                // 最常用排序：次数降序（稳定），并列时保持手动顺序；手动模式按列表原序
                var ordered = _data.SortByCount
                    ? _curCat.Items.OrderByDescending(it => it.LaunchCount)
                    : _curCat.Items.AsEnumerable();
                foreach (var it in ordered)
                {
                    Include(it,_curCat);
                }
            }
            EnsureTileLayout(rows.Count);
            _tiles.Replace(rows);
        }
        finally
        {
            _suppressBadgeSync = false;
        }
        RefreshShortcutBadges();

        _aliasCollision = searching && _tiles.Any(t=>t.Alias!=null) &&
            _tiles.Count(t=>t.Alias!=null || t.Item.Name.Equals(query,StringComparison.OrdinalIgnoreCase))>1;
        SyncLayoutChrome();
        UpdateSearchChrome();
        if (searching && _tiles.Count > 0)
        {
            Tiles.SelectedIndex = _aliasCollision ? -1 : 0;
            Tiles.ScrollIntoView(_tiles[0]);
        }
        else if (!searching && typing)
        {
            Tiles.SelectedItem = restore == null ? null : _tiles.FirstOrDefault(row=>ReferenceEquals(row.Item,restore));
            if (Tiles.SelectedItem != null) Tiles.ScrollIntoView(Tiles.SelectedItem);
        }

        if (_largeTiles) QueueVisibleIcons();
        else if (pendingIcons.Count>0) StartIconBatch(pendingIcons,cts.Token);
        UpdateDock();
    }

    void EnsureTileLayout(int count)
    {
        if (_largeTiles || count<=VirtualLauncherGrid.Threshold)return;
        _largeTiles=true;
        Tiles.ItemsPanel=(ItemsPanelTemplate)Resources["LargeItemsPanel"];
    }

    TileVm CreateTileVm(LaunchItem item, LaunchCategory ownerCat, List<TileVm> pendingIcons, bool defer=false)
    {
        System.Windows.Media.Imaging.BitmapSource? cachedIcon=null;
        var hasCached = !defer && IconExtract.TryGetTileIconCached(item.Path, item.IconPath, out cachedIcon);
        var vm = new TileVm
        {
            Item = item,
            Category = ownerCat,
            Icon = hasCached ? cachedIcon : null,
            Alias = item.AliasList.Length == 0 ? null : item.FindAlias(SearchBox.Text.Trim()),
        };
        if (!hasCached && !defer)
            pendingIcons.Add(vm);
        return vm;
    }

    void TileLoaded(object sender,RoutedEventArgs e)
    {
        if (!_largeTiles || sender is not ListBoxItem tile || ItemsControl.ItemsControlFromItemContainer(tile)!=Tiles) return;
        _viewportTiles.Add(tile);
        QueueVisibleIcons();
    }

    void TileUnloaded(object sender,RoutedEventArgs e)
    {
        if (_largeTiles && sender is ListBoxItem tile && _viewportTiles.Remove(tile))QueueVisibleIcons();
    }

    void QueueVisibleIcons()
    {
        if(_pendingVisibleIcons || !IsVisible)return;
        _pendingVisibleIcons=true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>
        {
            _pendingVisibleIcons=false;
            if(!IsVisible || _renderCts==null)return;
            if(_renderCts.IsCancellationRequested)
            {
                _renderCts.Dispose();
                _renderCts=new CancellationTokenSource();
            }
            var visible=_viewportTiles.Where(t=>t.IsLoaded).Select(t=>t.DataContext)
                .OfType<TileVm>().ToHashSet();
            if(QuickDock.IsVisible)visible.UnionWith(QuickDock.Items.OfType<TileVm>());
            _viewportIcons?.Cancel();
            _viewportIcons?.Dispose();
            _viewportIcons=null;
            foreach(var stale in _visibleArt)
                if(!visible.Contains(stale))stale.Icon=null;
            _visibleArt=visible;
            var missing=visible.Where(t=>t.Icon==null).ToList();
            if(missing.Count!=0)
            {
                _viewportIcons=CancellationTokenSource.CreateLinkedTokenSource(_renderCts.Token);
                StartIconBatch(missing,_viewportIcons.Token);
            }
        }));
    }

    void StartIconBatch(List<TileVm> pending,CancellationToken ct)
    {
        // Keep only a few requests in the STA pool. A superseded search releases its
        // remaining tiles immediately instead of enqueueing work for every result.
        int next=-1;
        int workers=Math.Min(pending.Count,IconExtract.MaxStaWorkers);
        for(int i=0;i<workers;i++) _=Consume();
        async Task Consume()
        {
            int streak=0;
            while(!ct.IsCancellationRequested)
            {
                int at=Interlocked.Increment(ref next);
                if(at>=pending.Count)return;
                var tile=pending[at];
                await LoadTileIconAsync(tile,ct);
                if(++streak==24)
                {
                    streak=0;
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                }
            }
        }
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
        catch (Exception ex)
        {
            AppLog.Warn("LaunchToolView.LoadTileIcon", $"Failed loading icon for {vm.Item.Path}", ex);
        }
    }

    void UpdateSearchChrome()
    {
        var searching = IsSearching;
        Cats.Opacity = searching ? 0.45 : 1.0;
        ExpandScope.Visibility = searching && ConstrainedScope ? Visibility.Visible : Visibility.Collapsed;
        if (searching)
        {
            SearchScopeTb.Text = ConstrainedScope ? $"{Loc.Get(ScopeLabel(_scope))} · {_tiles.Count}"
                : Loc.F("Launcher.SearchScope", _tiles.Count);
            SearchScopeTb.Visibility = Visibility.Visible;
            if (_aliasCollision) SearchScopeTb.Text = Loc.Get("P.Ambiguous");
            SearchScopeTb.ToolTip = _aliasCollision ? Loc.Get("P.AliasSelect") : null;
            EmptyStateText.Text = Loc.Get("Launcher.SearchEmpty");
        }
        else
        {
            SearchScopeTb.Visibility = Visibility.Collapsed;
            EmptyStateText.Text = Loc.Get(FocusHome ? "Layout.FocusEmpty" : _scope switch
            {
                "pinned" => "Layout.NoPins",
                "recent" => AppSettings.Current.RecentLaunchesEnabled ? "Layout.NoRecent" : "Layout.Disabled",
                _ => "LaunchEmpty"
            });
        }
        EmptyState.Visibility = _tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>排序或搜索模式下顺序自动决定，不能把展示顺序写回手动排序列表</summary>
    bool ManualOrder => !_data.SortByCount && !IsSearching && !MixedItems;

    void SyncTilesOrderToItems()
    {
        if (!ManualOrder) return;
        _curCat.Items = _tiles.Select(t => t.Item).ToList();
    }

    void UpdateSortBtn()
    {
        var text = Loc.Get(_data.SortByCount ? "LaunchSortCount" : "LaunchSortManual");
        SortBtn.Content = text;
        System.Windows.Automation.AutomationProperties.SetName(SortBtn, text);
    }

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
            RebuildTiles(true);
        }
        if (focus) FocusSearch();
    }

    // ---------- 搜索与键盘流 ----------

    void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressSearch) return;
        RebuildTiles(true);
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
        else if (e.Key == Key.Enter && !e.IsRepeat) // 过滤按住 Enter 的自动重复，避免连续启动
        {
            var target = Selected ?? (_aliasCollision ? null : _tiles.FirstOrDefault());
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

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftAlt or Key.RightAlt && EditPanel.Visibility != Visibility.Visible)
            ShowKeyHints = true;
        if (TryHandleLauncherShortcut(key, Keyboard.Modifiers, e.IsRepeat))
        {
            e.Handled = true;
            return;
        }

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

    /// <summary>
    /// 启动器高阶快捷键：Alt+1..9 快启前 9 个可见磁贴；Ctrl+Shift+Enter 以管理员身份运行当前本地文件/命令磁贴。
    /// </summary>
    internal bool TryHandleLauncherShortcut(Key key, ModifierKeys modifiers, bool isRepeat = false)
    {
        if (ThemeDialog.IsOpen || EditPanel.Visibility == Visibility.Visible)
            return false;

        if (modifiers == ModifierKeys.Control && key is Key.L or Key.F)
        {
            if (!isRepeat) { SearchBox.Focus(); SearchBox.SelectAll(); }
            return true;
        }
        if (modifiers == ModifierKeys.None && key == Key.F2 && Selected is { } targetTile &&
            !RecentPanel.IsKeyboardFocusWithin && !_savingEdit && !_modalOpBusy)
        {
            if (!isRepeat) StartEdit(targetTile);
            return true;
        }
        if (modifiers == ModifierKeys.Alt && key is >= Key.D1 and <= Key.D9)
        {
            if (!isRepeat)
                TryQuickLaunchByIndex((int)(key - Key.D1));
            return true;
        }

        if (key == Key.Enter &&
            (modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if (RecentPanel.IsKeyboardFocusWithin) return false;
            if (_aliasCollision && Selected == null) return true;
            var target = Selected ?? _tiles.FirstOrDefault();
            if (target == null) return false;
            if (!isRepeat)
            {
                var (canAdmin, _) = GetTilePowerCapabilities(target.Item.Path);
                if (canAdmin)
                    _ = LaunchCoreAsync(target, keepOpen: false, runAsAdmin: true);
            }
            return true;
        }

        return false;
    }

    /// <summary>按当前可见磁贴序号（0..8，对应 Alt+1..9）快速启动；越界返回 false。</summary>
    internal bool TryQuickLaunchByIndex(int index)
    {
        if (index < 0 || index >= 9 || index >= _tiles.Count)
            return false;
        var vm = _tiles[index];
        Tiles.SelectedIndex = index;
        Tiles.ScrollIntoView(vm);
        _ = LaunchCoreAsync(vm, keepOpen: false, runAsAdmin: false);
        return true;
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
        if (e.RemovedItems.Count > 0 && e.RemovedItems[0] is CatVm old)
            SlideCategory(_cats.IndexOf(old),Cats.SelectedIndex);
        if (!CatMenu.IsOpen) _ctxCat = null;
        _scope = null;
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
        if (_modalOpBusy) return;
        _modalOpBusy = true;
        try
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
            _scope = null;
            _curCat = cat;
            ClearSearch(focus: false);
            RenderTiles();
            SaveData();
        }
        catch (Exception ex)
        {
            AppLog.Error("LaunchToolView.AddCategory", ex);
        }
        finally
        {
            _modalOpBusy = false;
        }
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

    void Cats_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        _ctxCat = e.CursorLeft < 0
            ? Cats.SelectedItem as CatVm
            : HitCat(e.OriginalSource) ?? Cats.SelectedItem as CatVm;
        if (_ctxCat == null || !_cats.Contains(_ctxCat)) e.Handled = true;
    }

    void CatMenu_Closed(object sender, RoutedEventArgs e)
    {
        var target = _ctxCat;
        Dispatcher.BeginInvoke(() =>
        {
            if (!CatMenu.IsOpen && ReferenceEquals(_ctxCat, target)) _ctxCat = null;
        }, DispatcherPriority.Background);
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
        if (_modalOpBusy) return;
        var vm = _ctxCat;
        if (vm == null || !_cats.Contains(vm)) return;
        _modalOpBusy = true;
        try
        {
            var name = await AskCategoryNameAsync(Loc.Get("LaunchRenameCat"),
                string.IsNullOrEmpty(vm.Cat.Name) ? Loc.Get("CatDefaultName") : vm.Cat.Name);
            if (name == null) return;
            if (!_data.Categories.Contains(vm.Cat)) return;
            vm.Cat.Name = name;
            RefreshLocale();
            SaveData();
        }
        catch (Exception ex)
        {
            AppLog.Error("LaunchToolView.RenameCategory", ex);
        }
        finally
        {
            _modalOpBusy = false;
        }
    }

    async void CatDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_modalOpBusy) return;
        var vm = _ctxCat;
        if (vm == null || !_cats.Contains(vm)) return;
        _modalOpBusy = true;
        try
        {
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
            if (idx < 0) return;
            foreach (var item in vm.Cat.Items)
                _pinyinCache.Remove(item);
            _ctxCat = null;
            _data.Categories.RemoveAt(idx);
            _cats.RemoveAt(idx);
            if (vm.Cat == _curCat)
            {
                var next = Math.Min(idx, _data.Categories.Count - 1);
                _suppressCatEvent = true;
                Cats.SelectedIndex = next;
                _suppressCatEvent = false;
                _curCat = _data.Categories[next];
                if (_scope != null) SelectRealCategory();
                RenderTiles();
            }
            else if (IsSearching || MixedItems)
            {
                RenderTiles();
            }
            SaveData();
        }
        catch (Exception ex)
        {
            AppLog.Error("LaunchToolView.DeleteCategory", ex);
        }
        finally
        {
            _modalOpBusy = false;
        }
    }

    void CatMoveUp_Click(object sender, RoutedEventArgs e) => MoveCat(_ctxCat, -1);
    void CatMoveDown_Click(object sender, RoutedEventArgs e) => MoveCat(_ctxCat, +1);

    void MoveCat(CatVm? vm, int delta)
    {
        if (vm == null) return;
        var idx = _data.Categories.IndexOf(vm.Cat);
        var to = idx + delta;
        if (idx < 0 || to < 0 || to >= _data.Categories.Count || !_cats.Contains(vm)) return;
        var selected = _cats.FirstOrDefault(c => c.Cat == _curCat);
        _suppressCatEvent = true;
        try
        {
            (_data.Categories[idx], _data.Categories[to]) = (_data.Categories[to], _data.Categories[idx]);
            _cats.Move(idx, to);
            Cats.SelectedItem = _scope == null ? selected : null;
        }
        finally { _suppressCatEvent = false; }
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
                    SetIsDragTarget(_dropTab, true);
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
            SetIsDragTarget(_dropTab, false);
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
            var vm = _dragTile ?? e.Data.GetData(TileDragFmt) as TileVm;
            if (vm == null || vm.Item.Path == "") return;
            if (target == vm.Category) return; // 已在目标分类，无需处理
            MoveTileTo(vm, target);
        }
        else if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                 e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            e.Handled = true;
            AddDroppedFiles(files, target);
            // 搜索态下与拖到磁贴区同口径：清空搜索让新磁贴立即可见，避免界面零反馈
            if (IsSearching) ClearSearch(focus: false);
            else if (target == _curCat || MixedItems) RenderTiles();
            else SyncSidebar();
            SaveData();
        }
    }

    // ---------- 增删改 ----------

    void AddBtn_Click(object sender, RoutedEventArgs e)
    {
        _editSessionId++;
        _editItem = null;
        NameBox.Text = "";
        AliasesBox.Text = "";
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
        _editSessionId++;
        _editItem = vm.Item;
        NameBox.Text = vm.Item.Name;
        AliasesBox.Text = vm.Item.Aliases;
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
        if (_modalOpBusy) return;
        var sel = _ctxTile ?? Selected;
        _ctxTile = null;
        if (sel == null) return;
        _modalOpBusy = true;
        try
        {
            if (!await ThemeDialog.ConfirmAsync(Loc.F("ConfirmDelete", sel.Item.Name),
                    Loc.Get("Delete"), danger: true))
                return;
            var owner = FindOwnerCategory(sel.Item) ?? sel.Category;
            if (!owner.Items.Remove(sel.Item))
                return;
            _pinyinCache.Remove(sel.Item);
            SaveData();
            RenderTiles();
        }
        catch (Exception ex)
        {
            AppLog.Error("LaunchToolView.DeleteTile", ex);
        }
        finally
        {
            _modalOpBusy = false;
        }
    }

    LaunchCategory? FindOwnerCategory(LaunchItem item) =>
        _data.Categories.FirstOrDefault(c => c.Items.Contains(item));

    void OpenEditPanel()
    {
        EditScroll.ScrollToTop();
        EditPanel.Visibility = Visibility.Visible;
        SyncLayoutChrome();
        DockSurface.Visibility = Visibility.Collapsed;
        Dispatcher.BeginInvoke(() => NameBox.Focus(), DispatcherPriority.Input);
    }

    void CloseEditPanel()
    {
        _editSessionId++;
        EditPanel.Visibility = Visibility.Collapsed;
        SyncLayoutChrome();
        UpdateDock();
    }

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
        try
        {
            await SaveEditAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("LaunchToolView.SaveEdit", ex);
        }
    }

    /// <summary>同分类内目标查重：忽略大小写与尾部分隔符差异（拖入与手动输入的写法可能不同）</summary>
    static bool SameLaunchTarget(LaunchItem existing, string path, string args, string workDir) =>
        LaunchCatalog.SameTarget(existing, path, args, workDir);

    internal async Task<bool> SaveEditAsync()
    {
        if (_savingEdit) return false;
        var rawPath = PathBox.Text.Trim();
        var name = NameBox.Text.Trim();
        var args = ArgsBox.Text.Trim();
        var rawWorkDir = LauncherTarget.UnwrapOuterQuotes(WorkDirBox.Text.Trim());
        if (rawPath.Length == 0)
        {
            PathBox.Focus();
            return false;
        }

        var sessionId = _editSessionId;
        // 新增磁贴的落点在进入 await 前捕获：慢校验（如 UNC 网络探测）期间切分类不会把新磁贴落进另一分类
        var addCat = _editItem == null ? _curCat : null;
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

            if (sessionId != _editSessionId) return false;

            if (kind is LaunchTargetKind.Empty or LaunchTargetKind.Invalid)
            {
                await WarnAsync(Loc.F("Launcher.InvalidTarget", normalizedPath));
                if (sessionId == _editSessionId) PathBox.Focus();
                return false;
            }
            if (!workDirOk)
            {
                await WarnAsync(Loc.F("Launcher.InvalidWorkDir", rawWorkDir));
                if (sessionId == _editSessionId) WorkDirBox.Focus();
                return false;
            }

            if (name.Length == 0)
                name = LauncherTarget.SuggestName(normalizedPath);

            if (_editItem != null)
            {
                // 编辑也查重：同分类内排除自身，避免把磁贴改成与他人重复的目标
                var owner = FindOwnerCategory(_editItem);
                if (owner != null && owner.Items.Any(i => !ReferenceEquals(i, _editItem) && SameLaunchTarget(i, normalizedPath, args, rawWorkDir)))
                {
                    await WarnAsync(Loc.F("Launcher.DuplicateTarget", normalizedPath));
                    if (sessionId == _editSessionId) PathBox.Focus();
                    return false;
                }
                _editItem.Name = name;
                _editItem.Aliases = AliasesBox.Text;
                _editItem.Path = normalizedPath;
                _editItem.Arguments = args;
                _editItem.WorkingDir = rawWorkDir;
                _editItem.IconPath = _editIconPath;
                _pinyinCache.Remove(_editItem);
            }
            else
            {
                // 手动添加与拖入一样按同分类路径去重，避免出现两个重复磁贴
                if (addCat!.Items.Any(i => SameLaunchTarget(i, normalizedPath, args, rawWorkDir)))
                {
                    await WarnAsync(Loc.F("Launcher.DuplicateTarget", normalizedPath));
                    if (sessionId == _editSessionId) PathBox.Focus();
                    return false;
                }
                var item = new LaunchItem
                {
                    Name = name,
                    Path = normalizedPath,
                    Aliases = AliasesBox.Text,
                    Arguments = args,
                    WorkingDir = rawWorkDir,
                    IconPath = _editIconPath,
                };
                addCat.Items.Add(item);
                if (_scope is "pinned" or "recent")
                {
                    _scope = null;
                    SelectRealCategory();
                }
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
            if (addCat != null) RevealAdded(addCat.Items[^1]);
            FocusSearch();
            return true;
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
        catch (Exception ex)
        {
            AppLog.Warn("LaunchToolView.RefreshEditIcon", $"Failed loading custom icon {_editIconPath}", ex);
        }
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
        if (!Motion.Enabled || !IsVisible || Tiles.SelectedIndex < 0 || _suppressBadgeSync) return;
        if (Tiles.ItemContainerGenerator.ContainerFromIndex(Tiles.SelectedIndex) is ListBoxItem tile &&
            tile.Template?.FindName("SelectionMark",tile) is FrameworkElement mark)
            Motion.RevealSelection(mark, IsListView);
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

    internal static (bool CanRunAsAdmin, bool CanOpenLocation) GetTilePowerCapabilities(string? rawPath)
    {
        var trimmed = LauncherTarget.UnwrapOuterQuotes((rawPath ?? "").Trim());
        if (trimmed.Length == 0) return (false, false);
        var expanded = Environment.ExpandEnvironmentVariables(trimmed);
        if (expanded.StartsWith(@"\\", StringComparison.Ordinal))
        {
            // UI 线程弹出右键菜单时不阻塞探测离线 UNC，按路径形态决定菜单可用态
            var looksDir = expanded.EndsWith('\\') || expanded.EndsWith('/');
            return (!looksDir, true);
        }

        var kind = LauncherTarget.Classify(trimmed, out _, out var resolved);
        var canAdmin = kind is LaunchTargetKind.File or LaunchTargetKind.PathCommand;
        var canLocate = kind is LaunchTargetKind.File or LaunchTargetKind.PathCommand or LaunchTargetKind.Directory
                        && !string.IsNullOrWhiteSpace(resolved);
        return (canAdmin, canLocate);
    }

    void TileMenu_Opened(object sender, RoutedEventArgs e)
    {
        var vm = _ctxTile ?? Selected;
        TileMoveMenu.Items.Clear();
        TileDockItem.IsEnabled = vm != null;
        TileDockItem.Header = Loc.Get(vm?.Item.DockPinned == true ? "Dock.Unpin" : "Dock.Pin");
        BuildPinMenu(vm);
        TileMoveUpItem.IsEnabled = ManualOrder;
        TileMoveDownItem.IsEnabled = ManualOrder;
        var (canAdmin, canLocate) = vm != null ? GetTilePowerCapabilities(vm.Item.Path) : (false, false);
        TileRunAsAdminItem.IsEnabled = canAdmin;
        TileWatchItem.Visibility = canAdmin && !AppSettings.Current.Toolbox.Disabled.Contains("Watch") ? Visibility.Visible : Visibility.Collapsed;
        TileOpenLocationItem.IsEnabled = canLocate;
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
        if (target == vm.Category || !_data.Categories.Contains(target) ||
            !_data.Categories.Contains(vm.Category) || !vm.Category.Items.Contains(vm.Item)) return;
        if (target.Items.Any(i => SameLaunchTarget(i, vm.Item.Path, vm.Item.Arguments, vm.Item.WorkingDir)))
        {
            _ = WarnAsync(Loc.F("Launcher.DuplicateTarget", vm.Item.Path));
            return;
        }
        vm.Category.Items.Remove(vm.Item);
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

    void TileWatch_Click(object sender,RoutedEventArgs e)
    {
        var tile = _ctxTile ?? Selected;
        _ctxTile=null;
        if(tile!=null && Window.GetWindow(this) is MainWindow host)
            host.OpenToolbox("Watch",new ToolInput(tile.Item.Id,Source:"shortcut",Title:tile.Item.Name));
    }

    void TileRunAsAdmin_Click(object sender, RoutedEventArgs e)
    {
        var vm = _ctxTile ?? Selected;
        _ctxTile = null;
        if (vm != null)
            _ = LaunchCoreAsync(vm, keepOpen: (Keyboard.Modifiers & ModifierKeys.Control) != 0, runAsAdmin: true);
    }

    void TileOpenLocation_Click(object sender, RoutedEventArgs e)
    {
        var vm = _ctxTile ?? Selected;
        _ctxTile = null;
        if (vm != null)
            _ = OpenFileLocationAsync(vm);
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
        _tilePressActive = false;
        var vm = HitTile(e.OriginalSource, out _);
        if (vm == null)
        {
            Tiles.SelectedItem = null;
            return;
        }
        _dragTile = vm;
        _dragStart = e.GetPosition(Tiles);
        _potentialDrag = true;
        _tilePressActive = true;
    }

    /// <summary>无论鼠标在哪里抬起都复位按下状态，避免残留状态在下一次移动时发起"幽灵拖动"</summary>
    void ResetTilePressState()
    {
        _dragTile = null;
        _potentialDrag = false;
        _tilePressActive = false;
    }

    void Tiles_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_tilePressActive || !_potentialDrag || e.LeftButton != MouseButtonState.Pressed || _dragTile == null) return;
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
            _tilePressActive = false;
            // 拖到页签的场景已在 CatTab_Drop 处理；这里统一把当前磁贴顺序防抖落盘
            SyncTilesOrderToItems();
            SaveData();
        }
    }

    void Tiles_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // 任何抬起路径都先复位按下状态（磁贴间隙、点别处后扫过磁贴区都不再残留拖拽状态）
        var pressed = _tilePressActive ? _dragTile : null;
        ResetTilePressState();
        if (_wasDragging) { _wasDragging = false; return; } // 刚完成拖动，不当作单击
        if (e.ClickCount > 1) return; // 双击只算一次启动，避免同一目标被拉起两次
        var vm = HitTile(e.OriginalSource, out var lbi);
        if (vm == null || !ReferenceEquals(vm, pressed)) return;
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
            var vm = _dragTile ?? e.Data.GetData(TileDragFmt) as TileVm;
            if (vm == null) return;
            ReorderTileAtPoint(vm, e.GetPosition(Tiles));
        }
        else if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else e.Effects = DragDropEffects.None;
    }

    internal bool ReorderTileAtPoint(TileVm vm, Point pointInTiles)
    {
        if (!ManualOrder) return false;
        var idx = TileInsertIndexFromPoint(pointInTiles);
        if (idx < 0) return false;
        var from = _tiles.IndexOf(vm);
        // idx 是"插入位置"(0..Count)；Move 需要移除后的目标下标，右移要 -1，
        // 否则 Move 先 Remove 再 Insert 越界，条目会从集合中丢失
        var to = idx > from ? idx - 1 : idx;
        if (from < 0 || to < 0 || to >= _tiles.Count || to == from)
            return false;

        try
        {
            _tiles.Move(from, to);
            Tiles.UpdateLayout(); // 让后续命中测试用新布局
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("LaunchToolView.ReorderTile", "Tile reorder move failed; restoring tile", ex);
            if (!_tiles.Contains(vm))
                _tiles.Insert(Math.Clamp(to, 0, _tiles.Count), vm); // 兜底防丢失
            return false;
        }
    }

    /// <summary>光标处应插入的磁贴下标；-1 表示位置无效不移动</summary>
    int TileInsertIndexFromPoint(Point p)
    {
        var lastBottom = 0.0;
        if (IsListView)
        {
            for (var i = 0; i < _tiles.Count; i++)
            {
                if (Tiles.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem lbi) continue;
                var r = new Rect(lbi.TranslatePoint(new Point(), Tiles), lbi.RenderSize);
                var rowBottomWithGap = r.Bottom + lbi.Margin.Bottom;
                lastBottom = Math.Max(lastBottom, r.Bottom);
                if (p.X >= r.Left && p.X <= r.Right && p.Y >= r.Top && p.Y <= rowBottomWithGap)
                    return p.Y <= r.Top + r.Height / 2 ? i : i + 1;
            }
            return p.Y > lastBottom ? _tiles.Count : -1;
        }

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

    internal int GetGridColumnCount()
    {
        if (IsListView || _tiles.Count <= 1) return 1;
        Tiles.UpdateLayout();
        if(_largeTiles)return (int)Tiles.GetValue(VirtualLauncherGrid.ColumnCountProperty);
        if (Tiles.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem first && first.ActualWidth > 0)
        {
            var firstTop = first.TranslatePoint(new Point(), Tiles).Y;
            var tol = Math.Max(4.0, first.ActualHeight * 0.4);
            int cols = 1;
            for (int i = 1; i < _tiles.Count; i++)
            {
                if (Tiles.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem item)
                    break;
                var top = item.TranslatePoint(new Point(), Tiles).Y;
                if (Math.Abs(top - firstTop) <= tol)
                    cols++;
                else
                    break;
            }
            return Math.Max(1, cols);
        }
        var avail = Tiles.ActualWidth > 0 ? Tiles.ActualWidth : ActualWidth;
        return LauncherGrid.ColumnsFor(avail,(int)Tiles.GetValue(LauncherGrid.CellWidthProperty));
    }

    int ComputeArrowTargetIndex(Key key)
    {
        int cur = Tiles.SelectedIndex;
        if (cur < 0 && Keyboard.FocusedElement is ListBoxItem focusedLbi)
            cur = Tiles.ItemContainerGenerator.IndexFromContainer(focusedLbi);

        if (cur < 0)
            return key is Key.Up or Key.Left ? _tiles.Count - 1 : 0;

        if (IsListView)
        {
            return key is Key.Down or Key.Right
                ? Math.Min(cur + 1, _tiles.Count - 1)
                : Math.Max(cur - 1, 0);
        }

        return key switch
        {
            Key.Right => Math.Min(cur + 1, _tiles.Count - 1),
            Key.Left => Math.Max(cur - 1, 0),
            Key.Down => ComputeGridDownIndex(cur),
            Key.Up => ComputeGridUpIndex(cur),
            _ => cur,
        };
    }

    int ComputeGridDownIndex(int cur)
    {
        int cols = GetGridColumnCount();
        if (cols <= 1) return Math.Min(cur + 1, _tiles.Count - 1);
        int curRow = cur / cols;
        int lastRow = (_tiles.Count - 1) / cols;
        return curRow < lastRow ? Math.Min(cur + cols, _tiles.Count - 1) : cur;
    }

    int ComputeGridUpIndex(int cur)
    {
        int cols = GetGridColumnCount();
        if (cols <= 1) return Math.Max(cur - 1, 0);
        return cur - cols >= 0 ? cur - cols : cur;
    }

    void Tiles_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ThemeDialog.IsOpen || Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key is not (Key.Up or Key.Down or Key.Left or Key.Right)) return;
        if (_tiles.Count == 0) return;

        int next = ComputeArrowTargetIndex(e.Key);
        Tiles.SelectedIndex = next;
        Tiles.ScrollIntoView(_tiles[next]);
        if (Tiles.IsKeyboardFocusWithin)
        {
            Tiles.UpdateLayout();
            if (Tiles.ItemContainerGenerator.ContainerFromIndex(next) is ListBoxItem targetItem)
                targetItem.Focus();
        }
        e.Handled = true;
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
            AddToCurrentCategory(files);
        }
    }

    void Tiles_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !e.IsRepeat) // 过滤按住 Enter 的自动重复，避免连续启动
        {
            e.Handled = true;
            var target = Selected ?? (Keyboard.FocusedElement as ListBoxItem)?.DataContext as TileVm;
            if (target != null) Launch(target);
        }
        else if (e.Key == Key.F2) { e.Handled = true; EditBtn_Click(sender, e); }
        else if (e.Key == Key.Delete) { e.Handled = true; DeleteBtn_Click(sender, e); }
        else if (e.Key == Key.Back && SearchBox.Text.Length > 0)
        {
            e.Handled = true;
            SearchBox.Focus();
            // 按搜索框记录的光标位置删除光标前字符（有选区时删选区），而不是总删末字符
            if (SearchBox.SelectionLength > 0)
            {
                var selStart = SearchBox.SelectionStart;
                SearchBox.Text = SearchBox.Text.Remove(selStart, SearchBox.SelectionLength);
                SearchBox.CaretIndex = selStart;
            }
            else if (SearchBox.CaretIndex > 0)
            {
                var caret = SearchBox.CaretIndex;
                SearchBox.Text = SearchBox.Text.Remove(caret - 1, 1);
                SearchBox.CaretIndex = caret - 1;
            }
        }
    }

    void Launch(TileVm vm) =>
        _ = LaunchCoreAsync(vm, (Keyboard.Modifiers & ModifierKeys.Control) != 0);

    /// <summary>
    /// PATH 命令解析为绝对可执行文件路径（与保存时的校验口径一致），
    /// 避免把裸命令交给 ShellExecute 后被当前目录下的同名程序抢先命中；解析不到时退回原值。
    /// </summary>
    internal static string ResolveLaunchTarget(string target)
    {
        if (target.Contains('\\') || target.Contains('/') || target.Contains(':'))
            return target;
        return LauncherTarget.ResolveCommandOnPath(target) ?? target;
    }

    internal Task<bool> LaunchCoreAsync(TileVm vm, bool keepOpen, bool runAsAdmin = false) =>
        StartTileAsync(vm, keepOpen, runAsAdmin, silent: false);

    Task<bool> StartTileAsync(TileVm vm, bool keepOpen, bool runAsAdmin, bool silent) =>
        StartTileCoreAsync(vm,keepOpen,runAsAdmin,silent,null);

    internal Task<bool> StartObservedAsync(TileVm tile,Action<Process?> onStarted) =>
        StartTileCoreAsync(tile,true,false,true,onStarted);

    async Task<bool> StartTileCoreAsync(TileVm vm, bool keepOpen, bool runAsAdmin, bool silent, Action<Process?>? observe)
    {
        try
        {
            var rawTarget = LauncherTarget.UnwrapOuterQuotes(vm.Item.Path.Trim());
            if (runAsAdmin)
            {
                var kind = StartProcessForTests != null
                    ? LauncherTarget.Classify(rawTarget, out _, out _)
                    : await Task.Run(() => LauncherTarget.Classify(rawTarget, out _, out _));
                if (kind is not (LaunchTargetKind.File or LaunchTargetKind.PathCommand))
                    return false;
            }

            var expanded = Environment.ExpandEnvironmentVariables(rawTarget);
            var target = StartProcessForTests != null ? ResolveLaunchTarget(expanded)
                : await Task.Run(() => ResolveLaunchTarget(expanded));
            var psi = new ProcessStartInfo(target) { UseShellExecute = true };
            if (runAsAdmin)
                psi.Verb = "runas";
            if (!string.IsNullOrWhiteSpace(vm.Item.Arguments))
                psi.Arguments = Environment.ExpandEnvironmentVariables(vm.Item.Arguments.Trim());
            if (!string.IsNullOrWhiteSpace(vm.Item.WorkingDir))
                psi.WorkingDirectory = Environment.ExpandEnvironmentVariables(
                    LauncherTarget.UnwrapOuterQuotes(vm.Item.WorkingDir.Trim()));

            // 允许即将启动的子进程拿到前台焦点（尤其配合后续主窗口隐藏）
            Native.AllowSetForegroundWindow(Native.ASFW_ANY);
            if (StartProcessForTests is { } startHook)
            {
                startHook(psi);
                observe?.Invoke(null);
            }
            else if(observe!=null) observe(await Task.Run(()=>Process.Start(psi)));
            else
            {
                await Task.Run(() =>
                {
                    using var _ = Process.Start(psi);
                });
            }

            if (vm.Item.LaunchCount < int.MaxValue) vm.Item.LaunchCount++;
            vm.RefreshTip();
            SaveData();
            if (!silent && LaunchHistory.Record(AppSettings.Current, LaunchHistory.App, vm.Item.Id))
                AppSettings.Current.Save();
            // Keep the visible slots stable for the entire visit, including recent and ranked groups.
            _launchOrderDirty = FocusHome || _data.SortByCount || _scope == "recent" || IsSearching;
            if (FocusHome && IsVisible) RefreshRecentItems();
            else
            {
                SyncSidebar();
                UpdateDock();
            }

            Launched?.Invoke(keepOpen);
            return true;
        }
        catch (System.ComponentModel.Win32Exception ex) when (runAsAdmin && ex.NativeErrorCode == 1223)
        {
            // 用户在 UAC 弹窗点击取消，不作为错误提示
            return false;
        }
        catch (Exception ex)
        {
            AppLog.Error("LaunchToolView.Launch", ex);
            if (!silent) await WarnAsync(Loc.F("Launcher.LaunchFailedBody", vm.Item.Path), Loc.Get("Launcher.LaunchFailedTitle"));
            return false;
        }
    }

    internal static bool TryBuildExplorerSelectStartInfo(string? rawPath, out ProcessStartInfo? psi)
    {
        psi = null;
        var trimmed = LauncherTarget.UnwrapOuterQuotes((rawPath ?? "").Trim());
        if (trimmed.Length == 0) return false;

        var kind = LauncherTarget.Classify(trimmed, out _, out var resolved);
        if (kind is not (LaunchTargetKind.File or LaunchTargetKind.Directory or LaunchTargetKind.PathCommand) ||
            string.IsNullOrWhiteSpace(resolved))
        {
            return false;
        }

        var full = Path.GetFullPath(resolved);
        var clean = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var isDriveRoot = string.IsNullOrEmpty(Path.GetDirectoryName(clean));
        psi = new ProcessStartInfo("explorer.exe")
        {
            Arguments = isDriveRoot ? $"\"{full}\"" : $"/select,\"{clean}\"",
            UseShellExecute = true,
        };
        return true;
    }

    internal async Task<bool> OpenFileLocationAsync(TileVm vm)
    {
        try
        {
            var psi = StartProcessForTests != null
                ? (TryBuildExplorerSelectStartInfo(vm.Item.Path, out var builtSync) ? builtSync : null)
                : await Task.Run(() => TryBuildExplorerSelectStartInfo(vm.Item.Path, out var built) ? built : null);

            if (psi == null)
            {
                await WarnAsync(Loc.F("Launcher.OpenLocationFailedBody", vm.Item.Path), Loc.Get("Launcher.LaunchFailedTitle"));
                return false;
            }

            Native.AllowSetForegroundWindow(Native.ASFW_ANY);
            if (StartProcessForTests is { } startHook)
            {
                startHook(psi);
            }
            else
            {
                await Task.Run(() =>
                {
                    using var _ = Process.Start(psi);
                });
            }
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("LaunchToolView.OpenFileLocation", ex);
            await WarnAsync(Loc.F("Launcher.OpenLocationFailedBody", vm.Item.Path), Loc.Get("Launcher.LaunchFailedTitle"));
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
        AddToCurrentCategory(files);
    }

    void AddDroppedFiles(string[] files, LaunchCategory cat)
    {
        foreach (var f in files)
        {
            var isDir = Directory.Exists(f);
            if (!isDir && !File.Exists(f)) continue;
            if (cat.Items.Any(i => SameLaunchTarget(i, f, "", ""))) continue;
            var trimmed = f.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fileName = Path.GetFileName(trimmed);
            var name = isDir ? fileName : Path.GetFileNameWithoutExtension(trimmed);
            if (string.IsNullOrEmpty(name)) name = string.IsNullOrEmpty(fileName) ? f : fileName;
            cat.Items.Add(new LaunchItem { Name = name, Path = f });
        }
    }

    static Task WarnAsync(string msg, string? title = null) =>
        ThemeDialog.AlertAsync(title ?? Loc.Get("AppTitle"), msg);
}

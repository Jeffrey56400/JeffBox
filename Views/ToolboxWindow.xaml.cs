using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

public partial class ToolboxWindow : ToolWindowBase
{
    readonly MainWindow _host;
    readonly Dictionary<string, ToolPage> _pages = [];
    readonly StackPanel _home = new();
    readonly List<UniformGrid> _grids = [];
    ToolPreferences Preferences => _host.ToolSettings.Toolbox;
    ToolPage? _active;
    string _filter = "";
    bool _managing, _ready, _closeAfter;
    internal bool ClosedForWork { get; private set; }
    internal ToolPage? ActivePage => _active;
    LocalRecord<List<LifeItem>>? _assets;
    internal LocalRecord<List<LifeItem>> Assets => _assets ??= new("inventory", JournalContext.Default.ListLifeItem);

    internal ToolboxWindow(MainWindow host)
    {
        _host = host;
        InitializeComponent();
        Width = Math.Max(MinWidth, Math.Min(Width, SystemParameters.WorkArea.Width - 36));
        Height = Math.Max(MinHeight, Math.Min(Height, SystemParameters.WorkArea.Height - 34));
        foreach (var id in new[] { "", "*", "Desktop", "Files", "Data", "Make", "Life" })
        {
            var button = new RadioButton
            {
                Style = (Style)FindResource("SegButton"),
                Content = Loc.Get(id switch { "" => "Kit.All", "*" => "Kit.Favs", _ => "Kit.Group" + id }),
                Margin = new Thickness(0, 0, 4, 4),
                IsChecked = id == "",
                Tag = id
            };
            button.Click += (_, _) => { _filter = id; RefreshHome(); };
            Groups.Children.Add(button);
        }
        _ready = true;
        SetupCatalog();
        NavigationLabels();
        Home();
        // A blinking WPF caret should only run while the user is editing.
        Loaded += (_, _) => { if (_active == null) Keyboard.Focus(this); };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible && !ClosedForWork)
            {
                HideFinder(false);
                _active?.OnLeave();
            }
        };
        PreviewTextInput += (_, e) =>
        {
            if (FinderMask.IsVisible || _active != null || Query.IsKeyboardFocused || string.IsNullOrWhiteSpace(e.Text) ||
                e.Text.Any(char.IsControl) || (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return;
            e.Handled = true;
            Query.Focus();
            int room = Query.MaxLength - Query.Text.Length;
            int take = Math.Min(room, e.Text.Length);
            if (take > 0 && char.IsHighSurrogate(e.Text[take - 1])) take--;
            if (take > 0) Query.AppendText(e.Text[..take]);
            Query.CaretIndex = Query.Text.Length;
        };
    }

    void View_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        foreach (var grid in _grids) grid.Columns = ColumnCount;
        SizeCatalog();QueueActions();
    }
    int ColumnCount => Viewport.ActualWidth switch { >= 1160 => 5, >= 830 => 4, >= 620 => 3, >= 408 => 2, _ => 1 };

    internal bool Persist(ToolPreferences next)
    {
        var prior = Preferences;
        _host.ToolSettings.Toolbox = next;
        if (_host.CanCapture && _host.ToolSettings.TrySave().Success) return true;
        _host.ToolSettings.Toolbox = prior;
        Report(Loc.Get("Actions.Failed"), true);
        return false;
    }

    internal void Open(string id, ToolInput? input = null) => TryOpen(id, input);

    bool TryOpen(string id, ToolInput? input)
    {
        HideFinder(false);
        if(id=="Drop"){_host.OpenDrop(input?.Files);return true;}
        if (ClosedForWork || ToolCatalog.Find(id) is not { } item || !_host.CanCapture) return false;
        if (Preferences.Disabled.Contains(item.Id))
        {
            Report(L("已在「管理工具」中关闭此工具。", "Enable this tool in Manage first."), true);
            return false;
        }
        if (_active?.Running == true) { Report(L("请等待当前操作或取消。", "Wait or cancel the current operation.")); return false; }
        try
        {
            if (!_pages.TryGetValue(id, out var next))
            {
                next = new ToolPage(this, _host, item);
                _pages[id] = next;
            }
            RememberPage(id);
            _active?.OnLeave();
            Sticky.Children.Clear();ResultBar.Content=null;
            if(ToolCatalog.All.Contains(item))PreviousTool=item.Id;
            _active = next;
            Library.Visibility = Visibility.Collapsed;
            PageHead.Visibility = Visibility.Visible;
            PageTitle.Text = item.Name;
            ToolGlyph.Text = item.Icon;
            Summary.Text = item.Summary;
            Summary.ToolTip = item.Summary;
            Favorite.Visibility=Vis(ToolCatalog.All.Contains(item));
            UpdateStar();
            Body.Content = next;
            Motion.Enter(Body);
            Report(Loc.Get("Kit.Local"));
            next.OnEnter(input);
            RestoreScroll(id, input != null && next.AcceptedInput);
            ResultBar.Content=next.Results;
            ShowStep();
            QueueActions();
            return next.AcceptedInput;
        }
        catch (Exception ex) { Error(ex); return false; }
    }

    internal void Home()
    {
        if (_active?.Running == true) return;
        HideFinder(false);
        RememberPage("");
        _active?.OnLeave();
        _active = null;
        Sticky.Children.Clear();ResultBar.Content=null;
        Body.Content = _home;
        Motion.Enter(Body);
        ShowStep();
        Library.Visibility = Visibility.Visible;
        PageHead.Visibility = Visibility.Collapsed;
        RefreshHome();
        if (_managing) Manage.Focus();
        else if (IsLoaded) Keyboard.Focus(this);
        RestoreScroll("",false);
    }

    void UpdateStar()
    {
        if (_active == null) return;
        bool on = Preferences.Favorites.Contains(_active.Item.Id);
        Favorite.Content = on ? "\uE735" : "\uE734";
        Favorite.ToolTip = Loc.Get(on ? "Kit.Unfav" : "Kit.AddFav");
        Favorite.SetResourceReference(ForegroundProperty, on ? "Accent" : "TextBody");
        AutomationProperties.SetName(Favorite, Favorite.ToolTip.ToString()!);
    }
    void Favorite_Click(object sender, RoutedEventArgs e)
    {
        if (_active == null) return;
        var list = new List<string>(Preferences.Favorites);
        if (!list.Remove(_active.Item.Id)) list.Add(_active.Item.Id);
        if(Persist(Preferences with { Favorites = list }))Motion.Pulse(Favorite);
        UpdateStar();
    }

    internal void Report(string text, bool error = false)
    {
        Status.Text = text;
        Status.ToolTip = text;
        Status.SetResourceReference(ForegroundProperty, error ? "Danger" : "TextSub");
        bool completed = text == Loc.Get("Kit.Copy") || text == Loc.Get("Actions.Saved") || text == Loc.Get("Actions.Undone");
        FeedbackGlyph.Visibility = Vis(error || completed);
        if(error || completed)
        {
            FeedbackGlyph.Text = error ? "\uE783" : "\uE73E";
            FeedbackGlyph.SetResourceReference(ForegroundProperty,error?"Danger":"Success");
            Motion.Pulse(FeedbackGlyph);
        }
    }

    internal void UpdatePrimary(Button? review, Button? next, bool ready)
    {
        if(review==null || next==null)return;
        review.Style=StyleOf(ready?"ChipBtn":"AddBtn");
        next.Style=StyleOf(ready?"AddBtn":"ChipBtn");
        next.IsEnabled=ready;
        QueueActions();
    }

    internal void Error(Exception ex)
    {
        if (ClosedForWork) return;
        string message = ex is OperationCanceledException ? L("已取消", "Cancelled") :
            ex is InvalidDataException or ArgumentException or FormatException or IOException or UnauthorizedAccessException ? ex.Message :
            Loc.Get("Kit.Error") + " · " + ex.GetType().Name;
        Report(message, true);
        if (ex is not (OperationCanceledException or InvalidDataException or ArgumentException))
            AppLog.Warn("Tools", "Tool operation failed.", ex);
    }

    internal void Busy(bool busy)
    {
        Back.IsEnabled = Body.IsEnabled = OpenFinder.IsEnabled = ResultBar.IsEnabled = RecipeBar.IsEnabled = !busy;
        Stop.Visibility = Vis(busy);
        if(busy)Sticky.Children.Clear();else QueueActions();
        if (!busy && _closeAfter) Dispatcher.BeginInvoke(new Action(Close));
    }

    void Stop_Click(object sender, RoutedEventArgs e) => _active?.Cancel();
    void Search_Changed(object sender, TextChangedEventArgs e) => RefreshHome();
    void Manage_Click(object sender, RoutedEventArgs e)
    {
        _managing = !_managing;
        _filter = "";
        ((RadioButton)Groups.Children[0]).IsChecked = true;
        Query.Clear();
        RefreshHome();
    }
    void Back_Click(object sender, RoutedEventArgs e) { Home(); }
    void Window_Key(object sender, KeyEventArgs e)
    {
        if (NavigationKey(e)) { e.Handled = true; return; }
        if (FinderMask.Visibility == Visibility.Visible) return;
        if (e.Key == Key.Escape && Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true }) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (e.IsRepeat) return;
            if (_active?.Running == true) _active.Cancel();
            else if (_active != null) Home();
            else if (Query.Text.Length != 0) Query.Clear();
            else Close();
        }
        else if (e.Key == Key.Enter && (Query.IsKeyboardFocused || IsKeyboardFocused) && !_managing && _active == null &&
            _grids.SelectMany(g=>g.Children.OfType<Button>()).FirstOrDefault(t=>t.Visibility==Visibility.Visible)?.Tag is string id)
        { e.Handled = true; Open(id); }
        else if (_active == null && !Query.IsKeyboardFocused && e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            try { Query.Focus(); Query.SelectAll(); Query.Paste(); } catch (Exception ex) { Error(ex); }
        }
        else if (_active == null && !Query.IsKeyboardFocused && e.Key == Key.ImeProcessed) Query.Focus();
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && _active == null)
        { e.Handled = true; Query.Focus(); Query.SelectAll(); }
    }

    internal IEnumerable<ToolPage> Reviews=>_pages.Values.Where(p=>p.Review!=null);
    internal IEnumerable<ToolPage> Drafts=>_pages.Values.Where(p=>p.HasDraft);
    internal string? PreviousTool{get;private set;}
    void Desk_Click(object sender,RoutedEventArgs e)=>Open("Desk");
    internal bool HasPendingWork => _active?.Running == true || _pages.Values.Any(p => p.HasDraft);
    internal bool ConfirmDrafts()
    {
        var drafts = _pages.Values.Where(p => p.HasDraft).ToList();
        if (drafts.Count == 0) return true;
        if (!IsEnabled || _host.Presenting) return false;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        var names = string.Join(" · ", drafts.Select(p => p.Item.Name));
        int choice=drafts[0].Choose(L("以下工具有未保存修改。收起后可从托盘的「继续处理」返回，仅本次运行有效。",
            "Keep these drafts in memory and resume from the tray during this session?")+
            Environment.NewLine+names,L("保留并收起","Keep and hide"),L("放弃修改并关闭","Discard and close"));
        if(choice==2)return true;
        if(choice==1)
        {
            _active?.OnLeave();
            Dispatcher.BeginInvoke(new Action(()=>{if(!ClosedForWork && _host.CanCapture)Hide();}));
            return false;
        }
        Open(drafts[0].Item.Id);
        return false;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        HideFinder(false);
        if (_active?.Running == true && _host.CanCapture)
        {
            _closeAfter = true;
            e.Cancel = true;
            _active.Cancel();
        }
        else if (_host.CanCapture)
        {
            _closeAfter = false;
            if (!ConfirmDrafts()) e.Cancel = true;
        }
        base.OnClosing(e);
    }
    protected override void OnClosed(EventArgs e)
    {
        ClosedForWork = true;
        Theme.Changed-=CatalogTheme;
        Loc.Instance.PropertyChanged-=CatalogLanguage;
        foreach (var tool in _pages.Values) tool.Dispose();
        _pages.Clear();
        // A WPF focus or automation peer can outlive the closed HWND. Detach the
        // last page and its source files immediately. Hiding to the tray never comes here.
        _active=null;
        _assets=null;
        _flow=null;
        _outputs=[];
        _commands.Clear();
        _priorFocus=null;
        Body.Content=ResultBar.Content=RecipeBar.Content=null;
        Sticky.Children.Clear();
        base.OnClosed(e);
    }
}

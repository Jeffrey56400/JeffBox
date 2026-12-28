using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class PaletteWindow : ToolWindowBase
{
    QuickSearch _search;
    readonly MainWindow? _host;
    readonly MdFolderIndex _index;
    readonly CancellationTokenSource _lifetime = new();
    CancellationTokenSource? _query;
    bool _updating;
    bool _explicitChoice;
    bool _applyingResults;
    bool _indexing;
    int _additional;
    string _indexMessage = "";
    bool _searchError;
    bool _previewPending;
    bool _roomForPreview = true;
    bool _compact;
    readonly TextEffect _titleHit = new();
    readonly TextEffect _detailHit = new();

    internal SearchResult? Selection { get; private set; }

    internal PaletteWindow(QuickSearch search, MdFolderIndex index, MainWindow? host = null)
    {
        _host = host;
        _search = search;
        _index = index;
        InitializeComponent();
        ClearWords.ToolTip=ToolFiles.T("清空搜索","Clear search");
        System.Windows.Automation.AutomationProperties.SetName(ClearWords,ClearWords.ToolTip.ToString());
        Query.ToolTip=ToolFiles.T("Ctrl+L 选中关键词  ·  Ctrl+0 全部  ·  Ctrl+1 到 7 切换范围",
            "Ctrl+L Select words  ·  Ctrl+0 All  ·  Ctrl+1 to 7 Switch scope");
        int scopeNumber=0;
        foreach(ToggleButton b in ScopeBar.Children)
        {
            b.ToolTip="Ctrl+"+(++scopeNumber);
            System.Windows.Automation.AutomationProperties.SetAcceleratorKey(b,(string)b.ToolTip);
        }
        ActionSchedule.Changed += SyncActionPreview;
        var accent = new Binding(nameof(TextBlock.Foreground)) { Source = PreviewKind };
        BindingOperations.SetBinding(_titleHit, TextEffect.ForegroundProperty, accent);
        BindingOperations.SetBinding(_detailHit, TextEffect.ForegroundProperty, accent);
        PreviewTitle.TextEffects = new TextEffectCollection { _titleHit };
        PreviewDetail.TextEffects = new TextEffectCollection { _detailHit };
        Width = Math.Min(Width, Math.Max(MinWidth, SystemParameters.WorkArea.Width - 40));
        Height = Math.Min(Height, Math.Max(MinHeight, SystemParameters.WorkArea.Height - 40));
        Loaded += LoadedPalette;
        SizeChanged += (_, e) =>
        {
            if (!e.HeightChanged || !AppSettings.Current.Appearance.Adaptive) return;
            bool small = e.NewSize.Height < 365;
            BodyLayout.Margin = small ? new Thickness(11,6,11,6) : new Thickness(16);
            ScopeBar.Margin = new Thickness(0,small ? 2 : 6,0,small ? 2 : 6);
            Footer.Margin = new Thickness(0,small ? 3 : 8,0,0);
            Footer.MinHeight = small ? 0 : 29;
            Query.MinHeight = small ? 36 : 43;
            Query.Padding = new Thickness(36,small ? 5 : 9,90,small ? 5 : 9);
        };
        Results.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(Results, d) is ListBoxItem)
                _explicitChoice = true;
        };
        Closed += (_, _) => { _lifetime.Cancel(); _lifetime.Dispose(); };
    }

    internal void UseCompactLayout()
    {
        _compact = true;
        _roomForPreview = false;
        PreviewPanel.Visibility = Visibility.Collapsed;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        Width = Math.Min(Width,640);
        Height = Math.Min(Height,430);
        Results.ItemContainerStyle = (Style)FindResource("CompactResult");
    }

    async void LoadedPalette(object sender, RoutedEventArgs e)
    {
        Query.Focus();
        Refresh(false);
        var folder = AppSettings.Current.MdSearchFolder;
        if (string.IsNullOrWhiteSpace(folder))
        {
            SetIndexMessage(_index.DocumentCount > 0 ? "" : Loc.Get("Palette.NoFolder"));
            return;
        }
        try
        {
            var token = _lifetime.Token;
            _indexing = true;
            SetIndexMessage(Loc.Get("Palette.Indexing"));
            await _index.BuildOrRefreshAsync(folder, token);
            if (token.IsCancellationRequested) return;
            SetIndexMessage(_index.HadEnumerationErrors || _index.ReadErrorCount > 0 || _index.IsTruncated
                ? Loc.Get("Palette.Incomplete") : "");
            Refresh(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Warn("Palette.Index", "Failed to index notes", ex);
            SetIndexMessage(Loc.Get("Palette.Incomplete"));
        }
        finally
        {
            _indexing = false;
            if (!_lifetime.IsCancellationRequested) UpdateCoverage();
        }
    }

    void SetIndexMessage(string message)
    {
        _indexMessage = message;
        UpdateStatus(QuickSearch.SplitQuery(Query.Text).Scope);
    }

    void UpdateStatus(string scope)
    {
        IndexStatus.Text = _searchError ? Loc.Get("Palette.Errors") : scope is "" or "n" ? _indexMessage : "";
        if (_search.CaptureIndex != null && IndexStatus.Text == Loc.Get("Palette.NoFolder") &&
            (scope == "n" || Query.Text.Trim().Length > 0)) IndexStatus.Text = "";
        IndexStatus.Visibility = IndexStatus.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    void Query_Changed(object sender, TextChangedEventArgs e)
    {
        if(ClearWords!=null)ClearWords.Visibility=Query.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
        if(MatchPosition!=null)MatchPosition.Text="";
        if (IsLoaded)
        {
            CloseActionEditor();
            NoteHint.Visibility = Visibility.Collapsed;
            if (_undo == null)
            {
                ActionStatus.Text = Loc.Get(QuickSearch.SplitQuery(Query.Text).Scope == "=" ? "Calc.Tip" : "Palette.Keys");
                ActionStatus.ToolTip = null;
            }
        }
        _additional = 0;
        _explicitChoice = false;
        if (ScopeBar != null)
        {
            var (scope, _) = QuickSearch.SplitQuery(Query.Text);
            _searchError = false;
            if (IndexStatus != null) UpdateStatus(scope);
            foreach (ToggleButton button in ScopeBar.Children)
                button.IsChecked = string.Equals(button.Tag as string, scope, StringComparison.Ordinal);
        }
        if (IsLoaded) Refresh(true);
    }

    void SelectScope(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { Tag: string chosen }) return;
        ChangeScope(chosen);
    }
    internal void ChangeScope(string chosen)
    {
        var (current, words) = QuickSearch.SplitQuery(Query.Text);
        string prefix = chosen.Length == 0 || chosen == current ? "" : chosen is ">" or "=" ? chosen + " " : chosen + ": ";
        Query.Text = prefix + words;
        Query.CaretIndex = Query.Text.Length;
        Query.Focus();
    }
    void ClearWords_Click(object sender,RoutedEventArgs e){ Query.Clear();Query.Focus(); }
    internal void SelectWords()
    {
        var words=QuickSearch.SplitQuery(Query.Text).Query;
        Query.Focus();
        Query.Select(words.Length==0?Query.Text.Length:Query.Text.LastIndexOf(words,StringComparison.Ordinal),words.Length);
    }

    void ShowPosition()
    {
        if(MatchPosition==null)return;
        MatchPosition.Text=Query.Text.Length==0||Results.Items.Count==0?"":$"{Math.Max(0,Results.SelectedIndex+1)} / {Results.Items.Count}"+
            (MoreResults.Visibility==Visibility.Visible?"+":"");
    }

    async void Refresh(bool debounce)
    {
        _query?.Cancel();
        using var work = _query = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = work.Token;
        var text = Query.Text;
        int limit = _additional;
        _updating = true;
        try
        {
            if (debounce) await Task.Delay(50, token);
            var (scope, phrase) = QuickSearch.SplitQuery(text);
            if (scope is "q" or "n" || scope == "" && phrase.Length > 0) EnsureQuickIndex(scope);
            var page = await Task.Run(() => _search.QueryPage(text, limit, token), token);
            if (token.IsCancellationRequested || text != Query.Text) return;
            var results = page.Items;
            if (!_indexing && !_quickLoading && !_journalLoading && ActionStatus.Text == Loc.Get("Actions.IndexPending"))
                ActionStatus.Text = Loc.Get("Palette.Keys");
            if (_searchError) { _searchError = false; UpdateStatus(QuickSearch.SplitQuery(text).Scope); }
            MoreResults.Visibility = page.HasMore ? Visibility.Visible : Visibility.Collapsed;
            var prior = _explicitChoice && !debounce ? Results.SelectedItem as SearchResult : null;
            _applyingResults = true;
            try
            {
                Results.ItemsSource = results;
                ShowNoteCoverage(scope, phrase, results);
                Empty.Visibility = results.Count == 0 && !NoteHint.IsVisible ? Visibility.Visible : Visibility.Collapsed;
                int at = prior == null ? -1 : results.FindIndex(r => r.Key == prior.Key && r.Kind == prior.Kind);
                _explicitChoice = at >= 0;
                if (results.Count != 0)
                {
                    var term = QuickSearch.SplitQuery(text).Query;
                    bool ambiguous = at < 0 && results[0].Kind == SearchKind.Shortcut &&
                        results.Any(r => r.Alias != null) && results.Count(r => r.Kind == SearchKind.Shortcut &&
                            (r.Alias != null || r.Title.Equals(term,StringComparison.OrdinalIgnoreCase))) > 1;
                    Results.SelectedIndex = ambiguous ? -1 : Math.Max(0, at);
                    if (ambiguous) { ActionStatus.Text = Loc.Get("P.AliasSelect"); RenderQuickActions(null); }
                    else Results.ScrollIntoView(Results.SelectedItem);
                }
            }
            finally { _applyingResults = false; }
            ShowPosition();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested || text != Query.Text) return;
            Results.ItemsSource = null;
            NoteHint.Visibility = Visibility.Collapsed;
            RenderQuickActions(null);
            MoreResults.Visibility = Visibility.Collapsed;
            AppLog.Warn("Palette.Query", "Search failed", ex);
            _searchError = true;
            UpdateStatus(QuickSearch.SplitQuery(text).Scope);
        }
        finally
        {
            if (ReferenceEquals(work, _query)) { _updating = false; _query = null; }
        }
    }

    void LayoutPreview(object sender, SizeChangedEventArgs e)
    {
        bool wide = e.NewSize.Width >= 668;
        _roomForPreview = !_compact && (wide || e.NewSize.Height >= 185);
        DockPanel.SetDock(PreviewPanel, wide ? Dock.Right : Dock.Bottom);
        PreviewPanel.Width = wide ? 242 : double.NaN;
        PreviewPanel.Height = wide ? double.NaN : e.NewSize.Height < 255 ? 68 : 94;
        PreviewPanel.Margin = wide ? new Thickness(12, 2, 0, 2) : new Thickness(2, 8, 2, 0);
        PreviewPanel.Padding = wide ? new Thickness(15) : new Thickness(12, 7, 12, 7);
        PreviewDetail.Margin = new Thickness(0, wide ? 8 : 1, 0, 0);
        PreviewTitle.MaxHeight = wide ? 66 : 22;
        PreviewKind.Visibility = PreviewAction.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        RenderPreview();
    }

    void Results_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if(!_updating)ShowPosition();
        if (!_applyingResults && Results.SelectedItem != null) _explicitChoice = true;
        if (_previewPending) return;
        _previewPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.DataBind, () =>
        {
            _previewPending = false;
            if (!_lifetime.IsCancellationRequested) RenderPreview();
        });
    }

    void RenderPreview()
    {
        var row = Results.SelectedItem as SearchResult;
        PreviewPanel.Visibility = _roomForPreview && row != null ? Visibility.Visible : Visibility.Collapsed;
        PreviewKind.Text = row?.Label ?? "";
        PreviewAction.Content = Loc.Get(row?.Kind switch
        {
            SearchKind.Math => "Calc.Copy", SearchKind.CreateNote => "Palette.NewNote",
            SearchKind.CreateTask => "Palette.NewTodo", _ => "Recovery.Open"
        });
        if (_editing == Editing.None) PreviewAction.IsEnabled = row?.Kind != SearchKind.MathError;
        var (_, term) = QuickSearch.SplitQuery(Query.Text);
        if (row?.Kind == SearchKind.Todo && term.Contains(' '))
            term = QuickSearch.TaskKeyword(term.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        // Reuse the indexed snippet and two text effects. Selection changes never open a document.
        void Highlight(TextBlock block, TextEffect hit, string value)
        {
            if (block.Text != value) block.Text = value;
            int i = term.Length == 0 ? -1 : value.IndexOf(term, StringComparison.OrdinalIgnoreCase);
            hit.PositionStart = Math.Max(0, i);
            hit.PositionCount = i < 0 ? 0 : term.Length;
        }
        Highlight(PreviewTitle, _titleHit, row?.Title ?? "");
        Highlight(PreviewDetail, _detailHit, row?.Preview ?? "");
        RenderQuickActions(row);
    }

    void OpenPreview_Click(object sender, RoutedEventArgs e)
    {
        _explicitChoice = true;
        Accept();
    }

    void MoreResults_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || !MoreResults.IsVisible) return;
        _additional = Math.Min(_additional + 25, int.MaxValue - 64);
        Query.Focus();
        Refresh(false);
    }

    void Window_Key(object sender, KeyEventArgs e)
    {
        if (ActionEdit.IsVisible)
        {
            if (e.Key == Key.Escape) { e.Handled = true; CloseActionEditor(); Query.Focus(); }
            else if (e.Key == Key.Enter && ActionValue.IsKeyboardFocused)
            {
                e.Handled = true;
                if (!e.IsRepeat) ApplyAction_Click(ConfirmAction, new RoutedEventArgs());
            }
            return;
        }
        if(Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.L)
        {
            e.Handled=true;SelectWords();return;
        }
        if(Keyboard.Modifiers==ModifierKeys.Control && e.Key is >= Key.D0 and <= Key.D7)
        {
            e.Handled=true;
            int number=e.Key-Key.D0;
            if(!e.IsRepeat)ChangeScope(number==0?"":(string)((ToggleButton)ScopeBar.Children[number-1]).Tag);
            return;
        }
        if (e.Key == Key.Escape) { e.Handled = true; Close(); return; }
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control && PrimaryQuick.IsVisible)
        {
            e.Handled = true;
            if (!e.IsRepeat) PrimaryQuick_Click(PrimaryQuick, new RoutedEventArgs());
            return;
        }
        if (e.Key == Key.Enter && Keyboard.FocusedElement is Button b && b != MoreResults && b != PreviewAction) return;
        if (MoreResults.IsVisible && ((e.Key == Key.Enter && MoreResults.IsKeyboardFocused)
            || (e.Key == Key.Down && Keyboard.Modifiers == ModifierKeys.Control)))
        {
            e.Handled = true;
            if (!e.IsRepeat) MoreResults_Click(MoreResults, e);
            return;
        }
        if (e.Key == Key.Enter && Keyboard.FocusedElement is ToggleButton scope && ScopeBar.Children.Contains(scope))
        {
            e.Handled = true;
            if (!e.IsRepeat) SelectScope(scope, e);
            return;
        }
        if (e.Key == Key.Enter) { e.Handled = true; if (!e.IsRepeat) Accept(); return; }
        if (e.Key is not (Key.Up or Key.Down or Key.PageUp or Key.PageDown) || Results.Items.Count == 0) return;
        e.Handled = true;
        if (_updating)return;
        _explicitChoice = true;
        int step=e.Key is Key.PageUp or Key.PageDown?Math.Max(1,(int)(Results.ActualHeight/(_compact?42:55))):1;
        Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + (e.Key is Key.Down or Key.PageDown ? step : -step), 0, Results.Items.Count - 1);
        Results.ScrollIntoView(Results.SelectedItem);
    }

    void Results_Open(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(Results, d) is ListBoxItem)
            Accept();
    }

    void Accept()
    {
        if (_updating || ActionEdit.IsVisible || _actionBusy || Results.SelectedItem is not SearchResult row) return;
        if (row.Kind == SearchKind.MathError) return;
        if (row.Kind == SearchKind.Math)
        {
            try
            {
                AppClipboard.SetText(row.Key);
                ActionStatus.Text = Loc.Get("Calc.Copied");
                Query.SelectAll();
                Query.Focus();
            }
            catch (Exception ex)
            {
                AppLog.Warn("Palette.Copy", "Clipboard write failed.", ex);
                ActionStatus.Text = Loc.Get("Calc.Clipboard");
            }
            ActionStatus.ToolTip = ActionStatus.Text;
            return;
        }
        if ((_indexing || _quickLoading || _journalLoading) && !_explicitChoice && row.Kind is SearchKind.CreateNote or SearchKind.CreateTask &&
            QuickSearch.SplitQuery(Query.Text).Scope is "" or "n")
        {
            ActionStatus.Text = Loc.Get("Actions.IndexPending");
            return;
        }
        Selection = row.Kind == SearchKind.CreateTask && _creationText == row.Key
            ? row with { Schedule = ActionSchedule.Choice } : row;
        DialogResult = true;
    }
}

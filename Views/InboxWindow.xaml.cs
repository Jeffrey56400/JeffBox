using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class InboxWindow : ToolWindowBase
{
    readonly MainWindow _host;
    readonly CancellationTokenSource _life = new();
    CancellationTokenSource? _preview;
    List<InboxRow> _items = [];
    InboxBatch? _batch;
    InboxReceipt? _result;
    InboxSession? _session;
    bool _busy, _binding, _titleEdited, _settingTitle;
    string _selectionKey = "";
    readonly Dictionary<string,string> _titles = new(StringComparer.Ordinal);
    bool _expanded;
    bool History => Filed.IsChecked == true;
    InboxOutput Mode => AsNote.IsChecked == true ? InboxOutput.Note :
        AsDaily.IsChecked == true ? InboxOutput.Daily : InboxOutput.Task;
    InboxRow[] Selected => Sources.SelectedItems.Cast<InboxRow>().ToArray();
    internal ToolRoute? NextTool {get;private set;}
    internal Guid? OpenTask { get; private set; }
    internal string? OpenNote { get; private set; }
    static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    internal InboxWindow(MainWindow host, IReadOnlyList<string>? initial = null)
    {
        _host = host;
        InitializeComponent();
        TypeFilter.ItemsSource = new[] { ToolFiles.T("全部类型","All types"), ToolFiles.T("已置顶","Pinned"),
            Loc.Get("Box.Note"), Loc.Get("Box.Text"), Loc.Get("Box.File"), Loc.Get("Box.Link") };
        TypeFilter.SelectedIndex = 0;
        System.Windows.Automation.AutomationProperties.SetName(TypeFilter,ToolFiles.T("资料类型","Filter by type"));
        ClearFilter.ToolTip=ToolFiles.T("清除筛选","Clear filter");
        System.Windows.Automation.AutomationProperties.SetName(ClearFilter,ClearFilter.ToolTip.ToString());
        Filter.ToolTip=ToolFiles.T("按标题、已有文字、路径或网址筛选，可用空格分词  Ctrl+F",
            "Filter by title, text, path or URL. Separate terms with spaces  Ctrl+F");
        SetExpanded(false);
        Loaded += async (_, _) =>
        {
            if (initial is { Count: > 0 }) Filed.IsChecked = true;
            await ReloadAsync(null, true, initial?.ToHashSet(StringComparer.Ordinal));
        };
        Closed += (_, _) => { _life.Cancel(); _life.Dispose(); };
        UpdateButtons([]);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_busy && _host.CanCapture) e.Cancel = true;
        base.OnClosing(e);
    }

    void Report(string text, bool error = false)
    {
        Status.Text = text;
        Status.ToolTip = text;
        Status.SetResourceReference(TextBlock.ForegroundProperty, error ? "Danger" : "TextSub");
    }

    void Failure(Exception ex)
    {
        if (ex is OperationCanceledException || _life.IsCancellationRequested) return;
        AppLog.Warn("Inbox", "Inbox operation failed.", ex);
        if (ex is MdConflictException && _batch?.Target != null)
        {
            Compare.Visibility = Visibility.Visible;
            Commit.IsEnabled = false;
            Report(Loc.Get("Box.Changed"), true);
        }
        else Report(ex is InvalidDataException ? ex.Message : Loc.Get("Box.Error"), true);
    }

    async Task ReloadAsync(string? message, bool reopen = false, HashSet<string>? selected = null)
    {
        _busy = true;
        Body.IsEnabled = false;
        _preview?.Cancel();
        var token = _life.Token;
        try
        {
            var session = reopen || _session == null ? new InboxSession() : _session;
            var rows = await Task.Run(() => session.Rows(token), token);
            if (token.IsCancellationRequested) return;
            _session = session;
            _items = rows;
            int count = rows.Count(x => x.Receipt == null);
            Pending.Content = Loc.Get("Box.Pending") + "  " + count;
            Filed.Content = Loc.Get("Box.Done") + "  " + (rows.Count - count);
            Report((message ?? Loc.Get("Box.Keep")) + (session.Truncated ? " · " + Loc.Get("Quick.Truncated") : ""));
            ApplyView(selected);
        }
        catch (Exception ex)
        {
            _session = null;
            _items = [];
            ApplyView();
            Failure(ex);
        }
        finally { Body.IsEnabled = true; _busy = false; }
    }

    void ApplyView(HashSet<string>? chosen = null, bool filterOnly = false)
    {
        _binding = true;
        try
        {
            string[] terms = Filter.Text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            FilterHint.Visibility = Show(Filter.Text.Length == 0);
            ClearFilter.Visibility=Show(Filter.Text.Length>0);
            var rows = _items.Where(r => (r.Receipt != null) == History && r.Matches(TypeFilter.SelectedIndex,terms)).ToList();
            Sources.ItemsSource = rows;
            if (chosen != null)
            {
                foreach (var row in rows.Where(r => chosen.Contains(r.Key))) Sources.SelectedItems.Add(row);
                if (Sources.SelectedItem != null) Sources.ScrollIntoView(Sources.SelectedItem);
            }
            Empty.Text = terms.Length>0 || TypeFilter.SelectedIndex>0 ? ToolFiles.T("没有匹配项","No matches") : Loc.Get(History ? "Box.EmptyDone" : "Box.Empty");
            Empty.Visibility = Show(rows.Count == 0);
        }
        finally { _binding = false; }
        if(filterOnly && chosen!=null && chosen.SetEquals(Selected.Select(s=>s.Key)))
        {
            UpdateCount(Selected);
            return;
        }
        if(filterOnly)_result=null;
        RefreshSelection();
    }

    void Selection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_binding) { _result = null; RefreshSelection(); }
    }

    void View_Click(object sender, RoutedEventArgs e)
    {
        _result = null;
        ApplyView();
    }

    void Filter_Changed(object sender, TextChangedEventArgs e)
        => Refine();
    void TypeFilter_Changed(object sender, SelectionChangedEventArgs e)
        => Refine();
    void ClearFilter_Click(object sender,RoutedEventArgs e) { Filter.Clear(); Filter.Focus(); }
    void Refine()
    {
        if (!IsLoaded || _binding || _busy) return;
        ApplyView(Selected.Select(r=>r.Key).ToHashSet(StringComparer.Ordinal),true);
    }

    void SetExpanded(bool expanded)
    {
        _expanded=expanded;
        SourcePanel.Visibility=Show(!expanded);
        Grid.SetColumn(PreviewCard,expanded?0:2);
        Grid.SetColumnSpan(PreviewCard,expanded?3:1);
        DropArea.Visibility=Show(!expanded);
        ExpandPreview.Content=expanded?ToolFiles.T("返回列表","Back"):ToolFiles.T("放大预览","Expand");
        ExpandPreview.ToolTip=ToolFiles.T("切换预览宽度  Ctrl+Shift+P","Toggle wide preview  Ctrl+Shift+P");
    }
    void ExpandPreview_Click(object sender,RoutedEventArgs e) => SetExpanded(!_expanded);

    async void Reload_Click(object sender, RoutedEventArgs e)
    {
        _result = null;
        await ReloadAsync(null, true,Selected.Select(r=>r.Key).ToHashSet(StringComparer.Ordinal));
    }

    void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        if (Sources.SelectedItems.Count == Sources.Items.Count) Sources.UnselectAll();
        else Sources.SelectAll();
    }

    void UpdateCount(InboxRow[] selected)
    {
        Count.Text = Loc.F("Box.Count", selected.Length)+(Filter.Text.Length>0 || TypeFilter.SelectedIndex>0?" / "+Sources.Items.Count:"");
        Count.ToolTip = Count.Text;
        SelectAll.Content = Loc.Get(selected.Length>0 && selected.Length == Sources.Items.Count ? "Box.None" : "Box.All");
        SelectAll.IsEnabled = Sources.Items.Count != 0;
    }

    void UpdateButtons(InboxRow[] selected)
    {
        var single = selected.Length == 1 ? selected[0] : null;
        bool any = selected.Length != 0;
        ExpandPreview.Visibility=Show(any);
        if(!any && _expanded)SetExpanded(false);
        HandOff.Visibility=Show(any && (selected.All(s=>s.Kind is InboxKind.File or InboxKind.Note) || selected.Length==1));
        HandOff.Content=ToolFiles.T("交给工具 ▾","Tools ▾");
        HandOff.ToolTip=ToolFiles.T("空格快看 · 原资料保留","Space to preview · Keep the sources");
        UpdateCount(selected);
        Mark.Content = Loc.Get(History ? "Box.Back" : "Box.Finish");
        Mark.IsEnabled = any;
        OpenSource.Visibility = Show(single != null && single.Kind != InboxKind.Text);
        OpenSource.Content = Loc.Get(single?.Kind == InboxKind.File ? "Box.Locate" : "Box.Open");
        ShowCopy.Visibility = Show(single?.Receipt?.Attachment != null);
        RawPreview.Visibility = Show(!History && any && Mode != InboxOutput.Task);
        if (RawPreview.Visibility != Visibility.Visible) RawPreview.IsChecked = false;
        Rebind.Visibility = Show(!History && single?.Kind == InboxKind.File);
        Pin.Visibility = Show(single != null);
        Pin.Content = Loc.Get(single?.Pinned == true ? "Box.Unpin" : "Box.Pin");
        Remove.Visibility = Show(single != null && single.Kind != InboxKind.Note);
        Undo.Visibility = Show(_session?.CanUndo == true);
        if (History) _result = single?.Receipt;
        ShowResult.Visibility = Show(_result?.TaskId != null || _result?.NoteFile != null);
        Compare.Visibility = Visibility.Collapsed;
        Commit.Visibility = Modes.Visibility = ResultTitle.Visibility = Show(!History);
        Commit.Content = Loc.Get(Mode switch
        {
            InboxOutput.Task => "Box.MakeTask",
            InboxOutput.Note => "Box.MakeNote",
            _ => "Box.AtToday"
        });
        bool file = selected.Any(i => i.Kind == InboxKind.File);
        MetaScroll.Visibility = Show(!History && file);
        if (!file || History) CopyFiles.IsChecked = false;
        ResultTitle.IsEnabled = any;
        Commit.IsEnabled = false;
    }

    void Output_Changed(object sender, RoutedEventArgs e)
    {
        _result = null;
        RefreshSelection(false);
    }

    async void RefreshSelection(bool reset = true)
    {
        _preview?.Cancel();
        _batch = null;
        var selected = Selected;
        if (reset)
        {
            var key=History || selected.Length==0 ? "" : string.Join("\n",selected.Select(x=>x.Key).Order(StringComparer.Ordinal));
            if(_busy)CopyFiles.IsChecked=false;
            if(key!=_selectionKey)
            {
                CopyFiles.IsChecked=false;
                _selectionKey=key;
                _titleEdited=_titles.TryGetValue(key,out var draft);
                SetTitle(draft??"");
                PreviewScroll.ScrollToHome();
            }
        }
        UpdateButtons(selected);
        if (selected.Length > 0 && !History) Report(Loc.Get("Box.Keep"));
        Target.Text = Loc.Get(History ? "Box.History" : selected.Length == 0 ? "Box.Help" : "Box.Busy");
        Target.ToolTip = null;
        SizeHint.Text = Loc.Get("Box.Readonly");
        ContentPreview.Text = "";
        if (selected.Length == 0 || _session == null || _life.IsCancellationRequested) return;
        var output = History ? InboxOutput.Task : Mode;
        bool copy = CopyFiles.IsChecked == true && !History;
        using var request = _preview = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        var token = request.Token;
        try
        {
            var batch = await Task.Run(() => new InboxBatch(selected, output, copy, DateTime.Now, token), token);
            if (token.IsCancellationRequested) return;
            _batch = batch;
            if (History)
            {
                ContentPreview.Text = batch.Preview();
                return;
            }
            if (!_titleEdited) SetTitle(batch.SuggestedTitle);
            Target.Text = Mode switch
            {
                InboxOutput.Task => Loc.Get("Box.AsTask"),
                InboxOutput.Note => Loc.Get("Box.AsNote"),
                _ => Loc.F("Box.AsDaily", Path.GetFileName(batch.Target!.PathName))
            };
            Target.ToolTip = batch.Target?.PathName ?? Target.Text;
            if (batch.CopyFiles)
            {
                SizeHint.Text = batch.CopyLabel();
                Report(SizeHint.Text);
            }
            PreviewBody();
            if (Mode == InboxOutput.Task && _host.ExistingInboxTask(batch) is { } existing)
            {
                _result = new(existing.Id);
                ShowResult.Visibility = Visibility.Visible;
                Target.Text = Loc.Get("Box.InUse");
                _batch = null;
                return;
            }
            ValidateTitle();
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) { Target.Text = ""; Failure(ex); }
        }
        finally { if (ReferenceEquals(_preview, request)) _preview = null; }
    }

    void PreviewBody()
    {
        if (_batch is not { } batch) return;
        ContentPreview.Text = RawPreview.IsChecked == true ? batch.Markdown(ResultTitle.Text) : batch.Preview();
        ContentPreview.ScrollToHome();
    }

    void Raw_Click(object sender, RoutedEventArgs e) => PreviewBody();

    void SetTitle(string value)
    {
        _settingTitle = true;
        ResultTitle.Text = value.Length <= 200 ? value : value[..(char.IsHighSurrogate(value[199]) ? 199 : 200)];
        _settingTitle = false;
    }

    void Title_Changed(object sender, TextChangedEventArgs e)
    {
        if (_settingTitle) return;
        _titleEdited = true;
        if(_selectionKey.Length>0)
        {
            if(!_titles.ContainsKey(_selectionKey) && _titles.Count>=20)_titles.Remove(_titles.Keys.First());
            _titles[_selectionKey]=ResultTitle.Text;
        }
        if (IsLoaded) { ValidateTitle(); if (RawPreview.IsChecked == true) PreviewBody(); }
    }

    void ValidateTitle() => Commit.IsEnabled = _batch != null && !History && Compare.Visibility != Visibility.Visible &&
        !string.IsNullOrWhiteSpace(ResultTitle.Text);

    async void Commit_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _batch is not { } batch || _session == null || !Commit.IsEnabled) return;
        _busy = true;
        Body.IsEnabled = false;
        Report(Loc.Get("Box.Busy"));
        try
        {
            _result = await _host.SubmitInboxAsync(_session, batch, ResultTitle.Text, _life.Token);
            _titles.Remove(_selectionKey);
            _batch = null;
            await ReloadAsync(Loc.F("Box.DoneOk", batch.Rows.Count));
        }
        catch (Exception ex) { Failure(ex); }
        finally { _busy = false; Body.IsEnabled = true; }
    }

    async Task EditAsync(Func<InboxSession, string> operation, bool preserveSelection = false)
    {
        if (_busy || _session == null || !_host.CanCapture) return;
        try
        {
            var selected = preserveSelection ? Selected.Select(r => r.Key).ToHashSet() : null;
            var message = operation(_session);
            _result = null;
            await ReloadAsync(message, false, selected);
        }
        catch (Exception ex) { Failure(ex); }
    }

    async void Undo_Click(object sender, RoutedEventArgs e) =>
        await EditAsync(session => session.Undo() ? Loc.Get("Actions.Undone") : Loc.Get("Box.UnsafeUndo"));

    async void Mark_Click(object sender, RoutedEventArgs e) =>
        await EditAsync(session => { session.File(Selected, History ? null : new()); return Loc.Get("Box.Marked"); });

    async void Pin_Click(object sender, RoutedEventArgs e) =>
        await EditAsync(session => { session.SetPinned(Selected.Single()); return Loc.Get("Actions.Saved"); }, true);

    async void Remove_Click(object sender, RoutedEventArgs e) =>
        await EditAsync(session => { session.Remove(Selected.Single()); return Loc.Get("Box.Marked"); });

    async void Rebind_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = Loc.Get("Box.Relink"), CheckFileExists = true };
        if (picker.ShowDialog(this) != true) return;
        await EditAsync(session => { session.Rebind(Selected.Single(), picker.FileName); return Loc.Get("Box.ChangedLink"); }, true);
    }

    void Compare_Click(object sender, RoutedEventArgs e)
    {
        if (_batch?.Target is not { } original) return;
        try
        {
            var current = JournalNote.Read(Path.GetFileName(original.PathName));
            var compare = new NoteConflictWindow(current.PathName, original.Compose(_batch.Markdown(ResultTitle.Text)),
                current.Text, false)
            { Owner = this };
            compare.UseReadOnlyComparison();
            compare.ShowDialog();
        }
        catch (Exception ex) { Failure(ex); }
    }

    void ShowResult_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            OpenTask = _result?.TaskId;
            OpenNote = _result?.NoteFile is string file ? JournalNote.FilePath(file) : null;
            if (OpenNote != null && FsWalk.IsLink(OpenNote)) throw new InvalidDataException(Loc.Get("Box.Missing"));
            if (OpenTask != null || OpenNote != null) DialogResult = true;
        }
        catch (Exception ex) { Failure(ex); }
    }

    void ShowCopy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Selected.Single().Receipt?.CopyPath() is { } file) Locate(file);
        }
        catch (Exception ex) { Failure(ex); }
    }

    static void Locate(string file)
    {
        if (!File.Exists(file)) throw new InvalidDataException(Loc.Get("Box.Missing"));
        if (AppPaths.IsSandbox) return;
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Process.Start(new ProcessStartInfo(explorer) { ArgumentList = { "/select,", file } });
    }

    void Open_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not [var row]) return;
        try
        {
            if (row.Kind == InboxKind.Note)
            {
                if (FsWalk.IsLink(QuickCapture.Root) || FsWalk.IsLink(row.Value)) throw new InvalidDataException(Loc.Get("Box.Missing"));
                OpenNote = row.Value;
                DialogResult = true;
            }
            else if (row.Kind == InboxKind.Link && InboxClip.IsWeb(row.Value))
            {
                if (!AppPaths.IsSandbox) Process.Start(new ProcessStartInfo(row.Value) { UseShellExecute = true });
            }
            else if (row.Kind == InboxKind.File)
            {
                Locate(InboxClip.Reference(row.Value).Content);
            }
        }
        catch (Exception ex) { Failure(ex); }
    }

    internal async Task AddAsync(InboxClip[] clips)
    {
        if (clips.Length == 0 || _busy || _session == null || !_host.CanCapture) return;
        try
        {
            var keys = History ? new HashSet<string>() : Selected.Select(r => r.Key).ToHashSet();
            int count = _session.Add(clips);
            foreach (var item in _session.ValueClips)
                if (clips.Any(c => c.Kind == item.Kind && c.Content == item.Content)) keys.Add(item.Id.ToString("N"));
            Pending.IsChecked = true;
            _binding = true;
            Filter.Clear();
            TypeFilter.SelectedIndex=0;
            _binding = false;
            _result = null;
            await ReloadAsync(count == 0 ? Loc.Get("Box.Duplicate") : Loc.F("Box.Added", count), false, keys);
        }
        catch (Exception ex) { Failure(ex); }
    }

    async void Files_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new OpenFileDialog { Title = Loc.Get("Box.Add"), Multiselect = true, CheckFileExists = true };
            if (picker.ShowDialog(this) == true) await AddAsync(picker.FileNames.Select(InboxClip.Reference).ToArray());
        }
        catch (Exception ex) { Failure(ex); }
    }

    static bool Supported(IDataObject data) => data.GetDataPresent(DataFormats.FileDrop) || data.GetDataPresent(DataFormats.UnicodeText);

    async Task AcceptData(IDataObject? data)
    {
        if (data?.GetData(DataFormats.FileDrop) is string[] files)
            await AddAsync(files.Select(InboxClip.Reference).ToArray());
        else if (data?.GetData(DataFormats.UnicodeText) is string text) await AddAsync([InboxClip.Paste(text)]);
        else Report(Loc.Get("Box.TextLimit"), true);
    }

    async void Paste_Click(object sender, RoutedEventArgs e)
    {
        try { await AcceptData(AppClipboard.GetDataObject()); }
        catch (Exception ex) { Failure(ex); }
    }

    void Files_Over(object sender, DragEventArgs e)
    {
        e.Handled = true;
        try { e.Effects = Supported(e.Data) ? DragDropEffects.Copy & e.AllowedEffects : DragDropEffects.None; }
        catch { e.Effects = DragDropEffects.None; }
    }

    async void Files_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.Copy & e.AllowedEffects;
        if (e.Effects == DragDropEffects.None) return;
        try { await AcceptData(e.Data); }
        catch (Exception ex) { e.Effects = DragDropEffects.None; Failure(ex); }
    }

    IEnumerable<ToolRoute> Routes()
    {
        var selection=Selected;
        if(selection.Length==0)return [];
        if(selection.All(s=>s.Kind is InboxKind.File or InboxKind.Note))
            return ToolRoute.ForFiles(selection.Select(s=>s.Value)).Where(r=>!_host.ToolSettings.Toolbox.Disabled.Contains(r.Id) &&
                !(r.Id=="Organize" && selection.Any(s=>s.Kind==InboxKind.Note)));
        if(selection.Length!=1)return [];
        var tools=selection[0].Kind==InboxKind.Link?new[]{"Clip","Actions","Peek"}:new[]{"Actions","Cards","Pin","Peek"};
        return tools.Where(id=>!_host.ToolSettings.Toolbox.Disabled.Contains(id)).Select(id=>new ToolRoute(id,new ToolInput(selection[0].Value)));
    }
    void DispatchTool(ToolRoute chosen)
    {
        if(_busy || !_host.CanCapture || _life.IsCancellationRequested)return;
        NextTool=chosen;
        DialogResult=true;
    }
    void HandOff_Click(object sender,RoutedEventArgs e)
    {
        try
        {
            var menu=new ContextMenu{PlacementTarget=HandOff};
            foreach(var route in Routes())
            {
                var entry=new MenuItem{Header=ToolCatalog.Find(route.Id)!.Name};
                entry.Click+=(_,_)=>DispatchTool(route);
                menu.Items.Add(entry);
            }
            if(menu.Items.Count>0)menu.IsOpen=true;
        }
        catch(Exception ex){Failure(ex);}
    }
    void Window_Key(object sender, KeyEventArgs e)
    {
        if (_busy) return;
        if(e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control)
        { e.Handled=true;Filter.Focus();Filter.SelectAll();return; }
        if(e.Key==Key.P && Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift) && ExpandPreview.IsVisible)
        { e.Handled=true;if(!e.IsRepeat)SetExpanded(!_expanded);return; }
        if(e.Key==Key.Escape && TypeFilter.IsDropDownOpen)return;
        if(e.Key==Key.Escape && _expanded){e.Handled=true;SetExpanded(false);return;}
        if(e.Key==Key.Escape && Filter.IsKeyboardFocused && Filter.Text.Length>0){e.Handled=true;Filter.Clear();return;}
        if(e.Key==Key.Space && Keyboard.Modifiers==ModifierKeys.None && Sources.IsKeyboardFocusWithin)
        {
            try{if(Routes().FirstOrDefault(t=>t.Id=="Peek") is {} route){e.Handled=true;DispatchTool(route);}}
            catch(Exception ex){Failure(ex);}
            return;
        }
        if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && Keyboard.FocusedElement is not TextBox)
        {
            e.Handled = true;
            if (!e.IsRepeat) Paste_Click(this, e);
        }
    }
}

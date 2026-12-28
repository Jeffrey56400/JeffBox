using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal sealed class DropWindow : ToolWindowBase
{
    readonly MainWindow _host;
    readonly ListBox _list = List(L("投递内容", "Staged items"), 145, true);
    readonly TextBlock _message = Hint("");
    readonly WrapPanel _choices = new();
    readonly List<InboxClip> _clips = [];
    bool _refreshing;

    internal DropWindow(MainWindow host)
    {
        _host = host;
        Title = Loc.Get("Kit.ToolDrop"); Style = StyleOf("ToolWindow");
        Width = 460; Height = 445; MinWidth = 365; MinHeight = 360; Topmost = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        AllowDrop = true;
        _list.DisplayMemberPath = nameof(Entry.Caption);
        var itemStyle = new Style(typeof(ListBoxItem), _list.ItemContainerStyle);
        itemStyle.Setters.Add(new Setter(ToolTipProperty, new System.Windows.Data.Binding(nameof(Entry.Source))));
        _list.ItemContainerStyle = itemStyle;
        _list.SelectionChanged += (_, _) => { if (!_refreshing) ShowRoutes(); };
        var above = Check(L("置顶", "Topmost"), true);
        above.Click += (_, _) => Topmost = above.IsChecked == true;
        var body = Stack(Heading(L("从不同窗口拖入文件或文字", "Drop files or text from other windows")),
            Hint(L("仅本次窗口保留引用。关闭后清空，文件原件保留。", "References last until this window closes. Originals stay in place.")),
            Row(ActionButton(L("添加文件", "Add files"), () =>
            {
                var dialog = new Microsoft.Win32.OpenFileDialog { Multiselect = true, CheckFileExists = true };
                if (dialog.ShowDialog(this) == true) AddFiles(dialog.FileNames);
            }), ActionButton(L("粘贴", "Paste"), Paste), above),
            _list, Row(ActionButton(L("全选", "Select all"), _list.SelectAll),
                ActionButton(L("移除所选", "Remove selected"), RemoveSelected),
                ActionButton(L("存入收件箱", "Add to inbox"), ToInbox, true)),
            _choices, _message);
        body.Margin = new Thickness(14, 5, 7, 10);
        Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        PreviewDragOver += (_, e) =>
        {
            e.Handled = true;
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.UnicodeText) ?
                e.AllowedEffects & DragDropEffects.Copy : DragDropEffects.None;
        };
        PreviewDrop += (_, e) =>
        {
            e.Handled = true; e.Effects = e.AllowedEffects & DragDropEffects.Copy;
            if (e.Effects == DragDropEffects.None) return;
            Safe(() => Collect(e.Data));
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; Safe(Paste); }
            if (e.Key == Key.Delete && _list.IsKeyboardFocusWithin) { e.Handled = true; Safe(RemoveSelected); }
            if (e.Key == Key.Space && _list.IsKeyboardFocusWithin) { e.Handled = true; Safe(() => Send("Peek")); }
        };
        Closed += (_, _) => { _clips.Clear(); _list.ItemsSource = null; };
        Refresh();
    }

    sealed record Entry(InboxClip Clip, string? Name)
    {
        public string? Source => Clip.Kind == InboxKind.File ? Clip.Content : null;
        public string Caption => Name ??
            FilePreview.Shorten(Clip.Content,120).ReplaceLineEndings(" ");
    }

    void Safe(Action a)
    {
        if (!_host.CanCapture || _host.Presenting) return;
        try { a(); } catch (Exception ex) { _message.Text = ex.Message; }
    }
    Button ActionButton(string caption, Action callback, bool primary = false)
    {
        var b = new Button { Style = StyleOf(primary ? "AddBtn" : "ChipBtn"), Margin = Gap, Content = caption, Padding = new Thickness(10, 6, 10, 6) };
        b.Click += (_, _) => Safe(callback);
        return b;
    }
    void Paste() => Collect(AppClipboard.GetDataObject() ?? throw new InvalidDataException(Loc.Get("Box.Empty")));
    void Collect(IDataObject data)
    {
        if (data.GetData(DataFormats.FileDrop) is string[] items) AddFiles(items);
        else if (data.GetData(DataFormats.UnicodeText) is string text) Append([InboxClip.Paste(text)]);
        else throw new InvalidDataException(Loc.Get("Box.Empty"));
    }
    internal void AddFiles(string[] files) => Append(files.Select(InboxClip.Reference));
    void Append(IEnumerable<InboxClip> clips)
    {
        var files = _clips.Where(c => c.Kind == InboxKind.File).Select(c => c.Content).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var text = _clips.Where(c => c.Kind != InboxKind.File).Select(c => c.Content).ToHashSet(StringComparer.Ordinal);
        var fresh = clips.Where(c => (c.Kind == InboxKind.File ? files : text).Add(c.Content)).Take(65).ToArray();
        if (_clips.Count + fresh.Length > 64) throw new InvalidDataException(L("最多暂存 64 项。", "Stage up to 64 items."));
        if (fresh.Length == 0) { ShowRoutes(); return; }
        var selected = Selection().Concat(fresh).Select(c => c.Id).ToHashSet();
        _clips.AddRange(fresh);
        Refresh(selected);
    }
    void RemoveSelected()
    {
        var selected = Selection().Select(c => c.Id).ToHashSet();
        if (selected.Count == 0) return;
        _clips.RemoveAll(c => selected.Contains(c.Id));
        Refresh();
    }
    InboxClip[] Selection() => _list.SelectedItems.Cast<Entry>().Select(e => e.Clip).ToArray();
    void Refresh(HashSet<Guid>? selected = null)
    {
        var names = ToolFiles.SourceNames(_clips.Select(c=>c.Kind==InboxKind.File ? c.Content : null).ToArray());
        _refreshing = true;
        try
        {
            var items = _clips.Select((c,i) => new Entry(c, c.Kind == InboxKind.File ? names[i] : null)).ToArray();
            _list.ItemsSource = items;
            if (selected?.Count == items.Length) _list.SelectAll();
            else if (selected != null)
                foreach (var item in items.Where(e => selected.Contains(e.Clip.Id))) _list.SelectedItems.Add(item);
        }
        finally { _refreshing = false; }
        ShowRoutes();
    }
    void ShowRoutes()
    {
        var selected = Selection();
        _choices.Children.Clear();
        _message.Text = L($"已选 {selected.Length} / {_clips.Count} 项 · Ctrl 多选", $"{selected.Length} of {_clips.Count} · Ctrl-select");
        if (selected.Length == 0) return;
        IEnumerable<string> tools = selected.All(s => s.Kind == InboxKind.File) ?
            ToolRoute.ForFiles(selected.Select(s => s.Content)).Select(r => r.Id) : new[] { "Actions", "Peek", "Pin" };
        foreach (string id in tools.Where(id => !_host.ToolSettings.Toolbox.Disabled.Contains(id)))
            _choices.Children.Add(ActionButton(ToolCatalog.Find(id)!.Name, () => Send(id)));
    }

    internal int Count => _clips.Count;
    void Send(string id)
    {
        var clips = Selection();
        if (clips.Length == 0) return;
        ToolInput arg = clips.All(c => c.Kind == InboxKind.File) ? new(Files: clips.Select(c => c.Content).ToArray(), Source: "drop") :
            new(Text: string.Join(Environment.NewLine, clips.Select(c => c.Content)), Source: "drop");
        _host.OpenToolbox(id, arg);
    }
    void ToInbox()
    {
        var selected = Selection();
        if (selected.Length > 0) _message.Text = Loc.F("Box.Added", new InboxSession().Add(selected));
    }
}

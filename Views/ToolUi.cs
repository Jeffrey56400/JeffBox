using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using TodoApp.Services;

namespace TodoApp.Views;

internal static class ToolUi
{
    internal static string L(string zh,string en,[System.Runtime.CompilerServices.CallerArgumentExpression("zh")]string expression="")=>ToolLabels.Text(zh,en,expression);
    internal static Visibility Vis(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    internal static Style StyleOf(string name) => (Style)Application.Current.FindResource(name);
    internal static TextBlock Label(string text, double size = 13, bool bold = false, string color = "TextMain", Thickness? margin = null)
    {
        var el = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            Margin = margin ?? new Thickness(0)
        };
        el.SetResourceReference(TextBlock.ForegroundProperty, color);
        return el;
    }
    internal static TextBlock Hint(string text) => Label(text, 12, false, "TextSub", new Thickness(0, 2, 0, 9));
    internal static TextBlock Heading(string text) => Label(text, 14, true, "TextMain", new Thickness(0, 9, 0, 7));
    internal static TextBox Input(string name, string value = "", double width = double.NaN, int lines = 1, bool readOnly = false, int max = 0)
    {
        var box = new TextBox
        {
            Text = value,
            Style = StyleOf("ToolInput"),
            Width = width,
            MaxLength = max,
            Padding = new Thickness(10, 7, 10, 7),
            Margin = Gap,
            IsReadOnly = readOnly,
            IsReadOnlyCaretVisible = readOnly,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (lines > 1)
        {
            box.Height = lines * 22 + 19;
            box.AcceptsReturn = true;
            box.VerticalContentAlignment = VerticalAlignment.Top;
            box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            box.TextWrapping = TextWrapping.Wrap;
        }
        box.ToolTip = name;
        box.SetResourceReference(FrameworkElement.MarginProperty,"ToolControlGap");
        AutomationProperties.SetName(box, name);
        return box;
    }

    internal static Thickness Gap => new(0, 0, Theme.Surface.Spacing, Theme.Surface.Spacing);
    internal static CheckBox Check(string text, bool value = false) =>
        new()
        {
            Content = text,
            IsChecked = value,
            Style = StyleOf("ProjectCheck"),
            Margin = new Thickness(0, 0, 15, 8),
            VerticalAlignment = VerticalAlignment.Center
        };
    internal static ComboBox Combo(string name, IEnumerable<object> options, double width = double.NaN, int selected = 0)
    {
        var combo = new ComboBox
        {
            Style = StyleOf("FlatCombo"),
            ItemsSource = options,
            Width = width,
            SelectedIndex = selected,
            MinHeight = 32,
            Margin = Gap,
            VerticalAlignment = VerticalAlignment.Center,
            MaxDropDownHeight = 350,
            ToolTip = name
        };
        combo.ItemTemplate = (DataTemplate)Application.Current.FindResource("ToolOption");
        combo.SetResourceReference(FrameworkElement.MarginProperty,"ToolControlGap");
        AutomationProperties.SetName(combo, name);
        return combo;
    }
    internal static ListBox List(string name, int height = 185, bool multi = false)
    {
        var list = new ListBox
        {
            Style = StyleOf("ToolList"),
            MinHeight = Math.Min(40,height),
            MaxHeight = height,
            Margin = Gap,
            SelectionMode = multi ? SelectionMode.Extended : SelectionMode.Single
        };
        VirtualizingPanel.SetIsVirtualizing(list, true);
        list.SetResourceReference(FrameworkElement.MarginProperty,"ToolControlGap");
        ScrollViewer.SetCanContentScroll(list, true);
        list.SelectionChanged+=Motion.ListSelection;
        AutomationProperties.SetName(list, name);
        return list;
    }

    internal static WrapPanel Row(params UIElement[] items)
    {
        var p = new WrapPanel();
        foreach (var item in items) p.Children.Add(item);
        return p;
    }
    internal static StackPanel Stack(params UIElement[] items)
    {
        var p = new StackPanel();
        foreach (var item in items) p.Children.Add(item);
        return p;
    }
    internal static StackPanel Field(string title, UIElement input) =>
        Stack(Label(title, 12, false, "TextSub", new Thickness(1, 0, 0, 5)), input);

    internal static Grid SearchField(TextBox input)
    {
        var grid = new Grid { Margin = input.Margin };
        grid.SetResourceReference(FrameworkElement.MarginProperty,"ToolControlGap");
        input.Margin = new Thickness(0);
        input.Padding = new Thickness(30, 7, 28, 7);
        var icon = Label("\uE721", 12, false, "Accent", new Thickness(10,0,0,0));
        icon.FontFamily = (FontFamily)Application.Current.FindResource("IconFont");
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        var placeholder = Label(AutomationProperties.GetName(input),12,false,"TextSub",new Thickness(31,0,8,0));
        placeholder.TextWrapping = TextWrapping.NoWrap;
        placeholder.TextTrimming = TextTrimming.CharacterEllipsis;
        icon.IsHitTestVisible = placeholder.IsHitTestVisible = false;
        icon.VerticalAlignment = placeholder.VerticalAlignment = VerticalAlignment.Center;
        var clear = new Button
        {
            Style = StyleOf("GhostBtn"), Content = "\uE711", FontSize = 11, FontFamily = icon.FontFamily,
            Padding = new Thickness(6,2,6,2), Margin = new Thickness(0,0,3,0),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(clear,L("清除筛选","Clear filter"));
        clear.Click += (_, _) => { input.Clear(); input.Focus(); };
        void Update()
        {
            placeholder.Visibility = Vis(input.Text.Length == 0);
            clear.Visibility = Vis(input.Text.Length != 0);
        }
        grid.Children.Add(input); grid.Children.Add(icon); grid.Children.Add(placeholder); grid.Children.Add(clear);
        input.TextChanged += (_, _) => Update();
        Update();
        return grid;
    }

    internal static Grid Line(UIElement fill, params UIElement[] end)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(fill);
        for (int i = 0; i < end.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(end[i], i + 1);
            grid.Children.Add(end[i]);
        }
        return grid;
    }

    internal static Border Sheet(UIElement child)
    {
        var frame = new Border { Child = child, CornerRadius = new CornerRadius(9), Padding = new Thickness(12, 11, 6, 5), Margin = new Thickness(0, 0, 8, 11) };
        frame.SetResourceReference(Border.BackgroundProperty, "Surface2");
        frame.SetResourceReference(Border.CornerRadiusProperty, "Shape9");
        frame.SetResourceReference(FrameworkElement.MarginProperty,"ToolGroupGap");
        return frame;
    }
    internal static int Number(TextBox text, int min, int max)
    {
        if (!int.TryParse(text.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n < min || n > max)
            throw new InvalidDataException($"{text.ToolTip} · {min}–{max}");
        return n;
    }
    internal static string Required(string? text, string name)
    {
        string value = (text ?? "").Trim();
        if (value.Length == 0) throw new InvalidDataException(L("请填写", "Required") + " · " + name);
        return value;
    }
    internal static string ClipboardText() => AppClipboard.GetDataObject()?.GetData(DataFormats.UnicodeText) as string
        ?? throw new InvalidDataException(L("剪贴板中没有文字", "No text on the clipboard"));
}

internal sealed partial class ToolPage : StackPanel, IDisposable
{
    readonly ToolboxWindow _owner;
    readonly MainWindow _host;
    readonly List<Action> _dispose = [];
    Action<ToolInput?>? _activate;
    Action? _leave;
    CancellationTokenSource? _work;
    internal ToolboxItem Item { get; }
    Func<bool>? _draft;
    internal bool HasDraft => _draft?.Invoke() == true;
    internal bool Running => _work != null;
    internal bool Alive => !_owner.ClosedForWork && _host.CanCapture;
    internal ToolPage(ToolboxWindow owner, MainWindow host, ToolboxItem item)
    {
        _owner = owner; _host = host; Item = item;
        Margin = new Thickness(1, 0, 4, 0);
        BuildStudio(item.Id);
        BuildData(item.Id);
        BuildFiles(item.Id);
        BuildWatch(item.Id);
        BuildDesktop(item.Id);
        BuildImages(item.Id);
        BuildWriting(item.Id);
        BuildLife(item.Id);
        BuildMobile(item.Id);
        BuildSpeech(item.Id);
        if (Children.Count == 0) throw new InvalidOperationException("Unknown tool " + item.Id);
    }
    partial void BuildData(string id);
    partial void BuildFiles(string id);
    partial void BuildWatch(string id);
    partial void BuildDesktop(string id);
    partial void BuildImages(string id);
    partial void BuildWriting(string id);
    partial void BuildLife(string id);
    partial void BuildMobile(string id);
    partial void BuildSpeech(string id);

    internal bool AcceptedInput { get; private set; }
    void DeclineInput()
    {
        AcceptedInput = false;
        Say(Loc.Get("Cancel"));
    }
    internal void OnEnter(ToolInput? input)
    {
        AcceptedInput = true;
        _activate?.Invoke(input);
    }
    internal void OnLeave() => _leave?.Invoke();
    internal void Cancel() => _work?.Cancel();
    public void Dispose()
    {
        Cancel();
        foreach (var fn in _dispose)
            try { fn(); } catch (Exception ex) { AppLog.Warn("Tools.Close", "Could not release resource.", ex); }
        _dispose.Clear();
    }

    void Add(params UIElement[] items)
    {
        foreach (var element in items) Children.Add(element);
    }
    void Say(string text, bool error = false)
    {
        if (ReferenceEquals(_owner.ActivePage, this) && !_owner.ClosedForWork) _owner.Report(text, error);
    }
    void Safe(Action action)
    {
        if (!Alive) return;
        try { action(); } catch (Exception ex) { _owner.Error(ex); }
    }
    Button Btn(string title, Action action, bool primary = false, string? id = null)
    {
        var button = new Button
        {
            Content = title,
            Style = ToolUi.StyleOf(primary ? "AddBtn" : "ChipBtn"),
            Padding = new Thickness(13, 7, 13, 7),
            Margin = ToolUi.Gap,
            VerticalAlignment = VerticalAlignment.Center,
            MinHeight = 32
        };
        if (id != null) AutomationProperties.SetAutomationId(button, id);
        button.SetResourceReference(MarginProperty,"ToolControlGap");
        button.Click += (_, _) => Safe(action);
        return button;
    }
    Button AsyncBtn(string title, Func<Task> action, bool primary = false, string? id = null)
    {
        var button = Btn(title, () => { }, primary, id);
        button.Click += async (_, _) =>
        {
            if (!Alive || !button.IsEnabled) return;
            button.IsEnabled = false;
            try { await action(); }
            catch (Exception ex) { _owner.Error(ex); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }
    async Task Run(Func<CancellationToken, Task> action)
    {
        if (_work != null || !Alive) return;
        using var cts = _work = new CancellationTokenSource();
        _owner.Busy(true);
        Say(Loc.Get("Kit.Try"));
        try { await action(cts.Token); }
        catch (Exception ex) { _owner.Error(ex); }
        finally { _work = null; _owner.Busy(false); }
    }
    Button WorkBtn(string title, Func<CancellationToken, Task> action, bool primary = false, string? id = null)
    {
        // Run disables the page. Preserve any validation state changed by the operation.
        var button=Btn(title,()=>{},primary,id);
        button.Click+=async (_,_)=>{if(button.IsEnabled)await Run(action);};
        return button;
    }
    void Go(string key, ToolInput? data = null) => _owner.Open(key, data);
    void RevealResult(FrameworkElement item, double below = 0)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (!Alive || !item.IsVisible || _owner.ActivePage != this) return;
            var viewport = _owner.Viewport;
            if (viewport.ViewportHeight <= 0 || viewport.ScrollableHeight<=0) return;
            double top = item.TranslatePoint(new Point(0,0),viewport).Y;
            double full = Math.Min(viewport.ViewportHeight, item.ActualHeight+below+4);
            if(top<0 || top+full>viewport.ViewportHeight)
                viewport.ScrollToVerticalOffset(Math.Max(0,viewport.VerticalOffset+top-Math.Max(0,viewport.ViewportHeight-full)));
        },global::System.Windows.Threading.DispatcherPriority.ContextIdle);
    }
    void Copy(string text)
    {
        AppClipboard.SetText(ToolUi.Required(text, ToolUi.L("可复制内容", "Content to copy")));
        Say(Loc.Get("Kit.Copy"));
    }
    string[] PickMany(string filter = "All files|*.*", bool multi = true)
    {
        var dlg = new OpenFileDialog { Filter = filter, Multiselect = multi, CheckFileExists = true };
        return dlg.ShowDialog(_owner) == true ? dlg.FileNames : [];
    }
    string? Folder(string? initial = null)
    {
        var dlg = new OpenFolderDialog();
        if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial)) dlg.InitialDirectory = initial;
        return dlg.ShowDialog(_owner) == true ? dlg.FolderName : null;
    }
    string? SavePath(string name, string filter)
    {
        var dlg = new SaveFileDialog { FileName = name, Filter = filter, AddExtension = true, OverwritePrompt = false };
        if (dlg.ShowDialog(_owner) != true) return null;
        ToolFiles.ExpectNew(dlg.FileName);
        return dlg.FileName;
    }
    void CopyToInbox(params InboxClip[] clips)
    {
        int n = new InboxSession().Add(clips);
        Say(n == 0 ? Loc.Get("Box.Duplicate") : Loc.F("Box.Added", n));
    }
    void SaveNote(string content)
    {
        if (!Alive) return;
        string source = ToolUi.Required(content, Loc.Get("NavMd"));
        string file = QuickCapture.SaveNote(source);
        Exported(file);
        Say(Loc.Get("Actions.Saved") + " · " + Path.GetFileName(file));
    }
    internal bool Confirm(string message,string? ok=null)=>Choose(message,ok,null)==1;

    // 0 cancels, 1 accepts the primary action, 2 chooses the alternative.
    internal int Choose(string message, string? ok, string? alternate)
    {
        int choice=1;
        var dialog = new ToolWindowBase
        {
            Style = ToolUi.StyleOf("ToolWindow"),
            Owner = _owner,
            Title = Item.Name,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 470,
            SizeToContent = SizeToContent.Height,
            MinHeight = 158,
            MaxHeight = 510,
            ResizeMode = ResizeMode.NoResize
        };
        var accept = Btn(ok ?? Loc.Get("Kit.Confirm"), () => dialog.DialogResult = true, true);
        var cancel = Btn(Loc.Get("Cancel"), () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        var choices=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Children={cancel}};
        if(alternate!=null)choices.Children.Add(Btn(alternate,()=>{choice=2;dialog.DialogResult=true;}));
        choices.Children.Add(accept);
        var box = ToolUi.Stack(new ScrollViewer
        {
            Content = ToolUi.Label(message, 14),
            MaxHeight = 330,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 0, 6, 17)
        },
            choices);
        box.Margin = new Thickness(20, 16, 14, 9); dialog.Content = box;
        return dialog.ShowDialog()==true && Alive?choice:0;
    }
    void OpenLocation(string path, bool reveal = false)
    {
        if (!Directory.Exists(path) && (!reveal || !File.Exists(path))) throw new InvalidDataException(Loc.Get("Box.Missing"));
        if (AppPaths.IsSandbox) { Say(path); return; }
        var psi = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
        if (reveal) psi.ArgumentList.Add("/select,");
        psi.ArgumentList.Add(Path.GetFullPath(path));
        using var p = Process.Start(psi);
    }
}

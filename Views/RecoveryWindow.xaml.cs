using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class RecoveryWindow : ToolWindowBase
{
    sealed record Row(string Kind, string Name, DateTime When, object Value)
    {
        public string Date => When.ToString("yyyy-MM-dd HH:mm");
        public override string ToString() => $"{Kind} {Name} {Date}";
    }

    readonly MainWindow _host;
    readonly SemaphoreSlim _previewSlot = new(1,1);
    readonly List<Row> _catalog = [];
    readonly List<string> _picked = [];
    bool _changingFilter, _copying;
    int _generation;
    internal string? SelectedArchive { get; private set; }
    internal SavedDraft? SelectedDraft { get; private set; }

    internal RecoveryWindow(MainWindow host)
    {
        _host = host;
        InitializeComponent();
        KindFilter.ItemsSource=new[]{ToolFiles.T("全部记录","All records"),Loc.Get("BackupLabel"),Loc.Get("Recovery.Trash"),Loc.Get("Recovery.Draft")};
        KindFilter.SelectedIndex=0;
        FilterHint.Text=ToolFiles.T("名称、类型或日期  ·  Ctrl+F","Name, type or date  ·  Ctrl+F");
        ClearFilters.Content=ToolFiles.T("清除筛选","Reset filters");
        System.Windows.Automation.AutomationProperties.SetName(Filter,FilterHint.Text);
        System.Windows.Automation.AutomationProperties.SetName(KindFilter,ToolFiles.T("恢复类型","Recovery type"));
        PreviewKeyDown+=(_,e)=>
        {
            if(e.Key==System.Windows.Input.Key.F && System.Windows.Input.Keyboard.Modifiers==System.Windows.Input.ModifierKeys.Control)
            {e.Handled=true;Filter.Focus();Filter.SelectAll();}
            else if(e.Key==System.Windows.Input.Key.Escape && Filter.IsKeyboardFocused && Filter.Text.Length>0)
            {e.Handled=true;Filter.Clear();}
        };
        Closing+=(_,e)=>{if(_copying)e.Cancel=true;};
        KeepTrash.IsChecked = AppSettings.Current.TrashRetentionDays > 0;
        Closed += (_, _) => _generation++;
        RefreshItems();
    }

    void RefreshItems()
    {
        try
        {
            Health.Text = _host.SaveStatus();
            var rows = new List<Row>();
            void AddArchive(string path, string key) =>
                rows.Add(new(Loc.Get(key), Path.GetFileName(path), File.GetLastWriteTime(path), path));
            foreach (var path in DataBackup.ListAutoBackups()) AddArchive(path, "Recovery.Auto");
            foreach (var path in DataBackup.ListSafetyBackups()) AddArchive(path, "Recovery.Safety");
            foreach (var entry in _host.DeletedTasks())
                rows.Add(new(Loc.Get("Recovery.Trash"), entry.Task.Text, entry.DeletedUtc.ToLocalTime(), entry));
            if (!_host.EditingDraft && MdDraftStore.TryLoad() is { } pending)
                rows.Add(new(Loc.Get("Recovery.Draft"), FirstLine(pending.Content),
                    new DateTime(Math.Clamp(pending.SavedAtUtcTicks, 0, DateTime.MaxValue.Ticks),
                        DateTimeKind.Utc).ToLocalTime(), new SavedDraft(Guid.Empty, pending)));
            foreach (var draft in MdDraftStore.History())
                rows.Add(new(Loc.Get("Recovery.Draft"), FirstLine(draft.Data.Content),
                    new DateTime(Math.Clamp(draft.Data.SavedAtUtcTicks, 0, DateTime.MaxValue.Ticks),
                        DateTimeKind.Utc).ToLocalTime(), draft));
            foreach(var path in _picked.Where(File.Exists))
                if(!rows.Any(r=>r.Value is string existing && existing.Equals(path,StringComparison.OrdinalIgnoreCase)))AddArchive(path,"BackupImport");
            _catalog.Clear();
            _catalog.AddRange(rows.OrderByDescending(r=>r.When));
            ApplyFilter();
        }
        catch (Exception ex) { Error(ex); }
    }

    void Filter_Changed(object sender,RoutedEventArgs e)
    {
        if(IsLoaded && !_changingFilter)ApplyFilter();
    }
    void ClearFilters_Click(object sender,RoutedEventArgs e) => ClearFiltersAndSelect(null);
    void ClearFiltersAndSelect(string? file)
    {
        _changingFilter=true;
        try { Filter.Clear();KindFilter.SelectedIndex=0; }
        finally { _changingFilter=false; }
        ApplyFilter(file);
    }
    void ApplyFilter(string? file=null)
    {
        var prior=Items.SelectedItem as Row;
        var words=Filter.Text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        FilterHint.Visibility=Filter.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        var visible=_catalog.Where(r=>(KindFilter.SelectedIndex switch
        {
            1 => r.Value is string,
            2 => r.Value is TrashEntry,
            3 => r.Value is SavedDraft,
            _ => true
        }) && words.All(w=>r.ToString().Contains(w,StringComparison.OrdinalIgnoreCase))).ToList();
        EmptyCaption.Text=_catalog.Count==0?Loc.Get("Recovery.Empty"):ToolFiles.T("没有匹配记录，请清除筛选。","No matches. Clear the filters.");
        if (file==null && visible.SequenceEqual(Items.Items.Cast<Row>())) return;
        Items.ItemsSource=visible;
        Items.SelectedItem=(file!=null ? visible.FirstOrDefault(v=>v.Value is string f && f.Equals(file,StringComparison.OrdinalIgnoreCase))
            : visible.FirstOrDefault(v=>v==prior)) ?? visible.FirstOrDefault();
        if(Items.SelectedItem!=null)Items.ScrollIntoView(Items.SelectedItem);
        else PreviewText.Clear();
    }

    static string FirstLine(string text)
    {
        int cut = text.IndexOfAny(['\n', '\r']);
        int limit=Math.Min(120, cut < 0 ? text.Length : cut);
        if(limit>0 && char.IsHighSurrogate(text[limit-1]))limit--;
        return text[..limit];
    }

    void Error(Exception ex)
    {
        AppLog.Error("Recovery", ex);
        Notice.Text = Loc.Get("Recovery.Failed");
    }

    async void Selection_Changed(object sender, SelectionChangedEventArgs e)
    {
        int generation = ++_generation;
        RestoreButton.IsEnabled = CopyButton.IsEnabled = false;
        PickParts.Visibility = Visibility.Collapsed;
        Notice.Text = "";
        PreviewText.ScrollToHome();
        if (Items.SelectedItem is not Row row) { PreviewText.Clear();return; }
        try
        {
            if (row.Value is string path)
            {
                RestoreButton.Content = Loc.Get("BackupImport");
                PreviewText.Text = Loc.Get("Recovery.Reading");
                await Task.Delay(90);
                if(generation!=_generation)return;
                await _previewSlot.WaitAsync();
                BackupPreview info;
                try
                {
                    if(generation!=_generation)return;
                    info=await Task.Run(()=>DataBackup.Preview(path));
                }
                finally { _previewSlot.Release(); }
                if (generation != _generation) return;
                var lines = new List<string>
                {
                    path, "",
                    Loc.Get(info.Verified ? "Recovery.Verified" : "Recovery.Legacy"),
                    Loc.F("Recovery.Stats", info.TaskCount, info.Attachments.Length, info.LauncherCount, info.TrashCount)
                };
                if (info.Settings) lines.Add(Loc.Get("Recovery.HasSettings"));
                if (info.Draft) lines.Add(Loc.Get("Recovery.HasDraft"));
                if (info.CaptureDraft) lines.Add(Loc.Get("Capture.HasDraft"));
                void Section(string title, string[] values)
                {
                    if (values.Length == 0) return;
                    lines.Add("");
                    lines.Add(title);
                    lines.AddRange(values.Take(200).Select(v => "• " + FirstLine(v)));
                    if (values.Length > 200) lines.Add(Loc.F("Recovery.More", values.Length - 200));
                }
                Section(Loc.Get("NavTodo"), info.Tasks);
                Section(Loc.Get("Capture.Title"), info.QuickNotes);
                Section(Loc.Get("Recovery.Files"), info.Attachments);
                PreviewText.Text = string.Join("\n", lines);
                CopyButton.IsEnabled = true;
                PickParts.Visibility = Visibility.Visible;
            }
            else if (row.Value is TrashEntry deleted)
            {
                RestoreButton.Content = Loc.Get("Recovery.RestoreTask");
                PreviewText.Text = Loc.F("Recovery.Expires", deleted.ExpiresUtc.ToLocalTime().ToString("g"))
                    + "\n\n" + string.Join("\n", TodoTrash.Walk(deleted.Task).Select(t =>
                        (t.IsDone ? "✓ " : "□ ") + t.Text + "\n" + t.Details));
            }
            else if (row.Value is SavedDraft saved)
            {
                RestoreButton.Content = Loc.Get("Recovery.RestoreDraft");
                PreviewText.Text = (saved.Data.FilePath ?? Loc.Get("MdUntitled")) + "\n\n" + saved.Data.Content;
            }
            RestoreButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            if (generation != _generation) return;
            PreviewText.Text = Loc.Get("Recovery.Bad");
            Error(ex);
        }
    }

    void Retry_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            bool ok = _host.TrySaveSession();
            RefreshItems();
            if (!ok) Notice.Text = Loc.Get("Shell.SaveFailedMsg");
        }
        catch (Exception ex) { Error(ex); }
    }

    void KeepTrash_Click(object sender, RoutedEventArgs e)
    {
        var settings = AppSettings.Current;
        int previous=settings.TrashRetentionDays;
        settings.TrashRetentionDays = KeepTrash.IsChecked == true ? 7 : 0;
        if (!settings.TrySave().Success)
        {
            settings.TrashRetentionDays=previous;
            KeepTrash.IsChecked=previous>0;
            Notice.Text=Loc.Get("Shell.SaveFailedMsg");
        }
        else Notice.Text=Loc.Get("Actions.Saved");
    }

    void Pick_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "ZIP|*.zip" };
        if (picker.ShowDialog(this) != true) return;
        var file = picker.FileName;
        if(!_picked.Contains(file,StringComparer.OrdinalIgnoreCase))_picked.Add(file);
        _catalog.RemoveAll(r=>r.Value is string path && path.Equals(file,StringComparison.OrdinalIgnoreCase));
        _catalog.Insert(0,new(Loc.Get("BackupImport"),Path.GetFileName(file),File.GetLastWriteTime(file),file));
        ClearFiltersAndSelect(file);
    }

    void PickParts_Click(object sender, RoutedEventArgs e)
    {
        if (Items.SelectedItem is not Row { Value: string path } || !CopyButton.IsEnabled) return;
        var window = new RestoreItemsWindow(_host, path) { Owner = this };
        window.ShowDialog();
        if (window.Changed) RefreshItems();
    }

    void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (Items.SelectedItem is not Row row || !RestoreButton.IsEnabled) return;
        try
        {
            if (row.Value is TrashEntry entry)
            {
                if (!_host.RestoreDeletedTask(entry)) { Notice.Text = Loc.Get("Recovery.Failed"); return; }
                RefreshItems();
                return;
            }
            SelectedArchive = row.Value as string;
            SelectedDraft = row.Value as SavedDraft;
            DialogResult = true;
        }
        catch (Exception ex) { Error(ex); }
    }

    async void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_copying || !CopyButton.IsEnabled || Items.SelectedItem is not Row { Value: string source }) return;
        var picker = new SaveFileDialog { Filter = "ZIP|*.zip", FileName = Path.GetFileName(source) };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            string target=picker.FileName;
            if(string.Equals(Path.GetFullPath(source),Path.GetFullPath(target),StringComparison.OrdinalIgnoreCase))
            { Notice.Text=ToolFiles.T("请另选副本位置。","Select a different destination.");return; }
            _copying=true;
            IsEnabled=false;
            Notice.Text=Loc.Get("Recovery.Reading");
            await Task.Run(()=>{
                using var input=File.OpenRead(source);
                if(!DataBackup.ValidateBackup(source).IsValid)throw new InvalidDataException();
                AtomicFile.WriteStream(target,input);
            });
            Notice.Text = Loc.F("Recovery.SavedCopy", picker.FileName);
        }
        catch (Exception ex) { Error(ex); }
        finally { _copying=false;IsEnabled=true; }
    }

    void Raw_Click(object sender, RoutedEventArgs e)
    {
        var picker = new SaveFileDialog { Filter = "ZIP|*.zip", FileName = $"JeffBox-raw-{DateTime.Now:yyyyMMdd-HHmmss}.zip" };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            DataBackup.ExportRaw(picker.FileName);
            Notice.Text = Loc.Get("Recovery.RawHint") + "\n" + picker.FileName;
        }
        catch (Exception ex) { Error(ex); }
    }
}

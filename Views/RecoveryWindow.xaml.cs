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
    int _generation;
    internal string? SelectedArchive { get; private set; }
    internal SavedDraft? SelectedDraft { get; private set; }

    internal RecoveryWindow(MainWindow host)
    {
        _host = host;
        InitializeComponent();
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
            Items.ItemsSource = rows.OrderByDescending(r => r.When).ToList();
            if (rows.Count > 0) Items.SelectedIndex = 0;
            else PreviewText.Clear();
        }
        catch (Exception ex) { Error(ex); }
    }

    static string FirstLine(string text)
    {
        int cut = text.IndexOfAny(['\n', '\r']);
        return text[..Math.Min(120, cut < 0 ? text.Length : cut)];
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
        if (Items.SelectedItem is not Row row) return;
        try
        {
            if (row.Value is string path)
            {
                RestoreButton.Content = Loc.Get("BackupImport");
                PreviewText.Text = Loc.Get("Recovery.Reading");
                var info = await Task.Run(() => DataBackup.Preview(path));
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
        settings.TrashRetentionDays = KeepTrash.IsChecked == true ? 7 : 0;
        if (!settings.TrySave().Success) Notice.Text = Loc.Get("Shell.SaveFailedMsg");
    }

    void Pick_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "ZIP|*.zip" };
        if (picker.ShowDialog(this) != true) return;
        var file = picker.FileName;
        var list = Items.Items.Cast<Row>().ToList();
        list.Insert(0, new(Loc.Get("BackupImport"), Path.GetFileName(file), File.GetLastWriteTime(file), file));
        Items.ItemsSource = list;
        Items.SelectedIndex = 0;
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

    void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (Items.SelectedItem is not Row { Value: string source }) return;
        var picker = new SaveFileDialog { Filter = "ZIP|*.zip", FileName = Path.GetFileName(source) };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            using var input = File.OpenRead(source);
            if (!DataBackup.ValidateBackup(source).IsValid) throw new InvalidDataException();
            AtomicFile.WriteStream(picker.FileName, input);
            Notice.Text = Loc.F("Recovery.SavedCopy", picker.FileName);
        }
        catch (Exception ex) { Error(ex); }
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

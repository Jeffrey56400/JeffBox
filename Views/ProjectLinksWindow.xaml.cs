using System.IO;
using System.Windows;
using Microsoft.Win32;
using TodoApp.Models;
using TodoApp.Services;

namespace TodoApp.Views;

public partial class ProjectLinksWindow : ToolWindowBase
{
    sealed record Rule(string? Id, string Name)
    {
        public override string ToString() => Name;
    }
    sealed record Section(string Name, NoteLink? Source)
    {
        public override string ToString() => Name;
    }
    readonly LaunchWorkspace _plan;
    readonly string? _current;
    int _reading;

    internal ProjectLinksWindow(LaunchWorkspace draft, string? current)
    {
        InitializeComponent();
        _plan = draft;
        _current = current;
        Current.IsEnabled = !string.IsNullOrWhiteSpace(current);
        Pinned.IsChecked = draft.Pinned;
        var choices = new List<Rule> { new(null, Loc.Get("P.NoLink")) };
        choices.AddRange(AppSettings.Current.SmartLists.Select(s => new Rule(s.Id, s.Name)));
        if (draft.SmartListId != null && !choices.Any(r => r.Id == draft.SmartListId))
            choices.Add(new(draft.SmartListId, Loc.Get("P.Lost")));
        Lists.ItemsSource = choices;
        Lists.SelectedItem = choices.First(r => r.Id == draft.SmartListId);
        Loaded += async (_, _) => await ReadHeadingsAsync(draft.Note?.FilePath, draft.Note);
        Closed += (_, _) => _reading++;
    }

    internal static IEnumerable<NoteLink> Sections(string path, string text)
    {
        foreach (var line in NoteChecklist.SourceLines(text))
            if (!string.IsNullOrWhiteSpace(line.Heading))
                yield return NoteLink.Create(path, line.Index, line.Input);
    }

    internal async Task ReadHeadingsAsync(string? path, NoteLink? original)
    {
        var request = ++_reading;
        PathLabel.Text = path == null ? Loc.Get("P.NoDoc") : System.IO.Path.GetFileName(path);
        PathLabel.ToolTip = path;
        Notice.Text = "";
        Headings.ItemsSource = null;
        Headings.IsEnabled = false;
        Apply.IsEnabled = true;
        if (string.IsNullOrWhiteSpace(path)) return;
        Apply.IsEnabled = false;
        Notice.Text = Loc.Get("P.NoteLoad");
        try
        {
            var entries = await Task.Run(() =>
            {
                if (!MdDraftStore.IsAcceptableDraftFilePath(path)) throw new IOException();
                if (new FileInfo(path).Length > 2 * 1024 * 1024) return null;
                return Sections(path, MdFileIo.ReadSmart(path).Text).ToList();
            }).WaitAsync(TimeSpan.FromSeconds(5));
            if (request != _reading) return;
            var items = new List<Section> { new(Loc.Get("P.Whole"), new(path, 0, "")) };
            if (entries != null) foreach (var entry in entries)
                items.Add(new($"{Loc.F("P.ExtractRow", entry.Line + 1)}  ·  {entry.Quote.TrimStart('>', '#', ' ')}", entry));
            var selected = original is { Quote.Length: > 0 }
                ? items.Where(s => s.Source?.Quote == original.Quote).MinBy(s => Math.Abs((long)s.Source!.Line - original.Line))
                : items[0];
            Notice.Text = entries == null ? Loc.Get("P.LightOpen") : selected == null ? Loc.Get("P.SectionGone") : "";
            if (selected == null && original != null)
            {
                selected = new(Loc.Get("P.Lost"), original);
                items.Add(selected);
            }
            Headings.ItemsSource = items;
            Headings.SelectedItem = selected;
            Headings.IsEnabled = true;
            Apply.IsEnabled = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (request != _reading) return;
            Notice.Text = Loc.Get("P.NoteFailed");
            if (original != null)
            {
                Headings.ItemsSource = new[] { new Section(Loc.Get("P.Lost"), original) };
                Headings.SelectedIndex = 0;
                Apply.IsEnabled = true;
            }
        }
    }

    async void Choose_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "Markdown (*.md;*.markdown;*.txt)|*.md;*.markdown;*.txt", CheckFileExists = true };
        if (picker.ShowDialog(this) == true) await ReadHeadingsAsync(picker.FileName, null);
    }

    async void Current_Click(object sender, RoutedEventArgs e) => await ReadHeadingsAsync(_current, null);
    async void Unlink_Click(object sender, RoutedEventArgs e) => await ReadHeadingsAsync(null, null);
    void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (!Apply.IsEnabled) return;
        _plan.Pinned = Pinned.IsChecked == true;
        _plan.SmartListId = (Lists.SelectedItem as Rule)?.Id;
        _plan.Note = (Headings.SelectedItem as Section)?.Source;
        DialogResult = true;
    }
}

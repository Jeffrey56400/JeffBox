using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public sealed class PolishFileTests
{
    [Fact]
    public void DropKeepsDeselectedFilesOutOfTheNextBatch()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            string first = sb.PathInData("FIRST.csv"), second = sb.PathInData("second.csv");
            host.OpenDrop([first, second, first.ToLowerInvariant()]);
            var drop = host.Field<DropWindow>("_dropWindow");
            try
            {
                var list = drop.Field<ListBox>("_list");
                Assert.Equal(2, list.SelectedItems.Count);
                list.SelectedItems.Remove(list.Items[0]);
                drop.AddFiles([first, sb.PathInData("new.csv")]);
                Assert.Equal(3, drop.Count);
                Assert.Equal(2, list.SelectedItems.Count);
                Assert.False(list.SelectedItems.Contains(list.Items[0]));
                list.UnselectAll();
                drop.AddFiles([second]);
                Assert.Empty(list.SelectedItems);
            }
            finally { drop.Close(); }
        });
    }

    [Fact]
    public void RecheckingChangedSourcesClearsPreviousRowsEvenWhenParsingFails()
    {
        using var sb = new SandboxScope();
        string first = sb.PathInData("a.csv"), second = sb.PathInData("b.csv");
        File.WriteAllText(first, "id,name\nA,One");
        File.WriteAllText(second, "id,name\nA,Two");
        TestWindow.With((host, _) =>
        {
            var box = new ToolboxWindow(host) { ShowActivated = false, Opacity = 0 };
            try
            {
                box.Show(); box.Open("Tables", new ToolInput(Files: [first, second]));
                var page = box.ActivePage!;
                var controls = ToolLabels.Controls(page).ToArray();
                var compare = controls.OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "CompareTables");
                var results = controls.OfType<ListBox>().Single(b => AutomationProperties.GetName(b) is "对比结果" or "Differences");
                void Compare()
                {
                    compare.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    ActionRegressionTests.Until(() => !page.Running);
                }
                Compare();
                Assert.Single(results.Items);
                Assert.NotNull(page.Review);
                File.WriteAllText(second, "id,name\nA,\"unfinished");
                Compare();
                Assert.Empty(results.Items);
                Assert.Null(page.Review);
            }
            finally { box.Close(); }
        });
    }

    [Fact]
    public void ActivityScopeAlwaysMatchesTheVisibleOperation()
    {
        using var sb = new SandboxScope();
        var file = sb.PathInData("April.csv");
        File.WriteAllText(file, "original");
        TestWindow.With((host, _) =>
        {
            var box = new ToolboxWindow(host) { ShowActivated = false, Opacity = 0 };
            try
            {
                var entry = new StudioResult(Guid.NewGuid(), DateTime.Now, "Organize", "Batch B", [file],
                    [new FileAction(sb.PathInData("order.csv"), file, new string('a', 64), 123)]);
                var log = host.Operations;
                log.SetPersistence(true);
                log.Add(entry);
                log.Add(new(Guid.NewGuid(), DateTime.Now, "Chart", "chart.png", ["chart.png"]));
                box.Show(); box.Open("Activity");
                var controls = ToolLabels.Controls(box.ActivePage!).ToArray();
                var undo = controls.OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "UndoOperation");
                var list = controls.OfType<ListBox>().Single();
                var search = controls.OfType<TextBox>().Single(t => !t.IsReadOnly);
                Assert.False(undo.IsEnabled);
                search.Text = "order April";
                Assert.Same(entry, list.SelectedItem);
                Assert.True(undo.IsEnabled);
                search.Text = "nomatch";
                Assert.False(undo.IsEnabled);
                Assert.Empty(list.Items);
                search.Clear();
                controls.OfType<ComboBox>().Single().SelectedIndex = 1;
                Assert.Same(entry, list.SelectedItem);
                log.Forget(entry.Id);
                var restored = new StudioLog();
                restored.Load();
                Assert.Equal("Chart", Assert.Single(restored.Recent).Tool);
                Assert.Equal("original", File.ReadAllText(file));
            }
            finally { box.Close(); }
        });
    }

    [Fact]
    public void PreviewUsesOriginalEncodingAndDoesNotSplitSupplementaryCharacters()
    {
        using var sb = new SandboxScope();
        var path = sb.PathInData("encoding.txt");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        foreach (var enc in new[] { Encoding.GetEncoding(54936), MdFileIo.Utf8NoBom, MdFileIo.Utf16LeBom, MdFileIo.Utf32LeBom })
        {
            var text = new string('测', 32767) + "😃" + new string('测', 110000);
            File.WriteAllText(path, text, enc);
            var preview = FilePreview.Read(path, default);
            Assert.True(preview.IsExcerpt);
            Assert.Contains(enc.WebName, preview.Heading);
            Assert.StartsWith(text[..32767] + Environment.NewLine, preview.Text);
            Assert.DoesNotContain('\uFFFD', preview.Text);
        }
        File.WriteAllText(path, new string('亀', 40000), MdFileIo.Utf32LeBom);
        Assert.StartsWith("亀亀", FilePreview.Read(path, default).Text);
    }

    [Fact]
    public void InvalidCsvKeepsTheReadableSourceAndBinaryFilesShowOnlyProperties()
    {
        using var sb = new SandboxScope();
        string path = sb.PathInData("raw.csv");
        const string text = "A,B\n\"unfinished,2";
        File.WriteAllText(path, text);
        var preview = FilePreview.Read(path, default);
        Assert.Contains("utf-8", preview.Heading);
        Assert.Equal(text, preview.Text);
        string other = sb.PathInData("raw.txt");
        File.WriteAllBytes(other, [1, 0, 2, 3, 0]);
        Assert.False(FilePreview.Read(other, default).IsExcerpt);
    }

    [Fact]
    public void PreviewDifferencesUseDisplayOffsetsAndIgnoreNewlineEncoding()
    {
        Assert.Empty(FilePreview.Differences("a\r\nb\n", "a\nb\r"));
        const string before = "a\r\nb\r\n😃";
        const string after = "a\nbb\n😃\n";
        var changes = FilePreview.Differences(before, after);
        Assert.Equal(2, changes.Count);
        Assert.Equal(new FilePreview.LineDifference(2, 3, 1, 2, 2), changes[0]);
        Assert.Equal(new FilePreview.LineDifference(4, before.Length, 0, after.Length, 0), changes[1]);
        Assert.Single(FilePreview.Differences("", "x"));
        Assert.Empty(FilePreview.Differences("", ""));
        var prefix = new string('z', 300) + "😃";
        string a = prefix + "A", b = prefix + "B";
        var sample = FilePreview.Context(a, b, Assert.Single(FilePreview.Differences(a, b)));
        Assert.EndsWith("😃A", sample.Before);
        Assert.EndsWith("😃B", sample.After);
        Assert.StartsWith("…", sample.After);
        Assert.NotEqual(sample.Before, sample.After);
        var blank = FilePreview.Context(before, after, changes[1]);
        Assert.NotEqual(blank.Before, blank.After);
    }

    [Fact]
    public void FolderSearchIsScopedSupportsMasksAndCanCancel()
    {
        using var sb = new SandboxScope();
        var a = Directory.CreateDirectory(sb.PathInData("scope")).FullName;
        var b = Directory.CreateDirectory(Path.Combine(a, "nested")).FullName;
        File.WriteAllText(Path.Combine(a, "报价草稿.pdf"), "draft");
        File.WriteAllText(Path.Combine(a, "报价.txt"), "text");
        File.WriteAllText(Path.Combine(b, "正式报价.PDF"), "ok");
        File.WriteAllText(sb.PathInData("外部报价.pdf"), "out of scope");
        var row = Assert.Single(LocalFiles.Search(a, "报价 *.pdf -草稿", [], default));
        Assert.Equal("正式报价.PDF", row.Name);
        Assert.Equal("nested", row.Folder);
        Assert.Equal(2, row.Bytes);
        Assert.Throws<OperationCanceledException>(() => LocalFiles.Search(a, "*", [], new CancellationToken(true)));
        Assert.True(new FileMatcher("nested *.pdf -private").Matches(@"nested\quote.PDF"));
        Assert.False(new FileMatcher("-*.pdf").Matches(@"nested\quote.PDF"));
    }

    [Fact]
    public void ScansNormalizeTrailingSeparatorAndStopAtEntryBudget()
    {
        using var sb = new SandboxScope();
        var folder = Directory.CreateDirectory(sb.PathInData("growth")).FullName;
        var file = Path.Combine(folder, "data.txt");
        File.WriteAllText(file, "before");
        var before = DiskSnapshot.Scan(folder + Path.DirectorySeparatorChar, default);
        File.WriteAllText(file, "now");
        var after = DiskSnapshot.Scan(folder, default);
        Assert.Equal(-3, Assert.Single(after.Lines(before)).Delta);
        File.WriteAllText(Path.Combine(folder, "second.txt"), "two");
        Assert.Throws<InvalidDataException>(() => LocalFiles.Walk(folder, [], default, 1).ToArray());
    }

    [Fact]
    public void AnIncomingBatchNeverInheritsMoveModeAndDestination()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var box = new ToolboxWindow(host) { ShowActivated = false, Opacity = 0 };
            try
            {
                box.Show();
                box.Open("Organize", new ToolInput(Files: [Path.Combine(sb.DataDir, "a", "one.csv")]));
                var fields = ToolLabels.Controls(box.ActivePage!).ToArray();
                var move = fields.OfType<CheckBox>().Single(t => t.Content?.ToString()?.Contains("修改原件") == true || t.Content?.ToString()?.Contains("Move originals") == true);
                var path = fields.OfType<TextBox>().Single(t => AutomationProperties.GetName(t) is "副本目录" or "Output folder");
                move.IsChecked = true;
                path.Text = sb.PathInData("old");
                box.Open("Organize", new ToolInput(Files: [Path.Combine(sb.DataDir, "b", "two.csv")]));
                Assert.False(move.IsChecked);
                Assert.Equal(sb.PathInData("b"), path.Text);
            }
            finally { box.Close(); }
        });
    }

    [Fact]
    public void WatchTimesDoNotWrapAtMidnight()
    {
        Assert.Equal("24:00:00", OutputWatcher.FormatDuration(TimeSpan.FromDays(1)));
        Assert.Equal("00:00:00", OutputWatcher.FormatDuration(TimeSpan.FromMilliseconds(-4)));
        Assert.Equal("01:02:03", OutputWatcher.FormatDuration(new TimeSpan(1, 2, 3)));
    }
}

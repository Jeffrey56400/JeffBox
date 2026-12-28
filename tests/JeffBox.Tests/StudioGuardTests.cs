using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class StudioGuardTests
{
    [Fact]
    public void LanguageChangeUpdatesDefaultsWithoutOverwritingAnIdenticalUserTitle()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var lang = Loc.Lang;
            host.Call("SwitchLanguage", "zh");
            var box = new ToolboxWindow(host) { ShowActivated = false, Opacity = 0 };
            ToolPage? chart = null;
            try
            {
                box.Show();
                box.Open("Chart");
                chart = box.ActivePage!;
                var title = ToolLabels.Controls(chart).OfType<TextBox>().Single(t => t.Text == "数据对比");
                host.Call("SwitchLanguage", "en"); WpfStaHost.Pump();
                Assert.Equal("Comparison", title.Text);
                Assert.False(chart.HasDraft);
                Assert.Equal(Loc.Get("Kit.Local"), box.Status.Text);
                title.Text = "Custom title";
                title.Text = "Comparison";
                box.Open("Week");
                host.Call("SwitchLanguage", "zh"); WpfStaHost.Pump();
                var days = ToolLabels.Controls(box.ActivePage!).OfType<Button>().Where(b => Equals(b.Tag, "CalendarDay"));
                Assert.Contains(days, b => b.Content?.ToString()?.StartsWith("周") == true);
                Assert.Equal("Comparison", title.Text);
                Assert.True(chart.HasDraft);
            }
            finally
            {
                chart?.Set("_draft", null);
                box.Close();
                host.Call("SwitchLanguage", lang);
            }
        });
    }

    [Theory]
    [InlineData("AB-124-A", "AB-134-A", "2")]
    [InlineData("A🚗.png", "A🚲.png", "🚗")]
    [InlineData("e\u0301dition", "e\u0300dition", "e\u0301")]
    [InlineData("方案新版", "方案版", "新")]
    [InlineData("方案版", "方案新版", "")]
    public void FieldComparisonHighlightsWholeTextElements(string value, string other, string mark)
    {
        var (from, to) = FieldComparison.Difference(value, other);
        Assert.Equal(mark, value[from..to]);
    }

    [Fact]
    public void FirstSmallWindowAndResizeBothUseTheSingleLineTaskHeader()
    {
        using var sb = new SandboxScope();
        new AppSettings { FirstRunGuideShown = true, Language = "zh" }.Save();
        TestWindow.With((host, _) =>
        {
            host.Width = 480; host.Height = 540; host.Show(); WpfStaHost.Pump();
            Assert.Equal(Visibility.Collapsed, host.DialHost.Visibility);
            Assert.Equal(0, Grid.GetRow(host.FocusDetails));
            host.Height = 720; WpfStaHost.Pump();
            Assert.Equal(Visibility.Visible, host.DialHost.Visibility);
            Assert.Equal(1, Grid.GetRow(host.FocusDetails));
            host.Height = 540; WpfStaHost.Pump();
            Assert.Equal(Visibility.Collapsed, host.DialHost.Visibility);
            Assert.Equal(0, Grid.GetRow(host.FocusDetails));
        });
    }

    [Fact]
    public void TransferringASingleSheetCannotMixBatchesAndPreviousInputCanBeRecovered()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var w = new ToolboxWindow(host) { ShowActivated = false, Opacity = 0 };
            ToolPage? page = null;
            try
            {
                w.Show(); w.Open("Tables"); WpfStaHost.Pump();
                page = w.ActivePage!;
                var sheets = ToolLabels.Controls(page).OfType<TextBox>().Where(t => t.AcceptsReturn && !t.IsReadOnly).ToList();
                Assert.Equal(2, sheets.Count);
                sheets[0].Text = "sku\tqty\r\nA1\t42";
                sheets[1].Text = "sku\tqty\r\nA1\t46";
                Assert.True(w.HasPendingWork);
                w.Home(); w.Open("Tables");
                Assert.Contains("A1", sheets[1].Text);
                w.Open("Tables", new ToolInput("sku\tqty\r\nB1\t51", Source: "handoff"));
                Assert.Contains("B1", sheets[0].Text);
                Assert.Empty(sheets[1].Text);
                var restore = ToolLabels.Controls(page).OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "RestoreTables");
                restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Contains("42", sheets[0].Text); Assert.Contains("46", sheets[1].Text);
                Assert.True(w.HasPendingWork);
            }
            finally { page?.Set("_draft", null); w.Close(); }
        });
    }

    [Fact]
    public void ThemeLanguageAndDensityRetainDraftAndRefreshCachedPage()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var prior = Loc.Lang; var priorTheme = host.ToolSettings.Theme;
            host.Call("SwitchLanguage", "zh"); host.Call("SwitchTheme", "light");
            var w = new ToolboxWindow(host) { Opacity = 0, ShowActivated = false, Width = 495, Height = 416 };
            ToolPage? page = null;
            try
            {
                w.Show(); WpfStaHost.Pump();
                var cards = ToolLabels.Controls(w.Body).OfType<Button>().Where(b => b.Tag is string).ToArray();
                Assert.Equal(20, cards.Length);
                var icon = ToolLabels.Controls(cards[0]).OfType<TextBlock>().Single(x => x.Text == ToolCatalog.All[0].Icon);
                var initial = ((SolidColorBrush)icon.Foreground).Color;
                host.Call("SwitchTheme", "dark");
                Assert.NotEqual(initial, ((SolidColorBrush)icon.Foreground).Color);
                w.Open("Tables"); page = w.ActivePage!;
                var edit = ToolLabels.Controls(page).OfType<TextBox>().First(t => t.AcceptsReturn);
                edit.Text = "原表";
                host.Call("SwitchLanguage", "en"); WpfStaHost.Pump();
                Assert.Equal("原表", edit.Text);
                Assert.Equal("Compare tables", w.PageTitle.Text);
                Assert.Contains(ToolLabels.Controls(page).OfType<Button>(), b => b.Content as string == "Compare");
                w.Home(); w.Query.Text = "OCR";
                Assert.Same(cards[3], ToolLabels.Controls(w.Body).OfType<Button>().First(b => b.Visibility == Visibility.Visible));
            }
            finally
            {
                page?.Set("_draft", null); w.Close();
                host.Call("SwitchLanguage", prior); host.Call("SwitchTheme", priorTheme);
            }
        });
    }

    [Theory]
    [InlineData("ocr", "Pin")]
    [InlineData("SRT", "Speech")]
    [InlineData("文件 打包", "Deliver")]
    [InlineData("aa分账", "Split")]
    [InlineData("图片压缩", "Images")]
    [InlineData("biaogeduibi", "Tables")]
    [InlineData("文字识别", "Pin")]
    [InlineData("bgdb", "Tables")]
    public void BothEntrancesPreferMatchingActions(string term, string name)
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            Assert.Equal(name, ToolCatalog.Ordered(term).First().Id);
            Assert.Equal(ToolCatalog.Find(name)!.Key, host.SearchSnapshot(new()).Query("> " + term).First().Key);
        });
    }

    [Fact]
    public void SyncRetainsLeadAndGuardsEditsMadeDuringConfirmation()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var old = new LifeItem { Name = "camera", Warranty = DateTime.Today.AddDays(28) };
            Assert.True(host.SetLifeReminder(old, "warranty", old.Warranty!.Value.AddDays(-4).AddHours(9)));
            var changed = old with { Name = "lens", Warranty = old.Warranty.Value.AddDays(8) };
            var edit = Assert.Single(host.PlanReminders(old, changed));
            Assert.False(edit.Manual);
            Assert.True(edit.Different);
            Assert.Equal(changed.Warranty!.Value.AddDays(-4).AddHours(9), edit.Trigger);
            edit.Task.Text = "manual change";
            Assert.False(host.ApplyLifeSync([edit]));
            Assert.Equal("manual change", edit.Task.Text);
            var updated = host.PlanReminders(old, changed);
            Assert.True(updated.Single().Manual);
            Assert.True(host.ApplyLifeSync(updated));
            var task = Assert.Single(TodoStorage.Load());
            Assert.Equal(edit.Trigger, task.DueAt); Assert.Equal(edit.Trigger, task.LifeScheduled);
            Assert.Contains("lens", task.Text);
            Assert.False(Assert.Single(host.PlanReminders(changed, changed)).Different);
        });
    }
}

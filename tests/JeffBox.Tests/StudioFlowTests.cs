using System.IO;
using System.Windows;
using System.Windows.Controls;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class StudioFlowTests
{
    [Fact]
    public void SourceLabelsDisambiguateExportsAndRetainTheFileExtension()
    {
        var labels = ToolFiles.SourceNames([@"D:\July\Exports\report.csv", @"D:\August\Exports\report.csv",
            @"D:\August\Exports\Q4-proposal-01234567890123.xlsx", null]);
        Assert.Contains("July", labels[0]);
        Assert.Contains("August", labels[1]);
        Assert.Contains("Exports", labels[0]);
        Assert.EndsWith(".xlsx", labels[2]);
        Assert.Empty(labels[3]);
        var same = ToolFiles.SourceNames([@"D:\one\report.csv", @"D:\one\report.csv"]);
        Assert.NotEqual(same[0],same[1]);
    }

    [Fact]
    public void ReturningToAWorkflowStepPreservesItsInputsAndOldOutput()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var box = new ToolboxWindow(host) { Opacity = 0, ShowActivated = false };
            ToolPage? first = null;
            try
            {
                box.Show();
                box.BeginFlow(new StudioRecipe(Guid.NewGuid(), "Quotes", ["Tables", "Chart", "Deliver"],
                    "", "", "SKU", 1920, 80, 0, []));
                first = box.ActivePage!;
                var sheets = ToolLabels.Controls(first).OfType<TextBox>().Where(t => t.AcceptsReturn && !t.IsReadOnly).ToArray();
                sheets[0].Text = "SKU\tQty\r\nA\t42";
                sheets[1].Text = "SKU\tQty\r\nA\t46";
                box.FlowOutput([sb.PathInData("quote.csv")]);
                box.Open("Desk");
                box.Call("OpenStep", 0, false);
                Assert.Equal("Tables", box.ActivePage?.Item.Id);
                Assert.Single(box.Field<string[]>("_outputs"));
                box.Call("OpenStep", 1, false);
                Assert.Equal("Chart", box.ActivePage?.Item.Id);
                box.Call("OpenStep", 0, false);
                Assert.Same(first, box.ActivePage);
                Assert.Contains("42", sheets[0].Text);
                Assert.Contains("46", sheets[1].Text);
                Assert.True(box.HasPendingWork);
            }
            finally { first?.Set("_draft", null); box.Close(); }
        });
    }

    [Fact]
    public void DeliveryRejectsSameNamedResultsFromMultipleFolders()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var box = new ToolboxWindow(host) { Opacity = 0, ShowActivated = false };
            try
            {
                box.Show();
                var files = new[] { Path.Combine(sb.DataDir,"one","out.csv"), Path.Combine(sb.DataDir,"two","out.csv") };
                box.Open("Deliver",new ToolInput(Files:files, Source:"observed"));
                Assert.Contains(Loc.Lang == "en" ? "multiple folders" : "多个目录",box.Status.Text);
                Assert.DoesNotContain(ToolLabels.Controls(box.ActivePage!).OfType<TextBox>(),t=>t.Text.Contains(sb.DataDir));
            }
            finally { box.Close(); }
        });
    }

    [Theory]
    [InlineData("[oops")]
    [InlineData("[null]")]
    [InlineData("[{\"Id\":\"420c1d57-048c-4727-8590-33aa0bb0b220\",\"Files\":[null]}]")]
    public void UnreadableHistoryDoesNotBlockResultsOrGetOverwritten(string raw)
    {
        using var sb = new SandboxScope();
        var file = Path.Combine(Directory.CreateDirectory(sb.PathInData("journal")).FullName, "operations.json");
        File.WriteAllText(file, raw);
        var log = new StudioLog();
        log.Load();
        Assert.True(log.ReadError);
        Assert.False(log.Persistent);
        log.Add(new StudioResult(Guid.NewGuid(), DateTime.Now, "Chart", "chart", ["test.png"]));
        Assert.Single(log.Recent);
        Assert.Throws<InvalidDataException>(() => log.SetPersistence(true));
        log.Clear();
        Assert.Empty(log.Recent);
        Assert.Equal(raw, File.ReadAllText(file));
    }

    [Fact]
    public void AuxPagesOpenOnDemandAndDropIsEphemeralAndPrivate()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            host.Show(); host.OpenToolbox("Desk"); WpfStaHost.Pump();
            var window = host.Field<ToolboxWindow>("_toolbox");
            try
            {
                foreach (var id in new[] { "Desk", "Activity", "Peek", "Week", "Recipe", "Scene", "FindSetting" })
                {
                    window.Open(id); WpfStaHost.Pump();
                    Assert.Equal(id, window.ActivePage?.Item.Id);
                    Assert.False(window.HasPendingWork);
                    Assert.DoesNotContain("Exception", window.Status.Text);
                }
                var file = sb.PathInData("preview.md"); File.WriteAllText(file, "# local");
                window.Open("Peek", new ToolInput(Files: [file]));
                ActionRegressionTests.Until(() => !window.ActivePage!.Running);
                Assert.Contains(ToolLabels.Controls(window.ActivePage!).OfType<TextBox>(), f => f.Text == "# local");
                host.OpenDrop([file, file]);
                var drop = host.Field<DropWindow>("_dropWindow");
                Assert.Equal(1, drop.Count);
                host.StartPresentation(1, 0); WpfStaHost.Pump();
                Assert.False(drop.IsVisible);
                host.StopPresentation(); WpfStaHost.Pump();
                Assert.True(drop.IsVisible);
                drop.Close(); Assert.Equal(0, drop.Count);
                Assert.True(File.Exists(file));
            }
            finally { host.StopPresentation(); window.Close(); }
        });
    }

    [Fact]
    public void PersonalSearchIsOptInAndNeverIndexesAnswersOrNotes()
    {
        using var sb = new SandboxScope();
        var asset = new LifeItem { Name = "Camera", Model = "travel", Person = "Alice", Notes = "internal" };
        new LocalRecord<List<LifeItem>>("inventory", JournalContext.Default.ListLifeItem).Save([asset]);
        new LocalRecord<List<StudyCard>>("study", JournalContext.Default.ListStudyCard).Save([new(Guid.NewGuid(), "Capital?", "Nowhere", "geo", DateTime.Today)]);
        Assert.Empty(QuickSearch.PersonalTitles(new()));
        var options = new ToolPreferences { PersonalSearch = true };
        var rows = QuickSearch.PersonalTitles(options);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.DoesNotContain("internal", r.Detail); Assert.DoesNotContain("Nowhere", r.Detail); Assert.DoesNotContain("Alice", r.Detail);
        });
        var search = new QuickSearch([], new(), [], new(), tools: options);
        Assert.Contains(search.Query("travel"), r => r.PersonalId == asset.Id);
        Assert.DoesNotContain(search.Query("Nowhere"), r => r.PersonalId != null);
        Assert.DoesNotContain(search.Query("> Camera"), r => r.PersonalId != null);
        Assert.Single(QuickSearch.PersonalTitles(options with { Disabled = ["Home"] }));
    }

    [Fact]
    public void WorkHoursRespectBuffersOverlapMidnightAndFeasibility()
    {
        var day = new DateTime(2026, 12, 28);
        DateTime At(int h, int m = 0) => day.AddHours(h).AddMinutes(m);
        var rows = new List<TodoItem>{
            new(){Text="busy",PlannedStart=At(10,45),EstimatedMinutes=30},
            new(){Text="demo",PlannedStart=At(13),EstimatedMinutes=90},
            new(){Text="suitable",EstimatedMinutes=25,DueAt=At(10,40)},
            new(){Text="risk",EstimatedMinutes=30,DueAt=At(10,35)},
            new(){Text="report",EstimatedMinutes=50},new(){Text="untimed"}
        };
        var plan = CapacityPlanner.Build(rows, WorkHours.Weekdays, At(10, 10));
        Assert.True(plan.Candidates.Single(c => c.Name == "suitable").Now);
        Assert.True(plan.Candidates.Single(c => c.Name == "risk").Risk);
        Assert.Equal(At(14, 35), plan.Candidates.Single(c => c.Name == "report").Start);
        Assert.Null(plan.Candidates.Single(c => c.Name == "untimed").Start);
        Assert.Equal(30, plan.Days[0].Open[0].Minutes);
        var load = CapacityPlanner.Measure(day, day, WorkHours.Weekdays, [
            new(day.AddMinutes(-20),day.AddMinutes(30)),new(At(10),At(11)),new(At(10,30),At(11,30))]);
        Assert.Equal(30, load.Overlap); Assert.Equal(30, load.Outside); Assert.Equal(90, load.Reserved);
    }

    [Fact]
    public void WeightsRefundsAndPartialPaymentsPreserveEveryCent()
    {
        var bill = Bill.Create("food", "meal", "A", "10.01", "A*2,B");
        Assert.Equal(667, bill.Portion(0)); Assert.Equal(334, bill.Portion(1));
        var refund = Bill.Create("food", "refund", "A", "1.00", "A*2,B", 1);
        var repay = Bill.Create("food", "paid", "B", "1", "A", 2);
        var result = Settlement.Compute([bill, refund, repay]);
        Assert.Equal(901, result.Paid.Values.Sum());
        Assert.Equal(901, result.Share.Values.Sum());
        var transfer = Assert.Single(result.Transfers);
        Assert.Equal(("B", "A", 201L), transfer);
        Assert.Throws<InvalidDataException>(() => Bill.Create("b", "s", "A", "1", "A*0"));
        Assert.Throws<InvalidDataException>(() => Bill.Create("b", "s", "A", "1", "A", 2));
    }

    [Fact]
    public void DurableUndoRejectsMutationAndKeepsUnchangedCopiesRecoverable()
    {
        using var sb = new SandboxScope();
        var f = sb.PathInData("test.txt"); File.WriteAllText(f, "one");
        var when = File.GetLastWriteTimeUtc(f);
        var stale = new OrganizationPlan([f], sb.DataDir, "copy", false, false, true, FileGrouping.Flat, false);
        File.WriteAllText(f, "two"); File.SetLastWriteTimeUtc(f, when);
        Assert.Throws<IOException>(() => stale.Apply(default));
        Assert.False(File.Exists(stale.Rows[0].Destination));
        var plan = new OrganizationPlan([f], sb.DataDir, "copy", false, false, true, FileGrouping.Flat, false);
        plan.Apply(default);
        var entry = plan.Receipt();
        var logs = new StudioLog();
        logs.Add(entry);
        Assert.Empty(new LocalRecord<List<StudioResult>>("operations", JournalContext.Default.ListStudioResult).Value);
        logs.SetPersistence(true);
        var again = new StudioLog(); again.Load();
        var restored = Assert.Single(again.Recent);
        restored.Undo(default); again.MarkReversed(restored.Id);
        Assert.True(File.Exists(f)); Assert.False(File.Exists(restored.Files[0]));
        Assert.Single(Directory.GetFiles(sb.DataDir, "copy_test.txt", SearchOption.AllDirectories));
        Assert.False(again.Recent[0].CanUndo);
        Assert.True(File.Exists(again.Recent[0].Files.Single()));
        Assert.Contains("JeffBox-Undo-", again.Recent[0].Files.Single());
        var restarted = new StudioLog();
        restarted.Load();
        Assert.True(Assert.Single(restarted.Recent).Reversed);
        again.SetPersistence(false);
        var read = new StudioLog(); read.Load(); Assert.Empty(read.Recent);
    }

    [Fact]
    public void RecipesAndPreviewUseOnlyChosenLocalInputs()
    {
        using var sb = new SandboxScope();
        string one = sb.PathInData("one.csv"), two = sb.PathInData("two.csv");
        File.WriteAllText(one, "id,name\r\n001,A"); File.WriteAllText(two, "id,name\r\n002,B");
        Assert.Equal("Tables", ToolRoute.ForFiles([one, two])[0].Id);
        Assert.Contains("001", FilePreview.Read(one, default).Text);
        var recipe = new StudioRecipe(Guid.NewGuid(), "test", ["Tables", "Chart", "Deliver"], "one.csv", "two.*", "id", 1280, 88, 120, ["cost"]);
        recipe.Validate();
        Assert.Throws<InvalidDataException>(() => (recipe with { RequiredFiles = one }).Validate());
        Assert.Throws<InvalidDataException>(() => (recipe with { Steps = ["RunProgram"] }).Validate());
        var plan = DeliveryPlan.Inspect(sb.DataDir, null, true, default, recipe.Exclude);
        Assert.True(plan.Rows.Single(r => r.Name == "two.csv").Blocked);
        Assert.Empty(plan.Missing(recipe.RequiredFiles));
        Assert.Throws<InvalidDataException>(() => LocalQr.Address("http://192.168.0.1:23000/?pin=12345678"));
        Assert.Throws<InvalidDataException>(() => LocalQr.Address("http://example.org:23000/"));
    }
}

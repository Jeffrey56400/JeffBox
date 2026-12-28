using System.IO;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class PersonalToolTests
{
    [Fact]
    public void LedgerReconcilesEveryCentWithVaryingParticipants()
    {
        var a = Bill.Create("trip", "Hotel", "A", "10.00", "A,B,C");
        var b = Bill.Create("trip", "Lunch", "B", "6", "C, D");
        var result = Settlement.Compute([a, b]);
        Assert.Equal(334, result.Share["A"]);
        Assert.Equal(333, result.Share["b"]);
        Assert.Equal(633, result.Share["C"]);
        Assert.Equal(300, result.Share["D"]);
        Assert.Equal(1600, result.Paid.Values.Sum());
        var note = result.Report("trip", [a with { Memo = "airport | taxi" }, b]);
        Assert.Contains("A 3.34, B 3.33, C 3.33", note);
        Assert.Contains(@"airport \| taxi", note);
        Assert.Equal(result.Paid.Values.Sum(), result.Share.Values.Sum());
        foreach (var person in result.Paid.Keys)
        {
            long change = result.Transfers.Where(t => t.To == person).Sum(t => t.Cents) - result.Transfers.Where(t => t.From == person).Sum(t => t.Cents);
            Assert.Equal(result.Paid[person] - result.Share.GetValueOrDefault(person), change);
        }
        Assert.Throws<InvalidDataException>(() => Bill.Create("trip", "invalid", "A", "1.015", "a,b"));
        Assert.Throws<InvalidDataException>(() => Bill.Create("trip", "invalid", "A", "2", "a, A"));
    }
    [Fact]
    public void LinkedRemindersAreUpdatedInPlaceAndCanBeCompletedIndependently()
    {
        using var sb = new SandboxScope();
        var item = new LifeItem { Name = "Camera", Person = "Tester", LoanBy = DateTime.Today.AddDays(3), Warranty = DateTime.Today.AddMonths(3) };
        TestWindow.With((host, tasks) =>
        {
            Assert.Equal(2, item.Dates().Count());
            foreach (var d in item.Dates()) Assert.True(host.SetLifeReminder(item, d.Type, d.When.AddHours(9)));
            Assert.Equal(2, tasks.Count);
            Assert.True(host.SetLifeReminder(item, "loan", DateTime.Today.AddDays(1).AddHours(9)));
            Assert.Equal(2, TodoStorage.Load().Count);
            Assert.True(host.SetLifeReminder(item, "loan", null));
            Assert.False(host.FindReminder(item.Key("warranty"))!.IsDone);
            Assert.True(TodoStorage.Load().Single(t => t.LifeLink == item.Key("loan")).IsDone);
            Assert.Single((item with { Returned = DateTime.Now }).Dates());
        });
    }
    [Fact]
    public void PersonalDataRoundTripsWithLocalBackup()
    {
        using var origin = new SandboxScope();
        var file = origin.PathInData("invoice.pdf"); File.WriteAllText(file, "fixture");
        var receipt = LifeItem.Archive(file, default);
        var pic = origin.PathInData("item.png"); File.WriteAllText(pic, "photo");
        var photo = LifeItem.Archive(pic, default);
        Assert.NotEqual(photo, receipt);
        var card = new StudyCard(Guid.NewGuid(), "What", "Answer", "lesson", DateTime.Today);
        var now = new DateTime(2027, 1, 2, 14, 30, 0);
        Assert.Equal(now.AddMinutes(10), card.Rate(0, now).Due);
        Assert.Equal(now.Date.AddDays(1), card.Rate(1, now).Due);
        Assert.Equal(6, card.Rate(2, now).Rate(2, now).Days);
        new LocalRecord<List<LifeItem>>("inventory", JournalContext.Default.ListLifeItem).Save([new LifeItem { Name = "Camera", Receipt = receipt, Photo = photo }]);
        new LocalRecord<List<StudyCard>>("study", JournalContext.Default.ListStudyCard).Save([card]);
        var archive = Path.Combine(origin.TempDir, "backup.zip");
        DataBackup.Export(archive);
        using var target = new SandboxScope();
        DataBackup.Restore(archive);
        var row = Assert.Single(new LocalRecord<List<LifeItem>>("inventory", JournalContext.Default.ListLifeItem).Value);
        Assert.Equal("fixture", File.ReadAllText(LifeItem.ReceiptFile(row.Receipt!)));
        Assert.Equal("photo", File.ReadAllText(LifeItem.ReceiptFile(row.Photo!)));
        Assert.Equal(card, Assert.Single(new LocalRecord<List<StudyCard>>("study", JournalContext.Default.ListStudyCard).Value));
    }

    [Fact]
    public void ClippingUsesExplicitSourceAndNeverFetchesIt()
    {
        using var sb = new SandboxScope();
        var store = new LocalRecord<List<WebCut>>("web-clips", JournalContext.Default.ListWebCut);
        string code = "Version:1.0\r\nSourceURL:https://research.example/story?q=123\r\n<meta id=\"html\">";
        Assert.Equal("https://research.example/story?q=123", WebCut.SourceUrl(code));
        var item = WebCut.Save(store, "Story", WebCut.SourceUrl(code)!, "line one\nline two", "my notes");
        string saved = File.ReadAllText(JournalNote.FilePath(item.LeafName));
        Assert.Equal("research.example", item.Domain);
        Assert.Contains("> line two", saved);
        Assert.Contains("my notes", saved);
        Assert.Throws<InvalidDataException>(() => WebCut.Save(store, "Title", "file:///C:/notes.md", "text", ""));
        Assert.Null(WebCut.SourceUrl("SourceURL:javascript:alert(1)"));
    }

    [Fact]
    public void PersonalPagesRenderAndShareOneInventory()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var w = new ToolboxWindow(host) { ShowActivated = false, Opacity = 0 };
            try
            {
                w.Show();
                foreach (var id in new[] { "Clip", "Cards", "Home", "Warranty", "Split" })
                {
                    w.Open(id); WpfStaHost.Pump();
                    Assert.Equal(id, w.ActivePage?.Item.Id);
                }
            }
            finally { w.Close(); }
        });
    }
}

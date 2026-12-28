using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public sealed class PolishPersonalTests
{
    [Fact]
    public void AllocationAgreesWithIndependentRemainderOrderingForExpensesAndRefunds()
    {
        var rng = new Random(159);
        for (int n = 1; n <= 100; n++)
        {
            var weights = Enumerable.Range(0, n).Select(_ => rng.Next(1, 10001)).ToArray();
            var sum = weights.Sum();
            var cents = rng.NextInt64(1, 100_000_000_001);
            var row = new Bill(Guid.NewGuid(), "Book", "Item", "A", cents,
                Enumerable.Range(0, n).Select(i => "P" + i).ToArray(), DateTime.Now)
            { Weights = weights };
            var amounts = row.Portions();
            var refunds = (row with { Kind = 1 }).Portions();
            Assert.Equal(cents, amounts.Sum());
            Assert.Equal(-cents, refunds.Sum());
            var rest = cents - weights.Sum(w => cents * w / sum);
            for (int i = 0; i < n; i++)
            {
                var left = cents * weights[i] % sum;
                int rank = weights.Where((w, k) => cents * w % sum > left || cents * w % sum == left && k < i).Count();
                Assert.Equal(cents * weights[i] / sum + (rank < rest ? 1 : 0), amounts[i]);
                Assert.Equal(-amounts[i], refunds[i]);
            }
        }
    }

    [Fact]
    public void CustomTimeKeepsTheLeadWhenWarrantyChangesAcrossAYearBoundary()
    {
        using var sb = new SandboxScope();
        var first = new DateTime(2030, 1, 1);
        var alarm = ToolPage.ReminderAt(first, 3, "8:07");
        Assert.Equal(new DateTime(2029, 12, 29, 8, 7, 0), alarm);
        Assert.Equal(first.AddHours(21).AddMinutes(5), ToolPage.ReminderAt(first, 0, "21:05"));
        Assert.Throws<InvalidDataException>(() => ToolPage.ReminderAt(first, 0, "24:10"));
        Assert.Throws<InvalidDataException>(() => ToolPage.ReminderAt(DateTime.MinValue, 1, "09:30"));
        TestWindow.With((host, _) =>
        {
            var item = new LifeItem { Name = "Mixer", Warranty = first };
            Assert.True(host.SetLifeReminder(item, "warranty", alarm));
            var next = item with { Warranty = first.AddDays(20) };
            Assert.Equal(alarm.AddDays(20), Assert.Single(host.PlanReminders(item, next)).Trigger);
        });
    }

    [Fact]
    public void EditingAnExistingBillLocksItsBookAndKeepsStableIdentity()
    {
        using var sb = new SandboxScope();
        var bill = Bill.Create("A", "Lunch", "Kai", "18.00", "Kai,Jo");
        var record = new LocalRecord<List<Bill>>("ledger", JournalContext.Default.ListBill);
        record.Save([bill]);
        TestWindow.With((host, _) =>
        {
            var box = new ToolboxWindow(host) { ShowActivated = false, Opacity = 0 };
            try
            {
                box.Show(); box.Open("Split");
                var controls = ToolLabels.Controls(box.ActivePage!).ToArray();
                controls.OfType<ListBox>().Single().SelectedIndex = 0;
                var book = controls.OfType<TextBox>().Single(t => t.Text == "A");
                var enter = controls.OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "EditBill");
                enter.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(book.IsReadOnly);
                Assert.False(box.HasPendingWork);
                record.Verify();
            }
            finally { box.ActivePage?.Set("_draft", null); box.Close(); }
        });
    }

    [Fact]
    public void DeferringACardReordersOnlyThisSessionAndHidesItsAnswer()
    {
        using var sb = new SandboxScope();
        var cards = new LocalRecord<List<StudyCard>>("study", JournalContext.Default.ListStudyCard);
        cards.Save([new(Guid.NewGuid(),"Q1","Private one","tag",DateTime.Today.AddDays(-2)),
            new(Guid.NewGuid(),"Q2","Private two","tag",DateTime.Today.AddDays(-1))]);
        TestWindow.With((host, _) =>
        {
            var box = new ToolboxWindow(host) { ShowActivated = false, Opacity = 0 };
            try
            {
                box.Show(); box.Open("Cards");
                var items = ToolLabels.Controls(box.ActivePage!).ToArray();
                void Click(string id) => items.OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == id)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Click("ShowAnswer");
                Assert.Contains(items.OfType<TextBlock>(), t => t.Text == "Private one");
                Click("DeferStudy");
                Assert.DoesNotContain(items.OfType<TextBlock>(), t => t.Text.StartsWith("Private", StringComparison.Ordinal));
                Assert.Contains(items.OfType<TextBlock>(), t => t.Text == "Q2");
                cards.Verify();
            }
            finally { box.Close(); }
        });
    }
}

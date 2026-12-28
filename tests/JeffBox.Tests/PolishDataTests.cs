using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public sealed class PolishDataTests
{
    [Fact]
    public void ComparisonHonorsCompositeKeysDuplicatePositionsAndEmptyCells()
    {
        var left = TextTable.Parse("Item,Year,Qty\n01,25,0\n1,25,10\nA,25,2\nA,25,9\nD,25,8\n,25,9");
        var right = TextTable.Parse("qty,year,item,New\n1,25,01,\n8,25,1,\n1,25,A,z\n3,25,B,4");
        var changes = left.Compare(right, "item；year");
        Assert.Equal(6, changes.Count);
        Assert.Equal(2, changes.Count(c => c.Includes([], "Qty", "changed")));
        var row = Assert.Single(changes, c => c.Includes(["01", "25"], "Qty", "changed"));
        Assert.Equal(1m, row.Cells.First(c => c.Field == "Qty").Delta);
        Assert.Null(row.Cells.Single(c => c.Field == "New").Before);
        Assert.Equal("", row.Cells.Single(c => c.Field == "New").After);
        var duplicate = changes.Single(c => c.State == "duplicate");
        Assert.Equal("4, 5", duplicate.Old);
        Assert.Equal("4", duplicate.New);
        Assert.True(duplicate.Includes(["9"], null, "duplicate"));
        Assert.True(changes.Single(c => c.State == "gone").Includes(["D"], null, "diff"));
        Assert.Single(changes, c => c.State == "empty");
        Assert.Single(changes, c => c.State == "new");
    }

    [Fact]
    public void LiteralColumnNamesAndNumericSelectionAreUnambiguous()
    {
        var a = TextTable.Parse("\"Code, SKU\",\"Qty, boxes\",Balance\nA,18,-1\nB,19,");
        Assert.All(a.Compare(a, "Code, SKU"), r => Assert.Equal("same", r.State));
        Assert.DoesNotContain(a.Compare(a, "Code, SKU"), c => c.Includes([], null, "diff"));
        var x = PlotTable.From(a, "Qty, boxes");
        Assert.Single(x.Series);
        Assert.Contains("18", x.PointData(0));
        Assert.DoesNotContain("Balance", x.PointData(0));
        Assert.Throws<InvalidDataException>(() => PlotTable.From(a, "Balance,balance"));
        var balance = PlotTable.From(a, "Balance");
        Assert.Contains("-1", balance.Statistics());
        Assert.DoesNotContain("0", balance.PointData(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => balance.PointData(2));
    }

    [Fact]
    public void EveryNonDuplicateKeyIsAccountedForInBothTables()
    {
        var rng = new Random(4831);
        var left = Enumerable.Range(1, 8000).Select(i => new[] { i.ToString(), rng.Next(10).ToString() }).ToList();
        var right = left.Where((r, i) => i % 5 != 0).Select((r, i) => new[] { r[0], i % 2 == 0 ? r[1] : "X" }).Reverse().ToList();
        right.Add(["0001", "N"]);
        var a = new TextTable(["Key", "Value"], left);
        var b = new TextTable(["Key", "Value"], right);
        var result = a.Compare(b, "Key");
        Assert.Equal(8001, result.Count);
        Assert.Equal("0001", Assert.Single(result, c => c.State == "new").Key);
        Assert.Equal(1600, result.Count(c => c.State == "gone"));
        Assert.Equal(3200, result.Count(c => c.State == "same"));
        Assert.Equal(3200, result.Count(c => c.State == "changed"));
        foreach (var row in result)
        {
            if (row.LeftRow > 0) Assert.Equal(row.Key, left[row.LeftRow - 2][0]);
            if (row.RightRow > 0) Assert.Equal(row.Key, right[row.RightRow - 2][0]);
        }
        Assert.Throws<OperationCanceledException>(() => a.Compare(b, "Key", new CancellationToken(true)));
    }

    [Fact]
    public void ActionPanelUndoKeepsFileIdentityAndFailedInputsLeaveHistoryAlone()
    {
        using var scope = new SandboxScope();
        var file = scope.PathInData("photo.txt");
        File.WriteAllText(file, "local text");
        TestWindow.With((host, _) =>
        {
            var box = new ToolboxWindow(host) { ShowActivated = false, Opacity = 0 };
            try
            {
                box.Show(); box.Open("Actions", new ToolInput(Files: [file]));
                var page = box.ActivePage!;
                var source = ToolLabels.Controls(page).OfType<TextBox>().First(t => t.AcceptsReturn);
                Assert.True(source.IsReadOnly);
                box.Open("Actions", new ToolInput("second"));
                Assert.Equal("second", source.Text);
                box.Open("Actions", new ToolInput(new string('x', 1_000_001)));
                Assert.Equal("second", source.Text);
                var undo = ToolLabels.Controls(page).OfType<Button>().Single(c => AutomationProperties.GetAutomationId(c) == "UndoActionBatch");
                undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(source.IsReadOnly); Assert.Equal(file, source.Text);
                undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("second", source.Text);
                Assert.False(source.IsReadOnly);
            }
            finally { box.ActivePage?.Set("_draft", null); box.Close(); }
        });
    }
}

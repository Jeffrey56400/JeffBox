using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class ToolboxDataTests
{
    [Fact]
    public void TablesRespectColumnsOrderingRepeatedKeysAndQuotedValues()
    {
        var left = TextTable.Parse("Item,Name,Qty\r\n001,\"e,e\r\nco\",1\r\n3,\"a\"\"b\",55\r\n3,n,56\r\n002,o,1\r\n004,old,2\r\n,empty,1");
        var right = TextTable.Parse("Qty\tItem\tName\n1\t002\to\n3\t001\t\"e,e\r\nco\"\n10\t3\tQ\n1\t4\tnew");
        var changes = left.Compare(right, "Item");
        Assert.Equal("e,e\r\nco", left.Rows[0][1]);
        Assert.Equal("a\"b", left.Rows[1][1]);
        foreach (var state in new[] { "new", "gone", "changed", "duplicate", "empty", "same" }) Assert.Single(changes, c => c.State == state);
        Assert.Equal("Qty", changes.Single(c => c.State == "changed").Fields);
        Assert.Equal("001", changes.Single(c => c.State == "changed").Key);
        Assert.Equal("'=SUM(1)", TextTable.Encode("=SUM(1)", safe: true));
        Assert.Equal("' @abc", TextTable.Encode(" @abc", safe: true));
        Assert.Throws<InvalidDataException>(() => left.Compare(right, "missing"));
        Assert.Throws<InvalidDataException>(() => TextTable.Parse("id,ID\n1,2"));
        Assert.Throws<InvalidDataException>(() => TextTable.Parse("id,xxx\n1,\"bad\"a"));
        Assert.Contains("e,e", left.Markdown());
    }

    [Fact]
    public void ExcelUsesFirstVisibleSheetPreservingExplicitZeroFormat()
    {
        using var sb = new SandboxScope();
        string path = sb.PathInData("test.xlsx");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            void Put(string entry, string xml)
            {
                using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
                writer.Write(xml);
            }
            Put("xl/workbook.xml", """<workbook xmlns:r="rel"><sheets><sheet state="hidden" r:id="a"/><sheet r:id="b"/></sheets></workbook>""");
            Put("xl/_rels/workbook.xml.rels", """<Relationships><Relationship Id="b" Target="worksheets/active.xml"/></Relationships>""");
            Put("xl/sharedStrings.xml", """<sst><si><t>key</t></si><si><t>qty</t></si></sst>""");
            Put("xl/styles.xml", """<styleSheet><numFmts><numFmt numFmtId="175" formatCode="00000"/></numFmts><cellXfs><xf numFmtId="175"/></cellXfs></styleSheet>""");
            Put("xl/worksheets/active.xml", """<worksheet><sheetData><row><c t="s" r="A1"><v>0</v></c><c t="s" r="B1"><v>1</v></c></row><row><c s="0" r="A2"><v>12</v></c><c r="B2"><f>A2*3</f><v>36</v></c></row></sheetData></worksheet>""");
        }
        var table = TextTable.FromFile(path, default);
        Assert.Equal(new[] { "key", "qty" }, table.Headers);
        Assert.Equal(new[] { "00012", "36" }, Assert.Single(table.Rows));
    }

    [Fact]
    public void TenThousandRowsMatchByCompositeTextKey()
    {
        var lines = Enumerable.Range(0, 10000).Select(n => $"{n:D6},a,\"cell, {n}\"").ToArray();
        TextTable Table(IEnumerable<string> items) => TextTable.Parse("id,t,value\n" + string.Join("\n", items));
        var old = Table(lines);
        lines[327] = "000327,a,edited";
        var now = Table(lines.Reverse());
        Assert.Single(old.Compare(now, "id,t"), r => r.State == "changed");
        Assert.ThrowsAny<OperationCanceledException>(() => old.Compare(now, "id", new CancellationToken(true)));
    }

    [Fact]
    public void ToolboxLoadsDataToolsLazilyAndRendersFrozenCharts()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            host.OpenToolbox();
            WpfStaHost.Pump();
            var w = host.Field<ToolboxWindow>("_toolbox");
            Assert.Null(w.ActivePage);
            Assert.Equal(20, ToolCatalog.All.Select(t => t.Id).Distinct().Count());
            Assert.Contains(host.SearchSnapshot(new()).Query("> CSV"), r => r.Key == "Kit.ToolTables");
            try
            {
                foreach (var id in new[] { "Actions", "Tables", "Chart" })
                {
                    w.Open(id, new ToolInput("id\tqty\n01\t4\n02\t\n03\t5"));
                    Assert.Equal(id, w.ActivePage?.Item.Id);
                    Assert.NotEmpty(w.ActivePage!.Children);
                    w.Home();
                }
                var plot = PlotTable.From(TextTable.Parse("id\tqty\n01\t4\n02\t\n03\t5"), "");
                Assert.Null(plot.Series[0].Values[1]);
                Assert.True(plot.Draw("Sample", true, "").IsFrozen);
                Assert.Equal(1040, plot.Draw("Line", false, "").PixelWidth);
                Assert.Equal("https://example.com/p?k=2#part", ToolPage.CleanAddress("https://example.com/p?utm_source=mail&k=2#part"));
            }
            finally { w.Close(); }
        });
    }
}

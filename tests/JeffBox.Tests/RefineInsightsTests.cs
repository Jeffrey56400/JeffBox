using System.IO;
using System.Windows;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public sealed class RefineInsightsTests
{
    [Fact]
    public void DiskCompositionUsesTheVisibleRowsEvenWithAZeroNetDelta()
    {
        GrowthLine[] sample = [new("Docs", 40, 20, 20), new("Photos", 30, 50, 20), new("Music", 10, 10, 20)];
        var all = DiskBreakdown.Filter(sample, "", 0, 0, default);
        Assert.Equal(80, all.Size);
        Assert.Equal(20, all.Added);
        Assert.Equal(20, all.Removed);
        Assert.Equal("Docs", all.Largest!.Name);
        var filtered = DiskBreakdown.Filter(sample, "-Music", 2, 1, default);
        Assert.Equal("Photos", Assert.Single(filtered.Rows).Name);
        Assert.Equal(0, filtered.Added);
        Assert.Equal(30, filtered.Size);
        Assert.Empty(DiskBreakdown.Filter(sample, "nonexistent", 0, 2, default).Rows);
        Assert.ThrowsAny<OperationCanceledException>(() => DiskBreakdown.Filter(sample, "", 0, 0, new(true)));
    }

    [Fact]
    public void RelativeFolderFiltersAndDiskScanUseTheSameRoot()
    {
        using var sb = new SandboxScope();
        var root = Directory.CreateDirectory(sb.PathInData("LocalRoot")).FullName;
        foreach (var folder in new[] { "approved", "draft" })
        {
            string child = Directory.CreateDirectory(Path.Combine(root, folder)).FullName;
            File.WriteAllText(Path.Combine(child, "one.txt"), "1234");
            File.WriteAllText(Path.Combine(child, "two.md"), "5");
        }
        File.WriteAllText(Path.Combine(root, "one.txt"), "12");
        string dir = root + Path.DirectorySeparatorChar;
        var hit = Assert.Single(LocalFiles.Search(dir, "approved *.txt", [], default));
        Assert.Equal("approved", hit.Folder);
        Assert.Equal(2, LocalFiles.Search(dir, "-draft *.txt", [], default).Length);
        Assert.Single(LocalFiles.Search(dir, "draft/*.md", [], default));
        Assert.Single(LocalFiles.Search(dir, @"draft\*.md", [], default));
        Assert.Single(LocalFiles.Search(dir, "*/two.md -approved", [], default));
        Assert.False(new FileMatcher("draft/*.md").Matches(@"draft\more\two.md"));
        var scan = DiskSnapshot.Scan(dir, default);
        Assert.Equal(5, scan.Files);
        Assert.Equal(12, scan.Sizes.Values.Sum());
        Assert.Equal(2, scan.Sizes["."]);
        Assert.Equal(5, scan.Sizes["APPROVED"]);
    }

    [Fact]
    public void PeakAndMissingNavigationFollowTheChosenNumericSeries()
    {
        var input = TextTable.Parse("period,category,sales,empty,net\nJan,A,8,,-2\nFeb,B,8,,\nMar,A,5,,12");
        var series = PlotTable.From(input, "");
        Assert.Equal(2, series.Omitted);
        Assert.Equal(2, series.Series.Length);
        Assert.Equal(0, series.Extreme(0, true));
        Assert.Equal(2, series.Extreme(0, false));
        Assert.Equal(2, series.Extreme(1, true));
        Assert.Equal(0, series.Extreme(1, false));
        Assert.Equal(-1, series.MissingAfter(0, 0));
        Assert.Equal(1, series.MissingAfter(1, 2));
        Assert.Contains("Mar", series.Statistics());
        Assert.Throws<InvalidDataException>(() => PlotTable.From(input, "category"));
        WpfStaHost.Run(() =>
        {
            Assert.True(series.Draw("Quarter", false, "").IsFrozen);
            Assert.True(series.Draw("Quarter", true, "").IsFrozen);
        });
    }

    [Fact]
    public void PeakStatisticsIgnoreMissingAndExpiredPoints()
    {
        var data = new TrendHistory();
        data.Append(5, 100, 34);
        data.Append(1000, null, null);
        data.Append(3000, 20, double.NaN);
        data.Append(5000, 60, 38);
        var primary = data.Summary(61000, false)!.Value;
        Assert.Equal(40, primary.Average);
        Assert.Equal(60, primary.Peak);
        Assert.Equal(2, primary.Samples);
        Assert.Equal(38, data.Summary(61000, true)!.Value.Average);
        Assert.Null(data.Summary(90000, true));
        data.Append(2, 3, 4);
        Assert.Equal(1, data.Count);
    }

    [Fact]
    public void RollingComparisonCorrectlyCrossesYearsAndSelectsBothPeriods()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            var graph = new ActivityBars();
            var anchor = new DateTime(2027, 1, 4);
            var days = new List<DateTime>();
            graph.Set(anchor, day => { days.Add(day); return 1; });
            Assert.Equal(14, days.Distinct().Count());
            Assert.Equal(anchor.AddDays(-13), days.First());
            Assert.Equal(anchor, days.Last());
            Assert.Equal(0, graph.IndexAt(3, 140));
            Assert.Equal(7, graph.IndexAt(13, 140));
            Assert.Equal(13, graph.IndexAt(138, 140));
            Assert.Equal(-1, graph.IndexAt(140, 140));
            days.Clear();
            graph.Set(DateTime.MinValue, day => { days.Add(day); return 0; });
            Assert.Single(days);
        });
    }
}

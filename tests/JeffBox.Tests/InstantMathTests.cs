using TodoApp;
using TodoApp.Services;
using TodoApp.Views;
using static JeffBox.Tests.ActionRegressionTests;

namespace JeffBox.Tests;

public class InstantMathTests
{
    [Theory]
    [InlineData("129*3+46", "433")]
    [InlineData("(-7 + 3) × -2.5", "10")]
    [InlineData("1/2 + .125", "0.625")]
    [InlineData("2.5h", "150 min")]
    [InlineData("15:40+45min", "16:25")]
    [InlineData("8:02 - 1.5h", "06:32")]
    [InlineData("12:59+61s", "13:00:01")]
    [InlineData("1024MB", "1.024 GB")]
    [InlineData("1024MiB", "1 GiB")]
    [InlineData("1024MB -> MiB", "976.5625 MiB")]
    [InlineData("1h+30min to min", "90 min")]
    [InlineData("1小时+30分钟 转 分钟", "90 min")]
    [InlineData("1.5 km + 2m → m", "1502 m")]
    [InlineData("2kg/500g", "4")]
    public void BoundedEvaluation(string input, string expected)
    {
        var search = new QuickSearch([], new(), [], new());
        var result = Assert.Single(search.Query("=" + input));
        Assert.Equal(SearchKind.Math, result.Kind);
        Assert.Equal(expected, result.Key);
    }

    [Theory]
    [InlineData("1/0")]
    [InlineData("9kg+8h")]
    [InlineData("15:75+1min")]
    [InlineData("2*")]
    [InlineData("1+()")]
    [InlineData("1.1.3")]
    [InlineData("10000000000000000000000000000 * 1000")]
    [InlineData("open(file)")]
    [InlineData("1h -> kg")]
    [InlineData("(((((((((((((((((((1)))))))))))))))))))")]
    public void FailClosedWithoutTaskOrNoteFallback(string raw)
    {
        var search = new QuickSearch([], new(), [], new());
        Assert.Equal(SearchKind.MathError, Assert.Single(search.Query("=" + raw)).Kind);
        Assert.Equal(SearchKind.CreateNote, Assert.Single(search.Query("n:=" + raw)).Kind);
    }

    [Fact]
    public void CopyMathIsExplicitAndUsesClipboardBoundary()
    {
        using var sandbox = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var index = new MdFolderIndex();
            var win = new PaletteWindow(host.SearchSnapshot(index), index, host) { Opacity = 0, ShowActivated = false };
            string? text = null;
            var old = AppClipboard.WriteOverride;
            try
            {
                AppClipboard.WriteOverride = value => text = value;
                win.Show();
                win.Query.Text = "=129*3+46";
                Until(() => !win.Field<bool>("_updating") && win.Results.SelectedItem is SearchResult { Kind: SearchKind.Math });
                Assert.Null(text);
                win.Call("Accept");
                Assert.Equal("433", text);
                Assert.Null(win.Selection);
                Assert.True(win.IsVisible);
            }
            finally { AppClipboard.WriteOverride = old; win.Close(); }
        });
    }
}

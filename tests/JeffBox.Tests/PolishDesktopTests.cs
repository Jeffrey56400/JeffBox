using System.IO;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public sealed class PolishDesktopTests
{
    [Theory]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    public void TilingStaysOnTheChosenMonitorAndCoversEachPixelOnce(int count, bool stacked)
    {
        var area = new PixelRect(-1919, -128, 1919, 997);
        var screen = new MonitorDisplayInfo("screen", 1, false, area, area, 144, 144);
        var windows = Enumerable.Range(0, count).Select(i => new DesktopWindow(i + 1, i, 123, "test", "doc " + i, new(10, 5, 400, 300), true)).ToArray();
        var slots = DesktopLayout.Tile(windows, screen, stacked);
        Assert.Equal(count, slots.Count);
        Assert.Equal(area.Width * area.Height, slots.Sum(s => s.Target.Width * s.Target.Height));
        for (int i = 0; i < count; i++)
        {
            var rect = slots[i].Target;
            Assert.Equal(rect, DesktopLayout.Scale(slots[i].Spot, [screen]));
            Assert.False(slots[i].Spot.Maximized);
            Assert.Same(windows[i], slots[i].Selected);
            for (int j = 0; j < i; j++)
            {
                var other = slots[j].Target;
                Assert.True(rect.Left + rect.Width <= other.Left || other.Left + other.Width <= rect.Left ||
                    rect.Top + rect.Height <= other.Top || other.Top + other.Height <= rect.Top);
            }
        }
        Assert.Throws<InvalidDataException>(() => DesktopLayout.Tile([windows[0], windows[0]], screen, false));
    }

    [Fact]
    public void PausingAndExtendingADemoKeepsPrivacyAndDoesNotCreateMoreWindows()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            host.Show();
            host.StartPresentation(1, 0);
            var bar = host.Field<PresentationBar>("_presenter");
            try
            {
                bar.TogglePause();
                Assert.True(bar.IsPaused);
                var left = bar.Remaining;
                WpfStaHost.Pump();
                Assert.Equal(left, bar.Remaining);
                bar.Extend();
                Assert.InRange((bar.Remaining - left).TotalSeconds, 299.95, 300.05);
                Assert.True(host.Presenting);
                Assert.False(host.IsVisible);
                bar.TogglePause();
                Assert.False(bar.IsPaused);
                Assert.Same(bar, host.Field<PresentationBar>("_presenter"));
            }
            finally { bar.Close(); }
            Assert.False(host.Presenting);
        });
    }
}

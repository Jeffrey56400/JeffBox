using System.Windows;
using System.IO;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class DesktopToolsTests
{
    [Fact]
    public void PreviewUsesAUniqueWindowAndPreservesVisibleBoundsWhenDisplayIsMissing()
    {
        var monitors = new[] { new MonitorDisplayInfo("new", 1, true, new(-1920, 0, 1920, 1040), new(-1920, 0, 1920, 1080), 144, 144) };
        var spot = new WindowSpot("app", "one", "old", .95, -.2, .7, .8, false);
        var app = new DesktopWindow(1, 10, 42, "app", "one", new(4, 2, 400, 300), false);
        var layout = new LayoutPreset("layout", [spot]);
        Assert.Empty(DesktopLayout.Preview(layout, [app, app with { Handle = 2 }], monitors));
        var move = Assert.Single(DesktopLayout.Preview(layout, [app], monitors));
        Assert.Equal(0, move.Destination.Left + move.Destination.Width);
        Assert.Equal(0, move.Destination.Top);
        Assert.Equal(1344, move.Destination.Width);
        Assert.Throws<InvalidDataException>(() => DesktopLayout.Scale(spot with { Width = double.NaN }, monitors));
    }

    [Fact]
    public void ManualMappingRequiresDistinctWindowsOfTheSavedProgram()
    {
        var monitors = new[] { new MonitorDisplayInfo("m", 1, true, new(0, 0, 1200, 860), new(0, 0, 1200, 900), 96, 96) };
        var spot = new WindowSpot("editor", "document", "m", 0, 0, .5, 1, false);
        var first = new DesktopWindow(1, 10, 42, "editor", "new 1", new(0, 0, 300, 200), false);
        var second = first with { Handle = 2, Caption = "new 2" };
        var preset = new LayoutPreset("work", [spot, spot with { X = .5 }]);
        var slots = DesktopLayout.Plan(preset, [first, second], monitors);
        Assert.All(slots, s => Assert.Null(s.Move));
        DesktopLayout.Assign(slots, 0, second);
        Assert.Throws<InvalidDataException>(() => DesktopLayout.Assign(slots, 1, second));
        Assert.Throws<InvalidDataException>(() => DesktopLayout.Assign(slots, 1, first with { Program = "other" }));
        DesktopLayout.Assign(slots, 1, first);
        Assert.Equal(600, slots[1].Move!.Destination.Left);
        Assert.Equal(second, slots[0].Move!.Window);
        DesktopLayout.Assign(slots, 0, null);
        Assert.Null(slots[0].Move);
        Assert.All(DesktopLayout.Plan(preset, [first with { Caption = "document" }], monitors), s => Assert.Null(s.Move));
    }

    [Fact]
    public void PresentationHidesAndRecoversVisibleJeffBoxOnly()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            host.Show();
            host.OpenToolbox("Present");
            var w = host.Field<ToolboxWindow>("_toolbox");
            WpfStaHost.Pump();
            var pin = new ReferenceWindow("Test", "safe", null, null, default) { ShowActivated = false };
            host.AddReference(pin);
            WpfStaHost.Pump();
            Assert.True(pin.IsVisible);
            try
            {
                host.StartPresentation(10, 0); WpfStaHost.Pump();
                Assert.True(host.Presenting);
                Assert.False(w.IsVisible || host.IsVisible || pin.IsVisible);
                host.ShowFromTray();
                host.OpenToolbox("Watch");
                host.ShowSearch(true);
                WpfStaHost.Pump();
                Assert.True(host.Presenting);
                Assert.False(w.IsVisible || host.IsVisible || pin.IsVisible);
                Assert.Equal("Present", w.ActivePage?.Item.Id);
                host.StopPresentation(); WpfStaHost.Pump();
                Assert.False(host.Presenting);
                Assert.True(w.IsVisible && host.IsVisible && pin.IsVisible);
                pin.SetPass(true); Assert.True(pin.Passing); pin.SetPass(false);
                foreach (var id in new[] { "Pin", "Layout", "Present" })
                {
                    w.Open(id); Assert.Equal(id, w.ActivePage?.Item.Id);
                }
            }
            finally { host.StopPresentation(); pin.Close(); w.Close(); }
        });
    }
}

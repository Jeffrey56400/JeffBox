using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TodoApp;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class PolishTests
{
    static void PumpUntil(Func<bool> ready)
    {
        var deadline = Environment.TickCount64 + 5000;
        while (!ready() && Environment.TickCount64 < deadline)
        {
            Thread.Sleep(5);
            WpfStaHost.Pump();
        }
        WpfStaHost.Pump();
        Assert.True(ready());
    }

    [Fact]
    public void Palette_TracksSelectionAndClearsStalePreviewAfterEmptyQuery()
    {
        using var sandbox = new SandboxScope();
        TestWindow.With((_, _) =>
        {
            var index = new MdFolderIndex();
            var search = new QuickSearch([new() { Text = "paper A", Details = "need receipt" },
                new() { Text = "paper B", Details = "due Monday" }], new(), [], index);
            var w = new PaletteWindow(search, index) { Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
            try
            {
                w.Show();
                var list = (ListBox)w.FindName("Results");
                var query = (TextBox)w.FindName("Query");
                query.Text = "t:paper";
                PumpUntil(() => list.Items.Count == 3 && list.SelectedIndex == 0);
                var title = Assert.IsType<TextBlock>(w.FindName("PreviewTitle"));
                var detail = Assert.IsType<TextBlock>(w.FindName("PreviewDetail"));
                Assert.Equal("paper A", title.Text);
                Assert.Contains("receipt", detail.Text);
                Assert.Contains(title.TextEffects.Cast<TextEffect>(), effect => effect.PositionCount == 5);
                list.SelectedIndex = 1;
                PumpUntil(() => title.Text == "paper B");
                Assert.Contains("Monday", detail.Text);
                w.Width = 440;
                w.Height = 380;
                WpfStaHost.Pump();
                Assert.True(list.ActualWidth > 300);
                query.Text = "a:xyznotfound";
                PumpUntil(() => list.Items.Count == 0 && title.Text == "");
                Assert.Equal("", detail.Text);
            }
            finally { w.Close(); }
        });
    }

    [Theory]
    [InlineData("aurora")]
    [InlineData("forest")]
    [InlineData("graphite")]
    [InlineData("#a14d78")]
    public void PersonalizedAccent_PersistsAndKeepsTextReadable(string input)
    {
        using var sandbox = new SandboxScope();
        TestWindow.With((w, _) =>
        {
            w.SwitchAccentColor(input);
            Assert.Equal(input, AppSettings.Load().AccentColor, ignoreCase:true);
            foreach (var mode in new[]{ Theme.Light, Theme.Dark })
            {
                Theme.Apply(mode, input);
                Assert.True(Theme.ContrastRatio(Theme.Color("Accent"), Theme.Color("OnAccent")) >= 4.5);
            }
        });
    }

    [Fact]
    public void DisplayPreferences_StayInEffectAfterReload()
    {
        using var sandbox = new SandboxScope();
        TestWindow.With((w, _) =>
        {
            w.Call("ShowSettings");
            foreach (var name in new[] { "LowPowerToggle", "CompactTasksToggle" })
            {
                var toggle = Assert.IsAssignableFrom<System.Windows.Controls.Primitives.ToggleButton>(w.FindName(name));
                toggle.IsChecked = true;
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            w.Call("CloseSettings");
        });
        TestWindow.With((w, _) =>
        {
            w.Call("ShowSettings");
            foreach(var name in new[] { "LowPowerToggle", "CompactTasksToggle" })
                Assert.True(((System.Windows.Controls.Primitives.ToggleButton)w.FindName(name)).IsChecked);
        });
    }
}

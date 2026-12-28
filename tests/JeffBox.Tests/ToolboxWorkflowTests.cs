using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class ToolboxWorkflowTests
{
    static IEnumerable<T> Descendants<T>(DependencyObject node) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is T match) yield return match;
            foreach (var inner in Descendants<T>(child)) yield return inner;
        }
    }

    static void Click(Button btn)
    {
        Assert.True(btn.IsEnabled);
        btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WpfStaHost.Pump();
    }

    [Fact]
    public void TypeToSearchFavoriteAndHideUseTheSamePreferences()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            host.OpenToolbox();
            var box = host.Field<ToolboxWindow>("_toolbox");
            try
            {
                WpfStaHost.Pump();
                Assert.False(box.Query.IsKeyboardFocused);
                var text = new TextComposition(InputManager.Current, box, "xlsx");
                box.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, text) { RoutedEvent = TextCompositionManager.PreviewTextInputEvent });
                WpfStaHost.Pump();
                Assert.Equal("xlsx", box.Query.Text);
                var table = Descendants<Button>(box.Body).Single(b => AutomationProperties.GetAutomationId(b) == "ToolTables");
                Click(table);
                Assert.Equal("Tables", box.ActivePage?.Item.Id);
                Click(box.Favorite);
                Assert.Contains("Tables", host.ToolSettings.Toolbox.Favorites);
                box.Home(); Click(box.Manage);
                var option = Descendants<CheckBox>(box.Body).Single(b => AutomationProperties.GetName(b) == Loc.Get("Kit.ToolTables"));
                option.IsChecked = false;
                option.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                Assert.Contains("Tables", host.ToolSettings.Toolbox.Disabled);
                Assert.DoesNotContain(host.SearchSnapshot(new()).Query("> xlsx"), r => r.Key == "Kit.ToolTables");
                Click(box.Manage);
                box.Open("Tables"); Assert.Null(box.ActivePage);
            }
            finally { box.Close(); }
        });
    }

    [Fact]
    public void ExplicitPicturePasteFreezesTheChoiceAndNeverReadsLaterClipboard()
    {
        using var sb = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var previous = AppClipboard.ReadOverride;
            var bitmap = ToolRaster.Render(100, 45, d => d.DrawRectangle(Brushes.White, null, new Rect(0, 0, 100, 45)));
            int reads = 0;
            AppClipboard.ReadOverride = () => { reads++; return new DataObject(DataFormats.Bitmap, bitmap); };
            host.OpenToolbox("Actions");
            var box = host.Field<ToolboxWindow>("_toolbox");
            try
            {
                WpfStaHost.Pump();
                Assert.Equal(0, reads);
                Button Find(string title) => Descendants<Button>(box.ActivePage!).Single(btn => title == btn.Content as string);
                Click(Find(ToolFiles.T("粘贴", "Paste")));
                Assert.True(reads > 0);
                int at = reads;
                Click(Find(ToolFiles.T("实色遮挡与压缩", "Redact or resize")));
                Assert.Equal("Images", box.ActivePage?.Item.Id);
                Assert.Equal(100, Descendants<MarkSurface>(box.ActivePage!).Single().Image?.PixelWidth);
                Assert.Equal(at, reads);
            }
            finally { AppClipboard.ReadOverride = previous; box.Close(); }
        });
    }
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public sealed class PolishNavigationTests
{
    static void WithBox(Action<ToolboxWindow> check)
    {
        using var sandbox = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var lang = Loc.Lang;
            host.Call("SwitchLanguage", "zh");
            var box = new ToolboxWindow(host) { Width = 495, Height = 416, ShowActivated = false, Opacity = 0 };
            try { box.Show(); WpfStaHost.Pump(); check(box); }
            finally
            {
                box.HideFinder();
                foreach (var editor in box.Drafts.ToArray()) editor.Set("_draft", null);
                box.Close();
                host.Call("SwitchLanguage", lang);
            }
        });
    }

    static T Named<T>(ToolboxWindow box, string name) where T : FrameworkElement =>
        ToolLabels.Controls(box.ActivePage!).OfType<T>().First(c => AutomationProperties.GetName(c) == name);

    [Fact]
    public void FindLocatesACommandWithoutInvokingAndRespectsHiddenTools()
    {
        WithBox(box =>
        {
            box.Open("Tables");
            WpfStaHost.Pump();
            var compare = ToolLabels.Controls(box.ActivePage!).OfType<Button>().Single(c => AutomationProperties.GetAutomationId(c) == "CompareTables");
            int clicks = 0;
            compare.Click += (_, _) => clicks++;
            box.ShowFinder();
            box.FinderQuery.Text = "比较两表";
            Assert.Single(box.FinderRows.Items.Cast<object>());
            box.JumpToSelection();
            Assert.Equal(0, clicks);
            Assert.False(box.FinderMask.IsVisible);
            Assert.True(compare.IsEnabled);
            Assert.True(box.Persist(new ToolPreferences { Disabled = ["Images"] }));
            box.ShowFinder();
            box.FinderQuery.Text = "图片处理";
            Assert.Empty(box.FinderRows.Items.Cast<object>());
            box.FinderQuery.Text = "SRT";
            box.JumpToSelection();
            Assert.Equal("Speech", box.ActivePage!.Item.Id);
        });
    }

    [Fact]
    public void TravelRestoresThePageAndScrollWithoutReplayingInput()
    {
        WithBox(box =>
        {
            box.Open("Tables", new ToolInput(Text: "Key,Value\r\n1,A"));
            var page = box.ActivePage!;
            var sheet = ToolLabels.Controls(page).OfType<TextBox>().First(t => t.AcceptsReturn && !t.IsReadOnly);
            sheet.Text = "Key,Value\r\n2,Edited";
            box.UpdateLayout();
            box.Viewport.ScrollToEnd();
            WpfStaHost.Pump();
            double original = box.Viewport.VerticalOffset;
            Assert.True(original > 1);
            box.Open("Week");
            Assert.True(box.Travel(false));
            WpfStaHost.Pump();
            Assert.Same(page, box.ActivePage);
            Assert.Contains("Edited", sheet.Text);
            Assert.InRange(Math.Abs(original - box.Viewport.VerticalOffset), 0, 2);
            Assert.True(box.Travel(true));
            Assert.Equal("Week", box.ActivePage!.Item.Id);
            Assert.True(box.Travel(false));
            box.Open("Desk");
            Assert.False(box.Travel(true));
        });
    }

    [Fact]
    public void DraftAndTrustBoundariesSurviveNavigation()
    {
        WithBox(box =>
        {
            box.Open("Share");
            var trust = ToolLabels.Controls(box.ActivePage!).OfType<CheckBox>().Single();
            trust.IsChecked = true;
            var direction = Named<ComboBox>(box, "方向");
            direction.SelectedIndex = 2;
            Assert.False(trust.IsChecked);
            var message = Named<TextBox>(box, "文字");
            message.Text = "unsent";
            box.Open("Pin");
            Named<TextBox>(box, "参考文字").Text = "reference";
            box.Open("Scene");
            var name = Named<TextBox>(box, "现场名");
            name.Text = "Keep my selection";
            var tool = Named<ComboBox>(box, "工具");
            tool.SelectedIndex = 1;
            box.Home();
            box.Open("Chart");
            box.Open("Scene");
            Assert.Equal("Keep my selection", name.Text);
            Assert.Equal(1, tool.SelectedIndex);
            Assert.Equal(3, box.Drafts.Count());
            box.Open("Share");
            Assert.Equal("unsent", message.Text);
        });
    }

    [Fact]
    public void AllCatalogCommandsHaveHelpAndStableOrderAfterFiltering()
    {
        WithBox(box =>
        {
            Assert.All(ToolCatalog.All.Concat(ToolCatalog.More.Where(t => t.Id != "Drop")), item =>
                Assert.NotEqual(ToolCoach.Hint(null), ToolCoach.Hint(item.Id)));
            string[] favorites = ["Deliver", "Week", "Tables", "Chart", "Speech"];
            var settings = new ToolPreferences { Favorites = favorites.Where(s => s != "Week").ToList() };
            box.Persist(settings);
            var grid = box.Field<List<System.Windows.Controls.Primitives.UniformGrid>>("_grids")[0];
            var before = grid.Children.OfType<Button>().ToArray();
            foreach (var term in new[] { "OCR", "表格", "图", "SRT", "", "a", "图表", "打包", "abcxyz", "" })
            {
                box.Query.Text = term;
                var actual = grid.Children.OfType<Button>().Where(b => b.Visibility == Visibility.Visible);
                Assert.Equal(ToolCatalog.Ordered(term, settings).Select(x => x.Id), actual.Select(b => (string)b.Tag));
                Assert.All(actual, b => Assert.Contains(b, before));
            }
        });
    }
}

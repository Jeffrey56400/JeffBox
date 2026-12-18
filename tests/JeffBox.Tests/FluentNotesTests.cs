using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;
using Button = System.Windows.Controls.Button;
using Clipboard = System.Windows.Clipboard;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBox = System.Windows.Controls.TextBox;

namespace JeffBox.Tests;

public class FluentNotesTests
{
    const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;

    static object? InvokeNonPublic(object target, string name, params object?[] args)
    {
        var candidates = target.GetType()
            .GetMethods(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.Name == name)
            .ToList();
        var method = candidates.Count == 1
            ? candidates[0]
            : candidates.First(m => m.GetParameters().Length == args.Length);
        return method.Invoke(target, args);
    }

    static T GetField<T>(object target, string name) =>
        (T)target.GetType().GetField(name, PrivateInstance)!.GetValue(target)!;

    static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var sub in FindVisualChildren<T>(child)) yield return sub;
        }
    }

    sealed class NotesHost : IDisposable
    {
        public MdToolView View { get; }
        public Window Win { get; }

        public NotesHost(double width = 960, double height = 680)
        {
            Theme.EnsureRegistered();
            Theme.Apply(Theme.Light);
            View = new MdToolView { Width = width, Height = height };
            var viewport = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = View,
            };
            Win = new Window
            {
                Width = width,
                Height = height,
                Content = viewport,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                Opacity = 0,
            };
            Win.Show();
            WpfStaHost.Pump();
        }

        public void Dispose()
        {
            if (View.FindName("MoreCommandsPopup") is Popup p)
                p.IsOpen = false;
            Theme.Apply(Theme.Light);
            Win.Close();
            WpfStaHost.Pump();
        }
    }

    [Fact]
    public void CommandBar_HasAll21AccessibleButtons_AndMoreCommandsFlyoutOpensAndCloses()
    {
        using var sb = new SandboxScope();
        var prevLang = Loc.Lang;
        try
        {
            WpfStaHost.Run(() =>
            {
                using var host = new NotesHost();
                var view = host.View;

                var allButtonNames = new[]
                {
                    "NewBtn", "OpenBtn", "RecentBtn", "SaveBtn", "SaveAsBtn", "ExportBtn",
                    "SearchDocsBtn", "CleanAssetsBtn", "SplitBtn", "ModeBtn",
                    "FindPrevBtn", "FindNextBtn", "FindCloseBtn",
                    "ExternalReloadBtn", "ExternalIgnoreBtn",
                    "RefreshIndexBtn", "CloseFolderSearchBtn", "PickSearchFolderBtn",
                    "OutlineToggleBtn", "MoreCommandsBtn", "EditModeBtn",
                };

                foreach (var lang in new[] { "zh", "en" })
                {
                    Loc.SetLang(lang);
                    WpfStaHost.Pump();

                    foreach (var name in allButtonNames)
                    {
                        var btn = Assert.IsType<Button>(view.FindName(name));
                        Assert.True(btn.Focusable, $"{name} ({lang}) must be Focusable");
                        Assert.NotNull(btn.FocusVisualStyle);
                        var a11yName = AutomationProperties.GetName(btn);
                        Assert.False(string.IsNullOrWhiteSpace(a11yName), $"{name} ({lang}) must have AutomationProperties.Name");
                    }
                }

                var cmdBar = Assert.IsType<Border>(view.FindName("CommandBarBorder"));
                Assert.Equal(new Thickness(1), cmdBar.BorderThickness);

                var moreBtn = (Button)view.FindName("MoreCommandsBtn")!;
                var popup = Assert.IsType<Popup>(view.FindName("MoreCommandsPopup"));
                Assert.False(popup.IsOpen);

                // Clicking MoreCommandsBtn opens the flyout
                moreBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                Assert.True(popup.IsOpen);

                // Pressing Escape closes the flyout
                var escArgs = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(host.Win)!, 0, Key.Escape)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent,
                };
                view.RaiseEvent(escArgs);
                WpfStaHost.Pump();
                Assert.False(popup.IsOpen);

                // Re-open and click SearchDocsBtn inside flyout -> flyout closes and FolderSearchPanel opens
                moreBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                Assert.True(popup.IsOpen);

                var searchDocsBtn = (Button)view.FindName("SearchDocsBtn")!;
                searchDocsBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                Assert.False(popup.IsOpen);
                var folderPanel = (Border)view.FindName("FolderSearchPanel")!;
                Assert.Equal(Visibility.Visible, folderPanel.Visibility);
            });
        }
        finally
        {
            Loc.Init(prevLang);
        }
    }

    [Fact]
    public void SegmentedViewSwitcher_TransitionsBetweenEditSplitPreview_AndHonorsContracts()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            using var host = new NotesHost(width: 960, height: 680);
            var view = host.View;
            var editBtn = (Button)view.FindName("EditModeBtn")!;
            var splitBtn = (Button)view.FindName("SplitBtn")!;
            var modeBtn = (Button)view.FindName("ModeBtn")!;
            var editor = (TextBox)view.FindName("Editor")!;
            var preview = (ItemsControl)view.FindName("PreviewList")!;

            // Default: pure Edit mode active
            Assert.Equal(Visibility.Visible, editor.Visibility);
            Assert.Equal(Visibility.Collapsed, preview.Visibility);
            Assert.Equal(Theme.Color("OnAccent", Theme.Light), ((SolidColorBrush)editBtn.Foreground).Color);
            Assert.Equal(Theme.Color("Accent", Theme.Light), ((SolidColorBrush)editBtn.Background).Color);

            // Switch to Split mode -> SplitBtn gets Accent bg + OnAccent fg
            splitBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WpfStaHost.Pump();
            Assert.True(AppSettings.Current.MdSplit);
            Assert.Equal(Visibility.Visible, editor.Visibility);
            Assert.Equal(Visibility.Visible, preview.Visibility);
            Assert.Equal(Theme.Color("OnAccent", Theme.Light), ((SolidColorBrush)splitBtn.Foreground).Color);
            Assert.NotEqual(Theme.Color("OnAccent", Theme.Light), ((SolidColorBrush)editBtn.Foreground).Color);

            Theme.Apply(Theme.Dark);
            WpfStaHost.Pump();
            Assert.Equal(Theme.Color("OnAccent", Theme.Dark), ((SolidColorBrush)splitBtn.Foreground).Color);
            Theme.Apply(Theme.Light);
            WpfStaHost.Pump();

            // Switch to Preview mode via ModeBtn -> ModeBtn active, MdPreviewMode = true, MdSplit = false
            modeBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WpfStaHost.Pump();
            Assert.False(AppSettings.Current.MdSplit);
            Assert.True(AppSettings.Current.MdPreviewMode);
            Assert.Equal(Visibility.Collapsed, editor.Visibility);
            Assert.Equal(Visibility.Visible, preview.Visibility);
            Assert.Equal(Theme.Color("OnAccent", Theme.Light), ((SolidColorBrush)modeBtn.Foreground).Color);

            // Click EditModeBtn -> switches directly to pure Edit mode (MdSplit = false, MdPreviewMode = false)
            editBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WpfStaHost.Pump();
            Assert.False(AppSettings.Current.MdSplit);
            Assert.False(AppSettings.Current.MdPreviewMode);
            Assert.Equal(Visibility.Visible, editor.Visibility);
            Assert.Equal(Visibility.Collapsed, preview.Visibility);
            Assert.Equal(Theme.Color("OnAccent", Theme.Light), ((SolidColorBrush)editBtn.Foreground).Color);

            // Legacy contract: invoking ModeBtn_Click twice toggles Edit -> Preview -> Edit
            InvokeNonPublic(view, "ModeBtn_Click", modeBtn, new RoutedEventArgs());
            WpfStaHost.Pump();
            Assert.True(AppSettings.Current.MdPreviewMode);
            InvokeNonPublic(view, "ModeBtn_Click", modeBtn, new RoutedEventArgs());
            WpfStaHost.Pump();
            Assert.False(AppSettings.Current.MdPreviewMode);
        });
    }

    [Fact]
    public void OutlineToggleBtn_DisablesWithoutHeadings_AndTogglesOutlinePanelWhenHeadingsExist()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            using var host = new NotesHost();
            var view = host.View;
            var editor = (TextBox)view.FindName("Editor")!;
            var outlineBtn = (Button)view.FindName("OutlineToggleBtn")!;
            var outlinePanel = (Border)view.FindName("OutlinePanel")!;
            var outlineList = (StackPanel)view.FindName("OutlineList")!;

            // Empty / heading-less document: OutlineToggleBtn disabled
            editor.Text = "Plain paragraph without headings";
            WpfStaHost.Pump();
            Assert.False(outlineBtn.IsEnabled);
            Assert.Equal(Visibility.Collapsed, outlinePanel.Visibility);
            Assert.Equal(Loc.Get("Md.OutlineEmptyTip"), outlineBtn.ToolTip);

            // Document with 2 headings: OutlineToggleBtn enabled and toggles OutlinePanel open/closed
            editor.Text = "# Intro\nBody\n## Details\nMore text";
            WpfStaHost.Pump();
            Assert.True(outlineBtn.IsEnabled);
            Assert.Equal(Loc.Get("Md.OutlineToggleTip"), outlineBtn.ToolTip);

            outlineBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WpfStaHost.Pump();
            Assert.Equal(Visibility.Visible, outlinePanel.Visibility);
            Assert.Equal(2, outlineList.Children.Count);

            outlineBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WpfStaHost.Pump();
            Assert.Equal(Visibility.Collapsed, outlinePanel.Visibility);
        });
    }

    [Fact]
    public void StatusRow_ShowsDirtyDot_LiveLineCharSummary_AndFluentFindBarFocusIndicator()
    {
        using var sb = new SandboxScope();
        var notePath = sb.PathInData("status.md");
        var prevLang = Loc.Lang;
        try
        {
            Loc.Init("zh");
            WpfStaHost.Run(() =>
            {
                using var host = new NotesHost();
                var view = host.View;
                var editor = (TextBox)view.FindName("Editor")!;
                var dirtyDot = (FrameworkElement)view.FindName("DirtyDot")!;
                var summaryTb = (TextBlock)view.FindName("StatusSummaryTb")!;
                var findBar = (Border)view.FindName("FindBar")!;
                var findBox = (TextBox)view.FindName("FindBox")!;
                var findFocusBar = (Border)view.FindName("FindFocusBar")!;

                Assert.Equal(Visibility.Collapsed, dirtyDot.Visibility);
                Assert.Equal(Visibility.Visible, summaryTb.Visibility);
                Assert.Equal(Loc.F("Md.StatusSummaryFmt", 1, 0), summaryTb.Text);

                editor.Text = "第一行\r\nHello";
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Visible, dirtyDot.Visibility);
                Assert.Equal(Loc.F("Md.StatusSummaryFmt", 2, 8), summaryTb.Text);

                Loc.SetLang("en");
                WpfStaHost.Pump();
                Assert.Equal("2 lines · 8 chars", summaryTb.Text);

                // Saving clears DirtyDot
                Assert.True((bool)InvokeNonPublic(view, "WriteTo", notePath)!);
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Collapsed, dirtyDot.Visibility);

                // Ctrl+F FindBar hides StatusSummaryTb and lights up bottom 2px Accent indicator when FindBox focused
                InvokeNonPublic(view, "OpenFindBar");
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Visible, findBar.Visibility);
                Assert.Equal(Visibility.Collapsed, summaryTb.Visibility);
                Assert.Equal(new CornerRadius(7), findBar.CornerRadius);
                Assert.Equal(2, findFocusBar.Height);
                if (findBox.IsFocused)
                {
                    Assert.Equal(Theme.Color("Accent", Theme.Light), ((SolidColorBrush)findFocusBar.Background).Color);
                }

                InvokeNonPublic(view, "CloseFindBar");
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Collapsed, findBar.Visibility);
                Assert.Equal(Visibility.Visible, summaryTb.Visibility);
            });
        }
        finally
        {
            Loc.Init(prevLang);
        }
    }

    [Fact]
    public void PreviewReadingColumn_CentersAt820InSinglePane_AndExpandsFluidlyInSplitMode()
    {
        using var sb = new SandboxScope();
        WpfStaHost.Run(() =>
        {
            using var host = new NotesHost(width: 1900, height: 720);
            var view = host.View;
            var editor = (TextBox)view.FindName("Editor")!;
            var previewList = (ItemsControl)view.FindName("PreviewList")!;
            var splitBtn = (Button)view.FindName("SplitBtn")!;

            editor.Text = "# Wide Reader Test\n" + new string('A', 240) + "\n\nSecond paragraph for selection";

            // Single-pane preview: reading column capped at 820px
            InvokeNonPublic(view, "EnterPreviewMode");
            WpfStaHost.Pump();
            Assert.Equal(820.0, view.PreviewColumnMaxWidth);

            var c0 = Assert.IsType<ContentPresenter>(previewList.ItemContainerGenerator.ContainerFromIndex(0));
            Assert.Equal(820.0, c0.ActualWidth, 1);

            // Cross-block selection still works cleanly
            var sel = GetField<MdPreviewSelection>(view, "_selection");
            sel.SelectAll();
            Assert.Contains("Wide Reader Test", sel.GetSelectedText());
            Assert.Contains("Second paragraph for selection", sel.GetSelectedText());

            // Split mode on 1900px window (~920px preview pane > 820px): fluid full width
            splitBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WpfStaHost.Pump();
            Assert.True(double.IsPositiveInfinity(view.PreviewColumnMaxWidth));

            var cSplit = Assert.IsType<ContentPresenter>(previewList.ItemContainerGenerator.ContainerFromIndex(0));
            Assert.True(cSplit.ActualWidth > 840, $"Expected fluid width > 840 in wide split mode, got {cSplit.ActualWidth}");
        });
    }

    [Fact]
    public void MarkdownLite_CodeCardHeader_ShowsFenceLanguageOrCodeFallback_AndCopiesCleanly()
    {
        using var sb = new SandboxScope();
        const string md = "```csharp\nvar x = 42;\n```\n```\nplain snippet\n```";

        var parsed = MarkdownLite.Parse(md);
        Assert.Equal(2, parsed.Blocks.Count);
        Assert.Equal("csharp", parsed.Blocks[0].Extra);
        Assert.Equal("", parsed.Blocks[1].Extra);

        WpfStaHost.Run(() =>
        {
            using var host = new NotesHost();
            var editor = (TextBox)host.View.FindName("Editor")!;
            var previewList = (ItemsControl)host.View.FindName("PreviewList")!;
            editor.Text = md;
            InvokeNonPublic(host.View, "EnterPreviewMode");
            WpfStaHost.Pump();

            for (int idx = 0; idx < 2; idx++)
            {
                var container = (FrameworkElement)previewList.ItemContainerGenerator.ContainerFromIndex(idx)!;
                var blockHost = FindVisualChildren<MdBlockHost>(container).Single();
                var card = Assert.IsType<Border>(blockHost.Content);

                Assert.Equal(new CornerRadius(8), card.CornerRadius);
                Assert.Equal(new Thickness(1), card.BorderThickness);
                Assert.Equal(Theme.Color("Surface2", Theme.Light), ((SolidColorBrush)card.Background).Color);
                Assert.Equal(Theme.Color("Line", Theme.Light), ((SolidColorBrush)card.BorderBrush).Color);

                var header = FindVisualChildren<Border>(card)
                    .Single(b => Equals(b.Tag, MarkdownLite.CodeHeaderBarTag));
                Assert.Equal(new Thickness(12, 6, 12, 6), header.Padding);
                Assert.Equal(new Thickness(0, 0, 0, 1), header.BorderThickness);

                var langEl = FindVisualChildren<FrameworkElement>(header)
                    .Single(e => Equals(e.Tag, MarkdownLite.CodeLangLabelTag));
                var textProp = langEl.GetType().GetProperty("DisplayText", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!;
                Assert.Equal(idx == 0 ? "csharp" : "code", (string)textProp.GetValue(langEl)!);

                // Only 1 TextBlock in the code card so selection/search offsets stay unpolluted
                Assert.Single(FindVisualChildren<TextBlock>(card));
            }

            var firstCard = (Border)FindVisualChildren<MdBlockHost>(
                (FrameworkElement)previewList.ItemContainerGenerator.ContainerFromIndex(0)!).Single().Content!;
            var copyBtn = FindVisualChildren<Button>(firstCard)
                .Single(b => Equals(b.Tag, MarkdownLite.CodeCopyButtonTag));
            try
            {
                copyBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                Assert.Equal("\u2713", copyBtn.Content);
                Assert.Equal("var x = 42;", Clipboard.GetText());
            }
            finally
            {
                try { Clipboard.Clear(); } catch { }
            }
        });
    }

    [Fact]
    public void MarkdownLite_FluentQuote_TableFrame_AndH1H2Dividers_RenderAndThemeSwitchCleanly()
    {
        using var sb = new SandboxScope();
        const string md = "# Heading One\n## Heading Two\n### Heading Three\n> Fluent quote\n| Col1 | Col2 |\n| --- | --- |\n| Val1 | Val2 |";

        WpfStaHost.Run(() =>
        {
            Theme.EnsureRegistered();
            Theme.Apply(Theme.Light);
            var panel = new StackPanel();
            var win = new Window
            {
                Width = 800,
                Height = 600,
                Content = panel,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                Opacity = 0,
            };
            win.Show();
            try
            {
                MarkdownLite.Render(panel, md, _ => null);
                WpfStaHost.Pump();

                // Headings remain TextBlock instances (MdHeadingTextBlock); H1 & H2 carry 1px Line bottom rule, H3 does not
                var h1 = Assert.IsAssignableFrom<TextBlock>(panel.Children[0]);
                var h2 = Assert.IsAssignableFrom<TextBlock>(panel.Children[1]);
                var h3 = Assert.IsAssignableFrom<TextBlock>(panel.Children[2]);
                var h1Typed = Assert.IsType<MarkdownLite.MdHeadingTextBlock>(h1);
                var h2Typed = Assert.IsType<MarkdownLite.MdHeadingTextBlock>(h2);
                var h3Typed = Assert.IsType<MarkdownLite.MdHeadingTextBlock>(h3);
                Assert.True(h1Typed.HasBottomRule);
                Assert.True(h2Typed.HasBottomRule);
                Assert.False(h3Typed.HasBottomRule);
                Assert.Equal(Theme.Color("Line", Theme.Light), ((SolidColorBrush)h1Typed.BottomRuleBrush!).Color);

                // Blockquote: Surface2 fill + 3px Accent left border, CornerRadius 6, Padding 12,8
                var quote = Assert.IsType<Border>(panel.Children[3]);
                Assert.Equal(new CornerRadius(6), quote.CornerRadius);
                Assert.Equal(new Thickness(3, 0, 0, 0), quote.BorderThickness);
                Assert.Equal(new Thickness(12, 8, 12, 8), quote.Padding);
                Assert.Equal(Theme.Color("Surface2", Theme.Light), ((SolidColorBrush)quote.Background).Color);
                Assert.Equal(Theme.Color("Accent", Theme.Light), ((SolidColorBrush)quote.BorderBrush).Color);

                // Table: outer 1px Line rounded Border frame, Surface2 header cells, crisp internal dividers
                var tableFrame = Assert.IsType<Border>(panel.Children[4]);
                Assert.Equal(new CornerRadius(8), tableFrame.CornerRadius);
                Assert.Equal(new Thickness(1), tableFrame.BorderThickness);
                Assert.Equal(Theme.Color("Line", Theme.Light), ((SolidColorBrush)tableFrame.BorderBrush).Color);
                var tableGrid = Assert.IsType<Grid>(tableFrame.Child);
                Assert.Equal(4, tableGrid.Children.Count);
                var headerCell0 = Assert.IsType<Border>(tableGrid.Children[0]);
                var bodyCell0 = Assert.IsType<Border>(tableGrid.Children[2]);
                Assert.Equal(Theme.Color("Surface2", Theme.Light), ((SolidColorBrush)headerCell0.Background).Color);
                Assert.Equal(Theme.Color("Card", Theme.Light), ((SolidColorBrush)bodyCell0.Background).Color);

                // Dynamic theme switch updates heading divider, quote accent/surface, and table frame
                Theme.Apply(Theme.Dark);
                WpfStaHost.Pump();
                Assert.Equal(Theme.Color("Line", Theme.Dark), ((SolidColorBrush)h1Typed.BottomRuleBrush!).Color);
                Assert.Equal(Theme.Color("Surface2", Theme.Dark), ((SolidColorBrush)quote.Background).Color);
                Assert.Equal(Theme.Color("Accent", Theme.Dark), ((SolidColorBrush)quote.BorderBrush).Color);
                Assert.Equal(Theme.Color("Line", Theme.Dark), ((SolidColorBrush)tableFrame.BorderBrush).Color);
            }
            finally
            {
                Theme.Apply(Theme.Light);
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }
}

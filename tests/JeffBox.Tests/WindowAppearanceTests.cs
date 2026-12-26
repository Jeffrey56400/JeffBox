using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;

namespace JeffBox.Tests;

public class WindowAppearanceTests
{
    static T Part<T>(Window window, string name) where T : FrameworkElement =>
        Assert.IsAssignableFrom<T>(window.Template.FindName(name, window));

    static void Press(Window window, string name)
    {
        var button = Part<Button>(window, name);
        var peer = new ButtonAutomationPeer(button);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)!).Invoke();
        WpfStaHost.Pump();
    }

    static Window CreateDialog(string kind, MainWindow host)
    {
        var index = new MdFolderIndex();
        return kind switch
        {
            "search" => new PaletteWindow(new QuickSearch([], new(), [], index), index),
            "capture" => new CaptureWindow(host),
            "activity" => new ActivityWindow([]),
            "recovery" => new RecoveryWindow(host),
            "workspace" => new WorkspaceWindow((LaunchToolView)host.Call("EnsureLaunchView")!, null),
            "compare" => new NoteConflictWindow("test.md", "local", "file", true),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }

    [Theory]
    [InlineData("search")]
    [InlineData("capture")]
    [InlineData("activity")]
    [InlineData("recovery")]
    [InlineData("workspace")]
    [InlineData("compare")]
    public void UtilityCaption_IsThemedLocalizedDraggableAndDoesNotDuplicateSystemButtons(string kind)
    {
        using var sandbox = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            Win11Backdrop.OsBuildOverride = () => 19045;
            var initialLanguage = Loc.Lang;
            var initialTheme = Theme.RequestedMode;
            var win = CreateDialog(kind, host);
            try
            {
                win.ShowActivated = false;
                win.Opacity = 0;
                win.Width = win.MinWidth;
                win.Height = win.MinHeight;
                win.Show();
                WpfStaHost.Pump();
                var chrome = WindowChrome.GetWindowChrome(win);
                Assert.NotNull(chrome);
                Assert.False(chrome.UseAeroCaptionButtons);
                Assert.Equal(WindowChrome.GetWindowChrome(host).CaptionHeight, chrome.CaptionHeight);
                Assert.True(chrome.ResizeBorderThickness.Left > 0);
                long style = Native.GetWindowLongPtr(new WindowInteropHelper(win).Handle, Win11Backdrop.GWL_STYLE).ToInt64();
                Assert.Equal(0, style & Win11Backdrop.WS_SYSMENU);
                Assert.NotEqual(0, style & 0x40000);
                var caption = Part<FrameworkElement>(win, "ToolCaption");
                var title = Part<TextBlock>(win, "ToolTitle");
                var frame = Part<Border>(win, "ToolFrame");
                var close = Part<Button>(win, "ToolClose");
                Assert.False(WindowChrome.GetIsHitTestVisibleInChrome(caption));
                Assert.True(WindowChrome.GetIsHitTestVisibleInChrome(close));
                Assert.Equal(chrome.CaptionHeight, caption.ActualHeight);
                Assert.Same(host.FindResource("CloseBtn"), close.Style);
                Assert.Same(host.FindResource("CaptionBtn"), Part<Button>(win, "ToolMax").Style);
                Assert.Equal(new Thickness(1), frame.BorderThickness);
                Assert.True(title.ActualWidth > 20);
                string before = title.Text;
                Loc.SetLang(Loc.Lang == "en" ? "zh" : "en");
                WpfStaHost.Pump();
                Assert.NotEqual(before, title.Text);
                Assert.Equal(win.Title, title.Text);
                Assert.Equal(Loc.Get("Shell.CloseBtnName"), AutomationProperties.GetName(close));
                foreach (var mode in new[] { Theme.Dark, Theme.Light })
                {
                    Theme.Apply(mode);
                    WpfStaHost.Pump();
                    Assert.Equal(Theme.Color("ShellBg"), ((SolidColorBrush)win.Background).Color);
                    Assert.Equal(Theme.Color("TextMain"), ((SolidColorBrush)title.Foreground).Color);
                }
                Press(win, "ToolClose");
                Assert.False(win.IsVisible);
            }
            finally
            {
                Win11Backdrop.OsBuildOverride = null;
                if (win.IsVisible) win.Close();
                Loc.SetLang(initialLanguage);
                Theme.Apply(initialTheme);
            }
        });
    }

    [Fact]
    public void Palette_ChromeRespondsToPowerPolicyMinimizeAndRestore()
    {
        using var sandbox = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var initialTheme = Theme.RequestedMode;
            var win = CreateDialog("search", host);
            try
            {
                Win11Backdrop.OsBuildOverride = () => 22631;
                Win11Backdrop.TransparencyEnabledOverride = () => true;
                AppSettings.Current.LowPowerMode = true;
                win.ShowActivated = false;
                win.Opacity = 0;
                win.Show();
                WpfStaHost.Pump();
                Assert.NotNull(WindowChrome.GetWindowChrome(win));
                Assert.Equal(Theme.Color("ShellBg"), ((SolidColorBrush)win.Background).Color);
                Assert.Equal(new Thickness(1), WindowChrome.GetWindowChrome(win).GlassFrameThickness);
                Press(win, "ToolMax");
                Assert.Equal(WindowState.Maximized, win.WindowState);
                Press(win, "ToolMax");
                Assert.Equal(WindowState.Normal, win.WindowState);
                Press(win, "ToolMin");
                Assert.Equal(WindowState.Minimized, win.WindowState);
                win.WindowState = WindowState.Normal;
                AppSettings.Current.LowPowerMode = false;
                Theme.Apply(Theme.Dark);
                WpfStaHost.Pump();
                if (!SystemParameters.HighContrast)
                    Assert.Equal(new Thickness(-1), WindowChrome.GetWindowChrome(win).GlassFrameThickness);
            }
            finally
            {
                Win11Backdrop.OsBuildOverride = null;
                Win11Backdrop.TransparencyEnabledOverride = null;
                win.Close();
                Theme.Apply(initialTheme);
            }
        });
    }

    [Fact]
    public void ModernClose_RespectsUnsavedWorkspaceCancellation()
    {
        using var sandbox = new SandboxScope();
        TestWindow.With((host, _) =>
        {
            var window = CreateDialog("workspace", host);
            try
            {
                window.ShowActivated = false;
                window.Opacity = 0;
                window.Show();
                ((TextBox)window.FindName("NameBox")).Text = "unsaved";
                Press(window, "ToolClose");
                Assert.True(window.IsVisible);
                Assert.Equal("unsaved", ((TextBox)window.FindName("NameBox")).Text);
                Press(window, "ToolClose");
                Assert.False(window.IsVisible);
            }
            finally { if (window.IsVisible) window.Close(); }
        });
    }
}

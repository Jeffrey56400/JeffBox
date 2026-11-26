using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TodoApp;
using TodoApp.Services;
using TodoApp.Views;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;

namespace JeffBox.Tests;

internal static class WpfStaHost
{
    static Dispatcher? _fallbackDispatcher;
    static readonly object LockObj = new();

    static Dispatcher GetDispatcher()
    {
        lock (LockObj)
        {
            if (Application.Current != null)
                return Application.Current.Dispatcher;

            var shellEnsure = typeof(ShellTests).GetMethod(
                "EnsureWpfDispatcher",
                BindingFlags.Static | BindingFlags.NonPublic);
            if (shellEnsure != null)
                return (Dispatcher)shellEnsure.Invoke(null, null)!;

            if (_fallbackDispatcher != null)
                return _fallbackDispatcher;

            using var ready = new ManualResetEventSlim();
            Exception? initErr = null;
            var t = new Thread(() =>
            {
                try
                {
                    if (Application.Current == null)
                    {
                        TodoApp.App.SkipStartupForTests = true;
                        var app = new TodoApp.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                        app.InitializeComponent();
                        Theme.EnsureRegistered();
                    }
                    _fallbackDispatcher = Dispatcher.CurrentDispatcher;
                }
                catch (Exception ex) { initErr = ex; }
                finally { ready.Set(); }
                if (initErr == null)
                    Dispatcher.Run();
            })
            {
                IsBackground = true,
                Name = "JeffBox.Tests.WPF.STA",
            };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            ready.Wait();
            if (initErr != null)
                throw new TargetInvocationException(initErr);
            return _fallbackDispatcher!;
        }
    }

    public static void Run(Action action)
    {
        GetDispatcher().Invoke(action);
    }

    public static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}

public class HotkeyInfoTests
{
    [Theory]
    [InlineData(Key.NumPad0)]
    [InlineData(Key.NumPad9)]
    [InlineData(Key.Add)]
    [InlineData(Key.Subtract)]
    [InlineData(Key.Multiply)]
    [InlineData(Key.Divide)]
    [InlineData(Key.Decimal)]
    [InlineData(Key.Up)]
    [InlineData(Key.Down)]
    [InlineData(Key.Left)]
    [InlineData(Key.Right)]
    [InlineData(Key.Home)]
    [InlineData(Key.End)]
    [InlineData(Key.PageUp)]
    [InlineData(Key.PageDown)]
    [InlineData(Key.Insert)]
    [InlineData(Key.Delete)]
    [InlineData(Key.Back)]
    [InlineData(Key.Return)]
    [InlineData(Key.Pause)]
    [InlineData(Key.F13)]
    [InlineData(Key.F24)]
    public void FormatAndTryParse_RoundTripsExtendedKeys(Key key)
    {
        var mods = ModifierKeys.Control | ModifierKeys.Alt;
        var text = HotkeyInfo.Format(mods, key);
        Assert.False(string.IsNullOrWhiteSpace(text));

        Assert.True(HotkeyInfo.TryParse(text!, out var parsedMods, out var vk));
        Assert.Equal(HotkeyInfo.MOD_CONTROL | HotkeyInfo.MOD_ALT, parsedMods);
        Assert.Equal((uint)KeyInterop.VirtualKeyFromKey(key), vk);
    }

    [Theory]
    [InlineData("Ctrl+Shift+PageUp", Key.PageUp)]
    [InlineData("Ctrl+Alt+PgDn", Key.PageDown)]
    [InlineData("Ctrl+Alt+NumPad7", Key.NumPad7)]
    [InlineData("Ctrl+Alt+Delete", Key.Delete)]
    [InlineData("Ctrl+Alt+Return", Key.Return)]
    [InlineData("Ctrl+Alt+Backspace", Key.Back)]
    [InlineData("Ctrl+Alt+Add", Key.Add)]
    public void TryParse_AcceptsAliases(string combo, Key expectedKey)
    {
        Assert.True(HotkeyInfo.TryParse(combo, out _, out var vk));
        Assert.Equal((uint)KeyInterop.VirtualKeyFromKey(expectedKey), vk);
    }

    [Fact]
    public void Validate_BlocksReservedAndMissingModifiers()
    {
        var prevLang = Loc.Lang;
        try
        {
            Loc.Init("zh");
            Assert.False(HotkeyInfo.Validate("Ctrl+Alt+Del").Ok);
            Assert.False(HotkeyInfo.Validate("ctrl+alt+del").Ok);
            Assert.False(HotkeyInfo.Validate("Alt+F4").Ok);
            Assert.False(HotkeyInfo.Validate("Win+E").Ok);
            Assert.False(HotkeyInfo.Validate("Home").Ok);
            Assert.True(HotkeyInfo.Validate("Ctrl+Alt+Home").Ok);
            Assert.True(HotkeyInfo.Validate("Ctrl+Shift+NumAdd").Ok);
        }
        finally
        {
            Loc.Init(prevLang);
        }
    }

    [Fact]
    public void ConflictHint_HandlesRunningCheckWithoutLeakingOrThrowing()
    {
        var hint = HotkeyInfo.ConflictHint("Alt+A");
        Assert.False(string.IsNullOrWhiteSpace(hint));
    }
}

public class ControlsWpfTests
{
    static Window CreateHostWindow(out Grid root, out StackPanel host)
    {
        var win = new Window { Width = 620, Height = 680, ShowActivated = false };
        root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        host = new StackPanel();
        root.Children.Add(host);
        win.Content = root;
        Application.Current.MainWindow = win;
        win.Show();
        WpfStaHost.Pump();
        return win;
    }

    [Fact]
    public void Theme_RegistersKeysAndUpdatesSetResourceReferenceOnApply()
    {
        WpfStaHost.Run(() =>
        {
            var prevTheme = Theme.Current;
            var win = CreateHostWindow(out _, out var host);
            try
            {
                Theme.Apply(Theme.Light);
                foreach (var key in Theme.Keys)
                    Assert.True(Application.Current.Resources.Contains(key), $"Missing resource key {key}");
                Assert.True(Theme.HasBrush("HighlightBg"));

                var tb = new TextBlock();
                tb.SetResourceReference(TextBlock.ForegroundProperty, "TextBody");
                var run = new Run("highlight");
                run.SetResourceReference(TextElement.BackgroundProperty, "HighlightBg");
                tb.Inlines.Add(run);
                host.Children.Add(tb);
                WpfStaHost.Pump();

                Assert.Equal(Theme.Color("TextBody", Theme.Light), ((SolidColorBrush)tb.Foreground).Color);
                Assert.Equal(Theme.Color("HighlightBg", Theme.Light), ((SolidColorBrush)run.Background).Color);

                Theme.Apply(Theme.Dark);
                WpfStaHost.Pump();

                Assert.Equal(Theme.Color("TextBody", Theme.Dark), ((SolidColorBrush)tb.Foreground).Color);
                Assert.Equal(Theme.Color("HighlightBg", Theme.Dark), ((SolidColorBrush)run.Background).Color);
            }
            finally
            {
                Theme.Apply(prevTheme);
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public void DateField_ClearTriggersEvents_AndYearMonthGridJumps()
    {
        WpfStaHost.Run(() =>
        {
            var prevLang = Loc.Lang;
            Loc.Init("zh");
            var win = CreateHostWindow(out _, out var host);
            try
            {
                var df = new DateField();
                host.Children.Add(df);
                WpfStaHost.Pump();

                int picked = 0;
                var committed = new List<DateTime?>();
                df.DatePicked += () => picked++;
                df.DateCommitted += d => committed.Add(d);

                df.SelectedDate = new DateTime(2026, 11, 26);
                WpfStaHost.Pump();
                Assert.Equal(0, picked);

                df.SelectedDate = null;
                WpfStaHost.Pump();
                Assert.Equal(1, picked);
                Assert.Single(committed);
                Assert.Null(committed[0]);

                df.Clear();
                WpfStaHost.Pump();
                Assert.Equal(2, picked);
                Assert.Equal(2, committed.Count);
                Assert.Null(committed[1]);

                var fieldBtn = (Button)df.FindName("Field");
                fieldBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();

                var titleBtn = (Button)df.FindName("TitleBtn");
                var jumpGrid = (UniformGrid)df.FindName("JumpGrid");
                var nextBtn = (Button)df.FindName("NextBtn");
                var daysGrid = (UniformGrid)df.FindName("Days");

                titleBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Visible, jumpGrid.Visibility);
                Assert.Equal(12, jumpGrid.Children.Count);

                titleBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                Assert.Equal(9, jumpGrid.Children.Count);
                Assert.Equal(3, jumpGrid.Columns);

                var y0 = int.Parse(((Button)jumpGrid.Children[0]).Content.ToString()!);
                nextBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                Assert.Equal(y0 + 9, int.Parse(((Button)jumpGrid.Children[0]).Content.ToString()!));

                var yearBtn = (Button)jumpGrid.Children[4];
                var targetYear = int.Parse(yearBtn.Content.ToString()!);
                yearBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                Assert.Equal(12, jumpGrid.Children.Count);

                ((Button)jumpGrid.Children[4]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();
                Assert.Equal(Visibility.Visible, daysGrid.Visibility);

                var day15 = daysGrid.Children.OfType<Button>().First(b => b.Content?.ToString() == "15");
                day15.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WpfStaHost.Pump();

                Assert.Equal(new DateTime(targetYear, 5, 15), df.SelectedDate);
                Assert.Equal(3, picked);
                Assert.Equal(new DateTime(targetYear, 5, 15), committed[^1]);
            }
            finally
            {
                Loc.Init(prevLang);
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public void ThemeDialog_QueuesConcurrentDialogs_HandlesEscape_AndReopensWithout150msDelay()
    {
        WpfStaHost.Run(() =>
        {
            var win = CreateHostWindow(out _, out _);
            try
            {
                Assert.False(ThemeDialog.IsOpen);
                Assert.False(ThemeDialog.TryHandleEscape());

                var t1 = ThemeDialog.ConfirmAsync("Confirm");
                var t2 = ThemeDialog.AlertAsync("Title", "Body");
                var t3 = ThemeDialog.PromptAsync("Prompt", "Input", "abc");
                WpfStaHost.Pump();

                Assert.True(ThemeDialog.IsOpen);
                Assert.False(t1.IsCompleted);
                Assert.False(t2.IsCompleted);
                Assert.False(t3.IsCompleted);

                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();
                Assert.True(t1.IsCompletedSuccessfully);
                Assert.False(t1.Result);
                Assert.True(ThemeDialog.IsOpen);
                Assert.False(t2.IsCompleted);

                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();
                Assert.True(t2.IsCompletedSuccessfully);
                Assert.True(ThemeDialog.IsOpen);
                Assert.False(t3.IsCompleted);

                Assert.True(ThemeDialog.TryHandleEscape());
                Assert.False(ThemeDialog.IsOpen);
                WpfStaHost.Pump();
                Assert.True(t3.IsCompletedSuccessfully);
                Assert.Null(t3.Result);

                var t4 = ThemeDialog.AlertAsync("Immediate", "No 150ms block");
                Assert.True(ThemeDialog.IsOpen);
                WpfStaHost.Pump();
                Assert.False(t4.IsCompleted);
                Assert.True(ThemeDialog.TryHandleEscape());
                WpfStaHost.Pump();
                Assert.True(t4.IsCompletedSuccessfully);
            }
            finally
            {
                while (ThemeDialog.TryHandleEscape()) { }
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }

    [Fact]
    public void HotkeyBox_RefreshesTooltip_FiltersModifiersAndRepeats_AndUninstallsHook()
    {
        WpfStaHost.Run(() =>
        {
            var prevLang = Loc.Lang;
            var win = CreateHostWindow(out _, out var host);
            try
            {
                Loc.Init("zh");
                var hb = new HotkeyBox { LabelKey = "HotkeyMainLabel" };
                host.Children.Add(hb);
                WpfStaHost.Pump();

                var lbl = (TextBlock)hb.FindName("LabelText");
                var zhTip = lbl.ToolTip as string;
                Assert.False(string.IsNullOrWhiteSpace(zhTip));

                Loc.Init("en");
                hb.RefreshLocale();
                var enTip = lbl.ToolTip as string;
                Assert.False(string.IsNullOrWhiteSpace(enTip));
                Assert.NotEqual(zhTip, enTip);

                var llHookField = typeof(HotkeyBox).GetField("_llHook", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var installHook = typeof(HotkeyBox).GetMethod("InstallHook", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var hookProc = typeof(HotkeyBox).GetMethod("HookProc", BindingFlags.NonPublic | BindingFlags.Instance)!;

                int swallowChecks = 0;
                hb.ShouldSwallow = _ => { swallowChecks++; return true; };

                installHook.Invoke(hb, null);
                Assert.NotEqual(IntPtr.Zero, (IntPtr)llHookField.GetValue(hb)!);

                IntPtr kbdMem = Marshal.AllocHGlobal(24);
                try
                {
                    Marshal.WriteInt32(kbdMem, 0xA2); // VK_LCONTROL
                    for (int i = 0; i < 3; i++)
                        hookProc.Invoke(hb, [0, (IntPtr)0x100, kbdMem]);
                    WpfStaHost.Pump();
                    Assert.Equal(0, swallowChecks);

                    Marshal.WriteInt32(kbdMem, 0x24); // VK_HOME
                    for (int i = 0; i < 4; i++)
                    {
                        var r = (IntPtr)hookProc.Invoke(hb, [0, (IntPtr)0x100, kbdMem])!;
                        Assert.Equal((IntPtr)1, r);
                    }
                    WpfStaHost.Pump();
                    Assert.Equal(1, swallowChecks);

                    hookProc.Invoke(hb, [0, (IntPtr)0x101, kbdMem]); // WM_KEYUP
                    hookProc.Invoke(hb, [0, (IntPtr)0x100, kbdMem]); // WM_KEYDOWN
                    WpfStaHost.Pump();
                    Assert.Equal(2, swallowChecks);
                }
                finally
                {
                    Marshal.FreeHGlobal(kbdMem);
                }

                hb.Visibility = Visibility.Collapsed;
                WpfStaHost.Pump();
                Assert.Equal(IntPtr.Zero, (IntPtr)llHookField.GetValue(hb)!);

                hb.Visibility = Visibility.Visible;
                WpfStaHost.Pump();
                installHook.Invoke(hb, null);
                Assert.NotEqual(IntPtr.Zero, (IntPtr)llHookField.GetValue(hb)!);
                host.Children.Remove(hb);
                WpfStaHost.Pump();
                Assert.Equal(IntPtr.Zero, (IntPtr)llHookField.GetValue(hb)!);
            }
            finally
            {
                Loc.Init(prevLang);
                win.Close();
                WpfStaHost.Pump();
            }
        });
    }
}

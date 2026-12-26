using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using TodoApp.Services;

namespace TodoApp.Views;

/// <summary>Native resizing and snapping with a common, theme-aware WPF caption.</summary>
public class ToolWindowBase : Window
{
    HwndSource? _source;
    Border? _frame;

    public ToolWindowBase()
    {
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 44,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false
        });
        CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, e) =>
        {
            e.Handled = true;
            Close();
        }));
        CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand, (_, e) =>
        {
            e.Handled = true;
            if (ResizeMode != ResizeMode.NoResize) WindowState = WindowState.Minimized;
        }));
        CommandBindings.Add(new CommandBinding(SystemCommands.MaximizeWindowCommand, (_, e) =>
        {
            e.Handled = true;
            if (ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip)
                WindowState = WindowState.Maximized;
        }));
        CommandBindings.Add(new CommandBinding(SystemCommands.RestoreWindowCommand, (_, e) =>
        {
            e.Handled = true;
            WindowState = WindowState.Normal;
        }));
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _frame = GetTemplateChild("ToolFrame") as Border;
        RefreshChrome();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _source = (HwndSource?)PresentationSource.FromVisual(this);
        _source?.AddHook(WindowMessage);
        Theme.Changed += ThemeChanged;
        RefreshChrome();
    }

    void ThemeChanged(string _) => RefreshChrome();

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        RefreshChrome();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        RefreshChrome(newDpi);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.System && e.SystemKey == Key.F4 && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            e.Handled = true;
            if (!e.IsRepeat) Close();
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        Theme.Changed -= ThemeChanged;
        if (_source is { IsDisposed: false }) _source.RemoveHook(WindowMessage);
        _source = null;
        base.OnClosed(e);
    }

    internal void RefreshChrome(DpiScale? scale = null)
    {
        var tier = Win11Backdrop.Apply(this, _source?.Handle ?? IntPtr.Zero, Theme.IsDark, AppSettings.Current.LowPowerMode);
        if (tier == BackdropTier.Win11Mica) Background = Brushes.Transparent;
        else SetResourceReference(BackgroundProperty, "ShellBg");

        if (_frame == null) return;
        bool maximized = WindowState == WindowState.Maximized;
        _frame.Margin = maximized ? Win11Backdrop.MaximizedMargin(scale ?? VisualTreeHelper.GetDpi(this)) : new Thickness(0);
        _frame.BorderThickness = new Thickness(!maximized && tier == BackdropTier.Win10Solid ? 1 : 0);
    }

    IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_SHOWWINDOW = 0x0018, WM_SYSCOMMAND = 0x0112, SC_KEYMENU = 0xF100;
        if (message == WM_SHOWWINDOW && wParam != IntPtr.Zero)
            Win11Backdrop.SuppressNativeCaptionChrome(hwnd);
        else if (message == WM_SYSCOMMAND && (wParam.ToInt64() & 0xFFF0) == SC_KEYMENU && lParam.ToInt64() == ' ')
        {
            if (IsVisible && WindowState != WindowState.Minimized)
            {
                var pt = PointToScreen(new Point(12, 44));
                Win11Backdrop.ShowSystemMenuAtPhysicalPoint(hwnd, (int)Math.Round(pt.X), (int)Math.Round(pt.Y));
            }
            handled = true;
        }
        return IntPtr.Zero;
    }
}

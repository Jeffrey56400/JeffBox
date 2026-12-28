using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal static class UtilityChrome
{
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(nint h, uint key, byte alpha, uint flags);
    internal static void Pass(Window win, bool active, double opacity = 1)
    {
        var hwnd = new WindowInteropHelper(win).Handle;
        if (hwnd == 0) return;
        long flags = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
        long interact = Native.WS_EX_TRANSPARENT | Native.WS_EX_NOACTIVATE;
        flags = active ? flags | interact : flags & ~interact;
        if (!win.AllowsTransparency && (opacity < 1 || active)) flags |= Native.WS_EX_LAYERED;
        else if (!win.AllowsTransparency) flags &= ~Native.WS_EX_LAYERED;
        Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, (nint)flags);
        if (!win.AllowsTransparency && (flags & Native.WS_EX_LAYERED) != 0)
            SetLayeredWindowAttributes(hwnd, 0, (byte)(255 * Math.Clamp(opacity, .2, 1)), 2);
    }
}

internal sealed class ReferenceWindow : ToolWindowBase
{
    [StructLayout(LayoutKind.Sequential)] struct SourceSize { public int Width, Height; }
    [StructLayout(LayoutKind.Sequential)]
    struct Properties
    {
        public uint Flags; public Native.RECT Destination, Source;
        public byte Opacity; public int Visible, Client;
    }
    [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(nint target, nint source, out nint id);
    [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(nint id);
    [DllImport("dwmapi.dll")] static extern int DwmQueryThumbnailSourceSize(nint id, out SourceSize size);
    [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(nint id, ref Properties settings);

    readonly DesktopWindow? _source;
    readonly Rect _area;
    readonly Grid _paper = new();
    readonly TextBlock _status = Label("");
    readonly DispatcherTimer _tick = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(800) };
    readonly Slider _opacity = new() { Minimum = .3, Maximum = 1, Value = 1, Width = 88, Margin = Gap, VerticalAlignment = VerticalAlignment.Center };
    readonly CheckBox _pass = Check(L("穿透", "Pass through"));
    nint _thumbnail;
    double _zoom = 1;
    readonly Image? _image;
    readonly TextBox? _text;
    internal string GroupName { get; }
    internal bool Passing => _pass.IsChecked == true;
    internal bool LiveAttached => _thumbnail != 0;
    internal string Info => _status.Text;
    internal ReferenceWindow(string group, string? text, BitmapSource? bitmap, DesktopWindow? live, Rect crop)
    {
        GroupName = group;
        _source = live; _area = crop;
        Style = StyleOf("ToolWindow"); Title = L("参考", "Reference") + " · " + group;
        Width = 438; Height = 302; MinWidth = 315; MinHeight = 180; Topmost = true; ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var body = new DockPanel { Margin = new Thickness(9, 6, 5, 5) };
        _opacity.ToolTip = L("不透明度", "Opacity");
        System.Windows.Automation.AutomationProperties.SetName(_opacity, (string)_opacity.ToolTip);
        _opacity.ValueChanged += (_, _) => ApplyOptions();
        _pass.Click += (_, _) => ApplyOptions();
        _pass.ToolTip = L("从工具箱的贴窗页或托盘解除穿透", "Unlock from the toolbox or tray");
        var controls = Row(_opacity, _pass);
        DockPanel.SetDock(controls, Dock.Top); body.Children.Add(controls);
        _paper.Background = Brushes.Transparent;
        if (live == null)
        {
            if (bitmap != null)
            {
                _image = new Image { Source = bitmap, Stretch = Stretch.Uniform };
                _paper.Children.Add(_image);
            }
            else
            {
                _text = Input(L("文字", "Text"), text ?? "", readOnly: true);
                _text.VerticalAlignment = VerticalAlignment.Stretch;
                _text.VerticalContentAlignment = VerticalAlignment.Top;
                _text.FontSize = 16; _text.TextWrapping = TextWrapping.Wrap;
                _text.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                _paper.Children.Add(_text);
            }
            foreach (int direction in new[] { -1, 1 })
            {
                var button = new Button { Style = StyleOf("ChipBtn"), Content = direction == 1 ? "+" : "−", Margin = Gap, Padding = new Thickness(9, 3, 9, 3) };
                button.Click += (_, _) => ZoomBy(direction); controls.Children.Add(button);
            }
            _paper.PreviewMouseWheel += (_, e) => { if (_image != null || Keyboard.Modifiers == ModifierKeys.Control) { ZoomBy(Math.Sign(e.Delta)); e.Handled = true; } };
        }
        else
        {
            _paper.Children.Add(_status); _status.VerticalAlignment = VerticalAlignment.Center;
            _status.HorizontalAlignment = HorizontalAlignment.Center;
            _paper.ToolTip = L("双击返回原窗口", "Double-click to activate the original");
            _paper.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) DesktopLayout.Activate(live); };
            _tick.Tick += (_, _) => RefreshThumbnail();
            _paper.SizeChanged += (_, _) => RefreshThumbnail();
            IsVisibleChanged += (_, _) => { if (IsVisible) { _tick.Start(); RefreshThumbnail(); } else { _tick.Stop(); Release(); } };
            StateChanged += (_, _) => RefreshThumbnail();
        }
        _paper.ClipToBounds = true;
        body.Children.Add(_paper); Content = body;
        Loaded += (_, _) => { if (_source != null) RefreshThumbnail(); };
    }

    internal void ZoomBy(int direction)
    {
        _zoom = Math.Clamp(_zoom + direction * .15, .45, 3);
        if (_text != null) _text.FontSize = 16 * _zoom;
        if (_image != null)
        {
            _image.RenderTransformOrigin = new Point(.5, .5);
            _image.RenderTransform = new ScaleTransform(_zoom, _zoom);
        }
    }

    void ApplyOptions()
    {
        UtilityChrome.Pass(this, Passing, _source == null ? _opacity.Value : 1);
        if (_source != null) RefreshThumbnail();
    }
    internal void SetPass(bool pass) { _pass.IsChecked = pass; ApplyOptions(); }

    void Release()
    {
        if (_thumbnail != 0) { DwmUnregisterThumbnail(_thumbnail); _thumbnail = 0; }
    }

    void RefreshThumbnail()
    {
        if (_source == null || !IsLoaded || !IsVisible || WindowState == WindowState.Minimized || _paper.ActualWidth < 1 || _paper.ActualHeight < 1)
        { Release(); return; }
        string error = L("此窗口不支持预览", "Preview unavailable for this window");
        if (!DesktopLayout.Same(_source) || Native.IsIconic(_source.Handle))
        {
            Release(); _status.Text = L("原窗口已关闭或最小化", "Source closed or minimized"); return;
        }
        if (_thumbnail == 0 && DwmRegisterThumbnail(new WindowInteropHelper(this).Handle, _source.Handle, out _thumbnail) != 0)
        { _status.Text = error; _thumbnail = 0; return; }
        if (DwmQueryThumbnailSourceSize(_thumbnail, out var size) != 0 || size.Width == 0 || size.Height == 0)
        { Release(); _status.Text = error; return; }
        int x = Math.Clamp((int)(_area.Left * size.Width), 0, size.Width - 1);
        int y = Math.Clamp((int)(_area.Top * size.Height), 0, size.Height - 1);
        int width = Math.Clamp((int)(_area.Width * size.Width), 1, size.Width - x);
        int height = Math.Clamp((int)(_area.Height * size.Height), 1, size.Height - y);
        var dpi = VisualTreeHelper.GetDpi(this);
        var pos = _paper.TranslatePoint(new Point(0, 0), this);
        double ratio = Math.Min(_paper.ActualWidth * dpi.DpiScaleX / width, _paper.ActualHeight * dpi.DpiScaleY / height);
        int l = (int)((pos.X + _paper.ActualWidth * .5) * dpi.DpiScaleX - width * ratio * .5);
        int t = (int)((pos.Y + _paper.ActualHeight * .5) * dpi.DpiScaleY - height * ratio * .5);
        var props = new Properties
        {
            Flags = 0xF,
            Source = new Native.RECT { left = x, top = y, right = x + width, bottom = y + height },
            Destination = new Native.RECT { left = l, top = t, right = l + (int)(width * ratio), bottom = t + (int)(height * ratio) },
            Opacity = (byte)(_opacity.Value * 255),
            Visible = 1
        };
        if (DwmUpdateThumbnailProperties(_thumbnail, ref props) != 0) { Release(); _status.Text = error; return; }
        _status.Text = "";
    }

    protected override void OnClosed(EventArgs e) { _tick.Stop(); Release(); base.OnClosed(e); }
}

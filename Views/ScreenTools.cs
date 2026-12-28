using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal sealed class DesktopOverlay : Window
{
    readonly Canvas _canvas = new();
    readonly RectangleGeometry _full = new();
    readonly EllipseGeometry _circle = new();
    readonly RectangleGeometry _cut = new();
    readonly bool _capture;
    readonly DispatcherTimer _pulse = new(DispatcherPriority.Render);
    Point? _start;
    internal PixelRect Area { get; private set; }

    internal DesktopOverlay(bool capture, bool spot = true, int radius = 110)
    {
        _capture = capture;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = capture;
        Background = capture ? new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) : Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.Manual;
        var monitors = MonitorPlacement.EnumerateMonitors();
        var all = monitors.Select(m => m.Bounds).ToArray();
        if (all.Length == 0) throw new InvalidOperationException();
        var left = all.Min(m => m.Left); var top = all.Min(m => m.Top);
        int w = all.Max(m => m.Left + m.Width) - left, h = all.Max(m => m.Top + m.Height) - top;
        Left = left; Top = top; Width = w; Height = h;
        _circle.RadiusX = _circle.RadiusY = radius;
        if (capture || spot)
        {
            var shade = new System.Windows.Shapes.Path
            {
                Data = new CombinedGeometry(GeometryCombineMode.Exclude, _full, capture ? _cut : _circle),
                Fill = new SolidColorBrush(Color.FromArgb(capture ? (byte)100 : (byte)154, 0, 0, 0)),
                IsHitTestVisible = false
            };
            _canvas.Children.Add(shade);
        }
        _canvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = capture ? _cut : _circle,
            Stroke = new SolidColorBrush(Color.FromRgb(80, 171, 255)),
            StrokeThickness = 3,
            IsHitTestVisible = false
        });
        Content = _canvas;
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (!capture) UtilityChrome.Pass(this, true);
            if (!Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, left, top, w, h, Native.SWP_NOACTIVATE))
                throw new InvalidOperationException("Could not position overlay.");
        };
        SizeChanged += (_, _) => _full.Rect = new Rect(RenderSize);
        if (!capture)
        {
            _pulse.Interval = TimeSpan.FromMilliseconds(AppSettings.Current.LowPowerMode ? 65 : 30);
            _pulse.Tick += (_, _) =>
            {
                if (IsVisible && Native.GetCursorPos(out var p))
                {
                    var center = PointFromScreen(new Point(p.x, p.y));
                    if (_circle.Center != center) _circle.Center = center;
                }
            };
            Loaded += (_, _) => _pulse.Start();
            Closed += (_, _) => _pulse.Stop();
        }
        else
        {
            Cursor = Cursors.Cross;
            KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
            MouseRightButtonUp += (_, _) => Close();
            MouseLeftButtonDown += (_, e) => { _start = e.GetPosition(this); CaptureMouse(); };
            MouseMove += (_, e) => { if (_start is { } start) _cut.Rect = new Rect(start, e.GetPosition(this)); };
            MouseLeftButtonUp += (_, e) =>
            {
                if (_start is not Point start) return;
                ReleaseMouseCapture();
                var bounds = new Rect(PointToScreen(start), PointToScreen(e.GetPosition(this)));
                Area = new((int)bounds.Left, (int)bounds.Top, (int)bounds.Width, (int)bounds.Height);
                DialogResult = Area.Width > 2 && Area.Height > 2;
            };
        }
    }

    [DllImport("user32.dll")] static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] static extern bool BitBlt(nint dc, int x, int y, int w, int h, nint source, int sx, int sy, uint op);
    [DllImport("dwmapi.dll")] static extern int DwmFlush();

    internal static BitmapSource Grab(PixelRect rect)
    {
        if (AppPaths.IsSandbox) throw new InvalidOperationException("Screen capture disabled in sandbox.");
        ToolRaster.Check(rect.Width, rect.Height);
        DwmFlush();
        nint screen = GetDC(0), dc = 0, bitmap = 0, old = 0;
        try
        {
            dc = CreateCompatibleDC(screen); bitmap = CreateCompatibleBitmap(screen, rect.Width, rect.Height);
            if (screen == 0 || dc == 0 || bitmap == 0) throw new IOException(Loc.Get("Actions.Failed"));
            old = SelectObject(dc, bitmap);
            if (old == 0 || !BitBlt(dc, 0, 0, rect.Width, rect.Height, screen, rect.Left, rect.Top, 0x40CC0020))
                throw new IOException(Loc.Get("Actions.Failed"));
            var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            return ToolRaster.Detach(new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0));
        }
        finally
        {
            if (old != 0) SelectObject(dc, old);
            if (bitmap != 0) DeleteObject(bitmap);
            if (dc != 0) DeleteDC(dc);
            if (screen != 0) ReleaseDC(0, screen);
        }
    }
}

internal sealed class PresentationBar : Window
{
    readonly DesktopOverlay? _overlay;
    readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
    DateTimeOffset _end;
    TimeSpan? _paused;
    readonly Button _pause = new() {Style=StyleOf("ChipBtn"),Margin=new Thickness(9,0,0,0)};
    internal bool IsPaused => _paused.HasValue;
    internal TimeSpan Remaining
    {
        get
        {
            var value = _paused ?? (_end - DateTimeOffset.UtcNow);
            return value < TimeSpan.Zero ? TimeSpan.Zero : value;
        }
    }
    readonly TextBlock _time = Label("", 21, true);
    internal PresentationBar(int minutes, int mode)
    {
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true; ShowInTaskbar = false; Topmost = true; Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.Manual; SizeToContent = SizeToContent.WidthAndHeight;
        Left = SystemParameters.WorkArea.Left + 22; Top = SystemParameters.WorkArea.Top + 20;
        _end = DateTimeOffset.UtcNow.AddMinutes(minutes);
        if (mode != 0) _overlay = new DesktopOverlay(false, mode == 2, mode == 2 ? 114 : 31);
        var stop = new Button { Style = StyleOf("ChipBtn"), Content = L("结束演示", "End show"), Margin = new Thickness(12, 0, 0, 0) };
        stop.Click += (_, _) => Close();
        _time.MouseLeftButtonDown += (_, _) => { if (Mouse.LeftButton == MouseButtonState.Pressed) DragMove(); };
        _time.VerticalAlignment = VerticalAlignment.Center;
        _time.Cursor = Cursors.SizeAll;
        var badge=Label(L("隐私开启","Privacy on"),12,true,"Success",new Thickness(11,0,1,0));
        badge.VerticalAlignment=VerticalAlignment.Center;
        var body=Row(_time,badge);
        _pause.Click+=(_,_)=>TogglePause();
        var extend=new Button {Style=StyleOf("GhostBtn"),Content="+5 min",Margin=new Thickness(5,0,0,0),ToolTip=L("增加五分钟","Add five minutes")};
        extend.Click+=(_,_)=>Extend();
        body.Children.Add(_pause);
        body.Children.Add(extend);
        if (_overlay != null)
        {
            var toggle = new Button { Style = StyleOf("GhostBtn"), Content = L("隐藏高亮", "Hide pointer"), Margin = new Thickness(10, 0, 0, 0) };
            toggle.Click += (_, _) =>
            {
                if (_overlay.IsVisible) _overlay.Hide(); else { _overlay.Show(); Activate(); }
                toggle.Content = _overlay.IsVisible ? L("隐藏高亮", "Hide pointer") : L("恢复高亮", "Show pointer");
            };
            body.Children.Add(toggle);
        }
        body.Children.Add(stop);
        var border = new Border { Padding = new Thickness(14, 8, 12, 8), CornerRadius = new CornerRadius(10), Child = body, BorderThickness = new Thickness(1) };
        border.SetResourceReference(Border.BackgroundProperty, "Card");
        border.SetResourceReference(Border.BorderBrushProperty, "Line");
        Content = border;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Loaded += (_, _) => { _overlay?.Show(); Activate(); _timer.Start(); Update(); };
        _timer.Tick += (_, _) => Update();
        Closed += (_, _) => { _timer.Stop(); _overlay?.Close(); };
    }

    internal void TogglePause()
    {
        if (_paused is TimeSpan remaining)
        {
            _end=DateTimeOffset.UtcNow+remaining;
            _paused=null;
            _timer.Start();
        }
        else if(Remaining>TimeSpan.Zero)
        {
            _paused=Remaining;
            _timer.Stop();
        }
        Update();
    }

    internal void Extend()
    {
        var next=TimeSpan.FromMinutes(Math.Min(360,Remaining.TotalMinutes+5));
        if (_paused!=null)_paused=next;
        else {_end=DateTimeOffset.UtcNow+next;_timer.Start();}
        Update();
    }

    void Update()
    {
        int seconds = (int)Math.Ceiling(Remaining.TotalSeconds);
        if (seconds <= 0) { _timer.Stop(); seconds = 0; }
        _pause.IsEnabled=seconds>0;
        _pause.Content=_paused.HasValue ? L("继续","Resume") : L("暂停","Pause");
        _time.Text = $"{seconds / 60:00}:{seconds % 60:00}";
        _time.SetResourceReference(ForegroundProperty, seconds <= 60 ? "Danger" : "Accent");
    }
}

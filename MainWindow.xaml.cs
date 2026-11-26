using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using TodoApp.Services;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using DragEventArgs = System.Windows.DragEventArgs;

namespace TodoApp;

public partial class MainWindow : Window
{
    enum ToolTab { Todo, Md, Launch }

    ToolTab _tab = ToolTab.Todo;
    Views.MdToolView? _mdView;
    Views.LaunchToolView? _launchView;
    bool _suppressNavChecked;
    bool _shownOnce;
    bool _suppressSaveOnClose;

    static string AppVersion =>
        typeof(MainWindow).Assembly.GetName().Version is { } v
            ? $"{v.Major}.{v.Minor}.{v.Build}"
            : "1.0.6";

    bool _mdCloseConfirmed;

    public MainWindow()
    {
        _settings = AppSettings.Current;
        Loc.Init(_settings.Language);
        Theme.Apply(_settings.Theme);

        InitializeComponent();
        InitTodo();

        if (App.PendingOpenFiles.Count > 0)
        {
            // 双击 .md / "打开方式" 直接启动本应用：进入笔记工具的阅读模式
            _shownOnce = true;
            var files = App.PendingOpenFiles.ToArray();
            App.PendingOpenFiles.Clear();
            SwitchTool(ToolTab.Md);
            OpenExternalFiles(files);
        }
        else if (App.StartMinimized)
        {
            // 静默启动只记住页签与导航选中态，延迟实例化工具页并跳过不必要渲染
            _tab = _settings.LastTool == "md" ? ToolTab.Md
                 : _settings.LastTool == "launch" ? ToolTab.Launch
                 : ToolTab.Todo;
            var nav = _tab == ToolTab.Md ? NavMd : _tab == ToolTab.Launch ? NavLaunch : NavTodo;
            _suppressNavChecked = true;
            nav.IsChecked = true;
            _suppressNavChecked = false;
            TodoView.Visibility = _tab == ToolTab.Todo ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            _shownOnce = true;
            if (_settings.LastTool == "md") SwitchTool(ToolTab.Md);
            else if (_settings.LastTool == "launch") SwitchTool(ToolTab.Launch);
        }

        InitTodoInputsAndTimers();
        InitDetail();
        InitReminders();

        ApplyLanguage();
    }

    Views.MdToolView EnsureMdView()
    {
        if (_mdView == null)
        {
            _mdView = new Views.MdToolView { Visibility = Visibility.Collapsed };
            ToolHost.Children.Add(_mdView);
        }
        return _mdView;
    }

    Views.LaunchToolView EnsureLaunchView()
    {
        if (_launchView == null)
        {
            _launchView = new Views.LaunchToolView { Visibility = Visibility.Collapsed };
            _launchView.Launched += OnLaunchViewLaunched;
            ToolHost.Children.Add(_launchView);
        }
        return _launchView;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        LoadTodosOnInit();

        // 托盘 + 全局快捷键
        _hwnd = new WindowInteropHelper(this).Handle;
        _hookSource = HwndSource.FromHwnd(_hwnd);
        _hookSource?.AddHook(WndProc);
        InitDetailOnInit();
        RestoreWindowBounds();
        // 打开位置：鼠标屏居中 / 鼠标附近（设置项）。静默启动不定屏，等用户真正呼出再说
        if (!App.StartMinimized) ApplyOpenPosition();
        // 启动即恢复最大化时 OnStateChanged 早于实际尺寸，补偿边距要等布局后再算
        SizeChanged += (_, _) => FixMaximizedMargin();
        if (!AppPaths.IsSandbox)
            ApplyMdAssociation(_settings.MdAssociate);
        InitTray();
        if (TodoStorage.LastLoadFailed)
        {
            _trayTipShown = true;
            ShowTrayWarning(Loc.Get("DataCorruptTitle"), Loc.Get("DataCorruptHint"));
            if (!App.StartMinimized)
                _ = Dispatcher.BeginInvoke(() =>
                    _ = Views.ThemeDialog.AlertAsync(Loc.Get("DataCorruptTitle"), Loc.Get("DataCorruptHint")));
        }
        InitHotkeyBoxes();
        ApplyAllHotkeys();
        UpdateCloseTooltip();

        if (App.StartMinimized)
            _trayTipShown = true; // 静默启动不弹提示
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!_suppressSaveOnClose)
            SaveWindowBounds();
        if (_forceExit || !_settings.MinimizeToTray)
        {
            // 真正退出前：MD 已实例化且有未保存修改时询问（主题化弹窗是异步的：
            // 先拦截关闭，等用户选完再真正关）
            if (_mdView != null && !_mdCloseConfirmed)
            {
                e.Cancel = true;
                if (await _mdView.ConfirmDiscardAsync())
                {
                    _mdCloseConfirmed = true;
                    // 此刻窗口仍处于关闭流程中，直接 Close() 会抛
                    // "窗口关闭期间无法调用 Close"，排到关闭结束后再关
                    _ = Dispatcher.BeginInvoke(() => Close());
                }
                else
                {
                    _forceExit = false; // 取消退出时必须复位，避免后续点关闭误退出
                }
            }
            return;
        }
        e.Cancel = true;
        HideToTray(showTip: true);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (!_suppressSaveOnClose)
        {
            FlushTodoOnClose();
            LauncherStorage.Flush();
            _settings.Save();
        }
        StopTodoTimers();
        DisposeTray();
        UnregisterAllHotkeys();
        base.OnClosed(e);
    }

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Views.ThemeDialog.TryHandleEscape())
        {
            e.Handled = true;
            return;
        }
        if (TryHandleDetailKey(e)) return;
        if (SettingsOverlay.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape)
            {
                CloseSettings();
                e.Handled = true;
            }
            return;
        }
        TryHandleTodoKey(e);
    }

    // ---------- 窗口按钮 ----------

    void MinBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    void MaxBtn_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        // 最大化 ⇄ 还原时切换按钮图标（E922 □ / E923 ❐）
        if (MaxBtnIcon != null)
            MaxBtnIcon.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        FixMaximizedMargin();
    }

    /// <summary>
    /// WPF 最大化时窗口 HWND 比屏幕四边各大出一圈边框（SM_CXSIZEFRAME+SM_CXPADDEDBORDER），
    /// 内容从 HWND(0,0) 绘制，屏幕外的 8px 会被裁掉。按系统指标给根布局加补偿边距。
    /// </summary>
    void FixMaximizedMargin()
    {
        if (RootGrid == null) return;
        if (WindowState != WindowState.Maximized)
        {
            RootGrid.Margin = new Thickness(0);
            return;
        }
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var frameX = (Native.GetSystemMetrics(32) + Native.GetSystemMetrics(92)) / dpi; // SM_CXSIZEFRAME + SM_CXPADDEDBORDER
        var frameY = (Native.GetSystemMetrics(33) + Native.GetSystemMetrics(92)) / dpi; // SM_CYSIZEFRAME + SM_CXPADDEDBORDER
        RootGrid.Margin = new Thickness(frameX, frameY, frameX, frameY);
    }

    // ---------- 工具切换 ----------

    void NavTodo_Checked(object sender, RoutedEventArgs e)
    {
        if (!_suppressNavChecked) SwitchTool(ToolTab.Todo);
    }

    void NavMd_Checked(object sender, RoutedEventArgs e)
    {
        if (!_suppressNavChecked) SwitchTool(ToolTab.Md);
    }

    void NavLaunch_Checked(object sender, RoutedEventArgs e)
    {
        if (!_suppressNavChecked) SwitchTool(ToolTab.Launch);
    }

    void SwitchTool(ToolTab tab)
    {
        if (ToolHost == null) return;
        var changing = tab != _tab;
        _tab = tab;
        // 同步左侧导航选中态：程序化切换（打开MD/热键直达/上次工具恢复）不会自动勾选，
        // 不同步会导致导航高亮停留在待办、内容却是其他工具页
        var nav = tab == ToolTab.Md ? NavMd : tab == ToolTab.Launch ? NavLaunch : NavTodo;
        if (nav.IsChecked != true)
        {
            _suppressNavChecked = true;
            nav.IsChecked = true;
            _suppressNavChecked = false;
        }
        if (changing)
        {
            _settings.LastTool = tab == ToolTab.Md ? "md" : tab == ToolTab.Launch ? "launch" : "todo";
            _settings.Save();
        }
        if (tab != ToolTab.Md)
            Title = Loc.Get("AppTitle"); // MD 页会带文件名，切走时复位

        TodoView.Visibility = tab == ToolTab.Todo ? Visibility.Visible : Visibility.Collapsed;
        if (_mdView != null) _mdView.Visibility = tab == ToolTab.Md ? Visibility.Visible : Visibility.Collapsed;
        if (_launchView != null) _launchView.Visibility = tab == ToolTab.Launch ? Visibility.Visible : Visibility.Collapsed;

        if (tab == ToolTab.Md)
        {
            var mv = EnsureMdView();
            mv.Visibility = Visibility.Visible;
            mv.OnShown();
            mv.FocusEditor();
        }
        else if (tab == ToolTab.Launch)
        {
            var lv = EnsureLaunchView();
            lv.Visibility = Visibility.Visible;
            lv.OnShown();
        }
    }

    // ---------- 窗口级拖拽：md 文件直接丢进窗口 = 笔记工具打开 ----------

    void Window_DragOver(object sender, DragEventArgs e) => e.Handled = true;

    async void Window_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)) return;
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
        var md = Array.Find(files, f =>
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            return ext is ".md" or ".markdown" or ".txt";
        });
        if (md == null) return;
        e.Handled = true;
        SwitchTool(ToolTab.Md);
        await EnsureMdView().OpenExternalAsync(md);
    }

    // ---------- 窗口状态持久化 ----------

    /// <summary>
    /// 按设置把窗口挪到鼠标处：screen=鼠标所在显示器工作区居中，near=以鼠标为中心。
    /// 全程用物理像素（混合 DPI 多显示器下 SetWindowPos 比换算 DIP 更稳），
    /// 最后夹回工作区，保证窗口完整可见、不压任务栏。
    /// </summary>
    void ApplyOpenPosition()
    {
        var mode = _settings.OpenPosition;
        if (mode != "screen" && mode != "near") return;
        if (_hwnd == IntPtr.Zero) return;
        try
        {
            if (!Native.GetCursorPos(out var pt)) return;
            var mon = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);
            var mi = new Native.MONITORINFO
            {
                cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>(),
            };
            if (!Native.GetMonitorInfo(mon, ref mi)) return;
            var work = mi.rcWork;
            int waW = work.right - work.left, waH = work.bottom - work.top;
            if (waW <= 0 || waH <= 0) return;

            // 记住的是最大化：先还原、挪屏、再最大化（最大化会落在窗口所在的那块屏）
            bool wasMax = WindowState == WindowState.Maximized;
            if (wasMax) WindowState = WindowState.Normal;

            if (!Native.GetWindowRect(_hwnd, out var wr)) return;
            int w = Math.Min(wr.right - wr.left, waW);
            int h = Math.Min(wr.bottom - wr.top, waH);
            int x = mode == "near" ? pt.x - w / 2 : work.left + (waW - w) / 2;
            int y = mode == "near" ? pt.y - h / 2 : work.top + (waH - h) / 2;
            x = Math.Clamp(x, work.left, work.right - w);
            y = Math.Clamp(y, work.top, work.bottom - h);
            Native.SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0,
                Native.SWP_NOZORDER | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);

            if (wasMax) WindowState = WindowState.Maximized;
        }
        catch { }
    }

    void RestoreWindowBounds()
    {
        if (!double.IsNaN(_settings.WinX) && !double.IsNaN(_settings.WinY) &&
            !double.IsNaN(_settings.WinW) && !double.IsNaN(_settings.WinH) &&
            _settings.WinW >= MinWidth && _settings.WinH >= MinHeight)
        {
            // 越界保护：恢复的位置必须与虚拟屏幕有交集（拔掉显示器后不丢窗口）
            var rect = new Rect(_settings.WinX, _settings.WinY, _settings.WinW, _settings.WinH);
            var screen = new Rect(
                SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (screen.IntersectsWith(rect))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = _settings.WinX;
                Top = _settings.WinY;
                Width = _settings.WinW;
                Height = _settings.WinH;
            }
        }
        if (_settings.WinMax)
            WindowState = WindowState.Maximized;
    }

    void SaveWindowBounds()
    {
        try
        {
            // 最大化的窗口用 RestoreBounds 记住还原尺寸
            var b = WindowState == WindowState.Maximized ? RestoreBounds : new Rect(Left, Top, Width, Height);
            if (!double.IsNaN(b.X) && !double.IsNaN(b.Y) && b.Width > 0)
            {
                _settings.WinX = b.X; _settings.WinY = b.Y;
                _settings.WinW = b.Width; _settings.WinH = b.Height;
                _settings.WinMax = WindowState == WindowState.Maximized;
                _settings.Save();
            }
        }
        catch { }
    }

    void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();
}

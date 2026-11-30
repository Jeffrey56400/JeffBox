using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using TodoApp.Services;

namespace TodoApp;

public partial class MainWindow
{
    static readonly string[] TrayHotkeyPresets =
    {
        "Ctrl+Alt+T",
        "Ctrl+Alt+D",
        "Ctrl+Alt+J",
        "Alt+Q",
    };

    TrayIcon? _tray;
    MenuItem? _trayToggleItem;
    MenuItem? _hotkeyRoot;
    DependencyPropertyDescriptor? _titleDesc;
    DispatcherTimer? _trayClickTimer;
    Action? _trayBalloonClick;
    bool _trayBalloonIsReminder; // 当前托盘气泡是否为提醒气泡（只有它的关闭/超时才推进提醒队列）
    long _trayBalloonShownAt;    // 当前托盘气泡的显示时刻（TickCount64）：Windows 的关闭消息不带气泡身份，只能靠时间归属
    /// <summary>气泡刚被新气泡替换的时间窗：这期间到达的关闭属于被替换的旧气泡（当前这枚最短 1 秒后才可能超时）。</summary>
    const int BalloonReplaceGraceMs = 300;
    bool _forceExit;
    bool _trayTipShown;
    int _pendingCount;

    void InitTray()
    {
        _tray = new TrayIcon
        {
            ContextMenu = BuildTrayMenu(),
            Visible = true,
        };
        _tray.DoubleClick += OnTrayDoubleClick;
        _tray.LeftClick += OnTrayLeftClick;
        _tray.BalloonTipClicked += OnTrayBalloonClicked;
        _tray.BalloonTipClosed += OnTrayBalloonClosed;

        _titleDesc = DependencyPropertyDescriptor.FromProperty(TitleProperty, typeof(MainWindow));
        _titleDesc?.AddValueChanged(this, OnWindowTitleChanged);

        UpdateTrayText();
    }

    void OnWindowTitleChanged(object? sender, EventArgs e) => UpdateTrayText();

    void OnTrayLeftClick()
    {
        if (_trayClickTimer == null)
        {
            var timer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(Math.Clamp((int)Native.GetDoubleClickTime(), 150, 500)),
            };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                ToggleWindowFromTray();
            };
            _trayClickTimer = timer;
        }
        _trayClickTimer.Stop();
        _trayClickTimer.Start();
    }

    void OnTrayDoubleClick()
    {
        _trayClickTimer?.Stop();
        ShowFromTray();
    }

    void OnTrayBalloonClicked()
    {
        _ignoreNextBalloonClose = true;
        var act = _trayBalloonClick;
        _trayBalloonClick = null;
        if (act != null)
        {
            act();
            // 提醒气泡被点击后若已提升为窗口横幅，就不再立即结束它（用户还要与横幅交互）
            if (!_trayBalloonIsReminder || BannerHost.Visibility != Visibility.Visible)
                DismissCurrentReminder();
        }
        else
        {
            ShowFromTray();
        }
    }

    void OnTrayBalloonClosed()
    {
        if (_ignoreNextBalloonClose)
        {
            _ignoreNextBalloonClose = false;
            return;
        }
        // 关闭消息不带气泡身份：新气泡刚替换旧气泡时紧接着到达的关闭，属于被替换的那一枚
        //（警告正在显示时提醒到点把它顶掉，系统随后补发旧警告的关闭），不得动当前这枚提醒
        if (Environment.TickCount64 - _trayBalloonShownAt < BalloonReplaceGraceMs) return;
        // 只有提醒气泡的关闭/超时才推进提醒队列；警告/信息气泡的关闭不得动它
        bool wasReminder = _trayBalloonIsReminder;
        _trayBalloonIsReminder = false;
        if (BannerHost.Visibility == Visibility.Visible) return;
        if (wasReminder)
            DismissCurrentReminder();
    }

    void DisposeTray()
    {
        _trayClickTimer?.Stop();
        _trayClickTimer = null;
        _trayBalloonClick = null;

        if (_titleDesc != null)
        {
            _titleDesc.RemoveValueChanged(this, OnWindowTitleChanged);
            _titleDesc = null;
        }

        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }
    }

    ContextMenu BuildTrayMenu()
    {
        var open = new MenuItem
        {
            Header = Loc.Get("TrayOpen"),
            FontWeight = FontWeights.SemiBold,
        };
        open.Click += (_, _) => ShowFromTray();

        var tabTodo = new MenuItem { Header = Loc.Get("NavTodo") };
        tabTodo.Click += (_, _) => { SwitchTool(ToolTab.Todo); ShowFromTray(); };

        var tabMd = new MenuItem { Header = Loc.Get("NavMd") };
        tabMd.Click += (_, _) => { SwitchTool(ToolTab.Md); ShowFromTray(); };

        var tabLaunch = new MenuItem { Header = Loc.Get("NavLaunch") };
        tabLaunch.Click += (_, _) => { SwitchTool(ToolTab.Launch); ShowFromTray(); };

        var settingsItem = new MenuItem { Header = Loc.Get("SettingsTip") };
        settingsItem.Click += (_, _) => { ShowFromTray(); ShowSettings(); };

        _trayToggleItem = new MenuItem
        {
            Header = Loc.Get("TrayMinToggle"),
            IsCheckable = true,
            IsChecked = _settings.MinimizeToTray,
        };
        _trayToggleItem.Click += (_, _) =>
        {
            _settings.MinimizeToTray = _trayToggleItem.IsChecked;
            _settings.Save();
            UpdateCloseTooltip();
            SyncCloseBehavior();
        };

        _hotkeyRoot = new MenuItem { Header = Loc.Get("TrayHotkey") };
        foreach (var name in TrayHotkeyPresets)
        {
            var id = name;
            var item = new MenuItem { Header = name, Tag = id };
            item.Click += (_, _) => SetHotkey(id);
            _hotkeyRoot.Items.Add(item);
        }
        _hotkeyRoot.Items.Add(new Separator());
        var offItem = new MenuItem { Header = Loc.Get("TrayHotkeyOff"), Tag = "" };
        offItem.Click += (_, _) => SetHotkey("");
        _hotkeyRoot.Items.Add(offItem);
        SyncHotkeyChecks();

        var exit = new MenuItem { Header = Loc.Get("TrayExit") };
        exit.Click += (_, _) =>
        {
            if (_shutdown.IsConfirming)
            {
                ShowFromTray();
                return;
            }
            _forceExit = true;
            _shutdown.ForceExit = true;
            Close();
        };

        var menu = new ContextMenu();
        menu.Opened += (_, _) =>
        {
            tabTodo.IsChecked = _tab == ToolTab.Todo;
            tabMd.IsChecked = _tab == ToolTab.Md;
            tabLaunch.IsChecked = _tab == ToolTab.Launch;
        };
        menu.Items.Add(open);
        menu.Items.Add(new Separator());
        menu.Items.Add(tabTodo);
        menu.Items.Add(tabMd);
        menu.Items.Add(tabLaunch);
        menu.Items.Add(new Separator());
        menu.Items.Add(settingsItem);
        menu.Items.Add(_trayToggleItem);
        menu.Items.Add(_hotkeyRoot);
        menu.Items.Add(new Separator());
        menu.Items.Add(exit);
        return menu;
    }

    public void ShowFromTray()
    {
        // 所有呼出方式（全局热键/直达热键/托盘/快捷方式二次启动）的总入口。
        // 若此前以 --minimized 启动，此时才真正实例化并显示当前选中的工具页
        bool firstShow = !_shownOnce;
        _shownOnce = true;
        bool wasHiddenOrMinimized = !IsVisible || WindowState == WindowState.Minimized;
        if (firstShow || (_tab == ToolTab.Md && _mdView == null) || (_tab == ToolTab.Launch && _launchView == null))
        {
            TodoView.Visibility = _tab == ToolTab.Todo ? Visibility.Visible : Visibility.Collapsed;
            if (_tab == ToolTab.Md)
            {
                var mv = EnsureMdView();
                mv.Visibility = Visibility.Visible;
                mv.OnShown();
            }
            else if (_tab == ToolTab.Launch)
            {
                var lv = EnsureLaunchView();
                lv.Visibility = Visibility.Visible;
            }
        }

        // 顺序很关键：必须先把窗口真正显示并还原成 Normal（最小化时 GetWindowRect 是
        // (-32000,-32000) 假坐标、隐藏时 WindowState 只是缓存值），物理像素定位才有效；
        // 窗口已可见只是被遮挡或失焦时不再重定位，避免把用户摆好的窗口移走
        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        if (wasHiddenOrMinimized)
            ApplyOpenPosition();

        BringWindowToFront();

        if (_tab == ToolTab.Launch)
            EnsureLaunchView().OnShown();
        else if (_tab == ToolTab.Md)
            EnsureMdView().FocusEditor();
        else
            InputBox.Focus();

        if (!_startupPromptsRan)
            _ = Dispatcher.BeginInvoke(() => _ = RunStartupPromptsIfReadyAsync(), DispatcherPriority.Loaded);
    }

    void BringWindowToFront()
    {
        if (_hwnd == IntPtr.Zero)
            _hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;

        Activate();
        if (_hwnd == IntPtr.Zero) return;

        Native.SetForegroundWindow(_hwnd);
        if (Native.GetForegroundWindow() == _hwnd) return;

        // 兜底 1：短暂置顶再取消，先把窗口抬到 Z 序最前并重新请求前台
        var prevTopmost = Topmost;
        Topmost = true;
        Topmost = prevTopmost;
        Native.SetForegroundWindow(_hwnd);
        Activate();
        if (Native.GetForegroundWindow() == _hwnd) return;

        // 兜底 2：临时关联当前前台线程输入队列以突破后台进程切换限制，并保证 finally 分离
        var fg = Native.GetForegroundWindow();
        uint fgPid = 0;
        var fgTid = fg != IntPtr.Zero ? Native.GetWindowThreadProcessId(fg, ref fgPid) : 0;
        var curTid = Native.GetCurrentThreadId();
        bool attached = false;
        try
        {
            if (fgTid != 0 && fgTid != curTid)
                attached = Native.AttachThreadInput(fgTid, curTid, true);

            Native.SetForegroundWindow(_hwnd);
            Activate();
        }
        finally
        {
            if (attached)
                Native.AttachThreadInput(fgTid, curTid, false);
        }
    }

    internal bool IsWindowInFront()
    {
        if (!IsVisible || WindowState == WindowState.Minimized || _hwnd == IntPtr.Zero)
            return false;
        if (!WindowZOrder.IsForegroundOwnedByCurrentProcess())
            return false;
        if (!WindowZOrder.TryGetWindowBounds(_hwnd, out var self) || self.right <= self.left || self.bottom <= self.top)
            return false;
        var above = WindowZOrder.GetVisibleBoundsAbove(_hwnd);
        return !WindowZOrder.IsOccluded(self, above);
    }

    internal bool IsWindowInFrontForTray()
    {
        if (!IsVisible || WindowState == WindowState.Minimized || _hwnd == IntPtr.Zero)
            return false;
        if (!WindowZOrder.IsForegroundOwnedByCurrentProcess() && !WindowZOrder.IsForegroundShellTray())
            return false;
        if (!WindowZOrder.TryGetWindowBounds(_hwnd, out var self) || self.right <= self.left || self.bottom <= self.top)
            return false;
        var above = WindowZOrder.GetVisibleBoundsAbove(_hwnd);
        return !WindowZOrder.IsOccluded(self, above);
    }

    void HideToTray(bool showTip)
    {
        Hide();
        if (showTip && !_trayTipShown && _tray != null)
        {
            _trayTipShown = true;
            var hint = !string.IsNullOrEmpty(_settings.Hotkey) && _slotOk[(int)HkSlot.Main]
                ? Loc.F("TrayRunningFmt", _settings.Hotkey)
                : Loc.Get("TrayRunningTitle");
            ShowTrayInfo(Loc.Get("TrayRunningTitle"), hint);
        }
    }

    void ToggleWindow()
    {
        if (WindowZOrder.Decide(IsWindowInFront(), sameTab: true, isMainHotkey: true) == SummonAction.Hide)
            HideToTray(showTip: false);
        else
            ShowFromTray();
    }

    internal void ToggleWindowFromTray()
    {
        if (WindowZOrder.Decide(IsWindowInFrontForTray(), sameTab: true, isMainHotkey: true) == SummonAction.Hide)
            HideToTray(showTip: false);
        else
            ShowFromTray();
    }

    internal void OnLaunchViewLaunched(bool keepOpen)
    {
        if (!AppSettings.Current.HideAfterLaunch || keepOpen) return;
        if (_tray != null)
            HideToTray(showTip: false);
        else
            WindowState = WindowState.Minimized;
    }

    void UpdateCloseTooltip()
    {
        var tip = Loc.Get(_settings.MinimizeToTray ? "CloseTipTray" : "CloseTipExit");
        WinCloseBtn.ToolTip = tip;
        AutomationProperties.SetName(WinCloseBtn, tip);
    }

    public void UpdateTrayPendingCount(int pending)
    {
        _pendingCount = Math.Max(0, pending);
        UpdateTrayText();
    }

    void UpdateTrayText()
    {
        if (_tray == null) return;
        var parts = new List<string>(3) { Title };
        if (_pendingCount > 0)
            parts.Add(Loc.F("Shell.TrayPendingFmt", _pendingCount));
        if (!string.IsNullOrEmpty(_settings.Hotkey))
            parts.Add(_settings.Hotkey);
        _tray.Text = string.Join(" · ", parts);
    }

    // 托盘快捷菜单（主热键快捷项）
    void SetHotkey(string id) => TrySetSlot(HkSlot.Main, id);

    void SyncHotkeyChecks()
    {
        if (_hotkeyRoot == null) return;
        foreach (var raw in _hotkeyRoot.Items)
            if (raw is MenuItem item && item.Tag is string tag)
                item.IsChecked = tag == _settings.Hotkey;
    }

    /// <summary>工具页/通用托盘气泡警告</summary>
    public void ShowTrayWarning(string msg) =>
        ShowTrayWarning(Loc.Get("AppTitle"), msg);

    public void ShowTrayWarning(string title, string msg)
    {
        _trayBalloonClick = null;
        _trayBalloonIsReminder = false; // 警告气泡替换当前气泡后，旧提醒不再随其关闭推进
        _trayBalloonShownAt = Environment.TickCount64;
        _tray?.ShowBalloonTip(4000, title, msg, TrayBalloonIcon.Warning);
    }

    public void ShowTrayInfo(string title, string msg, Action? onClick = null)
    {
        _trayBalloonClick = onClick;
        _trayBalloonIsReminder = false;
        _trayBalloonShownAt = Environment.TickCount64;
        _tray?.ShowBalloonTip(3000, title, msg, TrayBalloonIcon.Info);
    }
}

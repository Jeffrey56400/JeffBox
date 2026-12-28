using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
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
    MenuItem? _trayHwMonitorItem;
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
        // Win32 NIN_BALLOONUSERCLICK 之后系统不会再补发 NIN_BALLOONHIDE/TIMEOUT，
        // 不能置残留忽略标志（否则会吞掉下一枚提醒气泡的手动关闭事件）
        bool wasReminder = _trayBalloonIsReminder;
        _trayBalloonIsReminder = false;
        var act = _trayBalloonClick;
        _trayBalloonClick = null;
        if (act != null)
        {
            act();
            // 提醒气泡被点击后若已提升为窗口横幅，就不再立即结束它（用户还要与横幅交互）
            if (!wasReminder || BannerHost.Visibility != Visibility.Visible)
                DismissCurrentReminder();
        }
        else
        {
            ShowFromTray();
        }
    }

    void OnTrayBalloonClosed()
    {
        // 关闭消息不带气泡身份：新气泡刚替换旧气泡时紧接着到达的关闭，属于被替换的那一枚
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
        tabTodo.Click += (_, _) => { CloseOverlaysBeforeToolSwitch(); SwitchTool(ToolTab.Todo); ShowFromTray(); };

        var tabMd = new MenuItem { Header = Loc.Get("NavMd") };
        tabMd.Click += (_, _) => { CloseOverlaysBeforeToolSwitch(); SwitchTool(ToolTab.Md); ShowFromTray(); };

        var tabLaunch = new MenuItem { Header = Loc.Get("NavLaunch") };
        tabLaunch.Click += (_, _) => { CloseOverlaysBeforeToolSwitch(); SwitchTool(ToolTab.Launch); ShowFromTray(); };

        _trayHwMonitorItem = new MenuItem
        {
            Header = Loc.Get("Shell.TrayHwMonitor"),
            IsCheckable = true,
            IsChecked = _settings.HwMonitorEnabled,
        };
        _trayHwMonitorItem.Click += (_, _) => ToggleHwMonitor();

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
            if (_trayHwMonitorItem != null)
                _trayHwMonitorItem.IsChecked = _settings.HwMonitorEnabled;
        };
        menu.Items.Add(open);
        var search = new MenuItem { Header = Loc.Get("Palette.Title") };
        search.Click += (_, _) => OpenGlobalPalette();
        menu.Items.Add(search);
        var capture = new MenuItem { Header = Loc.Get("Capture.Title") };
        capture.Click += (_, _) => OpenCapture();
        menu.Items.Add(capture);
        menu.Items.Add(RuleCommand(Loc.Get("Kit.Title"), () => OpenToolbox()));
        menu.Items.Add(RuleCommand(Loc.Get("Kit.ToolDrop"),()=>OpenDrop()));
        menu.Items.Add(RuleCommand(Loc.Get("Kit.ToolDesk"),()=>OpenToolbox("Desk")));
        var actions=RuleCommand(Loc.Get("Kit.ToolActions"),()=>OpenToolbox("Actions"));
        menu.Items.Add(actions);
        menu.Opened+=(_,_)=>actions.Visibility=_settings.Toolbox.Disabled.Contains("Actions")?Visibility.Collapsed:Visibility.Visible;
        var unlock=RuleCommand(ToolFiles.T("显示并解锁贴窗","Show and unlock references"),UnlockPins);
        var endShow=RuleCommand(ToolFiles.T("结束演示","End presentation"),StopPresentation);
        menu.Items.Add(unlock);
        menu.Items.Add(endShow);
        var restricted=new List<MenuItem>();
        menu.Closed+=(_,_)=>{
            foreach(var item in restricted)item.IsEnabled=true;
            restricted.Clear();
        };
        menu.Opened+=(_,_)=>{
            if(Presenting)
                foreach(var item in menu.Items.OfType<MenuItem>().Where(mi=>mi!=endShow && mi.IsEnabled))
                {
                    item.IsEnabled=false;
                    restricted.Add(item);
                }
            unlock.Visibility=Pins.Count>0 && !Presenting ? Visibility.Visible : Visibility.Collapsed;
            endShow.Visibility=Presenting ? Visibility.Visible : Visibility.Collapsed;
        };
        menu.Items.Add(RuleCommand(Loc.Get("Quick.Inbox"), () => ShowInbox()));
        var mini = new MenuItem { Header = Loc.Get("Focus.Mini") };
        mini.Click += (_, _) => ShowFocusBar();
        menu.Items.Add(mini);
        menu.Items.Add(new Separator());
        menu.Items.Add(tabTodo);
        menu.Items.Add(tabMd);
        menu.Items.Add(tabLaunch);
        menu.Items.Add(new Separator());
        menu.Items.Add(_trayHwMonitorItem);
        menu.Items.Add(settingsItem);
        menu.Items.Add(_trayToggleItem);
        menu.Items.Add(_hotkeyRoot);
        menu.Items.Add(new Separator());
        menu.Items.Add(exit);
        return menu;
    }

    public void ShowFromTray()
    {
        if(Presenting){_presenter?.Activate();return;}
        DismissFocusBar();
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

        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        if (wasHiddenOrMinimized)
            ApplyOpenPosition();

        BringWindowToFront();
        if (Topmost != _isAlwaysOnTop)
            Topmost = _isAlwaysOnTop;
        UpdatePinButtonState();

        // 模态弹窗或业务浮层开启期间，禁止把键盘焦点劫持到遮罩背后的输入框/编辑器/启动器
        if (Views.ThemeDialog.IsOpen)
        {
            FocusActiveThemeDialog();
        }
        else if (SettingsOverlay.Visibility == Visibility.Visible)
        {
            if (!IsDescendantOrOwnedPopup(Keyboard.FocusedElement as DependencyObject, SettingsOverlay))
                FocusSettingsOnOpen();
        }
        else if (MoveOverlay.Visibility == Visibility.Visible)
        {
            if (!IsDescendantOrOwnedPopup(Keyboard.FocusedElement as DependencyObject, MoveOverlay))
                MoveSearchBox.Focus();
        }
        else if (DetailOverlay.Visibility == Visibility.Visible)
        {
            if (!IsDescendantOrOwnedPopup(Keyboard.FocusedElement as DependencyObject, DetailOverlay))
                DetailTitleBox.Focus();
        }
        else if (_tab == ToolTab.Launch)
        {
            EnsureLaunchView().OnShown();
        }
        else if (_tab == ToolTab.Md)
        {
            EnsureMdView().FocusEditor();
        }
        else
        {
            InputBox.Focus();
        }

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

        // 兜底 1：置顶脉冲抬升 Z 序（已置顶时做 false→true 重新断言 HWND_TOPMOST，未置顶时做 true→false）
        var prevTopmost = _isAlwaysOnTop || Topmost;
        if (prevTopmost)
        {
            Topmost = false;
            Topmost = true;
        }
        else
        {
            Topmost = true;
            Topmost = false;
        }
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

    internal bool IsWindowInFrontForMainToggle()
    {
        if (!IsVisible || WindowState == WindowState.Minimized || _hwnd == IntPtr.Zero)
            return false;
        // 置顶（Pin）模式下窗口常驻于其他应用上方供对照查看：主热键应允许一键干脆收起而无需连按两次
        if (!Topmost && !WindowZOrder.IsForegroundOwnedByCurrentProcess())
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
        if (!Topmost && !WindowZOrder.IsForegroundOwnedByCurrentProcess() && !WindowZOrder.IsForegroundShellTray())
            return false;
        if (!WindowZOrder.TryGetWindowBounds(_hwnd, out var self) || self.right <= self.left || self.bottom <= self.top)
            return false;
        var above = WindowZOrder.GetVisibleBoundsAbove(_hwnd);
        return !WindowZOrder.IsOccluded(self, above);
    }

    void HideToTray(bool showTip)
    {
        if (_hwMonitorDragUnlocked)
            SetHwMonitorDragUnlock(false, restoreFocusIfOverlayActive: false);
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
        if (WindowZOrder.Decide(IsWindowInFrontForMainToggle(), sameTab: true, isMainHotkey: true) == SummonAction.Hide)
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
        if(Presenting){_tray.Text="JeffBox · "+Loc.Get("Kit.ToolPresent");return;}
        var parts = new List<string>(3) { Title };
        if (_pendingCount > 0)
            parts.Add(Loc.F("Shell.TrayPendingFmt", _pendingCount));
        if (!string.IsNullOrEmpty(_settings.Hotkey))
            parts.Add(_settings.Hotkey);
        _tray.Text = string.Join(" · ", parts);
    }

    // 托盘快捷菜单（主热键快捷项）：跨槽位重复冲突时 TrySetSlot 未弹气泡，此处补齐警告
    void SetHotkey(string id)
    {
        bool wasDup = DupInOtherSlot(HkSlot.Main, id);
        var err = TrySetSlot(HkSlot.Main, id);
        if (!string.IsNullOrEmpty(err) && wasDup)
            ShowTrayWarning(Loc.Get("HotkeyFailTitle"), err);
    }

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
        if(Presenting){_presentationWarning=(title,msg);return;}
        _trayBalloonClick = null;
        _trayBalloonIsReminder = false;
        _trayBalloonShownAt = Environment.TickCount64;
        _tray?.ShowBalloonTip(4000, title, msg, TrayBalloonIcon.Warning);
    }

    public void ShowTrayInfo(string title, string msg, Action? onClick = null)
    {
        if(Presenting)return;
        _trayBalloonClick = onClick;
        _trayBalloonIsReminder = false;
        _trayBalloonShownAt = Environment.TickCount64;
        _tray?.ShowBalloonTip(3000, title, msg, TrayBalloonIcon.Info);
    }
}

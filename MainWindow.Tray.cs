using System.Windows;
using System.Windows.Controls;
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
        _tray.DoubleClick += ShowFromTray;
        _tray.LeftClick += ShowFromTray;
        _tray.BalloonTipClicked += ShowFromTray;
        UpdateTrayText();
    }

    void DisposeTray()
    {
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
            _forceExit = true;
            Close();
        };

        var menu = new ContextMenu();
        menu.Items.Add(open);
        menu.Items.Add(new Separator());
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
        // (-32000,-32000) 假坐标、隐藏时 WindowState 只是缓存值），物理像素定位才有效
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        ApplyOpenPosition();
        Activate();
        Native.SetForegroundWindow(_hwnd);

        if (_tab == ToolTab.Launch)
            EnsureLaunchView().OnShown();
        else if (_tab == ToolTab.Md)
            EnsureMdView().FocusEditor();
        else
            InputBox.Focus();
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
        if (IsVisible && IsActive)
            HideToTray(showTip: false);
        else
            ShowFromTray();
    }

    void UpdateCloseTooltip()
        => WinCloseBtn.ToolTip = Loc.Get(_settings.MinimizeToTray ? "CloseTipTray" : "CloseTipExit");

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

    public void ShowTrayWarning(string title, string msg) =>
        _tray?.ShowBalloonTip(4000, title, msg, TrayBalloonIcon.Warning);

    public void ShowTrayInfo(string title, string msg) =>
        _tray?.ShowBalloonTip(3000, title, msg, TrayBalloonIcon.Info);
}

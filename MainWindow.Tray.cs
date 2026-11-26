using System.Windows;
using TodoApp.Services;

namespace TodoApp;

public partial class MainWindow
{
    System.Windows.Forms.NotifyIcon? _tray;
    System.Windows.Forms.ToolStripMenuItem? _trayToggleItem;
    System.Windows.Forms.ToolStripMenuItem? _hotkeyRoot;
    bool _forceExit;
    bool _trayTipShown;

    void InitTray()
    {
        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = LoadAppIcon(),
            ContextMenuStrip = BuildTrayMenu(),
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => ShowFromTray();
        _tray.MouseClick += (_, me) =>
        {
            if (me.Button == System.Windows.Forms.MouseButtons.Left)
                ShowFromTray();
        };
        _tray.BalloonTipClicked += (_, _) => ShowFromTray();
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

    System.Windows.Forms.ContextMenuStrip BuildTrayMenu()
    {
        var open = new System.Windows.Forms.ToolStripMenuItem(Loc.Get("TrayOpen"))
        {
            Font = new System.Drawing.Font("Segoe UI", 9F, System.Drawing.FontStyle.Bold),
        };
        open.Click += (_, _) => ShowFromTray();

        _trayToggleItem = new System.Windows.Forms.ToolStripMenuItem(Loc.Get("TrayMinToggle"))
        {
            CheckOnClick = true,
            Checked = _settings.MinimizeToTray,
        };
        _trayToggleItem.Click += (_, _) =>
        {
            _settings.MinimizeToTray = _trayToggleItem.Checked;
            _settings.Save();
            UpdateCloseTooltip();
            SyncCloseBehavior();
        };

        _hotkeyRoot = new System.Windows.Forms.ToolStripMenuItem(Loc.Get("TrayHotkey"));
        foreach (var name in Hotkeys.Keys)
        {
            var id = name;
            var item = new System.Windows.Forms.ToolStripMenuItem(name) { Tag = id };
            item.Click += (_, _) => SetHotkey(id);
            _hotkeyRoot.DropDownItems.Add(item);
        }
        _hotkeyRoot.DropDownItems.Add(new System.Windows.Forms.ToolStripSeparator());
        var offItem = new System.Windows.Forms.ToolStripMenuItem(Loc.Get("TrayHotkeyOff")) { Tag = "" };
        offItem.Click += (_, _) => SetHotkey("");
        _hotkeyRoot.DropDownItems.Add(offItem);
        SyncHotkeyChecks();

        var exit = new System.Windows.Forms.ToolStripMenuItem(Loc.Get("TrayExit"));
        exit.Click += (_, _) =>
        {
            _forceExit = true;
            Close();
        };

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add(open);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(_trayToggleItem);
        menu.Items.Add(_hotkeyRoot);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(exit);
        return menu;
    }

    static System.Drawing.Icon LoadAppIcon()
    {
        try
        {
            var sri = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/app.ico"));
            return new System.Drawing.Icon(sri.Stream);
        }
        catch
        {
            return System.Drawing.SystemIcons.Application;
        }
    }

    public void ShowFromTray()
    {
        // 所有呼出方式（全局热键/直达热键/托盘/快捷方式二次启动）的总入口。
        // 顺序很关键：必须先把窗口真正显示并还原成 Normal（最小化时 GetWindowRect 是
        // (-32000,-32000) 假坐标、隐藏时 WindowState 只是缓存值），物理像素定位才有效
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        ApplyOpenPosition();
        Activate();
        Native.SetForegroundWindow(_hwnd);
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
            _tray.ShowBalloonTip(2500, Loc.Get("TrayRunningTitle"), hint, System.Windows.Forms.ToolTipIcon.Info);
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

    void UpdateTrayText()
    {
        if (_tray == null) return;
        _tray.Text = string.IsNullOrEmpty(_settings.Hotkey)
            ? Title
            : $"{Title} · {_settings.Hotkey}";
    }

    // 托盘快捷菜单（主热键快捷项）
    void SetHotkey(string id) => TrySetSlot(HkSlot.Main, id);

    void SyncHotkeyChecks()
    {
        if (_hotkeyRoot != null)
            foreach (var raw in _hotkeyRoot.DropDownItems)
                if (raw is System.Windows.Forms.ToolStripMenuItem item && item.Tag is string tag)
                    item.Checked = tag == _settings.Hotkey;
    }

    /// <summary>工具页用的托盘气泡警告</summary>
    public void ShowTrayWarning(string msg)
    {
        _tray?.ShowBalloonTip(4000, Loc.Get("AppTitle"), msg, System.Windows.Forms.ToolTipIcon.Warning);
    }
}

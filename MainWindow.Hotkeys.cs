using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using TodoApp.Services;

namespace TodoApp;

public partial class MainWindow
{
    const int WM_SHOWWINDOW = 0x0018;
    const int WM_SETTINGCHANGE = 0x001A;
    const int WM_TIMECHANGE = 0x001E;
    const int WM_DISPLAYCHANGE = 0x007E;
    const int WM_SYSCOMMAND = 0x0112;
    const int WM_POWERBROADCAST = 0x0218;
    const int WM_HOTKEY = 0x0312;

    const int SC_KEYMENU = 0xF100;
    const int PBT_APMRESUMESUSPEND = 0x0007;
    const int PBT_APMRESUMEAUTOMATIC = 0x0012;

    IntPtr _hwnd;
    HwndSource? _hookSource;

    internal enum HkSlot { Main = 0, Todo = 1, Md = 2, Launch = 3, HwMonitor = 4, Search = 5, Capture = 6 }

    static readonly int[] HkIds = { 0x3230, 0x3231, 0x3232, 0x3233, 0x3234, 0x3235, 0x3236 };
    readonly bool[] _slotOk = new bool[HkIds.Length];

    internal string SlotText(HkSlot s) => s switch
    {
        HkSlot.Main => _settings.Hotkey,
        HkSlot.Todo => _settings.HotkeyTodo,
        HkSlot.Md => _settings.HotkeyMd,
        HkSlot.Launch => _settings.HotkeyLaunch,
        HkSlot.HwMonitor => _settings.HotkeyHwMonitor,
        HkSlot.Search => _settings.HotkeySearch,
        HkSlot.Capture => _settings.HotkeyCapture,
        _ => "",
    };

    void SetSlotText(HkSlot s, string v)
    {
        switch (s)
        {
            case HkSlot.Main: _settings.Hotkey = v; break;
            case HkSlot.Todo: _settings.HotkeyTodo = v; break;
            case HkSlot.Md: _settings.HotkeyMd = v; break;
            case HkSlot.Launch: _settings.HotkeyLaunch = v; break;
            case HkSlot.HwMonitor: _settings.HotkeyHwMonitor = v; break;
            case HkSlot.Search: _settings.HotkeySearch = v; break;
            case HkSlot.Capture: _settings.HotkeyCapture = v; break;
        }
    }

    internal static string SlotLabel(HkSlot s) => Loc.Get(s switch
    {
        HkSlot.Main => "HotkeyMainLabel",
        HkSlot.Todo => "HotkeyTodoLabel",
        HkSlot.Md => "HotkeyMdLabel",
        HkSlot.Launch => "HotkeyLaunchLabel",
        HkSlot.Search => "Palette.Hotkey",
        HkSlot.Capture => "Capture.Hotkey",
        _ => "HotkeyHwMonitorLabel",
    });

    /// <summary>该槽位的采集框是否正在录制热键</summary>
    bool IsSlotCapturing(HkSlot s) => s switch
    {
        HkSlot.Main => HkMain?.IsCapturing == true,
        HkSlot.Todo => HkTodo?.IsCapturing == true,
        HkSlot.Md => HkMd?.IsCapturing == true,
        HkSlot.Launch => HkLaunch?.IsCapturing == true,
        HkSlot.HwMonitor => HkHwMonitor?.IsCapturing == true,
        HkSlot.Search => HkSearch?.IsCapturing == true,
        HkSlot.Capture => HkCapture?.IsCapturing == true,
        _ => false,
    };

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            var id = (int)wParam.ToInt64();
            if (!IsEnabled || Presenting)
            {
                handled = true;
                return IntPtr.Zero;
            }
            if (id == HkIds[(int)HkSlot.Capture])
            {
                if (!IsSlotCapturing(HkSlot.Capture))
                    Dispatcher.BeginInvoke(OpenCapture);
                handled = true;
            }
            else if (id == HkIds[(int)HkSlot.Search])
            {
                if (!IsSlotCapturing(HkSlot.Search))
                    Dispatcher.BeginInvoke(OpenGlobalPalette);
                handled = true;
            }
            else if (id == HkIds[(int)HkSlot.Main])
            {
                if (!IsSlotCapturing(HkSlot.Main)) ToggleWindow();
                handled = true;
            }
            else if (id == HkIds[(int)HkSlot.Todo])
            {
                // 采集框正在录制时按下的组合是用户想录入的热键，不是呼出指令，跳过切换
                if (!IsSlotCapturing(HkSlot.Todo)) SummonTool(ToolTab.Todo);
                handled = true;
            }
            else if (id == HkIds[(int)HkSlot.Md])
            {
                if (!IsSlotCapturing(HkSlot.Md)) SummonTool(ToolTab.Md);
                handled = true;
            }
            else if (id == HkIds[(int)HkSlot.Launch])
            {
                if (!IsSlotCapturing(HkSlot.Launch)) SummonTool(ToolTab.Launch);
                handled = true;
            }
            else if (id == HkIds[(int)HkSlot.HwMonitor])
            {
                if (!IsSlotCapturing(HkSlot.HwMonitor)) ToggleHwMonitor();
                handled = true;
            }
        }
        else if (msg == WM_POWERBROADCAST)
        {
            int powerEvent = (int)(wParam.ToInt64() & 0xFFFF);
            if (powerEvent is PBT_APMRESUMEAUTOMATIC or PBT_APMRESUMESUSPEND)
            {
                _ = Dispatcher.BeginInvoke(() =>
                {
                    OnSystemResumeOrTimeChanged();
                    RefreshHwMonitorScreenList();
                    RepositionHwMonitor();
                });
            }
        }
        else if (msg == WM_TIMECHANGE)
        {
            _ = Dispatcher.BeginInvoke(OnSystemResumeOrTimeChanged);
        }
        else if (msg == WM_DISPLAYCHANGE)
        {
            _ = Dispatcher.BeginInvoke(OnDisplayChanged);
        }
        else if (msg == WM_SHOWWINDOW && wParam != IntPtr.Zero)
        {
            Win11Backdrop.SuppressNativeCaptionChrome(hwnd);
        }
        else if (msg == WM_SYSCOMMAND && ((int)wParam.ToInt64() & 0xFFF0) == SC_KEYMENU && (int)lParam.ToInt64() == ' ')
        {
            // WS_SYSMENU 已为消除 DWM 重复标题栏按钮而剥离；手动响应 Alt+Space 以保留键盘弹出系统菜单的无障碍能力
            if (IsVisible && WindowState != WindowState.Minimized)
            {
                var pt = PointToScreen(new Point(12, 44));
                Win11Backdrop.ShowSystemMenuAtPhysicalPoint(hwnd, (int)Math.Round(pt.X), (int)Math.Round(pt.Y));
            }
            handled = true;
        }
        else if (msg == WM_SETTINGCHANGE)
        {
            string? param = lParam != IntPtr.Zero ? Marshal.PtrToStringUni(lParam) : null;
            if (string.IsNullOrEmpty(param) ||
                string.Equals(param, "ImmersiveColorSet", StringComparison.OrdinalIgnoreCase))
            {
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (!Theme.RefreshSystemThemeIfNeeded())
                        ApplyWindowBackdrop();
                    SyncAccentSwatchColors();
                });
            }
        }
        return IntPtr.Zero;
    }

    internal void CloseOverlaysBeforeToolSwitch()
    {
        if (MoveOverlay.Visibility == Visibility.Visible) CloseMoveOverlay();
        if (DetailOverlay.Visibility == Visibility.Visible) CloseDetail();
        if (SettingsOverlay.Visibility == Visibility.Visible) CloseSettings();
    }

    /// <summary>工具直达：未在最前→切换并呼出；在最前且就是目标页→收起；在最前但在其他页→切换。
    /// 必须在切换并聚焦目标工具页之前先收起各浮层，避免 CloseDetail/CloseSettings 把刚授予新页的焦点抢回旧控件。</summary>
    void SummonTool(ToolTab tab)
    {
        var action = WindowZOrder.Decide(IsWindowInFront(), sameTab: tab == _tab, isMainHotkey: false);
        CloseOverlaysBeforeToolSwitch();
        switch (action)
        {
            case SummonAction.BringToFront:
                SwitchTool(tab);
                ShowFromTray();
                break;
            case SummonAction.Hide:
                HideToTray(showTip: false);
                break;
            case SummonAction.SwitchTab:
                SwitchTool(tab);
                break;
        }
    }

    void InitHotkeyBoxes()
    {
        HkMain.LabelKey = "HotkeyMainLabel";
        HkTodo.LabelKey = "HotkeyTodoLabel";
        HkMd.LabelKey = "HotkeyMdLabel";
        HkLaunch.LabelKey = "HotkeyLaunchLabel";
        HkHwMonitor.LabelKey = "HotkeyHwMonitorLabel";
        HkMain.Apply += t => TrySetSlot(HkSlot.Main, t);
        HkTodo.Apply += t => TrySetSlot(HkSlot.Todo, t);
        HkMd.Apply += t => TrySetSlot(HkSlot.Md, t);
        HkLaunch.Apply += t => TrySetSlot(HkSlot.Launch, t);
        HkSearch.Apply += t => TrySetSlot(HkSlot.Search, t);
        HkSearch.Disable += () => TrySetSlot(HkSlot.Search, "");
        HkSearch.ShouldSwallow = t => DupInOtherSlot(HkSlot.Search, t);
        HkCapture.Apply += t => TrySetSlot(HkSlot.Capture, t);
        HkCapture.Disable += () => TrySetSlot(HkSlot.Capture, "");
        HkCapture.ShouldSwallow = t => DupInOtherSlot(HkSlot.Capture, t);
        HkHwMonitor.Apply += t => TrySetSlot(HkSlot.HwMonitor, t);
        HkMain.Disable += () => TrySetSlot(HkSlot.Main, "");
        HkTodo.Disable += () => TrySetSlot(HkSlot.Todo, "");
        HkMd.Disable += () => TrySetSlot(HkSlot.Md, "");
        HkLaunch.Disable += () => TrySetSlot(HkSlot.Launch, "");
        HkHwMonitor.Disable += () => TrySetSlot(HkSlot.HwMonitor, "");
        // 捕获时吞掉与自己其他槽位重复的组合，避免按键真实触发那个槽
        HkMain.ShouldSwallow = t => DupInOtherSlot(HkSlot.Main, t);
        HkTodo.ShouldSwallow = t => DupInOtherSlot(HkSlot.Todo, t);
        HkMd.ShouldSwallow = t => DupInOtherSlot(HkSlot.Md, t);
        HkLaunch.ShouldSwallow = t => DupInOtherSlot(HkSlot.Launch, t);
        HkHwMonitor.ShouldSwallow = t => DupInOtherSlot(HkSlot.HwMonitor, t);
    }

    internal bool DupInOtherSlot(HkSlot self, string text) =>
        !string.IsNullOrEmpty(text) && Enum.GetValues<HkSlot>().Any(o =>
            o != self && SlotText(o).Equals(text, StringComparison.OrdinalIgnoreCase));

    static bool SkipHotkeysInSandbox =>
        AppPaths.IsSandbox && Environment.GetEnvironmentVariable("JEFFBOX_HOTKEYS") != "1";

    /// <summary>注册槽位当前热键（不落盘）。空串视为成功停用。</summary>
    bool RegisterSlot(HkSlot s)
    {
        if (SkipHotkeysInSandbox)
        {
            _slotOk[(int)s] = false;
            return true;
        }
        var id = HkIds[(int)s];
        Native.UnregisterHotKey(_hwnd, id);
        var text = SlotText(s);
        if (string.IsNullOrEmpty(text))
        {
            _slotOk[(int)s] = false;
            return true;
        }
        if (!HotkeyInfo.TryParse(text, out var mods, out var vk))
        {
            _slotOk[(int)s] = false;
            return false;
        }
        _slotOk[(int)s] = Native.RegisterHotKey(_hwnd, id, mods | Native.MOD_NOREPEAT, vk);
        return _slotOk[(int)s];
    }

    void ApplyAllHotkeys()
    {
        if (SkipHotkeysInSandbox)
        {
            RefreshHotkeyUi();
            SyncHotkeyChecks();
            return;
        }
        foreach (HkSlot s in Enum.GetValues<HkSlot>())
            RegisterSlot(s);
        var main = SlotText(HkSlot.Main);
        if (!_slotOk[(int)HkSlot.Main] && !string.IsNullOrEmpty(main))
            ShowTrayWarning(Loc.Get("HotkeyFailTitle"), HotkeyInfo.ConflictHint(main));
        RefreshHotkeyUi();
        SyncHotkeyChecks();
    }

    void UnregisterAllHotkeys()
    {
        if (!SkipHotkeysInSandbox)
            foreach (var id in HkIds)
                Native.UnregisterHotKey(_hwnd, id);
        _hookSource?.RemoveHook(WndProc);
        _hookSource = null;
    }

    /// <summary>
    /// 用户录入后尝试启用。失败时回滚旧热键并恢复注册（回滚后 _slotOk 会变回 true，
    /// 判定必须用返回值）。返回 null 表示成功，否则返回给用户看的原因。
    /// </summary>
    internal string? TrySetSlot(HkSlot s, string text)
    {
        // 一个组合只能绑一个功能：先查其他槽位
        if (!string.IsNullOrEmpty(text))
            foreach (HkSlot o in Enum.GetValues<HkSlot>())
                if (o != s && SlotText(o).Equals(text, StringComparison.OrdinalIgnoreCase))
                    return Loc.F("HotkeySlotDupFmt", SlotLabel(o));

        var old = SlotText(s);
        SetSlotText(s, text);
        if (RegisterSlot(s))
        {
            _settings.Save();
            RefreshHotkeyUi();
            SyncHotkeyChecks();
            return null;
        }

        SetSlotText(s, old);
        RegisterSlot(s); // 恢复旧热键，保证原有功能不被打断
        _settings.Save();
        RefreshHotkeyUi();
        SyncHotkeyChecks();

        var reason = HotkeyInfo.ConflictHint(text);
        if (s == HkSlot.Main)
            ShowTrayWarning(Loc.Get("HotkeyFailTitle"), reason);
        return reason;
    }

    void RefreshHotkeyUi()
    {
        UpdateTrayText();
        UpdateHotkeyPill();
        UpdateFirstRunGuideText();
        HkMain?.SetHotkey(SlotText(HkSlot.Main), _slotOk[(int)HkSlot.Main]);
        HkTodo?.SetHotkey(SlotText(HkSlot.Todo), _slotOk[(int)HkSlot.Todo]);
        HkMd?.SetHotkey(SlotText(HkSlot.Md), _slotOk[(int)HkSlot.Md]);
        HkLaunch?.SetHotkey(SlotText(HkSlot.Launch), _slotOk[(int)HkSlot.Launch]);
        HkSearch?.SetHotkey(SlotText(HkSlot.Search), _slotOk[(int)HkSlot.Search]);
        HkCapture?.SetHotkey(SlotText(HkSlot.Capture), _slotOk[(int)HkSlot.Capture]);
        CaptureBtn.ToolTip = Loc.Get("Capture.Title") +
            (_slotOk[(int)HkSlot.Capture] ? "  " + _settings.HotkeyCapture : "");
        HkHwMonitor?.SetHotkey(SlotText(HkSlot.HwMonitor), _slotOk[(int)HkSlot.HwMonitor]);
    }

    void UpdateHotkeyPill()
    {
        var id = _settings.Hotkey;
        var has = !string.IsNullOrEmpty(id);
        HotkeyPillText.Text = has ? id : "";
        HotkeyPill.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        HotkeyPill.ToolTip = has && !_slotOk[(int)HkSlot.Main]
            ? HotkeyInfo.ConflictHint(id)
            : Loc.Get("HotkeyPillTip");
    }
}

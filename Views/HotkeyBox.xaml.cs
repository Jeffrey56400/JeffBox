using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TodoApp.Services;

namespace TodoApp.Views;
using UserControl = System.Windows.Controls.UserControl;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using Brush = System.Windows.Media.Brush;

/// <summary>
/// 热键捕获框：点选后按下组合键即录入。内建低级键盘钩子——
/// 被其他程序注册为全局热键的组合（普通 KeyDown 收不到）也能捕获；
/// 录入失败时观察 800ms 内的前台变化，给出"谁响应了按键"的实证提示。
/// 注册/持久化由宿主通过 Apply / Disable 事件完成。
/// </summary>
public partial class HotkeyBox : UserControl
{
    /// <summary>宿主尝试启用组合；返回 null 表示成功，否则返回给用户看的失败原因</summary>
    public event Func<string, string?>? Apply;
    /// <summary>宿主停用此槽位</summary>
    public event Action? Disable;
    /// <summary>宿主判断组合是否应被钩子吞掉（如与自己其他槽位重复，避免按键触发那个槽）</summary>
    public Func<string, bool>? ShouldSwallow { get; set; }

    public string Hotkey { get; private set; } = "";

    /// <summary>采集框是否正在录制（键盘焦点在框内且可见）；宿主据此跳过本槽位的热键动作</summary>
    internal bool IsCapturing => Box.IsKeyboardFocused && IsVisible;

    string _labelKey = "HotkeyMainLabel";

    // 低级键盘钩子
    Native.LowLevelKeyboardProc? _llProc;
    IntPtr _llHook;
    int _captureGen;
    readonly HashSet<int> _pressedVks = new();
    readonly HashSet<int> _swallowedVks = new();
    uint _fgPidBefore;      // 按键分发前的前台进程（响应者取证基准）
    bool _comboPending;     // 本次按下已交给宿主处理（失败时启动取证）

    readonly DispatcherTimer _responderTimer = new() { Interval = TimeSpan.FromMilliseconds(800) };
    string? _conflictBase;  // 取证前的冲突文案

    public HotkeyBox()
    {
        InitializeComponent();
        _responderTimer.Tick += (_, _) => CheckResponder();
        Unloaded += (_, _) => ForceStopCapture();
        Box.PreviewKeyUp += Box_PreviewKeyUp;
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is false) ForceStopCapture();
        };
    }

    public string LabelKey
    {
        get => _labelKey;
        set
        {
            _labelKey = value;
            UpdateLabel();
        }
    }

    void UpdateLabel()
    {
        LabelText.Text = Loc.Get(_labelKey);
        // 主热键标签缩短后，完整含义放悬浮提示
        LabelText.ToolTip = _labelKey == "HotkeyMainLabel" ? Loc.Get("HotkeyPillTip") : null;
        System.Windows.Automation.AutomationProperties.SetName(
            Box, Loc.F("Controls.HotkeyBoxName", LabelText.Text));
        System.Windows.Automation.AutomationProperties.SetName(
            OffBtn, Loc.F("Controls.HotkeyOffName", LabelText.Text));
    }

    /// <summary>宿主回填：当前组合与注册结果</summary>
    public void SetHotkey(string text, bool registered)
    {
        Hotkey = text;
        _lastRegistered = registered;
        if (!Box.IsKeyboardFocused)
            ComboText.Text = string.IsNullOrEmpty(text) ? Loc.Get("HotkeyCapture") : text;
        if (string.IsNullOrEmpty(text))
        {
            StatusText.Text = Loc.Get("HotkeyOffStatus");
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSub");
        }
        else if (registered)
        {
            StatusText.Text = Loc.Get("HotkeyOk");
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Success");
        }
        else
        {
            StatusText.Text = HotkeyInfo.ConflictHint(text);
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
        }
    }

    public void RefreshLocale()
    {
        UpdateLabel();
        OffBtn.Content = Loc.Get("Off");
        if (!Box.IsKeyboardFocused) SetHotkey(Hotkey, _lastRegistered);
        else StatusText.Text = Loc.Get("HotkeyCancelHint");
    }

    bool _lastRegistered;

    // ---------- 捕获 ----------

    void Box_Click(object sender, MouseButtonEventArgs e) => Box.Focus();

    void Box_FocusChanged(object sender, RoutedEventArgs e)
    {
        var focused = Box.IsKeyboardFocused && IsVisible;
        Box.SetResourceReference(Border.BorderBrushProperty, focused ? "Accent" : "Line");
        FocusStrip.Height = focused ? 2.0 : 1.0;
        FocusStrip.SetResourceReference(Border.BackgroundProperty, focused ? "Accent" : "InputBottomIdle");
        if (focused)
        {
            _comboPending = false;
            _responderTimer.Stop();
            InstallHook();
            ComboText.Text = string.IsNullOrEmpty(Hotkey) ? Loc.Get("HotkeyCapture") : Hotkey;
            StatusText.Text = Loc.Get("HotkeyCancelHint");
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSub");
        }
        else
        {
            RemoveHook();
            if (!_comboPending)
                SetHotkey(Hotkey, _lastRegistered);
        }
    }

    void ForceStopCapture()
    {
        _captureGen++;
        RemoveHook();
        _comboPending = false;
        _responderTimer.Stop();
        Box.SetResourceReference(Border.BorderBrushProperty, "Line");
        FocusStrip.Height = 1.0;
        FocusStrip.SetResourceReference(Border.BackgroundProperty, "InputBottomIdle");
        SetHotkey(Hotkey, _lastRegistered);
    }

    // 兜底采集：LL 钩子可能被系统因回调超时静默摘除（句柄不会清零），此时这里是唯一采集路径。
    // 钩子健在时它已先处理过本键（键码在 _pressedVks 中），跳过以免重复录入
    void Box_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        // Esc 永远放行给退出捕获：钩子失效时不能连退出都做不到
        if (!e.IsRepeat && key == Key.Escape) { ExitCapture(); return; }
        if (e.IsRepeat || IsModifier(key)) return;
        var vk = KeyInterop.VirtualKeyFromKey(key);
        if (_llHook != IntPtr.Zero && _pressedVks.Contains(vk)) return;
        ApplyCaptured(HotkeyInfo.Format(Keyboard.Modifiers, key), 0);
    }

    // WPF 收到键起也清掉键码：钩子被系统摘除后收不到 KEYUP，
    // 残留的键码会让兜底误判"钩子已处理过本键"而放弃采集
    void Box_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        _pressedVks.Remove(KeyInterop.VirtualKeyFromKey(key));
    }

    static bool IsModifier(Key k) =>
        k is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System;

    static bool IsModifierVk(int vk) =>
        vk is 0x10 or 0x11 or 0x12
            or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5
            or 0x5B or 0x5C;

    static ModifierKeys BuildMods(bool ctrl, bool alt, bool shift, bool win)
    {
        var mods = ModifierKeys.None;
        if (ctrl) mods |= ModifierKeys.Control;
        if (alt) mods |= ModifierKeys.Alt;
        if (shift) mods |= ModifierKeys.Shift;
        if (win) mods |= ModifierKeys.Windows;
        return mods;
    }

    void ExitCapture() => Box.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));

    // ---------- 低级键盘钩子 ----------

    void InstallHook()
    {
        // 重装前先卸掉旧句柄：钩子可能已被系统静默摘除但句柄仍非零，
        // 沿用旧句柄会让采集在本次聚焦内永久失效
        if (_llHook != IntPtr.Zero)
        {
            Native.UnhookWindowsHookEx(_llHook);
            _llHook = IntPtr.Zero;
            _llProc = null;
        }
        _captureGen++;
        _pressedVks.Clear();
        _swallowedVks.Clear();
        _llProc = HookProc;
        _llHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _llProc,
            Native.GetModuleHandle(null), 0);
    }

    void RemoveHook()
    {
        _pressedVks.Clear();
        _swallowedVks.Clear();
        if (_llHook == IntPtr.Zero) return;
        Native.UnhookWindowsHookEx(_llHook);
        _llHook = IntPtr.Zero;
        _llProc = null;
    }

    IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var msg = wParam.ToInt32();
            if (msg == Native.WM_KEYUP || msg == Native.WM_SYSKEYUP)
            {
                var vk = Marshal.ReadInt32(lParam);
                _pressedVks.Remove(vk);
                if (_swallowedVks.Remove(vk))
                    return (IntPtr)1;
            }
            else if (msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN)
            {
                var vk = Marshal.ReadInt32(lParam);
                // 修饰键与连发不触发 Dispatcher.BeginInvoke，避免长按刷队列
                if (IsModifierVk(vk))
                    return Native.CallNextHookEx(_llHook, code, wParam, lParam);
                if (!_pressedVks.Add(vk))
                    return _swallowedVks.Contains(vk)
                        ? (IntPtr)1
                        : Native.CallNextHookEx(_llHook, code, wParam, lParam);

                var key = KeyInterop.KeyFromVirtualKey(vk);
                if (IsModifier(key))
                    return Native.CallNextHookEx(_llHook, code, wParam, lParam);

                var ctrl = (Native.GetAsyncKeyState(0x11) & 0x8000) != 0;
                var alt = (Native.GetAsyncKeyState(0x12) & 0x8000) != 0;
                var shift = (Native.GetAsyncKeyState(0x10) & 0x8000) != 0;
                var win = (Native.GetAsyncKeyState(0x5B) & 0x8000) != 0 ||
                          (Native.GetAsyncKeyState(0x5C) & 0x8000) != 0;
                // 分发前记下前台进程——若随后变化，说明有程序响应了这次按键
                var fg = Native.GetForegroundWindow();
                uint pidBefore = 0;
                if (fg != IntPtr.Zero) Native.GetWindowThreadProcessId(fg, ref pidBefore);

                // Esc 和与自家其他槽位重复的组合吞掉：前者只退出捕获不关浮层，
                // 后者避免按键真的触发那个槽（窗口被切走/收起）
                var swallow = false;
                if (key == Key.Escape)
                {
                    swallow = true;
                }
                else
                {
                    var text = HotkeyInfo.Format(BuildMods(ctrl, alt, shift, win), key);
                    if (text != null && ShouldSwallow?.Invoke(text) == true) swallow = true;
                }
                if (swallow) _swallowedVks.Add(vk);

                // 外部软件占用的组合不吞：放行分发，才能观察"谁响应了按键"取证
                var gen = _captureGen;
                Dispatcher.BeginInvoke(() => HandleKey(gen, vk, ctrl, alt, shift, win, pidBefore));
                if (swallow) return (IntPtr)1;
            }
        }
        return Native.CallNextHookEx(_llHook, code, wParam, lParam);
    }

    void HandleKey(int gen, int vk, bool ctrl, bool alt, bool shift, bool win, uint pidBefore)
    {
        if (gen != _captureGen || !IsVisible || !IsLoaded) return;
        var key = KeyInterop.KeyFromVirtualKey(vk);
        if (key == Key.Escape) { ExitCapture(); return; }
        if (IsModifier(key)) return;

        ApplyCaptured(HotkeyInfo.Format(BuildMods(ctrl, alt, shift, win), key), pidBefore);
    }

    void ApplyCaptured(string? text, uint pidBefore)
    {
        if (text == null)
        {
            StatusText.Text = Loc.Get("HotkeyBadKey");
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
            return;
        }
        var (valid, reason) = HotkeyInfo.Validate(text);
        if (!valid)
        {
            ComboText.Text = text;
            StatusText.Text = reason;
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
            return;
        }
        var err = Apply?.Invoke(text);
        if (err == null)
        {
            _comboPending = false;
            _responderTimer.Stop();
            Hotkey = text;
            _lastRegistered = true;
            ComboText.Text = text;
            StatusText.Text = Loc.Get("HotkeyOk");
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Success");
            return;
        }

        // 注册失败：先显示宿主给的/知识库提示，800ms 内观察是否有程序响应这次按键
        _lastRegistered = false;
        ComboText.Text = text;
        _conflictBase = err;
        StatusText.Text = _conflictBase;
        StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
        _fgPidBefore = pidBefore;
        _comboPending = true;
        _responderTimer.Stop();
        _responderTimer.Start();
    }

    void CheckResponder()
    {
        _responderTimer.Stop();
        if (!_comboPending || _conflictBase == null) return;
        _comboPending = false;

        var fg = Native.GetForegroundWindow();
        uint pidNow = 0;
        if (fg == IntPtr.Zero) return;
        Native.GetWindowThreadProcessId(fg, ref pidNow);
        if (pidNow == 0 || pidNow == _fgPidBefore) return;

        try
        {
            using var p = Process.GetProcessById((int)pidNow);
            if (p.Id == Environment.ProcessId) return;
            var desc = p.ProcessName;
            try
            {
                var vi = p.MainModule?.FileVersionInfo;
                if (!string.IsNullOrWhiteSpace(vi?.FileDescription))
                    desc = vi!.FileDescription!.Trim();
            }
            catch { /* 系统进程无权限读模块信息 */ }
            StatusText.Text = _conflictBase + "\n" + Loc.F("HotkeyResponderFmt", desc);
        }
        catch { /* 进程已退出 */ }
    }

    void OffBtn_Click(object sender, RoutedEventArgs e)
    {
        _comboPending = false;
        _responderTimer.Stop();
        Disable?.Invoke();
    }
}

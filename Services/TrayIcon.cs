using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;

namespace TodoApp.Services;

public enum TrayBalloonIcon
{
    None = 0,
    Info = 1,
    Warning = 2,
    Error = 3,
}

/// <summary>
/// 纯 Win32 Shell_NotifyIconW + WPF ContextMenu 系统托盘封装，零 WinForms/Drawing 依赖。
/// 支持左键/双击唤出、右键主题化菜单、气泡通知、Explorer 重启重建及 GDI 图标句柄释放。
/// </summary>
public sealed class TrayIcon : IDisposable
{
    const int WM_APP = 0x8000;
    const int WM_TRAYICON = WM_APP + 1;
    const int WM_LBUTTONUP = 0x0202;
    const int WM_LBUTTONDBLCLK = 0x0203;
    const int WM_RBUTTONUP = 0x0205;
    const int NIN_BALLOONUSERCLICK = 0x0405;

    const int NIM_ADD = 0x0;
    const int NIM_MODIFY = 0x1;
    const int NIM_DELETE = 0x2;

    const int NIF_MESSAGE = 0x1;
    const int NIF_ICON = 0x2;
    const int NIF_TIP = 0x4;
    const int NIF_INFO = 0x10;

    const int WS_EX_TOOLWINDOW = 0x00000080;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NOTIFYICONDATAW
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public int uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern bool Shell_NotifyIconW(int dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint PrivateExtractIconsW(string lpszFile, int nIconIndex, int cxIcon, int cyIcon,
        IntPtr[] phicon, uint[] piconid, uint nIcons, uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern uint ExtractIconExW(string lpszFile, int nIconIndex,
        out IntPtr phiconLarge, out IntPtr phiconSmall, uint nIcons);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    readonly HwndSource _hwndSource;
    readonly uint _taskbarCreatedMsg;
    IntPtr _hIcon;
    bool _ownsIcon;
    string _text = "";
    bool _visible;
    bool _added;
    bool _disposed;

    public ContextMenu? ContextMenu { get; set; }

    public string Text
    {
        get => _text;
        set
        {
            var v = value ?? "";
            if (v.Length > 127) v = v[..127];
            if (_text == v) return;
            _text = v;
            if (_added && !_disposed)
            {
                var nid = CreateData();
                nid.uFlags = NIF_TIP;
                nid.szTip = _text;
                Shell_NotifyIconW(NIM_MODIFY, ref nid);
            }
        }
    }

    public bool Visible
    {
        get => _visible;
        set
        {
            if (_visible == value || _disposed) return;
            _visible = value;
            if (value) AddIcon();
            else DeleteIcon();
        }
    }

    public event Action? LeftClick;
    public event Action? DoubleClick;
    public event Action? BalloonTipClicked;

    public TrayIcon()
    {
        var p = new HwndSourceParameters("JeffBoxTrayHost")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ExtendedWindowStyle = WS_EX_TOOLWINDOW,
        };
        _hwndSource = new HwndSource(p);
        _hwndSource.AddHook(WndProc);
        _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");
        (_hIcon, _ownsIcon) = LoadExeIcon();
    }

    public void ShowBalloonTip(int timeoutMs, string title, string text, TrayBalloonIcon icon = TrayBalloonIcon.Info)
    {
        if (_disposed || !_added) return;
        var nid = CreateData();
        nid.uFlags = NIF_INFO;
        nid.szInfoTitle = Clamp(title, 63);
        nid.szInfo = Clamp(text, 255);
        nid.uTimeoutOrVersion = Math.Clamp(timeoutMs, 1000, 30000);
        nid.dwInfoFlags = (int)icon;
        Shell_NotifyIconW(NIM_MODIFY, ref nid);
    }

    void AddIcon()
    {
        if (_disposed || _added) return;
        var nid = CreateData();
        nid.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
        nid.uCallbackMessage = WM_TRAYICON;
        nid.hIcon = _hIcon;
        nid.szTip = _text;
        _added = Shell_NotifyIconW(NIM_ADD, ref nid);
    }

    void DeleteIcon()
    {
        if (!_added) return;
        var nid = CreateData();
        Shell_NotifyIconW(NIM_DELETE, ref nid);
        _added = false;
    }

    NOTIFYICONDATAW CreateData() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _hwndSource.Handle,
        uID = 1,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_TRAYICON)
        {
            int ev = (int)(lParam.ToInt64() & 0xFFFF);
            switch (ev)
            {
                case WM_LBUTTONUP:
                    LeftClick?.Invoke();
                    handled = true;
                    break;
                case WM_LBUTTONDBLCLK:
                    DoubleClick?.Invoke();
                    handled = true;
                    break;
                case WM_RBUTTONUP:
                    OpenContextMenu();
                    handled = true;
                    break;
                case NIN_BALLOONUSERCLICK:
                    BalloonTipClicked?.Invoke();
                    handled = true;
                    break;
            }
        }
        else if (_taskbarCreatedMsg != 0 && msg == (int)_taskbarCreatedMsg && _visible)
        {
            // Explorer 重启后重注册托盘图标
            _added = false;
            AddIcon();
        }
        return IntPtr.Zero;
    }

    void OpenContextMenu()
    {
        if (ContextMenu == null || _disposed) return;
        // 必须先把消息宿主置于前台，点击菜单外区域时 WPF 弹层才会自动失焦关闭
        TodoApp.Native.SetForegroundWindow(_hwndSource.Handle);
        ContextMenu.Placement = PlacementMode.MousePoint;
        ContextMenu.IsOpen = true;
    }

    static string Clamp(string? s, int maxLen)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Length <= maxLen ? s : s[..maxLen];
    }

    static (IntPtr Handle, bool Owned) LoadExeIcon()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                int cx = TodoApp.Native.GetSystemMetrics(49); // SM_CXSMICON
                int cy = TodoApp.Native.GetSystemMetrics(50); // SM_CYSMICON
                if (cx <= 0) cx = 16;
                if (cy <= 0) cy = 16;
                var hIcons = new IntPtr[1];
                var ids = new uint[1];
                uint n = PrivateExtractIconsW(exe, 0, cx, cy, hIcons, ids, 1, 0);
                if (n >= 1 && hIcons[0] != IntPtr.Zero)
                    return (hIcons[0], true);

                if (ExtractIconExW(exe, 0, out var large, out var small, 1) > 0)
                {
                    if (large != IntPtr.Zero) DestroyIcon(large);
                    if (small != IntPtr.Zero) return (small, true);
                }
            }
        }
        catch { }
        return (LoadIconW(IntPtr.Zero, (IntPtr)32512), false); // IDI_APPLICATION 共享句柄不可 DestroyIcon
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (ContextMenu != null)
        {
            ContextMenu.IsOpen = false;
            ContextMenu = null;
        }
        DeleteIcon();
        if (_ownsIcon && _hIcon != IntPtr.Zero)
        {
            DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }
        _hwndSource.RemoveHook(WndProc);
        _hwndSource.Dispose();
    }
}

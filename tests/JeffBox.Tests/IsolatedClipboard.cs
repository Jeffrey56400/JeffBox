using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace JeffBox.Tests;

/// <summary>Optional integration tests on a private, non-interactive window station.
/// The station and desktop are owned for the entire lifetime of the test host.</summary>
internal static class IsolatedClipboard
{
    const uint MaximumAllowed = 0x02000000;
    static string StationName = "JeffBoxQA-" + Guid.NewGuid().ToString("N");
    static nint _station;
    static nint _desktop;

    [DllImport("user32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern nint CreateWindowStationW(string name, uint flags, uint access, nint security);
    [DllImport("user32", SetLastError = true)]
    static extern bool SetProcessWindowStation(nint station);
    [DllImport("user32")]
    static extern nint GetProcessWindowStation();
    [DllImport("user32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern nint CreateDesktopW(string name, nint device, nint mode, uint flags, uint access, nint security);
    [DllImport("user32", SetLastError = true)]
    static extern bool SetThreadDesktop(nint desktop);
    [DllImport("user32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool GetUserObjectInformationW(nint obj, int index, StringBuilder result, uint size, out uint needed);

    [DllImport("user32")]
    static extern int CountClipboardFormats();

    internal static void Start()
    {
        var current = GetProcessWindowStation();
        var name = new StringBuilder(128);
        if (!Environment.UserInteractive && System.Diagnostics.Process.GetCurrentProcess().SessionId == 0 &&
            GetUserObjectInformationW(current, 2, name, 256, out _) &&
            name.ToString().StartsWith("Service-", StringComparison.OrdinalIgnoreCase) && CountClipboardFormats() == 0)
        {
            _station = current;
            StationName = name.ToString();
            VerifyStation();
            return;
        }
        _station = CreateWindowStationW(StationName, 0, MaximumAllowed, 0);
        if (_station == 0 || !SetProcessWindowStation(_station)) throw new Win32Exception(Marshal.GetLastWin32Error());
        _desktop = CreateDesktopW("JeffBoxTests", 0, 0, 0, MaximumAllowed, 0);
        if (_desktop == 0 || !SetThreadDesktop(_desktop)) throw new Win32Exception(Marshal.GetLastWin32Error());
        VerifyStation();
    }

    internal static void VerifyStation()
    {
        var name = new StringBuilder(128);
        if (_station == 0 || GetProcessWindowStation() != _station ||
            !GetUserObjectInformationW(_station, 2, name, 256, out _) ||
            !string.Equals(StationName, name.ToString(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Clipboard test requires its private window station.");
    }
}

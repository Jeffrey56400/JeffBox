using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace TodoApp.Services;

internal enum TargetAvailability { Ready, Missing, Timeout, ExistingWindow }

internal sealed record WindowMatch(int ProcessId, IntPtr Handle, string Executable, long StartedUtc);

internal sealed record WorkspaceCheck(TargetAvailability State, WindowMatch? Window = null);

internal static class WorkspacePreflight
{
    // A slow UNC drive can outlive a timeout. Bound the number of outstanding OS calls as well.
    static readonly SemaphoreSlim Slots = new(4);

    public static async Task<WorkspaceCheck> CheckAsync(LaunchItem? item, CancellationToken token,
        Func<string,WindowMatch?>? find = null)
    {
        token.ThrowIfCancellationRequested();
        if (item == null) return new(TargetAvailability.Missing);
        string path = item.Path, work = item.WorkingDir, arguments = item.Arguments;
        if (!await Slots.WaitAsync(TimeSpan.FromSeconds(1),token).ConfigureAwait(false))
            return new(TargetAvailability.Timeout);
        var probe = Task.Run(() =>
        {
            try
            {
                var kind = LauncherTarget.Classify(path, out _, out var executable);
                if (kind is LaunchTargetKind.Empty or LaunchTargetKind.Invalid ||
                    !string.IsNullOrWhiteSpace(work) &&
                    !Directory.Exists(Environment.ExpandEnvironmentVariables(LauncherTarget.UnwrapOuterQuotes(work))))
                    return new WorkspaceCheck(TargetAvailability.Missing);
                if (kind is LaunchTargetKind.File or LaunchTargetKind.PathCommand &&
                    !string.IsNullOrEmpty(executable) && Path.IsPathFullyQualified(executable) &&
                    Path.GetExtension(executable).Equals(".exe",StringComparison.OrdinalIgnoreCase) &&
                    string.IsNullOrWhiteSpace(work) && string.IsNullOrWhiteSpace(arguments))
                {
                    var match = find != null ? find(executable) : AppPaths.IsSandbox ? null : FindWindow(executable);
                    if (match != null) return new WorkspaceCheck(TargetAvailability.ExistingWindow, match);
                }
                return new WorkspaceCheck(TargetAvailability.Ready);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return new WorkspaceCheck(TargetAvailability.Missing);
            }
            finally { Slots.Release(); }
        });
        try { return await probe.WaitAsync(TimeSpan.FromSeconds(3), token).ConfigureAwait(false); }
        catch (TimeoutException) { return new(TargetAvailability.Timeout); }
    }

    static WindowMatch? FindWindow(string path)
    {
        // Only offer reuse for one visible, unambiguous same-session window with the exact executable path.
        using var current = Process.GetCurrentProcess();
        var candidates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path));
        WindowMatch? result = null;
        try
        {
            foreach (var p in candidates)
            {
                if (p.Id == current.Id || p.SessionId != current.SessionId || p.MainWindowHandle == IntPtr.Zero ||
                    !Native.IsWindowVisible(p.MainWindowHandle) ||
                    !string.Equals(p.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase)) continue;
                if (result != null) return null;
                result = new WindowMatch(p.Id,p.MainWindowHandle,path,p.StartTime.ToUniversalTime().Ticks);
            }
            return result;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
        finally { foreach (var candidate in candidates) candidate.Dispose(); }
    }

    [DllImport("user32.dll")]
    static extern bool ShowWindowAsync(IntPtr window, int command);

    internal static async Task<bool> ActivateAsync(LaunchItem item, WindowMatch expected, CancellationToken token)
    {
        if (AppPaths.IsSandbox) return false;
        var check = await CheckAsync(item,token);
        token.ThrowIfCancellationRequested();
        if (check.Window != expected) return false;
        uint pid = 0;
        Native.GetWindowThreadProcessId(expected.Handle, ref pid);
        if (pid != expected.ProcessId || !Native.IsWindowVisible(expected.Handle)) return false;
        if (Native.IsIconic(expected.Handle)) ShowWindowAsync(expected.Handle, 9);
        return Native.SetForegroundWindow(expected.Handle);
    }
}

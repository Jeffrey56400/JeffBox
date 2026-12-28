using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using static TodoApp.Services.ToolFiles;

namespace TodoApp.Services;

internal sealed record DesktopWindow(nint Handle, int ProcessId, long Started, string Program, string Caption, PixelRect Bounds, bool Maximized)
{
    public override string ToString() => Path.GetFileNameWithoutExtension(Program) + "   ·   " + Caption;
}

internal sealed record WindowSpot(string Program, string Caption, string Monitor, double X, double Y, double Width, double Height, bool Maximized);
internal sealed record LayoutPreset(string Name, List<WindowSpot> Windows)
{
    public override string ToString() => Name + "  ·  " + Windows.Count;
}
internal sealed record LayoutMove(DesktopWindow Window, PixelRect Destination, bool Maximized)
{
    public override string ToString() => $"{Window}   →   {Destination.Left}, {Destination.Top}   {Destination.Width} × {Destination.Height}";
}

internal sealed record LayoutSlot(int Number, WindowSpot Spot, PixelRect Target, DesktopWindow? Selected)
{
    internal LayoutMove? Move => Selected == null ? null : new(Selected, Target, Spot.Maximized);
    public override string ToString()
    {
        string app = Path.GetFileNameWithoutExtension(Spot.Program);
        var text = Selected == null ? T("跳过", "Skip") + " · " + Spot.Caption : Selected.Caption;
        return $"{Number:00}   {app}   ·   {text}   →   {Target.Left}, {Target.Top}   {Target.Width} × {Target.Height}";
    }
}

internal static class DesktopLayout
{
    delegate bool Callback(nint hwnd, nint lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(Callback callback, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(nint window, StringBuilder buffer, int size);
    [DllImport("user32.dll")] static extern bool IsZoomed(nint window);
    [DllImport("user32.dll")] static extern bool IsHungAppWindow(nint window);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll")] static extern nint GetShellWindow();

    internal static DesktopWindow? Describe(nint handle)
    {
        if (!Native.IsWindowVisible(handle) || handle == GetShellWindow() || Native.GetWindow(handle, 4) != 0 ||
            (Native.GetWindowLongPtr(handle, Native.GWL_EXSTYLE).ToInt64() & Native.WS_EX_TOOLWINDOW) != 0 ||
            Native.DwmGetWindowAttribute(handle, Native.DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return null;
        uint pid = 0;
        Native.GetWindowThreadProcessId(handle, ref pid);
        if (pid == 0 || (!AppPaths.IsSandbox && pid == Environment.ProcessId) ||
            AppPaths.IsSandbox && pid != Environment.ProcessId) return null;
        if (!Native.GetWindowRect(handle, out var rect) || rect.right <= rect.left || rect.bottom <= rect.top) return null;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            var path = process.MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(path)) return null;
            var title = new StringBuilder(512);
            if (GetWindowTextW(handle, title, title.Capacity) < 1) return null;
            return new(handle, (int)pid, process.StartTime.ToUniversalTime().Ticks, path, title.ToString(),
                new(rect.left, rect.top, rect.right - rect.left, rect.bottom - rect.top), IsZoomed(handle));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception or NotSupportedException) { return null; }
    }
    internal static List<DesktopWindow> Windows()
    {
        var list = new List<DesktopWindow>();
        EnumWindows((h, _) => { if (!Native.IsIconic(h) && Describe(h) is { } app) list.Add(app); return true; }, 0);
        return list;
    }

    internal static bool Same(DesktopWindow app)
    {
        uint pid = 0;
        Native.GetWindowThreadProcessId(app.Handle, ref pid);
        if (pid != app.ProcessId || !Native.IsWindowVisible(app.Handle)) return false;
        try { using var p = Process.GetProcessById((int)pid); return p.StartTime.ToUniversalTime().Ticks == app.Started; }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception) { return false; }
    }

    internal static int[] CropPercent(PixelRect window,PixelRect selection)
    {
        if(window.Width<1||window.Height<1||selection.Width<1||selection.Height<1)
            throw new InvalidDataException(Loc.Get("Actions.Stale"));
        int X(int p)=>(int)Math.Round(Math.Clamp((p-(double)window.Left)/window.Width,0,1)*100);
        int Y(int p)=>(int)Math.Round(Math.Clamp((p-(double)window.Top)/window.Height,0,1)*100);
        int x=X(selection.Left),y=Y(selection.Top);
        int width=X(selection.Left+selection.Width)-x,height=Y(selection.Top+selection.Height)-y;
        if(width<=0||height<=0)throw new InvalidDataException(T("请在所选窗口内框选更大的区域。","Draw a larger region inside the selected window."));
        return [x,y,width,height];
    }

    internal static void Activate(DesktopWindow app)
    {
        if (!Same(app)) return;
        if (Native.IsIconic(app.Handle)) ShowWindowAsync(app.Handle, 9);
        Native.SetForegroundWindow(app.Handle);
    }

    internal static WindowSpot Capture(DesktopWindow app, IReadOnlyList<MonitorDisplayInfo> monitors)
    {
        var r = app.Bounds;
        var m = MonitorPlacement.ComputeCustomOffsetFromWindowRect(monitors, r).Target;
        var w = m.WorkArea;
        if (w.Width < 1 || w.Height < 1) throw new InvalidDataException(Loc.Get("Actions.Failed"));
        return new(app.Program, app.Caption, m.DeviceName, (r.Left - w.Left) / (double)w.Width, (r.Top - w.Top) / (double)w.Height,
            r.Width / (double)w.Width, r.Height / (double)w.Height, app.Maximized);
    }

    internal static PixelRect Scale(WindowSpot location, IReadOnlyList<MonitorDisplayInfo> monitors)
    {
        var w = MonitorPlacement.SelectTarget(monitors, location.Monitor).WorkArea;
        if (w.Width < 1 || w.Height < 1 || !double.IsFinite(location.Width + location.Height + location.X + location.Y))
            throw new InvalidDataException(Loc.Get("Actions.Failed"));
        int width = Math.Clamp((int)Math.Round(Math.Clamp(location.Width, 0, 1) * w.Width), Math.Min(160, w.Width), w.Width);
        int height = Math.Clamp((int)Math.Round(Math.Clamp(location.Height, 0, 1) * w.Height), Math.Min(90, w.Height), w.Height);
        int x = w.Left + Math.Clamp((int)Math.Round(Math.Clamp(location.X, 0, 1) * w.Width), 0, w.Width - width);
        int y = w.Top + Math.Clamp((int)Math.Round(Math.Clamp(location.Y, 0, 1) * w.Height), 0, w.Height - height);
        return new(x, y, width, height);
    }

    internal static List<LayoutMove> Preview(LayoutPreset preset, IReadOnlyList<DesktopWindow> windows, IReadOnlyList<MonitorDisplayInfo> monitors)
    {
        return Plan(preset, windows, monitors).Select(s => s.Move).OfType<LayoutMove>().ToList();
    }

    internal static List<LayoutSlot> Tile(IReadOnlyList<DesktopWindow> windows, MonitorDisplayInfo monitor, bool stacked)
    {
        if (windows.Count is < 2 or > 4 || windows.Select(w => w.Handle).Distinct().Count() != windows.Count)
            throw new InvalidDataException(T("请选择 2 到 4 个不同窗口。", "Select two to four distinct windows."));
        var r = monitor.WorkArea;
        if (r.Width < 320 || r.Height < 180) throw new InvalidDataException(T("屏幕工作区过小。","The screen work area is too small."));
        int split = r.Width / 2, mid = r.Height / 2;
        var result = new List<LayoutSlot>();
        for (int i = 0; i < windows.Count; i++)
        {
            var app = windows[i];
            int x = (i % 2) * split, y = (i / 2) * mid;
            int width = x == 0 ? split : r.Width - split;
            int height = y == 0 ? mid : r.Height - mid;
            if (windows.Count == 2)
            {
                if (stacked) { x = 0; width = r.Width; y = i * mid; height = i == 0 ? mid : r.Height - mid; }
                else { y = 0; height = r.Height; }
            }
            else if (windows.Count == 3)
            {
                if (stacked)
                {
                    x = i == 2 ? split : 0;
                    width = i == 0 ? r.Width : i == 1 ? split : r.Width - split;
                    y = i == 0 ? 0 : mid;
                    height = i == 0 ? mid : r.Height - mid;
                }
                else
                {
                    x = i == 0 ? 0 : split;
                    width = i == 0 ? split : r.Width - split;
                    height = i == 0 ? r.Height : i == 1 ? mid : r.Height - mid;
                }
            }
            var spot = new WindowSpot(app.Program, app.Caption, monitor.DeviceName, x / (double)r.Width, y / (double)r.Height,
                width / (double)r.Width, height / (double)r.Height, false);
            result.Add(new LayoutSlot(i+1,spot,new PixelRect(r.Left+x,r.Top+y,width,height),app));
        }
        return result;
    }

    internal static List<LayoutSlot> Plan(LayoutPreset preset, IReadOnlyList<DesktopWindow> windows, IReadOnlyList<MonitorDisplayInfo> monitors)
    {
        var output = new List<LayoutSlot>();
        foreach (var spot in preset.Windows)
        {
            var same = windows.Where(w => w.Program.Equals(spot.Program, StringComparison.OrdinalIgnoreCase)).ToArray();
            var exact = same.Where(w => w.Caption == spot.Caption).ToArray();
            var matching = preset.Windows.Where(w => string.Equals(w.Program, spot.Program, StringComparison.OrdinalIgnoreCase)).ToArray();
            var app = exact.Length == 1 && matching.Count(x => x.Caption == spot.Caption) == 1 ? exact[0] :
                same.Length == 1 && matching.Length == 1 ? same[0] : null;
            if (app != null && output.Any(m => m.Selected?.Handle == app.Handle)) app = null;
            output.Add(new(output.Count + 1, spot, Scale(spot, monitors), app));
        }
        return output;
    }

    internal static void Assign(IList<LayoutSlot> slots, int index, DesktopWindow? window)
    {
        var slot = slots[index];
        if (window != null)
        {
            if (!string.Equals(slot.Spot.Program, window.Program, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Loc.Get("Actions.Stale"));
            if (slots.Any(s => s.Number != slot.Number && s.Selected?.Handle == window.Handle))
                throw new InvalidDataException(T("已用于另一位置。请先将原位置设为跳过。", "Already assigned. Skip the other position first."));
        }
        slots[index] = slot with { Selected = window };
    }

    internal static async Task<List<LayoutMove>> ApplyAsync(IEnumerable<LayoutMove> moves, CancellationToken token)
    {
        var prior = new List<LayoutMove>();
        foreach (var move in moves)
        {
            if (token.IsCancellationRequested) break;
            var window = move.Window;
            if (!Same(window) || Describe(window.Handle) is not { } live || live.Caption != window.Caption ||
                Native.IsIconic(live.Handle) || IsHungAppWindow(live.Handle)) continue;
            var area = move.Destination;
            if (live.Maximized)
            {
                ShowWindowAsync(live.Handle, 9);
                await Task.Delay(100);
            }
            if (!Same(live)) continue;
            if (Native.SetWindowPos(live.Handle, 0, area.Left, area.Top, area.Width, area.Height,
                Native.SWP_NOACTIVATE | Native.SWP_NOZORDER | 0x4000))
                prior.Add(new(live, live.Bounds, live.Maximized));
            if (move.Maximized || live.Maximized && !prior.Any(p => p.Window.Handle == live.Handle)) ShowWindowAsync(live.Handle, 3);
        }
        return prior;
    }
}

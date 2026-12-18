using System.Runtime.InteropServices;

namespace TodoApp.Services;

public readonly record struct HardwareSnapshot(
    double? CpuUsagePercent,      // 0..100
    double? CpuTempCelsius,       // e.g. 52.0, null if unavailable
    double? GpuUsagePercent,      // 0..100
    double? GpuTempCelsius,       // e.g. 46.0, null if unavailable
    double? MemoryUsagePercent,   // 0..100
    double? MemoryUsedGb,
    double? MemoryTotalGb,
    double? VramUsagePercent,     // 0..100
    double? VramUsedGb,
    double? VramTotalGb,
    string? GpuName,
    string? CpuTempSource,        // e.g. "HWiNFO", "LHM", "ThermalZone", "ACPI", null
    string? GpuSource             // e.g. "NVML", "ADL", "D3DKMT+DXGI", "PDH+DXGI", null
);

/// <summary>
/// Ultra-lightweight, zero-NuGet Windows hardware telemetry engine.
/// Polls CPU%, RAM%, GPU%, GPU temp, VRAM%, and CPU temp using pure Win32/COM/PDH/NVML APIs with safe multi-tier fallback.
/// </summary>
public sealed class HardwareMonitorService : IDisposable
{
    private const int MinIntervalMs = 500;
    private const int MaxIntervalMs = 10_000;
    private const double BytesPerGb = 1024.0 * 1024.0 * 1024.0;
    private const double MinPlausibleTempCelsius = 5.0;
    private const double MaxPlausibleTempCelsius = 125.0;

    private readonly object _gate = new();
    private readonly object _sampleGate = new();
    private readonly GpuTelemetryProbe _gpuProbe = new();
    private readonly CpuTempProbe _cpuTempProbe = new();

    private System.Threading.Timer? _timer;
    private int _intervalMs = 1500;
    private bool _isRunning;
    private bool _disposed;
    private int _tickInFlight;

    private HardwareSnapshot _latest;
    private bool _hasCpuBaseline;
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private double? _lastCpuUsage;

    public event Action<HardwareSnapshot>? Updated;

    /// <summary>测试扩展点：在 _sampleGate 锁内采样开始前触发（用于确定性验证非阻塞 Stop/Dispose）。</summary>
    internal Action? SampleTestHook { get; set; }

    public HardwareSnapshot Latest
    {
        get
        {
            lock (_gate)
                return _latest;
        }
    }

    public bool IsRunning
    {
        get
        {
            lock (_gate)
                return _isRunning;
        }
    }

    public HardwareMonitorService()
    {
        // Capture an initial GetSystemTimes baseline immediately so the first SampleNow() yields an accurate delta.
        TryCaptureCpuBaseline();
    }

    public void Start(int intervalMs = 1500)
    {
        var clamped = ClampIntervalMs(intervalMs);
        lock (_gate)
        {
            if (_disposed)
                return;

            if (_isRunning)
            {
                if (_intervalMs != clamped)
                {
                    _intervalMs = clamped;
                    _timer?.Change(_intervalMs, Timeout.Infinite);
                }
                return;
            }

            _intervalMs = clamped;
            _isRunning = true;
            _timer = new System.Threading.Timer(OnTimerTick, null, 0, Timeout.Infinite);
        }
    }

    public void SetInterval(int intervalMs)
    {
        var clamped = ClampIntervalMs(intervalMs);
        lock (_gate)
        {
            if (_disposed)
                return;

            _intervalMs = clamped;
            if (_isRunning)
                _timer?.Change(_intervalMs, Timeout.Infinite);
        }
    }

    public void Stop()
    {
        System.Threading.Timer? timerToDispose;
        lock (_gate)
        {
            _isRunning = false;
            timerToDispose = _timer;
            _timer = null;
        }

        timerToDispose?.Dispose();
    }

    public HardwareSnapshot SampleNow()
    {
        return SampleInternal(raiseEvent: true, requireRunningToRaise: false);
    }

    public void Dispose()
    {
        System.Threading.Timer? timerToDispose;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _isRunning = false;
            Updated = null;
            timerToDispose = _timer;
            _timer = null;
        }

        timerToDispose?.Dispose();

        // Serialize against any in-flight SampleInternal call before releasing native probes.
        lock (_sampleGate)
        {
            _gpuProbe.Dispose();
            _cpuTempProbe.Dispose();
        }
    }

    private void OnTimerTick(object? state)
    {
        if (Interlocked.CompareExchange(ref _tickInFlight, 1, 0) != 0)
            return;

        try
        {
            if (!IsRunning)
                return;

            SampleInternal(raiseEvent: true, requireRunningToRaise: true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("HardwareMonitorService", "Background telemetry tick failed", ex);
        }
        finally
        {
            Interlocked.Exchange(ref _tickInFlight, 0);
            lock (_gate)
            {
                if (_isRunning && !_disposed)
                {
                    try { _timer?.Change(_intervalMs, Timeout.Infinite); } catch { }
                }
            }
        }
    }

    private HardwareSnapshot SampleInternal(bool raiseEvent, bool requireRunningToRaise)
    {
        HardwareSnapshot snapshot;
        Action<HardwareSnapshot>? handlers = null;
        lock (_sampleGate)
        {
            if (_disposed)
                return Latest;

            SampleTestHook?.Invoke();

            if (_disposed)
                return Latest;

            var (memPct, memUsedGb, memTotalGb) = ReadMemoryStatus();
            var gpu = _gpuProbe.Sample();
            var (cpuTemp, cpuTempSource) = _cpuTempProbe.Sample();
            // Sample CPU delta after GPU/temp probes so even a first immediate SampleNow() has elapsed system ticks.
            var cpuPct = ReadCpuUsagePercent();

            snapshot = new HardwareSnapshot(
                CpuUsagePercent: cpuPct.HasValue ? Math.Round(cpuPct.Value, 1) : null,
                CpuTempCelsius: cpuTemp,
                GpuUsagePercent: gpu.GpuUsagePercent,
                GpuTempCelsius: gpu.GpuTempCelsius,
                MemoryUsagePercent: memPct.HasValue ? Math.Round(memPct.Value, 1) : null,
                MemoryUsedGb: memUsedGb,
                MemoryTotalGb: memTotalGb,
                VramUsagePercent: gpu.VramUsagePercent,
                VramUsedGb: gpu.VramUsedGb,
                VramTotalGb: gpu.VramTotalGb,
                GpuName: gpu.GpuName,
                CpuTempSource: cpuTempSource,
                GpuSource: gpu.GpuSource);

            lock (_gate)
            {
                _latest = snapshot;
                if (raiseEvent && !_disposed && (!requireRunningToRaise || _isRunning))
                    handlers = Updated;
            }
        }

        if (handlers != null)
        {
            foreach (Delegate d in handlers.GetInvocationList())
            {
                try
                {
                    ((Action<HardwareSnapshot>)d)(snapshot);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("HardwareMonitorService", "HardwareMonitorService.Updated subscriber threw", ex);
                }
            }
        }

        return snapshot;
    }

    private void TryCaptureCpuBaseline()
    {
        try
        {
            if (GetSystemTimes(out var idle, out var kernel, out var user))
            {
                _prevIdle = idle.ToUInt64();
                _prevKernel = kernel.ToUInt64();
                _prevUser = user.ToUInt64();
                _hasCpuBaseline = true;
            }
        }
        catch
        {
            _hasCpuBaseline = false;
        }
    }

    private double? ReadCpuUsagePercent()
    {
        try
        {
            if (!GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
                return _lastCpuUsage;

            var currIdle = idleFt.ToUInt64();
            var currKernel = kernelFt.ToUInt64();
            var currUser = userFt.ToUInt64();

            if (!_hasCpuBaseline)
            {
                _prevIdle = currIdle;
                _prevKernel = currKernel;
                _prevUser = currUser;
                _hasCpuBaseline = true;
                return _lastCpuUsage ?? 0.0;
            }

            var pct = ComputeCpuUsagePercent(_prevIdle, _prevKernel, _prevUser, currIdle, currKernel, currUser);
            if (pct.HasValue)
            {
                _prevIdle = currIdle;
                _prevKernel = currKernel;
                _prevUser = currUser;
                _lastCpuUsage = pct.Value;
                return pct.Value;
            }

            // If counters wrapped backwards, re-baseline; if zero delta (sub-15.6ms call), preserve baseline & return cached/0.
            if (currIdle < _prevIdle || currKernel < _prevKernel || currUser < _prevUser)
            {
                _prevIdle = currIdle;
                _prevKernel = currKernel;
                _prevUser = currUser;
            }

            return _lastCpuUsage ?? 0.0;
        }
        catch
        {
            return _lastCpuUsage;
        }
    }

    private static (double? Percent, double? UsedGb, double? TotalGb) ReadMemoryStatus()
    {
        try
        {
            var mem = new MemoryStatusEx { DwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (!GlobalMemoryStatusEx(ref mem) || mem.UllTotalPhys == 0)
                return (null, null, null);

            var usedBytes = mem.UllTotalPhys >= mem.UllAvailPhys ? mem.UllTotalPhys - mem.UllAvailPhys : 0UL;
            var totalGb = Math.Round(mem.UllTotalPhys / BytesPerGb, 2);
            var usedGb = Math.Round(usedBytes / BytesPerGb, 2);
            var pct = ComputeUsagePercent(usedBytes, mem.UllTotalPhys) ?? Math.Clamp((double)mem.DwMemoryLoad, 0.0, 100.0);
            return (pct, usedGb, totalGb);
        }
        catch
        {
            return (null, null, null);
        }
    }

    // ---- Pure static math helpers (internal for deterministic unit tests) ----

    internal static int ClampIntervalMs(int intervalMs) => Math.Clamp(intervalMs, MinIntervalMs, MaxIntervalMs);

    internal static double? ComputeCpuUsagePercent(
        ulong prevIdle,
        ulong prevKernel,
        ulong prevUser,
        ulong currIdle,
        ulong currKernel,
        ulong currUser)
    {
        if (currIdle < prevIdle || currKernel < prevKernel || currUser < prevUser)
            return null;

        var idleDelta = currIdle - prevIdle;
        var kernelDelta = currKernel - prevKernel;
        var userDelta = currUser - prevUser;

        // Win32 GetSystemTimes kernelTime already includes idleTime.
        var total = kernelDelta + userDelta;
        if (total == 0)
            return null;

        if (idleDelta >= total)
            return 0.0;

        var busy = total - idleDelta;
        return Math.Clamp(((double)busy / total) * 100.0, 0.0, 100.0);
    }

    internal static double? ComputeUsagePercent(double used, double total)
    {
        if (!double.IsFinite(used) || !double.IsFinite(total) || total <= 0.0)
            return null;

        if (used <= 0.0)
            return 0.0;

        return Math.Clamp((used / total) * 100.0, 0.0, 100.0);
    }

    internal static double? KelvinToCelsius(double kelvin)
    {
        if (!double.IsFinite(kelvin) || kelvin < 0.0)
            return null;

        return kelvin - 273.15;
    }

    internal static double? DeciKelvinToCelsius(double deciKelvin)
    {
        if (!double.IsFinite(deciKelvin) || deciKelvin < 0.0)
            return null;

        return (deciKelvin / 10.0) - 273.15;
    }

    internal static double? DeciCelsiusToCelsius(double deciCelsius)
    {
        if (!double.IsFinite(deciCelsius))
            return null;

        return deciCelsius / 10.0;
    }

    internal static double? NormalizePlausibleTemp(double? celsius)
    {
        if (!celsius.HasValue || !double.IsFinite(celsius.Value))
            return null;

        var c = celsius.Value;
        if (c < MinPlausibleTempCelsius || c > MaxPlausibleTempCelsius)
            return null;

        return Math.Round(c, 1);
    }

    // ---- Win32 Kernel32 interop ----

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
        public ulong ToUInt64() => ((ulong)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint DwLength;
        public uint DwMemoryLoad;
        public ulong UllTotalPhys;
        public ulong UllAvailPhys;
        public ulong UllTotalPageFile;
        public ulong UllAvailPageFile;
        public ulong UllTotalVirtual;
        public ulong UllAvailVirtual;
        public ulong UllAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime lpIdleTime, out FileTime lpKernelTime, out FileTime lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);
}

using System.Runtime.InteropServices;

namespace TodoApp.Services;

[Flags]
public enum HwMetricMask
{
    None = 0,
    Cpu = 1,
    Gpu = 2,
    Ram = 4,
    Vram = 8,
    Net = 16,
    Disk = 32,
    All = Cpu | Gpu | Ram | Vram | Net | Disk
}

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
    string? GpuSource,            // e.g. "NVML", "ADL", "D3DKMT+DXGI", "PDH+DXGI", null
    double? NetDownBytesPerSec = null,
    double? NetUpBytesPerSec = null,
    double? DiskUsagePercent = null,
    string? DiskSource = null     // e.g. "PDH", "DriveSpace", null
);

/// <summary>
/// Ultra-lightweight, zero-NuGet Windows hardware telemetry engine.
/// Polls CPU%, RAM%, GPU%, GPU temp, VRAM%, CPU temp, Network speed, and Disk usage using pure Win32/COM/PDH/NVML APIs with safe multi-tier fallback.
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
    private readonly NetworkDiskProbe _networkDiskProbe = new();

    private System.Threading.Timer? _timer;
    private int _intervalMs = 1500;
    private int _enabledMetrics = (int)HwMetricMask.All;
    private int _cpuBaselineResetPending;
    private int _netBaselineResetPending;
    private int _diskBaselineResetPending;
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
    internal NetworkDiskProbe NetworkDiskProbeForTest => _networkDiskProbe;
    internal int CpuSampleCount { get; private set; }
    internal int GpuSampleCount { get; private set; }
    internal int RamSampleCount { get; private set; }
    internal int NetSampleCount { get; private set; }
    internal int DiskSampleCount { get; private set; }

    public HwMetricMask EnabledMetrics => (HwMetricMask)Volatile.Read(ref _enabledMetrics);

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

    public void SetEnabledMetrics(HwMetricMask mask)
    {
        var normalized = mask & HwMetricMask.All;
        lock (_gate)
        {
            var prev = (HwMetricMask)Volatile.Read(ref _enabledMetrics);
            if ((normalized & HwMetricMask.Cpu) == 0 || ((prev & HwMetricMask.Cpu) == 0 && (normalized & HwMetricMask.Cpu) != 0))
                Interlocked.Exchange(ref _cpuBaselineResetPending, 1);
            if ((normalized & HwMetricMask.Net) == 0 || ((prev & HwMetricMask.Net) == 0 && (normalized & HwMetricMask.Net) != 0))
                Interlocked.Exchange(ref _netBaselineResetPending, 1);
            if ((normalized & HwMetricMask.Disk) == 0 || ((prev & HwMetricMask.Disk) == 0 && (normalized & HwMetricMask.Disk) != 0))
                Interlocked.Exchange(ref _diskBaselineResetPending, 1);

            Volatile.Write(ref _enabledMetrics, (int)normalized);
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
            _networkDiskProbe.Dispose();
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

            var mask = (HwMetricMask)Volatile.Read(ref _enabledMetrics);
            bool sampleCpu = (mask & HwMetricMask.Cpu) != 0;
            bool sampleGpu = (mask & HwMetricMask.Gpu) != 0;
            bool sampleRam = (mask & HwMetricMask.Ram) != 0;
            bool sampleVram = (mask & HwMetricMask.Vram) != 0;
            bool sampleNet = (mask & HwMetricMask.Net) != 0;
            bool sampleDisk = (mask & HwMetricMask.Disk) != 0;

            if (Interlocked.Exchange(ref _cpuBaselineResetPending, 0) != 0)
            {
                _hasCpuBaseline = false;
                _lastCpuUsage = null;
            }
            if (Interlocked.Exchange(ref _netBaselineResetPending, 0) != 0)
            {
                _networkDiskProbe.ResetNetworkBaseline();
            }
            if (Interlocked.Exchange(ref _diskBaselineResetPending, 0) != 0)
            {
                _networkDiskProbe.ResetDiskBaseline();
            }

            (double? memPct, double? memUsedGb, double? memTotalGb) = (null, null, null);
            if (sampleRam)
            {
                RamSampleCount++;
                (memPct, memUsedGb, memTotalGb) = ReadMemoryStatus();
            }

            GpuReading gpu = default;
            if (sampleGpu || sampleVram)
            {
                GpuSampleCount++;
                gpu = _gpuProbe.Sample();
            }

            (double? netDown, double? netUp) = (null, null);
            if (sampleNet)
            {
                NetSampleCount++;
                (netDown, netUp) = _networkDiskProbe.SampleNetwork();
            }

            (double? diskPct, string? diskSource) = (null, null);
            if (sampleDisk)
            {
                DiskSampleCount++;
                (diskPct, diskSource) = _networkDiskProbe.SampleDisk();
            }

            double? cpuTemp = null;
            string? cpuTempSource = null;
            double? cpuPct = null;
            if (sampleCpu)
            {
                CpuSampleCount++;
                (cpuTemp, cpuTempSource) = _cpuTempProbe.Sample();
                // Sample CPU delta after other probes so even a first immediate SampleNow() has elapsed system ticks.
                cpuPct = ReadCpuUsagePercent();
            }

            snapshot = new HardwareSnapshot(
                CpuUsagePercent: cpuPct.HasValue ? Math.Round(cpuPct.Value, 1) : null,
                CpuTempCelsius: cpuTemp,
                GpuUsagePercent: sampleGpu ? gpu.GpuUsagePercent : null,
                GpuTempCelsius: sampleGpu ? gpu.GpuTempCelsius : null,
                MemoryUsagePercent: memPct.HasValue ? Math.Round(memPct.Value, 1) : null,
                MemoryUsedGb: memUsedGb,
                MemoryTotalGb: memTotalGb,
                VramUsagePercent: sampleVram ? gpu.VramUsagePercent : null,
                VramUsedGb: sampleVram ? gpu.VramUsedGb : null,
                VramTotalGb: sampleVram ? gpu.VramTotalGb : null,
                GpuName: (sampleGpu || sampleVram) ? gpu.GpuName : null,
                CpuTempSource: cpuTempSource,
                GpuSource: (sampleGpu || sampleVram) ? gpu.GpuSource : null,
                NetDownBytesPerSec: netDown,
                NetUpBytesPerSec: netUp,
                DiskUsagePercent: diskPct,
                DiskSource: diskSource);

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

    internal static double? ComputeNetworkRate(ulong prevBytes, ulong currBytes, double elapsedSeconds)
    {
        if (currBytes < prevBytes || !double.IsFinite(elapsedSeconds) || elapsedSeconds <= 0.0)
            return null;

        var rate = (currBytes - prevBytes) / elapsedSeconds;
        if (!double.IsFinite(rate) || rate < 0.0)
            return null;

        return rate;
    }

    internal static double? ComputeDiskActivePercent(double idlePercent)
    {
        if (!double.IsFinite(idlePercent))
            return null;

        return Math.Clamp(100.0 - idlePercent, 0.0, 100.0);
    }

    internal static double? ComputeDriveUsedPercent(ulong totalBytes, ulong freeBytes)
    {
        if (totalBytes == 0)
            return null;

        if (freeBytes >= totalBytes)
            return 0.0;

        var usedBytes = totalBytes - freeBytes;
        return Math.Clamp(((double)usedBytes / totalBytes) * 100.0, 0.0, 100.0);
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

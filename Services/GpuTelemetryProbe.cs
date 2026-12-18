using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace TodoApp.Services;

internal readonly record struct GpuReading(
    double? GpuUsagePercent,
    double? GpuTempCelsius,
    double? VramUsagePercent,
    double? VramUsedGb,
    double? VramTotalGb,
    string? GpuName,
    string? GpuSource);

/// <summary>
/// Multi-tier zero-NuGet GPU telemetry probe:
/// Tier 1: NVIDIA NVML (nvml.dll)
/// Tier 2: Universal Windows DXGI (VRAM) + WDDM 2.4+ D3DKMT (Temp) + native PDH GPU Engine (Usage) + optional AMD ADL.
/// All native libraries, COM pointers, D3DKMT adapter handles, and PDH queries are deterministically released on Dispose().
/// </summary>
internal sealed class GpuTelemetryProbe : IDisposable
{
    private const double BytesPerGb = 1024.0 * 1024.0 * 1024.0;
    private const ulong DiscreteVramThresholdBytes = 256UL * 1024 * 1024;
    private const uint DxgiAdapterFlagSoftware = 2;
    private const uint VendorIdMicrosoft = 0x1414;
    private const uint DeviceIdBasicRender = 0x008C;
    private const uint VendorIdAmd = 0x1002;
    private const uint DxgiMemorySegmentGroupLocal = 0;
    private const uint DxgiMemorySegmentGroupNonLocal = 1;
    private const uint KmtQaiTypeAdapterPerfData = 62;
    private const int D3dkmtMaxConsecutiveFailures = 3;
    // Largest IEEE-754 double strictly less than 2^64 (ulong.MaxValue - 2047); avoids x64 double->ulong wraparound.
    private const double MaxSafeUInt64AsDouble = 18446744073709549568.0;

    private const uint PdhFmtDouble = 0x00000200u;
    private const uint PdhCstatusValidData = 0x00000000u;
    private const uint PdhCstatusNewData = 0x00000001u;
    private const uint PdhMoreData = 0x800007D2u;

    private static readonly Guid IidIdxgiFactory1 = new("770AAE78-F26F-4DBA-A829-253C83D1B387");
    private static readonly Guid IidIdxgiAdapter3 = new("645967A4-1392-4310-A798-8053CE3E93FD");

    private readonly bool _allowNvml;
    private bool _disposed;

    // Tier 1: NVML
    private bool _nvmlInitAttempted;
    private NvmlBackend? _nvml;

    // Tier 2: DXGI + D3DKMT + PDH + optional ADL
    private bool _tier2InitAttempted;
    private IntPtr _dxgiAdapter3;
    private string? _dxgiName;
    private uint _dxgiVendorId;
    private ulong _dxgiDedicatedVram;
    private ulong _dxgiSharedMem;
    private Luid _dxgiLuid;
    private QueryVideoMemoryInfoDelegate? _queryVideoMemoryInfo;

    private uint _d3dkmtAdapter;
    private IntPtr _d3dkmtPerfBuffer;
    private int _d3dkmtPerfBufferSize;
    private int _d3dkmtConsecutiveFailures;
    private bool _d3dkmtTempFailed;

    private IntPtr _pdhQuery;
    private IntPtr _pdhEngineCounter;
    private IntPtr _pdhVramCounter;
    private IntPtr _pdhBuffer;
    private int _pdhBufferBytes;
    private bool _pdhHasBaseline;

    private bool _adlInitAttempted;
    private AdlBackend? _adl;

    public GpuTelemetryProbe(bool allowNvml = true)
    {
        _allowNvml = allowNvml;
    }

    public GpuReading Sample()
    {
        if (_disposed)
            return default;

        // Tier 1: NVIDIA NVML
        if (_allowNvml)
        {
            if (!_nvmlInitAttempted)
            {
                _nvmlInitAttempted = true;
                _nvml = NvmlBackend.TryCreate();
            }

            if (_nvml != null && _nvml.TrySample(out var nvmlReading))
                return nvmlReading;
        }

        // Tier 2: Universal DXGI + D3DKMT + PDH (+ optional AMD ADL)
        EnsureTier2Initialized();
        return SampleTier2();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _nvml?.Dispose();
        _nvml = null;

        _adl?.Dispose();
        _adl = null;

        if (_d3dkmtAdapter != 0)
        {
            try
            {
                var close = new D3dkmtCloseAdapter { hAdapter = _d3dkmtAdapter };
                D3DKMTCloseAdapter(ref close);
            }
            catch { }
            _d3dkmtAdapter = 0;
        }

        if (_d3dkmtPerfBuffer != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_d3dkmtPerfBuffer);
            _d3dkmtPerfBuffer = IntPtr.Zero;
            _d3dkmtPerfBufferSize = 0;
        }

        if (_dxgiAdapter3 != IntPtr.Zero)
        {
            try { Marshal.Release(_dxgiAdapter3); } catch { }
            _dxgiAdapter3 = IntPtr.Zero;
            _queryVideoMemoryInfo = null;
        }

        if (_pdhQuery != IntPtr.Zero)
        {
            try { PdhCloseQuery(_pdhQuery); } catch { }
            _pdhQuery = IntPtr.Zero;
            _pdhEngineCounter = IntPtr.Zero;
            _pdhVramCounter = IntPtr.Zero;
        }

        if (_pdhBuffer != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_pdhBuffer);
            _pdhBuffer = IntPtr.Zero;
            _pdhBufferBytes = 0;
        }
    }

    private void EnsureTier2Initialized()
    {
        if (_tier2InitAttempted)
            return;
        _tier2InitAttempted = true;

        InitDxgiAdapter();
        InitD3dkmtAdapter();
        InitPdhGpuEngine();
    }

    private void InitDxgiAdapter()
    {
        IntPtr factory = IntPtr.Zero;
        IntPtr bestAdapter1 = IntPtr.Zero;
        DxgiAdapterDesc1 bestDesc = default;
        bool found = false;

        try
        {
            if (CreateDXGIFactory1(in IidIdxgiFactory1, out factory) < 0 || factory == IntPtr.Zero)
                return;

            var factoryVtbl = Marshal.ReadIntPtr(factory);
            var enumAdapters1 = Marshal.GetDelegateForFunctionPointer<EnumAdapters1Delegate>(
                Marshal.ReadIntPtr(factoryVtbl, 12 * IntPtr.Size));

            for (uint i = 0; i < 32; i++)
            {
                int hr = enumAdapters1(factory, i, out var adapter1);
                if (hr < 0 || adapter1 == IntPtr.Zero)
                    break;

                try
                {
                    var adapterVtbl = Marshal.ReadIntPtr(adapter1);
                    var getDesc1 = Marshal.GetDelegateForFunctionPointer<GetDesc1Delegate>(
                        Marshal.ReadIntPtr(adapterVtbl, 10 * IntPtr.Size));

                    if (getDesc1(adapter1, out var desc) < 0)
                        continue;

                    if ((desc.Flags & DxgiAdapterFlagSoftware) != 0)
                        continue;
                    if (desc.VendorId == VendorIdMicrosoft && desc.DeviceId == DeviceIdBasicRender)
                        continue;

                    var dedMem = desc.DedicatedVideoMemory.ToUInt64();
                    var sharedMem = desc.SharedSystemMemory.ToUInt64();
                    if (dedMem == 0 && sharedMem == 0)
                        continue;

                    var bestDed = bestDesc.DedicatedVideoMemory.ToUInt64();
                    var bestShared = bestDesc.SharedSystemMemory.ToUInt64();
                    bool better = !found ||
                        dedMem > bestDed ||
                        (dedMem == bestDed && sharedMem > bestShared);

                    if (better)
                    {
                        if (bestAdapter1 != IntPtr.Zero)
                            Marshal.Release(bestAdapter1);
                        bestAdapter1 = adapter1;
                        bestDesc = desc;
                        found = true;
                        adapter1 = IntPtr.Zero; // ownership transferred
                    }
                }
                finally
                {
                    if (adapter1 != IntPtr.Zero)
                        Marshal.Release(adapter1);
                }
            }

            if (found && bestAdapter1 != IntPtr.Zero)
            {
                _dxgiName = string.IsNullOrWhiteSpace(bestDesc.Description) ? null : bestDesc.Description.Trim();
                _dxgiVendorId = bestDesc.VendorId;
                _dxgiDedicatedVram = bestDesc.DedicatedVideoMemory.ToUInt64();
                _dxgiSharedMem = bestDesc.SharedSystemMemory.ToUInt64();
                _dxgiLuid = bestDesc.AdapterLuid;

                if (Marshal.QueryInterface(bestAdapter1, in IidIdxgiAdapter3, out var adapter3) == 0 && adapter3 != IntPtr.Zero)
                {
                    _dxgiAdapter3 = adapter3;
                    var vtbl3 = Marshal.ReadIntPtr(_dxgiAdapter3);
                    _queryVideoMemoryInfo = Marshal.GetDelegateForFunctionPointer<QueryVideoMemoryInfoDelegate>(
                        Marshal.ReadIntPtr(vtbl3, 14 * IntPtr.Size));
                }
            }
        }
        catch
        {
            // Ignore DXGI init failure gracefully.
        }
        finally
        {
            if (bestAdapter1 != IntPtr.Zero)
                try { Marshal.Release(bestAdapter1); } catch { }
            if (factory != IntPtr.Zero)
                try { Marshal.Release(factory); } catch { }
        }
    }

    private void InitD3dkmtAdapter()
    {
        if (_dxgiLuid.LowPart == 0 && _dxgiLuid.HighPart == 0)
            return;

        uint openedAdapter = 0;
        try
        {
            var open = new D3dkmtOpenAdapterFromLuid { AdapterLuid = _dxgiLuid };
            if (D3DKMTOpenAdapterFromLuid(ref open) == 0 && open.hAdapter != 0)
            {
                openedAdapter = open.hAdapter;
                int size = Marshal.SizeOf<D3dkmtAdapterPerfData>();
                IntPtr buf = Marshal.AllocHGlobal(size);
                ZeroUnmanagedBuffer(buf, size);
                _d3dkmtAdapter = openedAdapter;
                _d3dkmtPerfBufferSize = size;
                _d3dkmtPerfBuffer = buf;
                openedAdapter = 0; // ownership transferred
            }
        }
        catch
        {
            if (openedAdapter != 0)
            {
                try
                {
                    var close = new D3dkmtCloseAdapter { hAdapter = openedAdapter };
                    D3DKMTCloseAdapter(ref close);
                }
                catch { }
            }
            _d3dkmtAdapter = 0;
            _d3dkmtPerfBuffer = IntPtr.Zero;
            _d3dkmtPerfBufferSize = 0;
        }
    }

    private void InitPdhGpuEngine()
    {
        if (_dxgiLuid.LowPart == 0 && _dxgiLuid.HighPart == 0)
            return;

        IntPtr query = IntPtr.Zero;
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out query) != 0 || query == IntPtr.Zero)
                return;

            IntPtr engineCounter = IntPtr.Zero;
            IntPtr vramCounter = IntPtr.Zero;

            if (PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out var eng) == 0)
                engineCounter = eng;

            // System-wide VRAM usage across all processes (DXGI QueryVideoMemoryInfo.CurrentUsage is per-process only).
            var vramCounterPath = _dxgiDedicatedVram >= DiscreteVramThresholdBytes
                ? @"\GPU Adapter Memory(*)\Dedicated Usage"
                : @"\GPU Adapter Memory(*)\Shared Usage";
            if (PdhAddEnglishCounterW(query, vramCounterPath, IntPtr.Zero, out var vram) == 0)
                vramCounter = vram;

            if (engineCounter == IntPtr.Zero && vramCounter == IntPtr.Zero)
            {
                PdhCloseQuery(query);
                query = IntPtr.Zero;
                return;
            }

            _pdhQuery = query;
            query = IntPtr.Zero; // ownership transferred
            _pdhEngineCounter = engineCounter;
            _pdhVramCounter = vramCounter;
            // Collect baseline sample for rate counter delta.
            if (PdhCollectQueryData(_pdhQuery) == 0)
                _pdhHasBaseline = true;
        }
        catch
        {
            if (query != IntPtr.Zero)
            {
                try { PdhCloseQuery(query); } catch { }
            }
            if (_pdhQuery != IntPtr.Zero)
            {
                try { PdhCloseQuery(_pdhQuery); } catch { }
                _pdhQuery = IntPtr.Zero;
                _pdhEngineCounter = IntPtr.Zero;
                _pdhVramCounter = IntPtr.Zero;
            }
        }
    }

    private GpuReading SampleTier2()
    {
        // Collect PDH query once per tick for both GPU Engine utilization and system-wide GPU Adapter Memory.
        var (gpuUsage, pdhVramBytes) = SamplePdhGpuCounters();
        bool hasPdhUsage = gpuUsage.HasValue;

        double? vramUsedGb = null;
        double? vramTotalGb = null;
        double? vramPct = null;
        bool hasDxgiVram = false;

        if (_dxgiAdapter3 != IntPtr.Zero && _queryVideoMemoryInfo != null)
        {
            try
            {
                bool isDiscrete = _dxgiDedicatedVram >= DiscreteVramThresholdBytes;
                bool gotMemInfo;
                DxgiQueryVideoMemoryInfo memInfo = default;

                if (isDiscrete)
                {
                    gotMemInfo = _queryVideoMemoryInfo(_dxgiAdapter3, 0, DxgiMemorySegmentGroupLocal, out memInfo) >= 0;
                }
                else
                {
                    // Integrated GPUs track PDH Shared Usage; query NON_LOCAL first to match shared system memory,
                    // falling back to LOCAL on UMA drivers that report Budget=0 for NON_LOCAL.
                    gotMemInfo = _queryVideoMemoryInfo(_dxgiAdapter3, 0, DxgiMemorySegmentGroupNonLocal, out memInfo) >= 0 &&
                                 memInfo.Budget > 0;
                    if (!gotMemInfo)
                        gotMemInfo = _queryVideoMemoryInfo(_dxgiAdapter3, 0, DxgiMemorySegmentGroupLocal, out memInfo) >= 0;
                }

                if (gotMemInfo)
                {
                    var (usedBytes, totalBytes, pct) = ComputeTier2Vram(
                        isDiscrete,
                        _dxgiDedicatedVram,
                        _dxgiSharedMem,
                        memInfo.Budget,
                        memInfo.CurrentUsage,
                        pdhVramBytes);

                    if (totalBytes > 0)
                    {
                        vramTotalGb = Math.Round(totalBytes / BytesPerGb, 2);
                        vramUsedGb = Math.Round(usedBytes / BytesPerGb, 2);
                        vramPct = pct;
                        hasDxgiVram = vramPct.HasValue;
                    }
                }
            }
            catch
            {
                // Ignore transient DXGI errors.
            }
        }

        double? gpuTemp = SampleD3dkmtTemperature();
        bool hasD3dkmtTemp = gpuTemp.HasValue;

        bool usedAdl = false;
        if (!hasD3dkmtTemp && _dxgiVendorId == VendorIdAmd)
        {
            if (!_adlInitAttempted)
            {
                _adlInitAttempted = true;
                _adl = AdlBackend.TryCreate();
            }

            if (_adl != null && _adl.TrySample(out var adlTemp, out var adlUsage))
            {
                if (adlTemp.HasValue)
                {
                    gpuTemp = adlTemp;
                    usedAdl = true;
                }
                if (!gpuUsage.HasValue && adlUsage.HasValue)
                {
                    gpuUsage = adlUsage;
                    usedAdl = true;
                }
            }
        }

        string? source = null;
        if (usedAdl)
            source = "ADL";
        else if (hasD3dkmtTemp && hasDxgiVram)
            source = "D3DKMT+DXGI";
        else if (hasPdhUsage && hasDxgiVram)
            source = "PDH+DXGI";
        else if (hasD3dkmtTemp)
            source = "D3DKMT";
        else if (hasDxgiVram)
            source = "DXGI";
        else if (hasPdhUsage)
            source = "PDH";

        return new GpuReading(
            GpuUsagePercent: gpuUsage.HasValue ? Math.Round(gpuUsage.Value, 1) : null,
            GpuTempCelsius: gpuTemp,
            VramUsagePercent: vramPct.HasValue ? Math.Round(vramPct.Value, 1) : null,
            VramUsedGb: vramUsedGb,
            VramTotalGb: vramTotalGb,
            GpuName: _dxgiName,
            GpuSource: source);
    }

    private double? SampleD3dkmtTemperature()
    {
        if (_d3dkmtAdapter == 0 || _d3dkmtPerfBuffer == IntPtr.Zero || _d3dkmtTempFailed)
            return null;

        try
        {
            // Zero the entire D3dkmtAdapterPerfData buffer before every query so drivers that omit Temperature
            // cannot expose uninitialized heap bytes as a bogus GPU temperature.
            ZeroUnmanagedBuffer(_d3dkmtPerfBuffer, _d3dkmtPerfBufferSize);
            var query = new D3dkmtQueryAdapterInfo
            {
                hAdapter = _d3dkmtAdapter,
                Type = KmtQaiTypeAdapterPerfData,
                pPrivateDriverData = _d3dkmtPerfBuffer,
                PrivateDriverDataSize = (uint)_d3dkmtPerfBufferSize,
            };

            if (D3DKMTQueryAdapterInfo(ref query) != 0)
            {
                RecordD3dkmtFailure();
                return null;
            }

            _d3dkmtConsecutiveFailures = 0;
            var perf = Marshal.PtrToStructure<D3dkmtAdapterPerfData>(_d3dkmtPerfBuffer);
            if (perf.Temperature == 0)
                return null;

            return HardwareMonitorService.NormalizePlausibleTemp(
                HardwareMonitorService.DeciCelsiusToCelsius(perf.Temperature));
        }
        catch
        {
            RecordD3dkmtFailure();
            return null;
        }
    }

    private void RecordD3dkmtFailure()
    {
        _d3dkmtConsecutiveFailures++;
        if (_d3dkmtConsecutiveFailures >= D3dkmtMaxConsecutiveFailures)
            _d3dkmtTempFailed = true;
    }

    internal static int D3dkmtAdapterPerfDataSize => Marshal.SizeOf<D3dkmtAdapterPerfData>();

    internal static uint ReadD3dkmtTemperatureRaw(IntPtr buffer) =>
        Marshal.PtrToStructure<D3dkmtAdapterPerfData>(buffer).Temperature;

    internal static void ZeroUnmanagedBuffer(IntPtr buffer, int byteCount)
    {
        if (buffer == IntPtr.Zero || byteCount <= 0)
            return;

        int offset = 0;
        while (offset + 8 <= byteCount)
        {
            Marshal.WriteInt64(buffer, offset, 0L);
            offset += 8;
        }
        while (offset < byteCount)
        {
            Marshal.WriteByte(buffer, offset, 0);
            offset++;
        }
    }

    internal static (ulong UsedBytes, ulong TotalBytes, double? Percent) ComputeTier2Vram(
        bool isDiscrete,
        ulong dedicatedVramBytes,
        ulong sharedSystemMemBytes,
        ulong dxgiBudgetBytes,
        ulong dxgiCurrentUsageBytes,
        ulong? pdhVramBytes)
    {
        ulong totalBytes;
        if (isDiscrete)
        {
            totalBytes = dedicatedVramBytes;
        }
        else
        {
            // For integrated GPUs, match PDH Shared Usage against the larger of DXGI Budget and SharedSystemMemory
            // so a tiny BIOS carve-out (e.g. 128 MB LOCAL budget) never pins iGPU VRAM% at 100%.
            totalBytes = Math.Max(dxgiBudgetBytes, sharedSystemMemBytes);
            if (totalBytes == 0)
                totalBytes = dedicatedVramBytes + sharedSystemMemBytes;
        }

        if (totalBytes == 0)
            return (0, 0, null);

        var systemUsed = pdhVramBytes.HasValue
            ? Math.Max(pdhVramBytes.Value, dxgiCurrentUsageBytes)
            : dxgiCurrentUsageBytes;
        var usedBytes = Math.Min(systemUsed, totalBytes);
        var pct = HardwareMonitorService.ComputeUsagePercent(usedBytes, totalBytes);
        return (usedBytes, totalBytes, pct);
    }

    private (double? GpuUsagePercent, ulong? SystemVramBytes) SamplePdhGpuCounters()
    {
        if (_pdhQuery == IntPtr.Zero)
            return (null, null);

        try
        {
            if (PdhCollectQueryData(_pdhQuery) != 0)
                return (null, null);

            ulong? vramBytes = null;
            if (_pdhVramCounter != IntPtr.Zero)
            {
                var memSamples = ReadPdhCounterArray(_pdhVramCounter);
                if (memSamples != null)
                    vramBytes = ComputeGpuVramUsageFromMemorySamples(memSamples, _dxgiLuid.LowPart, _dxgiLuid.HighPart);
            }

            if (!_pdhHasBaseline)
            {
                _pdhHasBaseline = true;
                return (null, vramBytes);
            }

            double? gpuUsage = null;
            if (_pdhEngineCounter != IntPtr.Zero)
            {
                var engSamples = ReadPdhCounterArray(_pdhEngineCounter);
                if (engSamples != null)
                    gpuUsage = ComputeGpuUsageFromEngineSamples(engSamples, _dxgiLuid.LowPart, _dxgiLuid.HighPart);
            }

            return (gpuUsage, vramBytes);
        }
        catch
        {
            return (null, null);
        }
    }

    private List<(string InstanceName, double Value)>? ReadPdhCounterArray(IntPtr counter)
    {
        uint bufferSize = (uint)_pdhBufferBytes;
        uint itemCount = 0;
        uint status = PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref bufferSize, out itemCount, _pdhBuffer);
        if (status == PdhMoreData && bufferSize > 0)
        {
            if (bufferSize > 8 * 1024 * 1024)
                return null;

            var newBuf = Marshal.AllocHGlobal((int)bufferSize);
            if (_pdhBuffer != IntPtr.Zero)
                Marshal.FreeHGlobal(_pdhBuffer);
            _pdhBuffer = newBuf;
            _pdhBufferBytes = (int)bufferSize;

            status = PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref bufferSize, out itemCount, _pdhBuffer);
        }

        if (status != 0 || itemCount == 0 || _pdhBuffer == IntPtr.Zero)
            return null;

        var itemSize = Marshal.SizeOf<PdhFmtCounterValueItemW>();
        var samples = new List<(string InstanceName, double Value)>((int)Math.Min(itemCount, 1024));
        for (int i = 0; i < itemCount; i++)
        {
            var item = Marshal.PtrToStructure<PdhFmtCounterValueItemW>(IntPtr.Add(_pdhBuffer, i * itemSize));
            if (item.FmtValue.CStatus != PdhCstatusValidData && item.FmtValue.CStatus != PdhCstatusNewData)
                continue;

            var val = item.FmtValue.DoubleValue;
            if (!double.IsFinite(val) || val < 0)
                continue;

            var name = item.SzName != IntPtr.Zero ? Marshal.PtrToStringUni(item.SzName) ?? string.Empty : string.Empty;
            samples.Add((name, val));
        }

        return samples;
    }

    internal static ulong? ComputeGpuVramUsageFromMemorySamples(
        IEnumerable<(string InstanceName, double Value)> samples,
        uint luidLow,
        int luidHigh)
    {
        var luidToken = $"luid_0x{(uint)luidHigh:x8}_0x{luidLow:x8}";
        bool matched = false;
        ulong total = 0;

        foreach (var (instanceName, value) in samples)
        {
            if (string.IsNullOrEmpty(instanceName) || !double.IsFinite(value) || value < 0)
                continue;

            if (instanceName.IndexOf(luidToken, StringComparison.OrdinalIgnoreCase) < 0)
                continue;

            matched = true;
            var bytes = value >= MaxSafeUInt64AsDouble ? ulong.MaxValue : (ulong)value;
            total = ulong.MaxValue - total < bytes ? ulong.MaxValue : total + bytes;
        }

        return matched ? total : null;
    }

    /// <summary>
    /// Aggregates Windows PDH "\GPU Engine(*)\Utilization Percentage" instances for a specific adapter LUID
    /// using Windows Task Manager semantics: sum across PIDs per engine, then take the max across engines (clamped 0..100).
    /// </summary>
    internal static double? ComputeGpuUsageFromEngineSamples(
        IEnumerable<(string InstanceName, double Value)> samples,
        uint luidLow,
        int luidHigh)
    {
        var luidToken = $"luid_0x{(uint)luidHigh:x8}_0x{luidLow:x8}";
        Dictionary<string, double>? perEngine = null;

        foreach (var (instanceName, value) in samples)
        {
            if (string.IsNullOrEmpty(instanceName) || !double.IsFinite(value) || value < 0)
                continue;

            var luidPos = instanceName.IndexOf(luidToken, StringComparison.OrdinalIgnoreCase);
            if (luidPos < 0)
                continue;

            // Key by engine slice after "_phys_" (e.g. "0_eng_0_engtype_3d") so all PIDs on the same engine sum together.
            var engIdx = instanceName.IndexOf("_eng_", luidPos, StringComparison.OrdinalIgnoreCase);
            var engineKey = engIdx >= 0 ? instanceName.Substring(engIdx).ToLowerInvariant() : "default";

            perEngine ??= new Dictionary<string, double>(StringComparer.Ordinal);
            perEngine[engineKey] = perEngine.TryGetValue(engineKey, out var cur) ? cur + value : value;
        }

        if (perEngine == null || perEngine.Count == 0)
            return null;

        double maxEngine = 0.0;
        foreach (var sum in perEngine.Values)
        {
            if (sum > maxEngine)
                maxEngine = sum;
        }

        return Math.Clamp(maxEngine, 0.0, 100.0);
    }

    // ---- NVML dynamic backend ----

    private sealed class NvmlBackend : IDisposable
    {
        private const int NvmlSuccess = 0;
        private const uint NvmlTemperatureGpu = 0;

        private IntPtr _lib;
        private bool _initialized;
        private readonly NvmlShutdownDelegate _shutdown;
        private readonly NvmlDeviceGetUtilizationRatesDelegate _getUtil;
        private readonly NvmlDeviceGetTemperatureDelegate _getTemp;
        private readonly NvmlDeviceGetMemoryInfoDelegate _getMem;
        private readonly (IntPtr Handle, string Name)[] _devices;

        private NvmlBackend(
            IntPtr lib,
            NvmlShutdownDelegate shutdown,
            NvmlDeviceGetUtilizationRatesDelegate getUtil,
            NvmlDeviceGetTemperatureDelegate getTemp,
            NvmlDeviceGetMemoryInfoDelegate getMem,
            (IntPtr Handle, string Name)[] devices)
        {
            _lib = lib;
            _initialized = true;
            _shutdown = shutdown;
            _getUtil = getUtil;
            _getTemp = getTemp;
            _getMem = getMem;
            _devices = devices;
        }

        public static NvmlBackend? TryCreate()
        {
            IntPtr lib = IntPtr.Zero;
            if (!NativeLibrary.TryLoad("nvml.dll", out lib))
            {
                var nvsmiPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "NVIDIA Corporation", "NVSMI", "nvml.dll");
                if (!File.Exists(nvsmiPath) || !NativeLibrary.TryLoad(nvsmiPath, out lib))
                    return null;
            }

            bool inited = false;
            NvmlShutdownDelegate? shutdown = null;
            try
            {
                var init = TryGetDelegate<NvmlInitDelegate>(lib, "nvmlInit_v2")
                    ?? TryGetDelegate<NvmlInitDelegate>(lib, "nvmlInit");
                shutdown = TryGetDelegate<NvmlShutdownDelegate>(lib, "nvmlShutdown");
                var getCount = TryGetDelegate<NvmlDeviceGetCountDelegate>(lib, "nvmlDeviceGetCount_v2")
                    ?? TryGetDelegate<NvmlDeviceGetCountDelegate>(lib, "nvmlDeviceGetCount");
                var getHandle = TryGetDelegate<NvmlDeviceGetHandleByIndexDelegate>(lib, "nvmlDeviceGetHandleByIndex_v2")
                    ?? TryGetDelegate<NvmlDeviceGetHandleByIndexDelegate>(lib, "nvmlDeviceGetHandleByIndex");
                var getName = TryGetDelegate<NvmlDeviceGetNameDelegate>(lib, "nvmlDeviceGetName");
                var getUtil = TryGetDelegate<NvmlDeviceGetUtilizationRatesDelegate>(lib, "nvmlDeviceGetUtilizationRates");
                var getTemp = TryGetDelegate<NvmlDeviceGetTemperatureDelegate>(lib, "nvmlDeviceGetTemperature");
                var getMem = TryGetDelegate<NvmlDeviceGetMemoryInfoDelegate>(lib, "nvmlDeviceGetMemoryInfo");

                if (init == null || shutdown == null || getCount == null || getHandle == null ||
                    getUtil == null || getTemp == null || getMem == null)
                {
                    var toFree = lib;
                    lib = IntPtr.Zero;
                    NativeLibrary.Free(toFree);
                    return null;
                }

                if (init() != NvmlSuccess)
                {
                    var toFree = lib;
                    lib = IntPtr.Zero;
                    NativeLibrary.Free(toFree);
                    return null;
                }
                inited = true;

                if (getCount(out uint count) != NvmlSuccess || count == 0)
                {
                    inited = false;
                    shutdown();
                    var toFree = lib;
                    lib = IntPtr.Zero;
                    NativeLibrary.Free(toFree);
                    return null;
                }

                var devs = new List<(IntPtr Handle, string Name)>((int)Math.Min(count, 16));
                var nameBuf = new byte[96];
                for (uint i = 0; i < count && i < 16; i++)
                {
                    if (getHandle(i, out var dev) != NvmlSuccess || dev == IntPtr.Zero)
                        continue;

                    string name = "NVIDIA GPU";
                    if (getName != null && getName(dev, nameBuf, (uint)nameBuf.Length) == NvmlSuccess)
                    {
                        var nullIdx = Array.IndexOf(nameBuf, (byte)0);
                        var len = nullIdx >= 0 ? nullIdx : nameBuf.Length;
                        var parsed = Encoding.UTF8.GetString(nameBuf, 0, len).Trim();
                        if (!string.IsNullOrEmpty(parsed))
                            name = parsed;
                    }
                    devs.Add((dev, name));
                }

                if (devs.Count == 0)
                {
                    inited = false;
                    shutdown();
                    var toFree = lib;
                    lib = IntPtr.Zero;
                    NativeLibrary.Free(toFree);
                    return null;
                }

                return new NvmlBackend(lib, shutdown, getUtil, getTemp, getMem, devs.ToArray());
            }
            catch
            {
                if (inited && shutdown != null)
                    try { shutdown(); } catch { }
                if (lib != IntPtr.Zero)
                    try { NativeLibrary.Free(lib); } catch { }
                return null;
            }
        }

        public bool TrySample(out GpuReading reading)
        {
            reading = default;
            if (!_initialized || _devices.Length == 0)
                return false;

            bool foundAny = false;
            double bestScore = -1.0;
            ulong bestTotalVram = 0;
            GpuReading best = default;

            foreach (var (dev, name) in _devices)
            {
                double? usage = null;
                double? temp = null;
                double? vramPct = null;
                double? vramUsedGb = null;
                double? vramTotalGb = null;
                ulong totalVramBytes = 0;

                try
                {
                    if (_getUtil(dev, out var util) == NvmlSuccess)
                        usage = Math.Clamp((double)util.Gpu, 0.0, 100.0);

                    if (_getTemp(dev, NvmlTemperatureGpu, out uint rawTemp) == NvmlSuccess)
                        temp = HardwareMonitorService.NormalizePlausibleTemp(rawTemp);

                    if (_getMem(dev, out var mem) == NvmlSuccess && mem.Total > 0)
                    {
                        totalVramBytes = mem.Total;
                        var used = Math.Min(mem.Used, mem.Total);
                        vramTotalGb = Math.Round(mem.Total / BytesPerGb, 2);
                        vramUsedGb = Math.Round(used / BytesPerGb, 2);
                        vramPct = HardwareMonitorService.ComputeUsagePercent(used, mem.Total);
                    }
                }
                catch
                {
                    continue;
                }

                if (!usage.HasValue && !temp.HasValue && !vramPct.HasValue)
                    continue;

                var score = usage ?? -0.5;
                if (!foundAny || score > bestScore || (Math.Abs(score - bestScore) < 0.01 && totalVramBytes > bestTotalVram))
                {
                    foundAny = true;
                    bestScore = score;
                    bestTotalVram = totalVramBytes;
                    best = new GpuReading(
                        GpuUsagePercent: usage.HasValue ? Math.Round(usage.Value, 1) : null,
                        GpuTempCelsius: temp,
                        VramUsagePercent: vramPct.HasValue ? Math.Round(vramPct.Value, 1) : null,
                        VramUsedGb: vramUsedGb,
                        VramTotalGb: vramTotalGb,
                        GpuName: name,
                        GpuSource: "NVML");
                }
            }

            if (!foundAny)
                return false;

            reading = best;
            return true;
        }

        public void Dispose()
        {
            if (_initialized)
            {
                _initialized = false;
                try { _shutdown(); } catch { }
            }
            if (_lib != IntPtr.Zero)
            {
                try { NativeLibrary.Free(_lib); } catch { }
                _lib = IntPtr.Zero;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlUtilization
        {
            public uint Gpu;
            public uint Memory;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlMemory
        {
            public ulong Total;
            public ulong Free;
            public ulong Used;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlInitDelegate();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlShutdownDelegate();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlDeviceGetCountDelegate(out uint deviceCount);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlDeviceGetHandleByIndexDelegate(uint index, out IntPtr device);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlDeviceGetNameDelegate(IntPtr device, [Out] byte[] name, uint length);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlDeviceGetUtilizationRatesDelegate(IntPtr device, out NvmlUtilization utilization);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlDeviceGetTemperatureDelegate(IntPtr device, uint sensorType, out uint temp);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlDeviceGetMemoryInfoDelegate(IntPtr device, out NvmlMemory memory);
    }

    // ---- Optional AMD ADL dynamic backend ----

    private sealed class AdlBackend : IDisposable
    {
        private const int AdlOk = 0;

        private IntPtr _lib;
        private bool _initialized;
        private readonly AdlMainMallocCallback _mallocDelegate; // rooted for native lifetime
        private readonly AdlMainControlDestroyDelegate _destroy;
        private readonly AdlOverdrive5TemperatureGetDelegate? _getTemp;
        private readonly AdlOverdrive5CurrentActivityGetDelegate? _getActivity;
        private readonly int _adapterIndex;

        private AdlBackend(
            IntPtr lib,
            AdlMainMallocCallback mallocDelegate,
            AdlMainControlDestroyDelegate destroy,
            AdlOverdrive5TemperatureGetDelegate? getTemp,
            AdlOverdrive5CurrentActivityGetDelegate? getActivity,
            int adapterIndex)
        {
            _lib = lib;
            _initialized = true;
            _mallocDelegate = mallocDelegate;
            _destroy = destroy;
            _getTemp = getTemp;
            _getActivity = getActivity;
            _adapterIndex = adapterIndex;
        }

        public static AdlBackend? TryCreate()
        {
            var dllName = Environment.Is64BitProcess ? "atiadlxx.dll" : "atiadlxy.dll";
            if (!NativeLibrary.TryLoad(dllName, out var lib))
                return null;

            bool created = false;
            AdlMainControlDestroyDelegate? destroy = null;
            AdlMainMallocCallback? mallocCb = null;
            try
            {
                var create = TryGetDelegate<AdlMainControlCreateDelegate>(lib, "ADL_Main_Control_Create");
                destroy = TryGetDelegate<AdlMainControlDestroyDelegate>(lib, "ADL_Main_Control_Destroy");
                var numAdaptersFn = TryGetDelegate<AdlAdapterNumberOfAdaptersGetDelegate>(lib, "ADL_Adapter_NumberOfAdapters_Get");
                var getTemp = TryGetDelegate<AdlOverdrive5TemperatureGetDelegate>(lib, "ADL_Overdrive5_Temperature_Get");
                var getActivity = TryGetDelegate<AdlOverdrive5CurrentActivityGetDelegate>(lib, "ADL_Overdrive5_CurrentActivity_Get");

                if (create == null || destroy == null || numAdaptersFn == null || (getTemp == null && getActivity == null))
                {
                    var toFree = lib;
                    lib = IntPtr.Zero;
                    NativeLibrary.Free(toFree);
                    return null;
                }

                mallocCb = size => size > 0 ? Marshal.AllocHGlobal(size) : IntPtr.Zero;
                if (create(mallocCb, 1) != AdlOk)
                {
                    var toFree = lib;
                    lib = IntPtr.Zero;
                    NativeLibrary.Free(toFree);
                    return null;
                }
                created = true;

                if (numAdaptersFn(out int count) != AdlOk || count <= 0)
                {
                    created = false;
                    destroy();
                    var toFree = lib;
                    lib = IntPtr.Zero;
                    NativeLibrary.Free(toFree);
                    return null;
                }

                // Find first adapter index that answers temperature or activity cleanly.
                int selectedIndex = -1;
                for (int i = 0; i < count && i < 16; i++)
                {
                    if (getTemp != null)
                    {
                        var t = new AdlTemperature { Size = Marshal.SizeOf<AdlTemperature>() };
                        if (getTemp(i, 0, ref t) == AdlOk &&
                            HardwareMonitorService.NormalizePlausibleTemp(t.Temperature / 1000.0).HasValue)
                        {
                            selectedIndex = i;
                            break;
                        }
                    }

                    if (getActivity != null)
                    {
                        var a = new AdlPmActivity { Size = Marshal.SizeOf<AdlPmActivity>() };
                        if (getActivity(i, ref a) == AdlOk)
                        {
                            selectedIndex = i;
                            break;
                        }
                    }
                }

                if (selectedIndex < 0)
                {
                    created = false;
                    destroy();
                    var toFree = lib;
                    lib = IntPtr.Zero;
                    NativeLibrary.Free(toFree);
                    return null;
                }

                return new AdlBackend(lib, mallocCb, destroy, getTemp, getActivity, selectedIndex);
            }
            catch
            {
                if (created && destroy != null)
                {
                    created = false;
                    try { destroy(); } catch { }
                }
                if (lib != IntPtr.Zero)
                {
                    var toFree = lib;
                    lib = IntPtr.Zero;
                    try { NativeLibrary.Free(toFree); } catch { }
                }
                return null;
            }
            finally
            {
                GC.KeepAlive(mallocCb);
            }
        }

        public bool TrySample(out double? tempCelsius, out double? usagePercent)
        {
            tempCelsius = null;
            usagePercent = null;
            if (!_initialized)
                return false;

            try
            {
                if (_getTemp != null)
                {
                    var t = new AdlTemperature { Size = Marshal.SizeOf<AdlTemperature>() };
                    if (_getTemp(_adapterIndex, 0, ref t) == AdlOk)
                        tempCelsius = HardwareMonitorService.NormalizePlausibleTemp(t.Temperature / 1000.0);
                }

                if (_getActivity != null)
                {
                    var a = new AdlPmActivity { Size = Marshal.SizeOf<AdlPmActivity>() };
                    if (_getActivity(_adapterIndex, ref a) == AdlOk && a.ActivityPercent >= 0)
                        usagePercent = Math.Clamp((double)a.ActivityPercent, 0.0, 100.0);
                }
            }
            catch
            {
                return false;
            }

            return tempCelsius.HasValue || usagePercent.HasValue;
        }

        public void Dispose()
        {
            if (_initialized)
            {
                _initialized = false;
                try { _destroy(); } catch { }
            }
            if (_lib != IntPtr.Zero)
            {
                try { NativeLibrary.Free(_lib); } catch { }
                _lib = IntPtr.Zero;
            }
            GC.KeepAlive(_mallocDelegate);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AdlTemperature
        {
            public int Size;
            public int Temperature; // milli-Celsius
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AdlPmActivity
        {
            public int Size;
            public int EngineClock;
            public int MemoryClock;
            public int Vddc;
            public int ActivityPercent;
            public int CurrentPerformanceLevel;
            public int CurrentBusSpeed;
            public int CurrentBusLanes;
            public int MaximumBusLanes;
            public int Reserved;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr AdlMainMallocCallback(int size);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int AdlMainControlCreateDelegate(AdlMainMallocCallback callback, int enumConnectedAdapters);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int AdlMainControlDestroyDelegate();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int AdlAdapterNumberOfAdaptersGetDelegate(out int numAdapters);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int AdlOverdrive5TemperatureGetDelegate(int adapterIndex, int thermalControllerIndex, ref AdlTemperature temperature);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int AdlOverdrive5CurrentActivityGetDelegate(int adapterIndex, ref AdlPmActivity activity);
    }

    private static T? TryGetDelegate<T>(IntPtr lib, string exportName) where T : Delegate
    {
        return NativeLibrary.TryGetExport(lib, exportName, out var addr) && addr != IntPtr.Zero
            ? Marshal.GetDelegateForFunctionPointer<T>(addr)
            : null;
    }

    // ---- Native DXGI / D3DKMT / PDH interop ----

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DxgiAdapterDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public UIntPtr DedicatedVideoMemory;
        public UIntPtr DedicatedSystemMemory;
        public UIntPtr SharedSystemMemory;
        public Luid AdapterLuid;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DxgiQueryVideoMemoryInfo
    {
        public ulong Budget;
        public ulong CurrentUsage;
        public ulong AvailableForReservation;
        public ulong CurrentReservation;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapters1Delegate(IntPtr factory, uint adapter, out IntPtr ppAdapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDesc1Delegate(IntPtr adapter, out DxgiAdapterDesc1 pDesc);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int QueryVideoMemoryInfoDelegate(
        IntPtr adapter3,
        uint nodeIndex,
        uint memorySegmentGroup,
        out DxgiQueryVideoMemoryInfo pVideoMemoryInfo);

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(in Guid riid, out IntPtr ppFactory);

    [StructLayout(LayoutKind.Sequential)]
    private struct D3dkmtOpenAdapterFromLuid
    {
        public Luid AdapterLuid;
        public uint hAdapter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3dkmtCloseAdapter
    {
        public uint hAdapter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3dkmtQueryAdapterInfo
    {
        public uint hAdapter;
        public uint Type;
        public IntPtr pPrivateDriverData;
        public uint PrivateDriverDataSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3dkmtAdapterPerfData
    {
        public uint PhysicalAdapterIndex;
        public ulong MemoryFrequency;
        public ulong MaxMemoryFrequency;
        public ulong MaxMemoryFrequencyOC;
        public ulong MemoryBandwidth;
        public ulong PcieBandwidth;
        public uint FanRpm;
        public uint Power;
        public uint Temperature; // deci-Celsius
        public byte PowerStateOverride;
    }

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTOpenAdapterFromLuid(ref D3dkmtOpenAdapterFromLuid pData);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTQueryAdapterInfo(ref D3dkmtQueryAdapterInfo pData);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTCloseAdapter(ref D3dkmtCloseAdapter pData);

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValue
    {
        public uint CStatus;
        public uint Padding;
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValueItemW
    {
        public IntPtr SzName;
        public PdhFmtCounterValue FmtValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? szDataSource, IntPtr dwUserData, out IntPtr phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr hQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(
        IntPtr hCounter,
        uint dwFormat,
        ref uint lpdwBufferSize,
        out uint lpdwItemCount,
        IntPtr itemBuffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr hQuery);
}

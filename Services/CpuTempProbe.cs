using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;

namespace TodoApp.Services;

/// <summary>
/// Multi-tier zero-NuGet CPU temperature probe (HWiNFO SM2 -> LHM/OHM WMI -> Intel ESIF PDH -> native PDH Thermal Zone -> ACPI WMI).
/// Throttles thermal-zone and ACPI queries to protect sensitive laptop embedded controllers.
/// </summary>
internal sealed class CpuTempProbe : IDisposable
{
    private const string HwInfoGlobalMapName = @"Global\HWiNFO_SENS_SM2";
    private const string HwInfoLocalMapName = @"Local\HWiNFO_SENS_SM2";
    private const uint HwInfoSignature = 0x53695748u; // 'HWiS'
    private const uint HwInfoSensorTypeTemp = 1u;
    private const int HwInfoHeaderSize = 44;
    private const int HwInfoMaxBufferBytes = 16 * 1024 * 1024;

    private const string EsifTempCounterPath = @"\EsifDeviceInformation(*)\Temperature";
    private const string EsifRaplCounterPath = @"\EsifDeviceInformation(*)\RAPL Power";

    private const long HwInfoRetryIntervalMs = 30_000;
    private const long WmiHwMonitorMinIntervalMs = 1_000;
    private const long EsifMinIntervalMs = 1_000;
    private const long EsifHistoryStaleMs = 10_000;
    private const long ThermalZoneMinIntervalMs = 2_500;
    private const long AcpiMinIntervalMs = 3_000;
    internal const int EmptySampleBackoffThreshold = 3;
    internal const long EmptySampleBackoffMs = 60_000;

    private const uint PdhFmtDouble = 0x00000200u;
    private const uint PdhCstatusValidData = 0x00000000u;
    private const uint PdhCstatusNewData = 0x00000001u;
    private const uint PdhMoreData = 0x800007D2u;

    private bool _disposed;

    // Tier 1: HWiNFO shared memory
    private long _lastHwInfoProbeMs = long.MinValue;
    private bool _hwInfoActive;
    private byte[]? _hwInfoScratch;

    // Tier 2: LHM / OHM WMI (checked once at init)
    private bool _wmiHwMonitorChecked;
    private string? _wmiHwMonitorNamespace;
    private string? _wmiHwMonitorSource;
    private long _lastWmiHwMonitorReadMs = long.MinValue;
    private double? _cachedWmiHwMonitorTemp;

    // Tier 3: Native Intel ESIF / Innovation Platform Framework PDH (\EsifDeviceInformation(*)\Temperature)
    private bool _esifInitialized;
    private bool _esifUnavailable;
    private IntPtr _esifQuery;
    private IntPtr _esifTempCounter;
    private IntPtr _esifRaplCounter;
    private IntPtr _esifBuffer;
    private int _esifBufferBytes;
    private long _lastEsifReadMs = long.MinValue;
    private long _lastEsifValidSampleMs = long.MinValue;
    private double? _cachedEsifTemp;
    private int _esifConsecutiveEmpty;
    private long _esifBackoffUntilMs = long.MinValue;
    private double _esifM0;
    private double _esifM1;
    private double _esifM2;
    private int _esifMedianCount;
    private int _esifMedianNextIdx;

    // Tier 4: Native PDH Thermal Zone Information
    private bool _pdhInitialized;
    private bool _pdhUnavailable;
    private bool _pdhUseHighPrecision;
    private bool _pdhTestedHighPrecision;
    private IntPtr _pdhQuery;
    private IntPtr _pdhCounter;
    private IntPtr _pdhBuffer;
    private int _pdhBufferBytes;
    private long _lastPdhReadMs = long.MinValue;
    private double? _cachedPdhTemp;
    private int _pdhConsecutiveEmpty;
    private long _pdhBackoffUntilMs = long.MinValue;

    // Tier 5: MSAcpi_ThermalZoneTemperature (root\WMI, permanently disabled on access/error)
    private bool _acpiPermanentlyDisabled;
    private long _lastAcpiReadMs = long.MinValue;
    private double? _cachedAcpiTemp;
    private int _acpiConsecutiveEmpty;
    private long _acpiBackoffUntilMs = long.MinValue;

    // 测试注入点（生产均为 null，零开销）
    internal Func<long>? ClockMsOverride { get; set; }
    internal Func<double?>? EsifSampleOverride { get; set; }
    internal Func<double?>? PdhSampleOverride { get; set; }
    internal Func<(bool Success, double? TempCelsius)>? AcpiQueryOverride { get; set; }
    internal bool SkipHigherTiersForTest { get; set; }

    public void ResetTransientState()
    {
        _esifMedianCount = 0;
        _esifMedianNextIdx = 0;
        _lastEsifValidSampleMs = long.MinValue;
    }

    public (double? TempCelsius, string? Source) Sample()
    {
        if (_disposed)
            return (null, null);

        var nowMs = ClockMsOverride?.Invoke() ?? (Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency);

        if (!SkipHigherTiersForTest)
        {
            // Tier 1: HWiNFO shared memory (pure RAM read, zero EC traffic)
            if (_hwInfoActive || ShouldProbe(nowMs, _lastHwInfoProbeMs, HwInfoRetryIntervalMs))
            {
                _lastHwInfoProbeMs = nowMs;
                var hwInfoTemp = TryReadHwInfo();
                if (hwInfoTemp.HasValue)
                {
                    _hwInfoActive = true;
                    return (hwInfoTemp, "HWiNFO");
                }
                _hwInfoActive = false;
            }

            // Tier 2: LibreHardwareMonitor / OpenHardwareMonitor WMI (probed once at init)
            var wmiHwTemp = TryReadWmiHardwareMonitor(nowMs);
            if (wmiHwTemp.HasValue)
                return (wmiHwTemp, _wmiHwMonitorSource);
        }

        // Tier 3: Native Intel ESIF / IPF Processor Participant PDH (direct CPU silicon sensor, zero EC lag, 3-sample median filtered)
        if (!SkipHigherTiersForTest || EsifSampleOverride != null)
        {
            var esifTemp = TryReadEsifCpuTemp(nowMs);
            if (esifTemp.HasValue)
                return (esifTemp, "ESIF");
        }

        // Tier 4: Native PDH \Thermal Zone Information(*) (throttled >= 2500ms, 60s backoff after 3 consecutive empty reads)
        var pdhTemp = TryReadPdhThermalZone(nowMs);
        if (pdhTemp.HasValue)
            return (pdhTemp, "ThermalZone");

        // Tier 5: MSAcpi_ThermalZoneTemperature (throttled >= 3000ms, cached-off on failure, 60s backoff after 3 empty reads)
        var acpiTemp = TryReadAcpiThermalZone(nowMs);
        if (acpiTemp.HasValue)
            return (acpiTemp, "ACPI");

        return (null, null);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        CloseEsifPdh();
        if (_esifBuffer != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_esifBuffer);
            _esifBuffer = IntPtr.Zero;
            _esifBufferBytes = 0;
        }
        ClosePdh();
        if (_pdhBuffer != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_pdhBuffer);
            _pdhBuffer = IntPtr.Zero;
            _pdhBufferBytes = 0;
        }
        _hwInfoScratch = null;
    }

    private static bool ShouldProbe(long nowMs, long lastMs, long minIntervalMs)
    {
        return lastMs == long.MinValue || (nowMs - lastMs) >= minIntervalMs;
    }

    private double? TryReadHwInfo() =>
        TryReadHwInfoFromMap(HwInfoGlobalMapName) ?? TryReadHwInfoFromMap(HwInfoLocalMapName);

    private double? TryReadHwInfoFromMap(string mapName)
    {
        try
        {
            using var mmf = MemoryMappedFile.OpenExisting(mapName, MemoryMappedFileRights.Read);
            using var view = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            var capacity = view.Capacity;
            if (capacity < HwInfoHeaderSize)
                return null;

            var header = new byte[HwInfoHeaderSize];
            view.ReadArray(0, header, 0, HwInfoHeaderSize);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0, 4)) != HwInfoSignature)
                return null;

            var sensorOffset = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(20, 4));
            var sensorSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(24, 4));
            var sensorCount = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(28, 4));
            var readingOffset = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(32, 4));
            var readingSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(36, 4));
            var readingCount = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(40, 4));

            var sensorEnd = (ulong)sensorOffset + (ulong)sensorSize * sensorCount;
            var readingEnd = (ulong)readingOffset + (ulong)readingSize * readingCount;
            var needed = Math.Max(sensorEnd, readingEnd);
            if (needed < HwInfoHeaderSize || needed > (ulong)capacity || needed > HwInfoMaxBufferBytes)
                return null;

            var totalBytes = (int)needed;
            if (_hwInfoScratch == null || _hwInfoScratch.Length < totalBytes)
                _hwInfoScratch = new byte[totalBytes];

            view.ReadArray(0, _hwInfoScratch, 0, totalBytes);
            return ParseHwInfoSharedMemory(_hwInfoScratch.AsSpan(0, totalBytes));
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    private double? TryReadWmiHardwareMonitor(long nowMs)
    {
        if (!_wmiHwMonitorChecked)
        {
            _wmiHwMonitorChecked = true;
            if (WmiComHelper.NamespaceExists(@"root\LibreHardwareMonitor"))
            {
                _wmiHwMonitorNamespace = @"root\LibreHardwareMonitor";
                _wmiHwMonitorSource = "LHM";
            }
            else if (WmiComHelper.NamespaceExists(@"root\OpenHardwareMonitor"))
            {
                _wmiHwMonitorNamespace = @"root\OpenHardwareMonitor";
                _wmiHwMonitorSource = "OHM";
            }
        }

        if (_wmiHwMonitorNamespace == null)
            return null;

        if (!ShouldProbe(nowMs, _lastWmiHwMonitorReadMs, WmiHwMonitorMinIntervalMs))
            return _cachedWmiHwMonitorTemp;

        _lastWmiHwMonitorReadMs = nowMs;

        if (!WmiComHelper.TryQuerySensors(_wmiHwMonitorNamespace, "SELECT Name, Value FROM Sensor WHERE SensorType='Temperature'", out var rows))
        {
            // Namespace became unavailable or WMI failed; keep cached value or fall through cleanly.
            _cachedWmiHwMonitorTemp = null;
            return null;
        }

        int bestScore = -1;
        double? bestTemp = null;
        foreach (var (name, rawVal) in rows)
        {
            var temp = HardwareMonitorService.NormalizePlausibleTemp(rawVal);
            if (!temp.HasValue)
                continue;

            var score = ScoreCpuTempLabel(name, sensorName: null);
            if (score <= 0)
                continue;

            if (score > bestScore || (score == bestScore && (!bestTemp.HasValue || temp.Value > bestTemp.Value)))
            {
                bestScore = score;
                bestTemp = temp.Value;
            }
        }

        _cachedWmiHwMonitorTemp = bestTemp;
        return bestTemp;
    }

    private double? TryReadEsifCpuTemp(long nowMs)
    {
        if (_esifUnavailable)
            return null;

        if (_esifBackoffUntilMs != long.MinValue && nowMs < _esifBackoffUntilMs)
            return null;

        if (!ShouldProbe(nowMs, _lastEsifReadMs, EsifMinIntervalMs))
            return _cachedEsifTemp;

        _lastEsifReadMs = nowMs;

        double? rawTemp;
        if (EsifSampleOverride != null)
        {
            rawTemp = HardwareMonitorService.NormalizePlausibleTemp(EsifSampleOverride());
        }
        else
        {
            if (!_esifInitialized)
            {
                _esifInitialized = true;
                if (!TryOpenEsifPdhCounters())
                {
                    _esifUnavailable = true;
                    return null;
                }
            }

            rawTemp = CollectEsifCpuTemp();
        }

        double? smoothedTemp = null;
        if (rawTemp.HasValue)
        {
            _esifConsecutiveEmpty = 0;
            _esifBackoffUntilMs = long.MinValue;
            smoothedTemp = PushEsifSample(rawTemp.Value, nowMs);
        }
        else
        {
            _esifConsecutiveEmpty++;
            if (_esifConsecutiveEmpty >= EmptySampleBackoffThreshold)
            {
                _esifBackoffUntilMs = nowMs + EmptySampleBackoffMs;
                ResetTransientState();
            }
        }

        _cachedEsifTemp = smoothedTemp;
        return smoothedTemp;
    }

    private double PushEsifSample(double sample, long nowMs)
    {
        if (_lastEsifValidSampleMs == long.MinValue || (nowMs - _lastEsifValidSampleMs) > EsifHistoryStaleMs)
        {
            _esifMedianCount = 0;
            _esifMedianNextIdx = 0;
        }
        _lastEsifValidSampleMs = nowMs;

        if (_esifMedianCount == 0)
        {
            _esifM0 = sample;
            _esifMedianCount = 1;
            _esifMedianNextIdx = 1;
            return Math.Round(sample, 1);
        }

        if (_esifMedianCount == 1)
        {
            _esifM1 = sample;
            _esifMedianCount = 2;
            _esifMedianNextIdx = 2;
            return Math.Round((_esifM0 + _esifM1) * 0.5, 1);
        }

        if (_esifMedianNextIdx == 0)
            _esifM0 = sample;
        else if (_esifMedianNextIdx == 1)
            _esifM1 = sample;
        else
            _esifM2 = sample;

        _esifMedianCount = 3;
        _esifMedianNextIdx = (_esifMedianNextIdx + 1) % 3;
        return Math.Round(Median3(_esifM0, _esifM1, _esifM2), 1);
    }

    internal static double Median3(double a, double b, double c)
    {
        if (a > b)
            (a, b) = (b, a);
        if (b > c)
            (b, c) = (c, b);
        if (a > b)
            (a, b) = (b, a);
        return b;
    }

    private bool TryOpenEsifPdhCounters()
    {
        CloseEsifPdh();
        IntPtr query = IntPtr.Zero;
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out query) != 0 || query == IntPtr.Zero)
                return false;

            if (PdhAddEnglishCounterW(query, EsifTempCounterPath, IntPtr.Zero, out var tempCounter) != 0 || tempCounter == IntPtr.Zero)
            {
                PdhCloseQuery(query);
                query = IntPtr.Zero;
                return false;
            }

            // RAPL Power is optional metadata used to disambiguate the CPU Package domain from auxiliary participants.
            if (PdhAddEnglishCounterW(query, EsifRaplCounterPath, IntPtr.Zero, out var raplCounter) != 0)
                raplCounter = IntPtr.Zero;

            _esifQuery = query;
            query = IntPtr.Zero;
            _esifTempCounter = tempCounter;
            _esifRaplCounter = raplCounter;
            return true;
        }
        catch
        {
            if (query != IntPtr.Zero)
            {
                try { PdhCloseQuery(query); } catch { }
            }
            CloseEsifPdh();
            return false;
        }
    }

    private double? CollectEsifCpuTemp()
    {
        if (_esifQuery == IntPtr.Zero || _esifTempCounter == IntPtr.Zero)
            return null;

        try
        {
            if (PdhCollectQueryData(_esifQuery) != 0)
                return null;

            var temps = ReadEsifCounterArray(_esifTempCounter);
            if (temps == null || temps.Count == 0)
                return null;

            List<(string InstanceName, double Value)>? rapls = null;
            if (_esifRaplCounter != IntPtr.Zero)
                rapls = ReadEsifCounterArray(_esifRaplCounter);

            var merged = new List<(string InstanceName, double TempCelsius, double? RaplPower)>(temps.Count);
            for (int i = 0; i < temps.Count; i++)
            {
                var (inst, tempVal) = temps[i];
                double? raplVal = null;
                if (rapls != null)
                {
                    if (i < rapls.Count && string.Equals(rapls[i].InstanceName, inst, StringComparison.OrdinalIgnoreCase))
                    {
                        raplVal = rapls[i].Value;
                    }
                    else
                    {
                        for (int j = 0; j < rapls.Count; j++)
                        {
                            if (string.Equals(rapls[j].InstanceName, inst, StringComparison.OrdinalIgnoreCase))
                            {
                                raplVal = rapls[j].Value;
                                break;
                            }
                        }
                    }
                }
                merged.Add((inst, tempVal, raplVal));
            }

            return SelectEsifCpuTemp(merged);
        }
        catch
        {
            return null;
        }
    }

    private List<(string InstanceName, double Value)>? ReadEsifCounterArray(IntPtr counter)
    {
        uint bufferSize = (uint)_esifBufferBytes;
        uint itemCount = 0;
        uint status = PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref bufferSize, out itemCount, _esifBuffer);
        if (status == PdhMoreData && bufferSize > 0)
        {
            if (bufferSize > 4 * 1024 * 1024)
                return null;

            var newBuf = Marshal.AllocHGlobal((int)bufferSize);
            if (_esifBuffer != IntPtr.Zero)
                Marshal.FreeHGlobal(_esifBuffer);
            _esifBuffer = newBuf;
            _esifBufferBytes = (int)bufferSize;

            status = PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref bufferSize, out itemCount, _esifBuffer);
        }

        if (status != 0 || itemCount == 0 || _esifBuffer == IntPtr.Zero)
            return null;

        var itemSize = Marshal.SizeOf<PdhFmtCounterValueItemW>();
        var list = new List<(string InstanceName, double Value)>((int)Math.Min(itemCount, 64));
        for (int i = 0; i < itemCount; i++)
        {
            var item = Marshal.PtrToStructure<PdhFmtCounterValueItemW>(IntPtr.Add(_esifBuffer, i * itemSize));
            if (item.FmtValue.CStatus != PdhCstatusValidData && item.FmtValue.CStatus != PdhCstatusNewData)
                continue;

            var raw = item.FmtValue.DoubleValue;
            if (!double.IsFinite(raw))
                continue;

            var name = item.SzName != IntPtr.Zero ? Marshal.PtrToStringUni(item.SzName) ?? string.Empty : string.Empty;
            list.Add((name, raw));
        }

        return list;
    }

    private void CloseEsifPdh()
    {
        if (_esifQuery != IntPtr.Zero)
        {
            try { PdhCloseQuery(_esifQuery); } catch { }
            _esifQuery = IntPtr.Zero;
            _esifTempCounter = IntPtr.Zero;
            _esifRaplCounter = IntPtr.Zero;
        }
    }

    /// <summary>
    /// Selects the Intel CPU Package temperature from Windows PDH "\EsifDeviceInformation(*)\Temperature" instances.
    /// Requires a CPU RAPL power domain or Intel PCI/CPU Processor Participant identifier, excluding auxiliary thermistors.
    /// </summary>
    internal static double? SelectEsifCpuTemp(IEnumerable<(string InstanceName, double TempCelsius, double? RaplPower)> samples)
    {
        int bestTier = -1;
        double bestRapl = -1.0;
        double? bestTemp = null;

        foreach (var (instanceName, rawTemp, raplPower) in samples)
        {
            var c = HardwareMonitorService.NormalizePlausibleTemp(rawTemp);
            if (!c.HasValue)
                continue;

            var name = instanceName ?? string.Empty;
            if (ContainsAny(name, "WIFI", "WLAN", "BAT", "CHG", "SSD", "NVME", "DISK", "AMB", "SKIN", "SEN", "WWAN", "CAM", "DISP", "PCH", "VRM", "GPU"))
                continue;

            bool isCpuParticipant = ContainsAny(name, @"PCI\VEN_8086", "VEN_8086", "TCPU", "B0D4", "CPU", "PROC");
            double rapl = (raplPower.HasValue && double.IsFinite(raplPower.Value) && raplPower.Value > 0.0)
                ? raplPower.Value
                : 0.0;
            bool isPrimaryDomain = name.EndsWith("_0", StringComparison.Ordinal);

            int tier;
            if (rapl > 0.0 && isCpuParticipant)
                tier = isPrimaryDomain ? 5 : 4;
            else if (rapl > 0.0)
                tier = 3;
            else if (isCpuParticipant)
                tier = isPrimaryDomain ? 2 : 1;
            else
                continue; // Unnamed non-RAPL ACPI\INT3403 board thermistor: do not misreport as CPU temperature.

            bool better = tier > bestTier
                || (tier == bestTier && rapl > bestRapl)
                || (tier == bestTier && Math.Abs(rapl - bestRapl) < 0.001 && (!bestTemp.HasValue || c.Value > bestTemp.Value));

            if (better)
            {
                bestTier = tier;
                bestRapl = rapl;
                bestTemp = c.Value;
            }
        }

        return bestTemp;
    }

    private double? TryReadPdhThermalZone(long nowMs)
    {
        if (_pdhUnavailable)
            return null;

        if (_pdhBackoffUntilMs != long.MinValue && nowMs < _pdhBackoffUntilMs)
            return null;

        if (!ShouldProbe(nowMs, _lastPdhReadMs, ThermalZoneMinIntervalMs))
            return _cachedPdhTemp;

        _lastPdhReadMs = nowMs;

        double? temp;
        if (PdhSampleOverride != null)
        {
            temp = HardwareMonitorService.NormalizePlausibleTemp(PdhSampleOverride());
        }
        else
        {
            if (!_pdhInitialized)
            {
                _pdhInitialized = true;
                // Try 0.1°C High Precision Temperature first, fallback to integer Kelvin Temperature.
                if (TryOpenPdhCounter(@"\Thermal Zone Information(*)\High Precision Temperature"))
                {
                    _pdhUseHighPrecision = true;
                }
                else if (TryOpenPdhCounter(@"\Thermal Zone Information(*)\Temperature"))
                {
                    _pdhUseHighPrecision = false;
                }
                else
                {
                    _pdhUnavailable = true;
                    return null;
                }
            }

            temp = CollectPdhThermalZone(_pdhUseHighPrecision);
            if (!temp.HasValue && _pdhUseHighPrecision && !_pdhTestedHighPrecision)
            {
                // Some machines expose the High Precision counter definition but report 0; fallback to standard Temperature.
                _pdhTestedHighPrecision = true;
                ClosePdh();
                if (TryOpenPdhCounter(@"\Thermal Zone Information(*)\Temperature"))
                {
                    _pdhUseHighPrecision = false;
                    temp = CollectPdhThermalZone(highPrecision: false);
                }
                else
                {
                    _pdhUnavailable = true;
                }
            }
            else if (_pdhUseHighPrecision)
            {
                _pdhTestedHighPrecision = true;
            }
        }

        if (temp.HasValue)
        {
            _pdhConsecutiveEmpty = 0;
            _pdhBackoffUntilMs = long.MinValue;
        }
        else
        {
            _pdhConsecutiveEmpty++;
            if (_pdhConsecutiveEmpty >= EmptySampleBackoffThreshold)
                _pdhBackoffUntilMs = nowMs + EmptySampleBackoffMs;
        }

        _cachedPdhTemp = temp;
        return temp;
    }

    private bool TryOpenPdhCounter(string counterPath)
    {
        ClosePdh();
        IntPtr query = IntPtr.Zero;
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out query) != 0 || query == IntPtr.Zero)
                return false;

            if (PdhAddEnglishCounterW(query, counterPath, IntPtr.Zero, out var counter) != 0 || counter == IntPtr.Zero)
            {
                PdhCloseQuery(query);
                query = IntPtr.Zero;
                return false;
            }

            _pdhQuery = query;
            query = IntPtr.Zero;
            _pdhCounter = counter;
            return true;
        }
        catch
        {
            if (query != IntPtr.Zero)
            {
                try { PdhCloseQuery(query); } catch { }
            }
            ClosePdh();
            return false;
        }
    }

    private double? CollectPdhThermalZone(bool highPrecision)
    {
        if (_pdhQuery == IntPtr.Zero || _pdhCounter == IntPtr.Zero)
            return null;

        try
        {
            if (PdhCollectQueryData(_pdhQuery) != 0)
                return null;

            uint bufferSize = (uint)_pdhBufferBytes;
            uint itemCount = 0;
            uint status = PdhGetFormattedCounterArrayW(_pdhCounter, PdhFmtDouble, ref bufferSize, out itemCount, _pdhBuffer);
            if (status == PdhMoreData && bufferSize > 0)
            {
                if (bufferSize > 4 * 1024 * 1024)
                    return null;

                var newBuf = Marshal.AllocHGlobal((int)bufferSize);
                if (_pdhBuffer != IntPtr.Zero)
                    Marshal.FreeHGlobal(_pdhBuffer);
                _pdhBuffer = newBuf;
                _pdhBufferBytes = (int)bufferSize;

                status = PdhGetFormattedCounterArrayW(_pdhCounter, PdhFmtDouble, ref bufferSize, out itemCount, _pdhBuffer);
            }

            if (status != 0 || itemCount == 0 || _pdhBuffer == IntPtr.Zero)
                return null;

            var itemSize = Marshal.SizeOf<PdhFmtCounterValueItemW>();
            var list = new List<(string InstanceName, double Celsius)>((int)Math.Min(itemCount, 64));

            for (int i = 0; i < itemCount; i++)
            {
                var item = Marshal.PtrToStructure<PdhFmtCounterValueItemW>(IntPtr.Add(_pdhBuffer, i * itemSize));
                if (item.FmtValue.CStatus != PdhCstatusValidData && item.FmtValue.CStatus != PdhCstatusNewData)
                    continue;

                var raw = item.FmtValue.DoubleValue;
                var celsius = highPrecision
                    ? HardwareMonitorService.DeciKelvinToCelsius(raw)
                    : HardwareMonitorService.KelvinToCelsius(raw);
                if (!celsius.HasValue)
                    continue;

                var name = item.SzName != IntPtr.Zero ? Marshal.PtrToStringUni(item.SzName) ?? string.Empty : string.Empty;
                list.Add((name, celsius.Value));
            }

            return SelectThermalZoneTemp(list);
        }
        catch
        {
            return null;
        }
    }

    private void ClosePdh()
    {
        if (_pdhQuery != IntPtr.Zero)
        {
            try { PdhCloseQuery(_pdhQuery); } catch { }
            _pdhQuery = IntPtr.Zero;
            _pdhCounter = IntPtr.Zero;
        }
    }

    private double? TryReadAcpiThermalZone(long nowMs)
    {
        if (_acpiPermanentlyDisabled)
            return null;

        if (_acpiBackoffUntilMs != long.MinValue && nowMs < _acpiBackoffUntilMs)
            return null;

        if (!ShouldProbe(nowMs, _lastAcpiReadMs, AcpiMinIntervalMs))
            return _cachedAcpiTemp;

        _lastAcpiReadMs = nowMs;

        var result = AcpiQueryOverride != null ? AcpiQueryOverride() : TryQueryAcpiThermalZonesOnce();
        if (!result.Success)
        {
            _acpiPermanentlyDisabled = true;
            _cachedAcpiTemp = null;
            return null;
        }

        var temp = HardwareMonitorService.NormalizePlausibleTemp(result.TempCelsius);
        if (temp.HasValue)
        {
            _acpiConsecutiveEmpty = 0;
            _acpiBackoffUntilMs = long.MinValue;
        }
        else
        {
            _acpiConsecutiveEmpty++;
            if (_acpiConsecutiveEmpty >= EmptySampleBackoffThreshold)
                _acpiBackoffUntilMs = nowMs + EmptySampleBackoffMs;
        }

        _cachedAcpiTemp = temp;
        return temp;
    }

    internal static bool TryParseWmiRow(object? nameObj, object? valObj, out string name, out double value)
    {
        name = string.Empty;
        value = 0.0;
        if (valObj is null or DBNull)
            return false;

        try
        {
            var parsed = Convert.ToDouble(valObj, System.Globalization.CultureInfo.InvariantCulture);
            if (!double.IsFinite(parsed))
                return false;

            name = nameObj is null or DBNull ? string.Empty : nameObj.ToString() ?? string.Empty;
            value = parsed;
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsAcpiCriticalTripDummy(double rawDeciKelvin, double? criticalTripDeciKelvin)
    {
        if (!double.IsFinite(rawDeciKelvin) || rawDeciKelvin <= 0.0)
            return false;

        if (!criticalTripDeciKelvin.HasValue || !double.IsFinite(criticalTripDeciKelvin.Value))
            return false;

        // Valid ACPI _CRT trip points are strictly above 0°C (2732 dK). A running OS cannot legitimately sit at >= _CRT.
        return criticalTripDeciKelvin.Value > 2732.0 && rawDeciKelvin >= criticalTripDeciKelvin.Value - 0.5;
    }

    internal static (bool Success, double? TempCelsius) TryQueryAcpiThermalZonesOnce()
    {
        if (!WmiComHelper.TryQueryThermalZones(@"root\WMI", "SELECT InstanceName, CurrentTemperature, CriticalTripPoint FROM MSAcpi_ThermalZoneTemperature", out var rows))
            return (false, null);

        var samples = new List<(string InstanceName, double Celsius)>(rows.Count);
        foreach (var (name, rawDeciKelvin, criticalTripDeciKelvin) in rows)
        {
            if (IsAcpiCriticalTripDummy(rawDeciKelvin, criticalTripDeciKelvin))
                continue;

            var c = HardwareMonitorService.DeciKelvinToCelsius(rawDeciKelvin);
            if (c.HasValue)
                samples.Add((name, c.Value));
        }

        return (true, SelectThermalZoneTemp(samples));
    }

    internal static double? SelectThermalZoneTemp(IEnumerable<(string InstanceName, double Celsius)> samples)
    {
        int bestTier = -1;
        double? bestTemp = null;

        foreach (var (instanceName, rawCelsius) in samples)
        {
            var c = HardwareMonitorService.NormalizePlausibleTemp(rawCelsius);
            if (!c.HasValue)
                continue;

            var name = instanceName ?? string.Empty;
            // Check non-CPU exclusions BEFORE generic zone tokens so WMI paths like "ACPI\ThermalZone\BAT0_0" or "PCH0_0" are never promoted.
            if (ContainsAny(name, "BAT", "CHG", "WIFI", "WLAN", "SSD", "NVME", "DISK", "AMB", "PCH", "VRM", "MOS", "GPU", "SKIN", "DIMM", "MEM"))
                continue;

            int tier = 1;
            if (ContainsAny(name, "CPU", "PKG", "PROC", "CORE"))
                tier = 3;
            else if (ContainsAny(name, "TZ00", "TZ01", "THRM", "TZS0"))
                tier = 2;

            if (tier > bestTier || (tier == bestTier && (!bestTemp.HasValue || c.Value > bestTemp.Value)))
            {
                bestTier = tier;
                bestTemp = c.Value;
            }
        }

        return bestTemp;
    }

    internal static double? ParseHwInfoSharedMemory(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < HwInfoHeaderSize)
            return null;

        var sig = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(0, 4));
        if (sig != HwInfoSignature)
            return null;

        var sensorOffset = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(20, 4));
        var sensorSize = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(24, 4));
        var sensorCount = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(28, 4));
        var readingOffset = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(32, 4));
        var readingSize = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(36, 4));
        var readingCount = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(40, 4));

        if (readingSize < 292 || readingCount == 0)
            return null;

        var readingEnd = (ulong)readingOffset + (ulong)readingSize * readingCount;
        if (readingEnd > (ulong)buffer.Length)
            return null;

        string[]? sensorNames = null;
        if (sensorSize >= 136 && sensorCount > 0 && sensorCount <= 4096)
        {
            var sensorEnd = (ulong)sensorOffset + (ulong)sensorSize * sensorCount;
            if (sensorEnd <= (ulong)buffer.Length)
            {
                sensorNames = new string[sensorCount];
                for (uint i = 0; i < sensorCount; i++)
                {
                    var pos = (int)(sensorOffset + i * sensorSize);
                    sensorNames[i] = ReadNullTerminatedAscii(buffer.Slice(pos + 8, 128));
                }
            }
        }

        int bestScore = -1;
        double? bestTemp = null;

        for (uint i = 0; i < readingCount; i++)
        {
            var pos = (int)(readingOffset + i * readingSize);
            var type = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(pos, 4));
            if (type != HwInfoSensorTypeTemp)
                continue;

            var sensorIdx = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(pos + 4, 4));
            var labelOrig = ReadNullTerminatedAscii(buffer.Slice(pos + 12, 128));
            var labelUser = ReadNullTerminatedAscii(buffer.Slice(pos + 140, 128));
            var unit = ReadNullTerminatedAscii(buffer.Slice(pos + 268, 16));
            var value = BinaryPrimitives.ReadDoubleLittleEndian(buffer.Slice(pos + 284, 8));

            if (!double.IsFinite(value))
                continue;

            if (unit.Contains('F', StringComparison.OrdinalIgnoreCase) && !unit.Contains('C', StringComparison.OrdinalIgnoreCase))
                value = (value - 32.0) * 5.0 / 9.0;

            var celsius = HardwareMonitorService.NormalizePlausibleTemp(value);
            if (!celsius.HasValue)
                continue;

            var sensorName = (sensorNames != null && sensorIdx < sensorNames.Length) ? sensorNames[sensorIdx] : null;
            var label = !string.IsNullOrWhiteSpace(labelOrig) ? labelOrig : labelUser;
            var score = ScoreCpuTempLabel(label, sensorName);
            if (score <= 0)
                continue;

            if (score > bestScore || (score == bestScore && (!bestTemp.HasValue || celsius.Value > bestTemp.Value)))
            {
                bestScore = score;
                bestTemp = celsius.Value;
            }
        }

        return bestTemp;
    }

    private static int ScoreCpuTempLabel(string? label, string? sensorName)
    {
        if (string.IsNullOrWhiteSpace(label))
            return 0;

        // Exclude non-temperature-absolute or non-CPU sensors.
        if (ContainsAny(label, "Distance", "Limit", "Throttling", "Critical", "Offset", "GPU", "PCH", "VRM", "MOS", "Motherboard", "System", "Chassis", "Drive", "SSD", "NVMe", "DIMM", "Memory", "RAM", "Battery", "Ambient", "VR "))
            return 0;

        if (!string.IsNullOrWhiteSpace(sensorName) &&
            ContainsAny(sensorName, "GPU", "NVIDIA", "Radeon", "GeForce", "NVMe", "SSD", "SMART", "Drive", "Battery", "DIMM"))
            return 0;

        if (ContainsAny(label, "CPU Die (average)", "Core Average"))
            return 105;

        if (ContainsAny(label, "CPU Package", "Tctl/Tdie", "Tdie"))
            return 100;

        if (ContainsAny(label, "Core Max"))
            return 90;

        if (ContainsAny(label, "CPU (Tctl)", "CPU Core", "CPU IA Cores", "Package"))
            return 85;

        if (ContainsAny(label, "Core 0", "Core #0", "Core #1", "P-Core 0", "CPU"))
        {
            if (string.IsNullOrWhiteSpace(sensorName) || ContainsAny(sensorName, "CPU", "Intel", "AMD", "Ryzen", "Core", "Enhanced", "DTS"))
                return 65;
            return 50;
        }

        return 0;
    }

    private static bool ContainsAny(string haystack, params string[] needles)
    {
        foreach (var needle in needles)
        {
            if (haystack.Contains(needle, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string ReadNullTerminatedAscii(ReadOnlySpan<byte> bytes)
    {
        var nullIdx = bytes.IndexOf((byte)0);
        var slice = nullIdx >= 0 ? bytes.Slice(0, nullIdx) : bytes;
        return slice.IsEmpty ? string.Empty : Encoding.ASCII.GetString(slice);
    }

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

    /// <summary>
    /// Minimal zero-NuGet WMI COM wrapper using standard Windows IWbemLocator / IWbemServices.
    /// </summary>
    private static class WmiComHelper
    {
        private static readonly Guid ClsidWbemLocator = new("4590F811-1D3A-11D0-891F-00AA004B2E24");
        private static readonly Guid IidIWbemLocator = new("DC12A687-737F-11CF-884D-00AA004B2E24");

        private const uint ClsctxInprocServer = 0x1;
        private const uint RpcCAuthnWinnt = 10;
        private const uint RpcCAuthzNone = 0;
        private const uint RpcCAuthnLevelCall = 3;
        private const uint RpcCImpLevelImpersonate = 3;
        private const uint EoacNone = 0;

        private const int WbemFlagForwardOnly = 0x20;
        private const int WbemFlagReturnImmediately = 0x10;
        private const int WbemTimeoutMs = 2000;

        public static bool NamespaceExists(string wmiNamespace)
        {
            IWbemLocator? locator = null;
            IWbemServices? services = null;
            try
            {
                if (!TryConnect(wmiNamespace, out locator, out services))
                    return false;
                return services != null;
            }
            catch
            {
                return false;
            }
            finally
            {
                ReleaseCom(services);
                ReleaseCom(locator);
            }
        }

        public static bool TryQuerySensors(string wmiNamespace, string wql, out List<(string Name, double Value)> results)
        {
            return TryQueryPair(wmiNamespace, wql, "Name", "Value", out results);
        }

        public static bool TryQueryThermalZones(string wmiNamespace, string wql, out List<(string Name, double Value, double? CriticalTrip)> results)
        {
            results = new List<(string Name, double Value, double? CriticalTrip)>();
            IWbemLocator? locator = null;
            IWbemServices? services = null;
            IEnumWbemClassObject? enumerator = null;
            try
            {
                if (!TryConnect(wmiNamespace, out locator, out services) || services == null)
                    return false;

                int hr = services.ExecQuery("WQL", wql, WbemFlagForwardOnly | WbemFlagReturnImmediately, IntPtr.Zero, out enumerator);
                if (hr < 0 || enumerator == null)
                    return false;

                SetProxyBlanket<IEnumWbemClassObject>(enumerator);

                while (true)
                {
                    hr = enumerator.Next(WbemTimeoutMs, 1, out var rawObj, out uint returned);
                    if (hr < 0)
                        return false;
                    if (returned == 0 || rawObj == IntPtr.Zero)
                        break;

                    IWbemClassObject? obj = null;
                    try
                    {
                        obj = (IWbemClassObject)Marshal.GetObjectForIUnknown(rawObj);
                        if (obj.Get("InstanceName", 0, out var nameObj, out _, out _) >= 0 &&
                            obj.Get("CurrentTemperature", 0, out var valObj, out _, out _) >= 0 &&
                            TryParseWmiRow(nameObj, valObj, out var name, out var val))
                        {
                            double? crit = null;
                            if (obj.Get("CriticalTripPoint", 0, out var critObj, out _, out _) >= 0 &&
                                TryParseWmiRow(null, critObj, out _, out var critVal) &&
                                critVal > 0.0)
                            {
                                crit = critVal;
                            }
                            results.Add((name, val, crit));
                        }
                    }
                    catch
                    {
                        // Skip malformed or unconvertible WMI row without aborting enumeration or disabling ACPI.
                    }
                    finally
                    {
                        ReleaseCom(obj);
                        Marshal.Release(rawObj);
                    }
                }

                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                ReleaseCom(enumerator);
                ReleaseCom(services);
                ReleaseCom(locator);
            }
        }

        private static bool TryQueryPair(string wmiNamespace, string wql, string nameProp, string valProp, out List<(string Name, double Value)> results)
        {
            results = new List<(string Name, double Value)>();
            IWbemLocator? locator = null;
            IWbemServices? services = null;
            IEnumWbemClassObject? enumerator = null;
            try
            {
                if (!TryConnect(wmiNamespace, out locator, out services) || services == null)
                    return false;

                int hr = services.ExecQuery("WQL", wql, WbemFlagForwardOnly | WbemFlagReturnImmediately, IntPtr.Zero, out enumerator);
                if (hr < 0 || enumerator == null)
                    return false;

                SetProxyBlanket<IEnumWbemClassObject>(enumerator);

                while (true)
                {
                    hr = enumerator.Next(WbemTimeoutMs, 1, out var rawObj, out uint returned);
                    if (hr < 0)
                        return false;
                    if (returned == 0 || rawObj == IntPtr.Zero)
                        break;

                    IWbemClassObject? obj = null;
                    try
                    {
                        obj = (IWbemClassObject)Marshal.GetObjectForIUnknown(rawObj);
                        if (obj.Get(nameProp, 0, out var nameObj, out _, out _) >= 0 &&
                            obj.Get(valProp, 0, out var valObj, out _, out _) >= 0 &&
                            TryParseWmiRow(nameObj, valObj, out var name, out var val))
                        {
                            results.Add((name, val));
                        }
                    }
                    catch
                    {
                        // Skip malformed or unconvertible WMI row without aborting enumeration or disabling ACPI.
                    }
                    finally
                    {
                        ReleaseCom(obj);
                        Marshal.Release(rawObj);
                    }
                }

                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                ReleaseCom(enumerator);
                ReleaseCom(services);
                ReleaseCom(locator);
            }
        }

        private static bool TryConnect(string wmiNamespace, out IWbemLocator? locator, out IWbemServices? services)
        {
            locator = null;
            services = null;

            int hr = CoCreateInstance(in ClsidWbemLocator, IntPtr.Zero, ClsctxInprocServer, in IidIWbemLocator, out var obj);
            if (hr < 0 || obj == null)
                return false;

            locator = (IWbemLocator)obj;
            hr = locator.ConnectServer(wmiNamespace, null, null, null, 0, null, IntPtr.Zero, out services);
            if (hr < 0 || services == null)
                return false;

            return SetProxyBlanket<IWbemServices>(services);
        }

        private static bool SetProxyBlanket<TInterface>(TInterface proxy) where TInterface : class
        {
            IntPtr pInterface = IntPtr.Zero;
            try
            {
                pInterface = Marshal.GetComInterfaceForObject<TInterface, TInterface>(proxy);
                int hr = CoSetProxyBlanket(
                    pInterface,
                    RpcCAuthnWinnt,
                    RpcCAuthzNone,
                    IntPtr.Zero,
                    RpcCAuthnLevelCall,
                    RpcCImpLevelImpersonate,
                    IntPtr.Zero,
                    EoacNone);
                // E_NOINTERFACE (0x80004002) can happen for in-proc non-proxied objects; treat as acceptable.
                return hr >= 0 || hr == unchecked((int)0x80004002);
            }
            catch
            {
                return false;
            }
            finally
            {
                if (pInterface != IntPtr.Zero)
                    Marshal.Release(pInterface);
            }
        }

        private static void ReleaseCom(object? comObj)
        {
            if (comObj != null && Marshal.IsComObject(comObj))
            {
                try { Marshal.FinalReleaseComObject(comObj); } catch { }
            }
        }

        [DllImport("ole32.dll")]
        private static extern int CoCreateInstance(
            in Guid rclsid,
            IntPtr pUnkOuter,
            uint dwClsContext,
            in Guid riid,
            [MarshalAs(UnmanagedType.IUnknown)] out object? ppv);

        [DllImport("ole32.dll")]
        private static extern int CoSetProxyBlanket(
            IntPtr pProxy,
            uint dwAuthnSvc,
            uint dwAuthzSvc,
            IntPtr pServerPrincName,
            uint dwAuthnLevel,
            uint dwImpLevel,
            IntPtr pAuthInfo,
            uint dwCapabilities);

        [ComImport]
        [Guid("DC12A687-737F-11CF-884D-00AA004B2E24")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IWbemLocator
        {
            [PreserveSig]
            int ConnectServer(
                [MarshalAs(UnmanagedType.BStr)] string strNetworkResource,
                [MarshalAs(UnmanagedType.BStr)] string? strUser,
                [MarshalAs(UnmanagedType.BStr)] string? strPassword,
                [MarshalAs(UnmanagedType.BStr)] string? strLocale,
                int lSecurityFlags,
                [MarshalAs(UnmanagedType.BStr)] string? strAuthority,
                IntPtr pCtx,
                out IWbemServices? ppNamespace);
        }

        [ComImport]
        [Guid("9556DC99-828C-11CF-A37E-00AA003240C7")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IWbemServices
        {
            [PreserveSig] int OpenNamespace();
            [PreserveSig] int CancelAsyncCall();
            [PreserveSig] int QueryObjectSink();
            [PreserveSig] int GetObject();
            [PreserveSig] int GetObjectAsync();
            [PreserveSig] int PutClass();
            [PreserveSig] int PutClassAsync();
            [PreserveSig] int DeleteClass();
            [PreserveSig] int DeleteClassAsync();
            [PreserveSig] int CreateClassEnum();
            [PreserveSig] int CreateClassEnumAsync();
            [PreserveSig] int PutInstance();
            [PreserveSig] int PutInstanceAsync();
            [PreserveSig] int DeleteInstance();
            [PreserveSig] int DeleteInstanceAsync();
            [PreserveSig] int CreateInstanceEnum();
            [PreserveSig] int CreateInstanceEnumAsync();

            [PreserveSig]
            int ExecQuery(
                [MarshalAs(UnmanagedType.BStr)] string strQueryLanguage,
                [MarshalAs(UnmanagedType.BStr)] string strQuery,
                int lFlags,
                IntPtr pCtx,
                out IEnumWbemClassObject? ppEnum);
        }

        [ComImport]
        [Guid("027947E1-D731-11CE-A357-000000000001")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IEnumWbemClassObject
        {
            [PreserveSig] int Reset();

            [PreserveSig]
            int Next(
                int lTimeout,
                uint uCount,
                out IntPtr apObject,
                out uint puReturned);
        }

        [ComImport]
        [Guid("DC12A681-737F-11CF-884D-00AA004B2E24")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IWbemClassObject
        {
            [PreserveSig] int GetQualifierSet();

            [PreserveSig]
            int Get(
                [MarshalAs(UnmanagedType.LPWStr)] string wszName,
                int lFlags,
                out object? pVal,
                out int pType,
                out int plFlavor);
        }
    }
}

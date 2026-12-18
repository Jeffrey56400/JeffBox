using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace TodoApp.Services;

/// <summary>
/// Zero-NuGet Windows native network throughput (iphlpapi GetIfTable2 + NetworkInterface fallback)
/// and disk usage (PDH \PhysicalDisk(_Total)\% Idle Time active I/O % + GetDiskFreeSpaceExW fallback) probe.
/// Steady-state native polling performs zero managed heap allocations.
/// </summary>
internal sealed class NetworkDiskProbe : IDisposable
{
    // Windows SDK netioapi.h / ipifcons.h / ifdef.h constants
    internal const int ExpectedMibIfRow2Size = 1352;
    internal const int ExpectedMibIfTable2FirstRowOffset = 8;
    internal const uint IfTypeSoftwareLoopback = 24;
    internal const uint IfTypeTunnel = 131;
    internal const uint IfOperStatusUp = 1;

    // MIB_IF_ROW2.InterfaceAndOperStatusFlags bitfield layout (netioapi.h, LSB-first on Windows)
    internal const byte FlagHardwareInterface = 0x01;   // bit 0
    internal const byte FlagFilterInterface = 0x02;     // bit 1
    internal const byte FlagConnectorPresent = 0x04;    // bit 2
    internal const byte FlagNotAuthenticated = 0x08;    // bit 3
    internal const byte FlagNotMediaConnected = 0x10;   // bit 4
    internal const byte FlagPaused = 0x20;              // bit 5
    internal const byte FlagLowPower = 0x40;            // bit 6
    internal const byte FlagEndPointInterface = 0x80;   // bit 7

    // Network selection tiers (distinct IDs ensure clean re-baseline if active tier changes)
    internal const int NetTierNone = 0;
    internal const int NetTierNativeHardware = 1;
    internal const int NetTierNativeNonFilterFallback = 2;
    internal const int NetTierManagedPhysical = 3;
    internal const int NetTierManagedFallback = 4;

    // PDH constants
    private const string DiskIdleCounterPath = @"\PhysicalDisk(_Total)\% Idle Time";
    private const uint PdhFmtDouble = 0x00000200u;
    private const uint PdhCstatusValidData = 0x00000000u;
    private const uint PdhCstatusNewData = 0x00000001u;
    internal const uint PdhNoData = 0x800007D5u;
    internal const uint PdhCalcNegativeDenominator = 0x800007D6u;
    internal const uint PdhCalcNegativeTimebase = 0x800007D7u;
    internal const uint PdhCalcNegativeValue = 0x800007D8u;
    private const uint MaxPlausibleInterfaceEntries = 65_536u;

    internal const int PdhFailureBackoffThreshold = 3;
    internal const long PdhFailureBackoffMs = 60_000;

    internal static readonly int MibIfTable2FirstRowOffset =
        (int)Marshal.OffsetOf<MibIfTable2Header>(nameof(MibIfTable2Header.FirstRow));
    internal static readonly int MibIfRow2Size = Marshal.SizeOf<MibIfRow2>();
    internal static readonly int MibIfRow2LuidOffset =
        (int)Marshal.OffsetOf<MibIfRow2>(nameof(MibIfRow2.InterfaceLuid));
    internal static readonly int MibIfRow2TypeOffset =
        (int)Marshal.OffsetOf<MibIfRow2>(nameof(MibIfRow2.Type));
    internal static readonly int MibIfRow2FlagsOffset =
        (int)Marshal.OffsetOf<MibIfRow2>(nameof(MibIfRow2.InterfaceAndOperStatusFlags));
    internal static readonly int MibIfRow2OperStatusOffset =
        (int)Marshal.OffsetOf<MibIfRow2>(nameof(MibIfRow2.OperStatus));
    internal static readonly int MibIfRow2InOctetsOffset =
        (int)Marshal.OffsetOf<MibIfRow2>(nameof(MibIfRow2.InOctets));
    internal static readonly int MibIfRow2OutOctetsOffset =
        (int)Marshal.OffsetOf<MibIfRow2>(nameof(MibIfRow2.OutOctets));

    private static readonly string SystemDriveRoot = ResolveSystemDriveRoot();

    private bool _disposed;

    // Network baseline state
    private bool _hasNetBaseline;
    private ulong _prevInBytes;
    private ulong _prevOutBytes;
    private long _prevNetTimestamp;
    private int _prevNetTier;
    private int _prevNetCount;
    private ulong _prevNetFingerprint;
    private double? _lastNetDown;
    private double? _lastNetUp;

    // Disk PDH state
    private IntPtr _pdhQuery;
    private IntPtr _pdhDiskIdleCounter;
    private bool _pdhHasBaseline;
    private double? _lastPdhDiskPercent;
    private int _pdhConsecutiveFailures;
    private long _pdhBackoffUntilMs = long.MinValue;

    // Deterministic unit-test seams (always null / 0 in production => zero overhead)
    internal Func<long>? TimestampTicksOverride { get; set; }
    internal long TimestampFrequencyOverride { get; set; }
    internal Func<long>? ClockMsOverride { get; set; }
    internal Func<(bool Success, ulong InBytes, ulong OutBytes, int Tier, int Count, ulong Fingerprint)>? NetworkTotalsOverride { get; set; }
    internal Func<PdhDiskSampleResult>? PdhDiskOverride { get; set; }
    internal Func<(bool Success, ulong TotalBytes, ulong FreeBytes)>? DriveSpaceOverride { get; set; }

    internal readonly record struct InterfaceRowSummary(
        ulong InterfaceLuid,
        uint Type,
        byte Flags,
        uint OperStatus,
        ulong InOctets,
        ulong OutOctets);

    internal readonly record struct PdhDiskSampleResult(
        bool Success,
        bool WarmupOnly,
        double IdlePercent,
        bool TransientZeroDelta = false);

    public void ResetNetworkBaseline()
    {
        _hasNetBaseline = false;
        _prevInBytes = 0;
        _prevOutBytes = 0;
        _prevNetTimestamp = 0;
        _prevNetTier = NetTierNone;
        _prevNetCount = 0;
        _prevNetFingerprint = 0;
        _lastNetDown = null;
        _lastNetUp = null;
    }

    public void ResetDiskBaseline()
    {
        _pdhHasBaseline = false;
        _lastPdhDiskPercent = null;
    }

    public (double? DownBytesPerSec, double? UpBytesPerSec) SampleNetwork()
    {
        if (_disposed)
            return (null, null);

        var (success, inBytes, outBytes, tier, count, fingerprint) = ReadNetworkTotals();
        if (!success)
            return (null, null);

        if (count == 0 || tier == NetTierNone)
        {
            // No operational non-loopback non-tunnel interfaces are currently up.
            ResetNetworkBaseline();
            return (0.0, 0.0);
        }

        long nowTicks = TimestampTicksOverride?.Invoke() ?? Stopwatch.GetTimestamp();
        long freq = TimestampFrequencyOverride > 0 ? TimestampFrequencyOverride : Stopwatch.Frequency;

        if (!_hasNetBaseline ||
            tier != _prevNetTier ||
            count != _prevNetCount ||
            fingerprint != _prevNetFingerprint)
        {
            SetNetworkBaseline(inBytes, outBytes, nowTicks, tier, count, fingerprint);
            _lastNetDown = 0.0;
            _lastNetUp = 0.0;
            return (0.0, 0.0);
        }

        long deltaTicks = nowTicks - _prevNetTimestamp;
        if (deltaTicks <= 0 || freq <= 0)
        {
            // Back-to-back call within same tick or non-monotonic clock; keep baseline without NaN/Infinity.
            if (deltaTicks < 0)
            {
                SetNetworkBaseline(inBytes, outBytes, nowTicks, tier, count, fingerprint);
                return (0.0, 0.0);
            }

            return (_lastNetDown ?? 0.0, _lastNetUp ?? 0.0);
        }

        double elapsedSec = (double)deltaTicks / freq;
        double? down = HardwareMonitorService.ComputeNetworkRate(_prevInBytes, inBytes, elapsedSec);
        double? up = HardwareMonitorService.ComputeNetworkRate(_prevOutBytes, outBytes, elapsedSec);

        if (!down.HasValue || !up.HasValue)
        {
            // Counter wrapped or decreased (e.g. NIC reset): re-baseline cleanly with zero spike.
            SetNetworkBaseline(inBytes, outBytes, nowTicks, tier, count, fingerprint);
            _lastNetDown = 0.0;
            _lastNetUp = 0.0;
            return (0.0, 0.0);
        }

        SetNetworkBaseline(inBytes, outBytes, nowTicks, tier, count, fingerprint);
        double roundedDown = Math.Round(down.Value, 1);
        double roundedUp = Math.Round(up.Value, 1);
        _lastNetDown = roundedDown;
        _lastNetUp = roundedUp;
        return (roundedDown, roundedUp);
    }

    public (double? DiskUsagePercent, string? DiskSource) SampleDisk()
    {
        if (_disposed)
            return (null, null);

        long nowMs = ClockMsOverride?.Invoke() ?? Environment.TickCount64;
        bool pdhInBackoff = _pdhBackoffUntilMs != long.MinValue && nowMs < _pdhBackoffUntilMs;

        if (!pdhInBackoff)
        {
            var pdh = PdhDiskOverride != null ? PdhDiskOverride() : SamplePdhDiskNative();
            if (pdh.Success)
            {
                if (pdh.WarmupOnly)
                {
                    _pdhConsecutiveFailures = 0;
                    _pdhBackoffUntilMs = long.MinValue;
                    return (0.0, "PDH");
                }

                var activePct = HardwareMonitorService.ComputeDiskActivePercent(pdh.IdlePercent);
                if (activePct.HasValue)
                {
                    _pdhConsecutiveFailures = 0;
                    _pdhBackoffUntilMs = long.MinValue;
                    var rounded = Math.Round(activePct.Value, 1);
                    _lastPdhDiskPercent = rounded;
                    return (rounded, "PDH");
                }
            }
            else if (pdh.TransientZeroDelta && _pdhConsecutiveFailures + 1 < PdhFailureBackoffThreshold)
            {
                _pdhConsecutiveFailures++;
                return (_lastPdhDiskPercent ?? 0.0, "PDH");
            }

            // PDH failed or returned non-finite data: track failures & back off after threshold.
            _pdhConsecutiveFailures++;
            if (_pdhConsecutiveFailures >= PdhFailureBackoffThreshold)
            {
                ClosePdh();
                _pdhBackoffUntilMs = nowMs + PdhFailureBackoffMs;
                _lastPdhDiskPercent = null;
            }
        }

        return SampleDriveSpaceFallback();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        ClosePdh();
        ResetNetworkBaseline();
        ResetDiskBaseline();
    }

    private void SetNetworkBaseline(ulong inBytes, ulong outBytes, long timestamp, int tier, int count, ulong fingerprint)
    {
        _prevInBytes = inBytes;
        _prevOutBytes = outBytes;
        _prevNetTimestamp = timestamp;
        _prevNetTier = tier;
        _prevNetCount = count;
        _prevNetFingerprint = fingerprint;
        _hasNetBaseline = true;
    }

    private (bool Success, ulong InBytes, ulong OutBytes, int Tier, int Count, ulong Fingerprint) ReadNetworkTotals()
    {
        if (NetworkTotalsOverride != null)
            return NetworkTotalsOverride();

        if (TryReadNetworkTotalsNative(out var inBytes, out var outBytes, out var tier, out var count, out var fingerprint))
            return (true, inBytes, outBytes, tier, count, fingerprint);

        return TryReadNetworkTotalsManaged();
    }

    internal static bool TryReadNetworkTotalsNative(
        out ulong inBytes,
        out ulong outBytes,
        out int tier,
        out int count,
        out ulong fingerprint)
    {
        inBytes = 0;
        outBytes = 0;
        tier = NetTierNone;
        count = 0;
        fingerprint = 0;

        if (MibIfRow2Size != ExpectedMibIfRow2Size || MibIfTable2FirstRowOffset != ExpectedMibIfTable2FirstRowOffset)
            return false;

        IntPtr tablePtr = IntPtr.Zero;
        try
        {
            uint status = GetIfTable2(out tablePtr);
            if (status != 0 || tablePtr == IntPtr.Zero)
                return false;

            uint numEntries = unchecked((uint)Marshal.ReadInt32(tablePtr, 0));
            if (numEntries > MaxPlausibleInterfaceEntries)
                return false;

            var acc = new NetworkRowAccumulator();
            IntPtr rowPtr = IntPtr.Add(tablePtr, MibIfTable2FirstRowOffset);
            for (uint i = 0; i < numEntries; i++)
            {
                uint operStatus = unchecked((uint)Marshal.ReadInt32(rowPtr, MibIfRow2OperStatusOffset));
                if (operStatus == IfOperStatusUp)
                {
                    uint ifType = unchecked((uint)Marshal.ReadInt32(rowPtr, MibIfRow2TypeOffset));
                    byte flags = Marshal.ReadByte(rowPtr, MibIfRow2FlagsOffset);
                    ulong luid = unchecked((ulong)Marshal.ReadInt64(rowPtr, MibIfRow2LuidOffset));
                    ulong rowIn = unchecked((ulong)Marshal.ReadInt64(rowPtr, MibIfRow2InOctetsOffset));
                    ulong rowOut = unchecked((ulong)Marshal.ReadInt64(rowPtr, MibIfRow2OutOctetsOffset));

                    acc.AddRow(luid, ifType, flags, operStatus, rowIn, rowOut);
                }

                rowPtr = IntPtr.Add(rowPtr, MibIfRow2Size);
            }

            acc.GetResult(out inBytes, out outBytes, out tier, out count, out fingerprint);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (tablePtr != IntPtr.Zero)
            {
                try { FreeMibTable(tablePtr); } catch { }
            }
        }
    }

    internal static (bool Success, ulong InBytes, ulong OutBytes, int Tier, int Count, ulong Fingerprint) TryReadNetworkTotalsManaged()
    {
        try
        {
            var interfaces = NetworkInterface.GetAllNetworkInterfaces();
            ulong physIn = 0, physOut = 0, physFp = 0;
            int physCount = 0;
            ulong fbIn = 0, fbOut = 0, fbFp = 0;
            int fbCount = 0;

            foreach (var nic in interfaces)
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                    continue;

                var nicType = nic.NetworkInterfaceType;
                if (nicType == NetworkInterfaceType.Loopback || nicType == NetworkInterfaceType.Tunnel)
                    continue;

                if (IsLikelyFilterOrMiniport(nic.Description))
                    continue;

                IPInterfaceStatistics stats;
                try
                {
                    stats = nic.GetIPStatistics();
                }
                catch
                {
                    continue;
                }

                ulong rx = stats.BytesReceived > 0 ? (ulong)stats.BytesReceived : 0UL;
                ulong tx = stats.BytesSent > 0 ? (ulong)stats.BytesSent : 0UL;
                ulong idHash = HashString64(nic.Id ?? nic.Name ?? string.Empty);

                fbIn = SaturatingAdd(fbIn, rx);
                fbOut = SaturatingAdd(fbOut, tx);
                fbFp = unchecked(fbFp + idHash);
                fbCount++;

                if (IsManagedPhysicalInterfaceType(nicType))
                {
                    physIn = SaturatingAdd(physIn, rx);
                    physOut = SaturatingAdd(physOut, tx);
                    physFp = unchecked(physFp + idHash);
                    physCount++;
                }
            }

            if (physCount > 0)
                return (true, physIn, physOut, NetTierManagedPhysical, physCount, physFp);
            if (fbCount > 0)
                return (true, fbIn, fbOut, NetTierManagedFallback, fbCount, fbFp);

            return (true, 0UL, 0UL, NetTierNone, 0, 0UL);
        }
        catch
        {
            return (false, 0UL, 0UL, NetTierNone, 0, 0UL);
        }
    }

    internal static (ulong InBytes, ulong OutBytes, int Tier, int Count, ulong Fingerprint) AggregateInterfaceRows(
        ReadOnlySpan<InterfaceRowSummary> rows)
    {
        var acc = new NetworkRowAccumulator();
        for (int i = 0; i < rows.Length; i++)
        {
            ref readonly var r = ref rows[i];
            acc.AddRow(r.InterfaceLuid, r.Type, r.Flags, r.OperStatus, r.InOctets, r.OutOctets);
        }

        acc.GetResult(out var inBytes, out var outBytes, out var tier, out var count, out var fingerprint);
        return (inBytes, outBytes, tier, count, fingerprint);
    }

    private PdhDiskSampleResult SamplePdhDiskNative()
    {
        try
        {
            if (_pdhQuery == IntPtr.Zero)
            {
                if (PdhOpenQueryW(null, IntPtr.Zero, out var query) != 0 || query == IntPtr.Zero)
                    return new PdhDiskSampleResult(false, false, 0.0);

                if (PdhAddEnglishCounterW(query, DiskIdleCounterPath, IntPtr.Zero, out var counter) != 0 ||
                    counter == IntPtr.Zero)
                {
                    SafeClosePdhQuery(query);
                    return new PdhDiskSampleResult(false, false, 0.0);
                }

                if (PdhCollectQueryData(query) != 0)
                {
                    SafeClosePdhQuery(query);
                    return new PdhDiskSampleResult(false, false, 0.0);
                }

                _pdhQuery = query;
                _pdhDiskIdleCounter = counter;
                _pdhHasBaseline = true;
                return new PdhDiskSampleResult(true, WarmupOnly: true, IdlePercent: 100.0);
            }

            if (!_pdhHasBaseline)
            {
                if (PdhCollectQueryData(_pdhQuery) != 0)
                {
                    ClosePdh();
                    return new PdhDiskSampleResult(false, false, 0.0);
                }

                _pdhHasBaseline = true;
                return new PdhDiskSampleResult(true, WarmupOnly: true, IdlePercent: 100.0);
            }

            if (PdhCollectQueryData(_pdhQuery) != 0)
            {
                ClosePdh();
                return new PdhDiskSampleResult(false, false, 0.0);
            }

            uint status = PdhGetFormattedCounterValue(_pdhDiskIdleCounter, PdhFmtDouble, out _, out var val);
            if (status == 0 && (val.CStatus == PdhCstatusValidData || val.CStatus == PdhCstatusNewData))
                return new PdhDiskSampleResult(true, WarmupOnly: false, IdlePercent: val.DoubleValue);

            if (IsPdhTransientStatus(status, val.CStatus))
                return new PdhDiskSampleResult(false, false, 0.0, TransientZeroDelta: true);

            ClosePdh();
            return new PdhDiskSampleResult(false, false, 0.0);
        }
        catch
        {
            ClosePdh();
            return new PdhDiskSampleResult(false, false, 0.0);
        }
    }

    internal static bool IsPdhTransientCode(uint code) =>
        code is PdhNoData
            or PdhCalcNegativeDenominator
            or PdhCalcNegativeTimebase
            or PdhCalcNegativeValue;

    internal static bool IsPdhTransientStatus(uint status, uint cStatus) =>
        IsPdhTransientCode(status) || IsPdhTransientCode(cStatus);

    private (double? DiskUsagePercent, string? DiskSource) SampleDriveSpaceFallback()
    {
        try
        {
            ulong totalBytes;
            ulong freeBytes;
            if (DriveSpaceOverride != null)
            {
                var r = DriveSpaceOverride();
                if (!r.Success)
                    return (null, null);
                totalBytes = r.TotalBytes;
                freeBytes = r.FreeBytes;
            }
            else
            {
                if (!GetDiskFreeSpaceExW(SystemDriveRoot, out _, out totalBytes, out freeBytes))
                    return (null, null);
            }

            var pct = HardwareMonitorService.ComputeDriveUsedPercent(totalBytes, freeBytes);
            if (!pct.HasValue)
                return (null, null);

            return (Math.Round(pct.Value, 1), "DriveSpace");
        }
        catch
        {
            return (null, null);
        }
    }

    private void ClosePdh()
    {
        if (_pdhQuery != IntPtr.Zero)
        {
            SafeClosePdhQuery(_pdhQuery);
            _pdhQuery = IntPtr.Zero;
            _pdhDiskIdleCounter = IntPtr.Zero;
        }
        _pdhHasBaseline = false;
    }

    private static void SafeClosePdhQuery(IntPtr query)
    {
        if (query != IntPtr.Zero)
        {
            try { PdhCloseQuery(query); } catch { }
        }
    }

    private static string ResolveSystemDriveRoot()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory);
            if (!string.IsNullOrWhiteSpace(root))
                return root;
        }
        catch { }

        return @"C:\";
    }

    private static bool IsManagedPhysicalInterfaceType(NetworkInterfaceType type)
    {
        return type is NetworkInterfaceType.Ethernet
            or NetworkInterfaceType.Wireless80211
            or NetworkInterfaceType.GigabitEthernet
            or NetworkInterfaceType.FastEthernetT
            or NetworkInterfaceType.FastEthernetFx
            or NetworkInterfaceType.Ethernet3Megabit
            or NetworkInterfaceType.Wwanpp
            or NetworkInterfaceType.Wwanpp2;
    }

    private static bool IsLikelyFilterOrMiniport(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
            return false;

        return description.Contains("Filter", StringComparison.OrdinalIgnoreCase)
            || description.Contains("QoS Packet Scheduler", StringComparison.OrdinalIgnoreCase)
            || description.Contains("WAN Miniport", StringComparison.OrdinalIgnoreCase)
            || description.Contains("WFP ", StringComparison.OrdinalIgnoreCase)
            || description.Contains("Npcap", StringComparison.OrdinalIgnoreCase)
            || description.Contains("Kernel Debug", StringComparison.OrdinalIgnoreCase);
    }

    private static ulong SaturatingAdd(ulong a, ulong b)
    {
        ulong sum = unchecked(a + b);
        return sum < a ? ulong.MaxValue : sum;
    }

    private static ulong Mix64(ulong x)
    {
        // SplitMix64 finalizer for order-independent adapter-set fingerprinting
        x = unchecked((x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL);
        x = unchecked((x ^ (x >> 27)) * 0x94D049BB133111EBUL);
        return x ^ (x >> 31);
    }

    private static ulong HashString64(string value)
    {
        ulong hash = 14695981039346656037UL;
        for (int i = 0; i < value.Length; i++)
        {
            hash ^= value[i];
            hash = unchecked(hash * 1099511628211UL);
        }
        return Mix64(hash);
    }

    /// <summary>
    /// Stack-only accumulator shared between live GetIfTable2 scanning and pure unit tests.
    /// Prevents double-counting by skipping loopback/tunnel/filter rows and preferring HardwareInterface rows.
    /// </summary>
    private ref struct NetworkRowAccumulator
    {
        private ulong _hwIn;
        private ulong _hwOut;
        private ulong _hwFingerprint;
        private int _hwCount;

        private ulong _fbIn;
        private ulong _fbOut;
        private ulong _fbFingerprint;
        private int _fbCount;

        public void AddRow(ulong luid, uint type, byte flags, uint operStatus, ulong inOctets, ulong outOctets)
        {
            if (operStatus != IfOperStatusUp)
                return;

            if (type == IfTypeSoftwareLoopback || type == IfTypeTunnel)
                return;

            bool isFilter = (flags & FlagFilterInterface) != 0;
            if (isFilter)
                return;

            ulong mixed = Mix64(luid);
            _fbIn = SaturatingAdd(_fbIn, inOctets);
            _fbOut = SaturatingAdd(_fbOut, outOctets);
            _fbFingerprint = unchecked(_fbFingerprint + mixed);
            _fbCount++;

            bool isHardware = (flags & FlagHardwareInterface) != 0;
            if (isHardware)
            {
                _hwIn = SaturatingAdd(_hwIn, inOctets);
                _hwOut = SaturatingAdd(_hwOut, outOctets);
                _hwFingerprint = unchecked(_hwFingerprint + mixed);
                _hwCount++;
            }
        }

        public readonly void GetResult(
            out ulong inBytes,
            out ulong outBytes,
            out int tier,
            out int count,
            out ulong fingerprint)
        {
            if (_hwCount > 0)
            {
                inBytes = _hwIn;
                outBytes = _hwOut;
                tier = NetTierNativeHardware;
                count = _hwCount;
                fingerprint = _hwFingerprint;
                return;
            }

            if (_fbCount > 0)
            {
                inBytes = _fbIn;
                outBytes = _fbOut;
                tier = NetTierNativeNonFilterFallback;
                count = _fbCount;
                fingerprint = _fbFingerprint;
                return;
            }

            inBytes = 0;
            outBytes = 0;
            tier = NetTierNone;
            count = 0;
            fingerprint = 0;
        }
    }

    // ---- Native Win32 MIB_IF_TABLE2 / MIB_IF_ROW2 layout (Windows SDK netioapi.h) ----

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct MibIfRow2
    {
        public ulong InterfaceLuid;
        public uint InterfaceIndex;
        public Guid InterfaceGuid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)]
        public string? Alias;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)]
        public string? Description;
        public uint PhysicalAddressLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[]? PhysicalAddress;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[]? PermanentPhysicalAddress;
        public uint Mtu;
        public uint Type;
        public uint TunnelType;
        public uint MediaType;
        public uint PhysicalMediumType;
        public uint AccessType;
        public uint DirectionType;
        public byte InterfaceAndOperStatusFlags;
        public uint OperStatus;
        public uint AdminStatus;
        public uint MediaConnectState;
        public Guid NetworkGuid;
        public uint ConnectionType;
        public ulong TransmitLinkSpeed;
        public ulong ReceiveLinkSpeed;
        public ulong InOctets;
        public ulong InUcastPkts;
        public ulong InNUcastPkts;
        public ulong InDiscards;
        public ulong InErrors;
        public ulong InUnknownProtos;
        public ulong InUcastOctets;
        public ulong InMulticastOctets;
        public ulong InBroadcastOctets;
        public ulong OutOctets;
        public ulong OutUcastPkts;
        public ulong OutNUcastPkts;
        public ulong OutDiscards;
        public ulong OutErrors;
        public ulong OutUcastOctets;
        public ulong OutMulticastOctets;
        public ulong OutBroadcastOctets;
        public ulong OutQLen;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MibIfTable2Header
    {
        public uint NumEntries;
        public MibIfRow2 FirstRow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValue
    {
        public uint CStatus;
        public uint Padding;
        public double DoubleValue;
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetIfTable2(out IntPtr table);

    [DllImport("iphlpapi.dll")]
    private static extern void FreeMibTable(IntPtr memory);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? szDataSource, IntPtr dwUserData, out IntPtr phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr hQuery);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(
        IntPtr hCounter,
        uint dwFormat,
        out uint lpdwType,
        out PdhFmtCounterValue pValue);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr hQuery);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceExW(
        string lpDirectoryName,
        out ulong lpFreeBytesAvailableToCaller,
        out ulong lpTotalNumberOfBytes,
        out ulong lpTotalNumberOfFreeBytes);
}

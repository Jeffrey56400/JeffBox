using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using TodoApp.Services;
using Xunit.Abstractions;

namespace JeffBox.Tests;

public class HardwareMonitorServiceTests
{
    private readonly ITestOutputHelper _output;

    public HardwareMonitorServiceTests(ITestOutputHelper output)
    {
        _output = output;
    }
    [Fact]
    public void ComputeCpuUsagePercent_NormalDelta_CalculatesAccurately()
    {
        // Win32 GetSystemTimes: kernel includes idle.
        // total = (1750 - 1000) + (750 - 500) = 1000; idle = 900 - 400 = 500 => 50% busy
        var pct = HardwareMonitorService.ComputeCpuUsagePercent(
            prevIdle: 400, prevKernel: 1000, prevUser: 500,
            currIdle: 900, currKernel: 1750, currUser: 750);

        Assert.NotNull(pct);
        Assert.Equal(50.0, pct.Value, precision: 4);
    }

    [Fact]
    public void ComputeCpuUsagePercent_AllIdleAndAllBusy_ClampsToBounds()
    {
        var allIdle = HardwareMonitorService.ComputeCpuUsagePercent(
            prevIdle: 100, prevKernel: 100, prevUser: 50,
            currIdle: 1100, currKernel: 1100, currUser: 50);
        Assert.Equal(0.0, allIdle);

        var allBusy = HardwareMonitorService.ComputeCpuUsagePercent(
            prevIdle: 100, prevKernel: 200, prevUser: 50,
            currIdle: 100, currKernel: 600, currUser: 650);
        Assert.Equal(100.0, allBusy);

        // Clock jitter where idle delta slightly exceeds total delta => clamp to 0%
        var jitter = HardwareMonitorService.ComputeCpuUsagePercent(
            prevIdle: 100, prevKernel: 200, prevUser: 50,
            currIdle: 350, currKernel: 300, currUser: 50);
        Assert.Equal(0.0, jitter);
    }

    [Fact]
    public void ComputeCpuUsagePercent_ZeroDeltaOrCounterWrap_ReturnsNull()
    {
        Assert.Null(HardwareMonitorService.ComputeCpuUsagePercent(100, 200, 50, 100, 200, 50));
        Assert.Null(HardwareMonitorService.ComputeCpuUsagePercent(500, 600, 100, 400, 700, 200));
        Assert.Null(HardwareMonitorService.ComputeCpuUsagePercent(100, 600, 100, 200, 500, 200));
        Assert.Null(HardwareMonitorService.ComputeCpuUsagePercent(100, 600, 300, 200, 700, 200));
    }

    [Fact]
    public void ComputeCpuUsagePercent_Large64BitValues_NoOverflow()
    {
        const ulong baseVal = 1_000_000_000_000_000UL;
        var pct = HardwareMonitorService.ComputeCpuUsagePercent(
            prevIdle: baseVal,
            prevKernel: baseVal + 500_000,
            prevUser: baseVal + 200_000,
            currIdle: baseVal + 250_000,
            currKernel: baseVal + 1_000_000,
            currUser: baseVal + 700_000);

        // total = 500_000 + 500_000 = 1_000_000; idle = 250_000 => 75%
        Assert.NotNull(pct);
        Assert.Equal(75.0, pct.Value, precision: 4);
    }

    [Theory]
    [InlineData(8.0, 16.0, 50.0)]
    [InlineData(0.0, 16.0, 0.0)]
    [InlineData(16.0, 16.0, 100.0)]
    [InlineData(24.0, 16.0, 100.0)]
    [InlineData(-4.0, 16.0, 0.0)]
    public void ComputeUsagePercent_ValidInputs_ReturnsClampedPercentage(double used, double total, double expected)
    {
        var pct = HardwareMonitorService.ComputeUsagePercent(used, total);
        Assert.NotNull(pct);
        Assert.Equal(expected, pct.Value, precision: 4);
    }

    [Theory]
    [InlineData(5.0, 0.0)]
    [InlineData(5.0, -10.0)]
    [InlineData(double.NaN, 16.0)]
    [InlineData(8.0, double.NaN)]
    [InlineData(double.PositiveInfinity, 16.0)]
    [InlineData(8.0, double.PositiveInfinity)]
    public void ComputeUsagePercent_InvalidInputs_ReturnsNull(double used, double total)
    {
        Assert.Null(HardwareMonitorService.ComputeUsagePercent(used, total));
    }

    [Fact]
    public void TemperatureConversions_ValidAndInvalidInputs_BehaveCorrectly()
    {
        Assert.Equal(27.0, HardwareMonitorService.KelvinToCelsius(300.15)!.Value, precision: 2);
        Assert.Equal(90.85, HardwareMonitorService.KelvinToCelsius(364.0)!.Value, precision: 2);
        Assert.Equal(0.0, HardwareMonitorService.KelvinToCelsius(273.15)!.Value, precision: 2);
        Assert.Null(HardwareMonitorService.KelvinToCelsius(-1.0));
        Assert.Null(HardwareMonitorService.KelvinToCelsius(double.NaN));
        Assert.Null(HardwareMonitorService.KelvinToCelsius(double.PositiveInfinity));

        Assert.Equal(52.05, HardwareMonitorService.DeciKelvinToCelsius(3252.0)!.Value, precision: 2);
        Assert.Equal(91.05, HardwareMonitorService.DeciKelvinToCelsius(3642.0)!.Value, precision: 2);
        Assert.Null(HardwareMonitorService.DeciKelvinToCelsius(-5.0));
        Assert.Null(HardwareMonitorService.DeciKelvinToCelsius(double.NaN));

        Assert.Equal(46.0, HardwareMonitorService.DeciCelsiusToCelsius(460.0)!.Value, precision: 2);
        Assert.Equal(0.0, HardwareMonitorService.DeciCelsiusToCelsius(0.0)!.Value, precision: 2);
        Assert.Null(HardwareMonitorService.DeciCelsiusToCelsius(double.NaN));
        Assert.Null(HardwareMonitorService.DeciCelsiusToCelsius(double.NegativeInfinity));

        Assert.Equal(52.3, HardwareMonitorService.NormalizePlausibleTemp(52.34));
        Assert.Equal(5.0, HardwareMonitorService.NormalizePlausibleTemp(5.0));
        Assert.Equal(125.0, HardwareMonitorService.NormalizePlausibleTemp(125.0));
        Assert.Null(HardwareMonitorService.NormalizePlausibleTemp(4.9));
        Assert.Null(HardwareMonitorService.NormalizePlausibleTemp(0.0));
        Assert.Null(HardwareMonitorService.NormalizePlausibleTemp(-20.0));
        Assert.Null(HardwareMonitorService.NormalizePlausibleTemp(125.1));
        Assert.Null(HardwareMonitorService.NormalizePlausibleTemp(null));
        Assert.Null(HardwareMonitorService.NormalizePlausibleTemp(double.NaN));
    }

    [Fact]
    public void ClampIntervalMs_ClampsOutOfRangeValues()
    {
        Assert.Equal(500, HardwareMonitorService.ClampIntervalMs(0));
        Assert.Equal(500, HardwareMonitorService.ClampIntervalMs(250));
        Assert.Equal(1500, HardwareMonitorService.ClampIntervalMs(1500));
        Assert.Equal(10000, HardwareMonitorService.ClampIntervalMs(30000));
    }

    [Fact]
    public void SelectThermalZoneTemp_PrefersCpuAndFiltersOutOfRange()
    {
        var samples = new (string InstanceName, double Celsius)[]
        {
            (@"\_TZ.BAT0", 35.0),
            (@"\_TZ.BAD1", 0.0),
            (@"\_TZ.BAD2", 180.0),
            (@"\_TZ.CHASSIS", 42.0),
            (@"\_TZ.TZ01", 67.4),
        };

        var picked = CpuTempProbe.SelectThermalZoneTemp(samples);
        Assert.Equal(67.4, picked);

        var cpuPreferred = CpuTempProbe.SelectThermalZoneTemp(new (string, double)[]
        {
            (@"\_TZ.SYS0", 72.0),
            (@"\_TZ.CPUZ", 64.2),
        });
        Assert.Equal(64.2, cpuPreferred);

        Assert.Null(CpuTempProbe.SelectThermalZoneTemp(new (string, double)[]
        {
            (@"\_TZ.BAD", -5.0),
            (@"\_TZ.HOT", 140.0),
        }));
        Assert.Null(CpuTempProbe.SelectThermalZoneTemp(Array.Empty<(string, double)>()));
    }

    [Fact]
    public void ParseHwInfoSharedMemory_ExtractsCpuPackageTempAndRejectsInvalidBuffers()
    {
        var buffer = BuildSyntheticHwInfoSm2(
            sensors: new[]
            {
                "GPU [#0]: NVIDIA GeForce RTX 3080 Ti",
                "CPU [#0]: Intel Core i7-12700H: Enhanced",
            },
            readings: new (uint Type, uint SensorIdx, string Label, string Unit, double Value)[]
            {
                (1, 0, "GPU Temperature", "C", 49.0),
                (1, 1, "Core 0", "C", 54.0),
                (1, 1, "CPU Package", "C", 61.5),
                (2, 1, "Core Voltage", "V", 1.15),
            });

        var temp = CpuTempProbe.ParseHwInfoSharedMemory(buffer);
        Assert.Equal(61.5, temp);

        // Fahrenheit reading conversion
        var fahrenheitBuf = BuildSyntheticHwInfoSm2(
            sensors: new[] { "CPU [#0]: AMD Ryzen 9: Enhanced" },
            readings: new (uint, uint, string, string, double)[]
            {
                (1, 0, "CPU (Tctl/Tdie)", "F", 140.0), // (140 - 32) * 5/9 = 60.0 C
            });
        Assert.Equal(60.0, CpuTempProbe.ParseHwInfoSharedMemory(fahrenheitBuf));

        // Corrupt signature / truncated buffer
        Assert.Null(CpuTempProbe.ParseHwInfoSharedMemory(ReadOnlySpan<byte>.Empty));
        Assert.Null(CpuTempProbe.ParseHwInfoSharedMemory(new byte[16]));
        var badSig = (byte[])buffer.Clone();
        badSig[0] = 0;
        Assert.Null(CpuTempProbe.ParseHwInfoSharedMemory(badSig));
    }

    [Fact]
    public void ComputeGpuUsageFromEngineSamples_AggregatesByEngineAndFiltersLuid()
    {
        var samples = new (string InstanceName, double Value)[]
        {
            // Different adapter LUID (ignored)
            ("pid_100_luid_0x00000000_0x00099999_phys_0_eng_0_engtype_3D", 88.0),
            // Target adapter LUID: two processes on eng_0 (3D) => sum = 32.5%
            ("pid_200_luid_0x00000000_0x000124F5_phys_0_eng_0_engtype_3d", 12.5),
            ("pid_300_luid_0x00000000_0x000124f5_phys_0_eng_0_engtype_3D", 20.0),
            // Target adapter LUID: one process on eng_4 (Copy) => 11.0% (max across engines = 32.5%)
            ("pid_200_luid_0x00000000_0x000124f5_phys_0_eng_4_engtype_Copy", 11.0),
        };

        var usage = GpuTelemetryProbe.ComputeGpuUsageFromEngineSamples(samples, luidLow: 0x000124F5, luidHigh: 0);
        Assert.NotNull(usage);
        Assert.Equal(32.5, usage.Value, precision: 2);

        // Clamping when summed PIDs slightly exceed 100
        var over = new (string, double)[]
        {
            ("pid_1_luid_0x00000000_0x000124f5_phys_0_eng_0_engtype_3D", 65.0),
            ("pid_2_luid_0x00000000_0x000124f5_phys_0_eng_0_engtype_3D", 55.0),
        };
        Assert.Equal(100.0, GpuTelemetryProbe.ComputeGpuUsageFromEngineSamples(over, 0x000124F5, 0));

        // No matching LUID
        Assert.Null(GpuTelemetryProbe.ComputeGpuUsageFromEngineSamples(samples, luidLow: 0x00000001, luidHigh: 0));
    }

    [Fact]
    public void ComputeGpuVramUsageFromMemorySamples_MatchesLuidAndSumsNodes()
    {
        var samples = new (string InstanceName, double Value)[]
        {
            ("luid_0x00000000_0x000124f5_phys_0", 512_000_000.0),
            ("luid_0x00000000_0x00015877_phys_0", 1_000_000_000.0),
            ("luid_0x00000000_0x00015877_phys_1", 250_000_000.0),
        };

        var used = GpuTelemetryProbe.ComputeGpuVramUsageFromMemorySamples(samples, luidLow: 0x00015877, luidHigh: 0);
        Assert.Equal(1_250_000_000UL, used);

        Assert.Null(GpuTelemetryProbe.ComputeGpuVramUsageFromMemorySamples(samples, luidLow: 0x00000001, luidHigh: 0));
    }

    [Fact]
    public async Task Lifecycle_StartStopSetIntervalDispose_IsIdempotentAndEmitsUpdates()
    {
        using var service = new HardwareMonitorService();
        Assert.False(service.IsRunning);

        var firstUpdate = new TaskCompletionSource<HardwareSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Updated += snap => firstUpdate.TrySetResult(snap);

        service.SetInterval(5000);
        service.Start(5000);
        Assert.True(service.IsRunning);

        // Idempotent second Start
        service.Start(5000);
        Assert.True(service.IsRunning);

        var received = await firstUpdate.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(received.CpuUsagePercent);
        Assert.NotNull(received.MemoryUsagePercent);

        service.SetInterval(1500);
        Assert.True(service.IsRunning);

        // Idempotent Stop
        service.Stop();
        Assert.False(service.IsRunning);
        service.Stop();
        Assert.False(service.IsRunning);

        var deterministicSnap = service.SampleNow();
        Assert.Equal(deterministicSnap, service.Latest);

        // Idempotent Dispose + post-dispose safety
        service.Dispose();
        service.Dispose();
        Assert.False(service.IsRunning);
        service.Start(1500);
        Assert.False(service.IsRunning);
        service.SetInterval(2000);
        service.Stop();
    }

    [Fact]
    public void UpdatedEvent_SubscriberExceptionIsIsolatedAndRemainingSubscribersReceiveSnapshot()
    {
        using var service = new HardwareMonitorService();
        int throwingCalls = 0;
        int healthyCalls = 0;
        HardwareSnapshot? receivedByHealthy = null;

        service.Updated += _ =>
        {
            Interlocked.Increment(ref throwingCalls);
            throw new InvalidOperationException("Simulated subscriber failure");
        };
        service.Updated += snap =>
        {
            Interlocked.Increment(ref healthyCalls);
            receivedByHealthy = snap;
        };

        var snap = service.SampleNow();

        Assert.Equal(1, throwingCalls);
        Assert.Equal(1, healthyCalls);
        Assert.Equal(snap, receivedByHealthy);
    }

    [Fact]
    public async Task MultithreadedConcurrency_StartStopSetIntervalSampleNowDispose_NoDeadlockOrExceptions()
    {
        var service = new HardwareMonitorService();
        int updateCount = 0;
        service.Updated += _ => Interlocked.Increment(ref updateCount);

        using var startGate = new ManualResetEventSlim(false);
        var tasks = new Task[5];
        tasks[0] = Task.Run(() =>
        {
            startGate.Wait();
            for (int i = 0; i < 20; i++)
            {
                service.Start(500 + (i % 3) * 250);
                Thread.Yield();
                service.Stop();
            }
        });
        tasks[1] = Task.Run(() =>
        {
            startGate.Wait();
            for (int i = 0; i < 30; i++)
            {
                service.SetInterval(500 + i * 100);
                _ = service.IsRunning;
                _ = service.Latest;
                Thread.Yield();
            }
        });
        tasks[2] = Task.Run(() =>
        {
            startGate.Wait();
            for (int i = 0; i < 4; i++)
            {
                _ = service.SampleNow();
                Thread.Yield();
            }
        });
        tasks[3] = Task.Run(() =>
        {
            startGate.Wait();
            for (int i = 0; i < 20; i++)
            {
                service.Start(1000);
                Thread.Sleep(5);
                service.Stop();
            }
        });
        tasks[4] = Task.Run(() =>
        {
            startGate.Wait();
            Thread.Sleep(40);
            service.Dispose();
            service.Dispose();
            service.Start(1000);
            service.SetInterval(1500);
            service.Stop();
            _ = service.SampleNow();
        });

        startGate.Set();
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.False(service.IsRunning);
        Assert.True(Volatile.Read(ref updateCount) >= 0);
    }

    [Fact]
    public void Stop_ReturnsImmediatelyEvenWhileSampleGateIsBlocked()
    {
        using var service = new HardwareMonitorService();
        using var sampleEntered = new ManualResetEventSlim(false);
        using var releaseSample = new ManualResetEventSlim(false);

        service.SampleTestHook = () =>
        {
            sampleEntered.Set();
            releaseSample.Wait(TimeSpan.FromSeconds(5));
        };

        service.Start(5000);
        Assert.True(sampleEntered.Wait(TimeSpan.FromSeconds(5)), "Background sample did not start");

        try
        {
            var sw = Stopwatch.StartNew();
            service.Stop();
            sw.Stop();

            Assert.False(service.IsRunning);
            Assert.True(sw.ElapsedMilliseconds < 200, $"Stop() blocked for {sw.ElapsedMilliseconds}ms while sample was in flight");
        }
        finally
        {
            releaseSample.Set();
        }
    }

    [Fact]
    public void CpuTempProbe_TryParseWmiRow_SkipsDbNullAndMalformedValuesWithoutThrowing()
    {
        Assert.False(CpuTempProbe.TryParseWmiRow("TZ00", DBNull.Value, out _, out _));
        Assert.False(CpuTempProbe.TryParseWmiRow("TZ00", null, out _, out _));
        Assert.False(CpuTempProbe.TryParseWmiRow("TZ00", "not-a-number", out _, out _));
        Assert.False(CpuTempProbe.TryParseWmiRow("TZ00", double.NaN, out _, out _));
        Assert.False(CpuTempProbe.TryParseWmiRow("TZ00", double.PositiveInfinity, out _, out _));

        Assert.True(CpuTempProbe.TryParseWmiRow(DBNull.Value, 3252u, out var emptyName, out var parsedVal));
        Assert.Equal(string.Empty, emptyName);
        Assert.Equal(3252.0, parsedVal, precision: 4);

        Assert.True(CpuTempProbe.TryParseWmiRow(@"ACPI\ThermalZone\TZ01_0", 3315, out var zoneName, out var zoneVal));
        Assert.Equal(@"ACPI\ThermalZone\TZ01_0", zoneName);
        Assert.Equal(3315.0, zoneVal, precision: 4);
    }

    [Fact]
    public void CpuTempProbe_EmptySampleBackoff_BacksOff60sAfter3EmptyReadsAndRecoversOnValidTemp()
    {
        long fakeNowMs = 10_000;
        int pdhCalls = 0;
        int acpiCalls = 0;
        double? nextPdh = null;
        double? nextAcpi = null;

        using var probe = new CpuTempProbe
        {
            SkipHigherTiersForTest = true,
            ClockMsOverride = () => fakeNowMs,
            PdhSampleOverride = () => { pdhCalls++; return nextPdh; },
            AcpiQueryOverride = () => { acpiCalls++; return (true, nextAcpi); },
        };

        // 3 consecutive empty reads spaced >= 3s apart -> both Tier 3 (PDH) and Tier 4 (ACPI) enter 60s backoff
        for (int i = 0; i < CpuTempProbe.EmptySampleBackoffThreshold; i++)
        {
            var r = probe.Sample();
            Assert.Null(r.TempCelsius);
            Assert.Null(r.Source);
            fakeNowMs += 3_500;
        }
        Assert.Equal(3, pdhCalls);
        Assert.Equal(3, acpiCalls);

        // During the next 55s (well inside 60s backoff), neither PDH nor ACPI should be polled
        for (int i = 0; i < 10; i++)
        {
            var r = probe.Sample();
            Assert.Null(r.TempCelsius);
            fakeNowMs += 5_000;
        }
        Assert.Equal(3, pdhCalls);
        Assert.Equal(3, acpiCalls);

        // Advance past 60s backoff: probes once more; still empty -> enters another 60s backoff immediately
        fakeNowMs += 15_000;
        Assert.Null(probe.Sample().TempCelsius);
        Assert.Equal(4, pdhCalls);
        Assert.Equal(4, acpiCalls);

        fakeNowMs += 10_000;
        Assert.Null(probe.Sample().TempCelsius);
        Assert.Equal(4, pdhCalls);
        Assert.Equal(4, acpiCalls);

        // Advance past second 60s backoff with a valid ACPI temp -> recovers and resets backoff
        fakeNowMs += CpuTempProbe.EmptySampleBackoffMs;
        nextAcpi = 58.4;
        var recovered = probe.Sample();
        Assert.Equal(58.4, recovered.TempCelsius);
        Assert.Equal("ACPI", recovered.Source);
        Assert.Equal(5, pdhCalls);
        Assert.Equal(5, acpiCalls);

        // Next sample after 3.5s should poll ACPI normally (no longer backed off)
        fakeNowMs += 3_500;
        nextAcpi = 59.2;
        var next = probe.Sample();
        Assert.Equal(59.2, next.TempCelsius);
        Assert.Equal(6, acpiCalls);
    }

    [Fact]
    public void GpuTelemetryProbe_ZeroUnmanagedBuffer_ZeroesFullD3dkmtPerfStructIncludingTemperature()
    {
        int size = GpuTelemetryProbe.D3dkmtAdapterPerfDataSize;
        Assert.True(size >= 60, $"Expected D3dkmtAdapterPerfData size >= 60 bytes, got {size}");

        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            // Fill entire unmanaged buffer with garbage bytes that would otherwise decode as a plausible temperature
            for (int i = 0; i < size; i++)
                Marshal.WriteByte(buf, i, 0x02);
            Assert.NotEqual(0u, GpuTelemetryProbe.ReadD3dkmtTemperatureRaw(buf));

            GpuTelemetryProbe.ZeroUnmanagedBuffer(buf, size);

            for (int i = 0; i < size; i++)
                Assert.Equal((byte)0, Marshal.ReadByte(buf, i));
            Assert.Equal(0u, GpuTelemetryProbe.ReadD3dkmtTemperatureRaw(buf));
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    [Fact]
    public void GpuTelemetryProbe_ComputeTier2Vram_IntegratedGpuDoesNotPin100PercentOnSmallBiosCarveOut()
    {
        const ulong mb = 1024UL * 1024;
        const ulong gb = 1024UL * 1024 * 1024;

        // Integrated GPU with 128 MB BIOS carve-out reported as DXGI LOCAL Budget, 8 GB shared system memory,
        // and 1.2 GB system-wide PDH Shared Usage -> must compute ~15%, NOT 100%!
        var igpu = GpuTelemetryProbe.ComputeTier2Vram(
            isDiscrete: false,
            dedicatedVramBytes: 128 * mb,
            sharedSystemMemBytes: 8 * gb,
            dxgiBudgetBytes: 128 * mb,
            dxgiCurrentUsageBytes: 64 * mb,
            pdhVramBytes: (ulong)(1.2 * gb));

        Assert.Equal(8 * gb, igpu.TotalBytes);
        Assert.NotNull(igpu.Percent);
        Assert.InRange(igpu.Percent.Value, 14.9, 15.1);

        // Discrete GPU with 16 GB dedicated VRAM and 4 GB system-wide PDH Dedicated Usage -> 25%
        var dgpu = GpuTelemetryProbe.ComputeTier2Vram(
            isDiscrete: true,
            dedicatedVramBytes: 16 * gb,
            sharedSystemMemBytes: 16 * gb,
            dxgiBudgetBytes: 15 * gb,
            dxgiCurrentUsageBytes: 256 * mb,
            pdhVramBytes: 4 * gb);

        Assert.Equal(16 * gb, dgpu.TotalBytes);
        Assert.Equal(4 * gb, dgpu.UsedBytes);
        Assert.NotNull(dgpu.Percent);
        Assert.Equal(25.0, dgpu.Percent.Value, precision: 2);
    }

    [Fact]
    public void ComputeGpuVramUsageFromMemorySamples_HugeDoubleValuesClampToUInt64MaxWithoutWrap()
    {
        var samples = new (string InstanceName, double Value)[]
        {
            ("luid_0x00000000_0x00015877_phys_0", (double)ulong.MaxValue),
            ("luid_0x00000000_0x00015877_phys_1", 1e30),
        };

        var used = GpuTelemetryProbe.ComputeGpuVramUsageFromMemorySamples(samples, luidLow: 0x00015877, luidHigh: 0);
        Assert.Equal(ulong.MaxValue, used);
    }

    [Fact]
    public void LiveSampleNow_ReturnsValidCpuRamAndSafeOptionalSensors()
    {
        using var service = new HardwareMonitorService();
        var first = service.SampleNow();
        Thread.Sleep(50);
        var snap = service.SampleNow();

        Assert.Equal(snap, service.Latest);

        Assert.NotNull(first.MemoryUsagePercent);
        Assert.NotNull(snap.CpuUsagePercent);
        Assert.InRange(snap.CpuUsagePercent.Value, 0.0, 100.0);

        Assert.NotNull(snap.MemoryUsagePercent);
        Assert.InRange(snap.MemoryUsagePercent.Value, 0.1, 100.0);
        Assert.NotNull(snap.MemoryTotalGb);
        Assert.True(snap.MemoryTotalGb.Value > 0.5);
        Assert.NotNull(snap.MemoryUsedGb);
        Assert.InRange(snap.MemoryUsedGb.Value, 0.0, snap.MemoryTotalGb.Value + 0.01);

        if (snap.CpuTempCelsius.HasValue)
        {
            Assert.InRange(snap.CpuTempCelsius.Value, 5.0, 125.0);
            Assert.False(string.IsNullOrWhiteSpace(snap.CpuTempSource));
        }

        if (snap.GpuUsagePercent.HasValue)
        {
            Assert.InRange(snap.GpuUsagePercent.Value, 0.0, 100.0);
        }

        if (snap.GpuTempCelsius.HasValue)
        {
            Assert.InRange(snap.GpuTempCelsius.Value, 5.0, 125.0);
        }

        if (snap.VramUsagePercent.HasValue)
        {
            Assert.InRange(snap.VramUsagePercent.Value, 0.0, 100.0);
            Assert.NotNull(snap.VramTotalGb);
            Assert.True(snap.VramTotalGb.Value > 0.0);
            Assert.NotNull(snap.VramUsedGb);
            Assert.InRange(snap.VramUsedGb.Value, 0.0, snap.VramTotalGb.Value + 0.05);
        }

        _output.WriteLine(
            $"[LIVE HardwareSnapshot] CPU={snap.CpuUsagePercent}% Temp={snap.CpuTempCelsius}C ({snap.CpuTempSource}) | " +
            $"RAM={snap.MemoryUsagePercent}% ({snap.MemoryUsedGb}/{snap.MemoryTotalGb} GB) | " +
            $"GPU={snap.GpuUsagePercent}% Temp={snap.GpuTempCelsius}C VRAM={snap.VramUsagePercent}% ({snap.VramUsedGb}/{snap.VramTotalGb} GB) | " +
            $"Name={snap.GpuName} Source={snap.GpuSource}");
    }

    [Fact]
    public void LiveFallbackGpuProbe_WithoutNvml_SamplesSafelyViaDxgiAndD3dkmt()
    {
        using var probe = new GpuTelemetryProbe(allowNvml: false);
        var first = probe.Sample();
        Thread.Sleep(60);
        var reading = probe.Sample();

        if (reading.VramUsagePercent.HasValue)
        {
            Assert.InRange(reading.VramUsagePercent.Value, 0.0, 100.0);
            Assert.NotNull(reading.VramTotalGb);
            Assert.True(reading.VramTotalGb.Value > 0.0);
        }

        if (reading.GpuUsagePercent.HasValue)
            Assert.InRange(reading.GpuUsagePercent.Value, 0.0, 100.0);

        if (reading.GpuTempCelsius.HasValue)
            Assert.InRange(reading.GpuTempCelsius.Value, 5.0, 125.0);

        _output.WriteLine(
            $"[LIVE Fallback GPU] FirstSrc={first.GpuSource} | Second: GPU={reading.GpuUsagePercent}% Temp={reading.GpuTempCelsius}C " +
            $"VRAM={reading.VramUsagePercent}% ({reading.VramUsedGb}/{reading.VramTotalGb} GB) Name={reading.GpuName} Source={reading.GpuSource}");
    }

    [Fact]
    public void LiveAcpiComWmiSingleShot_DoesNotThrowAndReturnsPlausibleIfAccessible()
    {
        var (ok, temp) = CpuTempProbe.TryQueryAcpiThermalZonesOnce();
        if (ok && temp.HasValue)
            Assert.InRange(temp.Value, 5.0, 125.0);

        _output.WriteLine($"[LIVE ACPI COM WMI] ok={ok}, temp={temp}C");
    }

    private static byte[] BuildSyntheticHwInfoSm2(
        string[] sensors,
        (uint Type, uint SensorIdx, string Label, string Unit, double Value)[] readings)
    {
        const int headerSize = 44;
        const int sensorSize = 264;  // 4 + 4 + 128 + 128
        const int readingSize = 316; // 4 + 4 + 4 + 128 + 128 + 16 + 8*4

        var sensorOffset = headerSize;
        var readingOffset = sensorOffset + sensors.Length * sensorSize;
        var totalSize = readingOffset + readings.Length * readingSize;
        var buf = new byte[totalSize];

        // Header: 'HWiS' = 0x53695748
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), 0x53695748u);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8, 4), 0u);
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(12, 8), DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(20, 4), (uint)sensorOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(24, 4), (uint)sensorSize);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(28, 4), (uint)sensors.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(32, 4), (uint)readingOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(36, 4), (uint)readingSize);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(40, 4), (uint)readings.Length);

        for (int i = 0; i < sensors.Length; i++)
        {
            var pos = sensorOffset + i * sensorSize;
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(pos, 4), (uint)(i + 1));
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(pos + 4, 4), 0u);
            WriteAscii(buf.AsSpan(pos + 8, 128), sensors[i]);
            WriteAscii(buf.AsSpan(pos + 136, 128), sensors[i]);
        }

        for (int i = 0; i < readings.Length; i++)
        {
            var r = readings[i];
            var pos = readingOffset + i * readingSize;
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(pos, 4), r.Type);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(pos + 4, 4), r.SensorIdx);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(pos + 8, 4), (uint)(i + 1));
            WriteAscii(buf.AsSpan(pos + 12, 128), r.Label);
            WriteAscii(buf.AsSpan(pos + 140, 128), r.Label);
            WriteAscii(buf.AsSpan(pos + 268, 16), r.Unit);
            BinaryPrimitives.WriteDoubleLittleEndian(buf.AsSpan(pos + 284, 8), r.Value);
        }

        return buf;
    }

    private static void WriteAscii(Span<byte> dest, string value)
    {
        var bytes = Encoding.ASCII.GetBytes(value);
        var len = Math.Min(bytes.Length, dest.Length - 1);
        bytes.AsSpan(0, len).CopyTo(dest);
        dest[len] = 0;
    }
}

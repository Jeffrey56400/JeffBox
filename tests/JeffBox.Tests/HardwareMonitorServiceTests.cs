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
        var tasks = new Task[6];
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
            var masks = new[]
            {
                HwMetricMask.None,
                HwMetricMask.Cpu,
                HwMetricMask.Gpu,
                HwMetricMask.Vram,
                HwMetricMask.Net,
                HwMetricMask.Disk,
                HwMetricMask.Cpu | HwMetricMask.Net | HwMetricMask.Disk,
                HwMetricMask.All,
            };
            for (int i = 0; i < 64; i++)
            {
                service.SetEnabledMetrics(masks[i % masks.Length]);
                _ = service.EnabledMetrics;
                Thread.Yield();
            }
        });
        tasks[5] = Task.Run(() =>
        {
            startGate.Wait();
            Thread.Sleep(40);
            service.Dispose();
            service.Dispose();
            service.Start(1000);
            service.SetInterval(1500);
            service.SetEnabledMetrics(HwMetricMask.Cpu);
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

        Assert.NotNull(snap.NetDownBytesPerSec);
        Assert.True(double.IsFinite(snap.NetDownBytesPerSec.Value) && snap.NetDownBytesPerSec.Value >= 0.0);
        Assert.NotNull(snap.NetUpBytesPerSec);
        Assert.True(double.IsFinite(snap.NetUpBytesPerSec.Value) && snap.NetUpBytesPerSec.Value >= 0.0);

        Assert.NotNull(snap.DiskUsagePercent);
        Assert.InRange(snap.DiskUsagePercent.Value, 0.0, 100.0);
        Assert.True(snap.DiskSource is "PDH" or "DriveSpace", $"Unexpected DiskSource: {snap.DiskSource}");

        _output.WriteLine(
            $"[LIVE HardwareSnapshot] CPU={snap.CpuUsagePercent}% Temp={snap.CpuTempCelsius}C ({snap.CpuTempSource}) | " +
            $"RAM={snap.MemoryUsagePercent}% ({snap.MemoryUsedGb}/{snap.MemoryTotalGb} GB) | " +
            $"GPU={snap.GpuUsagePercent}% Temp={snap.GpuTempCelsius}C VRAM={snap.VramUsagePercent}% ({snap.VramUsedGb}/{snap.VramTotalGb} GB) | " +
            $"NET=Down:{snap.NetDownBytesPerSec}B/s Up:{snap.NetUpBytesPerSec}B/s | " +
            $"DISK={snap.DiskUsagePercent}% ({snap.DiskSource}) | " +
            $"Name={snap.GpuName} Source={snap.GpuSource}");
    }

    [Fact]
    public void MibIfRow2_StructSizeAndFieldOffsets_MatchWindowsSdkNetioapiLayout()
    {
        Assert.Equal(1352, Marshal.SizeOf<NetworkDiskProbe.MibIfRow2>());
        Assert.Equal(8, (int)Marshal.OffsetOf<NetworkDiskProbe.MibIfTable2Header>(nameof(NetworkDiskProbe.MibIfTable2Header.FirstRow)));

        Assert.Equal(0, (int)Marshal.OffsetOf<NetworkDiskProbe.MibIfRow2>(nameof(NetworkDiskProbe.MibIfRow2.InterfaceLuid)));
        Assert.Equal(8, (int)Marshal.OffsetOf<NetworkDiskProbe.MibIfRow2>(nameof(NetworkDiskProbe.MibIfRow2.InterfaceIndex)));
        Assert.Equal(12, (int)Marshal.OffsetOf<NetworkDiskProbe.MibIfRow2>(nameof(NetworkDiskProbe.MibIfRow2.InterfaceGuid)));
        Assert.Equal(28, (int)Marshal.OffsetOf<NetworkDiskProbe.MibIfRow2>(nameof(NetworkDiskProbe.MibIfRow2.Alias)));
        Assert.Equal(542, (int)Marshal.OffsetOf<NetworkDiskProbe.MibIfRow2>(nameof(NetworkDiskProbe.MibIfRow2.Description)));
        Assert.Equal(1056, (int)Marshal.OffsetOf<NetworkDiskProbe.MibIfRow2>(nameof(NetworkDiskProbe.MibIfRow2.PhysicalAddressLength)));
        Assert.Equal(1124, (int)Marshal.OffsetOf<NetworkDiskProbe.MibIfRow2>(nameof(NetworkDiskProbe.MibIfRow2.Mtu)));
        Assert.Equal(1128, (int)Marshal.OffsetOf<NetworkDiskProbe.MibIfRow2>(nameof(NetworkDiskProbe.MibIfRow2.Type)));
        Assert.Equal(1152, (int)Marshal.OffsetOf<NetworkDiskProbe.MibIfRow2>(nameof(NetworkDiskProbe.MibIfRow2.InterfaceAndOperStatusFlags)));
        Assert.Equal(1156, (int)Marshal.OffsetOf<NetworkDiskProbe.MibIfRow2>(nameof(NetworkDiskProbe.MibIfRow2.OperStatus)));
        Assert.Equal(1168, (int)Marshal.OffsetOf<NetworkDiskProbe.MibIfRow2>(nameof(NetworkDiskProbe.MibIfRow2.NetworkGuid)));
        Assert.Equal(1184, (int)Marshal.OffsetOf<NetworkDiskProbe.MibIfRow2>(nameof(NetworkDiskProbe.MibIfRow2.ConnectionType)));
        Assert.Equal(1192, (int)Marshal.OffsetOf<NetworkDiskProbe.MibIfRow2>(nameof(NetworkDiskProbe.MibIfRow2.TransmitLinkSpeed)));
        Assert.Equal(1208, (int)Marshal.OffsetOf<NetworkDiskProbe.MibIfRow2>(nameof(NetworkDiskProbe.MibIfRow2.InOctets)));
        Assert.Equal(1280, (int)Marshal.OffsetOf<NetworkDiskProbe.MibIfRow2>(nameof(NetworkDiskProbe.MibIfRow2.OutOctets)));
        Assert.Equal(1344, (int)Marshal.OffsetOf<NetworkDiskProbe.MibIfRow2>(nameof(NetworkDiskProbe.MibIfRow2.OutQLen)));

        // Verify exact bitfield bit positions from netioapi.h
        Assert.Equal(1 << 0, NetworkDiskProbe.FlagHardwareInterface);
        Assert.Equal(1 << 1, NetworkDiskProbe.FlagFilterInterface);
        Assert.Equal(1 << 2, NetworkDiskProbe.FlagConnectorPresent);
        Assert.Equal(1 << 3, NetworkDiskProbe.FlagNotAuthenticated);
        Assert.Equal(1 << 4, NetworkDiskProbe.FlagNotMediaConnected);
        Assert.Equal(1 << 5, NetworkDiskProbe.FlagPaused);
        Assert.Equal(1 << 6, NetworkDiskProbe.FlagLowPower);
        Assert.Equal(1 << 7, NetworkDiskProbe.FlagEndPointInterface);
    }

    [Fact]
    public void ComputeNetworkRate_NormalWrapZeroElapsedAndOverflow_BehavesSafely()
    {
        // Normal delta
        var rate = HardwareMonitorService.ComputeNetworkRate(100_000, 304_800, 2.0);
        Assert.NotNull(rate);
        Assert.Equal(102_400.0, rate.Value, precision: 4);

        // Zero traffic delta -> 0 B/s
        Assert.Equal(0.0, HardwareMonitorService.ComputeNetworkRate(50_000, 50_000, 1.5));

        // Large 64-bit counters without overflow
        const ulong baseBytes = 10_000_000_000_000UL;
        var bigRate = HardwareMonitorService.ComputeNetworkRate(baseBytes, baseBytes + 1_500_000UL, 1.5);
        Assert.NotNull(bigRate);
        Assert.Equal(1_000_000.0, bigRate.Value, precision: 4);

        // Counter wrap / decrease -> null (never negative)
        Assert.Null(HardwareMonitorService.ComputeNetworkRate(500_000, 499_999, 1.0));

        // Zero / negative / non-finite elapsed -> null (never NaN/Infinity)
        Assert.Null(HardwareMonitorService.ComputeNetworkRate(100, 200, 0.0));
        Assert.Null(HardwareMonitorService.ComputeNetworkRate(100, 200, -1.0));
        Assert.Null(HardwareMonitorService.ComputeNetworkRate(100, 200, double.NaN));
        Assert.Null(HardwareMonitorService.ComputeNetworkRate(100, 200, double.PositiveInfinity));
        Assert.Null(HardwareMonitorService.ComputeNetworkRate(100, 200, double.NegativeInfinity));

        // Division overflow to Infinity -> null
        Assert.Null(HardwareMonitorService.ComputeNetworkRate(0, ulong.MaxValue, double.Epsilon));
    }

    [Fact]
    public void ComputeDiskActivePercent_ClampsIdleTimeToZeroThroughHundred()
    {
        Assert.Equal(0.0, HardwareMonitorService.ComputeDiskActivePercent(100.0)!.Value, precision: 4);
        Assert.Equal(100.0, HardwareMonitorService.ComputeDiskActivePercent(0.0)!.Value, precision: 4);
        Assert.Equal(26.5, HardwareMonitorService.ComputeDiskActivePercent(73.5)!.Value, precision: 4);
        Assert.Equal(0.0, HardwareMonitorService.ComputeDiskActivePercent(115.0)!.Value, precision: 4);
        Assert.Equal(100.0, HardwareMonitorService.ComputeDiskActivePercent(-8.5)!.Value, precision: 4);

        Assert.Null(HardwareMonitorService.ComputeDiskActivePercent(double.NaN));
        Assert.Null(HardwareMonitorService.ComputeDiskActivePercent(double.PositiveInfinity));
        Assert.Null(HardwareMonitorService.ComputeDiskActivePercent(double.NegativeInfinity));
    }

    [Fact]
    public void ComputeDriveUsedPercent_CalculatesAndClampsEdgeCases()
    {
        const ulong tb = 1024UL * 1024 * 1024 * 1024;
        Assert.Equal(75.0, HardwareMonitorService.ComputeDriveUsedPercent(4 * tb, 1 * tb)!.Value, precision: 4);
        Assert.Equal(0.0, HardwareMonitorService.ComputeDriveUsedPercent(1000, 1000)!.Value, precision: 4);
        Assert.Equal(100.0, HardwareMonitorService.ComputeDriveUsedPercent(1000, 0)!.Value, precision: 4);
        Assert.Equal(0.0, HardwareMonitorService.ComputeDriveUsedPercent(1000, 1500)!.Value, precision: 4);
        Assert.Null(HardwareMonitorService.ComputeDriveUsedPercent(0, 0));
    }

    [Fact]
    public void NetworkDiskProbe_AggregateInterfaceRows_ExcludesLoopbackTunnelFilterAndVirtualDoubleCounting()
    {
        const byte hwFlag = NetworkDiskProbe.FlagHardwareInterface | NetworkDiskProbe.FlagConnectorPresent;
        const byte filterFlag = NetworkDiskProbe.FlagHardwareInterface | NetworkDiskProbe.FlagFilterInterface;

        // Mixed host: 2 physical NICs + 1 virtual TUN proxy (Type 53) + 1 NDIS filter + loopback + tunnel + down NIC
        var mixedRows = new NetworkDiskProbe.InterfaceRowSummary[]
        {
            new(101, 6, hwFlag, NetworkDiskProbe.IfOperStatusUp, 1_000, 500),
            new(102, 71, hwFlag, NetworkDiskProbe.IfOperStatusUp, 2_000, 1_000),
            // Virtual proxy TUN adapter: Up, non-filter, non-hardware -> must NOT be added on top of physical NICs!
            new(103, 53, 0, NetworkDiskProbe.IfOperStatusUp, 2_500, 1_200),
            // NDIS filter layer -> must ALWAYS be excluded!
            new(104, 6, filterFlag, NetworkDiskProbe.IfOperStatusUp, 99_999, 99_999),
            // Software loopback -> excluded
            new(105, NetworkDiskProbe.IfTypeSoftwareLoopback, hwFlag, NetworkDiskProbe.IfOperStatusUp, 88_888, 88_888),
            // Tunnel -> excluded
            new(106, NetworkDiskProbe.IfTypeTunnel, hwFlag, NetworkDiskProbe.IfOperStatusUp, 77_777, 77_777),
            // Down physical NIC -> excluded
            new(107, 6, hwFlag, 2, 66_666, 66_666),
        };

        var hwResult = NetworkDiskProbe.AggregateInterfaceRows(mixedRows);
        Assert.Equal(NetworkDiskProbe.NetTierNativeHardware, hwResult.Tier);
        Assert.Equal(2, hwResult.Count);
        Assert.Equal(3_000UL, hwResult.InBytes);
        Assert.Equal(1_500UL, hwResult.OutBytes);

        // Pure VPN / virtual NIC environment (zero hardware interfaces up): falls back to non-filter non-loopback non-tunnel Up NICs
        var virtualOnlyRows = new NetworkDiskProbe.InterfaceRowSummary[]
        {
            new(201, 53, 0, NetworkDiskProbe.IfOperStatusUp, 4_500, 2_250),
            new(202, 6, filterFlag, NetworkDiskProbe.IfOperStatusUp, 99_999, 99_999),
            new(203, NetworkDiskProbe.IfTypeSoftwareLoopback, 0, NetworkDiskProbe.IfOperStatusUp, 10_000, 10_000),
            new(204, NetworkDiskProbe.IfTypeTunnel, 0, NetworkDiskProbe.IfOperStatusUp, 20_000, 20_000),
            new(205, 6, hwFlag, 2, 30_000, 30_000),
        };

        var fbResult = NetworkDiskProbe.AggregateInterfaceRows(virtualOnlyRows);
        Assert.Equal(NetworkDiskProbe.NetTierNativeNonFilterFallback, fbResult.Tier);
        Assert.Equal(1, fbResult.Count);
        Assert.Equal(4_500UL, fbResult.InBytes);
        Assert.Equal(2_250UL, fbResult.OutBytes);

        // No operational interfaces up
        var noneResult = NetworkDiskProbe.AggregateInterfaceRows(new NetworkDiskProbe.InterfaceRowSummary[]
        {
            new(301, NetworkDiskProbe.IfTypeSoftwareLoopback, 0, NetworkDiskProbe.IfOperStatusUp, 500, 500),
            new(302, 6, hwFlag, 2, 900, 900),
        });
        Assert.Equal(NetworkDiskProbe.NetTierNone, noneResult.Tier);
        Assert.Equal(0, noneResult.Count);
        Assert.Equal(0UL, noneResult.InBytes);
        Assert.Equal(0UL, noneResult.OutBytes);

        // Saturating addition prevents uint64 wraparound
        var overflowResult = NetworkDiskProbe.AggregateInterfaceRows(new NetworkDiskProbe.InterfaceRowSummary[]
        {
            new(401, 6, hwFlag, NetworkDiskProbe.IfOperStatusUp, ulong.MaxValue - 10, ulong.MaxValue - 5),
            new(402, 71, hwFlag, NetworkDiskProbe.IfOperStatusUp, 100, 100),
        });
        Assert.Equal(ulong.MaxValue, overflowResult.InBytes);
        Assert.Equal(ulong.MaxValue, overflowResult.OutBytes);
    }

    [Fact]
    public void NetworkDiskProbe_SampleNetwork_HandlesBaselineDeltaWrapZeroElapsedTopologyChangeAndReset()
    {
        long fakeTicks = 10_000;
        bool ok = true;
        ulong rx = 1_000_000;
        ulong tx = 500_000;
        int tier = NetworkDiskProbe.NetTierNativeHardware;
        int count = 1;
        ulong fp = 0xAA11UL;

        using var probe = new NetworkDiskProbe
        {
            TimestampFrequencyOverride = 1_000, // 1 tick = 1 ms
            TimestampTicksOverride = () => fakeTicks,
            NetworkTotalsOverride = () => (ok, rx, tx, tier, count, fp),
        };

        // Sample 1 establishes baseline safely
        var s1 = probe.SampleNetwork();
        Assert.Equal((0.0, 0.0), s1);

        // Sample 2: +2.0s, +200_000 B down, +50_000 B up => 100_000 B/s down, 25_000 B/s up
        fakeTicks += 2_000;
        rx += 200_000;
        tx += 50_000;
        var s2 = probe.SampleNetwork();
        Assert.Equal((100_000.0, 25_000.0), s2);

        // Sample 3: zero elapsed time => preserves previous finite rate without NaN/Infinity
        var s3 = probe.SampleNetwork();
        Assert.Equal((100_000.0, 25_000.0), s3);

        // Sample 4: counter decrease / wrap => re-baselines cleanly to (0, 0), never negative
        fakeTicks += 1_000;
        rx = 10_000;
        tx = 5_000;
        var s4 = probe.SampleNetwork();
        Assert.Equal((0.0, 0.0), s4);

        // Sample 5: normal delta resumes from new baseline
        fakeTicks += 1_000;
        rx = 22_000;
        tx = 9_000;
        var s5 = probe.SampleNetwork();
        Assert.Equal((12_000.0, 4_000.0), s5);

        // Sample 6: topology/adapter-set changes with huge +5 GB counter jump => re-baselines cleanly (0, 0), no spike!
        fakeTicks += 1_000;
        rx += 5_000_000_000UL;
        tx += 1_000_000_000UL;
        count = 2;
        fp = 0xBB22UL;
        var s6 = probe.SampleNetwork();
        Assert.Equal((0.0, 0.0), s6);

        // Explicit reset + huge accumulation => no stale spike on first post-reset sample
        probe.ResetNetworkBaseline();
        fakeTicks += 1_000;
        rx += 2_000_000_000UL;
        tx += 1_000_000_000UL;
        Assert.Equal((0.0, 0.0), probe.SampleNetwork());

        // Total query failure => (null, null)
        ok = false;
        Assert.Equal((null, null), probe.SampleNetwork());
    }

    [Fact]
    public void NetworkDiskProbe_SampleDisk_PdhActiveClampingBackoffAndDriveSpaceFallback()
    {
        long fakeNowMs = 5_000;
        int pdhCalls = 0;
        int driveCalls = 0;
        var nextPdh = new NetworkDiskProbe.PdhDiskSampleResult(Success: true, WarmupOnly: true, IdlePercent: 100.0);
        var nextDrive = (Success: true, TotalBytes: 1_000_000_000UL, FreeBytes: 250_000_000UL);

        using var probe = new NetworkDiskProbe
        {
            ClockMsOverride = () => fakeNowMs,
            PdhDiskOverride = () => { pdhCalls++; return nextPdh; },
            DriveSpaceOverride = () => { driveCalls++; return nextDrive; },
        };

        // Tick 1: PDH warmup
        var r1 = probe.SampleDisk();
        Assert.Equal(0.0, r1.DiskUsagePercent);
        Assert.Equal("PDH", r1.DiskSource);
        Assert.Equal(1, pdhCalls);
        Assert.Equal(0, driveCalls);

        // Tick 2: PDH healthy active I/O (100 - 82.4 = 17.6%)
        fakeNowMs += 1_500;
        nextPdh = new NetworkDiskProbe.PdhDiskSampleResult(true, false, 82.4);
        var r2 = probe.SampleDisk();
        Assert.Equal(17.6, r2.DiskUsagePercent);
        Assert.Equal("PDH", r2.DiskSource);

        // Tick 3: transient zero-delta returns cached PDH reading without dropping to DriveSpace
        fakeNowMs += 10;
        nextPdh = new NetworkDiskProbe.PdhDiskSampleResult(false, false, 0.0, TransientZeroDelta: true);
        var r3 = probe.SampleDisk();
        Assert.Equal(17.6, r3.DiskUsagePercent);
        Assert.Equal("PDH", r3.DiskSource);
        Assert.Equal(0, driveCalls);

        // Consecutive hard PDH failures immediately fall back to DriveSpace (75.0%) and enter 60s backoff at threshold (3)
        nextPdh = new NetworkDiskProbe.PdhDiskSampleResult(false, false, 0.0);
        for (int i = 0; i < 2; i++)
        {
            fakeNowMs += 1_500;
            var fb = probe.SampleDisk();
            Assert.Equal(75.0, fb.DiskUsagePercent);
            Assert.Equal("DriveSpace", fb.DiskSource);
        }
        int pdhCallsAtBackoff = pdhCalls;
        Assert.Equal(5, pdhCallsAtBackoff); // 1 warmup + 1 valid + 1 transient + 2 hard failures = 3 consecutive failures

        // During 60s backoff window: PDH must NOT be polled at all, DriveSpace keeps serving
        for (int i = 0; i < 10; i++)
        {
            fakeNowMs += 5_000;
            var fb = probe.SampleDisk();
            Assert.Equal(75.0, fb.DiskUsagePercent);
            Assert.Equal("DriveSpace", fb.DiskSource);
        }
        Assert.Equal(pdhCallsAtBackoff, pdhCalls);

        // Advance past 60s backoff with PDH restored -> recovers back to PDH seamlessly
        fakeNowMs += NetworkDiskProbe.PdhFailureBackoffMs;
        nextPdh = new NetworkDiskProbe.PdhDiskSampleResult(true, false, 91.5);
        var recovered = probe.SampleDisk();
        Assert.Equal(8.5, recovered.DiskUsagePercent);
        Assert.Equal("PDH", recovered.DiskSource);
        Assert.Equal(pdhCallsAtBackoff + 1, pdhCalls);
    }

    [Theory]
    [InlineData(NetworkDiskProbe.PdhNoData, 0u, true)]
    [InlineData(NetworkDiskProbe.PdhCalcNegativeDenominator, 0u, true)]
    [InlineData(NetworkDiskProbe.PdhCalcNegativeTimebase, 0u, true)]
    [InlineData(NetworkDiskProbe.PdhCalcNegativeValue, 0u, true)]
    [InlineData(0xC0000BC6u, NetworkDiskProbe.PdhNoData, true)]
    [InlineData(0xC0000BC6u, NetworkDiskProbe.PdhCalcNegativeDenominator, true)]
    [InlineData(0xC0000BC6u, NetworkDiskProbe.PdhCalcNegativeTimebase, true)]
    [InlineData(0xC0000BC6u, NetworkDiskProbe.PdhCalcNegativeValue, true)]
    [InlineData(0xC0000BC6u, 0xC0000BB8u, false)]
    [InlineData(0xC0000BB9u, 0u, false)]
    [InlineData(0u, 0u, false)]
    public void NetworkDiskProbe_IsPdhTransientStatus_RecognizesAllTransientCodesInStatusAndCStatus(
        uint status,
        uint cStatus,
        bool expected)
    {
        Assert.Equal(expected, NetworkDiskProbe.IsPdhTransientStatus(status, cStatus));
    }

    [Fact]
    public void HwMetricMask_SelectiveSampling_SkipsDisabledProbesAndReEnablesNetWithoutStaleSpike()
    {
        long fakeTicks = 1_000;
        ulong rx = 100_000;
        ulong tx = 50_000;

        using var service = new HardwareMonitorService();
        Assert.Equal(HwMetricMask.All, service.EnabledMetrics);

        service.NetworkDiskProbeForTest.TimestampFrequencyOverride = 1_000;
        service.NetworkDiskProbeForTest.TimestampTicksOverride = () => fakeTicks;
        service.NetworkDiskProbeForTest.NetworkTotalsOverride = () => (true, rx, tx, NetworkDiskProbe.NetTierNativeHardware, 1, 0x1234UL);
        service.NetworkDiskProbeForTest.PdhDiskOverride = () => new NetworkDiskProbe.PdhDiskSampleResult(true, false, 80.0);

        // 1. Disable ALL metrics -> zero probe invocations, all fields null
        service.SetEnabledMetrics(HwMetricMask.None);
        Assert.Equal(HwMetricMask.None, service.EnabledMetrics);
        var noneSnap = service.SampleNow();
        Assert.Equal(0, service.CpuSampleCount);
        Assert.Equal(0, service.GpuSampleCount);
        Assert.Equal(0, service.RamSampleCount);
        Assert.Equal(0, service.NetSampleCount);
        Assert.Equal(0, service.DiskSampleCount);
        Assert.Null(noneSnap.CpuUsagePercent);
        Assert.Null(noneSnap.CpuTempCelsius);
        Assert.Null(noneSnap.GpuUsagePercent);
        Assert.Null(noneSnap.MemoryUsagePercent);
        Assert.Null(noneSnap.VramUsagePercent);
        Assert.Null(noneSnap.NetDownBytesPerSec);
        Assert.Null(noneSnap.NetUpBytesPerSec);
        Assert.Null(noneSnap.DiskUsagePercent);
        Assert.Null(noneSnap.DiskSource);

        // 2. RAM only -> only RAM sampled
        service.SetEnabledMetrics(HwMetricMask.Ram);
        var ramSnap = service.SampleNow();
        Assert.Equal(1, service.RamSampleCount);
        Assert.Equal(0, service.CpuSampleCount);
        Assert.Equal(0, service.GpuSampleCount);
        Assert.Equal(0, service.NetSampleCount);
        Assert.Equal(0, service.DiskSampleCount);
        Assert.NotNull(ramSnap.MemoryUsagePercent);
        Assert.Null(ramSnap.CpuUsagePercent);
        Assert.Null(ramSnap.NetDownBytesPerSec);
        Assert.Null(ramSnap.DiskUsagePercent);

        // 3. Partial GPU vs VRAM: GPU only clears VRAM fields; VRAM only clears GPU usage/temp fields
        service.SetEnabledMetrics(HwMetricMask.Gpu);
        var gpuOnlySnap = service.SampleNow();
        Assert.Equal(1, service.GpuSampleCount);
        Assert.Null(gpuOnlySnap.VramUsagePercent);
        Assert.Null(gpuOnlySnap.VramUsedGb);
        Assert.Null(gpuOnlySnap.VramTotalGb);

        service.SetEnabledMetrics(HwMetricMask.Vram);
        var vramOnlySnap = service.SampleNow();
        Assert.Equal(2, service.GpuSampleCount);
        Assert.Null(vramOnlySnap.GpuUsagePercent);
        Assert.Null(vramOnlySnap.GpuTempCelsius);

        // 4. Net selective enable -> sample -> disable -> huge accumulation -> re-enable => ZERO stale spike!
        service.SetEnabledMetrics(HwMetricMask.Net);
        var netWarm = service.SampleNow();
        Assert.Equal(1, service.NetSampleCount);
        Assert.Equal(0.0, netWarm.NetDownBytesPerSec);
        Assert.Equal(0.0, netWarm.NetUpBytesPerSec);

        fakeTicks += 1_000;
        rx += 10_000;
        tx += 5_000;
        var netActive = service.SampleNow();
        Assert.Equal(2, service.NetSampleCount);
        Assert.Equal(10_000.0, netActive.NetDownBytesPerSec);
        Assert.Equal(5_000.0, netActive.NetUpBytesPerSec);

        // Disable Net, accumulate 500 MB while disabled, sample while disabled
        service.SetEnabledMetrics(HwMetricMask.Disk);
        fakeTicks += 1_000;
        rx += 500_000_000UL;
        tx += 250_000_000UL;
        var diskOnlySnap = service.SampleNow();
        Assert.Equal(2, service.NetSampleCount); // Net NOT sampled while disabled
        Assert.Equal(1, service.DiskSampleCount);
        Assert.Null(diskOnlySnap.NetDownBytesPerSec);
        Assert.Null(diskOnlySnap.NetUpBytesPerSec);
        Assert.Equal(20.0, diskOnlySnap.DiskUsagePercent);
        Assert.Equal("PDH", diskOnlySnap.DiskSource);

        // Re-enable Net -> first sample MUST re-baseline to 0.0 (no 500 MB/s spike!)
        service.SetEnabledMetrics(HwMetricMask.Net);
        var netReEnabled1 = service.SampleNow();
        Assert.Equal(3, service.NetSampleCount);
        Assert.Equal(0.0, netReEnabled1.NetDownBytesPerSec);
        Assert.Equal(0.0, netReEnabled1.NetUpBytesPerSec);
        Assert.Null(netReEnabled1.DiskUsagePercent);
        Assert.Equal(1, service.DiskSampleCount); // Disk NOT sampled while disabled

        // Next tick produces exact live delta
        fakeTicks += 1_000;
        rx += 4_096;
        tx += 2_048;
        var netReEnabled2 = service.SampleNow();
        Assert.Equal(4_096.0, netReEnabled2.NetDownBytesPerSec);
        Assert.Equal(2_048.0, netReEnabled2.NetUpBytesPerSec);

        // Disable + immediate re-enable WITHOUT intermediate SampleNow -> STILL resets baseline with zero spike!
        service.SetEnabledMetrics(HwMetricMask.None);
        fakeTicks += 1_000;
        rx += 900_000_000UL;
        tx += 300_000_000UL;
        service.SetEnabledMetrics(HwMetricMask.Net);
        var netToggleNoMidSample = service.SampleNow();
        Assert.Equal(0.0, netToggleNoMidSample.NetDownBytesPerSec);
        Assert.Equal(0.0, netToggleNoMidSample.NetUpBytesPerSec);
    }

    [Fact]
    public void HardwareSnapshot_BackwardCompatible13ArgConstructor_DefaultsNewFieldsToNull()
    {
        var legacy = new HardwareSnapshot(12.5, 50.0, 20.0, 45.0, 60.0, 12.0, 20.0, 15.0, 1.5, 10.0, "GPU", "ACPI", "DXGI");
        Assert.Null(legacy.NetDownBytesPerSec);
        Assert.Null(legacy.NetUpBytesPerSec);
        Assert.Null(legacy.DiskUsagePercent);
        Assert.Null(legacy.DiskSource);
    }

    [Fact]
    public void LiveNetworkAndDiskProbes_NativeGetIfTable2AndDiskProbe_ExecuteSafelyOnWindows()
    {
        bool nativeOk = NetworkDiskProbe.TryReadNetworkTotalsNative(
            out var nativeIn, out var nativeOut, out var nativeTier, out var nativeCount, out _);
        Assert.True(nativeOk, "Native iphlpapi.dll GetIfTable2 should succeed on Windows");

        var managed = NetworkDiskProbe.TryReadNetworkTotalsManaged();
        Assert.True(managed.Success, "Managed NetworkInterface fallback should succeed on Windows");

        using var probe = new NetworkDiskProbe();
        var n1 = probe.SampleNetwork();
        var d1 = probe.SampleDisk();
        Thread.Sleep(60);
        var n2 = probe.SampleNetwork();
        var d2 = probe.SampleDisk();

        Assert.NotNull(n1.DownBytesPerSec);
        Assert.NotNull(n1.UpBytesPerSec);
        Assert.NotNull(n2.DownBytesPerSec);
        Assert.NotNull(n2.UpBytesPerSec);
        Assert.True(double.IsFinite(n2.DownBytesPerSec.Value) && n2.DownBytesPerSec.Value >= 0.0);
        Assert.True(double.IsFinite(n2.UpBytesPerSec.Value) && n2.UpBytesPerSec.Value >= 0.0);

        Assert.NotNull(d2.DiskUsagePercent);
        Assert.InRange(d2.DiskUsagePercent.Value, 0.0, 100.0);
        Assert.True(d2.DiskSource is "PDH" or "DriveSpace", $"Unexpected DiskSource: {d2.DiskSource}");

        _output.WriteLine(
            $"[LIVE Net/Disk] NativeGetIfTable2: tier={nativeTier} count={nativeCount} in={nativeIn}B out={nativeOut}B | " +
            $"Managed: tier={managed.Tier} count={managed.Count} in={managed.InBytes}B out={managed.OutBytes}B | " +
            $"Rate: down={n2.DownBytesPerSec}B/s up={n2.UpBytesPerSec}B/s | " +
            $"Disk: first={d1.DiskUsagePercent}%({d1.DiskSource}) second={d2.DiskUsagePercent}%({d2.DiskSource})");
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

    [Fact]
    public void ClampProcessorUtilityPercent_ClampsTurboBoostAbove100AndRejectsNonFinite()
    {
        Assert.Equal(37.6, HardwareMonitorService.ClampProcessorUtilityPercent(37.6)!.Value, precision: 4);
        Assert.Equal(100.0, HardwareMonitorService.ClampProcessorUtilityPercent(142.8)!.Value, precision: 4);
        Assert.Equal(0.0, HardwareMonitorService.ClampProcessorUtilityPercent(-1.5)!.Value, precision: 4);
        Assert.Equal(0.0, HardwareMonitorService.ClampProcessorUtilityPercent(0.0)!.Value, precision: 4);
        Assert.Null(HardwareMonitorService.ClampProcessorUtilityPercent(double.NaN));
        Assert.Null(HardwareMonitorService.ClampProcessorUtilityPercent(double.PositiveInfinity));
        Assert.Null(HardwareMonitorService.ClampProcessorUtilityPercent(double.NegativeInfinity));
    }

    [Fact]
    public void CpuUsagePercent_PrefersTaskManagerProcessorUtilityWithSystemTimesWarmupBackoffAndReset()
    {
        long fakeNowMs = 1_000;
        int pdhCalls = 0;
        ulong sysIdle = 1_000, sysKern = 2_000, sysUser = 1_000;
        var nextPdh = new HardwareMonitorService.PdhCpuUtilitySampleResult(Success: true, WarmupOnly: true, UtilityPercent: 0.0);

        using var service = new HardwareMonitorService();
        service.SetEnabledMetrics(HwMetricMask.Cpu);
        service.CpuTempProbeForTest.SkipHigherTiersForTest = true;
        service.CpuTempProbeForTest.PdhSampleOverride = () => 68.5;
        service.CpuClockMsOverride = () => fakeNowMs;
        service.CpuPdhUtilityOverride = () => { pdhCalls++; return nextPdh; };
        service.SystemTimesOverride = () => (true, sysIdle, sysKern, sysUser);

        // First call after SetEnabledMetrics(Cpu) resets baselines: both PDH and GetSystemTimes establish fresh baselines -> 0.0%
        var s1 = service.SampleNow();
        Assert.Equal(0.0, s1.CpuUsagePercent);
        Assert.Equal(1, pdhCalls);

        // Tick 2 (+1500ms): GetSystemTimes says 20.0% (total delta=1000, idle delta=800), while Task Manager % Processor Utility says 38.4% (Turbo Boost!)
        fakeNowMs += 1_500;
        sysIdle += 800;
        sysKern += 900;
        sysUser += 100;
        nextPdh = new HardwareMonitorService.PdhCpuUtilitySampleResult(true, false, 38.4);
        var s2 = service.SampleNow();
        Assert.Equal(38.4, s2.CpuUsagePercent);

        // Tick 3: Turbo Boost > 100% raw utility clamps to 100.0%
        fakeNowMs += 1_500;
        sysIdle += 100;
        sysKern += 600;
        sysUser += 400;
        nextPdh = new HardwareMonitorService.PdhCpuUtilitySampleResult(true, false, 134.7);
        var s3 = service.SampleNow();
        Assert.Equal(100.0, s3.CpuUsagePercent);

        // Rapid sub-tick calls (<25ms apart) returning TransientZeroDelta must NOT burn failure budget into 60s backoff
        nextPdh = new HardwareMonitorService.PdhCpuUtilitySampleResult(false, false, 0.0, TransientZeroDelta: true);
        for (int i = 0; i < 6; i++)
        {
            fakeNowMs += 5;
            var sub = service.SampleNow();
            Assert.NotNull(sub.CpuUsagePercent);
        }
        int pdhCallsAfterSubTick = pdhCalls;
        fakeNowMs += 1_500;
        nextPdh = new HardwareMonitorService.PdhCpuUtilitySampleResult(true, false, 27.3);
        var s4 = service.SampleNow();
        Assert.Equal(pdhCallsAfterSubTick + 1, pdhCalls);
        Assert.Equal(27.3, s4.CpuUsagePercent);

        // 3 consecutive real-interval hard PDH failures -> falls back seamlessly to GetSystemTimes (25.0%) and enters 60s backoff
        nextPdh = new HardwareMonitorService.PdhCpuUtilitySampleResult(false, false, 0.0);
        for (int i = 0; i < HardwareMonitorService.CpuPdhFailureBackoffThreshold; i++)
        {
            fakeNowMs += 1_500;
            sysIdle += 750;
            sysKern += 850;
            sysUser += 150; // total=1000, idle=750 -> 25.0%
            var fb = service.SampleNow();
            Assert.Equal(25.0, fb.CpuUsagePercent);
        }
        int pdhCallsAtBackoff = pdhCalls;

        // Inside 60s backoff window: PDH is not polled, GetSystemTimes keeps serving accurate fallback
        fakeNowMs += 10_000;
        sysIdle += 600;
        sysKern += 800;
        sysUser += 200; // 40.0%
        Assert.Equal(40.0, service.SampleNow().CpuUsagePercent);
        Assert.Equal(pdhCallsAtBackoff, pdhCalls);

        // Past 60s backoff: recovers back to Task Manager % Processor Utility
        fakeNowMs += HardwareMonitorService.CpuPdhFailureBackoffMs;
        nextPdh = new HardwareMonitorService.PdhCpuUtilitySampleResult(true, false, 31.8);
        Assert.Equal(31.8, service.SampleNow().CpuUsagePercent);
        Assert.Equal(pdhCallsAtBackoff + 1, pdhCalls);
    }

    [Fact]
    public void CpuTempProbe_SelectEsifCpuTemp_PrefersIntelRaplPackageDomainAndExcludesBoardThermistors()
    {
        // Real HP OMEN 17-ck1004TX (i7-12700H) ESIF layout + auxiliary non-CPU participants
        var samples = new (string InstanceName, double TempCelsius, double? RaplPower)[]
        {
            (@"ACPI\INT3403\SEN1", 43.0, 0.0),
            (@"ACPI\INT3403\WIFI", 58.0, 0.0),
            (@"ACPI\INT3403\NVME", 89.0, 0.0),
            (@"PCI\VEN_8086&DEV_461D&SUBSYS_8A18103C&REV_02\3&11583659&2&20_0", 76.0, 341.0), // CPU Package (PKG)
            (@"PCI\VEN_8086&DEV_461D&SUBSYS_8A18103C&REV_02\3&11583659&2&20_1", 79.0, 266.0), // IA Cores (PP0)
            (@"PCI\VEN_8086&DEV_461D&SUBSYS_8A18103C&REV_02\3&11583659&2&20_2", 62.0, 0.0),   // GT/Uncore (PP1)
            (@"PCI\VEN_8086&DEV_461D&SUBSYS_8A18103C&REV_02\3&11583659&2&20_3", 0.0, 0.0),    // Unused
        };

        Assert.Equal(76.0, CpuTempProbe.SelectEsifCpuTemp(samples));

        // When RAPL counter is absent/zero on an older Intel ESIF driver, primary _0 domain on VEN_8086 still wins
        var noRaplSamples = new (string InstanceName, double TempCelsius, double? RaplPower)[]
        {
            (@"ACPI\INT3403\EXTZ", 88.0, null),
            (@"PCI\VEN_8086&DEV_1903\3&11583659&0&20_0", 64.0, null),
            (@"PCI\VEN_8086&DEV_1903\3&11583659&0&20_1", 67.0, null),
        };
        Assert.Equal(64.0, CpuTempProbe.SelectEsifCpuTemp(noRaplSamples));

        // Unnamed non-RAPL board thermistors alone must NOT be misreported as CPU temperature
        var boardOnly = new (string InstanceName, double TempCelsius, double? RaplPower)[]
        {
            (@"ACPI\INT3403\TMEM", 51.0, 0.0),
            (@"ACPI\INTC1043\SEN2", 47.0, 0.0),
            (@"ACPI\INT3403\BAT0", 33.0, 0.0),
        };
        Assert.Null(CpuTempProbe.SelectEsifCpuTemp(boardOnly));
    }

    [Fact]
    public void CpuTempProbe_EsifSlidingMedian3_RejectsSingleTickTurboMicroSpikeAndTracksSustainedChange()
    {
        long fakeNowMs = 5_000;
        double? nextEsif = 74.0;
        double? nextPdhTz = 89.1;

        using var probe = new CpuTempProbe
        {
            SkipHigherTiersForTest = true,
            ClockMsOverride = () => fakeNowMs,
            EsifSampleOverride = () => nextEsif,
            PdhSampleOverride = () => nextPdhTz,
        };

        // Tick 1: immediate zero-lag output from ESIF (beats lagging 89.1C ThermalZone!)
        var r1 = probe.Sample();
        Assert.Equal(74.0, r1.TempCelsius);
        Assert.Equal("ESIF", r1.Source);

        // Tick 2 (+1.5s): 76.0C -> 2-sample warmup average = 75.0C
        fakeNowMs += 1_500;
        nextEsif = 76.0;
        Assert.Equal(75.0, probe.Sample().TempCelsius);

        // Tick 3 (+1.5s): transient 10ms single-core turbo spike to 100.0C -> Median3(74, 76, 100) = 76.0C (spike rejected!)
        fakeNowMs += 1_500;
        nextEsif = 100.0;
        Assert.Equal(76.0, probe.Sample().TempCelsius);

        // Tick 4 (+1.5s): back to 75.0C -> Median3(76, 100, 75) = 76.0C (100C transient completely suppressed!)
        fakeNowMs += 1_500;
        nextEsif = 75.0;
        Assert.Equal(76.0, probe.Sample().TempCelsius);

        // Tick 5 & 6: sustained real load rise to 88.0C, 90.0C -> converges immediately on second high tick
        fakeNowMs += 1_500;
        nextEsif = 88.0;
        Assert.Equal(88.0, probe.Sample().TempCelsius); // Median3(100, 75, 88) = 88.0
        fakeNowMs += 1_500;
        nextEsif = 90.0;
        Assert.Equal(88.0, probe.Sample().TempCelsius); // Median3(75, 88, 90) = 88.0
        fakeNowMs += 1_500;
        nextEsif = 91.0;
        Assert.Equal(90.0, probe.Sample().TempCelsius); // Median3(88, 90, 91) = 90.0

        // Stale gap (>10s) resets median window cleanly so cooled-down temp appears immediately
        fakeNowMs += 15_000;
        nextEsif = 63.0;
        Assert.Equal(63.0, probe.Sample().TempCelsius);

        // 3 consecutive empty ESIF reads fall through to ThermalZone and put ESIF into 60s backoff
        nextEsif = null;
        for (int i = 0; i < CpuTempProbe.EmptySampleBackoffThreshold; i++)
        {
            fakeNowMs += 3_000;
            var fb = probe.Sample();
            Assert.Equal(89.1, fb.TempCelsius);
            Assert.Equal("ThermalZone", fb.Source);
        }
    }

    [Fact]
    public void CpuTempProbe_SelectThermalZoneTemp_WmiAcpiPathsExcludeNonCpuZonesAndCriticalTripDummies()
    {
        // Previously "ACPI\ThermalZone\*" matched "ACPI" before "BAT"/"PCH"/"VRM"/"GPU", promoting non-CPU zones to tier 2!
        var wmiSamples = new (string InstanceName, double Celsius)[]
        {
            (@"ACPI\ThermalZone\BAT0_0", 34.5),
            (@"ACPI\ThermalZone\PCH0_0", 89.1),
            (@"ACPI\ThermalZone\VRM0_0", 92.0),
            (@"ACPI\ThermalZone\GPU0_0", 84.0),
            (@"ACPI\ThermalZone\TZ00_0", 57.2),
        };
        Assert.Equal(57.2, CpuTempProbe.SelectThermalZoneTemp(wmiSamples));

        // If ONLY non-CPU zones exist (e.g. battery/Wi-Fi/NVMe), return null rather than displaying battery temp as CPU temp
        var nonCpuOnly = new (string InstanceName, double Celsius)[]
        {
            (@"ACPI\ThermalZone\BAT0_0", 32.0),
            (@"\_TZ.WIFI", 49.0),
            (@"\_TZ.NVME", 61.0),
        };
        Assert.Null(CpuTempProbe.SelectThermalZoneTemp(nonCpuOnly));

        // Bogus firmware zones pinned at >= CriticalTripPoint are recognized as dummy constants
        Assert.True(CpuTempProbe.IsAcpiCriticalTripDummy(3622.0, 3622.0));
        Assert.True(CpuTempProbe.IsAcpiCriticalTripDummy(3782.0, 3782.0));
        Assert.False(CpuTempProbe.IsAcpiCriticalTripDummy(3352.0, 3782.0));
        Assert.False(CpuTempProbe.IsAcpiCriticalTripDummy(3622.0, 0.0));
        Assert.False(CpuTempProbe.IsAcpiCriticalTripDummy(3622.0, null));
    }

    [Fact]
    public void ParseHwInfoSharedMemory_PrefersCpuDieAverageAndCoreAverageOverCoreMaxHotspot()
    {
        var buffer = BuildSyntheticHwInfoSm2(
            sensors: new[] { "CPU [#0]: Intel Core i7-12700H: DTS" },
            readings: new (uint Type, uint SensorIdx, string Label, string Unit, double Value)[]
            {
                (1, 0, "Core Max", "C", 91.0),
                (1, 0, "CPU Package", "C", 89.0),
                (1, 0, "CPU Die (average)", "C", 71.5),
            });

        Assert.Equal(71.5, CpuTempProbe.ParseHwInfoSharedMemory(buffer));

        var coreAvgBuf = BuildSyntheticHwInfoSm2(
            sensors: new[] { "CPU [#0]: Intel Core i7-12700H: Enhanced" },
            readings: new (uint Type, uint SensorIdx, string Label, string Unit, double Value)[]
            {
                (1, 0, "Core Max", "C", 89.0),
                (1, 0, "Core Average", "C", 69.4),
            });

        Assert.Equal(69.4, CpuTempProbe.ParseHwInfoSharedMemory(coreAvgBuf));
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

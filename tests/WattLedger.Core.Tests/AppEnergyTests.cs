using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using WattLedger.Core.Engine;
using WattLedger.Core.Models;
using WattLedger.Core.Native;
using WattLedger.Core.Reporting;
using WattLedger.Core.Storage;
using WattLedger.Core.Time;

namespace WattLedger.Core.Tests;

public sealed class AppEnergyTests
{
    [Fact]
    public void LinuxProcessActivityReader_ParsesStatWithSpacesAndParenthesesAndOptionalIo()
    {
        using var fixture = new TempFixture();
        var procRoot = Path.Combine(fixture.Root, "proc");
        Directory.CreateDirectory(procRoot);

        // cpu user nice system idle iowait irq softirq steal guest guest_nice
        // active = 1000 + 200 + 300 + 50 + 30 + 20 = 1600 ticks => 16.0 s
        // total = 1600 + 8000 + 400 = 10000 ticks => 100.0 s
        File.WriteAllText(
            Path.Combine(procRoot, "stat"),
            "cpu  1000 200 300 8000 400 50 30 20 10 5\ncpu0 500 100 150 4000 200 25 15 10 5 2\n");

        // Process with space in name + readable io
        WriteProcPid(procRoot, 101, "Web Content", utime: 150, stime: 50, startTime: 12345,
            ioContent: "rchar: 100\nread_bytes: 4096\nwrite_bytes: 8192\n");

        // Process with nested parentheses and space in name + missing io (graceful null)
        WriteProcPid(procRoot, 202, "(foo) bar", utime: 300, stime: 100, startTime: 67890, ioContent: null);

        // Process with empty name in stat falling back to comm file
        WriteProcPid(procRoot, 303, "   ", utime: 25, stime: 25, startTime: 99999,
            ioContent: null, commFallback: "fallback-app\n");

        // Non-PID directory should be ignored
        Directory.CreateDirectory(Path.Combine(procRoot, "net"));

        var now = new DateTimeOffset(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);
        var reader = new LinuxProcessActivityReader(procRoot, ticksPerSecond: 100.0, clock: () => now);
        var snapshot = reader.Read();

        Assert.True(snapshot.IsAvailable);
        Assert.Equal(now, snapshot.Timestamp);
        Assert.Equal(16.0, snapshot.SystemActiveCpuSeconds, precision: 6);
        Assert.Equal(100.0, snapshot.SystemTotalCpuSeconds, precision: 6);
        Assert.Equal(3, snapshot.Processes.Count);

        var web = Assert.Single(snapshot.Processes, p => p.ProcessId == 101);
        Assert.Equal("Web Content", web.ProcessName);
        Assert.Equal(12345L, web.StartTimeTicks);
        Assert.Equal(2.0, web.CpuSeconds, precision: 6);
        Assert.Equal(4096L, web.IoReadBytes);
        Assert.Equal(8192L, web.IoWriteBytes);

        var parens = Assert.Single(snapshot.Processes, p => p.ProcessId == 202);
        Assert.Equal("(foo) bar", parens.ProcessName);
        Assert.Equal(67890L, parens.StartTimeTicks);
        Assert.Equal(4.0, parens.CpuSeconds, precision: 6);
        Assert.Null(parens.IoReadBytes);
        Assert.Null(parens.IoWriteBytes);

        var fallback = Assert.Single(snapshot.Processes, p => p.ProcessId == 303);
        Assert.Equal("fallback-app", fallback.ProcessName);
        Assert.Equal(0.5, fallback.CpuSeconds, precision: 6);
    }

    [Fact]
    public void LinuxProcessActivityReader_ReturnsUnavailableWhenProcMissing()
    {
        using var fixture = new TempFixture();
        var reader = new LinuxProcessActivityReader(Path.Combine(fixture.Root, "missing-proc"), ticksPerSecond: 100.0);

        var snapshot = reader.Read();

        Assert.False(snapshot.IsAvailable);
        Assert.Empty(snapshot.Processes);
    }

    [Fact]
    public void LinuxRaplReader_ComputesDomainWattsAndHandlesWrapAroundAndDeduplication()
    {
        using var fixture = new TempFixture();
        var powercapRoot = Path.Combine(fixture.Root, "powercap");
        var pkgDir = Path.Combine(powercapRoot, "intel-rapl:0");
        var coreFlatDir = Path.Combine(powercapRoot, "intel-rapl:0:0");
        var coreNestedDir = Path.Combine(pkgDir, "intel-rapl:0:0");
        var gpuDir = Path.Combine(powercapRoot, "intel-rapl:0:1");
        var dramDir = Path.Combine(powercapRoot, "intel-rapl:0:2");

        Directory.CreateDirectory(pkgDir);
        Directory.CreateDirectory(coreFlatDir);
        Directory.CreateDirectory(coreNestedDir);
        Directory.CreateDirectory(gpuDir);
        Directory.CreateDirectory(dramDir);

        WriteRaplDomain(pkgDir, "package-0", energyUj: 95_000_000, maxRangeUj: 100_000_000);
        WriteRaplDomain(coreFlatDir, "core", energyUj: 10_000_000, maxRangeUj: 100_000_000);
        // Duplicate nested domain with identical basename must not be double-counted.
        WriteRaplDomain(coreNestedDir, "core", energyUj: 10_000_000, maxRangeUj: 100_000_000);
        WriteRaplDomain(gpuDir, "uncore", energyUj: 2_000_000, maxRangeUj: 100_000_000);
        WriteRaplDomain(dramDir, "dram", energyUj: 5_000_000, maxRangeUj: 100_000_000);

        var currentTime = new DateTimeOffset(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);
        var reader = new LinuxRaplReader(powercapRoot, clock: () => currentTime);

        // First read primes baseline and returns unavailable.
        var first = reader.Read();
        Assert.False(first.Available);

        // Advance 2 seconds:
        // package-0 wraps: (100_000_000 - 95_000_000) + 25_000_000 = 30_000_000 uJ / 2s = 15.0 W
        // core: +16_000_000 uJ / 2s = 8.0 W
        // uncore (GPU): +4_000_000 uJ / 2s = 2.0 W
        // dram: +2_000_000 uJ / 2s = 1.0 W
        // uncore residual: max(0, 15 - 8 - 2 - 1) = 4.0 W
        currentTime = currentTime.AddSeconds(2);
        WriteRaplDomain(pkgDir, "package-0", energyUj: 25_000_000, maxRangeUj: 100_000_000);
        WriteRaplDomain(coreFlatDir, "core", energyUj: 26_000_000, maxRangeUj: 100_000_000);
        WriteRaplDomain(coreNestedDir, "core", energyUj: 26_000_000, maxRangeUj: 100_000_000);
        WriteRaplDomain(gpuDir, "uncore", energyUj: 6_000_000, maxRangeUj: 100_000_000);
        WriteRaplDomain(dramDir, "dram", energyUj: 7_000_000, maxRangeUj: 100_000_000);

        var second = reader.Read();
        Assert.True(second.Available);
        Assert.Equal(15.0, second.PackageWatts!.Value, precision: 6);
        Assert.Equal(8.0, second.CpuWatts!.Value, precision: 6);
        Assert.Equal(2.0, second.GpuWatts!.Value, precision: 6);
        Assert.Equal(1.0, second.DramWatts!.Value, precision: 6);
        Assert.Equal(4.0, second.UncoreWatts!.Value, precision: 6);

        // Third read via ReadRawMilliwatts after another 1 second
        currentTime = currentTime.AddSeconds(1);
        WriteRaplDomain(pkgDir, "package-0", energyUj: 35_000_000, maxRangeUj: 100_000_000);
        WriteRaplDomain(coreFlatDir, "core", energyUj: 31_000_000, maxRangeUj: 100_000_000);
        WriteRaplDomain(coreNestedDir, "core", energyUj: 31_000_000, maxRangeUj: 100_000_000);
        WriteRaplDomain(gpuDir, "uncore", energyUj: 6_000_000, maxRangeUj: 100_000_000);
        WriteRaplDomain(dramDir, "dram", energyUj: 8_000_000, maxRangeUj: 100_000_000);

        var rawMw = reader.ReadRawMilliwatts();
        Assert.Equal(10_000.0, rawMw["package-0"], precision: 3);
        Assert.Equal(5_000.0, rawMw["core"], precision: 3);
        Assert.Equal(1_000.0, rawMw["dram"], precision: 3);
    }

    [Fact]
    public void LinuxRaplReader_GracefullyReturnsUnavailableWhenMissingOrNoEnergyFile()
    {
        using var fixture = new TempFixture();
        var missingReader = new LinuxRaplReader(Path.Combine(fixture.Root, "missing"));
        Assert.False(missingReader.Read().Available);
        Assert.Empty(missingReader.ReadRawMilliwatts());

        var emptyPowercap = Path.Combine(fixture.Root, "empty-powercap");
        var domain = Path.Combine(emptyPowercap, "intel-rapl:0");
        Directory.CreateDirectory(domain);
        File.WriteAllText(Path.Combine(domain, "name"), "package-0");

        var noEnergyReader = new LinuxRaplReader(emptyPowercap);
        Assert.False(noEnergyReader.Read().Available);
        Assert.Empty(noEnergyReader.ReadRawMilliwatts());
    }

    [Fact]
    public void Attributor_RaplCpuOnBattery_ConservesTotalEnergyAndAggregatesCaseInsensitively()
    {
        var start = new DateTimeOffset(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);
        var end = start.AddSeconds(36); // 0.01 hours

        // Battery: 10 W * 0.01 h = 0.10 Wh. RAPL CPU: 4 W * 0.01 h = 0.04 Wh.
        var prevSample = BatterySample(start, dischargeMw: 10_000, raplCpuWatts: 4.0);
        var currSample = BatterySample(end, dischargeMw: 10_000, raplCpuWatts: 4.0);

        // System active delta = 10.0 s.
        // chrome (0.5s) + Chrome (5.5s) => "Chrome" with 6.0 s => 0.04 * 0.6 = 0.024 Wh
        // code (2.0s) => "code" with 2.0 s => 0.04 * 0.2 = 0.008 Wh
        // Unattributed: 0.10 - 0.032 = 0.068 Wh, 2.0 s CPU
        var prevActivity = Activity(start, activeCpu: 100.0,
            Proc(1, 10, "chrome", 10.0, 1_000, 500),
            Proc(2, 11, "Chrome", 20.0, 2_000, 1_000),
            Proc(3, 12, "code", 5.0, null, null));
        var currActivity = Activity(end, activeCpu: 110.0,
            Proc(1, 10, "chrome", 10.5, 1_400, 700),
            Proc(2, 11, "Chrome", 25.5, 2_600, 1_300),
            Proc(3, 12, "code", 7.0, null, null));

        var records = AppEnergyAttributor.AttributeInterval(prevSample, prevActivity, currSample, currActivity);

        Assert.Equal(3, records.Count);
        var chrome = Assert.Single(records, r => !r.IsUnattributed && r.AppName == "Chrome");
        Assert.Equal(AppEnergyBasis.RaplCpu, chrome.Basis);
        Assert.Equal(6.0, chrome.CpuSeconds, precision: 6);
        Assert.Equal(0.024, chrome.EstimatedWh, precision: 6);
        Assert.Equal(1_000L, chrome.IoReadBytes);
        Assert.Equal(500L, chrome.IoWriteBytes);

        var code = Assert.Single(records, r => !r.IsUnattributed && r.AppName == "code");
        Assert.Equal(2.0, code.CpuSeconds, precision: 6);
        Assert.Equal(0.008, code.EstimatedWh, precision: 6);
        Assert.Null(code.IoReadBytes);

        var unattributed = Assert.Single(records, r => r.IsUnattributed);
        Assert.Equal(AppEnergyReport.UnattributedAppKey, unattributed.AppName);
        Assert.Equal(0.068, unattributed.EstimatedWh, precision: 6);
        Assert.Equal(2.0, unattributed.CpuSeconds, precision: 6);

        // Energy conservation: Attributed + Unattributed == TotalWh
        var totalAttributed = records.Where(r => !r.IsUnattributed).Sum(r => r.EstimatedWh);
        Assert.Equal(0.10, totalAttributed + unattributed.EstimatedWh, precision: 6);
    }

    [Fact]
    public void Attributor_BatteryCpuShareAndAcActivityOnlyAndGapAndPidReuse()
    {
        var start = new DateTimeOffset(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);
        var end = start.AddSeconds(36); // 0.01 h

        // Battery without RAPL => battery_cpu_share, using capacity delta fallback (50_000 -> 49_900 mWh = 0.10 Wh)
        var prevBat = new SampleRecord
        {
            Timestamp = start,
            PowerState = "Battery",
            IsDischarging = true,
            RemainingMwh = 50_000
        };
        var currBat = new SampleRecord
        {
            Timestamp = end,
            PowerState = "Battery",
            IsDischarging = true,
            RemainingMwh = 49_900
        };
        // PID 100 reused with different StartTimeTicks; PID 200 normal; PID 300 negative delta ignored
        var prevAct = Activity(start, activeCpu: 10.0,
            Proc(100, 111, "old-proc", 1.0),
            Proc(200, 222, "firefox", 5.0),
            Proc(300, 333, "glitch", 9.0));
        var currAct = Activity(end, activeCpu: 14.0,
            Proc(100, 999, "reused-pid", 50.0),
            Proc(200, 222, "firefox", 7.0),
            Proc(300, 333, "glitch", 8.0));

        var batRecords = AppEnergyAttributor.AttributeInterval(prevBat, prevAct, currBat, currAct);
        var firefox = Assert.Single(batRecords, r => !r.IsUnattributed);
        Assert.Equal("firefox", firefox.AppName);
        Assert.Equal(AppEnergyBasis.BatteryCpuShare, firefox.Basis);
        Assert.Equal(2.0, firefox.CpuSeconds, precision: 6);
        Assert.Equal(0.05, firefox.EstimatedWh, precision: 6); // 2s / 4s * 0.10 Wh

        var unattributed = Assert.Single(batRecords, r => r.IsUnattributed);
        Assert.Equal(0.05, unattributed.EstimatedWh, precision: 6);
        Assert.Equal(0.10, firefox.EstimatedWh + unattributed.EstimatedWh, precision: 6);

        // AC without RAPL => cpu_activity_only (0 Wh)
        var prevAc = new SampleRecord { Timestamp = start, PowerState = "AC", IsAcOnline = true };
        var currAc = new SampleRecord { Timestamp = end, PowerState = "AC", IsAcOnline = true };
        var acRecords = AppEnergyAttributor.AttributeInterval(prevAc, prevAct, currAc, currAct);
        var acFirefox = Assert.Single(acRecords, r => !r.IsUnattributed);
        Assert.Equal(AppEnergyBasis.CpuActivityOnly, acFirefox.Basis);
        Assert.Equal(0.0, acFirefox.EstimatedWh, precision: 6);
        Assert.Equal(2.0, acFirefox.CpuSeconds, precision: 6);

        // Gap > 60s must be excluded
        var afterGap = start.AddSeconds(61);
        var gapSample = currBat with { Timestamp = afterGap };
        var gapAct = currAct with { Timestamp = afterGap };
        Assert.Empty(AppEnergyAttributor.AttributeInterval(prevBat, prevAct, gapSample, gapAct));
    }

    [Fact]
    public void Attributor_CapsTop32AppsAndRollsTailIntoUnattributed()
    {
        var start = new DateTimeOffset(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);
        var end = start.AddSeconds(36); // 0.01 h

        var prevSample = BatterySample(start, dischargeMw: 10_000, raplCpuWatts: null); // 0.10 Wh
        var currSample = BatterySample(end, dischargeMw: 10_000, raplCpuWatts: null);

        var prevProcs = new List<ProcessActivitySample>();
        var currProcs = new List<ProcessActivitySample>();
        double totalDelta = 0;

        for (var i = 1; i <= 40; i++)
        {
            var delta = i * 0.1; // app-40 has largest CPU delta (4.0s), app-01 has smallest (0.1s)
            totalDelta += delta;
            prevProcs.Add(Proc(i, 1000 + i, $"app-{i:D2}", 1.0));
            currProcs.Add(Proc(i, 1000 + i, $"app-{i:D2}", 1.0 + delta));
        }

        var prevAct = new SystemProcessActivitySnapshot
        {
            Timestamp = start,
            SystemActiveCpuSeconds = 100.0,
            SystemTotalCpuSeconds = 200.0,
            IsAvailable = true,
            Processes = prevProcs
        };
        var currAct = new SystemProcessActivitySnapshot
        {
            Timestamp = end,
            SystemActiveCpuSeconds = 100.0 + totalDelta,
            SystemTotalCpuSeconds = 200.0 + totalDelta,
            IsAvailable = true,
            Processes = currProcs
        };

        var records = AppEnergyAttributor.AttributeInterval(prevSample, prevAct, currSample, currAct);

        var named = records.Where(r => !r.IsUnattributed).ToArray();
        var unattributed = Assert.Single(records, r => r.IsUnattributed);

        Assert.Equal(AppEnergyAttributor.MaxAppsPerInterval, named.Length);
        Assert.Equal("app-40", named[0].AppName);
        Assert.Equal("app-09", named[^1].AppName);
        Assert.DoesNotContain(named, r => r.AppName == "app-08");

        // Tail apps 1..8 CPU sum = (1+2+...+8)*0.1 = 3.6s
        Assert.Equal(3.6, unattributed.CpuSeconds, precision: 6);
        Assert.Equal(0.10, named.Sum(r => r.EstimatedWh) + unattributed.EstimatedWh, precision: 6);
        Assert.Equal(totalDelta, named.Sum(r => r.CpuSeconds) + unattributed.CpuSeconds, precision: 6);
    }

    [Fact]
    public void LedgerDatabase_ClipsMidnightBoundary_HandlesBatteryOnlyFallback_AndPrunes()
    {
        using var fixture = new TempFixture();
        var db = new LedgerDatabase(fixture.DatabasePath);
        db.Initialize();

        var day1 = new DateOnly(2026, 10, 20);
        var day2 = day1.AddDays(1);
        var (day1Start, day1End) = LocalDay.Range(day1);
        var (day2Start, day2End) = LocalDay.Range(day2);

        // Midnight-crossing interval: 23:59:50 -> 00:00:10 (20s, 10s on each day)
        var crossStart = day1End.AddSeconds(-10);
        var crossEnd = day2Start.AddSeconds(10);
        db.InsertAppEnergy(
        [
            new AppEnergyRecord
            {
                Start = crossStart,
                End = crossEnd,
                PowerState = "Battery",
                AppName = "firefox",
                CpuSeconds = 4.0,
                IoReadBytes = 1000,
                IoWriteBytes = 2000,
                EstimatedWh = 0.08,
                PoolWh = 0.10,
                TotalWh = 0.10,
                Basis = AppEnergyBasis.RaplCpu,
                IsUnattributed = false
            },
            new AppEnergyRecord
            {
                Start = crossStart,
                End = crossEnd,
                PowerState = "Battery",
                AppName = AppEnergyReport.UnattributedAppKey,
                CpuSeconds = 1.0,
                EstimatedWh = 0.02,
                PoolWh = 0.10,
                TotalWh = 0.10,
                Basis = AppEnergyBasis.RaplCpu,
                IsUnattributed = true
            }
        ]);

        // Also add an AC-only day on day3 to test batteryOnly fallback.
        var day3 = day2.AddDays(1);
        var (day3Start, day3End) = LocalDay.Range(day3);
        db.InsertAppEnergy(
        [
            new AppEnergyRecord
            {
                Start = day3Start.AddHours(1),
                End = day3Start.AddHours(1).AddSeconds(30),
                PowerState = "AC",
                AppName = "dotnet",
                CpuSeconds = 6.0,
                EstimatedWh = 0.0,
                PoolWh = 0.0,
                TotalWh = 0.0,
                Basis = AppEnergyBasis.CpuActivityOnly,
                IsUnattributed = false
            }
        ]);

        Assert.Equal(3L, db.GetAppEnergyRowCount());

        var report1 = db.GetAppEnergyReport(day1Start, day1End, batteryOnly: true);
        var report2 = db.GetAppEnergyReport(day2Start, day2End, batteryOnly: true);

        Assert.True(report1.HasData);
        Assert.True(report1.BatteryOnly);
        Assert.False(report1.IncludesAcActivityFallback);
        Assert.Equal(10.0, report1.DurationSeconds, precision: 6);
        Assert.Equal(0.04, Assert.Single(report1.Apps).EstimatedWh, precision: 6);
        Assert.Equal(500L, report1.Apps[0].IoReadBytes);
        Assert.Equal(1000L, report1.Apps[0].IoWriteBytes);
        Assert.Equal(0.01, report1.UnattributedWh, precision: 6);
        Assert.Equal(0.05, report1.TotalEstimatedWh, precision: 6);
        Assert.Equal(80.0, report1.Apps[0].SharePercent, precision: 6);
        Assert.Equal(20.0, report1.UnattributedSharePercent, precision: 6);

        Assert.Equal(10.0, report2.DurationSeconds, precision: 6);
        Assert.Equal(0.04, Assert.Single(report2.Apps).EstimatedWh, precision: 6);
        Assert.Equal(0.01, report2.UnattributedWh, precision: 6);
        // Zero double counting across midnight:
        Assert.Equal(0.10, report1.TotalEstimatedWh + report2.TotalEstimatedWh, precision: 6);

        // AC-only fallback when batteryOnly=true finds no battery records
        var report3 = db.GetAppEnergyReport(day3Start, day3End, batteryOnly: true);
        Assert.True(report3.HasData);
        Assert.False(report3.BatteryOnly);
        Assert.True(report3.IncludesAcActivityFallback);
        Assert.Equal(AppEnergyBasis.CpuActivityOnly, report3.Basis);
        Assert.Equal("dotnet", Assert.Single(report3.Apps).AppName);
        Assert.Equal(30.0, report3.DurationSeconds, precision: 6);

        // Prune rows ending before day3Start removes the 2 midnight-crossing rows, keeps day3 row
        db.PruneAppEnergy(day3Start);
        Assert.Equal(1L, db.GetAppEnergyRowCount());
    }

    [Fact]
    public void ServiceEndToEnd_PopulatesDayReportDiagnosticsAndExports()
    {
        using var fixture = new TempFixture();
        var day = new DateOnly(2026, 10, 22);
        var (dayStart, _) = LocalDay.Range(day);
        var t0 = dayStart.AddHours(10);
        var t1 = t0.AddSeconds(36); // 0.01 h

        var provider = new AppEnergyFakeSensorProvider(
            [
                new BatterySnapshot
                {
                    Timestamp = t0,
                    BatteryCount = 1,
                    Percent = 80,
                    RemainingCapacityMwh = 48_000,
                    FullChargeCapacityMwh = 60_000,
                    IsDischarging = true,
                    DischargeMw = 10_000
                },
                new BatterySnapshot
                {
                    Timestamp = t1,
                    BatteryCount = 1,
                    Percent = 79,
                    RemainingCapacityMwh = 47_900,
                    FullChargeCapacityMwh = 60_000,
                    IsDischarging = true,
                    DischargeMw = 10_000
                }
            ],
            [
                new RaplSnapshot { Available = true, PackageWatts = 6.0, CpuWatts = 4.0 },
                new RaplSnapshot { Available = true, PackageWatts = 6.0, CpuWatts = 4.0 }
            ],
            [
                Activity(t0, activeCpu: 50.0,
                    Proc(10, 500, "firefox", 10.0, 1000, 2000),
                    Proc(20, 600, "code", 5.0, 500, 500)),
                Activity(t1, activeCpu: 60.0,
                    Proc(10, 500, "firefox", 16.0, 3000, 5000),
                    Proc(20, 600, "code", 7.0, 1500, 1500))
            ]);

        using var service = new WattLedgerService(fixture.DatabasePath, provider);
        service.SampleOnce();
        service.SampleOnce();

        var dayReport = service.GetReport(day);
        Assert.True(dayReport.AppEnergy.HasData);
        Assert.Equal(AppEnergyBasis.RaplCpu, dayReport.AppEnergy.Basis);
        Assert.Equal(2, dayReport.AppEnergy.Apps.Count);
        Assert.Equal("firefox", dayReport.AppEnergy.Apps[0].AppName);
        Assert.Equal(0.024, dayReport.AppEnergy.Apps[0].EstimatedWh, precision: 6);
        Assert.Equal("code", dayReport.AppEnergy.Apps[1].AppName);
        Assert.Equal(0.008, dayReport.AppEnergy.Apps[1].EstimatedWh, precision: 6);
        Assert.Equal(0.068, dayReport.AppEnergy.UnattributedWh, precision: 6);
        Assert.Equal(0.10, dayReport.AppEnergy.TotalEstimatedWh, precision: 6);

        var directReport = service.GetAppEnergyReport(day);
        Assert.Equal(dayReport.AppEnergy.TotalEstimatedWh, directReport.TotalEstimatedWh, precision: 6);

        var diag = DiagnosticsService.Collect(service);
        Assert.Equal(3L, diag.AppEnergyRowCount);
        Assert.True(diag.ProcessActivityAvailable);
        Assert.Equal(2, diag.ProcessSampleCount);

        // Markdown export
        var mdPath = Path.Combine(fixture.Root, "report.md");
        ReportBuilder.ExportMarkdown(dayReport, mdPath);
        var md = File.ReadAllText(mdPath);
        Assert.Contains("## Estimated per-app energy", md);
        Assert.Contains("rapl_cpu", md);
        Assert.Contains("| App | Est. energy | Share | CPU time | Est. avg W |", md);
        Assert.Contains("| firefox |", md);
        Assert.Contains("| Unattributed / platform |", md);

        // JSON export
        var jsonPath = Path.Combine(fixture.Root, "report.json");
        ReportBuilder.ExportJson(dayReport, jsonPath);
        using (var doc = JsonDocument.Parse(File.ReadAllText(jsonPath)))
        {
            var appEnergyJson = doc.RootElement.GetProperty("AppEnergy");
            Assert.Equal("rapl_cpu", appEnergyJson.GetProperty("Basis").GetString());
            Assert.Equal(2, appEnergyJson.GetProperty("Apps").GetArrayLength());
        }

        // CSV export (UTF-8 with BOM + invariant culture + unattributed row)
        var csvPath = Path.Combine(fixture.Root, "apps.csv");
        ReportBuilder.ExportAppEnergyCsv(dayReport.AppEnergy, csvPath);
        var rawBytes = File.ReadAllBytes(csvPath);
        Assert.True(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF);

        var lines = File.ReadAllLines(csvPath, Encoding.UTF8);
        Assert.Equal(
            "app_name,estimated_wh,share_pct,avg_watts,cpu_seconds,cpu_share_pct,io_read_bytes,io_write_bytes,samples,basis,is_unattributed",
            lines[0]);
        Assert.Equal(4, lines.Length); // header + firefox + code + __unattributed__
        Assert.StartsWith("firefox,0.024,24,2.4,6,60,2000,3000,1,rapl_cpu,0", lines[1], StringComparison.Ordinal);
        Assert.StartsWith($"{AppEnergyReport.UnattributedAppKey},0.068,68,6.8,2,20,,,0,rapl_cpu,1", lines[3], StringComparison.Ordinal);
    }

    [Fact]
    public void Attributor_ClampsRaplPoolToBatteryWhAndMixedBasisDetectedInDatabase()
    {
        var start = new DateTimeOffset(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);
        var mid = start.AddSeconds(36); // 0.01 h
        var end = mid.AddSeconds(36); // 0.01 h

        // Interval 1: Battery = 0.03 Wh (3 W), RAPL CPU = 0.05 Wh (5 W) => pool clamped to 0.03 Wh!
        var s0 = BatterySample(start, dischargeMw: 3_000, raplCpuWatts: 5.0);
        var s1 = BatterySample(mid, dischargeMw: 3_000, raplCpuWatts: 5.0);
        // Interval 2: Battery = 0.04 Wh (4 W), no RAPL => battery_cpu_share
        var s2 = BatterySample(end, dischargeMw: 4_000, raplCpuWatts: null);

        var a0 = Activity(start, activeCpu: 10.0, Proc(1, 100, "firefox", 2.0));
        var a1 = Activity(mid, activeCpu: 12.0, Proc(1, 100, "firefox", 4.0));
        var a2 = Activity(end, activeCpu: 14.0, Proc(1, 100, "firefox", 6.0));

        var r1 = AppEnergyAttributor.AttributeInterval(s0, a0, s1, a1);
        var clampedFirefox = Assert.Single(r1, r => !r.IsUnattributed);
        Assert.Equal(AppEnergyBasis.RaplCpu, clampedFirefox.Basis);
        Assert.Equal(0.03, clampedFirefox.PoolWh, precision: 6);
        Assert.Equal(0.03, clampedFirefox.TotalWh, precision: 6);
        Assert.Equal(0.03, clampedFirefox.EstimatedWh, precision: 6);

        var s1NoRapl = s1 with { RaplCpuWatts = null };
        // Trapezoidal integration from 3 W to 4 W over 0.01 h = 0.035 Wh.
        var r2 = AppEnergyAttributor.AttributeInterval(s1NoRapl, a1, s2, a2);
        var shareFirefox = Assert.Single(r2, r => !r.IsUnattributed);
        Assert.Equal(AppEnergyBasis.BatteryCpuShare, shareFirefox.Basis);
        Assert.Equal(0.035, shareFirefox.EstimatedWh, precision: 6);

        using var fixture = new TempFixture();
        var db = new LedgerDatabase(fixture.DatabasePath);
        db.Initialize();
        db.InsertAppEnergy(r1);
        db.InsertAppEnergy(r2);

        var report = db.GetAppEnergyReport(start, end.AddSeconds(1), batteryOnly: true);
        Assert.Equal(AppEnergyBasis.Mixed, report.Basis);
        Assert.Equal(72.0, report.DurationSeconds, precision: 6);
        Assert.Equal(0.065, Assert.Single(report.Apps).EstimatedWh, precision: 6);
        Assert.Equal(2, report.Apps[0].SampleCount);
        Assert.Equal(AppEnergyBasis.Mixed, report.Apps[0].Basis);
    }

    [Fact]
    public async Task ServiceSuspendResetsAppEnergyTrackerAndSkipsSleepGapAttribution()
    {
        using var fixture = new TempFixture();
        var start = new DateTimeOffset(2026, 10, 22, 14, 0, 0, TimeSpan.Zero);
        var provider = new AppEnergyFakeSensorProvider(
            [
                new BatterySnapshot
                {
                    Timestamp = start,
                    BatteryCount = 1,
                    Percent = 80,
                    RemainingCapacityMwh = 48_000,
                    IsDischarging = true,
                    DischargeMw = 10_000
                },
                new BatterySnapshot
                {
                    Timestamp = start.AddSeconds(20),
                    BatteryCount = 1,
                    Percent = 79,
                    RemainingCapacityMwh = 47_500,
                    IsDischarging = true,
                    DischargeMw = 10_000
                }
            ],
            [RaplSnapshot.Unavailable, RaplSnapshot.Unavailable],
            [
                Activity(start, activeCpu: 10.0, Proc(10, 100, "firefox", 5.0)),
                Activity(start.AddSeconds(20), activeCpu: 15.0, Proc(10, 100, "firefox", 10.0))
            ]);

        using var service = new WattLedgerService(fixture.DatabasePath, provider);
        var samples = 0;
        var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.SampleRecorded += (_, _) =>
        {
            if (Interlocked.Increment(ref samples) == 2)
            {
                resumed.TrySetResult();
            }
        };

        service.SampleOnce();
        service.NotifySuspend();
        service.NotifyResume();
        await resumed.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(0L, service.Database.GetAppEnergyRowCount());
        var report = service.GetAppEnergyReport(start.AddMinutes(-1), start.AddMinutes(5));
        Assert.False(report.HasData);
    }

    [Fact]
    public void LinuxReaders_HandleUnreadableIoAndRaplEnergyGracefullyWithoutRoot()
    {
        if (!OperatingSystem.IsLinux() || Environment.IsPrivilegedProcess)
        {
            return;
        }

        using var fixture = new TempFixture();
        var procRoot = Path.Combine(fixture.Root, "proc");
        Directory.CreateDirectory(procRoot);
        File.WriteAllText(Path.Combine(procRoot, "stat"), "cpu  100 0 50 850 0 0 0 0 0 0\n");
        WriteProcPid(procRoot, 42, "restricted-proc", utime: 10, stime: 5, startTime: 777,
            ioContent: "read_bytes: 123\nwrite_bytes: 456\n");

        var ioPath = Path.Combine(procRoot, "42", "io");
        var powercapRoot = Path.Combine(fixture.Root, "powercap");
        var pkgDir = Path.Combine(powercapRoot, "intel-rapl:0");
        Directory.CreateDirectory(pkgDir);
        WriteRaplDomain(pkgDir, "package-0", energyUj: 1_000_000, maxRangeUj: 100_000_000);
        var energyPath = Path.Combine(pkgDir, "energy_uj");

        File.SetUnixFileMode(ioPath, UnixFileMode.None);
        File.SetUnixFileMode(energyPath, UnixFileMode.None);
        try
        {
            var procSnapshot = new LinuxProcessActivityReader(procRoot, ticksPerSecond: 100.0).Read();
            Assert.True(procSnapshot.IsAvailable);
            var proc = Assert.Single(procSnapshot.Processes);
            Assert.Equal("restricted-proc", proc.ProcessName);
            Assert.Null(proc.IoReadBytes);
            Assert.Null(proc.IoWriteBytes);

            var raplSnapshot = new LinuxRaplReader(powercapRoot).Read();
            Assert.False(raplSnapshot.Available);
        }
        finally
        {
            File.SetUnixFileMode(ioPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.SetUnixFileMode(energyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private static SampleRecord BatterySample(DateTimeOffset timestamp, long dischargeMw, double? raplCpuWatts) => new()
    {
        Timestamp = timestamp,
        PowerState = "Battery",
        IsDischarging = true,
        DischargeMw = dischargeMw,
        RaplCpuWatts = raplCpuWatts
    };

    private static SystemProcessActivitySnapshot Activity(
        DateTimeOffset timestamp,
        double activeCpu,
        params ProcessActivitySample[] processes) => new()
        {
            Timestamp = timestamp,
            SystemActiveCpuSeconds = activeCpu,
            SystemTotalCpuSeconds = activeCpu * 2.0,
            IsAvailable = true,
            Processes = processes
        };

    private static ProcessActivitySample Proc(
        int pid,
        long startTicks,
        string name,
        double cpuSeconds,
        long? ioRead = null,
        long? ioWrite = null) => new()
        {
            ProcessId = pid,
            StartTimeTicks = startTicks,
            ProcessName = name,
            CpuSeconds = cpuSeconds,
            IoReadBytes = ioRead,
            IoWriteBytes = ioWrite
        };

    private static void WriteProcPid(
        string procRoot,
        int pid,
        string comm,
        ulong utime,
        ulong stime,
        long startTime,
        string? ioContent,
        string? commFallback = null)
    {
        var pidDir = Path.Combine(procRoot, pid.ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(pidDir);

        // Fields after ')': 0:state 1:ppid 2:pgrp 3:session 4:tty 5:tpgid 6:flags 7:minflt 8:cminflt
        // 9:majflt 10:cmajflt 11:utime 12:stime 13:cutime 14:cstime 15:priority 16:nice 17:threads
        // 18:itrealvalue 19:starttime 20:vsize
        var statLine = string.Create(
            CultureInfo.InvariantCulture,
            $"{pid} ({comm}) S 1 1 1 0 -1 0 0 0 0 0 {utime} {stime} 0 0 20 0 1 0 {startTime} 1024\n");
        File.WriteAllText(Path.Combine(pidDir, "stat"), statLine);

        if (commFallback is not null)
        {
            File.WriteAllText(Path.Combine(pidDir, "comm"), commFallback);
        }

        if (ioContent is not null)
        {
            File.WriteAllText(Path.Combine(pidDir, "io"), ioContent);
        }
    }

    private static void WriteRaplDomain(string dir, string name, ulong energyUj, ulong? maxRangeUj)
    {
        File.WriteAllText(Path.Combine(dir, "name"), name + "\n");
        File.WriteAllText(Path.Combine(dir, "energy_uj"), energyUj.ToString(CultureInfo.InvariantCulture) + "\n");
        if (maxRangeUj.HasValue)
        {
            File.WriteAllText(
                Path.Combine(dir, "max_energy_range_uj"),
                maxRangeUj.Value.ToString(CultureInfo.InvariantCulture) + "\n");
        }
    }

    private sealed class AppEnergyFakeSensorProvider(
        BatterySnapshot[] batteries,
        RaplSnapshot[] rapls,
        SystemProcessActivitySnapshot[] activities) : IPlatformSensorProvider
    {
        private int _batteryIndex;
        private int _raplIndex;
        private int _activityIndex;

        public BatterySnapshot ReadBattery() => batteries[Math.Min(_batteryIndex++, batteries.Length - 1)];
        public IReadOnlyList<BatteryDeviceSnapshot> ReadBatteryDevices() => Array.Empty<BatteryDeviceSnapshot>();
        public RaplSnapshot ReadRapl() => rapls[Math.Min(_raplIndex++, rapls.Length - 1)];
        public IReadOnlyDictionary<string, double> ReadRawEnergyMilliwatts() => new Dictionary<string, double>();
        public int? ReadBrightness(bool force = false) => null;
        public string? ReadForegroundProcess() => null;
        public SystemProcessActivitySnapshot ReadProcessActivity() => activities[Math.Min(_activityIndex++, activities.Length - 1)];
        public string GapSessionType => "SleepGap";
        public bool ShouldTrackSessions(BatterySnapshot battery) => PlatformSensorFactory.LinuxShouldTrackSessions(battery);
        public void Dispose() { }
    }

    private sealed class TempFixture : IDisposable
    {
        public TempFixture()
        {
            Root = Path.Combine(Path.GetTempPath(), $"wattledger-appenergy-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
            DatabasePath = Path.Combine(Root, "ledger.db");
        }

        public string Root { get; }
        public string DatabasePath { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }
}

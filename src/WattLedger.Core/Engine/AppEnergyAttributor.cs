using WattLedger.Core.Models;

namespace WattLedger.Core.Engine;

/// <summary>
/// Estimates per-app energy over a single sampling interval by apportioning an
/// explicitly identified energy pool (CPU RAPL or battery discharge) by per-process
/// CPU time, conserving total interval energy via an explicit unattributed bucket.
/// </summary>
public static class AppEnergyAttributor
{
    public const int MaxAppsPerInterval = 32;
    public const double MinCpuDeltaSeconds = 0.001;

    public static IReadOnlyList<AppEnergyRecord> AttributeInterval(
        SampleRecord prevSample,
        SystemProcessActivitySnapshot prevActivity,
        SampleRecord currSample,
        SystemProcessActivitySnapshot currActivity)
    {
        if (!prevActivity.IsAvailable || !currActivity.IsAvailable)
        {
            return Array.Empty<AppEnergyRecord>();
        }

        var dt = currSample.Timestamp - prevSample.Timestamp;
        if (dt <= TimeSpan.Zero || dt > SessionTracker.GapThreshold)
        {
            return Array.Empty<AppEnergyRecord>();
        }

        if (string.Equals(prevSample.PowerState, "Unknown", StringComparison.Ordinal) ||
            string.Equals(currSample.PowerState, "Unknown", StringComparison.Ordinal))
        {
            return Array.Empty<AppEnergyRecord>();
        }

        var prevByKey = new Dictionary<(int Pid, long StartTimeTicks), ProcessActivitySample>(prevActivity.Processes.Count);
        foreach (var proc in prevActivity.Processes)
        {
            prevByKey[(proc.ProcessId, proc.StartTimeTicks)] = proc;
        }

        var aggregates = new Dictionary<string, AppDeltaAccumulator>(StringComparer.OrdinalIgnoreCase);
        var observedCpuSum = 0.0;

        foreach (var currProc in currActivity.Processes)
        {
            if (!prevByKey.TryGetValue((currProc.ProcessId, currProc.StartTimeTicks), out var prevProc))
            {
                continue;
            }

            var cpuDelta = currProc.CpuSeconds - prevProc.CpuSeconds;
            if (cpuDelta < 0 || !double.IsFinite(cpuDelta))
            {
                continue;
            }

            var appName = NormalizeAppName(currProc.ProcessName);
            if (string.IsNullOrEmpty(appName))
            {
                continue;
            }

            long? ioReadDelta = null;
            if (prevProc.IoReadBytes.HasValue && currProc.IoReadBytes.HasValue)
            {
                var diff = currProc.IoReadBytes.Value - prevProc.IoReadBytes.Value;
                if (diff >= 0)
                {
                    ioReadDelta = diff;
                }
            }

            long? ioWriteDelta = null;
            if (prevProc.IoWriteBytes.HasValue && currProc.IoWriteBytes.HasValue)
            {
                var diff = currProc.IoWriteBytes.Value - prevProc.IoWriteBytes.Value;
                if (diff >= 0)
                {
                    ioWriteDelta = diff;
                }
            }

            if (!aggregates.TryGetValue(appName, out var accumulator))
            {
                accumulator = new AppDeltaAccumulator(appName, cpuDelta);
                aggregates[appName] = accumulator;
            }
            else if (cpuDelta > accumulator.HighestInstanceCpuDelta)
            {
                accumulator.CanonicalName = appName;
                accumulator.HighestInstanceCpuDelta = cpuDelta;
            }

            accumulator.CpuSeconds += cpuDelta;
            if (ioReadDelta.HasValue)
            {
                accumulator.IoReadBytes = (accumulator.IoReadBytes ?? 0) + ioReadDelta.Value;
            }

            if (ioWriteDelta.HasValue)
            {
                accumulator.IoWriteBytes = (accumulator.IoWriteBytes ?? 0) + ioWriteDelta.Value;
            }

            observedCpuSum += cpuDelta;
        }

        var sysActiveDelta = Math.Max(0.0, currActivity.SystemActiveCpuSeconds - prevActivity.SystemActiveCpuSeconds);
        var denomCpu = Math.Max(sysActiveDelta, observedCpuSum);

        // Match SessionTracker transition convention: the interval belongs to the state in effect at its start.
        var powerState = prevSample.PowerState;
        var isBattery = string.Equals(powerState, "Battery", StringComparison.Ordinal);

        var raplCpuWh = prevSample.RaplCpuWatts.HasValue || currSample.RaplCpuWatts.HasValue
            ? Math.Max(0.0, EnergyIntegrator.IntegrateWh(prevSample.RaplCpuWatts, currSample.RaplCpuWatts, dt))
            : 0.0;

        var batteryWh = 0.0;
        if (isBattery)
        {
            batteryWh = Math.Max(0.0, EnergyIntegrator.IntegrateWh(prevSample.NetDischargeWatts, currSample.NetDischargeWatts, dt));
            if (batteryWh <= 0.0001)
            {
                batteryWh = Math.Max(0.0, EnergyIntegrator.CapacityDeltaWh(prevSample.RemainingMwh, currSample.RemainingMwh));
            }
        }

        string basis;
        double poolWh;
        double totalWh;
        if (isBattery)
        {
            if (raplCpuWh > 0)
            {
                basis = AppEnergyBasis.RaplCpu;
                poolWh = batteryWh > 0 ? Math.Min(raplCpuWh, batteryWh) : raplCpuWh;
                totalWh = Math.Max(batteryWh, poolWh);
            }
            else if (batteryWh > 0)
            {
                basis = AppEnergyBasis.BatteryCpuShare;
                poolWh = batteryWh;
                totalWh = batteryWh;
            }
            else
            {
                basis = AppEnergyBasis.CpuActivityOnly;
                poolWh = 0.0;
                totalWh = 0.0;
            }
        }
        else
        {
            if (raplCpuWh > 0)
            {
                basis = AppEnergyBasis.RaplCpu;
                poolWh = raplCpuWh;
                totalWh = raplCpuWh;
            }
            else
            {
                basis = AppEnergyBasis.CpuActivityOnly;
                poolWh = 0.0;
                totalWh = 0.0;
            }
        }

        var keptApps = aggregates.Values
            .Where(a => a.CpuSeconds >= MinCpuDeltaSeconds)
            .OrderByDescending(a => a.CpuSeconds)
            .ThenBy(a => a.CanonicalName, StringComparer.OrdinalIgnoreCase)
            .Take(MaxAppsPerInterval)
            .ToArray();

        var records = new List<AppEnergyRecord>(keptApps.Length + 1);
        var sumAppWh = 0.0;
        var sumKeptAppCpu = 0.0;

        foreach (var app in keptApps)
        {
            var estimatedWh = denomCpu > 0 ? poolWh * (app.CpuSeconds / denomCpu) : 0.0;
            sumAppWh += estimatedWh;
            sumKeptAppCpu += app.CpuSeconds;

            records.Add(new AppEnergyRecord
            {
                Start = prevSample.Timestamp,
                End = currSample.Timestamp,
                PowerState = powerState,
                AppName = app.CanonicalName,
                CpuSeconds = app.CpuSeconds,
                IoReadBytes = app.IoReadBytes,
                IoWriteBytes = app.IoWriteBytes,
                EstimatedWh = estimatedWh,
                PoolWh = poolWh,
                TotalWh = totalWh,
                Basis = basis,
                IsUnattributed = false
            });
        }

        var unattributedWh = Math.Max(0.0, totalWh - sumAppWh);
        var unattributedCpu = Math.Max(0.0, denomCpu - sumKeptAppCpu);

        if (totalWh == 0 && keptApps.Length == 0 && unattributedCpu == 0)
        {
            return Array.Empty<AppEnergyRecord>();
        }

        if (unattributedWh > 0 || unattributedCpu > 0)
        {
            records.Add(new AppEnergyRecord
            {
                Start = prevSample.Timestamp,
                End = currSample.Timestamp,
                PowerState = powerState,
                AppName = AppEnergyReport.UnattributedAppKey,
                CpuSeconds = unattributedCpu,
                IoReadBytes = null,
                IoWriteBytes = null,
                EstimatedWh = unattributedWh,
                PoolWh = poolWh,
                TotalWh = totalWh,
                Basis = basis,
                IsUnattributed = true
            });
        }

        return records;
    }

    private static string NormalizeAppName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? string.Empty : name.Trim();

    private sealed class AppDeltaAccumulator
    {
        public AppDeltaAccumulator(string canonicalName, double initialCpuDelta)
        {
            CanonicalName = canonicalName;
            HighestInstanceCpuDelta = initialCpuDelta;
        }

        public string CanonicalName { get; set; }
        public double HighestInstanceCpuDelta { get; set; }
        public double CpuSeconds { get; set; }
        public long? IoReadBytes { get; set; }
        public long? IoWriteBytes { get; set; }
    }
}

public sealed class AppEnergyTracker
{
    private SampleRecord? _lastSample;
    private SystemProcessActivitySnapshot? _lastActivity;

    public IReadOnlyList<AppEnergyRecord> Add(SampleRecord sample, SystemProcessActivitySnapshot activity)
    {
        if (!activity.IsAvailable || string.Equals(sample.PowerState, "Unknown", StringComparison.Ordinal))
        {
            Reset();
            return Array.Empty<AppEnergyRecord>();
        }

        IReadOnlyList<AppEnergyRecord> records = Array.Empty<AppEnergyRecord>();
        if (_lastSample is not null && _lastActivity is not null)
        {
            records = AppEnergyAttributor.AttributeInterval(_lastSample, _lastActivity, sample, activity);
        }

        _lastSample = sample;
        _lastActivity = activity;
        return records;
    }

    public void Reset()
    {
        _lastSample = null;
        _lastActivity = null;
    }
}

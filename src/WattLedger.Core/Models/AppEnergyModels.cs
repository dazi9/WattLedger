namespace WattLedger.Core.Models;

public static class AppEnergyBasis
{
    public const string RaplCpu = "rapl_cpu";
    public const string BatteryCpuShare = "battery_cpu_share";
    public const string CpuActivityOnly = "cpu_activity_only";
    public const string Mixed = "mixed";
    public const string None = "none";
}

public sealed record AppEnergyRecord
{
    public long Id { get; init; }
    public DateTimeOffset Start { get; init; }
    public DateTimeOffset End { get; init; }
    public string PowerState { get; init; } = "Battery";
    public string AppName { get; init; } = string.Empty;
    public double CpuSeconds { get; init; }
    public long? IoReadBytes { get; init; }
    public long? IoWriteBytes { get; init; }
    public double EstimatedWh { get; init; }
    public double PoolWh { get; init; }
    public double TotalWh { get; init; }
    public string Basis { get; init; } = AppEnergyBasis.None;
    public bool IsUnattributed { get; init; }
}

public sealed record AppEnergySummary
{
    public string AppName { get; init; } = string.Empty;
    public double EstimatedWh { get; init; }
    public double AverageWatts { get; init; }
    public double SharePercent { get; init; }
    public double CpuSeconds { get; init; }
    public double CpuSharePercent { get; init; }
    public long? IoReadBytes { get; init; }
    public long? IoWriteBytes { get; init; }
    public int SampleCount { get; init; }
    public string Basis { get; init; } = AppEnergyBasis.None;
    public bool IsUnattributed { get; init; }
}

public sealed record AppEnergyReport
{
    public const string UnattributedAppKey = "__unattributed__";

    public IReadOnlyList<AppEnergySummary> Apps { get; init; } = Array.Empty<AppEnergySummary>();
    public double TotalEstimatedWh { get; init; }
    public double AttributedWh { get; init; }
    public double UnattributedWh { get; init; }
    public double UnattributedCpuSeconds { get; init; }
    public double TotalCpuSeconds { get; init; }
    public double DurationSeconds { get; init; }
    public string Basis { get; init; } = AppEnergyBasis.None;
    public bool BatteryOnly { get; init; } = true;
    public bool IncludesAcActivityFallback { get; init; }
    public bool HasData => Apps.Count > 0 || UnattributedWh > 0 || TotalCpuSeconds > 0;
    public double UnattributedSharePercent =>
        TotalEstimatedWh > 0 ? Math.Clamp(UnattributedWh / TotalEstimatedWh * 100.0, 0.0, 100.0) : 0.0;

    public static AppEnergyReport Empty => new();
}

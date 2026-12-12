using System.Globalization;
using WattLedger.Core.Models;

namespace WattLedger.Desktop;

public sealed record AppEnergyRowView(
    string AppName,
    string EnergyText,
    string ShareText,
    string CpuTimeText,
    string AverageWattsText,
    bool IsUnattributed);

public static class AppEnergyFormatter
{
    public static IReadOnlyList<AppEnergyRowView> BuildRows(
        AppEnergyReport report,
        int maxApps = 30,
        Func<string, string>? translate = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentOutOfRangeException.ThrowIfNegative(maxApps);

        var get = translate ?? AppText.Get;
        var hasEnergy = HasEstimatedEnergy(report);

        var attributedApps = new List<AppEnergySummary>();
        AppEnergySummary? unattributedSummary = null;
        foreach (var app in report.Apps)
        {
            if (app.IsUnattributed || string.Equals(app.AppName, AppEnergyReport.UnattributedAppKey, StringComparison.Ordinal))
            {
                unattributedSummary ??= app;
                continue;
            }

            attributedApps.Add(app);
        }

        var count = Math.Min(attributedApps.Count, maxApps);
        var rows = new List<AppEnergyRowView>(count + 1);
        for (var i = 0; i < count; i++)
        {
            var app = attributedApps[i];
            rows.Add(new AppEnergyRowView(
                AppName: app.AppName,
                EnergyText: hasEnergy
                    ? string.Create(CultureInfo.InvariantCulture, $"{app.EstimatedWh:0.00} Wh")
                    : "—",
                ShareText: hasEnergy
                    ? string.Create(CultureInfo.InvariantCulture, $"{app.SharePercent:0.0}%")
                    : string.Create(CultureInfo.InvariantCulture, $"{app.CpuSharePercent:0.0}% CPU"),
                CpuTimeText: FormatCpuDuration(app.CpuSeconds),
                AverageWattsText: hasEnergy && report.DurationSeconds > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"{app.AverageWatts:0.00} W")
                    : "—",
                IsUnattributed: false));
        }

        var unattributedWh = report.UnattributedWh > 0
            ? report.UnattributedWh
            : (unattributedSummary?.EstimatedWh ?? 0.0);
        var unattributedCpuSeconds = report.UnattributedCpuSeconds > 0
            ? report.UnattributedCpuSeconds
            : (unattributedSummary?.CpuSeconds ?? 0.0);

        if (unattributedWh > 0 || unattributedCpuSeconds > 0)
        {
            var unattributedShare = hasEnergy
                ? (report.UnattributedSharePercent > 0
                    ? report.UnattributedSharePercent
                    : Math.Clamp(unattributedWh / report.TotalEstimatedWh * 100.0, 0.0, 100.0))
                : (report.TotalCpuSeconds > 0
                    ? Math.Clamp(unattributedCpuSeconds / report.TotalCpuSeconds * 100.0, 0.0, 100.0)
                    : (unattributedSummary?.CpuSharePercent ?? 0.0));

            var unattributedAverageWatts = hasEnergy && report.DurationSeconds > 0
                ? unattributedWh / (report.DurationSeconds / 3600.0)
                : 0.0;

            rows.Add(new AppEnergyRowView(
                AppName: get("Unattributed / platform"),
                EnergyText: hasEnergy
                    ? string.Create(CultureInfo.InvariantCulture, $"{unattributedWh:0.00} Wh")
                    : "—",
                ShareText: hasEnergy
                    ? string.Create(CultureInfo.InvariantCulture, $"{unattributedShare:0.0}%")
                    : string.Create(CultureInfo.InvariantCulture, $"{unattributedShare:0.0}% CPU"),
                CpuTimeText: FormatCpuDuration(unattributedCpuSeconds),
                AverageWattsText: hasEnergy && report.DurationSeconds > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"{unattributedAverageWatts:0.00} W")
                    : "—",
                IsUnattributed: true));
        }

        return rows;
    }

    public static string FormatCpuDuration(double seconds)
    {
        if (seconds <= 0 || double.IsNaN(seconds) || double.IsInfinity(seconds))
        {
            return "—";
        }

        if (seconds < 1.0)
        {
            return "<1s";
        }

        if (seconds < 60.0)
        {
            var rounded = Math.Round(seconds, 1, MidpointRounding.AwayFromZero);
            if (rounded < 60.0)
            {
                return string.Create(CultureInfo.InvariantCulture, $"{rounded:0.0}s");
            }

            seconds = 60.0;
        }

        var span = TimeSpan.FromSeconds(seconds);
        return span.TotalHours >= 1.0
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalHours}h {span.Minutes}m")
            : string.Create(CultureInfo.InvariantCulture, $"{span.Minutes}m {span.Seconds}s");
    }

    public static string FormatBasisCaption(AppEnergyReport report, Func<string, string>? translate = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        var get = translate ?? AppText.Get;

        if (!HasAnyData(report) || string.Equals(report.Basis, AppEnergyBasis.None, StringComparison.Ordinal))
        {
            return get("No per-app activity recorded today yet. Leave WattLedger sampling to collect estimates.");
        }

        if (string.Equals(report.Basis, AppEnergyBasis.RaplCpu, StringComparison.Ordinal))
        {
            var caption = get("Estimated from CPU package (RAPL PP0) energy by CPU time; display, GPU, DRAM, and platform power remain in Unattributed.");
            return report.IncludesAcActivityFallback
                ? $"{caption} {get("No battery discharge today yet; showing AC CPU package estimates.")}"
                : caption;
        }

        if (string.Equals(report.Basis, AppEnergyBasis.BatteryCpuShare, StringComparison.Ordinal))
        {
            return get("Estimated share of battery discharge by active CPU time (RAPL unavailable); kernel and short-lived processes remain in Unattributed.");
        }

        if (string.Equals(report.Basis, AppEnergyBasis.CpuActivityOnly, StringComparison.Ordinal))
        {
            return get("No battery discharge or RAPL power yet; showing measured CPU activity on AC only (watt-hours unavailable).");
        }

        if (string.Equals(report.Basis, AppEnergyBasis.Mixed, StringComparison.Ordinal))
        {
            return get("Estimated from mixed RAPL CPU and battery CPU-share intervals; platform overhead remains in Unattributed.");
        }

        return report.TotalEstimatedWh > 0
            ? get("Estimated from mixed RAPL CPU and battery CPU-share intervals; platform overhead remains in Unattributed.")
            : get("No battery discharge or RAPL power yet; showing measured CPU activity on AC only (watt-hours unavailable).");
    }

    public static string FormatCountBadge(AppEnergyReport report, Func<string, string>? translate = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        var get = translate ?? AppText.Get;

        if (!HasAnyData(report))
        {
            return get("No app data yet");
        }

        var attributedCount = 0;
        foreach (var app in report.Apps)
        {
            if (!app.IsUnattributed && !string.Equals(app.AppName, AppEnergyReport.UnattributedAppKey, StringComparison.Ordinal))
            {
                attributedCount++;
            }
        }

        if (attributedCount == 0)
        {
            return HasEstimatedEnergy(report)
                ? get("Platform only · estimated")
                : get("Platform only · CPU activity");
        }

        if (!HasEstimatedEnergy(report))
        {
            var cpuTemplate = attributedCount == 1
                ? "{0} app · CPU activity"
                : "{0} apps · CPU activity";
            return string.Format(CultureInfo.InvariantCulture, get(cpuTemplate), attributedCount);
        }

        var template = attributedCount == 1
            ? "{0} app · estimated"
            : "{0} apps · estimated";
        return string.Format(CultureInfo.InvariantCulture, get(template), attributedCount);
    }

    private static bool HasAnyData(AppEnergyReport report) =>
        report.HasData || report.Apps.Count > 0 || report.UnattributedWh > 0 || report.UnattributedCpuSeconds > 0;

    private static bool HasEstimatedEnergy(AppEnergyReport report) =>
        !string.Equals(report.Basis, AppEnergyBasis.CpuActivityOnly, StringComparison.Ordinal)
        && report.TotalEstimatedWh > 0;
}

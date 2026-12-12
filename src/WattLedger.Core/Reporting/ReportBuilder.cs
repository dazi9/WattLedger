using System.Globalization;
using System.Text;
using System.Text.Json;
using WattLedger.Core.Models;
using WattLedger.Core.Storage;
using WattLedger.Core.Time;

namespace WattLedger.Core.Reporting;

public sealed record DayReport
{
    public DateOnly Date { get; init; }
    public IReadOnlyList<SessionRecord> Sessions { get; init; } = Array.Empty<SessionRecord>();
    public double DischargeWh { get; init; }
    public double ChargeWh { get; init; }
    public double ActiveSeconds { get; init; }
    public double StandbySeconds { get; init; }
    public double AcSeconds { get; init; }
    public double AverageActiveWatts { get; init; }
    public double AverageStandbyWatts { get; init; }
    public bool StandbyEnergyIncomplete { get; init; }
    public HealthRecord? Health { get; init; }
    public BatterySnapshot? Battery { get; init; }
    public AppEnergyReport AppEnergy { get; init; } = AppEnergyReport.Empty;
}

public static class ReportBuilder
{
    public static DayReport BuildDay(LedgerDatabase database, DateOnly date)
    {
        var (start, end) = LocalDay.Range(date);

        // GetSessions returns every session overlapping the day. Clip each one to the local
        // calendar day so a session crossing midnight is split and never counted twice.
        var sessions = database.GetSessions(start, end)
            .Select(session => SessionSlicer.Clip(session, start, end))
            .Where(session => session is { DurationSeconds: > 0 })
            .Select(session => session!)
            .ToArray();
        var activeSessions = sessions.Where(s => s.Type == "Battery").ToArray();
        var standbySessions = sessions.Where(s => s.Type is "ModernStandby" or "SleepGap").ToArray();
        var standbyEnergyIncomplete = standbySessions.Any(s =>
            s.Note?.Contains("battery energy unavailable", StringComparison.OrdinalIgnoreCase) == true);
        var acSessions = sessions.Where(s => s.Type is "AC" or "Charging").ToArray();

        var activeWh = activeSessions.Sum(s => Math.Max(0, s.EnergyWh));
        var standbyWh = standbySessions.Sum(s => Math.Max(0, s.EnergyWh));
        var chargeWh = sessions.Sum(s => Math.Max(0, -s.EnergyWh));
        var activeSeconds = activeSessions.Sum(s => s.DurationSeconds);
        var standbySeconds = standbySessions.Sum(s => s.DurationSeconds);
        var acSeconds = acSessions.Sum(s => s.DurationSeconds);

        var latest = database.GetLatestSample(start, end.AddTicks(-1));

        return new DayReport
        {
            Date = date,
            Sessions = sessions,
            DischargeWh = activeWh + standbyWh,
            ChargeWh = chargeWh,
            ActiveSeconds = activeSeconds,
            StandbySeconds = standbySeconds,
            AcSeconds = acSeconds,
            AverageActiveWatts = activeSeconds > 0 ? activeWh / (activeSeconds / 3600.0) : 0,
            AverageStandbyWatts = standbySeconds > 0 ? standbyWh / (standbySeconds / 3600.0) : 0,
            StandbyEnergyIncomplete = standbyEnergyIncomplete,
            Health = database.GetLatestHealth(),
            Battery = latest is null
                ? null
                : new BatterySnapshot
                {
                    Timestamp = latest.Timestamp,
                    Percent = latest.BatteryPercent,
                    RemainingCapacityMwh = latest.RemainingMwh,
                    FullChargeCapacityMwh = latest.FullChargeMwh,
                    DesignCapacityMwh = latest.DesignMwh,
                    CycleCount = latest.CycleCount,
                    DeviceName = latest.DeviceName,
                    IsAcOnline = latest.IsAcOnline,
                    IsCharging = latest.IsCharging,
                    IsDischarging = latest.IsDischarging
                },
            AppEnergy = database.GetAppEnergyReport(start, end, batteryOnly: true)
        };
    }

    public static void ExportCsv(IEnumerable<SampleRecord> samples, string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        writer.WriteLine("timestamp_local,timestamp_utc,power_state,battery_percent,remaining_mwh,full_charge_mwh,voltage_mv,discharge_mw,charge_mw,ac_online,charging,discharging,rapl_pkg_w,rapl_cpu_w,rapl_gpu_w,rapl_dram_w,brightness_pct,foreground_process,cycle_count,device_name");
        foreach (var sample in samples)
        {
            writer.WriteLine(string.Join(",",
                Csv(sample.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
                Csv(sample.Timestamp.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)),
                Csv(sample.PowerState),
                Csv(sample.BatteryPercent),
                Csv(sample.RemainingMwh),
                Csv(sample.FullChargeMwh),
                Csv(sample.VoltageMv),
                Csv(sample.DischargeMw),
                Csv(sample.ChargeMw),
                Csv(sample.IsAcOnline),
                Csv(sample.IsCharging),
                Csv(sample.IsDischarging),
                Csv(sample.RaplPackageWatts),
                Csv(sample.RaplCpuWatts),
                Csv(sample.RaplGpuWatts),
                Csv(sample.RaplDramWatts),
                Csv(sample.BrightnessPercent),
                Csv(sample.ForegroundProcess),
                Csv(sample.CycleCount),
                Csv(sample.DeviceName)));
        }
    }

    public static void ExportAppEnergyCsv(AppEnergyReport report, string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        writer.WriteLine("app_name,estimated_wh,share_pct,avg_watts,cpu_seconds,cpu_share_pct,io_read_bytes,io_write_bytes,samples,basis,is_unattributed");

        foreach (var app in report.Apps)
        {
            writer.WriteLine(string.Join(",",
                Csv(app.AppName),
                CsvWh(app.EstimatedWh),
                Csv(app.SharePercent),
                Csv(app.AverageWatts),
                Csv(app.CpuSeconds),
                Csv(app.CpuSharePercent),
                Csv(app.IoReadBytes),
                Csv(app.IoWriteBytes),
                Csv(app.SampleCount),
                Csv(app.Basis),
                Csv(app.IsUnattributed)));
        }

        if (report.UnattributedWh > 0 || report.UnattributedCpuSeconds > 0)
        {
            var durationHours = report.DurationSeconds / 3600.0;
            var unattributedWatts = durationHours > 0 ? report.UnattributedWh / durationHours : 0.0;
            var unattributedCpuShare = report.TotalCpuSeconds > 0
                ? report.UnattributedCpuSeconds / report.TotalCpuSeconds * 100.0
                : 0.0;

            writer.WriteLine(string.Join(",",
                Csv(AppEnergyReport.UnattributedAppKey),
                CsvWh(report.UnattributedWh),
                Csv(report.UnattributedSharePercent),
                Csv(unattributedWatts),
                Csv(report.UnattributedCpuSeconds),
                Csv(unattributedCpuShare),
                Csv((long?)null),
                Csv((long?)null),
                Csv(0),
                Csv(report.Basis),
                Csv(true)));
        }
    }

    public static void ExportJson(DayReport report, string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            WriteIndented = true
        });
        File.WriteAllText(path, json, new UTF8Encoding(false));
    }

    public static void ExportMarkdown(DayReport report, string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var builder = new StringBuilder();
        builder.AppendLine($"# WattLedger — {report.Date:yyyy-MM-dd}");
        builder.AppendLine();
        builder.AppendLine($"- Battery energy used{(report.StandbyEnergyIncomplete ? " (partial; sleep energy unavailable for some gaps)" : "")}: **{report.DischargeWh:0.00} Wh**");
        builder.AppendLine($"- Battery energy charged: **{report.ChargeWh:0.00} Wh**");
        builder.AppendLine($"- Active on battery: **{FormatDuration(report.ActiveSeconds)}**");
        builder.AppendLine($"- Sleep / standby: **{FormatDuration(report.StandbySeconds)}**");
        builder.AppendLine($"- Average active power: **{report.AverageActiveWatts:0.0} W**");
        builder.AppendLine($"- Average standby power: **{(report.StandbyEnergyIncomplete ? "incomplete; some gap energy unavailable" : $"{report.AverageStandbyWatts:0.0} W")}**");
        if (report.Health?.HealthPercent is { } health)
        {
            builder.AppendLine($"- Battery health: **{health:0.0}%**");
        }

        builder.AppendLine();
        builder.AppendLine("| Start | End | State | Duration | Battery | Energy | Avg W | Note |");
        builder.AppendLine("|---|---|---|---|---:|---:|---:|---|");
        foreach (var session in report.Sessions)
        {
            builder.AppendLine(
                $"| {session.Start.ToLocalTime():HH:mm:ss} | {session.End.ToLocalTime():HH:mm:ss} | {StateLabel(session.Type)} | {FormatDuration(session.DurationSeconds)} | {FormatPercent(session.StartPercent)} → {FormatPercent(session.EndPercent)} | {session.EnergyWh:0.00} Wh | {session.AverageWatts:0.0} W | {session.Note?.Replace("|", "\\|") ?? ""} |");
        }

        if (report.AppEnergy.HasData)
        {
            var appEnergy = report.AppEnergy;
            var durationHours = appEnergy.DurationSeconds / 3600.0;
            var unattributedWatts = durationHours > 0 ? appEnergy.UnattributedWh / durationHours : 0.0;

            builder.AppendLine();
            builder.AppendLine("## Estimated per-app energy");
            builder.AppendLine();
            builder.AppendLine(FormatAppEnergyBasisNote(appEnergy));
            builder.AppendLine();
            builder.AppendLine("| App | Est. energy | Share | CPU time | Est. avg W |");
            builder.AppendLine("|---|---:|---:|---:|---:|");
            foreach (var app in appEnergy.Apps)
            {
                var safeName = app.AppName.Replace("|", "\\|", StringComparison.Ordinal);
                builder.AppendLine(
                    $"| {safeName} | {app.EstimatedWh.ToString("0.00", CultureInfo.InvariantCulture)} Wh | {app.SharePercent.ToString("0.0", CultureInfo.InvariantCulture)}% | {FormatCpuDuration(app.CpuSeconds)} | {app.AverageWatts.ToString("0.00", CultureInfo.InvariantCulture)} W |");
            }

            builder.AppendLine(
                $"| Unattributed / platform | {appEnergy.UnattributedWh.ToString("0.00", CultureInfo.InvariantCulture)} Wh | {appEnergy.UnattributedSharePercent.ToString("0.0", CultureInfo.InvariantCulture)}% | {FormatCpuDuration(appEnergy.UnattributedCpuSeconds)} | {unattributedWatts.ToString("0.00", CultureInfo.InvariantCulture)} W |");
        }

        builder.AppendLine();
        builder.AppendLine("_Energy is integrated from the battery's discharge rate and calibrated against its remaining-capacity counter. Sleep-gap energy is estimated from capacity changes when available; rows without a capacity delta are marked as unavailable._");

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(false));
    }

    public static string FormatDuration(double seconds)
    {
        var value = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return value.TotalHours >= 1
            ? $"{(int)value.TotalHours}h {value.Minutes}m"
            : $"{value.Minutes}m {value.Seconds}s";
    }

    public static string StateLabel(string type) => type switch
    {
        "Battery" => "Battery · 清醒",
        "ModernStandby" => "Modern Standby · 待机",
        "SleepGap" => "Sleep gap",
        "AC" => "AC · 插电",
        "Charging" => "Charging · 充电",
        _ => type
    };

    private static string FormatPercent(int? value) => value is null ? "?" : $"{value}%";

    private static string FormatCpuDuration(double seconds)
    {
        var clamped = Math.Max(0.0, seconds);
        return clamped >= 60.0
            ? FormatDuration(clamped)
            : $"{clamped.ToString("0.0", CultureInfo.InvariantCulture)}s";
    }

    private static string FormatAppEnergyBasisNote(AppEnergyReport appEnergy)
    {
        var basisDescription = appEnergy.Basis switch
        {
            AppEnergyBasis.RaplCpu => "CPU RAPL energy apportioned by per-process CPU time (`rapl_cpu`)",
            AppEnergyBasis.BatteryCpuShare => "battery discharge energy apportioned by per-process CPU time (`battery_cpu_share`)",
            AppEnergyBasis.CpuActivityOnly => "per-process CPU activity only — no energy pool available (`cpu_activity_only`)",
            AppEnergyBasis.Mixed => "mixed intervals combining RAPL CPU, battery CPU share, and/or CPU activity (`mixed`)",
            _ => "per-process CPU activity (`none`)"
        };

        var scopeNote = appEnergy.IncludesAcActivityFallback
            ? " No battery intervals were recorded; showing AC/charging activity fallback."
            : appEnergy.BatteryOnly
                ? " Scope: battery intervals only."
                : " Scope: all power states.";

        return $"_Estimated attribution basis: {basisDescription}.{scopeNote} Per-app figures are estimates, not direct hardware measurements._";
    }

    private static string CsvWh(double value) =>
        value.ToString("0.######", CultureInfo.InvariantCulture);

    private static string Csv(object? value)
    {
        if (value is null)
        {
            return "";
        }

        var text = value switch
        {
            bool b => b ? "1" : "0",
            double d => d.ToString("0.###", CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? ""
        };

        return text.Contains('"') || text.Contains(',') || text.Contains('\n')
            ? $"\"{text.Replace("\"", "\"\"")}\""
            : text;
    }
}

using System.Globalization;
using System.Text;
using Spectre.Console;
using WattLedger.Core.Engine;
using WattLedger.Core.Models;
using WattLedger.Core.Reporting;
using WattLedger.Core.Time;

namespace WattLedger.Cli;

internal static class Program
{
    private static readonly object ConsoleGate = new();

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        if (args.Length > 0 && args[0] is "--help" or "-h" or "help")
        {
            PrintHelp();
            return 0;
        }

        var command = args.Length > 0 && !args[0].StartsWith('-')
            ? args[0].ToLowerInvariant()
            : "status";
        var optionStart = args.Length > 0 && !args[0].StartsWith('-') ? 1 : 0;
        var options = ParseOptions(args, optionStart);

        if (command is "help" or "-h" or "--help" || options.ContainsKey("help"))
        {
            PrintHelp();
            return 0;
        }

        try
        {
            string? databasePath = null;
            if (options.TryGetValue("db", out var db))
            {
                if (string.IsNullOrWhiteSpace(db))
                {
                    throw new ArgumentException("--db requires a file path");
                }

                databasePath = Path.GetFullPath(db);
            }

            using var service = new WattLedgerService(databasePath);
            if (command == "status")
            {
                return RunStatus(service);
            }

            service.Initialize();

            return command switch
            {
                "watch" => await RunWatchAsync(service),
                "today" => RunReport(service, DateOnly.FromDateTime(DateTime.Now)),
                "report" => RunReport(service, ParseDateOption(options)),
                "apps" => RunApps(service, options),
                "export" => RunExport(service, options),
                "diag" => RunDiagnostics(service),
                "init" => RunInit(service),
                _ => UnknownCommand(command)
            };
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }

    private static int RunStatus(WattLedgerService service)
    {
        var status = service.ReadStatus();
        var battery = status.Battery;

        AnsiConsole.Write(new Rule("[bold]WattLedger[/]").LeftJustified());
        AnsiConsole.MarkupLine($"[grey]Database:[/] {Markup.Escape(service.DatabasePath)}");
        AnsiConsole.WriteLine();

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("Metric");
        table.AddColumn("Value");
        table.AddRow("Battery", $"{FormatPercent(battery.Percent)}{(battery.PercentIsEstimated ? " (estimated)" : "")}  ({FormatEnergy(battery.RemainingCapacityMwh)} / {FormatEnergy(battery.FullChargeCapacityMwh)})");
        table.AddRow("State", battery.IsAcOnline
            ? (battery.IsCharging ? "AC · charging" : "AC · idle")
            : battery.IsCharging
                ? "Charging · AC state unknown"
                : battery.IsDischarging
                    ? "Battery · discharging"
                    : battery.BatteryCount > 0 || battery.Percent is not null
                        ? "Battery state unknown"
                        : "Battery unavailable");
        var discharge = battery.DischargeWatts
                        ?? (battery.IsDischarging ? status.RecentAverageWatts : null);
        var charge = battery.ChargeWatts
                     ?? (battery.IsCharging && status.RecentAverageWatts is < 0 ? -status.RecentAverageWatts : null);
        var estimated = (battery.IsDischarging && battery.DischargeWatts is null && discharge is not null) ||
                        (battery.IsCharging && battery.ChargeWatts is null && charge is not null);
        var powerText = battery.IsDischarging
            ? $"{FormatWatts(discharge)} out{(estimated ? " (estimated)" : "")}"
            : battery.IsCharging
                ? $"{FormatWatts(charge)} in{(estimated ? " (estimated)" : "")}"
                : "—";

        table.AddRow("Battery power", powerText);
        table.AddRow("Voltage", battery.VoltageMv is { } v ? $"{v / 1000.0:0.000} V" : "—");
        table.AddRow("Health", battery.HealthPercent is { } h ? $"{h:0.0}%" : "—");
        table.AddRow("Cycles", battery.CycleCount?.ToString(CultureInfo.InvariantCulture) ?? "—");
        table.AddRow("Device", battery.DeviceName ?? "—");
        table.AddRow("Brightness", status.BrightnessPercent is { } b ? $"{b}%" : "—");
        table.AddRow("Foreground", status.ForegroundProcess ?? "—");
        table.AddRow("RAPL package", status.Rapl.PackageWatts is { } p ? $"{p:0.00} W" : "unavailable");
        table.AddRow("RAPL CPU", status.Rapl.CpuWatts is { } c ? $"{c:0.00} W" : "—");
        table.AddRow("RAPL GPU", status.Rapl.GpuWatts is { } g ? $"{g:0.00} W" : "—");
        table.AddRow("RAPL DRAM", status.Rapl.DramWatts is { } d ? $"{d:0.00} W" : "—");
        table.AddRow("Recent average", status.RecentAverageWatts is { } avg ? $"{avg:0.0} W" : "—");
        table.AddRow("Estimated left (instant rate)", status.EstimatedRemainingHours is { } hours ? $"{hours:0.0} h" : "—");
        AnsiConsole.Write(table);

        return 0;
    }

    private static async Task<int> RunWatchAsync(WattLedgerService service)
    {
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cts.Cancel();
        };

        AnsiConsole.Write(new Rule("[bold]WattLedger watch[/]").LeftJustified());
        AnsiConsole.MarkupLine("[grey]Sampling every 5 s on battery / 30 s on AC. Press Ctrl+C to stop.[/]");
        AnsiConsole.MarkupLine("[grey]TIME      STATE     BAT   POWER    RAPL_PKG  PROCESS[/]");

        service.SampleRecorded += (_, sample) =>
        {
            lock (ConsoleGate)
            {
                var power = sample.NetDischargeWatts is { } watts
                    ? $"{watts,6:0.00} W"
                    : "     —";
                var rapl = sample.RaplPackageWatts is { } package
                    ? $"{package,6:0.00} W"
                    : "     —";
                var process = Truncate(sample.ForegroundProcess ?? "—", 28);
                Console.WriteLine(
                    $"{sample.Timestamp.ToLocalTime():HH:mm:ss}  {sample.PowerState,-8}  {FormatPercent(sample.BatteryPercent),4}  {power}  {rapl}  {process}");
            }
        };

        service.Error += (_, message) =>
        {
            lock (ConsoleGate)
            {
                AnsiConsole.MarkupLine($"[red]Sampling error:[/] {Markup.Escape(message)}");
            }
        };

        await service.StartAsync(cts.Token);
        try
        {
            await Task.Delay(Timeout.Infinite, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Ctrl+C.
        }

        await service.StopAsync();
        return 0;
    }

    private static int RunReport(WattLedgerService service, DateOnly date)
    {
        var report = service.GetReport(date);
        PrintReport(report);
        return 0;
    }

    private static int RunApps(WattLedgerService service, IReadOnlyDictionary<string, string?> options)
    {
        var date = ParseDateOption(options);
        var includeAll = ParseFlagOption(options, "all");
        var top = ParsePositiveIntOption(options, "top", 15);
        string? csvOutput = null;
        if (options.TryGetValue("csv", out var csvPath))
        {
            if (string.IsNullOrWhiteSpace(csvPath))
            {
                throw new ArgumentException("--csv requires a file path");
            }

            csvOutput = Path.GetFullPath(csvPath);
        }

        var report = service.GetAppEnergyReport(date, batteryOnly: !includeAll);

        AnsiConsole.Write(
            new Rule($"[bold]WattLedger — Apps (estimated) — {date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}[/]")
                .LeftJustified());

        var scopeLabel = report.IncludesAcActivityFallback
            ? "AC fallback (no battery intervals recorded)"
            : report.BatteryOnly
                ? "Battery only"
                : "All states (Battery + AC/Charging)";
        var basisLabel = DescribeAppEnergyBasis(report.Basis);
        AnsiConsole.MarkupLine(
            $"[grey]Scope: {Markup.Escape(scopeLabel)} · Basis: {Markup.Escape(basisLabel)}[/]");

        if (!report.HasData)
        {
            AnsiConsole.WriteLine();
            var hint = report.BatteryOnly
                ? "No per-app energy data recorded for this day (battery-only scope). Run `wattledger watch` on battery, or pass `--all` to include AC/charging activity."
                : "No per-app energy data recorded for this day. Run `wattledger watch` to start logging.";
            AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(hint)}[/]");
            AnsiConsole.MarkupLine(
                "[grey]Per-app energy values are always estimated from per-process CPU activity distributed across measured RAPL CPU (PP0) or battery discharge energy.[/]");
        }
        else
        {
            var hasEnergy = report.TotalEstimatedWh > 0;
            AnsiConsole.MarkupLine(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"[grey]Total estimated: {(hasEnergy ? FormatEnergyWh(report.TotalEstimatedWh) : "—")} · Attributed: {(hasEnergy ? FormatEnergyWh(report.AttributedWh) : "—")} · Unattributed: {(hasEnergy ? FormatEnergyWh(report.UnattributedWh) : "—")} · Window: {ReportBuilder.FormatDuration(report.DurationSeconds)}[/]"));
            AnsiConsole.WriteLine();

            var attributedApps = report.Apps
                .Where(app => !app.IsUnattributed && !string.Equals(app.AppName, AppEnergyReport.UnattributedAppKey, StringComparison.Ordinal))
                .ToArray();

            var table = new Table().Border(TableBorder.Rounded);
            table.AddColumn("App");
            table.AddColumn(new TableColumn("Est. energy").RightAligned());
            table.AddColumn(new TableColumn("Share").RightAligned());
            table.AddColumn(new TableColumn("CPU time").RightAligned());
            table.AddColumn(new TableColumn("CPU %").RightAligned());
            table.AddColumn(new TableColumn("Est. avg W").RightAligned());
            table.AddColumn(new TableColumn("I/O").RightAligned());

            foreach (var app in attributedApps.Take(top))
            {
                var rowHasEnergy = hasEnergy && (app.EstimatedWh > 0 || !string.Equals(app.Basis, AppEnergyBasis.CpuActivityOnly, StringComparison.Ordinal));
                table.AddRow(
                    Markup.Escape(app.AppName),
                    rowHasEnergy ? FormatEnergyWh(app.EstimatedWh) : "—",
                    rowHasEnergy ? FormatPercentDouble(app.SharePercent) : "—",
                    FormatCpuTime(app.CpuSeconds),
                    FormatPercentDouble(app.CpuSharePercent),
                    rowHasEnergy ? FormatWattsDetailed(app.AverageWatts) : "—",
                    FormatIoBytes(app.IoReadBytes, app.IoWriteBytes));
            }

            if (report.UnattributedWh > 0 || report.UnattributedCpuSeconds > 0)
            {
                var unattributedCpuShare = report.TotalCpuSeconds > 0
                    ? (report.UnattributedCpuSeconds / report.TotalCpuSeconds) * 100.0
                    : 0.0;
                var unattributedAvgWatts = report.DurationSeconds > 0 && report.UnattributedWh > 0
                    ? report.UnattributedWh / (report.DurationSeconds / 3600.0)
                    : 0.0;
                table.AddRow(
                    "[grey]Unattributed / platform[/]",
                    hasEnergy ? FormatEnergyWh(report.UnattributedWh) : "—",
                    hasEnergy ? FormatPercentDouble(report.UnattributedSharePercent) : "—",
                    report.UnattributedCpuSeconds > 0 ? FormatCpuTime(report.UnattributedCpuSeconds) : "—",
                    report.UnattributedCpuSeconds > 0 ? FormatPercentDouble(unattributedCpuShare) : "—",
                    hasEnergy ? FormatWattsDetailed(unattributedAvgWatts) : "—",
                    "—");
            }

            AnsiConsole.Write(table);

            if (attributedApps.Length > top)
            {
                var omitted = attributedApps.Length - top;
                AnsiConsole.MarkupLine(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"[grey]{omitted} additional app{(omitted == 1 ? "" : "s")} omitted (pass --top {attributedApps.Length} to show all).[/]"));
            }

            AnsiConsole.MarkupLine(
                "[grey]Estimated values only. Per-app energy distributes measured RAPL CPU (PP0) energy (or battery discharge when RAPL CPU is unavailable) proportionally by per-process CPU time; display, GPU, radio, storage, and unmeasured platform overhead remain in Unattributed / platform.[/]");
        }

        if (csvOutput is not null)
        {
            ReportBuilder.ExportAppEnergyCsv(report, csvOutput);
            AnsiConsole.MarkupLine($"[green]Exported[/] {Markup.Escape(csvOutput)}");
        }

        return 0;
    }

    private static int RunExport(WattLedgerService service, IReadOnlyDictionary<string, string?> options)
    {
        var date = ParseDateOption(options);
        if (options.TryGetValue("format", out var formatRaw) && string.IsNullOrWhiteSpace(formatRaw))
        {
            throw new ArgumentException("--format must be csv, json, or md");
        }

        var format = (formatRaw ?? "csv").ToLowerInvariant();
        var extension = format switch
        {
            "csv" => "csv",
            "json" => "json",
            "md" or "markdown" => "md",
            _ => throw new ArgumentException("--format must be csv, json, or md")
        };
        if (options.TryGetValue("output", out var path) && string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("--output requires a file path");
        }

        var output = !string.IsNullOrWhiteSpace(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath($"wattledger-{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.{extension}");

        var (localStart, localEnd) = LocalDay.Range(date);

        switch (format)
        {
            case "csv":
                var samples = service.GetSamples(localStart, localEnd.AddTicks(-1));
                ReportBuilder.ExportCsv(samples, output);
                break;
            case "json":
                ReportBuilder.ExportJson(service.GetReport(date), output);
                break;
            default:
                ReportBuilder.ExportMarkdown(service.GetReport(date), output);
                break;
        }

        AnsiConsole.MarkupLine($"[green]Exported[/] {Markup.Escape(output)}");
        return 0;
    }

    private static int RunDiagnostics(WattLedgerService service)
    {
        var diagnostics = DiagnosticsService.Collect(service);

        AnsiConsole.Write(new Rule("[bold]WattLedger diagnostics[/]").LeftJustified());
        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("Item");
        table.AddColumn("Value");
        table.AddRow("Version", diagnostics.AppVersion);
        table.AddRow("OS", diagnostics.OsDescription);
        table.AddRow("Runtime", $"{diagnostics.RuntimeVersion} ({diagnostics.ProcessArchitecture})");
        table.AddRow("Database", diagnostics.DatabasePath);
        table.AddRow("Samples", diagnostics.SampleCount.ToString("N0", CultureInfo.InvariantCulture));
        table.AddRow("Sessions", diagnostics.SessionCount.ToString("N0", CultureInfo.InvariantCulture));
        table.AddRow("App energy rows", diagnostics.AppEnergyRowCount.ToString("N0", CultureInfo.InvariantCulture));
        table.AddRow(
            "Process activity",
            diagnostics.ProcessActivityAvailable
                ? $"available ({diagnostics.ProcessSampleCount.ToString("N0", CultureInfo.InvariantCulture)} processes)"
                : "unavailable");
        table.AddRow("Brightness", diagnostics.BrightnessPercent is { } b ? $"{b}%" : "—");
        table.AddRow("Health", diagnostics.Health?.HealthPercent is { } h ? $"{h:0.0}%" : "—");
        AnsiConsole.Write(table);

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[bold]Battery devices[/]");
        if (diagnostics.BatteryDevices.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]No battery devices reported by the platform.[/]");
        }
        else
        {
            var devices = new Table().Border(TableBorder.Rounded);
            devices.AddColumn("Name");
            devices.AddColumn("Manufacturer");
            devices.AddColumn("Design");
            devices.AddColumn("Full");
            devices.AddColumn("Remaining");
            devices.AddColumn("Rate");
            devices.AddColumn("State");
            foreach (var device in diagnostics.BatteryDevices)
            {
                devices.AddRow(
                    Markup.Escape(device.DeviceName ?? "—"),
                    Markup.Escape(device.Manufacturer ?? "—"),
                    FormatEnergy(device.DesignedCapacityMwh),
                    FormatEnergy(device.FullChargeCapacityMwh),
                    FormatEnergy(device.RemainingCapacityMwh),
                    device.RateMw is { } rate ? $"{rate / 1000.0:0.00} W" : "—",
                    $"0x{device.PowerState:X}");
            }

            AnsiConsole.Write(devices);
        }

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[bold]RAPL / Energy Meter (raw milliwatts)[/]");
        if (diagnostics.RaplMilliwatts.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]Energy Meter counters unavailable on this machine.[/]");
        }
        else
        {
            var rapl = new Table().Border(TableBorder.Rounded);
            rapl.AddColumn("Component");
            rapl.AddColumn("mW");
            rapl.AddColumn("W");
            foreach (var (name, value) in diagnostics.RaplMilliwatts.OrderBy(kv => kv.Key))
            {
                rapl.AddRow(Markup.Escape(name), $"{value:0}", $"{value / 1000.0:0.000}");
            }

            AnsiConsole.Write(rapl);
        }

        return 0;
    }

    private static int RunInit(WattLedgerService service)
    {
        AnsiConsole.MarkupLine($"[green]Database ready:[/] {Markup.Escape(service.DatabasePath)}");
        return 0;
    }

    private static int UnknownCommand(string command)
    {
        AnsiConsole.MarkupLine($"[red]Unknown command:[/] {Markup.Escape(command)}");
        PrintHelp();
        return 1;
    }

    private static void PrintReport(DayReport report)
    {
        AnsiConsole.Write(new Rule($"[bold]WattLedger — {report.Date:yyyy-MM-dd}[/]").LeftJustified());

        var summary = new Table().Border(TableBorder.Rounded);
        summary.AddColumn("Metric");
        summary.AddColumn("Value");
        summary.AddRow(report.StandbyEnergyIncomplete ? "Battery energy used (partial)" : "Battery energy used", $"{report.DischargeWh:0.00} Wh");
        summary.AddRow("Battery energy charged", $"{report.ChargeWh:0.00} Wh");
        summary.AddRow("Active on battery", $"{ReportBuilder.FormatDuration(report.ActiveSeconds)}  (avg {report.AverageActiveWatts:0.0} W)");
        summary.AddRow("Sleep / standby", $"{ReportBuilder.FormatDuration(report.StandbySeconds)}  (avg {(report.StandbyEnergyIncomplete ? "incomplete" : $"{report.AverageStandbyWatts:0.0} W")})");
        summary.AddRow("AC / charging", ReportBuilder.FormatDuration(report.AcSeconds));
        if (report.Health?.HealthPercent is { } health)
        {
            summary.AddRow("Battery health", $"{health:0.0}%");
        }

        AnsiConsole.Write(summary);
        AnsiConsole.WriteLine();

        if (report.Sessions.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]No sessions recorded for this day. Run `wattledger watch` to start logging.[/]");
        }
        else
        {
            var table = new Table().Border(TableBorder.Rounded);
            table.AddColumn("Start");
            table.AddColumn("End");
            table.AddColumn("State");
            table.AddColumn("Duration");
            table.AddColumn("Battery");
            table.AddColumn("Energy");
            table.AddColumn("Avg W");
            table.AddColumn("Note");

            foreach (var session in report.Sessions)
            {
                table.AddRow(
                    session.Start.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                    session.End.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                    Markup.Escape(ReportBuilder.StateLabel(session.Type)),
                    ReportBuilder.FormatDuration(session.DurationSeconds),
                    $"{FormatPercent(session.StartPercent)} → {FormatPercent(session.EndPercent)}",
                    $"{session.EnergyWh:0.00} Wh",
                    $"{session.AverageWatts:0.0} W",
                    Markup.Escape(session.Note ?? ""));
            }

            AnsiConsole.Write(table);
            AnsiConsole.MarkupLine("[grey]Sleep-gap energy is inferred from capacity changes where available; missing battery energy is marked unavailable.[/]");
        }

        if (report.AppEnergy is { HasData: true })
        {
            PrintCompactAppEnergy(report.AppEnergy, report.Date);
        }
    }

    private static void PrintCompactAppEnergy(AppEnergyReport appEnergy, DateOnly date)
    {
        const int compactLimit = 5;
        var attributedApps = appEnergy.Apps
            .Where(app => !app.IsUnattributed && !string.Equals(app.AppName, AppEnergyReport.UnattributedAppKey, StringComparison.Ordinal))
            .ToArray();
        var hasEnergy = appEnergy.TotalEstimatedWh > 0;

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[bold]Top apps (estimated)[/]");
        var basisLabel = DescribeAppEnergyBasis(appEnergy.Basis);
        var fallbackNote = appEnergy.IncludesAcActivityFallback
            ? " · AC fallback (no battery intervals)"
            : "";
        AnsiConsole.MarkupLine(
            $"[grey]Basis: {Markup.Escape(basisLabel)}{Markup.Escape(fallbackNote)}[/]");

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("App");
        table.AddColumn(new TableColumn("Est. energy").RightAligned());
        table.AddColumn(new TableColumn("Share").RightAligned());
        table.AddColumn(new TableColumn("CPU time").RightAligned());
        table.AddColumn(new TableColumn("Est. avg W").RightAligned());

        foreach (var app in attributedApps.Take(compactLimit))
        {
            var rowHasEnergy = hasEnergy && (app.EstimatedWh > 0 || !string.Equals(app.Basis, AppEnergyBasis.CpuActivityOnly, StringComparison.Ordinal));
            table.AddRow(
                Markup.Escape(app.AppName),
                rowHasEnergy ? FormatEnergyWh(app.EstimatedWh) : "—",
                rowHasEnergy ? FormatPercentDouble(app.SharePercent) : "—",
                FormatCpuTime(app.CpuSeconds),
                rowHasEnergy ? FormatWattsDetailed(app.AverageWatts) : "—");
        }

        if (appEnergy.UnattributedWh > 0 || appEnergy.UnattributedCpuSeconds > 0)
        {
            var unattributedAvgWatts = appEnergy.DurationSeconds > 0 && appEnergy.UnattributedWh > 0
                ? appEnergy.UnattributedWh / (appEnergy.DurationSeconds / 3600.0)
                : 0.0;
            table.AddRow(
                "[grey]Unattributed / platform[/]",
                hasEnergy ? FormatEnergyWh(appEnergy.UnattributedWh) : "—",
                hasEnergy ? FormatPercentDouble(appEnergy.UnattributedSharePercent) : "—",
                appEnergy.UnattributedCpuSeconds > 0 ? FormatCpuTime(appEnergy.UnattributedCpuSeconds) : "—",
                hasEnergy ? FormatWattsDetailed(unattributedAvgWatts) : "—");
        }

        AnsiConsole.Write(table);
        AnsiConsole.MarkupLine(
            $"[grey]Estimated values only. Run `wattledger apps --date {date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}` for the full breakdown.[/]");
    }

    private static string DescribeAppEnergyBasis(string basis)
    {
        if (string.Equals(basis, AppEnergyBasis.RaplCpu, StringComparison.Ordinal))
        {
            return "RAPL CPU (PP0) energy split by process CPU time";
        }

        if (string.Equals(basis, AppEnergyBasis.BatteryCpuShare, StringComparison.Ordinal))
        {
            return "Battery CPU share (battery discharge split by process CPU time)";
        }

        if (string.Equals(basis, AppEnergyBasis.CpuActivityOnly, StringComparison.Ordinal))
        {
            return "CPU activity only (AC — no battery discharge or RAPL CPU energy)";
        }

        if (string.Equals(basis, AppEnergyBasis.Mixed, StringComparison.Ordinal))
        {
            return "Mixed (RAPL CPU / Battery CPU share / CPU activity across intervals)";
        }

        if (string.IsNullOrWhiteSpace(basis) || string.Equals(basis, AppEnergyBasis.None, StringComparison.Ordinal))
        {
            return "None";
        }

        return basis;
    }

    private static Dictionary<string, string?> ParseOptions(string[] args, int start)
    {
        var options = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (var i = start; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }

            var key = arg[2..];
            if (key.Length == 0)
            {
                continue;
            }

            var separator = key.IndexOf('=');
            if (separator > 0)
            {
                options[key[..separator]] = key[(separator + 1)..];
                continue;
            }

            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                options[key] = args[++i];
            }
            else
            {
                options[key] = null;
            }
        }

        return options;
    }

    private static bool ParseFlagOption(IReadOnlyDictionary<string, string?> options, string name)
    {
        if (!options.TryGetValue(name, out var raw))
        {
            return false;
        }

        if (raw is null ||
            string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(raw, "1", StringComparison.Ordinal))
        {
            return true;
        }

        if (string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(raw, "0", StringComparison.Ordinal))
        {
            return false;
        }

        throw new ArgumentException($"--{name} does not accept '{raw}'");
    }

    private static int ParsePositiveIntOption(IReadOnlyDictionary<string, string?> options, string name, int defaultValue)
    {
        if (!options.TryGetValue(name, out var raw))
        {
            return defaultValue;
        }

        if (!string.IsNullOrWhiteSpace(raw) &&
            int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
            parsed > 0)
        {
            return parsed;
        }

        throw new ArgumentException($"--{name} must be a positive integer");
    }

    private static DateOnly ParseDateOption(IReadOnlyDictionary<string, string?> options)
    {
        if (!options.TryGetValue("date", out var raw))
        {
            return DateOnly.FromDateTime(DateTime.Now);
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new ArgumentException("--date must be in yyyy-MM-dd format");
        }

        return ParseDate(raw);
    }

    private static DateOnly ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return DateOnly.FromDateTime(DateTime.Now);
        }

        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        throw new ArgumentException("--date must be in yyyy-MM-dd format");
    }

    private static string FormatEnergy(long? mwh) =>
        mwh is null ? "—" : $"{mwh.Value / 1000.0:0.0} Wh";

    private static string FormatEnergyWh(double wh)
    {
        if (wh > 0 && wh < 0.01)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{wh:0.000} Wh");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{wh:0.00} Wh");
    }

    private static string FormatPercent(int? percent) => percent is null ? "—" : $"{percent}%";

    private static string FormatPercentDouble(double percent) =>
        string.Create(CultureInfo.InvariantCulture, $"{percent:0.0}%");

    private static string FormatWatts(double? watts) => watts is null ? "—" : $"{watts:0.0} W";

    private static string FormatWattsDetailed(double watts) =>
        string.Create(CultureInfo.InvariantCulture, $"{watts:0.00} W");

    private static string FormatCpuTime(double seconds)
    {
        var clamped = Math.Max(0, seconds);
        if (clamped < 60)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{clamped:0.0}s");
        }

        var span = TimeSpan.FromSeconds(clamped);
        return span.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalHours}h {span.Minutes:D2}m")
            : string.Create(CultureInfo.InvariantCulture, $"{span.Minutes}m {span.Seconds:D2}s");
    }

    private static string FormatIoBytes(long? readBytes, long? writeBytes)
    {
        if (readBytes is null && writeBytes is null)
        {
            return "—";
        }

        return $"{FormatByteSize(readBytes)} / {FormatByteSize(writeBytes)}";
    }

    private static string FormatByteSize(long? bytes)
    {
        if (bytes is null)
        {
            return "—";
        }

        var value = Math.Max(0L, bytes.Value);
        if (value < 1024L)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{value} B");
        }

        if (value < 1024L * 1024L)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{value / 1024.0:0.0} KB");
        }

        if (value < 1024L * 1024L * 1024L)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{value / (1024.0 * 1024.0):0.0} MB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{value / (1024.0 * 1024.0 * 1024.0):0.00} GB");
    }

    private static string Truncate(string value, int length) =>
        value.Length <= length ? value : value[..(length - 1)] + "…";

    private static void PrintHelp()
    {
        AnsiConsole.Write(new Rule("[bold]WattLedger[/]").LeftJustified());
        AnsiConsole.MarkupLine("A local-first energy journal for laptops.");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[bold]Usage[/]");
        AnsiConsole.WriteLine("  wattledger status                 One-shot live status (default)");
        AnsiConsole.WriteLine("  wattledger watch                  Record continuously and print samples");
        AnsiConsole.WriteLine("  wattledger today                  Show today's energy ledger");
        AnsiConsole.WriteLine("  wattledger report --date 2026-10-20");
        AnsiConsole.WriteLine("  wattledger apps [--date yyyy-MM-dd] [--all] [--top N] [--csv <path>]");
        AnsiConsole.WriteLine("  wattledger export --format csv|json|md --output report.csv [--date yyyy-MM-dd]");
        AnsiConsole.WriteLine("  wattledger diag                   Hardware and database diagnostics");
        AnsiConsole.WriteLine("  wattledger init                   Create/initialize the database");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[grey]Options: --db <path>  Use a custom SQLite database path.[/]");
    }
}

using System.Runtime.InteropServices;
using WattLedger.Core.Models;
using WattLedger.Core.Native;
using WattLedger.Core.Storage;

namespace WattLedger.Core.Engine;

public sealed record DiagnosticsReport
{
    public string AppVersion { get; init; } = "0.1.0";
    public string OsDescription { get; init; } = "";
    public string RuntimeVersion { get; init; } = "";
    public string ProcessArchitecture { get; init; } = "";
    public string DatabasePath { get; init; } = "";
    public long SampleCount { get; init; }
    public long SessionCount { get; init; }
    public long AppEnergyRowCount { get; init; }
    public IReadOnlyList<BatteryDeviceSnapshot> BatteryDevices { get; init; } = Array.Empty<BatteryDeviceSnapshot>();
    public IReadOnlyDictionary<string, double> RaplMilliwatts { get; init; } = new Dictionary<string, double>();
    public int? BrightnessPercent { get; init; }
    public bool ProcessActivityAvailable { get; init; }
    public int ProcessSampleCount { get; init; }
    public HealthRecord? Health { get; init; }
}

public static class DiagnosticsService
{
    public static DiagnosticsReport Collect(WattLedgerService service)
    {
        var database = service.Database;
        var processActivity = service.ReadProcessActivityForDiagnostics();
        return new DiagnosticsReport
        {
            AppVersion = typeof(DiagnosticsService).Assembly.GetName().Version?.ToString() ?? "0.1.0",
            OsDescription = RuntimeInformation.OSDescription,
            RuntimeVersion = Environment.Version.ToString(),
            ProcessArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
            DatabasePath = database.DatabasePath,
            SampleCount = database.GetSampleCount(),
            SessionCount = database.GetSessionCount(),
            AppEnergyRowCount = database.GetAppEnergyRowCount(),
            BatteryDevices = service.ReadBatteryDevices(),
            RaplMilliwatts = service.ReadRawEnergyMilliwatts(),
            BrightnessPercent = service.ReadBrightnessForDiagnostics(),
            ProcessActivityAvailable = processActivity.IsAvailable,
            ProcessSampleCount = processActivity.Processes.Count,
            Health = database.GetLatestHealth()
        };
    }
}

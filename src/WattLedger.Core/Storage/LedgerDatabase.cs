using System.Globalization;
using Microsoft.Data.Sqlite;
using WattLedger.Core.Models;
using WattLedger.Core.Time;

namespace WattLedger.Core.Storage;

public sealed class LedgerDatabase
{
    private readonly string _connectionString;

    public LedgerDatabase(string? databasePath = null)
    {
        DatabasePath = databasePath ?? DefaultDatabasePath;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true
        }.ToString();
    }

    public string DatabasePath { get; }

    public static string DefaultDatabasePath
    {
        get
        {
            return GetDefaultDatabasePath(
                OperatingSystem.IsWindows(),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetEnvironmentVariable("XDG_DATA_HOME"),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        }
    }

    internal static string GetDefaultDatabasePath(bool isWindows, string localAppData, string? xdgDataHome, string userProfile)
    {
        if (isWindows)
        {
            return Path.Combine(localAppData, "WattLedger", "wattledger.db");
        }

        var dataHome = !string.IsNullOrWhiteSpace(xdgDataHome) && Path.IsPathFullyQualified(xdgDataHome)
            ? xdgDataHome
            : Path.Combine(
                Path.IsPathFullyQualified(userProfile) ? userProfile : Environment.CurrentDirectory,
                ".local",
                "share");
        return Path.Combine(dataHome, "wattledger", "wattledger.db");
    }

    public void Initialize()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            PRAGMA busy_timeout = 5000;

            CREATE TABLE IF NOT EXISTS samples (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                ts INTEGER NOT NULL,
                power_state TEXT NOT NULL,
                battery_percent INTEGER NULL,
                remaining_mwh INTEGER NULL,
                full_charge_mwh INTEGER NULL,
                design_mwh INTEGER NULL,
                voltage_mv INTEGER NULL,
                discharge_mw INTEGER NULL,
                charge_mw INTEGER NULL,
                is_ac INTEGER NOT NULL,
                is_charging INTEGER NOT NULL,
                is_discharging INTEGER NOT NULL,
                rapl_pkg_w REAL NULL,
                rapl_cpu_w REAL NULL,
                rapl_gpu_w REAL NULL,
                rapl_dram_w REAL NULL,
                brightness_pct INTEGER NULL,
                foreground_process TEXT NULL,
                cycle_count INTEGER NULL,
                device_name TEXT NULL
            );

            CREATE INDEX IF NOT EXISTS ix_samples_ts ON samples(ts);

            CREATE TABLE IF NOT EXISTS sessions (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                start_ts INTEGER NOT NULL UNIQUE,
                end_ts INTEGER NOT NULL,
                type TEXT NOT NULL,
                note TEXT NULL,
                start_percent INTEGER NULL,
                end_percent INTEGER NULL,
                start_remaining_mwh INTEGER NULL,
                end_remaining_mwh INTEGER NULL,
                energy_wh REAL NOT NULL,
                avg_watts REAL NOT NULL,
                peak_watts REAL NOT NULL,
                duration_seconds INTEGER NOT NULL
            );

            CREATE INDEX IF NOT EXISTS ix_sessions_start ON sessions(start_ts);

            CREATE TABLE IF NOT EXISTS battery_health (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                ts INTEGER NOT NULL,
                design_mwh INTEGER NULL,
                full_charge_mwh INTEGER NULL,
                cycle_count INTEGER NULL,
                health_pct REAL NULL
            );

            CREATE INDEX IF NOT EXISTS ix_health_ts ON battery_health(ts);

            CREATE TABLE IF NOT EXISTS app_energy (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                start_ts INTEGER NOT NULL,
                end_ts INTEGER NOT NULL,
                power_state TEXT NOT NULL,
                app_name TEXT NOT NULL,
                cpu_seconds REAL NOT NULL,
                io_read_bytes INTEGER NULL,
                io_write_bytes INTEGER NULL,
                estimated_wh REAL NOT NULL,
                pool_wh REAL NOT NULL,
                total_wh REAL NOT NULL,
                basis TEXT NOT NULL,
                is_unattributed INTEGER NOT NULL
            );

            CREATE INDEX IF NOT EXISTS ix_app_energy_range ON app_energy(start_ts, end_ts);
            """;
        command.ExecuteNonQuery();
    }

    public long InsertSample(SampleRecord sample)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO samples (
                ts, power_state, battery_percent, remaining_mwh, full_charge_mwh, design_mwh,
                voltage_mv, discharge_mw, charge_mw, is_ac, is_charging, is_discharging,
                rapl_pkg_w, rapl_cpu_w, rapl_gpu_w, rapl_dram_w, brightness_pct,
                foreground_process, cycle_count, device_name)
            VALUES (
                $ts, $power_state, $battery_percent, $remaining_mwh, $full_charge_mwh, $design_mwh,
                $voltage_mv, $discharge_mw, $charge_mw, $is_ac, $is_charging, $is_discharging,
                $rapl_pkg_w, $rapl_cpu_w, $rapl_gpu_w, $rapl_dram_w, $brightness_pct,
                $foreground_process, $cycle_count, $device_name);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$ts", sample.Timestamp.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$power_state", sample.PowerState);
        AddNullable(command, "$battery_percent", sample.BatteryPercent);
        AddNullable(command, "$remaining_mwh", sample.RemainingMwh);
        AddNullable(command, "$full_charge_mwh", sample.FullChargeMwh);
        AddNullable(command, "$design_mwh", sample.DesignMwh);
        AddNullable(command, "$voltage_mv", sample.VoltageMv);
        AddNullable(command, "$discharge_mw", sample.DischargeMw);
        AddNullable(command, "$charge_mw", sample.ChargeMw);
        command.Parameters.AddWithValue("$is_ac", sample.IsAcOnline ? 1 : 0);
        command.Parameters.AddWithValue("$is_charging", sample.IsCharging ? 1 : 0);
        command.Parameters.AddWithValue("$is_discharging", sample.IsDischarging ? 1 : 0);
        AddNullable(command, "$rapl_pkg_w", sample.RaplPackageWatts);
        AddNullable(command, "$rapl_cpu_w", sample.RaplCpuWatts);
        AddNullable(command, "$rapl_gpu_w", sample.RaplGpuWatts);
        AddNullable(command, "$rapl_dram_w", sample.RaplDramWatts);
        AddNullable(command, "$brightness_pct", sample.BrightnessPercent);
        AddNullable(command, "$foreground_process", sample.ForegroundProcess);
        AddNullable(command, "$cycle_count", sample.CycleCount);
        AddNullable(command, "$device_name", sample.DeviceName);

        var id = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        return id;
    }

    public void UpsertSession(SessionRecord session)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO sessions (
                start_ts, end_ts, type, note, start_percent, end_percent,
                start_remaining_mwh, end_remaining_mwh, energy_wh, avg_watts,
                peak_watts, duration_seconds)
            VALUES (
                $start_ts, $end_ts, $type, $note, $start_percent, $end_percent,
                $start_remaining_mwh, $end_remaining_mwh, $energy_wh, $avg_watts,
                $peak_watts, $duration_seconds)
            ON CONFLICT(start_ts) DO UPDATE SET
                end_ts = excluded.end_ts,
                type = excluded.type,
                note = excluded.note,
                start_percent = excluded.start_percent,
                end_percent = excluded.end_percent,
                start_remaining_mwh = excluded.start_remaining_mwh,
                end_remaining_mwh = excluded.end_remaining_mwh,
                energy_wh = excluded.energy_wh,
                avg_watts = excluded.avg_watts,
                peak_watts = excluded.peak_watts,
                duration_seconds = excluded.duration_seconds;
            """;
        command.Parameters.AddWithValue("$start_ts", session.Start.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$end_ts", session.End.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$type", session.Type);
        AddNullable(command, "$note", session.Note);
        AddNullable(command, "$start_percent", session.StartPercent);
        AddNullable(command, "$end_percent", session.EndPercent);
        AddNullable(command, "$start_remaining_mwh", session.StartRemainingMwh);
        AddNullable(command, "$end_remaining_mwh", session.EndRemainingMwh);
        command.Parameters.AddWithValue("$energy_wh", session.EnergyWh);
        command.Parameters.AddWithValue("$avg_watts", session.AverageWatts);
        command.Parameters.AddWithValue("$peak_watts", session.PeakWatts);
        command.Parameters.AddWithValue("$duration_seconds", session.DurationSeconds);
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<SessionRecord> GetSessions(DateTimeOffset from, DateTimeOffset to)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, start_ts, end_ts, type, note, start_percent, end_percent,
                   start_remaining_mwh, end_remaining_mwh, energy_wh, avg_watts,
                   peak_watts, duration_seconds
            FROM sessions
            WHERE end_ts >= $from AND start_ts <= $to
            ORDER BY start_ts;
            """;
        command.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());

        var results = new List<SessionRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new SessionRecord
            {
                Id = reader.GetInt64(0),
                Start = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)),
                End = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)),
                Type = reader.GetString(3),
                Note = GetNullableString(reader, 4),
                StartPercent = GetNullableInt(reader, 5),
                EndPercent = GetNullableInt(reader, 6),
                StartRemainingMwh = GetNullableLong(reader, 7),
                EndRemainingMwh = GetNullableLong(reader, 8),
                EnergyWh = reader.GetDouble(9),
                AverageWatts = reader.GetDouble(10),
                PeakWatts = reader.GetDouble(11)
            });
        }

        return results;
    }

    public IReadOnlyList<SampleRecord> GetSamples(DateTimeOffset from, DateTimeOffset to, int maxPoints = 0)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, ts, power_state, battery_percent, remaining_mwh, full_charge_mwh,
                   design_mwh, voltage_mv, discharge_mw, charge_mw, is_ac, is_charging,
                   is_discharging, rapl_pkg_w, rapl_cpu_w, rapl_gpu_w, rapl_dram_w,
                   brightness_pct, foreground_process, cycle_count, device_name
            FROM samples
            WHERE ts >= $from AND ts <= $to
            ORDER BY ts;
            """;
        command.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());

        var results = new List<SampleRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(ReadSample(reader));
        }

        if (maxPoints > 0 && results.Count > maxPoints)
        {
            return Decimate(results, maxPoints);
        }

        return results;
    }

    public SampleRecord? GetLatestSample()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, ts, power_state, battery_percent, remaining_mwh, full_charge_mwh,
                   design_mwh, voltage_mv, discharge_mw, charge_mw, is_ac, is_charging,
                   is_discharging, rapl_pkg_w, rapl_cpu_w, rapl_gpu_w, rapl_dram_w,
                   brightness_pct, foreground_process, cycle_count, device_name
            FROM samples ORDER BY ts DESC LIMIT 1;
            """;
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadSample(reader) : null;
    }

    public SampleRecord? GetLatestSample(DateTimeOffset from, DateTimeOffset to)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, ts, power_state, battery_percent, remaining_mwh, full_charge_mwh,
                   design_mwh, voltage_mv, discharge_mw, charge_mw, is_ac, is_charging,
                   is_discharging, rapl_pkg_w, rapl_cpu_w, rapl_gpu_w, rapl_dram_w,
                   brightness_pct, foreground_process, cycle_count, device_name
            FROM samples
            WHERE ts >= $from AND ts <= $to
            ORDER BY ts DESC LIMIT 1;
            """;
        command.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadSample(reader) : null;
    }

    public void InsertHealth(HealthRecord health)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO battery_health (ts, design_mwh, full_charge_mwh, cycle_count, health_pct)
            VALUES ($ts, $design_mwh, $full_charge_mwh, $cycle_count, $health_pct);
            """;
        command.Parameters.AddWithValue("$ts", health.Timestamp.ToUnixTimeMilliseconds());
        AddNullable(command, "$design_mwh", health.DesignMwh);
        AddNullable(command, "$full_charge_mwh", health.FullChargeMwh);
        AddNullable(command, "$cycle_count", health.CycleCount);
        AddNullable(command, "$health_pct", health.HealthPercent);
        command.ExecuteNonQuery();
    }

    public HealthRecord? GetLatestHealth()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ts, design_mwh, full_charge_mwh, cycle_count, health_pct
            FROM battery_health ORDER BY ts DESC LIMIT 1;
            """;
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new HealthRecord
        {
            Timestamp = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0)),
            DesignMwh = GetNullableLong(reader, 1),
            FullChargeMwh = GetNullableLong(reader, 2),
            CycleCount = GetNullableInt(reader, 3),
            HealthPercent = GetNullableDouble(reader, 4)
        };
    }

    public IReadOnlyList<HealthRecord> GetHealthHistory(DateTimeOffset from, DateTimeOffset to)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ts, design_mwh, full_charge_mwh, cycle_count, health_pct
            FROM battery_health
            WHERE ts >= $from AND ts <= $to
            ORDER BY ts;
            """;
        command.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());

        var results = new List<HealthRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new HealthRecord
            {
                Timestamp = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0)),
                DesignMwh = GetNullableLong(reader, 1),
                FullChargeMwh = GetNullableLong(reader, 2),
                CycleCount = GetNullableInt(reader, 3),
                HealthPercent = GetNullableDouble(reader, 4)
            });
        }

        return results;
    }

    public IReadOnlyList<DailySummary> GetDailySummaries(DateTimeOffset from, DateTimeOffset to)
    {
        if (to <= from)
        {
            return Array.Empty<DailySummary>();
        }

        var byDay = new Dictionary<DateOnly, DailyAccumulator>();
        foreach (var session in GetSessions(from, to))
        {
            var sessionStart = session.Start < from ? from : session.Start;
            var sessionEnd = session.End > to ? to : session.End;
            if (sessionEnd <= sessionStart)
            {
                continue;
            }

            // Bucket the overlapping part of each session by local calendar day. The session is
            // clipped again per day so a session crossing midnight is split instead of being
            // attributed wholly to its start date.
            var firstDay = LocalDay.DateOf(sessionStart);
            var lastDay = LocalDay.DateOf(sessionEnd.AddTicks(-1));
            for (var day = firstDay; day.CompareTo(lastDay) <= 0; day = day.AddDays(1))
            {
                var (dayStart, dayEnd) = LocalDay.Range(day);
                var slice = SessionSlicer.Clip(
                    session,
                    dayStart < from ? from : dayStart,
                    dayEnd > to ? to : dayEnd);
                if (slice is not { DurationSeconds: > 0 })
                {
                    continue;
                }

                if (!byDay.TryGetValue(day, out var accumulator))
                {
                    accumulator = new DailyAccumulator();
                    byDay[day] = accumulator;
                }

                accumulator.Add(slice);
            }
        }

        return byDay
            .OrderBy(entry => entry.Key)
            .Select(entry => entry.Value.ToSummary(entry.Key))
            .ToArray();
    }

    public long GetSampleCount()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM samples;";
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public long GetSessionCount()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sessions;";
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public void PruneSamples(DateTimeOffset before)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM samples WHERE ts < $before;";
        command.Parameters.AddWithValue("$before", before.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    public void InsertAppEnergy(IReadOnlyList<AppEnergyRecord> records)
    {
        if (records.Count == 0)
        {
            return;
        }

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO app_energy (
                start_ts, end_ts, power_state, app_name, cpu_seconds,
                io_read_bytes, io_write_bytes, estimated_wh, pool_wh,
                total_wh, basis, is_unattributed)
            VALUES (
                $start_ts, $end_ts, $power_state, $app_name, $cpu_seconds,
                $io_read_bytes, $io_write_bytes, $estimated_wh, $pool_wh,
                $total_wh, $basis, $is_unattributed);
            """;

        var pStart = command.Parameters.Add("$start_ts", SqliteType.Integer);
        var pEnd = command.Parameters.Add("$end_ts", SqliteType.Integer);
        var pPowerState = command.Parameters.Add("$power_state", SqliteType.Text);
        var pAppName = command.Parameters.Add("$app_name", SqliteType.Text);
        var pCpuSeconds = command.Parameters.Add("$cpu_seconds", SqliteType.Real);
        var pIoRead = command.Parameters.Add("$io_read_bytes", SqliteType.Integer);
        var pIoWrite = command.Parameters.Add("$io_write_bytes", SqliteType.Integer);
        var pEstimatedWh = command.Parameters.Add("$estimated_wh", SqliteType.Real);
        var pPoolWh = command.Parameters.Add("$pool_wh", SqliteType.Real);
        var pTotalWh = command.Parameters.Add("$total_wh", SqliteType.Real);
        var pBasis = command.Parameters.Add("$basis", SqliteType.Text);
        var pIsUnattributed = command.Parameters.Add("$is_unattributed", SqliteType.Integer);

        foreach (var record in records)
        {
            pStart.Value = record.Start.ToUnixTimeMilliseconds();
            pEnd.Value = record.End.ToUnixTimeMilliseconds();
            pPowerState.Value = record.PowerState;
            pAppName.Value = record.AppName;
            pCpuSeconds.Value = record.CpuSeconds;
            pIoRead.Value = record.IoReadBytes.HasValue ? record.IoReadBytes.Value : DBNull.Value;
            pIoWrite.Value = record.IoWriteBytes.HasValue ? record.IoWriteBytes.Value : DBNull.Value;
            pEstimatedWh.Value = record.EstimatedWh;
            pPoolWh.Value = record.PoolWh;
            pTotalWh.Value = record.TotalWh;
            pBasis.Value = record.Basis;
            pIsUnattributed.Value = record.IsUnattributed ? 1 : 0;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    public IReadOnlyList<AppEnergyRecord> GetAppEnergyRecords(DateTimeOffset from, DateTimeOffset to)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, start_ts, end_ts, power_state, app_name, cpu_seconds,
                   io_read_bytes, io_write_bytes, estimated_wh, pool_wh,
                   total_wh, basis, is_unattributed
            FROM app_energy
            WHERE end_ts >= $from AND start_ts <= $to
            ORDER BY start_ts, id;
            """;
        command.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());

        var results = new List<AppEnergyRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new AppEnergyRecord
            {
                Id = reader.GetInt64(0),
                Start = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)),
                End = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)),
                PowerState = reader.GetString(3),
                AppName = reader.GetString(4),
                CpuSeconds = reader.GetDouble(5),
                IoReadBytes = GetNullableLong(reader, 6),
                IoWriteBytes = GetNullableLong(reader, 7),
                EstimatedWh = reader.GetDouble(8),
                PoolWh = reader.GetDouble(9),
                TotalWh = reader.GetDouble(10),
                Basis = reader.GetString(11),
                IsUnattributed = reader.GetInt32(12) != 0
            });
        }

        return results;
    }

    public AppEnergyReport GetAppEnergyReport(DateTimeOffset from, DateTimeOffset to, bool batteryOnly = true)
    {
        if (to <= from)
        {
            return new AppEnergyReport { BatteryOnly = batteryOnly };
        }

        var raw = GetAppEnergyRecords(from, to);
        var clipped = new List<AppEnergyRecord>(raw.Count);
        foreach (var record in raw)
        {
            var sliced = ClipAppEnergy(record, from, to);
            if (sliced is not null)
            {
                clipped.Add(sliced);
            }
        }

        if (clipped.Count == 0)
        {
            return new AppEnergyReport { BatteryOnly = batteryOnly };
        }

        List<AppEnergyRecord> included;
        var effectiveBatteryOnly = batteryOnly;
        var includesAcFallback = false;

        if (batteryOnly)
        {
            var batteryRecords = clipped
                .Where(r => string.Equals(r.PowerState, "Battery", StringComparison.Ordinal))
                .ToList();
            if (batteryRecords.Count > 0)
            {
                included = batteryRecords;
            }
            else
            {
                included = clipped;
                effectiveBatteryOnly = false;
                includesAcFallback = true;
            }
        }
        else
        {
            included = clipped;
        }

        var durationSeconds = ComputeMergedDurationSeconds(included);
        var durationHours = durationSeconds / 3600.0;

        var byApp = new Dictionary<string, AppEnergySummaryAccumulator>(StringComparer.OrdinalIgnoreCase);
        var reportBases = new HashSet<string>(StringComparer.Ordinal);
        var unattributedWh = 0.0;
        var unattributedCpuSeconds = 0.0;

        foreach (var record in included)
        {
            if (!string.IsNullOrWhiteSpace(record.Basis) &&
                !string.Equals(record.Basis, AppEnergyBasis.None, StringComparison.Ordinal))
            {
                reportBases.Add(record.Basis);
            }

            if (record.IsUnattributed)
            {
                unattributedWh += record.EstimatedWh;
                unattributedCpuSeconds += record.CpuSeconds;
                continue;
            }

            if (!byApp.TryGetValue(record.AppName, out var accumulator))
            {
                accumulator = new AppEnergySummaryAccumulator(record.AppName);
                byApp[record.AppName] = accumulator;
            }

            accumulator.Add(record);
        }

        var attributedWh = byApp.Values.Sum(a => a.EstimatedWh);
        var totalEstimatedWh = attributedWh + unattributedWh;
        var totalCpuSeconds = byApp.Values.Sum(a => a.CpuSeconds) + unattributedCpuSeconds;

        var apps = byApp.Values
            .Select(acc => new AppEnergySummary
            {
                AppName = acc.CanonicalName,
                EstimatedWh = acc.EstimatedWh,
                AverageWatts = durationHours > 0 ? acc.EstimatedWh / durationHours : 0.0,
                SharePercent = totalEstimatedWh > 0 ? acc.EstimatedWh / totalEstimatedWh * 100.0 : 0.0,
                CpuSeconds = acc.CpuSeconds,
                CpuSharePercent = totalCpuSeconds > 0 ? acc.CpuSeconds / totalCpuSeconds * 100.0 : 0.0,
                IoReadBytes = acc.IoReadBytes,
                IoWriteBytes = acc.IoWriteBytes,
                SampleCount = acc.SampleCount,
                Basis = ResolveBasis(acc.Bases),
                IsUnattributed = false
            })
            .OrderByDescending(a => a.EstimatedWh)
            .ThenByDescending(a => a.CpuSeconds)
            .ThenBy(a => a.AppName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new AppEnergyReport
        {
            Apps = apps,
            TotalEstimatedWh = totalEstimatedWh,
            AttributedWh = attributedWh,
            UnattributedWh = unattributedWh,
            UnattributedCpuSeconds = unattributedCpuSeconds,
            TotalCpuSeconds = totalCpuSeconds,
            DurationSeconds = durationSeconds,
            Basis = ResolveBasis(reportBases),
            BatteryOnly = effectiveBatteryOnly,
            IncludesAcActivityFallback = includesAcFallback
        };
    }

    public long GetAppEnergyRowCount()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM app_energy;";
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public void PruneAppEnergy(DateTimeOffset before)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM app_energy WHERE end_ts < $before;";
        command.Parameters.AddWithValue("$before", before.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var directory = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static void AddNullable(SqliteCommand command, string name, object? value)
    {
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);
    }

    private static IReadOnlyList<SampleRecord> Decimate(List<SampleRecord> samples, int maxPoints)
    {
        if (maxPoints <= 0 || samples.Count <= maxPoints)
        {
            return samples;
        }

        if (maxPoints == 1)
        {
            return [samples[^1]];
        }

        var result = new List<SampleRecord>(maxPoints);
        var step = (samples.Count - 1) / (double)(maxPoints - 1);
        for (var i = 0; i < maxPoints - 1; i++)
        {
            result.Add(samples[(int)Math.Round(i * step)]);
        }

        result.Add(samples[^1]);
        return result;
    }

    private sealed class DailyAccumulator
    {
        private double _activeWh;
        private double _standbyWh;
        private double _chargeWh;
        private double _activeSeconds;
        private double _standbySeconds;
        private bool _standbyEnergyIncomplete;

        public void Add(SessionRecord session)
        {
            var isStandby = session.Type is "ModernStandby" or "SleepGap";
            if (session.Type == "Battery")
            {
                _activeSeconds += session.DurationSeconds;
                if (session.EnergyWh > 0) _activeWh += session.EnergyWh;
            }
            else if (isStandby)
            {
                _standbySeconds += session.DurationSeconds;
                if (session.EnergyWh > 0) _standbyWh += session.EnergyWh;
                if (session.Note?.Contains("battery energy unavailable", StringComparison.OrdinalIgnoreCase) == true)
                {
                    _standbyEnergyIncomplete = true;
                }
            }

            if (session.EnergyWh < 0) _chargeWh -= session.EnergyWh;
        }

        public DailySummary ToSummary(DateOnly date) => new()
        {
            Date = date,
            ActiveWh = _activeWh,
            StandbyWh = _standbyWh,
            ChargeWh = _chargeWh,
            ActiveSeconds = _activeSeconds,
            StandbySeconds = _standbySeconds,
            StandbyEnergyIncomplete = _standbyEnergyIncomplete
        };
    }

    private static SampleRecord ReadSample(SqliteDataReader reader)
    {
        return new SampleRecord
        {
            Id = reader.GetInt64(0),
            Timestamp = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)),
            PowerState = reader.GetString(2),
            BatteryPercent = GetNullableInt(reader, 3),
            RemainingMwh = GetNullableLong(reader, 4),
            FullChargeMwh = GetNullableLong(reader, 5),
            DesignMwh = GetNullableLong(reader, 6),
            VoltageMv = GetNullableInt(reader, 7),
            DischargeMw = GetNullableLong(reader, 8),
            ChargeMw = GetNullableLong(reader, 9),
            IsAcOnline = reader.GetInt32(10) != 0,
            IsCharging = reader.GetInt32(11) != 0,
            IsDischarging = reader.GetInt32(12) != 0,
            RaplPackageWatts = GetNullableDouble(reader, 13),
            RaplCpuWatts = GetNullableDouble(reader, 14),
            RaplGpuWatts = GetNullableDouble(reader, 15),
            RaplDramWatts = GetNullableDouble(reader, 16),
            BrightnessPercent = GetNullableInt(reader, 17),
            ForegroundProcess = GetNullableString(reader, 18),
            CycleCount = GetNullableInt(reader, 19),
            DeviceName = GetNullableString(reader, 20)
        };
    }

    private static int? GetNullableInt(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);

    private static long? GetNullableLong(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetInt64(ordinal);

    private static double? GetNullableDouble(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal);

    private static string? GetNullableString(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static AppEnergyRecord? ClipAppEnergy(AppEnergyRecord record, DateTimeOffset from, DateTimeOffset to)
    {
        var totalSeconds = (record.End - record.Start).TotalSeconds;
        if (totalSeconds <= 0 || to <= from)
        {
            return null;
        }

        var start = record.Start < from ? from : record.Start;
        var end = record.End > to ? to : record.End;
        if (end <= start)
        {
            return null;
        }

        var overlapFraction = (end - start).TotalSeconds / totalSeconds;
        if (overlapFraction <= 0)
        {
            return null;
        }

        return record with
        {
            Start = start,
            End = end,
            CpuSeconds = record.CpuSeconds * overlapFraction,
            EstimatedWh = record.EstimatedWh * overlapFraction,
            PoolWh = record.PoolWh * overlapFraction,
            TotalWh = record.TotalWh * overlapFraction,
            IoReadBytes = ProrateLong(record.IoReadBytes, overlapFraction),
            IoWriteBytes = ProrateLong(record.IoWriteBytes, overlapFraction)
        };
    }

    private static long? ProrateLong(long? value, double fraction)
    {
        if (value is null)
        {
            return null;
        }

        return fraction >= 1.0 ? value.Value : (long)Math.Round(value.Value * fraction);
    }

    private static double ComputeMergedDurationSeconds(IReadOnlyList<AppEnergyRecord> records)
    {
        if (records.Count == 0)
        {
            return 0.0;
        }

        var spans = records
            .Select(r => (r.Start, r.End))
            .OrderBy(s => s.Start)
            .ThenBy(s => s.End)
            .ToArray();

        var totalSeconds = 0.0;
        var currentStart = spans[0].Start;
        var currentEnd = spans[0].End;

        for (var i = 1; i < spans.Length; i++)
        {
            var (start, end) = spans[i];
            if (start <= currentEnd)
            {
                if (end > currentEnd)
                {
                    currentEnd = end;
                }
            }
            else
            {
                totalSeconds += (currentEnd - currentStart).TotalSeconds;
                currentStart = start;
                currentEnd = end;
            }
        }

        totalSeconds += (currentEnd - currentStart).TotalSeconds;
        return totalSeconds;
    }

    private static string ResolveBasis(HashSet<string> bases)
    {
        if (bases.Count == 0)
        {
            return AppEnergyBasis.None;
        }

        return bases.Count == 1 ? bases.First() : AppEnergyBasis.Mixed;
    }

    private sealed class AppEnergySummaryAccumulator
    {
        private double _bestEstimatedWh = -1.0;
        private double _bestCpuSeconds = -1.0;

        public AppEnergySummaryAccumulator(string initialName)
        {
            CanonicalName = initialName;
        }

        public string CanonicalName { get; private set; }
        public double EstimatedWh { get; private set; }
        public double CpuSeconds { get; private set; }
        public long? IoReadBytes { get; private set; }
        public long? IoWriteBytes { get; private set; }
        public int SampleCount { get; private set; }
        public HashSet<string> Bases { get; } = new(StringComparer.Ordinal);

        public void Add(AppEnergyRecord record)
        {
            if (record.EstimatedWh > _bestEstimatedWh ||
                (record.EstimatedWh == _bestEstimatedWh && record.CpuSeconds > _bestCpuSeconds))
            {
                CanonicalName = record.AppName;
                _bestEstimatedWh = record.EstimatedWh;
                _bestCpuSeconds = record.CpuSeconds;
            }

            EstimatedWh += record.EstimatedWh;
            CpuSeconds += record.CpuSeconds;
            SampleCount++;

            if (record.IoReadBytes.HasValue)
            {
                IoReadBytes = (IoReadBytes ?? 0) + record.IoReadBytes.Value;
            }

            if (record.IoWriteBytes.HasValue)
            {
                IoWriteBytes = (IoWriteBytes ?? 0) + record.IoWriteBytes.Value;
            }

            if (!string.IsNullOrWhiteSpace(record.Basis) &&
                !string.Equals(record.Basis, AppEnergyBasis.None, StringComparison.Ordinal))
            {
                Bases.Add(record.Basis);
            }
        }
    }
}

# Privacy

WattLedger is designed to work entirely on your machine.

## What it stores

- Battery samples: timestamp, percentage, remaining/full/design capacity, voltage, charge/discharge rate, AC state, optional RAPL power values, brightness, foreground process name, and battery device name. Values unavailable from the platform or hardware remain unavailable rather than fabricated.
- Session summaries: AC/charging/battery/standby segments, duration, energy, average/peak watts.
- Per-app estimated energy (`app_energy`): local time interval, process name (for example, `firefox` or `code`), attribution basis (`rapl_cpu`, `battery_cpu_share`, or `cpu_activity_only`), and numeric CPU time, optional read/write I/O byte counters (when readable on Linux), and estimated energy counters. Command-line arguments, window titles, URLs, and document or file paths are never collected or stored.
- Battery-health snapshots: design capacity, full-charge capacity, cycle count, health percentage.
- Desktop UI preferences (`preferences.json`): theme (`System`, `Light`, `Dark`) and language (`System`, `English`, `SimplifiedChinese`) settings only.

On Windows, data and preferences are stored in:

```
%LocalAppData%\WattLedger\wattledger.db
%LocalAppData%\WattLedger\preferences.json
```

On Linux, the default database is `$XDG_DATA_HOME/wattledger/wattledger.db`, falling back to `~/.local/share/wattledger/wattledger.db`, and UI preferences are stored in `$XDG_CONFIG_HOME/wattledger/preferences.json`, falling back to `~/.config/wattledger/preferences.json`. The desktop app and CLI share that platform's database. An explicit `--db` path overrides the default database location. On Linux, RAPL counters from `/sys/class/powercap/intel-rapl*` are read only when already readable by the current user; brightness and foreground-window tracking remain unavailable.

## What it does not do

- No network connections.
- No accounts, cloud sync, telemetry, analytics, or crash reporting.
- No kernel driver or privilege elevation.
- No collection of command-line arguments, window titles, URLs, file paths, documents, or browsing history.
- No uploading of data anywhere.

On Windows, the optional foreground context stored on battery samples is the **foreground process name** (for example, `msedge`) at each sample. For per-app estimated attribution on both Windows and Linux, WattLedger reads per-process CPU time deltas (plus optional readable `/proc/<pid>/io` counters on Linux) and records only the process name and numeric counters locally in `app_energy`. Neither feature collects command-line arguments, window titles, URLs, or document names. The Linux port does not collect foreground-window information.

## Deleting your data

Close WattLedger, then delete:

```
%LocalAppData%\WattLedger\
```

That removes the database, WAL files, `preferences.json`, and local logs. Exported CSV/JSON/Markdown files are separate and must be deleted by you.

On Linux, remove `$XDG_DATA_HOME/wattledger/` (or `~/.local/share/wattledger/`) for the database and logs, and `$XDG_CONFIG_HOME/wattledger/` (or `~/.config/wattledger/`) for `preferences.json`, after closing WattLedger. An explicitly selected `--db` path must be removed separately.

## Diagnostics

`wattledger diag` prints hardware and database information to the terminal. It can include:

- laptop battery device name and manufacturer; Windows diagnostics may also include a serial number if exposed by firmware;
- RAPL counter availability/values and process-sampler status;
- database path and table row counts (including `app_energy`).

Review the output before pasting it into a public issue. You can redact serial numbers and device paths.

## Third-party components

- `Microsoft.Data.Sqlite` / `SQLitePCLRaw` — MIT / Apache-2.0
- `Hardcodet.NotifyIcon.Wpf` — MIT
- `Spectre.Console` — MIT
- `System.Management` — MIT
- `Avalonia` — MIT
- `Avalonia.Wayland` / `NWayland` — MIT (pinned, patched `Avalonia.Wayland` 12.1.4 source build)
- `Tmds.DBus.Protocol` — MIT

See [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md) for the complete component and provenance notice. WattLedger does not bundle HWiNFO, MSI Afterburner, or any proprietary sensor SDK.

# Privacy

WattLedger is designed to work entirely on your machine.

## What it stores

- Battery samples: timestamp, percentage, remaining/full/design capacity, voltage, charge/discharge rate, AC state, optional RAPL power values, brightness, foreground process name, and battery device name. Values unavailable from the platform or hardware remain unavailable rather than fabricated.
- Session summaries: AC/charging/battery/standby segments, duration, energy, average/peak watts.
- Battery-health snapshots: design capacity, full-charge capacity, cycle count, health percentage.
- Per-application CPU aggregates and estimated energy (`app_cpu_samples`, `app_energy_estimates`, recorded when opt-in app tracking is enabled): per-minute executable/process names, CPU seconds, process counts, sampled window counts, and labelled model estimates (`estimated_wh`, energy source, model version). Command-line arguments, window titles, URLs, and document paths are never read or stored.
- User interface preferences (`preferences.json`): saved theme (`System` / `Light` / `Dark`) and display language (`System` / `English` / `SimplifiedChinese`).

On Windows, data and preferences are stored in:

```
%LocalAppData%\WattLedger\wattledger.db
%LocalAppData%\WattLedger\preferences.json
```

On Linux, the default database is `$XDG_DATA_HOME/wattledger/wattledger.db` (falling back to `~/.local/share/wattledger/wattledger.db`), and preferences are stored at `$XDG_CONFIG_HOME/wattledger/preferences.json` (falling back to `~/.config/wattledger/preferences.json`). The desktop app and CLI share that platform's database. An explicit `--db` path overrides the default. Unsupported Linux fields such as brightness and foreground process remain unavailable; Linux powercap energy domains (`/sys/class/powercap`) are read only when exposed and readable by the current user without elevated privileges.

## What it does not do

- No network connections.
- No accounts, cloud sync, telemetry, analytics, or crash reporting.
- No kernel driver.
- No reading of documents, browsing history, or personal files.
- No uploading of data anywhere.

On Windows, the optional process context is the **foreground process name** (for example, `msedge`) at each sample. It is stored locally and is not tied to window titles, URLs, or document names. The Linux port does not collect foreground-process information.

## Deleting your data

Close WattLedger, then delete:

```
%LocalAppData%\WattLedger\
```

That removes the database, WAL files, and local logs. Exported CSV/JSON/Markdown files are separate and must be deleted by you.

On Linux, remove `$XDG_DATA_HOME/wattledger/` (or `~/.local/share/wattledger/`) and `$XDG_CONFIG_HOME/wattledger/` (or `~/.config/wattledger/`) after closing WattLedger. An explicitly selected `--db` path must be removed separately.

## Diagnostics

`wattledger diag` prints hardware and database information to the terminal. It can include:

- laptop battery device name and manufacturer; Windows diagnostics may also include a serial number if exposed by firmware;
- RAPL counter values;
- database path and row counts.

Review the output before pasting it into a public issue. You can redact serial numbers and device paths.

## Third-party components

- `Microsoft.Data.Sqlite` — MIT
- `SQLitePCLRaw` — Apache-2.0
- `Hardcodet.NotifyIcon.Wpf` — MIT
- `Spectre.Console` — MIT
- `System.Management` — MIT
- `Avalonia` / `Avalonia.Wayland` (pinned patched backend) — MIT
- `NWayland` — MIT
- `Tmds.DBus.Protocol` — MIT

WattLedger does not bundle HWiNFO, MSI Afterburner, or any proprietary sensor SDK.

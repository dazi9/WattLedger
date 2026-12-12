# Methodology

WattLedger is an energy accountant, not a lab power analyzer. This document explains exactly what is measured, what is estimated, and where the error bars are.

## 1. What is measured

### Battery

WattLedger enumerates battery devices through SetupAPI (`GUID_DEVCLASS_BATTERY`) and opens each device with `CreateFile`. It then uses the standard Windows battery IOCTLs:

- `IOCTL_BATTERY_QUERY_TAG`
- `IOCTL_BATTERY_QUERY_INFORMATION` (`BatteryInformation`)
- `IOCTL_BATTERY_QUERY_STATUS`

The relevant fields are:

| Field | Unit | Meaning |
|---|---:|---|
| `Capacity` | mWh | remaining energy reported by the battery |
| `FullChargedCapacity` | mWh | current full-charge capacity |
| `DesignedCapacity` | mWh | design capacity |
| `Voltage` | mV | battery voltage |
| `Rate` | mW | charge/discharge rate (sign and availability vary by firmware) |
| `PowerState` | flags | online / charging / discharging |
| `CycleCount` | count | if the firmware exposes it |

`GetSystemPowerStatus` supplies the AC line state and a percentage fallback.

On Linux, battery entries are read from `/sys/class/power_supply`. Linux sysfs exports `energy_now`, `energy_full`, and `energy_full_design` in µWh; WattLedger divides by 1,000 to store mWh. `power_now` (µW) and `voltage_now` (µV) are converted to mW and mV. If only `current_now` (µA) and voltage are available, their product is converted to mW. Values that are absent, unreadable, unsupported, or invalid remain unavailable; they are not replaced with invented measurements. Some devices expose charge in µAh rather than energy, so energy capacity can remain unavailable even when a percentage is available.

### System power and RAPL

The battery discharge rate is the ground truth for total system power. On machines that expose it, the Windows **Energy Meter** performance counter set provides CPU package energy counters (RAPL):

- `RAPL_Package0_PKG` — package power
- `RAPL_Package0_PP0` — CPU cores
- `RAPL_Package0_PP1` — integrated GPU
- `RAPL_Package0_DRAM` — DRAM

The counters report **milliwatts**; WattLedger converts them to watts. Uncore is derived as:

```
uncore = max(0, package - cpu - gpu - dram)
```

On Linux, WattLedger checks `/sys/class/powercap/intel-rapl*` without elevating privileges. When the `energy_uj` and `max_energy_range_uj` files are readable by the current user, it reads package, core (`PP0`), uncore, and DRAM energy counters, differentiates consecutive readings over elapsed time to derive watts, and accounts for counter wrap-around using `max_energy_range_uj`. On most unprivileged Linux kernels, `powercap` energy files are restricted to `root` by default; when access is denied or domains are absent, WattLedger cleanly reports Linux RAPL as unavailable rather than failing or fabricating values.

RAPL is a hardware energy counter, not a model. It still has limitations: it covers the CPU package, not the display, SSD, Wi-Fi, VRM losses, or the rest of the platform. That is why the battery discharge rate remains the primary total.

### Display brightness and foreground process

Brightness is read from `root\wmi` `WmiMonitorBrightness` at most once per minute. The foreground process is read from `GetForegroundWindow` / `GetWindowThreadProcessId`. Neither is used as an energy source; they remain contextual metadata on Windows (unavailable on Linux), while per-app estimated attribution uses per-process CPU time deltas (see Section 8).

## 2. Sampling

- **5 seconds** while on battery.
- **30 seconds** while on AC.
- A sample is written to SQLite immediately; sessions are upserted on every sample so a crash does not lose the whole session.
- The sampler is event-driven at transitions: AC plug/unplug changes the next interval, and the WPF app receives `PowerModeChanged` suspend/resume notifications.

## 3. Energy integration

For consecutive samples `i-1` and `i`:

```
P_i = net battery discharge power in watts
    = +discharge_watts, if discharging
    = -charge_watts,    if charging

E_interval = ((P_(i-1) + P_i) / 2) * Δt_hours
```

This is trapezoidal integration of the instantaneous rate. It is more responsive than using only the battery percentage, and it captures short load spikes that a 1% capacity step would miss.

### Calibration and fallback

Battery firmware is noisy. WattLedger keeps the coulomb counter as a cross-check:

```
E_capacity = (RemainingCapacity_(i-1) - RemainingCapacity_i) / 1000
```

- If the integrated power is non-zero, it is used for the session.
- If the firmware reports no rate (common on some laptops), the capacity delta is used.
- At the end of a session, the reported energy can be compared with the capacity delta; large disagreements usually mean the firmware’s rate is stale or scaled incorrectly.

The current release does not silently apply a fudge factor. The raw integrated value is stored; the methodology is visible and testable.

## 4. Session state machine

Each sample belongs to one of:

| Type | Meaning |
|---|---|
| `AC` | plugged in, not charging (battery full or charge paused) |
| `Charging` | plugged in and charging |
| `Battery` | on battery, actively sampling |
| `ModernStandby` | historical Windows classification for a sampling gap longer than 60 seconds |
| `SleepGap` | Linux positive sampling gap confirmed by observed logind suspend/resume events, including gaps of 60 seconds or less; unconfirmed gaps require more than 60 seconds and are marked inferred |

A session closes when the type changes or when the sampler detects a gap. The interval at a transition is assigned to the previous state, which is conservative for AC/battery switches.

On Linux, `status=Charging` is evidence of external power and takes precedence over an AC/USB supply reporting `online=0` or no readable `online` value. Both the device online flag and aggregate AC state reflect this, so charging samples form `Charging` sessions and count toward AC time.

Linux session tracking deliberately requires a present system battery and evidence of charging, discharging, or external power. If firmware reports `Full`, `Not charging`, or `Unknown` without a readable online supply indicating external power, the power source is ambiguous. WattLedger stores an `Unknown` sample, closes the current session at the last known sample, and clears session continuity. When the state becomes known again, a new session starts; no active, AC, or sleep energy is inferred across the unknown interval. The raw battery percentage and available capacities are still recorded. `Full` or `Unknown` with `online=1` continues an `AC` session. This conservative policy can leave gaps in session history on firmware that omits both power-source signals.

### Standby accounting

On Windows, Modern Standby can suspend the app process. When sampling resumes, WattLedger sees a time gap and preserves the existing `ModernStandby` session type and threshold of more than 60 seconds. On Linux, an event-confirmed positive gap uses `SleepGap` even when it is 60 seconds or less. If both logind suspend and resume events are received, the session note records the event-confirmed pair; if the system bus is unavailable or an event is missed, only gaps longer than 60 seconds are classified as inferred `SleepGap` sessions. Timestamps alone do not prove the machine suspended. Gap energy is computed from remaining-capacity deltas, not guessed idle wattage:

```
E_standby = (capacity_before - capacity_after) / 1000
```

This is why standby drain is reported separately and is not mixed into active-use averages. If the machine was fully off and the battery did not change, the session reports approximately zero.

The sampler must have capacity readings before and after a gap to calculate a capacity delta. The current session schema stores gap energy as a numeric value: missing capacity is represented as `0 Wh`, the same value used for an unchanged capacity. Therefore `0 Wh` does not prove there was no drain; consult the nullable start/end capacity fields and the session note (`battery energy unavailable`). Report summaries flag standby energy as partial if one or more included standby sessions have missing capacity. A logind event pair confirms a suspend/resume transition but cannot recover battery measurements during the interval.

## 5. Reports

- **Active Wh** — positive energy from `Battery` sessions.
- **Standby Wh** — positive energy from Windows `ModernStandby` and Linux `SleepGap` sessions. Linux session notes distinguish an observed logind suspend/resume pair from an inferred timestamp gap. If gap capacity is missing, the report marks standby energy as partial.
- **Charged Wh** — absolute value of negative energy from `Charging` sessions.
- **Average active watts** — active Wh / active hours.
- **Average standby watts** — standby Wh / standby hours.
- **Battery health** — `FullChargedCapacity / DesignedCapacity`, if both are known.

Daily reports use the local calendar day as a half-open interval `[local midnight, next local midnight)`. Sessions and `app_energy` intervals that cross midnight are clipped to each day and their duration, CPU/I/O, energy, and capacity values are prorated; an interval is never counted in full on two days. The next midnight is resolved independently from the current one so daylight-saving days are 23 or 25 hours long. The underlying ledger still stores each sample, session, and `app_energy` row once; only the day view is split. `wattledger today`, `wattledger report`, and Markdown/JSON exports include a compact per-app estimated summary when `app_energy` data exists for the period.

Timestamps are stored as UTC milliseconds. The UI and Markdown report convert to local time; CSV exports both `timestamp_local` and `timestamp_utc`.

### Interactive chart range estimates

The Linux chart supports dragging between recorded points or entering two local times to select a range. Calculations use the original timestamped power readings, independent of the reduced points drawn at the current zoom level. Readings with duplicate timestamps use the last value while preserving any sleep-gap boundary.

For each continuous pair of readings, power at the selected boundaries is linearly interpolated and energy is integrated by the trapezoidal rule. Positive power contributes to discharged Wh; negative power contributes to charged Wh. A segment that crosses zero is split at that crossing so charging and discharging are calculated separately. Net Wh is discharged Wh minus charged Wh.

Intervals with missing or non-finite power at either endpoint, gaps longer than 60 seconds, and recorded sleep-gap boundaries (including event-confirmed gaps of 60 seconds or less) are excluded. The chart does not extrapolate outside recorded data. **Coverage** is the included duration divided by the selected duration; **average watts** is net Wh divided by the included hours. With no included interval, average watts is unavailable; zero accumulated Wh does not establish that no energy was used.

These are power-rate estimates. They do not apply the ledger's capacity-delta fallback or standby accounting, so selected-range energy can differ from ledger totals for the same times.

## 6. Known error sources

1. **Firmware rate is not a lab shunt.** Some laptops report rate in coarse steps, some report zero while charging, and some use a sign convention that differs from the Windows documentation. WattLedger uses the power-state flags and falls back to capacity deltas.
2. **Capacity is quantized.** Many batteries update `RemainingCapacity` in 1% steps. Over a 5-second interval this can look like zero change; over minutes it is useful for calibration.
3. **RAPL is package-only.** It does not include the display, storage, network, or VRM losses. Use it for breakdown and trends, not as the total.
4. **Sampling gaps can be ambiguous.** A gap over 60 seconds retains Windows `ModernStandby` for compatibility. Linux notes a confirmed suspend/resume only when both logind events are observed and accepts any positive gap, including 60 seconds or less; unconfirmed gaps require more than 60 seconds and remain inferred. A paused process or scheduling delay can also cause an inferred gap. If capacity is missing, the existing session schema stores 0 Wh, but the note and report mark energy as unavailable/partial.
5. **Per-app energy is an estimate, not a measured per-app wattage.** Operating systems do not expose exact per-process power meters without drivers or hardware instrumentation. CPU-time-share attribution cannot isolate per-process GPU, display backlight, DRAM bandwidth, storage, network, or voltage-regulator costs, and short-lived processes that exit between samples are unobserved. Those costs remain in **Unattributed / platform**. When RAPL is unavailable on battery (`battery_cpu_share`), total battery discharge is apportioned by active CPU time share, which can over-attribute CPU-active apps during display- or GPU-dominated workloads. Every CLI table, export, and desktop view labels the attribution basis explicitly.

## 7. Validation

The project's test suite covers:

- trapezoidal integration, including one-sided samples and charging;
- capacity-delta fallback;
- session transitions between AC, charging, battery, and standby;
- per-app CPU-share attribution bases, PID-reuse handling, gap resets, and midnight clipping;
- close/flush behavior.

For hardware validation, compare a controlled run against:

- `powercfg /batteryreport` capacity change over the same interval;
- a USB-C power meter on the charger input (for charging power);
- a fixed workload (video loop, fixed brightness) over 30–60 minutes.

If your laptop reports strange numbers, run:

```powershell
dotnet run --project src/WattLedger.Cli -- diag
```

and open an issue with the output (review it for personal data first).

## 8. Per-app estimated attribution

WattLedger v0.3.0 implements conservative, local-only per-app estimated energy attribution without kernel drivers or elevated privileges.

### Process sampling

Process CPU counters are sampled on the same cadence as the system sampler:

- **Linux:** reads aggregate active CPU ticks from `/proc/stat` and per-process `utime + stime` plus process start-time ticks from `/proc/<pid>/stat` (parsing `comm` via the final `)` so process names containing spaces or parentheses are handled safely). Pairing `(pid, start_time_ticks)` detects PID reuse so a recycled PID never produces a bogus CPU delta. Optional read/write byte counters from `/proc/<pid>/io` are read when permitted for the current user and omitted cleanly when access is denied.
- **Windows:** reads system CPU times via `GetSystemTimes` and per-process CPU time via `Process` APIs, guarding against PID reuse and gracefully skipping protected system processes that cannot be queried without admin rights.
- **Data stored:** only process names and numeric CPU, I/O, and estimated energy counters are stored locally in the SQLite `app_energy` table. Command-line arguments, window titles, URLs, and document or file paths are never collected.

### Attribution bases

Each interval is assigned one explicit attribution basis; bases are never silently mixed or presented as measured per-app wattage:

1. **`rapl_cpu`** — used when CPU package core RAPL (`PP0`) is readable (Windows Energy Meter or Linux `/sys/class/powercap/intel-rapl*` when readable by the current user). Let `E_cpu` be the interval's CPU package energy (`PP0`, in Wh), `Δcpu_app` be the summed active CPU time delta for an application name during the interval, and `Δcpu_system_active` be the system active CPU time delta:

   ```
   share_app = Δcpu_app / max(Δcpu_system_active, Σ Δcpu_app)
   E_app     = E_cpu * share_app
   ```

   Taking `max(Δcpu_system_active, Σ Δcpu_app)` keeps summed app shares within 100% even if per-process reads skew slightly against the system counter. Display, GPU, DRAM, uncore, storage, network, VRM losses, kernel/idle work, and short-lived or unobserved processes remain in **Unattributed / platform**.
2. **`battery_cpu_share`** — used on battery (`Battery` state) when RAPL is unavailable (the default on unprivileged Linux kernels where `powercap` is root-only). Total battery discharge energy `E_battery` for the interval is apportioned by the same active CPU share:

   ```
   share_app = Δcpu_app / max(Δcpu_system_active, Σ Δcpu_app)
   E_app     = E_battery * share_app
   ```

   Results are explicitly labeled as a **battery CPU-share estimate** rather than measured app wattage or RAPL CPU energy. Kernel, idle, and short-lived/unobserved process shares remain in **Unattributed / platform**.
3. **`cpu_activity_only`** — used on `AC` or `Charging` when RAPL is unavailable. WattLedger records measured CPU activity without fabricating watt-hours.

### Reconciliation, gaps, and day boundaries

- **Unattributed / platform bucket:** for every interval with an energy budget (`rapl_cpu` or `battery_cpu_share`), the remainder `max(0, E_budget - Σ E_app)` is explicitly retained in **Unattributed / platform** so per-app estimates plus the unattributed bucket reconcile cleanly against the interval's energy total.
- **Gap and state resets:** sampling gaps longer than 60 seconds, suspend/resume boundaries (`ModernStandby` / `SleepGap`), and `Unknown` power states reset process-sampler continuity and emit zero attributed rows for the gap.
- **Midnight clipping:** daily summaries (`wattledger apps`, `today`, `report`, and the desktop `Apps (estimated)` view) clip midnight-crossing `app_energy` rows to `[local midnight, next local midnight)` and prorate duration, CPU/I/O counters, and estimated Wh proportionally, matching `SessionSlicer`.
- **Current boundary:** per-process GPU engine counters are not yet attributed; GPU draw remains in **Unattributed / platform**. All CLI output, exports, and desktop views label per-app values **estimated** alongside their attribution basis.

This design is deliberately conservative: a transparent estimate with an explicit basis and unattributed remainder is better than a fabricated precise number.

# Changelog

All notable changes to WattLedger are documented here. The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project follows [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [0.3.0] - 2026-12-12

### Added

- Per-app estimated energy attribution across Core, Linux, and Windows:
  - Samples per-process CPU time deltas without root/admin rights or kernel drivers: Linux reads `/proc/stat`, `/proc/<pid>/stat` (tracking start-time ticks to detect PID reuse and safely parsing process names containing spaces or parentheses), and optional `/proc/<pid>/io` where readable; Windows reads `GetSystemTimes` and process CPU time via `Process` APIs while skipping protected system processes cleanly.
  - Stores only process names and numeric CPU, I/O, and estimated energy counters locally in a new SQLite `app_energy` table — no command-line arguments, window titles, URLs, or document paths.
  - Separates three explicit attribution bases that are never silently mixed: `rapl_cpu` (apportioning CPU package RAPL `PP0` by active CPU share while keeping display, GPU, DRAM, uncore, storage, network, VRM, and unobserved/short-lived work in `Unattributed / platform`), `battery_cpu_share` (apportioning battery discharge by active CPU share when RAPL is unavailable on battery, with kernel/idle/short-lived work in `Unattributed / platform`), and `cpu_activity_only` (recording measured CPU activity on AC/Charging when RAPL is unavailable without fabricating watt-hours).
  - Resets attribution continuity across sampling gaps (`> 60s`), suspend/resume boundaries, and `Unknown` power states, and clips/prorates midnight-crossing `app_energy` intervals to local calendar days matching `SessionSlicer`.
- Linux unprivileged RAPL reader (`/sys/class/powercap/intel-rapl*`) automatically reading package, core, uncore, and DRAM energy counters with wrap-around handling when readable by the current user, and cleanly reporting unavailable when permission is denied.
- CLI: `wattledger apps [--date yyyy-MM-dd] [--all] [--top N] [--csv <path>]` command; compact `Top apps (estimated)` summaries in `today` and `report` when data exists; `app_energy` row counts and process-sampler status in `diag`; per-app estimated entries in Markdown and JSON exports.
- Desktop (Linux Avalonia and Windows WPF): compact two-view toggle in the ledger card (`Today's ledger` | `Apps (estimated)`) with live English / Simplified Chinese localization, attribution-basis caption, and explicit `Unattributed / platform` row.
- Native Wayland backend on Linux (PR #10, Avalonia 12.1.4): `--backend auto|wayland|x11` option, `WATTLEDGER_BACKEND` environment variable, explicit Wayland/EGL runtime dependencies in the `.deb` package, and actionable backend startup errors.
- Native Wayland two-finger touchpad pinch support via a pinned, source-built Avalonia backend (`third_party/Avalonia.Wayland/`, confirmed on local Ubuntu 24.04 GNOME Wayland), plus Windows Ctrl+wheel and touch gesture scaling sharing bounded scale conversion.
- Live English / Simplified Chinese desktop localization with a saved `System` mode in `preferences.json` and live chart, ledger, tray, and error-context updates.
- Complete Simplified Chinese documentation (`README.zh-CN.md`) alongside rewritten positioning and technical documentation in `README.md`.
- Chart boundary status on Windows matching Linux ("At the earliest recorded data", "At the latest recorded data", "All today's data fits; zoom in to pan", "Earlier and later data available").
- Headless chart test covering the click/drag follow-live rule; state-machine test documenting that drag-origin panning keeps follow-live until the control stops it.
- Offline `--manifest-only` verification mode in `third_party/Avalonia.Wayland/verify-source.py`.

### Changed

- Compact desktop controls: Pan/Select selector, zoom, follow-live, and More menu; collapsible manual selection and one Application menu for less frequent actions.
- A plain click in pan mode no longer pauses follow-live on either desktop; the first actual drag movement pauses it, and the Windows and Linux charts share this rule.
- Manually entered selection ranges crossing midnight are rejected with an explicit same-day explanation on both desktops (previously Linux rejected them with a generic message and the limitation was undocumented).
- The Linux chart now delegates its viewport, follow-live, and selection transitions to the shared `ChartInteractionState`; the platform control only translates pointer/keyboard events and renders the result.
- Daily report boundaries use timezone-aware local midnights, so daylight-saving days are 23 or 25 hours long instead of always 24.
- Release packaging (`tools/package-linux.sh` and `.github/workflows/package.yml`): stamps release versions into published binaries, supports `--version` / `WATTLEDGER_VERSION` override in `package-linux.sh`, strips/disables `.pdb` debug symbols from release packages, and bundles `LICENSE` and `THIRD_PARTY_NOTICES.md` into release `.zip` archives.

### Fixed

- Windows: the chart no longer rebuilds pens and looks up theme resources on every rendered frame (render assets are cached per layout and frozen); system-preference changes unrelated to appearance no longer re-apply the theme; post-await startup logic stays inside the guarded startup path; logoff/shutdown run the same stop path as an explicit exit; waiting for report/export work on exit is bounded to 5 seconds; `ExitApplication` can no longer skip `Shutdown` when cleanup throws.
- Linux: hover movement only repaints when the hovered sample changes; horizontal wheel panning clamps large deltas the same way zooming does.
- Theme preference saving tolerates unreadable settings files on all platforms and documents the non-atomic overwrite boundary on Unix.
- Daily reports and daily summaries clip sessions at local midnight and prorate duration, energy, and capacity values, so a session crossing midnight is no longer counted in full on both days or attributed entirely to its start date.
- `GetSamples(..., maxPoints)` now returns at most the requested number of samples and keeps the first and last points.

## [0.2.0] - 2026-10-24

### Added

- Initial Linux CLI and GNOME desktop packaging, build, and migration documentation.
- Linux battery readings from sysfs with unit conversion and `SleepGap` compatibility; session notes distinguish observed logind suspend/resume pairs from timestamp-inferred gaps, and reports flag unavailable standby energy. See the Linux port plan for scope and validation status.
- Interactive power chart analysis on Linux and Windows: pan, zoom, hover inspection, click/drag selection with statistics, follow-live viewport, keyboard navigation and horizontal-wheel panning; chart math and the interaction state machine are shared in `WattLedger.Desktop` as UI-free code with platform-independent unit tests.
- Shared light, dark and system-following themes across the Linux and Windows desktops.
- Windows sampler startup tests, including tray lease conflict scenarios.
- CI/CD: required `dotnet format` lint gate on `main`, test-only CI jobs per platform, a tag-triggered package workflow (win-x64 CLI/desktop, linux-x64 CLI/desktop, Debian package, SHA-256 checksums) and draft releases with manual publishing.

### Changed

- Repository normalized to `.editorconfig` formatting (LF line endings, no BOM) and pinned with `.gitattributes`.
- CI no longer publishes artifacts on every push; publishing moved to the package workflow (tags or manual dispatch).

### Fixed

- Sampler state and tray startup failures on Windows; Linux chart analysis corrections.
- Report refresh and CSV export are guarded against running during window shutdown.

## [0.1.0] - 2026-10-20

### Added

- Native Windows battery reader via SetupAPI and battery IOCTLs:
  - remaining/full/design capacity in mWh;
  - charge/discharge rate in mW;
  - voltage, power state, and cycle count when exposed.
- Windows `Energy Meter` / RAPL reader for package, CPU, GPU, and DRAM power.
- Energy accounting engine:
  - trapezoidal integration of net battery power;
  - coulomb-counter fallback;
  - AC / charging / battery / Modern Standby session state machine;
  - standby energy from capacity delta across sleep gaps.
- SQLite storage in WAL mode with sample, session, and battery-health tables.
- CLI:
  - `status`, `watch`, `today`, `report`, `export` (CSV/JSON/Markdown), `diag`, `init`;
  - `--db` to use an alternate database.
- WPF tray application:
  - live power, battery, time-left and today cards;
  - daily power/battery chart;
  - session ledger;
  - CSV and Markdown export;
  - open data folder;
  - optional start with Windows;
  - dark title bar and tray icon.
- Documentation:
  - methodology and error sources;
  - privacy statement;
  - supported hardware list;
  - contributing guide, code of conduct, security policy;
  - synthetic demo-data generator (`tools/seed-demo.py`).
- Unit tests for energy integration and session transitions.
- GitHub Actions build/test workflow.

### Known limitations

- System-level accounting only; per-app attribution is planned for v0.2.
- Standby sessions are only reconstructed if WattLedger was running before and after the sleep.
- Some laptop firmware exposes no battery rate or cycle count.
- RAPL / `Energy Meter` availability varies by CPU and firmware.
- Windows x64 only in v0.1.

# Changelog

All notable changes to WattLedger are documented here. The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project follows [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [0.2.1] - 2027-01-01

### Added

- English / Simplified Chinese desktop language selection with a saved System mode and live chart, ledger, tray and error-context updates.
- Native Wayland pointer-gestures pinch support through a pinned source-built Avalonia backend; fractional wheel and Windows native zoom translation share bounded scaling.

- Chart boundary status on Windows matching Linux ("At the earliest recorded data", "At the latest recorded data", "All today's data fits; zoom in to pan", "Earlier and later data available").
- Headless chart test covering the new click/drag follow-live rule; state-machine test documenting that drag-origin panning keeps follow-live until the control stops it.
- Automated release pipeline: changelog extraction and version checks, main-ancestry verification, both release test suites, PDB-free self-contained publishes, bundled license/notices, a per-user Windows installer (`wattledger-setup-win-x64.exe`), Debian version checks and a single checksum-verified `release-bundle`; stable tags on `main` publish automatically while PR and manual package runs remain read-only. See `docs/releasing.md`.
- Offline `verify-source.py --manifest-only` check in CI for the pinned Avalonia.Wayland sources and patch.
- Demo seeder now populates per-minute app CPU and energy-estimate tables; a Chinese bug-report issue template was added.

### Changed

- Compact desktop controls: Pan/Select selector, zoom, follow-live and More menu; collapsible manual selection and one Application menu for less frequent actions.

- A plain click in pan mode no longer pauses follow-live on either desktop; the first actual drag movement pauses it, and the Windows and Linux charts share this rule.
- Manually entered selection ranges crossing midnight are rejected with an explicit same-day explanation on both desktops (previously Linux rejected them with a generic message and the limitation was undocumented).
- The Linux chart now delegates its viewport, follow-live and selection transitions to the shared `ChartInteractionState`; the platform control only translates pointer/keyboard events and renders the result.
- Daily report boundaries use timezone-aware local midnights, so daylight-saving days are 23 or 25 hours long instead of always 24.
- Linux packaging accepts `--version` / `WATTLEDGER_VERSION`, strips PDB files and accepts `libicu78` for Ubuntu 26.04. Container CI jobs retry apt operations and only switch to HTTPS mirrors when CA roots already exist.
- `tools/update-local.ps1` takes an exclusive deploy lock so overlapping manual and scheduled runs cannot race, while non-lock I/O failures still fail the run.

### Fixed

- Windows: the chart no longer rebuilds pens and looks up theme resources on every rendered frame (render assets are cached per layout and frozen); system-preference changes unrelated to appearance no longer re-apply the theme; post-await startup logic stays inside the guarded startup path; logoff/shutdown run the same stop path as an explicit exit; waiting for report/export work on exit is bounded to 5 seconds; `ExitApplication` can no longer skip `Shutdown` when cleanup throws.
- Linux: hover movement only repaints when the hovered sample changes; horizontal wheel panning clamps large deltas the same way zooming does.
- Theme preference saving tolerates unreadable settings files on all platforms and documents the non-atomic overwrite boundary on Unix.
- Daily reports and daily summaries clip sessions at local midnight and prorate duration, energy and capacity values, so a session crossing midnight is no longer counted in full on both days or attributed entirely to its start date.
- `GetSamples(..., maxPoints)` now returns at most the requested number of samples and keeps the first and last points.
- Package-fallback energy attribution no longer counts `package-*` domains or their child domains (for example DRAM and uncore) again in `RemainderWh`; unrelated readable domains stay in the remainder.
- Per-minute app energy rows keep core-level and package-fallback windows separate instead of mixing their energy under the first source seen.
- The Linux smoke test now resolves the CLI binary correctly and exercises `--help`, `status` and `apps-report`; the demo seeder uses CPU RAPL watts and no longer duplicates segment-boundary minutes.
- Windows capacity aggregation now returns unavailable when any enumerated battery pack fails to report a field, while a real zero remaining charge still counts as valid.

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

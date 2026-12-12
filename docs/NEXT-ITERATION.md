# Desktop iteration status and next scope

Updated 2026-12-12. Release **v0.3.0** delivers per-app estimated energy attribution, unprivileged Linux powercap RAPL support, release packaging hardening, and consolidates the native Wayland, touchpad pinch, and localization work.

## Delivered work

| Area | Implementation and evidence |
|---|---|
| Chart navigation | [PR #4](https://github.com/dazi9/WattLedger/pull/4): default Pan mode, Select mode, horizontal-wheel panning, follow-live/paused ranges and shared chart calculations. |
| Appearance | [PR #5](https://github.com/dazi9/WattLedger/pull/5): persistent System / Light / Dark on Linux and Windows. |
| Windows parity | [PR #6](https://github.com/dazi9/WattLedger/pull/6): shared chart analysis, signed power, background reports/exports and startup/exit behavior. |
| Follow-up correctness | [PR #8](https://github.com/dazi9/WattLedger/pull/8) and [PR #9](https://github.com/dazi9/WattLedger/pull/9): review fixes, local-day report boundaries and a shared chart interaction state machine used by both desktops. |
| Native Linux backend | [PR #10](https://github.com/dazi9/WattLedger/pull/10): Avalonia 12.1.4, explicit auto/Wayland/X11 selection, Wayland/EGL `.deb` dependencies and actionable startup errors. Native Wayland startup and continued sampling were checked on Ubuntu 24.04.5 GNOME with `DISPLAY` removed. |
| Touchpad & zoom input | Shared bounded gesture scaling, fractional/Ctrl-axis scroll, and native Wayland two-finger touchpad pinch via pinned source-built `third_party/Avalonia.Wayland` (confirmed on local Ubuntu 24.04 GNOME Wayland on 2026-10-27; other compositors/devices unverified), plus Windows Ctrl+wheel and touch gesture scaling (targeted decoder/state checks and cross-build pass; physical Windows input remains unverified). See [Linux touchpad input](touchpad-input.md) and [Windows input](windows-touchpad.md). |
| Localization & compact UI | [PR #15](https://github.com/dazi9/WattLedger/pull/15) and [PR #16](https://github.com/dazi9/WattLedger/pull/16): rewritten English `README.md`, complete `README.zh-CN.md`, saved System / English / 简体中文 desktop localization (`preferences.json`) with live updates, compact chart toolbar, collapsible manual selection and Application menu. See [language and interface](app-localization.md). |
| Per-app estimated attribution (v0.3.0) | Cross-platform per-process CPU time sampling without drivers or admin rights (`/proc` on Linux, `GetSystemTimes` + `Process` APIs on Windows), local SQLite `app_energy` storage (process names + numeric counters only), three explicit attribution bases (`rapl_cpu`, `battery_cpu_share`, `cpu_activity_only`) with `Unattributed / platform` reconciliation, gap resets, midnight clipping, CLI `wattledger apps` + `today`/`report`/`diag`/export integration, and Desktop `Today's ledger` \| `Apps (estimated)` toggle. See [methodology](METHODOLOGY.md). |
| Linux powercap RAPL (v0.3.0) | Unprivileged `/sys/class/powercap/intel-rapl*` reader for package, core, uncore and DRAM energy counters with wrap-around handling when readable by the current user, cleanly reporting unavailable when root-only. |
| Release packaging & verification (v0.3.0) | Version override (`--version` / `WATTLEDGER_VERSION`) and `.pdb` stripping in `tools/package-linux.sh`, disabled `.pdb` symbols and bundled `LICENSE` + `THIRD_PARTY_NOTICES.md` in release `.zip` archives (`package.yml`), and offline `--manifest-only` verification in `third_party/Avalonia.Wayland/verify-source.py`. |

Build/test CI on Windows, Ubuntu 24.04 and Debian 12/13 does not certify all hardware, compositor, GPU, portal or gesture combinations. Real suspend/resume, controlled battery rundown, physical Windows touch/tray interaction, and additional Linux distributions remain distinct validation work.

## Architecture retained

Keep the .NET measurement/storage core and the UI-free `WattLedger.Desktop` presentation sources (chart math/state, gesture scaling, `AppEnergyFormatter`, localization, dashboard loading, and preferences). Linux uses Avalonia; Windows retains its WPF shell. Shared calculations and state transitions belong in the shared sources, while platform controls translate native input and render the results.

The selected Linux path is Avalonia's native Wayland backend rather than a separate Qt frontend. Upstream still labels it experimental. Auto mode can use `UseWaylandWithFallback()` when an X11 display is available; explicit `UseWayland()` does not silently change protocols. Keep the explicit X11 compatibility entry point. Direct Wayland protocol support does not imply Qt/GTK native widgets. See [backend configuration](linux-display-backends.md).

Preserve WattLedger's core invariants: zero kernel drivers, zero admin/root requirements, zero network/telemetry, never fabricate unavailable sensor readings, and always label per-app energy explicitly as estimated with its attribution basis.

## Next scope and remaining candidates

- **Per-process GPU attribution:** incorporate per-process GPU engine counters where exposed by the OS so GPU-heavy apps are not left solely in `Unattributed / platform` or approximated only by CPU share.
- **Historical / multi-day chart navigation:** previous-day selection, multi-day range views, and selection export in the desktop UI (single-day charts are current; the CLI handles historical dates).
- **Standby and discharge alerts:** optional local notifications for abnormal standby drain or discharge spikes without background network services.
- **Wider distro, compositor, and hardware validation:** physical Windows touchpad and WPF visual/tray checks, real Linux suspend/resume accounting, controlled battery-rundown calibration across more laptop models, KDE and additional Wayland compositors, additional packaging formats, and ARM64 support.

Small non-blocking follow-ups remain tracked in [known issues](KNOWN-ISSUES.md).

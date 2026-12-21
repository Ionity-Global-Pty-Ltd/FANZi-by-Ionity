# FANZi by Ionity — Project Status: v12.0.0 Professional Edition (PREVIEW — local only, not published)

Saved 2026-12-21 · © Ionity Global (Pty) Ltd · proprietary, not open source · https://www.ionity.co.za

## v12.0.0 — Professional yet sleek (preview for review)

| Area | State |
|------|-------|
| Instrument dials | Three matched Dashboard gauges: same 170 px diameter, 12 px ring thickness, typography and accent language. Spinning rainbow aura and heavy glow dialled back to a soft halo; five major scale ticks inherit the dial's accent colour plus a fine inner hairline ring; smaller tip beacon; health grade is now a calm glass chip |
| Heading flare | Page headings (`h1` in Tools, Network, Power, Cleaner, Tasks, Bench, RGB Studio, Fans) are 25 px luminous ice-white→cyan gradient text with a glowing 76 px flare bar underneath (`HeadingFlareBrush`, `Border.h1-flare`) |
| Logs & Diagnostics (local only) | New Settings card: local diagnostic log switch, log detail dropdown (All / Warnings & Errors / Errors only), retention dropdown (3 / 7 / 14 / 30 days), local telemetry snapshots toggle + KB budget, filter chips, viewer, *Save Local Snapshot*. `AppLog.Enabled / MinimumLevel / RetentionDays` are driven from these settings; Firebase/cloud sharing toggle removed and uploads disabled |
| Quick Overlay button | Title-bar *Overlay* button (same as Ctrl+O), lights up while the mini overlay is visible |
| Title bar | Centred tagline auto-hides below 1300 px so it never collides with the thermal chip / Overlay / Gear |
| Version | 12.0.0 (app, installer csproj, Inno script, MSIX default 12.0.0.0, About card, README, Store listing) |
| Tests | Unit tests pass; normal-state render harness pass |
| Installer (normal EXE) | `dist/FANZi-by-Ionity-Setup-v12.0.0-win-x64.exe` (52 MB) built with Inno Setup 6.7.3 from `publish/win-x64` (v12.0.0 unpacked) and signed with the Ionity Global code-signing certificate (SHA256 `7B48213C716312C2A0969D6CF0C0A5AA24BBD2D1CBAF3A081BD62DC18F7C5473`) |
| MSIX (Store) | `dist/msstore/FANZi-by-Ionity-v12.0.0.0-win-x64.msix` (58 MB, SHA256 `C4E708087E1FBDA33E2C0909958505777F100EBFDBE6D18F5A13C4101BEEF090`) |
| Distribution | Local preview only — **not** pushed to GitHub, **not** uploaded to Microsoft Store |

## MSIX / Microsoft Store notes

- `packaging/msstore/package-msix.ps1` builds the Store package (`dist/msstore/FANZi-by-Ionity-v12.0.0.0-win-x64.msix`) using Windows SDK `makeappx.exe`; Partner Center signs it. The Package Name / Publisher defaults in the script should match Partner Center → Product management → Product identity.
- Microsoft Store is upload-by-package (a new `.msix` per submission, version must increase). GitHub is separate: releases/updates for the direct-download exe. Uploading once does not update the Store listing automatically.

## Earlier releases (local history)

- v11.0.0 — Automation Center, 22 languages (10 main global fully translated), tab icon watermarks, RGB + dropdown fixes.
- v11.1.0 — subtle mouse light, larger glass-chip tabs with compact breakpoint, Dashboard Automation quick-add bar.
- v11.2.0 — fixed running-border glow (8 px subtle halo, rounded glow arcs), larger 92×62 IONITY logo, 78 px title bar.

## Still open (needs a person in Partner Center / release)

1. Review the v12.0.0 preview screenshots.
2. Push to GitHub when approved.
3. Upload the v12 `.msix` on the Packages page of the current Store submission.
4. Store images / descriptions (`packaging/msstore/STORE-LISTING.md`), pricing, privacy URL, then submit.

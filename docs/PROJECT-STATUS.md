# FANZi by Ionity — Project Status: v13.0.0 Browser & Network Care (PREVIEW — local only, not published)

Saved 2026-12-21 · © Ionity Global (Pty) Ltd · proprietary, not open source · https://www.ionity.co.za

## v13.0.0 — new Browser & Network Care tab (preview for review)

| Area | State |
|------|-------|
| Browser tab | 13th tab after Settings, hideable in Settings → Modular Sections (`ShowBrowserTab`, `SettingsTabIndex` stays 11, `BrowserTabIndex = 12`). Studios trigger moved to the title bar so 13 tabs fit at 1400 px (large) and 1100 px (compact). `Views/BrowserView.axaml` + `ViewModels/BrowserViewModel.cs` + `Services/BrowserGuardService.cs` |
| Launcher | Detected browsers dropdown (default first), URL / search bar (DuckDuckGo fallback, rejects javascript:/file:/data:), Home, Windows Default, default apps settings, saved Home URL and pinned quick links; persisted in AppSettings |
| Profiles, extensions & audit | Chromium/Edge/Chrome/Brave/Vivaldi/Opera + Firefox profile detection, cookie/history/cache/site-data sizes, extension list from manifests, open profile/extensions folder |
| Cookies / Cookie Guard | Export cookies to Documents\FANZi\BrowserExport; **Copy cookies export** exports and copies the folder path to the clipboard; Cookie Guard auto-backup before wipes to %APPDATA%\FANZi\browser-guard\backups; Restore latest backup; Clear cookies / history / caches & sockets / site data; Wipe everything (bookmarks, passwords & downloads untouched) |
| Ads & filters | Windows hosts-file blocker between `# FANZi AdBlocker BEGIN/END` markers, 56 built-in ad/tracker domains + custom domain chips, toggle / apply / reset; admin required |
| DNS & network repair | DNS presets (Automatic, Cloudflare, Google, Quad9, AdGuard, OpenDNS) applied to the active adapter via netsh; Flush DNS; Renew IP; Reset network stack (Winsock, TCP/IP, WinHTTP proxy, DNS cache) |
| Local history | Pages opened from the tab (30 max), copy list or clear — kept in local settings only |
| Version | 13.0.0 (app, installer csproj, Inno script, MSIX default 13.0.0.0, About card, README, Store listing) |
| Tests | Unit tests incl. new V13 browser/hosts/cookie-guard tests; render harness |
| Installer (normal EXE) | `dist/FANZi-by-Ionity-Setup-v13.0.0-win-x64.exe` (52.1 MB, Inno Setup, Ionity certificate) — SHA256 `92294A2EA7A012F676F29200861B55275EA785050D0E609EF380925E7FC27C84` |
| MSIX (Store) | `dist/msstore/FANZi-by-Ionity-v13.0.0.0-win-x64.msix` (58 MB) — SHA256 `FAD1295B149B3FCEF29E5FB4039129B9F6E073218AEB929D838124D323083302` |
| Standalone EXE | `publish/v13-win-x64/Fanzi.FanControl.exe` (single-file, 13.0.0.0) |
| Distribution | Local preview only — **not** pushed to GitHub, **not** uploaded to Microsoft Store |

## MSIX / Microsoft Store notes

- `packaging/msstore/package-msix.ps1` builds the Store package to `dist/msstore/FANZi-by-Ionity-v13.0.0.0-win-x64.msix`; Partner Center signs it.
- Microsoft Store is upload-by-package (a new `.msix` per submission, version must increase). GitHub is separate: releases/updates for the direct-download exe.
- Normal installer: `installer/FANZI-Setup.iss` compiled with Inno Setup 6 → `dist/FANZi-by-Ionity-Setup-v13.0.0-win-x64.exe` and signed with the Ionity code-signing certificate (`installer/sign-release.ps1`).

## Earlier releases (local history)

- v12.0.0 — matched instrument dials, heading flare, local-only Logs & Diagnostics, quick Overlay title-bar button, MSIX 12.0.0.0.
- v11.2.0 — fixed running-border glow (8 px subtle halo, rounded glow arcs), larger 92×62 IONITY logo, 78 px title bar.
- v11.1.0 — subtle mouse light, larger glass-chip tabs with compact breakpoint, Dashboard Automation quick-add bar.
- v11.0.0 — Automation Center, 22 languages (10 main global fully translated), tab icon watermarks, RGB + dropdown fixes.

## Still open (needs a person in Partner Center / release)

1. Review the v13.0.0 preview screenshots.
2. Push to GitHub when approved.
3. Upload the v13 `.msix` on the Packages page of the current Store submission.
4. Store images / descriptions (`packaging/msstore/STORE-LISTING.md`), pricing, privacy URL, then submit.

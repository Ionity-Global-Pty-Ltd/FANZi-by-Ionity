# FANZi by Ionity - Project Status: v15.1.0 Cache X-Ray tab

Saved 2026-12-25 - Ionity Global (Pty) Ltd - proprietary, not open source - https://www.ionity.co.za

## v15.1.0 - Cache X-Ray tab + network connection change log

| Area | State |
|------|-------|
| Cache tab | 15th main tab after Care (`CacheTabIndex = 14`, `ShowCacheTab`); `Views/CacheView.axaml` + `ViewModels/CacheViewModel.cs`; main action pill `SCAN CACHES`; 14 visible tabs (Settings side drawer unchanged) |
| Cache viewer | `Services/Tools/CacheInspectorService.cs`: scans browser caches + encrypted cookie stores (Chrome/Edge/Brave/Vivaldi/Chromium/Firefox/Opera), Windows caches (INetCache, WebCache DB, thumbnails, font cache, Cryptnet, Windows Update, Prefetch, Temp, WER, Store apps), GPU shader caches (D3D, NVIDIA, AMD, Intel), AI model caches (Ollama, HuggingFace, LM Studio, PyTorch, Gemma/LiteRT), developer caches (pip, npm, NuGet, Yarn, Cargo, Gradle, Go), app caches (Discord, Slack, Spotify, VS Code, Teams). Per entry: path, size + share bar, file count, last write, top extensions, EFS encrypted count, criticality, danger label/colour, what it is, where it's from, how it's made, encryption/DPAPI status, owner process live state, live TCP destinations + recent 60-min flows, notes. Read-only. |
| Network changes log | `Services/Tools/NetworkChangeTracker.cs` + `CacheViewModel.CheckConnectionsAsync` (3 s throttle only while Cache tab visible): diff active TCP snapshots (`netstat -ano -p tcp` parser), OPENED/CLOSED events with process (PID), endpoint + service, plain-English why, danger (Safe/Info/Caution/Danger incl. risky ports 23/445/3389), archived to `<diagnostics>\cache\network-changes-YYYYMMDD.jsonl`, today's archive loaded into the view, open archive folder / clear view. |
| Tests | `V15_1_CacheTests` (5 tests: ScanPaths, netstat parser, tracker diff/why/danger, risky ports, formatting/colors/age/archive name); full suite 1274 passed, 1 skipped before final build |
| Version | 15.1.0 (csproj, installer, msix default 15.1.0.0, README badge + notes, AppVersion) |

## Earlier: v15.0.8 Care tab (Duplicates, Antivirus Basic, NetGuard, Utilities, native Format Master)

Saved 2026-12-23 - Ionity Global (Pty) Ltd - proprietary, not open source - https://www.ionity.co.za

## v15.0.8 - Care tab + native Format Master + Care analytics

| Area | State |
|------|-------|
| Care tab | 14th tab after Browser (`CareTabIndex = 13`, `ShowCareTab`, hideable via Modular Sections / layout presets); `Views/CareView.axaml` + `ViewModels/CareViewModel.cs`; main action pill follows the open section (`SCAN DUPLICATES`, `RUN SECURITY SCAN`, `SCAN NETGUARD`, `RESET CLIPBOARD`) |
| Duplicate File Cleaner | Chosen-folder-only setup (folder picker / Use Downloads, include-subfolders toggle, min size KB); size grouping + SHA-256 confirmation (`Services/Tools/DuplicateFinderService.cs`); first copy kept, per-file checkboxes, reversible quarantine under `<diagnostics>\quarantine\duplicates-*`, two-step permanent delete, saved folder preference |
| Antivirus Basic + Spyware/Malware | `Services/Tools/SecurityGuardService.cs`: EICAR signature, known spyware/malware/miner process names, suspicious startup commands, risky double extensions, script patterns, hosts-file + DNS-cache checks against pulled StevenBlack hosts definitions (HTTPS) with offline built-ins saved to `<diagnostics>\security\definitions.json`; clearly labelled basic / not a Windows Defender replacement |
| NetGuard Firewall Basic | Windows Firewall Domain/Private/Public state, Firewall ON/OFF, block/unblock app internet, block/unblock remote IPv4, live established TCP connections + service names |
| Utilities | Snipping Tool launcher, Windows Calculator launcher, Clipboard Fixer (Clear / Reset restarts rdpclip / Setup enables Clipboard History) in `Services/Tools/SystemUtilitiesService.cs` |
| Format Master | Fully native / in-house (Rufus naming removed everywhere): USB/SD only, MBR/GPT, FAT32/exFAT/NTFS, cluster size, quick/full, label, bootable ISO copy + MBR bootsect, two-step destructive confirm, `ValidateRequest` guardrail; reachable from Tools, Care -> Utilities & Format, Ctrl+K palette |
| Analytics / dials | Care tab metric strip (Duplicates Found, Reclaimable Space, Security Score, NetGuard Firewall dials) and a 5th dashboard pulse tile **Care & Security** |
| Version / build | 15.0.8 (app, installer csproj, Inno script, MSIX default 15.0.8.0, README badge + notes, About card via AppVersion) |
| Tests | 1266 passed, 0 failed, 1 skipped + new `V15_0_8_CareTests` (duplicates, hosts parser, Format Master guardrails, capabilities) |
| "Fanzi failed" check | v15.0.7 was not running at 22:58 on 23 Dec; no FANZi crash log/event for 23 Dec (last crash log was old socket task v15.0.0 from 22 Dec). Relaunched, `/api/status` OK, OpenRGB + MaxsunSyncService running. Google profile refresh DNS failure to `oauth2.googleapis.com` is cosmetic. Scheduled cooling cycles no longer fire on launch; BIOS hand-back no longer loops/logs every second. |
| Screen blinking | Root cause: old standalone scheduled task `\Ionity-VRAM-Guard` (PowerShell script) restarted explorer every ~30-60 s at a ~700 MB reading. Stopped + disabled (task state Disabled, explorer stable). FANZi built-in VRAM Guard fixed: explorer threshold 2048 MB, 30-min cooldown, max 2 restarts/session, warnings throttled 5 min. |
| Layout / clutter (15.0.8) | Settings moved out of the tab strip into a right slide-out side drawer (hidden placeholder keeps Browser=12, Care=13; 13 visible chips on one row). AEDi side bar tucked away by default (`SidebarCollapsed = true`). Left Studios rail hidden by default with a left pull tab (`LeftStudioRailCollapsed`). Gear popup compact with Tools / Aura & SFX / Language / System tabs + single footer. Care descriptions condensed. Hero now has 5 native-size (130 px, no Viewbox blur) dials: HEALTH, CPU, GPU, RAM, VRAM; white hero captions with soft black halo; glossy grade chip + gradient FIX pill. Dashboard spacing compacted (gap 10, smaller Autopilot/Automation padding, smaller hero margins, pulse-strip padding 12,9, one-line Autopilot subtitle). VRAM uses nvidia-smi used/total (`ResolveVramValues`, e.g. 2.9 / 10.0 GB on RTX 3080) and Watchman uses the same; LHM 2.6 / 2.6 GB fake 100 % fixed. Care Analytics dashboard adds dials, statistics bars and 4 MetricsCharts (security trend, reclaim trend, live network, 60-min usage + Where It Went). |

## Earlier: v13.0.0 Browser & Network Care (preview - local only, not published)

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

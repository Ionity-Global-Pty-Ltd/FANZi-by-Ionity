# FANZi by Ionity — Project Status: v11.0.0 (local, NOT pushed yet)

Saved 2026-12-21 · © Ionity Global (Pty) Ltd · proprietary, not open source · https://www.ionity.co.za

## v11.0.0 — what changed

| Area | State |
|------|-------|
| Version | 11.0.0 (app, installer, MSIX default, About card, update check) |
| Automation Center | New Settings card + `AutomationEngine` / `AutomationRule` / `AutomationActions` / `AutomationTriggers`: daily-hour, startup, on-game, on-hot (≥ 80 °C) and on-idle rules; add / enable / run-now / remove; persisted in `AppSettings.AutomationRules` (schema v9) |
| Languages | 22 options (+ Auto). Ten main global languages first and fully translated: English, 简体中文, हिन्दी, Español, Français, العربية, বাংলা, Português, Русский, اردو. New `V11Translations` table for Automation Center strings; `bn`/`ur` culture mapping; Urdu is RTL |
| Tab icon watermarks | All 12 tabs carry a large translucent IONITY icon watermark (same glass language as the dashboard) |
| RGB fixes | Manual slider / brightness / speed / mood / studio-scene changes pause Smart Ambient; rainbow brightness applied once; `DirectRgbController` tracks per-LED and per-zone frames for virtual devices |
| Controls & spacing | Tab headers: 14.5 px icons, 4 px icon–label spacing, roomier padding; dark ComboBox dropdown resources + hover/selected item styles |
| MSIX manifest | Added `bn-BD` and `ur-PK` resource languages |
| Local build | `publish/v11-win-x64/Fanzi.FanControl.exe` (single-file win-x64, FileVersion 11.0.0.0) |
| Tests | Unit tests: 1,088 passed, 0 failed, 1 skipped · Render harness: 5 of 5 passed (all 12 tabs fit on one row at 1100 px) |
| Local only | Committed locally on `Root-Main` (`6c6c5c2`, 1 ahead). **Not** pushed to `origin` / `ionity`, no release or Store package published |

## v9.0.3 baseline (previous)

| Area | State |
|------|-------|
| Flagship v9 UI (12 tabs, gear menu, floating ball, neon border, mouse aura, Mario SFX) | Done |
| Universal multi-language (auto-detect Windows language, live switch) | Done (now 22 languages) |
| Native clipboard, NetLimiter, Speed Test, RGB any-board, cooling safety guard | Done |
| Cross-tab relations map | Done — `docs/RELATIONS.md` |
| Privacy policy page | Live — https://ionity.co.za/fanzi-privacy/#privacy-policy |
| Unit tests | 1,072 passed, 0 failed, 1 skipped (v9.0.3 baseline) |

## Still open (needs a person in Partner Center / release)

1. Review the v11.0.0 local build and screenshots.
2. Push to GitHub and build the v11 installer / `.msix` when approved.
3. Upload the new `.msix` on the Packages page of the current Store submission.
4. Add the store images and descriptions (see `packaging/msstore/STORE-LISTING.md`).
5. Pricing: free now, then 2.99 USD (39.00 ZAR in South Africa) after one month.
6. Set the privacy policy URL, then submit.

# FANZi by Ionity — Project Status: v11.1.0 (local, NOT pushed yet)

Saved 2026-12-21 · © Ionity Global (Pty) Ltd · proprietary, not open source · https://www.ionity.co.za

## v11.1.0 — refinement from review

| Area | State |
|------|-------|
| Mouse-following aura | Now just a faint, soft radial light (≈ 8 % peak opacity, 240 px radius, lazy 0.18 follow). Reticle ring, constellation lines and dot nodes removed (`MouseSensingAuraControl`) |
| Tabs | Large refined glass chips on windows ≥ 1384 px wide: 10.8 px bold labels, 15.5 px icons, 5 px icon–label gap, rounded 11 px, 7×8 px padding, 3 px gaps, accent-gradient border + soft glow on the selected tab. Below 1384 px the window toggles the `compact-tabs` class (code-behind `UpdateTabDensity`) so all twelve tabs still fit on one row at 1100 px |
| Dashboard Automation bar | Slim bar under Autopilot: live automation summary, one-click quick-add dropdown (Quiet 22:00 · Balanced 08:00 · Cool on game start · Ionity Blue 18:00 · Eco on idle) and *All Settings →* jumping to the Automation Center |
| Languages | `AutomationQuickAddHint` localized in the ten main global languages |
| Version | 11.1.0 (app, installer, MSIX default, About card, update text, README, Store listing) |
| Tests | Unit tests: 1,089 passed, 0 failed, 1 skipped (incl. new tab-density breakpoint test) · Render harness normal-state pass |
| Local only | Committed locally on `Root-Main`. **Not** pushed to `origin` / `ionity`, no release or Store package published |

## v11.0.0 — feature release

| Area | State |
|------|-------|
| Automation Center | Settings card + `AutomationEngine` / `AutomationRule` / `AutomationActions` / `AutomationTriggers`: daily-hour, startup, on-game, on-hot (≥ 80 °C) and on-idle rules; add / enable / run-now / remove; persisted in `AppSettings.AutomationRules` (schema v9) |
| Languages | 22 options (+ Auto). Ten main global languages first and fully translated: English, 简体中文, हिन्दी, Español, Français, العربية, বাংলা, Português, Русский, اردو. `bn`/`ur` culture mapping; Urdu is RTL |
| Tab icon watermarks | All 12 tabs carry a large translucent IONITY icon watermark |
| RGB fixes | Manual slider / brightness / speed / mood / studio-scene changes pause Smart Ambient; rainbow brightness applied once; `DirectRgbController` tracks per-LED and per-zone frames |
| Dropdowns | Dark ComboBox dropdown resources + hover/selected item styles |
| MSIX manifest | Added `bn-BD` and `ur-PK` resource languages |

## Still open (needs a person in Partner Center / release)

1. Review the v11.1.0 local build and screenshots.
2. Push to GitHub and build the v11 installer / `.msix` when approved.
3. Upload the new `.msix` on the Packages page of the current Store submission.
4. Add the store images and descriptions (see `packaging/msstore/STORE-LISTING.md`).
5. Pricing: free now, then 2.99 USD (39.00 ZAR in South Africa) after one month.
6. Set the privacy policy URL, then submit.

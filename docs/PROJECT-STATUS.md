# FANZi by Ionity — Project Status: v11.2.0 (local, NOT pushed yet)

Saved 2026-12-21 · © Ionity Global (Pty) Ltd · proprietary, not open source · https://www.ionity.co.za

## v11.2.0 — border & logo review fixes

| Area | State |
|------|-------|
| Border glow fixed | `NeonRgbEdgeFrame.GlowWidth` 22 → 8 px, glow opacity 0.46/0.24 → 0.34/0.13 × GlowIntensity. All three glow layers are now narrower than 2 × FrameRadius (widths 1.75 / 4.75 / 9.75 vs radius 7), so every layer gets rounded corner arcs — no more blocky patches over the title-bar corners or the left studio rail with Neon RGB / custom colours |
| IONITY logo | Title-bar logo now at its true 3:2 aspect ratio: 92×62 px (was a squashed 56×56) inside a 104×84 blurred halo; title bar 64 → 78 px, content offset updated |
| Version | 11.2.0 (app, installer, MSIX default, About card, update text, README, Store listing) |
| Tests | Unit tests incl. new `V112_NeonRgbEdgeFrame_GlowIsSubtleAndAllGlowLayersHaveRoundedCornerArcs` |
| Local only | Committed locally on `Root-Main`. **Not** pushed to `origin` / `ionity`, no release or Store package published |

## v11.1.0 — refinement from review

| Area | State |
|------|-------|
| Mouse-following aura | Just a faint, soft radial light (≈ 8 % peak opacity, 240 px radius, lazy 0.18 follow); reticle ring, lines and dot nodes removed |
| Tabs | Large refined glass chips on windows ≥ 1384 px (10.8 px bold, 15.5 px icons, rounded 11 px, accent border + glow on the selected tab); below 1384 px the `compact-tabs` class keeps all twelve on one row at 1100 px |
| Dashboard Automation bar | Live summary, one-click quick-add presets and a jump to the Automation Center |

## v11.0.0 — feature release

| Area | State |
|------|-------|
| Automation Center | Settings card + `AutomationEngine`: daily / startup / on-game / on-hot / on-idle rules; add / enable / run-now / remove; persisted in `AppSettings.AutomationRules` (schema v9) |
| Languages | 22 options (+ Auto). Ten main global languages first and fully translated (English, 简体中文, हिन्दी, Español, Français, العربية, বাংলা, Português, Русский, اردو) |
| Tab icon watermarks | All 12 tabs carry a large translucent IONITY icon watermark |
| RGB fixes | Manual slider / brightness / speed / mood / studio-scene changes pause Smart Ambient; rainbow brightness applied once; `DirectRgbController` tracks per-LED and per-zone frames |
| MSIX manifest | Added `bn-BD` and `ur-PK` resource languages |

## Still open (needs a person in Partner Center / release)

1. Review the v11.2.0 local build and screenshots.
2. Push to GitHub and build the v11 installer / `.msix` when approved.
3. Upload the new `.msix` on the Packages page of the current Store submission.
4. Add the store images and descriptions (see `packaging/msstore/STORE-LISTING.md`).
5. Pricing: free now, then 2.99 USD (39.00 ZAR in South Africa) after one month.
6. Set the privacy policy URL, then submit.

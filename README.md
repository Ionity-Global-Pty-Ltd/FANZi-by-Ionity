# FANZi — Fan Telemetry & Control

<p align="center">
  <img src="src/Fanzi.FanControl/Assets/ionity-logo.png" alt="FANZi Logo" width="160"/>
</p>

<p align="center">
  <strong>Professional fan-speed telemetry, CPU/GPU temperature monitoring, and RGB lighting control</strong><br/>
  Built with .NET 10 + Avalonia UI · Developed by <a href="https://ionity.global">Ionity Global (Pty) Ltd</a>
</p>

<p align="center">
  <img alt="Platform" src="https://img.shields.io/badge/platform-Windows-blue?logo=windows"/>
  <img alt=".NET" src="https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet"/>
  <img alt="License" src="https://img.shields.io/badge/license-MIT-green"/>
  <img alt="Version" src="https://img.shields.io/badge/version-15.4.8-green"/>
</p>

<p align="center">
  <a href="https://get.microsoft.com/installer/download/9mw490nddhh6?referrer=appbadge" target="_self">
    <img src="https://get.microsoft.com/images/en-us%20dark.svg" width="200" alt="Get FANZi IO-nity from the Microsoft Store"/>
  </a>
</p>

---

## Table of Contents

- [Overview](#overview)
- [Features](#features)
- [Requirements](#requirements)
- [Quick Start](#quick-start)
- [Installation](#installation)
- [Usage](#usage)
- [RGB Lighting Effects](#rgb-lighting-effects)
- [Fan Profiles](#fan-profiles)
- [Email Notifications](#email-notifications)
- [Project Structure](#project-structure)
- [Architecture](#architecture)
- [Contributing](#contributing)
- [License](#license)

---

## Overview

**FANZi** (Fan + Zi) is a desktop application for real-time hardware telemetry and fan management. It reads CPU and GPU sensor data via [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor), lets you set individual fan channel speeds, and drives RGB lighting across all [OpenRGB](https://openrgb.org)-compatible devices with a rich built-in effects engine.

The UI is built with [Avalonia](https://avaloniaui.net/) so the rendering layer is cross-platform; however, **hardware sensor access (fan control, temperature readings) requires Windows**, where LibreHardwareMonitor has full kernel-level support.

---

## Features

| Category | Details |
|---|---|
| 🌡️ **Temperature Monitoring** | CPU package, average, and hotspot temperatures; GPU core & hotspot temps |
| ⏰ **Automation Center (v11)** | Scheduled & event-driven rules: cooling profiles, RGB scenes, cleaner, power plans and safety guard — daily, startup, game-start, hot-CPU or idle |
| 🌐 **Languages (v11)** | 22 languages with OS auto-detect and live zero-restart switching; the world's ten main languages are fully translated |
| ⚡ **Load & Clock Tracking** | CPU total load %, per-core readings, average clock MHz, package power (W) |
| 🎮 **GPU Telemetry** | GPU load %, core clock MHz, power draw, VRAM usage |
| 🌀 **Fan Telemetry** | Per-channel RPM display for all fans detected by LibreHardwareMonitor |
| 🎛️ **Fan Speed Control** | Set any controllable fan channel to a specific % via software PWM |
| 💾 **Fan Profiles** | Save/load named profiles with per-channel percentages and warning thresholds |
| 🌈 **RGB Lighting** | 9 built-in lighting effects, 12 preset themes, per-channel colour pickers |
| 🔔 **Email Alerts** | SMTP-based notifications when CPU temperature exceeds a configurable threshold |
| 🖥️ **Cross-Platform UI** | Avalonia renders on Windows, macOS, and Linux (hardware monitoring on Windows only) |
| 🎨 **RGB Studio (v4)** | Colourful effect / theme / swatch buttons, AI colour harmony, device cards with Identify, deep hardware scan |
| 🤖 **AEDi Lighting AI (v4)** | Describe-a-mood lighting, Smart Ambient, Thermal Guardian alert, Night dimming, AEDi suggest — all offline |
| ▣ **Overlay Studio (v4)** | Switchable rows incl. RAM and network ↓/↑, 80–160 % size, 8 accents incl. RGB Sync, snap to corners |
| ⏱ **Live heartbeat (v4)** | Dashboard, Tasks, Network, Power and the overlay update together, in place — no list flicker |
| ⌨ **Typing FX (4.3)** | Keystrokes become light: Ripple, Pulse, Line, Area, Fireworks, Typewriter, Matrix rain, Typing heat — on the keyboard where you hit the key and across RAM, GPU, strips and mouse |
| 🔥 **Thermal Bench (4.3)** | Repeatable all-core cooling benchmark with a 0–100 score, grade, fan-lag / recovery metrics, run history and CSV export |
| ▤ **RAM lighting that sticks (4.3)** | ENE DRAM mirrored on two SMBus ports is driven exactly once, SMBus writes are rate-limited, and **Re-sync RAM** recovers a stuck controller without a reboot |
| 📁 **Duplicate File Cleaner (15.0.8)** | Care tab: scan ONLY a chosen folder (optionally its subfolders) with a min-size filter; size + SHA-256 grouping, first copy kept, selection checkboxes, reversible **Quarantine** or two-step **permanent delete**, quarantine folder, saved folder preference |
| 🛡 **Antivirus Basic + Spyware/Malware (15.0.8)** | EICAR signature, known spyware/malware/miner process names, suspicious startup commands, risky double extensions, script patterns, hosts-file + DNS-cache checks against pulled StevenBlack malware/adware domains (offline built-in definitions, definitions saved under `<diagnostics>\security\`) |
| 🔥 **NetGuard Firewall Basic (15.0.8)** | Windows Firewall Domain/Private/Public state, Firewall ON/OFF, block/unblock app internet, block/unblock remote IPv4, live established TCP connections with service names |
| 🧰 **Utilities (15.0.8)** | Snipping Tool launcher, Windows Calculator launcher, Clipboard Fixer (clear / reset / enable Clipboard History Win+V) |
| 💽 **Format Master - IONITY native (15.0.8)** | In-house removable USB/SD formatter and bootable ISO writer: FAT32 / exFAT / NTFS, MBR / GPT, cluster size, quick or full format, custom label, ISO copy + MBR bootsect; system/internal disks locked out; two-step destructive confirmation; no third-party Rufus dependency |
| 📊 **Care analytics, metrics & dials (15.0.8)** | Care tab metric strip (duplicates found, reclaimable space, security score, firewall dials + live connections) and a 5th dashboard pulse tile **Care & Security**; Care tab main action pill follows the open section |

### What's new in v15.4.8 - GPU fan safety fix (MSi 3070), shorter pump text, compact Autopilot buttons, dashboard section dropdowns

- **GPU fan bounce-back fixed (e.g. MSi RTX 3070):** the start-up "stopped channel" guards and the exit hold no longer touch GPU fan channels - the card's own firmware manages fan-stop. A GPU fan is never raised to the 75 % motherboard floor, never handed back at start-up, and the cooling-cycle restore sets it straight back to its own firmware curve (`SetDefault`) instead of the rescue floor.
- **Shorter pump text:** the pump row now shows "Pump protected - BIOS speed" instead of the long paragraph (the full explanation is on hover). The Pump protection card status line is short too.
- **Compact Autopilot card:** the goal dropdown was replaced by three compact **Quiet · Balanced · Cool** buttons, the On/Off toggle and a tiny quiet-hours tick with no text - same functions, much less space.
- **Dashboard section dropdowns:** the big dashboard cards now have chevron drop-down headers (open by default) - CPU & GPU panels, temperature history, CPU cooling fan list, AEDi cards (Cooling Fingerprint + Self-Doctor), Quick actions carousel and the Cooling Cycles schedule.
### What's new in v15.4.7 - Store / MSIX update path (Partner Center)

- **Microsoft Store (MSIX) installs update via the Store:** when FANZi runs from the Store package (WindowsApps, read-only), the in-app updater no longer tries to swap the exe — the button reads **Update in Store (vX)** and opens the Store's Downloads & updates page (`ms-windows-store://downloadsandupdates`). Portable / Setup installs keep the in-place GitHub self-update.
- Builds for Partner Center: `FANZi-by-Ionity-v15.4.7.0-win-x64.msixupload` (upload to the FANZi by Ionity Partner Center product `9mw490nddhh6`), plus `.msix`, signed `.sideload.msix`, the Setup installer and the portable `Fanzi.FanControl.exe`.
### What's new in v15.4.6 - whole-app simplification: Gear, Browser, guard bar, TaxPilot-style carousel, Auto-fix buttons

- **Simplified Gear panel:** one flat, short panel (Quick tools 4 buttons · Language dropdown + Auto · Appearance style + 6 colour chips · 4 system toggles · All Settings) - no 4-tab wall, no Mario sound-pack wall of options.
- **Simplified Browser tab:** the launcher is one row (browser · address · Go) with Home / default-browser / home-page in a **More…** dropdown; profiles & extensions show one dropdown, one sizes strip and the extension list behind a **Show extensions** toggle; folder shortcuts in **Folders…**.
- **Simplified dashboard guard bar:** badge + board/VRM temps + one main button (Cool CPU & Board); Unlock OEM & Fans and Quiet Cool sit in **More…**.
- **TaxPilot-style carousel:** title + subtitle, prev/next arrows, **dot indicators** (click a dot to jump), auto-advance toggle (every 6 s) and the same 5 hero slides - replaces the row of 10 duplicated pill buttons.
- **Auto-fix buttons:** "Auto-fix" next to **Re-learn** on the Cooling Fingerprint card (relearns the baseline + runs every safe Self-Doctor repair), "Auto-fix" on the Self-Doctor card (resets repair cooldowns and runs the checks + repairs), and "Auto-fix" next to **RUN 20s COOLING CYCLE**.
- **Shorter labels:** "Quiet hours 22:00-07:00", "As needed", "I accept the Terms & Conditions" checkbox - the long explanations moved into tooltips.
- **Title bar:** "Gear" and "Studios" without the ▾/▸ arrow glyphs.
### What's new in v15.4.5 - game GPU fan scale-up, tooltip fix, Terms gate + shortcuts

- **Game GPU fan scale-up:** when a game is entered AEDi Autopilot scales the GPU fans up **at once** (60 % floor, then the Gaming curve on GPU temperature) on top of the CPU/case fans - whatever the goal. Writable GPU-fan channels are driven while the game runs and handed back on Autopilot off; pumps are never touched.
- **Tooltip fix ("a border and nothing"):** tab hover tooltips are now the plain tab name in a dark glass pill - the old header-template tooltip (which broke with a white box + broken-image glyph) is gone.
- **Ctrl+9 opens Settings again:** the shortcut tab map now covers all 16 tabs (Browser / Care / Cache / Models were missing), so Ctrl+9 returns to the Settings side section.
- **Never an empty dropdown:** the right-side segments dropdown always has at least one action.
- **Tests:** game GPU fan scaling (4 tests) + hot-state toast render test stabilised.
### What's new in v15.4.4 - Google sub-profile dropdown, small Autopilot dial on the dashboard, per-tab segment dropdown verified

- **Google sub-profile dropdown:** the Google account card in Settings now lists your saved Google **sub-profiles** (anzi_sub_<name>.json in your private Drive appDataFolder) in a dropdown, with **Save** (save current profiles + Autopilot settings under a name), **Load selected**, **Refresh** and **Delete**. The list refreshes after sign-in and clears on sign-out.
- **Small Autopilot dial on the dashboard:** the Autopilot card is compact - a **74 px round dial** (Off 0 · Cool 30 · Balanced 65 · Quiet 100), headline + detail, a **goal dropdown** (Quiet / Balanced / Cool) instead of 3 segment buttons, the On/Off switch and the "Auto quiet hours 22:00-07:00" toggle. The small dial scales its readout font so "BALANCED" fits inside.
- **Per-page segment dropdown:** the floating right-side pill on every tab drops down the full list of that page's segments (sections / presets / quick actions) - Dashboard, Fans, Sensors, RGB, Tasks, Network, Power, Cleaner, Tools (16 sections), Bench, Alerts (Google email), Settings, Browser, Care (5 sections), Cache X-Ray (scan / check connections / DNS read / flush), Models.
### What's new in v15.4.3 - Power tab: free CPU power slider removed (no overclocking) - safe CAP presets only

- The free 50-100 % "CPU Max Power Cap" slider is **gone**. It now is a **CPU power CAP preset dropdown** (No cap - Windows default / 50 % / 60 % / 70 % / 80 % / 90 %) and is labelled "CAP only - never above the stock maximum (no overclocking)".
- PowerMonitorService.ClampCpuCap clamps the cap to **50-99 %** - 100 % (uncapped boost) is never written by a cap; "No cap" restores the Windows stock default (ClearCpuCap), and the power presets only switch the Windows power plan. Tests in V15_4_3_PowerCapSafetyTests.
### What's new in v15.4.2 - Terms gate freeze fixed + nothing runs before acceptance

- **Fixed the freeze on "Accept & Enter FANZi":** the acceptance save was awaited synchronously on the UI thread and deadlocked against the Avalonia synchronization context; it now runs on a thread-pool thread.
- **Nothing activates before the Terms are accepted:** the LibreHardwareMonitor driver is opened lazily (no kernel driver before the gate) and the RGB frame timer + OpenRGB auto-start are deferred until the gate is passed (RgbControlViewModel.StartBackgroundWork).
### What's new in v15.4.1 - Tab segments dropdown, minimised dashboard stats, Energy Today fix, section backdrops, Folder-Tree empty states, cleaner Utilities

- **Right-side pill is now a segments dropdown on every tab:** clicking the floating pill opens a list of every segment of the open tab (Tools studio sections, Network Traffic/Advisor/Radios, Care Analytics/Duplicates/Antivirus/NetGuard/Utilities, Power presets, AEDi modes, Cache scan/connections/DNS, fan modes, RGB apply/revert, email test, ...).
- **Dashboard stats minimised in the dropdown:** the POWER · DAILY · NETWORK · PROCESS · CARE strip can be minimised to a one-line summary and restored from the dropdown.
- **Energy Today fix:** the daily energy now integrates from the dashboard poll too (not only while the Power tab is open) and the average wattage is computed correctly (watt-seconds / elapsed seconds) - no more "avg 0 W".
- **Section backdrops:** every tab view (Care, Cache, Power, Network, Tasks, Cleaner, Browser, Tools, RGB, Bench) now renders its own backdrop image layer behind the content, with the right-side pill replaced by the segments dropdown.
- **Folder-Tree results:** "Folders & files by size" and "Top largest files" are collapsible dropdown cards with a clear empty state when no scan has run.
- **Care ▸ Utilities cleaned up:** emoji buttons replaced with clean labelled buttons (Snipping Tool · Calculator · Clear / Reset / History clipboard).
### What's new in v15.4.0 - Hard Terms gate, Linux / Raspberry Pi fixes, AI Models tab, TRACK THE TRACKER, DNS cache logging, Google email alerts

- **Hard Terms & Conditions gate:** FANZi does not activate (no polling, no RGB/OpenRGB start, no overlay, no shortcuts) until the Terms are accepted for the running version; declining closes the app. Acceptance is saved to disk before anything starts.
- **Linux / Raspberry Pi / macOS OpenRGB fix:** on Unix FANZi downloads the matching OpenRGB **AppImage** (x86_64 / arm64) instead of the Windows .exe, marks it executable (chmod +x), finds system openrgb / Flatpak installs and never launches a Windows OpenRGB.exe ("Permission denied" bug).
- **AI Models tab (16th tab, after Cache):** local AI / ML model folders (Ollama, HuggingFace, LM Studio, PyTorch, Gemma/LiteRT) moved out of Cache X-Ray to their own tab so clearing cookies/caches can never touch them.
- **TRACK THE TRACKER:** every network change's **Info** badge is a working dropdown showing the endpoint's real origin: org / ASN / reverse DNS / Country · City and whether it is a VPN exit node, Tor exit node or datacenter range - logged to cache\tracker-log-YYYYMMDD.jsonl with the hashed machine id. Cookie-tracker logging is enableable.
- **DNS cache:** read (ipconfig /displaydns, Linux esolvectl), log snapshots to cache\dns-cache-YYYYMMDD.jsonl and flush DNS from the Cache tab.
- **Browser tab - Tracker & Cookie Guard:** **Block new cookie trackers totally** (adds 60+ ad / cookie-sync / fingerprinting domains to the hosts block list), **Log cookie trackers**, **Backup certificates** and **Backup shader caches** (zip + location shown), alongside the existing Cookie Guard backup / export paths.
- **Email alerts via Google sign-in:** the SMTP form is replaced by a Google sign-in card (Gmail API, gmail.send); advanced SMTP is an optional collapsed dropdown.
- **ALL STATS journal:** stats\stats-YYYYMMDD.jsonl every ~15 s (fans RPM/duty/role, cooling, power, active app/game, health) plus fan / cooling / auto-profile action events.
- **Also:** v15.3.2 hero dial rework included.
### What's new in v15.3.2 - Hero dials reworked: five aligned instruments + one health strip

- **Aligned 5-dial row:** HEALTH · CPU · GPU · RAM · VRAM are five identical glass dial tiles with a small title (SYSTEM HEALTH · PROCESSOR · GRAPHICS · MEMORY · VIDEO MEMORY) and one caption line; hover lifts the tile 2 px with a brighter edge.
- **Health strip under the dials:** grade chip, status line, insights and the FIX pill moved out of the HEALTH column into one full-width gradient strip, so HEALTH no longer dwarfs the other four dials.
- **RAM / VRAM dials use the load heat scale** (blue → violet → crimson → red) via a new ThermalGauge.Scale property (Temperature / Load / Health).
- **Compact HUD:** the mini HP chip hides below 1360 px so the HEALTH HUD card no longer collides with refresh.
### What's new in v15.3.1 - Signed installer (signed app inside), Store-identity MSIX for Microsoft Store signing

- **Signed installer + signed app inside it:** the v15.3.0 Setup EXE bundled the unsigned publish output; v15.3.1 signs publish\win-x64\Fanzi.FanControl.exe first, then compiles the installer from that signed EXE. Installed app is Authenticode Valid (CN=Ionity Global (Pty) Ltd).
- **Store-identity MSIX + .msixupload:** built with the Microsoft Store identity (IonityGlobal.FANZibyIonity, Publisher CN=B9903C8B-906B-4173-BE4B-E62A17109211, 15.3.1.0, asInvoker) and left **unsigned** so Microsoft Partner Center signs it with the Microsoft Store certificate - the same Microsoft Store signing older Store versions (v9.0.2.0) had. A sideload copy signed with the Store publisher test cert is included for local testing.
### What's new in v15.3.0 - Dropdown interface (DogGuard-free look), combined cards, network locations + close port

- **Dashboard HUD - 7 tiles combined into 2 dropdown cards:** **SYSTEM** (CPU + GPU temperature and load with mini load bars) and **HEALTH** (fan, RAM, health score). The one-line summary is always visible; the chevron expands the full CPU/GPU/fan/RAM/health tiles underneath. Less clutter, same live data.
- **Fans tab dropdowns:** **AUTO COOLING** is a single dropdown (Auto (AEDi) / Dual-Sensor / Quiet Cool / Balanced / Gaming Ramp / Heavy Render / Max Cool (pumps safe) / Custom) with the 3-slide carousel removed - the slide copy is now inside the expanded panel and tooltips. **Thermal Safety Watchdog** is a one-line header with an Armed/Off dropdown. **Auto Profiles (per app / game)** is a dropdown of rules with an expand section for the rule list and custom rule adder. **Coolers / pump controllers** is a dropdown of the inventory with the detail behind the chevron.
- **Power tab rebuilt as collapsible dropdown sections:** Power Mode dropdown on one row (the 3-slide energy carousel is gone); a 3-KPI strip (component power, system draw, energy today); Hibernation & Quick Actions (hibernation mode + quick action are dropdowns instead of 7 buttons); Sleep & Display Timers (compact, most-used card); Stay-Awake Blockers; Per-Component Power and Storage Drives (collapsed by default - previous screenshot cards).
- **Cache X-Ray -> NETWORK dropdown:** collapsible network section with two dropdowns - **Live connections & places** vs **Listening ports & blocked ports**, and **All connection changes / Opened / Closed / Ports closed from here**. Listening rows now carry the real PID and process name (netstat snapshot instead of PID 0), a **Location** column (This PC (loopback) / Private LAN / All interfaces / Country · City · ISP via free ipwho.is lookup, cached), a **Locate** button, and **Close port** which stops the owning process, moves the row to BLOCKED and logs a CLOSED entry under "Ports closed from here".
- **Less "kak" text:** long helper paragraphs removed from the Fans/Power cards; the detail lives in tooltips and expanded panels.
- **Also:** version 15.3.0; new ChevronConverter; tests in V15_3_DropdownUiTests; new render test V15_3_Dropdowns_RenderOnDashboardFansAndCache; 1280 unit tests pass.
### What's new in v15.2.0 - Clean ionity.co.za-style UI: big round icon-tray tabs, simple FIX notification, less clutter

- **Round icon-tray tabs (14 visible, one row at 1400 and 1100 px):** the tab strip is now a tray of big round icon buttons - the round icon IS the tab and clicking it opens that tab. The tab name is hidden and only appears on **mouse over** (a small label under the circle + the tooltip). Category ring colours (Sapphire / Violet / Emerald / Amber) and the ionity.co.za gradient ring + glow on the selected tab.
- **Simple health FIX notification:** the verbose inline "OPTIONAL FIXES" cards are gone. The hero FIX button is a clean ionity.co.za pill; opening it shows a single compact line, applying a fix shows a one-line toast pill ("Cooling cycle done", "Balanced fan tune applied"...), and **all excessive details live on mouse over** (tooltip for the button, the notification and every fix). The toast fades after ~6 s.
- **Less clutter across the app:** Tools hub header, Format Master and the long tool subtitles (OS diagnostics, USB debug, support readout, BIOS, disk usage, archive), Care and Cache X-Ray headers are shortened to one short line each; the full copy is now a tooltip ("Hover for details").
- **Also:** version 15.2.0; tab names can still be read by screen readers (header text preserved); render test now checks names are hidden until mouse over and adds a hover capture.
### What's new in v15.1.0 - Cache X-Ray tab (cache viewer + network connection change log with why & danger)

- **New Cache tab** (15th tab, after Care; hideable via `ShowCacheTab` / layout presets): scans every common cache and encrypted store on this PC and shows for each one **where it is, how much space it takes, criticality, danger, what it is, where its data comes from, how it is made, how it is protected (encryption / DPAPI), what it is doing now and where it is sending** — read-only, nothing is cleared.
- **What it finds:** browser HTTP/Code/GPU/Service Worker caches and Local/Session/IndexedDB stores for Chrome, Edge, Brave, Vivaldi, Chromium, Firefox, Opera; encrypted cookie stores (Chromium Network/Cookies: DPAPI/AES-GCM sealed per-value; Firefox cookies.sqlite honestly marked not encrypted by default); Windows INetCache, WebCache database, Explorer thumbnail/icon cache, Font Cache, Cryptnet URL/certificate cache, Windows Update downloads, Prefetch, user/Windows Temp, WER crash reports, Store app LocalCache; DirectX / NVIDIA / AMD / Intel shader caches; Ollama, HuggingFace, LM Studio, PyTorch and local Gemma/LiteRT model caches; pip, npm, NuGet, Yarn, Cargo, Gradle and Go build caches; Discord, Slack, Spotify, VS Code and Teams caches.
- **Per-cache details:** size on disk + share of total cache, file count, last write time, top file extensions, Windows EFS encrypted-file count, owner process(es) currently running (PID), live "ACTIVE / idle" state, live TCP destinations of the owner process (plus recent 60-minute endpoint flows from the Network tracker), and a plain-English criticality / danger label (Safe / Caution / Do not delete / signs you out / huge re-download).
- **Network connection changes log:** while the Cache tab is open FANZi snapshots active TCP connections every 3 s (low-resource netstat parse), logs every **OPENED / CLOSED** connection with time, process (PID), endpoint + service, a deterministic plain-English **why** (browser/CDN, Windows service, local AI tool, FANZi update, loopback, LAN, DNS/NTP, unknown app, malware-name warning) and a **danger rating** (Safe / Info / Caution / Danger, including risky ports like 23/445/3389). Events are archived locally as JSONL under `<diagnostics>\cache\network-changes-YYYYMMDD.jsonl` with in-app history and "Open archive folder".
- **KPI strip:** total cache on disk (20 GB scale), encrypted/sensitive stores, cache locations (browser / AI / GPU breakdown), high/critical count, network changes in view. Search, category filter and sort (largest, name, criticality, recently changed).
- **New services:** `Services/Tools/CacheInspectorService.cs`, `Services/Tools/NetworkChangeTracker.cs`, `ViewModels/CacheViewModel.cs`, `Views/CacheView.axaml`. Tests in `V15_1_CacheTests.cs` cover cache folder measurement, netstat parsing, change diff, why/danger classification and label formatting.
- **Also:** version 15.1.0; 14 visible tabs (Settings remains the side drawer); main action pill on the Cache tab = `SCAN CACHES`.

### What's new in v15.0.8 - Care tab: Duplicate File Cleaner, Antivirus Basic + Spyware definitions, NetGuard Firewall, Utilities and native Format Master + Care analytics

- **New Care tab** (14th tab, after Browser; hideable in Settings -> Modular Sections) with four sections:
  - **Duplicate Files (chosen folder only, with setup):** pick a folder or use Downloads, optionally include subfolders, set a minimum size (KB), then **SCAN DUPLICATES**. Files are grouped by size first and confirmed with SHA-256. The first copy in every group is kept; every other copy has a checkbox. **Quarantine selected** moves duplicates to `<diagnostics>\quarantine\duplicates-YYYYMMDD-HHmmss` (reversible); **Arm permanent delete** requires a second explicit **Confirm permanent delete** click; **Open quarantine folder** opens the destination. The chosen folder is remembered in settings.
  - **Antivirus Basic + Spyware/Malware:** honest basic scanner (not a replacement for Windows Defender) that checks running processes against known spyware / malware / miner names, startup entries for suspicious PowerShell/script commands, files in Downloads / Desktop / Documents / Temp / Startup for the EICAR test signature, risky double extensions (`.pdf.exe`, `.jpg.scr`, ...) and suspicious script patterns, plus hosts-file and DNS-cache domains matched against pulled definitions. **Pull spyware / malware definitions** downloads the public StevenBlack hosts list over HTTPS, merges it with built-in entries and saves `security\definitions.json` under the diagnostics folder; offline built-in definitions always work. Findings show severity, evidence and a recommendation.
  - **NetGuard - Firewall Basic:** Windows Firewall Domain / Private / Public state, Firewall ON / OFF for all profiles, block/unblock an app's internet (inbound + outbound firewall rules), block/unblock a remote IPv4 (outbound rule), and a live list of established TCP connections (non-loopback first, with service names).
  - **Utilities & Format Master:** Snipping Tool (ms-screenclip), Windows Calculator, Clipboard Fixer (**Clear**, **Reset** - releases locks, empties clipboard and restarts rdpclip if running, **Setup** - enables Windows Clipboard History for Win+V), and a one-click jump to the **native IONITY Format Master**.
- **Format Master is fully in-house / native** (no Rufus code, naming or dependency): USB/SD target list via PowerShell `Get-Disk`/`Get-Partition` (USB / SD / MMC only, system/boot/C: locked out), partition scheme MBR/GPT, file systems FAT32/exFAT/NTFS, cluster size, quick or full format, volume label, optional bootable Windows/Linux ISO copy (mounts ISO, copies files, writes MBR via bootsect on Windows media). Destructive runs need a two-step confirm; a `ValidateRequest` gate rejects non-removable targets before any diskpart script is generated. Discoverable from Tools -> Format Master, Care -> Utilities & Format, Ctrl+K palette and the Tools chat shortcut hints.
- **Care analytics, metrics & dials:** Care tab top strip with four live tiles - **Duplicates Found**, **Reclaimable Space** (5 GB dial), **Security Score** (0-100 from the last scan) and **NetGuard Firewall** (profile dial + connection count); dashboard pulse strip gains a fifth **Care & Security** tile showing the security score, firewall state, duplicate groups and reclaimable space. The floating main action pill on the Care tab follows the active section (`SCAN DUPLICATES`, `RUN SECURITY SCAN`, `SCAN NETGUARD`, `RESET CLIPBOARD`).
- **Hero dials, VRAM and spacing (v15.0.8):** hero shows five native-size dials - HEALTH, CPU, GPU, RAM, VRAM (130 px, no Viewbox blur), white captions with a soft black halo, glossy grade chip and gradient FIX pill. VRAM uses nvidia-smi's real board used/total (e.g. 2.9 / 10.0 GB on an RTX 3080) so a 10 GB card no longer reads 2.6 / 2.6 GB; Watchman alerts use the same values. Dashboard gaps/paddings are tighter (Autopilot subtitle one line, compact Automation Center, smaller hero margins and pulse-strip padding).
- **Layout (v15.0.8):** Settings is a right slide-out side section (not a tab chip; 13 visible tabs on one row), AEDi side bar is tucked into a 44 px rail by default, the left Studios rail is a pull-out rail with an edge tab, and the Gear popup is a compact tabbed panel (Tools / Aura & SFX / Language / System).
- **Screen blinking cause (v15.0.8):** the old standalone scheduled task `\Ionity-VRAM-Guard` (`C:\Ionity\VRAM-Guard\VRAM-Watchdog.ps1`) was still restarting explorer every ~30-60 s at a ~700 MB explorer reading; it was stopped and disabled. FANZi's built-in VRAM Guard now uses a 2048 MB explorer limit with a 30-minute cooldown and max 2 restarts per session.
- **Also:** the "Fanzi failed" report on 23 Dec was checked - FANZi v15.0.7 was simply not running (no crash log or event-log fault for FANZi today; the last crash log was an old socket-task log from 22 Dec). It was relaunched, `/api/status` answered with live CPU/fan readings, and the OpenRGB + MAXSUN Sync service came up. Google profile refresh logs a DNS `oauth2.googleapis.com` failure when the network blocks that host (cosmetic; sync/updates still work). A new 15.0.8 test batch covers duplicate grouping, SHA-256, min-size filter, permanent delete, hosts parsing, Format Master guardrails/scripts/labels.

### What's new in v15.0.7 - Health FIX button (optional one-click fixes), leaner FANZi (fewer threads/RAM), 30s Network Analysis + editable report, Live Network Graph, Cooling Cycles (production)

- **RGB Studio buttons no longer freeze the UI.** Studio scenes, "Test RGB" and the instant global colour swatches push their colour on a background task (latest colour wins) instead of making the UI thread wait for OpenRGB / MAXSUN Sync; the software `blur()` passes on the RGB orbs are gone (soft radial glow instead), the rotating studio rings pause while FANZi is not the active window, the preview only repaints when the colour actually changed and only while the RGB tab is visible, and rapid colour changes coalesce their settings writes. Test RGB pauses the effect frame loop while it cycles red → green → blue → white → black, so the test colours are no longer overwritten 100 ms after each step.
- **PawnIO repair.** A leftover PawnIO service registration without the `ROOT\PAWNIO` device (OpenRGB logged "Could not open PawnIO" and hid all SMBus hardware: RGB RAM + motherboard RGB) is now detected as *not installed*, so the Install/Repair flow re-creates the device. With PawnIO working, OpenRGB detects the Kingston Fury DDR5 DRAM controller on the MS-iCraft X870M.
- **MAXSUN Sync install / repair banner** (MAXSUN boards): FANZi downloads the official MAXSUN Sync 2 package from `download.maxsun.com.cn`, verifies the pinned SHA-256 and MAXSUN's Authenticode signature, installs it silently, registers + auto-starts `MaxsunSyncService` and closes the MAXSUN UI so its saved effect does not fight FANZi. `MaxsunSyncRgbService` then drives the **MAXSUN motherboard ARGB chain** (the 390-LED `MAXSUN MOTHERBOARD LED ENE` HAL behind box fans / case lighting) and the **KINGSTON DRAM LED** HAL for RGB RAM; the first RAM Static switch gets a 20 s reply timeout instead of being re-sent every frame. Self-Doctor / the RGB service also start a stopped `MaxsunSyncService`.
- **Deep scan** now explains the MAXSUN ARGB chain (`Board ARGB chain` zone) and points MAXSUN boards at the official MAXSUN Sync service.
- **Fan safety — FANZi never stops, and never slows, your fans.** Handing a header to "automatic" verifies the fan is still spinning ~0.6 s later and immediately re-applies a safe software duty (never lower than its previous speed; floor 75 % fans / 100 % pumps) if the hand-back stopped it. Exit and crash hand-backs leave BIOS/auto-controlled headers completely untouched and never lower a software-controlled fan (only a fan below the safe floor is raised). On the first snapshot after start-up, any channel left in software control at/below the safe-hold floor by an old exit or crash is handed back to automatic/BIOS with the same RPM-verified path, so the board's own fan curve resumes; faster settings are left alone.
- **Tasks tab sub-tabs + per-row End.** `Processes · End Tasks` and `GPU Monitor & History` are now separate pill tabs, each using the full page height — the live process table is no longer pushed below the GPU panel. Every process row has an **End** button, plus the existing Trim RAM / Freeze / Resume / priority / End Task / End Selected dock and a name/title filter box.
- **Network per-process actions.** Each row in *Network usage — what used what, when & where* (last 60 min and saved history) now has **End process**, **Limit 1 Mbps**, **Limit 5 Mbps**, **Block** (Windows Firewall) and **Clear** buttons; live rows show "running" and the End button is disabled for processes that already exited. Action feedback appears in a status line under the usage list.
- **Cloud Sync card & Overlay.** The "Auto-sync daily at 12:00 · last · next" line is no longer written on the Cloud Sync card (daily 12:00 two-way sync still runs). Showing the overlay from the title-bar **Overlay** button or Ctrl+O always opens the full overlay card, even if it was last collapsed to the tiny Floating Ball Form.
- **Dashboard pulse strip — Power · Daily · Network · Process.** Under the hero gauges the dashboard now shows four live tiles with bars: **System Power** (live estimated watts, CPU/GPU breakdown, 650 W bar), **Energy Today** (kWh accrued today while FANZi runs, average watts since start, 3 kWh bar), **Network Live** (download / upload rates with two bars + the top network app from the last 60 minutes) and **Top Process** (busiest process by CPU with CPU and RAM-share bars, plus process count / total CPU / total RAM in the strip header).
- **Cooling Cycles — 20 s full-system purge.** A dashboard card runs every controllable fan at 100 % for 20 s — taking over BIOS-controlled board headers accurately for the burst, leaving protected pumps on BIOS/firmware — then restores each fan's previous software duty or verified BIOS control (rescue floor 75 %, never 0 %). Schedule Off / 15 / 30 / 60 / 120 min (scheduled cycle only when warm/loaded: CPU ≥ 65 °C, GPU ≥ 60 °C or ≥ 35 % load), **As needed** at CPU ≥ 82 °C or GPU ≥ 80 °C (5 min gap), or press **❄ RUN 20s COOLING CYCLE**.
- **Health FIX button (optional one-click fixes) + leaner FANZi.** Under the IO-NITY HEALTH gauge, **🔧 FIX** opens optional fixes matched to the current health findings (cooling cycle, Balanced/Boost fan tuning, Max Cool, stabilise thermals) with a status line. To keep FANZi itself light: hidden tabs stop heavy sampling (process list 2 s → 6 s hidden, no hidden network chart rebuild), stale GPU PID cache is pruned, FANZi runs GC + `EmptyWorkingSet` every 5 min, and the dashboard TOP PROCESS tile excludes FANZi itself.
- **In-Depth Network Analysis (30 s) + editable report.** **▶ RUN 30s DEEP ANALYSIS** on the Network tab samples throughput every 2 s for 30 s, probes latency/jitter/loss to 8.8.8.8 & 1.1.1.1, times DNS for 3 hosts, reads adapter IP/gateway/DNS/link config, counts connections and listening ports (flags risky exposed ports), adds live app/top-endpoint/QoS context, and saves a Markdown report to `<diagnostics>\network\deep\`. The report is shown in an editable box — change/add anything and press **💾 Save edits to report** (writes back to the file); **Open report folder** opens it.
- **Live Network Graph + Where It Went.** Network tab: a real-time 60-second download/upload chart with **graph markers** for `PEAK ↓`, `PEAK ↑` and `TOP: app`, a live summary + top-app line, and a ranked **Where It Went — Top Endpoints** list (process + PID → host / IP:port / service / protocol / bytes ↓↑ / share bar / first–last seen) from the kernel ETW tracker; the top endpoint is also shown on the graph card.
- **Corsair 3-fan AIO pump identity.** Corsair / iCUE / Commander / TITAN are recognised as liquid coolers (pump protected, e.g. “Corsair AIO · 3-fan radiator · pump protected”); a header flagged only by steady high RPM is explained as an AIO pump on that motherboard header so you can confirm/change its Role on the Fans tab.

### What's new in v15.0.0 - Diagnostics, GPU Monitor, AiP Protection, Watchman &amp; VRAM Hardening (preview, local only)

- **Dedicated diagnostics folder** (Settings → Logs &amp; Diagnostics): one folder for app logs (`logs\`), telemetry (`telemetry\`), network history (`network\network-YYYYMMDD.jsonl`), GPU history (`gpu\gpu-YYYYMMDD.jsonl` + human-readable `gpu\vram_watch.txt`), AiP reports (`metrics\aip\`) and exports. Default `%APPDATA%\FANZI`; choose any folder, open it or reset to default. Retention 7 / 14 / 30 / 90 / 365 days; if the chosen folder is unwritable FANZi falls back safely and says why.
- **Network usage history — what, when, where.** Network tab → “NETWORK USAGE – WHAT USED WHAT, WHEN &amp; WHERE (LAST 60 MINUTES)”: real per-process bytes from a kernel ETW session (TCP/UDP IPv4+IPv6, PID + remote endpoint, reverse-DNS / provider label), ranked top → low with bytes, share % and active minutes, expandable destinations (host, IP:port, service, protocol, first–last seen), a 60-minute traffic chart and a History box that loads any saved day. The installed EXE runs elevated, which is what the ETW tracker needs; without elevation the panel says so honestly and shows live adapter totals.
- **GPU Monitor + VRAM watch.** Tasks tab → GPU MONITOR: board summary (temperature, fan %, power W, VRAM used/total, GPU %) including NVIDIA **P-state**, live processes ranked by VRAM / GPU %, 60-minute GPU % and VRAM charts, “held the GPU for X min” ranking and collapsible saved-day history. Every minute also appends a `gpu\vram_watch.txt` block in the classic watch layout.
- **AiP – Artificial Intelligence Protection by Ionity Global** (Settings): one button runs a full protection pass with live progress (percent, current step, what it is doing): crash forensics (Kernel-Power 41, WER 1001/1019 bugcheck + blamed driver, Display TDR 4101, nvlddmkm 153), GPU driver &amp; Plug-and-Play device health, registry / boot hygiene, live resource holders (GPU, disk I/O, TCP connections per process, memory), safe automatic fixes, optional **Deep Windows integrity** (DISM component store + SFC /scannow) and a scored report saved to `metrics\aip\aip-YYYYMMDD-HHmmss.txt`. **It never deletes files, dumps, caches or logs**, never forces a reboot and never removes startup entries.
- **HARDEN VRAM** (checkbox in the AiP card, on by default): closes `NVIDIA Overlay.exe`, writes the GPU / VRAM hardening registry preset, restarts `explorer.exe`, compares `nvidia-smi` (memory.used, memory.total, power.draw, temperature.gpu, pstate) before and after, and lists every old → new value in the AiP report. A restart is required for HAGS / TDR / MPO.
- **Watchman — built-in Ai telemetry worker** (Settings): watches every telemetry frame (evaluates every 5 s) for CPU temperature above your alert line, GPU temperature, VRAM exhaustion and RAM pressure, and warns via the tray (window hidden) or an in-app toast (window visible). “Watchman on” and “Tray notifications” can each be switched off; alerts have a 10-minute per-topic cooldown.
- **Ionity VRAM Guard — native self-healing watchdog** (ported from `Install-Ionity-VRAM-Guard.ps1`; Settings → Watchman → VRAM Guard): runs inside FANZi every 30 s using the same GPU sample as the GPU Monitor. Closes respawned `NVIDIA Overlay` processes, restarts `explorer.exe` when its dedicated VRAM passes **600 MB**, respawns `dwm.exe` (winlogon restarts it) when it passes **1800 MB** at most once per 30 minutes, and logs `[HIGH-VRAM-WARN]` above **8500 MB** with the top five VRAM holders. Logs to `gpu\vram_guard.log`; switches: `Guard on`, `Auto-heal` (off = warnings only). Unlike the PowerShell script it needs no extra scheduled task or loose scripts while FANZi is running, and it does not clear shader caches or delete files. (Use AiP → HARDEN VRAM for the permanent registry hardening + registry backups.)
- **AiP — Diagnostics only scan**: tick “Diagnostics only” in the AiP card (or untick everything else) to run the read-only scan without any repair: crash forensics (BugCheck, Kernel-Power 41, WER 1019 driver blame, `nvlddmkm` 153, Display 4101), GPU driver + Plug-and-Play device health, **DWM Authenticode signature**, registry/boot hygiene, live top dedicated VRAM by process, top GPU engine %, disk I/O hogs, established TCP connections per process and memory pressure. No registry writes, no process actions, no DISM/SFC and no VRAM hardening — a scored report is still written to `metrics\aip\`.
- **Mail &amp; legal telemetry** (already in v14, confirmed in v15): 95 °C CPU alert with toast/tray popup and optional Mario warning sound at the alert, Google sign-in via the built-in desktop OAuth client (PKCE, `gmail.send`) with Gmail fallback for temperature alerts when SMTP is not configured, weekly stats report e-mailed to the connected Google address once per 7 days, and one tiny anonymous usage ping per day with a toggle (off = nothing sent).
- **Overlay button** keeps its label in the title bar at every window width (it no longer collapses to an icon-only button at narrow widths).
- **Google Drive auto-sync — daily at 12:00**: the manual Sync Up / Sync Down buttons are gone. Once signed in, FANZi merges the cloud bundle with your local profiles and pushes the result automatically every day at **12:00 local time** (if the PC was off at noon it runs on the first tick after 12:00; never more than once a day). The Cloud Sync card shows `Auto-sync daily at 12:00 · last … · next …`; signing in syncs immediately.
- **One main action button per tab**: a clean rounded pill in the ionity.co.za gradient (`#0079E3 → #00D2FF → #7A5CFF`) floats at the bottom-right of the tab area and follows the active tab — `APPLY AEDi TUNE` (Dashboard), `APPLY FANS`, `SCAN SENSORS`, `APPLY RGB`, `SCAN PROCESSES`, `SCAN NETWORK`, `SCAN POWER`, `SCAN CLEANER`, `SCAN HEALTH`, `RUN BENCH`, `RUN SELF-DOCTOR`, `RUN AiP PROTECTION`, `SCAN BROWSER`, `SCAN DUPLICATES` / `RUN SECURITY SCAN` / `SCAN NETGUARD` / `RESET CLIPBOARD` (Care).
- **Google sign-in redirect page — ionity.co.za theme**: dark `#07080D` canvas with grid + glow, Space Grotesk / Inter / JetBrains Mono, blue→cyan→violet gradient pill; shows the real sign-in outcome, “click here to close”, auto-closes after ~0.9 s, falls back to auto-redirect to `ionity.co.za` when the browser blocks `window.close()`.
- **Watcher — local neuro-symbolic Ai worker** (`src/Fanzi.FanControl/AI/Watcher/`, Settings card): telemetry → relation graph (GAT-style attention over signal edges) → tiny native GRU cell (anomaly score) → symbolic rules whose every threshold and percentage is verified with **exact rational arithmetic** (`BigInteger` fractions, Neumathway-style). Guardrails whitelist claims/actions (telemetry + approved FANZi verbs only; no medical/legal/financial advice), and the privacy layer strips details (e-mails, IPs, URLs, paths, hostnames, tokens) while capturing anonymous numeric/categorical usage locally in `<diagnostics>\watcher\observations.jsonl` + `usage-YYYYMMDD.json` (nothing uploaded). The engine is self-contained C# (no Python, no NuGet, no network). A note on the upstream project: `github.com/christopherhamonangan/Neumathway` (Apache-2.0) is a 2.47M-parameter PyTorch model; Watcher is a native C# implementation of the same neuro-symbolic idea and does **not** embed that pretrained `.pth` checkpoint.
- **CPU & background behaviour fixes (v15.0.0)**: reverse-DNS lookups now pass a real timeout token and always observe their task (no more `UnobservedTaskException` / “No such host is known” crash-log spam every 30–60 s; duplicate non-fatal crash logs are limited to one per 30 min). Neon edge frame, thermal frame and pointer aura **pause whenever FANZi is not the active window** (FPS caps 50 → 30); redundant software `blur()` passes on the logo glows are gone; live-sync panels run at 1 s when focused, 2.5 s when visible-but-unfocused and 5 s when hidden/minimised (was 0.5 s), hardware polling drops to the reduced interval when unfocused, the process list refreshes every 2 s, network usage/GPU history refresh at 5 s and never re-read their JSONL from disk on the fast UI tick.

#### HARDEN VRAM — the exact hardening preset (also run by AiP)

```bat
nvidia-smi --query-gpu=memory.used,memory.total,power.draw,temperature.gpu,pstate --format=csv,noheader
taskkill /F /IM "NVIDIA Overlay.exe" 2>nul
taskkill /F /IM explorer.exe & start explorer.exe

reg add "HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers" /v HwSchMode /t REG_DWORD /d 1 /f
reg add "HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers" /v TdrDelay /t REG_DWORD /d 10 /f
reg add "HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers" /v TdrDdiDelay /t REG_DWORD /d 10 /f
reg add "HKLM\SOFTWARE\Microsoft\Windows\Dwm" /v OverlayTestMode /t REG_DWORD /d 5 /f
reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize" /v EnableTransparency /t REG_DWORD /d 0 /f
reg add "HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate" /v ExcludeWUDriversInQualityUpdate /t REG_DWORD /d 1 /f

timeout /t 2 >nul
nvidia-smi --query-gpu=memory.used,memory.total,power.draw,temperature.gpu,pstate --format=csv,noheader
```

| Value | What it does | Takes effect |
|---|---|---|
| `HwSchMode = 1` | Hardware-accelerated GPU scheduling **off** (classic scheduling; often calmer VRAM behaviour when the GPU driver has been resetting / nvlddmkm crashes occur) | reboot |
| `TdrDelay = 10`, `TdrDdiDelay = 10` | GPU recovery timeout raised from the Windows defaults (2 s / 5 s) to 10 s so long shader / compute stalls recover instead of faulting | reboot |
| `OverlayTestMode = 5` (DWM) | Multi-Plane Overlay (MPO) **off** — the standard workaround for NVIDIA overlay flicker, black screens and overlay-related driver hangs | reboot / shell restart |
| `EnableTransparency = 0` (HKCU) | Windows transparency effects off — less DWM / composition VRAM and GPU load | immediate |
| `ExcludeWUDriversInQualityUpdate = 1` | Windows Update quality updates no longer replace GPU drivers; install drivers deliberately (NVIDIA / AMD / Intel) | next update scan |
| Close `NVIDIA Overlay.exe` + restart `explorer.exe` | Frees overlay GPU/VRAM and reloads the DWM shell so the overlay settings load | immediate |

Notes: AiP never deletes files, dumps, caches or logs during hardening; each registry value is read back and the before → after pair is written to the AiP report so any value can be undone in `regedit`. Close unsaved work before running AiP with HARDEN VRAM enabled, because restarting `explorer.exe` briefly closes File Explorer windows. Without administrator rights only the HKCU value can be written; the AiP report lists which values were refused.

### What's new in v13.0.0 — Browser & Network Care tab (preview, local only)

- **New Browser tab** (13th tab, after Settings; can be hidden in Settings → Modular Sections). The Studios drawer
  trigger moved into the title bar so all 13 tabs fit cleanly at 1400 px (large chips) and 1100 px (compact).
- **Browser launcher:** pick any detected browser from a dropdown (default browser listed first), type an address or
  search words and press Enter, Home button, *Windows Default*, *Windows default apps*, saved Home URL and pinned
  quick links. Settings (preferred browser, home, quick links, history) are remembered.
- **Profiles, extensions & audit:** per-browser profile picker (Default, Profile 1, Firefox profiles…), cookie /
  history / cache / site-data sizes, installed extension list (names & versions read from manifests), open profile /
  extensions folder.
- **Cookies, site data & history:** *Export cookies* to `Documents\FANZi\BrowserExport`, *Copy cookies export*
  (export + path to clipboard at once), **Cookie Guard** (automatic timestamped backup in
  `%APPDATA%\FANZi\browser-guard\backups` before any wipe, with one-click restore), *Clear cookies*, *Clear history*,
  *Clear caches & sockets* (disk/GPU/shader/service-worker caches), *Wipe site data* (local/session storage,
  IndexedDB, service workers, databases) and *Wipe everything*. Bookmarks, passwords and downloads are never touched.
- **Ad & tracker blocker (filters):** Windows hosts-file blocker between FANZi markers — 56 built-in ad/tracker
  domains plus your own custom domain chips; toggle, apply and reset. Needs Administrator.
- **DNS & network repair:** DNS presets (Automatic/DHCP, Cloudflare, Google, Quad9, AdGuard, OpenDNS), Flush DNS,
  Renew IP, and *Reset network stack* (Winsock + TCP/IP + WinHTTP proxy + DNS flush).
- **FANZi browser history (local):** pages opened from the tab, copy list or clear.

### What's new in v12.0.0 — Professional Edition (preview, local only)

- **Matched instrument dials.** The Dashboard's three gauges now share one diameter (170 px), ring thickness (12 px),
  typography and accent language. The spinning rainbow aura and heavy glow are dialled back to a soft halo, major scale
  ticks inherit the dial's accent colour, and the health grade is a calm glass chip instead of a loud gradient pill.
- **Headings that flare.** Page headings are now 25 px luminous ice-white→cyan gradient titles with a glowing flare bar
  underneath, so the tab you opened is unmistakable.
- **Logs & Diagnostics — local only.** A dedicated Settings card: local diagnostic log switch, log detail (All /
  Warnings & Errors / Errors only), retention (3 / 7 / 14 / 30 days), KB-capped local telemetry snapshots, filter chips,
  live log viewer and *Save Local Snapshot* — everything stays in `%APPDATA%\FANZi`; the cloud/Firebase sharing toggle is gone.
- **Quick Overlay button.** A one-click *Overlay* button now sits in the title bar next to the Gear (same as Ctrl+O),
  lighting up while the desktop overlay is visible.

### What's new in v11.2.0 (border & identity fix)

- **Border glow fixed.** The running RGB border's inward glow was 22 px wide — wider than the 7 px corner radius, so
  the glow layer had no corner arcs and painted blocky patches over the title-bar corners and the left studio rail
  (very visible with the Neon RGB style and Reduce motion). The glow is now an 8 px, softer halo with proper rounded
  corner arcs; the line stays crisp and the studio rail is no longer washed over.
- **Bigger IONITY logo.** The title-bar logo is now shown at its true 3:2 aspect ratio (92×62 px, up from a squashed
  56×56) inside a larger soft halo; the title bar grew to 78 px to frame it.

### What's new in v11.1.0 (refinement)

- **Subtle aura.** The mouse-following sensing aura is now just a soft, faint cyan/sapphire light that lazily
  follows the cursor — the reticle ring, constellation lines and dot nodes were removed.
- **Refined, larger tabs.** At normal window sizes (≥ 1330 px) the twelve tabs are larger floating glass chips:
  10.8 px bold labels, 16 px icons, a wide icon–label gap, rounded corners, an accent-gradient border and a soft
  glow on the selected tab. Below 1330 px the window switches to compact tabs so all twelve still fit on one row
  at 1100 px.
- **Dashboard Automation bar.** A slim bar under Autopilot shows the live automation summary, a one-click quick-add
  dropdown (quiet at 22:00, balanced at 08:00, cool on game start, Ionity blue at 18:00, eco when idle) and a
  Manage button that jumps to the Automation Center.

### What's new in v11.0.0

**Automation Center.** A new card at the top of Settings schedules FANZi to run by itself: pick an action
(cooling profile, RGB scene, cleaner tune-up, power plan or the safety guard), a trigger (every day at a chosen
hour, at FANZi startup, when a game starts, when the CPU reaches 80 °C, or when the PC goes idle) and press
*Add rule*. Rules can be switched on/off individually, run now, removed, and survive restarts. The scheduling
logic is pure and unit-tested (`AutomationEngine`).

**Ten main global languages — 22 languages in total.** The world's ten most-spoken languages — English, 简体中文,
हिन्दी, Español, Français, العربية, বাংলা, Português, Русский and اردو — are listed first and fully translated
(including the new Automation Center), followed by Deutsch, 日本語, 한국어, 繁體中文, Afrikaans, isiZulu, Nederlands,
Italiano, Polski, Українська and Türkçe. OS auto-detect now maps `bn`/`ur` cultures too, and Urdu joins Arabic as
right-to-left.

**Translucent icon watermarks on every tab.** All twelve tabs now show their own large, low-opacity IONITY icon
in the glass background — the same visual language as the dashboard hero and HUD tiles.

**RGB fixes.**
- Dragging the R/G/B, brightness or speed sliders (or picking a mood / studio scene) now pauses Smart Ambient so
  the change shows immediately. Before, Auto — which is on by default — kept overriding manual edits.
- Rainbow brightness is applied once (it was squared, so 50 % showed at 25 %); night dimming no longer dims
  rainbow to near-black.
- The built-in `DirectRgbController` now tracks per-LED and per-zone frames on its virtual devices.

**Refined controls.** Dark, consistent ComboBox dropdown popups with clear hover/selected rows; roomier tab
headers with larger, properly spaced icons; the Settings language picker shows the ten main languages first.

### What's new in v4.6.0

**AEDi Autopilot — one switch for cooling.** A card at the top of the Dashboard with one switch and one choice
(*Quiet / Balanced / Cool*). While it is on, AEDi works out what the PC is doing — idle, everyday use, gaming, heavy work,
quiet hours (22:00 – 07:00), or a part close to its limit — picks the matching fan curve, and drives the CPU fan **and the
system fans** (which were manual-only before) from the combined CPU + GPU heat. Scenes need 20 s to change, duties are
slew-limited, and a part at 90 °C (CPU) / 88 °C (GPU) gets full airflow at once. A pump is never driven; headers the BIOS
owns are only watched, with a one-click *Let Autopilot set them*. Off hands every fan back. Off by default.

**Side bar.** The AEDi side bar (search, quick ping, Google profile) minimises into a 44 px rail with the » button in
its header; « brings it back. The choice is saved.

**RGB that looks after itself.** The RGB tab opens in a Simple view for everyone: on / off, Auto, Take over,
brightness and themes. Effects, colour sliders, RAM / SMBus options, OpenRGB port and endpoint, zones and the hardware
scan are behind the Advanced switch. **Take over** (on by default) closes other lighting-only apps — Aura, Mystic Light,
RGB Fusion, Polychrome, SignalRGB, RAM vendor tools — for the Windows session so FANZi's colours are not overwritten,
then rescans. Suites that also run fans, pumps or peripherals (iCUE, NZXT CAM, L-Connect, Armoury Crate, MSI Center,
Gigabyte Control Center, Synapse, G HUB …) are never closed automatically. One attempt a minute, three per app, then
the banner asks. New installs start with Auto on.

**Sign in with Google out of the box.** Official builds carry the FANZi Desktop OAuth client, so no `google_oauth.json`
has to be fetched by the user. To build with it, save the client JSON (Google Cloud console → Download JSON) as
`google_oauth.json` next to `FANZI.slnx` (git-ignored); CI writes it from the `GOOGLE_OAUTH_JSON` repository secret.

**Fixed**

| Fault | Cause | Fix |
|---|---|---|
| ~350 "Anomaly detected" alerts a day on a healthy PC | 2.5σ of the last minute: on a steady system (σ ≈ 0.2 °C) any 1 °C step was a "spike", every BIOS curve step an "unusual fan speed" | A spike is ≥ 12 °C above the baseline at ≥ 70 °C for 3 polls; fan-speed changes are no longer reported, only a stall or a fan slowing while hot |
| Zero-RPM curve made the fan jump to 100 % | 0 RPM at 0 % duty counted as a fan stall (critical ⇒ full speed) | A fan stopped on purpose is not a stall; a stall needs 3 polls |
| "Game Mode" permanently on | Steam, Battle.net, Epic, EA, Ubisoft, GOG and Riot launchers were listed as games | Launchers removed; editors / OBS / Java count only with GPU load |
| Game session always "0 min"; Game Mode never ended | The clock restarted on every 5 s scan; exit needed the CPU under 50 °C | The clock runs; the session ends when the game is gone and the GPU is quiet |
| E-mail alerts stopped after every restart | SMTP host / port / user / password were never saved | Saved in settings; the password through Windows DPAPI (never clear text) |
| A cleared alert address came back; mails to an empty address | Clearing the box was not saved and "configured" stayed true | Saved, and e-mail is off without an address |
| Anomaly banner stayed after switching detection off | Only cleared while detection was on | Cleared |
| A fatal crash left fans at their last duty | Only the normal exit path handed fans back | CrashGuard hands every channel back before the restart |
| AEDi search opened the wrong tab ("settings" → Alerts, "email alerts" → Bench); most quick commands matched nothing | Tab numbers predated the Bench tab; quick commands were compared with the wrong field | Correct tab numbers; commands resolve by title |
| `build.ps1` did not parse in Windows PowerShell 5.1 | UTF-8 dashes read as ANSI closing quotes | ASCII-only script |
| Unit tests wrote "test storm" errors into the user's real FANZi log | AppLog's default directory was the live %APPDATA% folder | Test host logs to a temp folder |

**Updated**: Avalonia 11.3.23 (DataGrid 11.3.13), CommunityToolkit.Mvvm 8.4.2, test SDK 18.12.0. Avalonia 12 is a breaking
major and is not part of this release.

### What's new in v4.5.1

- **Update now.** Settings → Updates: *Check now* asks GitHub for the latest release; *Update now* downloads the Windows build,
  checks it against the release's `SHA256SUMS.txt`, replaces the program file in place and restarts FANZi (settings, profiles and
  AEDi data are kept; the fans go back to automatic during the restart). A download that has no published checksum, or does not
  match it, is not installed. macOS / Linux: the button opens the download page.
- **Automatic update check can be switched off** (Settings → Updates). The title-bar badge now opens that card.
- **Proprietary license.** FANZi IO-nity is proprietary software owned by Ionity Global (Pty) Ltd (All Rights Reserved, NOT open source); see [LICENSE](LICENSE) and
  [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- Fixed: *Open overlay settings* jumped to the Alerts tab instead of Settings.

### What's new in v4.5.0

- **AIO pumps are detected and protected.** A channel is a pump when its name says so (`Pump`, `AIO_PUMP`, `W_PUMP+`), when it is
  a USB liquid cooler, when its RPM looks like one (fast, flat, well above the fans) or when you say so in the row's **role**
  picker. A pump is read-only by default and stays on the BIOS / device curve; AI Auto-Fan, profiles and the dashboard slider never
  drive it. Earlier versions could pick the pump as "the CPU fan" (the fastest-spinning channel) and run the fan curve on it.
  Switch protection off (Fans tab → Pump protection) to set it yourself — then it is held between 60 % and your cap.
- **System fans are visible and controllable as a group.** The HUD shows system-fan speed next to the CPU fan, the dashboard
  cooling card lists every channel, and the Fans tab has a **System fans** slider with Apply, plus **Apply all** and **All to
  Auto**. A locked row says why (BIOS control / pump protection / read-only hardware) with an **Unlock** button where it applies.
- **RGB coexists with the motherboard / RAM vendor app.** RAM sticks and onboard LEDs sit on the board's SMBus, which tolerates one
  writer. When the lighting part of a vendor suite (Aura / LightingService, Mystic Light, RGB Fusion, Polychrome), iCUE,
  SignalRGB or a RAM maker's tool is running, FANZi now leaves that bus alone — OpenRGB is started with its SMBus RAM / board detectors off and nothing is written to
  those devices — and lights the rest (keyboard, mouse, GPU, hubs, monitor). FANZi never closes another app on its own. RGB tab →
  *RAM / onboard lighting owner*: Automatic, always the vendor app, or FANZi.
- **Zone segments.** Per-zone control gains an on/off switch, 1–8 segments, patterns (Solid, Gradient, Alternate, Chase, Mirror),
  reverse, a second colour, brightness and speed per zone, *Copy to all* and *Reset segments*. Saved per zone.
- **Apply / Revert, Simple view, Auto.** *Instant* shows every change at once; *Use Apply* holds changes until **Apply** (Revert
  drops them). *Simple* view keeps Auto, effects, colours and themes; *Advanced* shows everything (upgrades stay on Advanced).
  **Auto** is one switch for Smart Ambient + night dimming + the overheat alert.
- **Calmer AEDi lighting.** Scenes hold for a dwell time and release with hysteresis instead of flapping at a threshold, a short
  alt-tab does not drop the game scene, scene changes cross-fade, and night dimming fades in over 45 minutes.
- **WISP inside FANZi.** [WISP — Aura Wisp](https://ionity.digital/#wisp) is now an additional Ionity application on the Tools tab
  (**Ionity apps**): FANZi finds the installed or portable WISP, shows its version and whether it is running, and gives you one
  **Launch WISP** button (plus *Get WISP* / *Locate WISP.exe…* when it is not installed). WISP mirrors the aura onto the case through
  the very OpenRGB server FANZi runs, so the two now sit together.
- **Unseen WISP monitor.** A 10-second background check with no UI of its own notices when WISP starts, stops or crashes and logs it;
  with **Keep WISP running** on, FANZi quietly starts it again (45 s back-off, remembered in `%APPDATA%\FANZI\wisp-keep.flag`).

### What's new in v4.4.0

- **AEDi Cooling Fingerprint (new AI).** FANZi learns your cooler's thermal resistance - how many °C each extra CPU watt costs
  (K/W) - from normal use, per fan-speed band, so room temperature and the BIOS fan curve don't fool it. Dust, a clogged filter,
  drying thermal paste or a tired AIO raise that number slowly; AEDi tracks the trend and forecasts *"clean the cooling in ~N
  days"*. Fan tachometers are fingerprinted too: a fan that spins ≥ 15 % slower at the same duty is flagged for bearing wear or a
  blockage. Learned locally in `%APPDATA%\FANZI\ai`, nothing leaves the PC. Dashboard → AEDi Cooling Fingerprint.
- **AEDi Self-Doctor (auto-debugging).** Every 30 s FANZi checks itself - sensors, fans, RGB link, MAXSUN Sync service, memory,
  window responsiveness and the error log - and repairs what it safely can: reopens the sensor driver, reconnects lighting, restarts
  MaxsunSyncService, compacts memory. Error storms save a diagnostics bundle (logs, crash logs, redacted settings) to
  `Documents\FANZi\Diagnostics` automatically. Dashboard → Self-Doctor, with *Run checks now* and *Save diagnostics*.
- **RAM through MAXSUN Sync.** On boards with MAXSUN Sync, RAM (and the MAXSUN board LEDs) are driven through MaxsunSyncService and
  the ENE HAL - the same path MAXSUN's own utility uses - and OpenRGB keeps off the DRAM SMBus controllers, so sticks never see two
  bus masters. Other PCs are unchanged.
- **Use BIOS fan settings** (Fans tab, on by default): fans on motherboard headers follow your BIOS Smart Fan curve; FANZi reads
  them. GPU and fan-hub channels stay controllable.
- **Installer upgrades in place.** It finds the installed FANZi (any folder), closes it gracefully, replaces the files and keeps
  your settings, profiles and AEDi data.

### What's new in v4.3.3

- **RAM drives through SMBus port 0.** When both PIIX4 ports read the sticks correctly, FANZi now picks port 0 - the port a clean
  OpenRGB detection registers the DIMM controllers on (AMD FCH 1022:790B). 4.3.2 picked port 1, whose copies don't reach the sticks
  on boards like the MAXSUN MS-iCraft X870M (Patriot DDR5 RGB in A2 / B2, ENE 0x71 / 0x73). Slots are never assumed: FANZi uses the
  addresses OpenRGB detects and the slot names Windows reports.
- **Sticks still frozen?** ENE controllers locked up by an older version (two ports writing at once) ignore every colour until they
  lose power: shut down, switch the PSU off for 30 s, then start again. A Windows restart is not enough.

### What's new in v4.3.2

- **RAM lighting fixed.** On AMD boards OpenRGB lists every ENE DRAM stick twice — once per SMBus host port (PIIX4 0 and 1) at the
  same address. 4.2 and earlier streamed colours through both entries; two host ports writing into one ENE controller corrupt its
  register pointer and the stick ignores every colour until a power-cycle (and reads back 0 / 249 / 257 LEDs). 4.3 drives one entry
  per stick through one host port per adapter (`SmbusMirrorResolver`), rate-limits SMBus devices to 5 fps, skips unchanged frames and adds **Re-sync RAM** plus a
  **Try SMBus port N** override in the RGB tab.
- **Typing FX.** Eight keystroke-reactive styles rendered per LED at 30 fps. The keyboard uses true key positions (OpenRGB LED names
  / matrix map, with an ANSI layout fallback); with *All devices* on, RAM, GPU, strips, mouse and monitor receive the same animation
  mapped onto their own LEDs. Only key *codes* are polled (GetAsyncKeyState); nothing is logged or sent.
- **Bench tab.** Baseline → all-core load → cooldown, sampled from FANZi's own monitor, scored 0–100 with a plain-language verdict,
  before/after comparison, session history and CSV export. Stops itself at 95 °C.

### What's new in v4.0.0

- **RGB Studio** — the RGB tab is rebuilt: a rotating rainbow orb, outlined cards and buttons painted in their own colours.
- **AEDi Lighting AI** — type a mood ("calm ocean", "fast cyberpunk party", "south africa"), or let Smart Ambient follow
  idle / work / gaming / heat. Thermal Guardian (on by default) flashes every device red when the CPU reaches 92 °C or the GPU 86 °C.
- **Deep scan** — explains exactly which RGB hardware FANZi can and cannot reach and why (RAM sticks vs ENE controllers,
  fan headers vs ARGB controllers, motherboard support, PawnIO, unclaimed USB RGB devices).
- **Overlay Studio** — Settings → Overlay Studio, or right-click the overlay. Title-bar **▣ Overlay** button, Ctrl+O, tray menu.
- **Outlined tabs** and **one synced update cycle** for every live panel.

---

## Requirements

### Runtime
| Requirement | Minimum |
|---|---|
| Operating System | Windows 10 / 11 (64-bit) for full hardware control |
| .NET Runtime | [.NET 10](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) |
| OpenRGB *(optional)* | [OpenRGB](https://openrgb.org) with SDK Server enabled (port 6742) |

### Build
| Tool | Version |
|---|---|
| .NET SDK | 10.0 or later |
| IDE | Visual Studio 2022+, JetBrains Rider, or VS Code with C# extension |

> **Admin rights:** LibreHardwareMonitor requires elevated privileges to read hardware sensors on Windows. Run FANZi as Administrator for full fan-control capability.

---

## Quick Start

```bash
# Clone the repository
git clone https://github.com/AntwerpDesignsIonity/FANZi.git
cd FANZi

# Run directly (Release mode)
dotnet run --project src/Fanzi.FanControl/Fanzi.FanControl.csproj --configuration Release
```

Or use the pre-made launchers in the `launchers/` directory:

| OS | Launcher |
|---|---|
| Windows | `launchers\FANZI-Windows.bat` |
| macOS | `launchers/FANZI-Mac.command` |
| Linux | `launchers/FANZI-Linux.sh` |

---

## Installation

### Option 1 — Run from Source

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).
2. Clone this repository.
3. Open a terminal in the repository root and run:
   ```bash
   dotnet run --project src/Fanzi.FanControl/Fanzi.FanControl.csproj --configuration Release
   ```

### Option 2 — Build a Self-Contained Executable (Windows)

```bash
dotnet publish src/Fanzi.FanControl/Fanzi.FanControl.csproj \
  -c Release \
  -r win-x64 \
  --self-contained true \
  -o ./publish
```

The output in `./publish/` contains a single folder you can copy anywhere and run.

### Option 3 — Open in Visual Studio / Rider

1. Open `FANZI.slnx` in Visual Studio 2022+ or JetBrains Rider.
2. Set `Fanzi.FanControl` as the startup project.
3. Press **Run** / **F5**.

---

## Usage

### Main Dashboard

On launch, FANZi polls all available hardware and displays:

- **CPU card** — package temp, average temp, hotspot, load %, clock MHz, package power, core voltage
- **GPU card** — core temp, hotspot temp, load %, clock MHz, power, VRAM used/total
- **Fan Channels panel** — one row per detected fan with current RPM and a % slider
- **Profiles panel** — tabbed list of saved profiles

### Controlling Fan Speed

1. Locate the fan channel you want to adjust in the **Fan Channels** panel.
2. Drag the slider or type a percentage into the numeric field.
3. Click **Apply** to commit the change to the hardware.
4. Click **Auto** to return the channel to motherboard-managed (automatic) control.

### Fan Profiles

1. Click **+ Add Profile** to create a new named profile.
2. Fill in:
   - **Name** — human-readable label
   - **CPU Fan %** — desired speed for the CPU fan
   - **Warning threshold °C** — temperature at which an email alert fires
   - **Email** — destination address for thermal alerts
   - **Per-channel %** — individual overrides for each detected fan channel
3. Click the profile tab to make it active; the percentages are applied automatically on startup.
4. Settings persist to `%APPDATA%\FANZI\settings.json`.

---

## RGB Lighting Effects

FANZi's built-in effects engine runs at 30 fps and drives all OpenRGB-connected devices.

### Effect Types

| Effect | Description |
|---|---|
| **Static** | Solid colour, no animation |
| **Pulse** | Brightness fades in and out (breathing) |
| **Rainbow** | Full HSV hue rotation across all LEDs |
| **ColorWave** | Colour sweeps across devices left-to-right |
| **TemperatureReactive** | Cool blue at idle → red at thermal limit |
| **CpuLoadReactive** | Speed and brightness follow CPU load % |
| **Performance** | Combines load (speed) with temperature (colour) |
| **Strobe** | Rapid flash |
| **DualColorFlash** | Alternates between two user-chosen colours |

### Built-in Theme Presets

| Preset | Effect | Description |
|---|---|---|
| 🌊 Ocean | Pulse | Deep blue breathing |
| 🔥 Inferno | ColorWave | Scorching rainbow wave |
| ❄ Glacier | Static | Ice-cold static glow |
| ⚡ Neon | DualColorFlash | Cyan/magenta dual flash |
| 🌿 Nature | Pulse | Calm green breathe |
| 🌅 Sunset | ColorWave | Orange to purple palette |
| 🌈 Spectrum | Rainbow | Full HSV rainbow cycle |
| 🩸 Blood Moon | Pulse | Deep crimson pulse |
| 🐧 Arctic | Static | Pure static ice white |
| 🌡 Temp Reactive | TemperatureReactive | Colour follows CPU/GPU temperature |
| 🚀 Performance | Performance | Speed + colour follow real load & temps |
| 💡 Strobe | Strobe | Rapid strobe flash |

### Connecting OpenRGB

FANZi targets **OpenRGB 1.0** (SDK server on port **6742**).

1. **Automatic:** open the RGB tab. If OpenRGB is not found, FANZi resolves the current Windows portable zip from [openrgb.org/releases.html](https://openrgb.org/releases.html) (with verified pinned fallbacks, HTTPS only), validates it and installs it to `%LOCALAPPDATA%\FANZI\OpenRGB`, then starts the SDK server. The FANZi installer does the same into `<install dir>\OpenRGB`.
2. **Existing install:** FANZi detects OpenRGB via common paths and the Windows Uninstall / App Paths registry keys. If it still can't find it, use **Locate OpenRGB.exe…** in the RGB tab; the path is saved in settings.
3. **Manual:** download OpenRGB yourself, enable **Settings → SDK Server → Start Server**, then click **Retry** in FANZi.

If installation or connection fails, the RGB tab keeps a banner with the exact error plus **Retry**, **Locate OpenRGB.exe…**, **Open download page** and **PawnIO** buttons. Automatic re-download is attempted at most once every 10 minutes.

**PawnIO:** since 1.0rc2, OpenRGB needs the [PawnIO](https://pawnio.eu) driver and Administrator rights to control RAM and motherboard RGB. FANZi runs as Administrator; when PawnIO is missing the RGB tab shows an **Install PawnIO** button that downloads the signed installer from `github.com/namazso/PawnIO.Setup` (Authenticode-verified, signer `namazso.eu`), runs it silently and restarts OpenRGB so the new devices appear. GPUs on NVIDIA NvAPI I2C work without PawnIO.

### How FANZi drives each device (v3.0)

Each device row in the RGB tab shows how it is controlled:

| Control | Devices | How colours are sent |
|---|---|---|
| **Per-LED** (Direct / Custom) | Motherboards, RAM, LED strips, monitors such as the ViewSonic XG270QG | Switched to the per-LED mode, then every frame goes out with `UpdateLeds`. |
| **Single colour** (Static) | GPUs with no per-LED mode, for example the ZOTAC RTX 30-series | The frame's average colour is written into the Static mode, at most every 120 ms and only when it changes. |
| **Effects only** | Devices that expose no colour mode | Listed, not coloured. |
| **Mirror** (4.3) | The same SMBus controller seen through a second host port | Listed, never written — see *RAM lighting* below. |

**RAM lighting (4.3):** the RGB tab shows a *RAM LIGHTING* line — which SMBus port drives the sticks and how many mirror entries were
skipped. **Re-sync RAM** re-applies Direct mode and re-sends the colour (the fix for "RAM stopped changing colour"); **Try SMBus port N**
flips the automatic port choice if colours still don't land; **Auto** returns to it. SMBus-attached devices receive at most one frame per
200 ms and never an unchanged frame.

Two OpenRGB 1.0 compatibility fixes make this work:

- **Mode packets:** OpenRGB.NET 3.1.1 sends direction `0xFFFFFFFF` for modes without a direction, and OpenRGB 1.0 rejects those packets silently. FANZi sends mode changes itself (`OpenRgbModeWriter`, SDK protocol 4) with direction `0`, and verifies every switch by reading the device back.
- **Server settings:** FANZi starts OpenRGB with a private config (`%LOCALAPPDATA%\FANZI\OpenRGB\config`) that enables `Server → legacy_workaround`. It also turns that flag on in `%APPDATA%\OpenRGB\OpenRGB.json`, keeping a `.fanzi-backup` copy. If a running server still refuses mode changes, FANZi restarts it once with these settings.

**Other RGB software:** SignalRGB, iCUE, Armoury Crate / Aura, MSI Center, RGB Fusion, Razer Synapse, NZXT CAM, G HUB, L-Connect, ZOTAC FireStorm / Spectra and ASRock Polychrome compete for the same hardware. When one is running, the RGB tab names it and offers **Close them**. That button closes those apps and rescans.

**Hardware check:** `$env:FANZI_HARDWARE_TESTS=1; dotnet test tests\Fanzi.FanControl.Tests --filter Category=Hardware` starts OpenRGB and sets every device to red, green and blue. An independent SDK client then confirms what OpenRGB applied, and the results are written to `%TEMP%\fanzi-rgb-live-report.txt`.

**Logs:** FANZi writes a daily log to `%APPDATA%\FANZI\logs\fanzi-yyyyMMdd.log` (kept 7 days), including every OpenRGB download, install and connection attempt. Crash logs are in `%APPDATA%\FANZI\crash-logs`.

---

## Email Notifications

FANZi can send a thermal-alert email when the CPU temperature exceeds the profile's warning threshold.

Configure SMTP settings in the **Profile** panel:
- SMTP Host (e.g. `smtp.gmail.com`)
- SMTP Port (e.g. `587`)
- SMTP Username / Password
- Recipient email address

Click **Send Test Email** to verify your settings before relying on them.

---

## Project Structure

```
FANZi/
├── FANZI.slnx                        # Solution file
├── FANZI.code-workspace               # VS Code workspace
├── README.md                          # This file
├── CONTRIBUTING.md                    # Contribution guide
├── launchers/
│   ├── FANZI-Windows.bat             # Windows launch script
│   ├── FANZI-Mac.command             # macOS launch script
│   └── FANZI-Linux.sh               # Linux launch script
└── src/
    └── Fanzi.FanControl/
        ├── Fanzi.FanControl.csproj   # Project file & NuGet dependencies
        ├── Program.cs                # Entry point
        ├── App.axaml / App.axaml.cs # Avalonia application root
        ├── Assets/                   # Icons and images
        ├── Models/                   # Plain data / record types
        ├── Services/                 # Business logic & hardware access
        ├── ViewModels/               # MVVM ViewModels (CommunityToolkit)
        └── Views/                    # Avalonia XAML views
```

See **[docs/FILE-STRUCTURE.md](docs/FILE-STRUCTURE.md)** for a detailed description of every file.

---

## Architecture

FANZi follows the **MVVM** (Model-View-ViewModel) pattern:

```
Views (AXAML)
   └── bind to ──► ViewModels (CommunityToolkit.Mvvm)
                       └── call ──► Services (interfaces)
                                       ├── HardwareMonitorService  (LibreHardwareMonitor)
                                       ├── OpenRgbService          (OpenRGB.NET)
                                       ├── SettingsService         (JSON persistence)
                                       └── EmailNotificationService (SMTP)
```

See **[docs/WIKI.md](docs/WIKI.md)** for a deeper architectural walkthrough.

---

## Contributing

Contributions are welcome! Please read **[CONTRIBUTING.md](CONTRIBUTING.md)** before submitting a pull request.

---

## License

FANZi IO-nity is proprietary, closed-source software (**NOT OPEN SOURCE**) under the **[Proprietary License](LICENSE)**. Copyright © 2018-2026 Antwerp Designs | **Ionity Global (Pty) Ltd**. All Rights Reserved.

Third-party components and their licences: **[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)**. The FANZi, IO-nity, Ionity and
AEDi names and logos are marks of Ionity Global (Pty) Ltd; the MIT licence does not grant trademark rights.

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org)
(applied for - releases are unsigned until the project is approved).

- Committers, reviewers and approvers: [Johan Wilhelm van Antwerp](https://github.com/AntwerpDesignsIonity)
- Signed binaries are built only by GitHub Actions from this repository; every signing request is approved by hand.
- Privacy: this program will not transfer any information to other networked systems unless specifically requested by the user
  or the person installing or operating it. Details: **[https://ionity.co.za/fanzi-privacy/#privacy-policy](https://ionity.co.za/fanzi-privacy/#privacy-policy)** and **[docs/CODE_SIGNING_POLICY.md](docs/CODE_SIGNING_POLICY.md)**.

---

*Built with ❤️ by Johan Wilhelm van Antwerp — Ionity Global*

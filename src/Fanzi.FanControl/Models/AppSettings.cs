using System;
using System.Collections.Generic;
using System.Linq;

namespace Fanzi.FanControl.Models;

public sealed class AppSettings
{
    /// <summary>Bumped when defaults change so old settings files get migrated.</summary>
    public int SettingsVersion { get; set; }

    public List<FanProfile> Profiles { get; set; } = new();
    public string? ActiveProfileId { get; set; }
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool AiAutoFanEnabled { get; set; }
    public bool AiAnomalyDetection { get; set; } = true;
    public int PollingIntervalSeconds { get; set; } = 1;
    public int ReducedPollingIntervalSeconds { get; set; } = 10;
    public string? LastExportPath { get; set; }

    /// <summary>User-selected OpenRGB.exe ("Locate OpenRGB.exe…"); null = auto-detect.</summary>
    public string? OpenRgbPath { get; set; }

    /// <summary>4.1: OpenRGB SDK endpoint host (null = this PC, 127.0.0.1). Another PC's address drives its OpenRGB.</summary>
    public string? OpenRgbHost { get; set; }

    /// <summary>4.1: OpenRGB SDK endpoint port (null = 6742).</summary>
    public int? OpenRgbPort { get; set; }

    // Modular tab visibility — let the user disable sections they don't need
    public bool ShowTaskManagerTab { get; set; } = true;
    public bool ShowNetworkManagerTab { get; set; } = true;
    public bool ShowPowerMonitorTab { get; set; } = true;
    public bool ShowSystemCleanerTab { get; set; } = true;
    /// <summary>v4.1.0 Tools tab (disk optimiser, drive health, repair, power &amp; gaming).</summary>
    public bool ShowToolsTab { get; set; } = true;
    /// <summary>4.3 Thermal Bench tab.</summary>
    public bool ShowBenchTab { get; set; } = true;

    // Overlay
    public bool OverlayTransparent { get; set; } = false;
    public double OverlayOpacity { get; set; } = 0.90;
    public bool OverlayTopmost { get; set; } = false;

    /// <summary>CPU temperature sparkline under the overlay's CPU gauge. Missing in older files → default on.</summary>
    public bool OverlayShowCpuHistory { get; set; } = true;

    // v4 overlay studio — every row of the mini overlay can be switched on/off. Missing in older files → defaults.
    public bool OverlayShowCpu { get; set; } = true;
    public bool OverlayShowGpu { get; set; } = true;
    public bool OverlayShowFan { get; set; } = true;
    public bool OverlayShowCpuLoad { get; set; } = true;
    public bool OverlayShowGpuLoad { get; set; } = true;
    public bool OverlayShowRam { get; set; } = true;
    public bool OverlayShowNetwork { get; set; } = true;
    public bool OverlayShowHealth { get; set; } = true;
    public bool OverlayShowClock { get; set; }

    /// <summary>Overlay zoom, 0.8–1.6 (1 = 300 px wide).</summary>
    public double OverlayScale { get; set; } = 1.0;

    /// <summary>Accent preset name (see OverlayAccents); "RGB Sync" follows the live RGB colour.</summary>
    public string OverlayAccent { get; set; } = "Ionity Blue";

    // v4 AEDi lighting (RGB tab). Thermal Guardian defaults on: a critical temperature turns the lights into an alert.
    // 4.6: new installs start with Auto on (Smart Ambient + night dimming); a saved file keeps what it says.
    public bool RgbSmartAmbient { get; set; } = true;
    public bool RgbThermalGuardian { get; set; } = true;
    public bool RgbNightDimming { get; set; } = true;

    /// <summary>
    /// 4.4: fans on motherboard headers follow the BIOS Smart Fan settings; FANZi only reads them. Default on — the
    /// BIOS curve is what the board vendor tuned, and it keeps working when FANZi is closed. GPU / fan-hub channels
    /// are unaffected.
    /// </summary>
    public bool FanBiosControl { get; set; } = true;

    /// <summary>4.5: pumps are read-only and stay on their BIOS / firmware speed (default on).</summary>
    public bool PumpProtectionEnabled { get; set; } = true;

    /// <summary>4.5: highest duty for a pump once the user unlocked pump control (60–100).</summary>
    public double PumpMaxPercent { get; set; } = 100;

    /// <summary>4.5: the user's role per fan channel id ("Pump", "SystemFan", "CpuFan", "GpuFan"); absent = auto-detect.</summary>
    public Dictionary<string, string> FanChannelRoles { get; set; } = new();

    /// <summary>4.5: one duty for every system / case fan (the "System fans" group slider).</summary>
    public double SystemFansPercent { get; set; } = 50;

    /// <summary>
    /// 4.5 RGB coexistence: who drives SMBus lighting (RAM, onboard). "Auto" = the motherboard / RAM vendor's app when it
    /// is running, else FANZi. "Vendor" = FANZi never touches SMBus lighting. "Fanzi" = FANZi drives it (stop the vendor app first).
    /// </summary>
    public string RgbSmbusPolicy { get; set; } = "Auto";

    /// <summary>4.5: RGB changes apply as you make them (true) or wait for Apply (false).</summary>
    public bool RgbLiveApply { get; set; } = true;

    /// <summary>4.5: Simple RGB layout (Auto switch, moods, brightness) — Advanced shows every control.</summary>
    public bool RgbSimpleMode { get; set; } = true;

    /// <summary>4.5: saved per-zone lighting ("device|zone" → settings): segments, direction, pattern, brightness…</summary>
    public Dictionary<string, RgbZoneSettings> RgbZones { get; set; } = new();

    /// <summary>4.5.1: check GitHub for a newer release automatically (30 s after start, every 12 h).</summary>
    public bool AutoUpdateCheck { get; set; } = true;

    /// <summary>4.5: per-zone control on (each zone / segment follows its own row).</summary>
    public bool RgbZoneMode { get; set; }

    /// <summary>4.5: one switch — AEDi picks scene, brightness and alerts from what the PC is doing.</summary>
    public bool RgbAuto { get; set; } = true;

    /// <summary>4.3: SMBus host port forced for mirrored RAM entries (null = automatic pick).</summary>
    public int? RgbRamSmbusPort { get; set; }

    /// <summary>4.3 Typing FX: reactive keystroke lighting on / off (default off until the user tries it).</summary>
    public bool RgbTypingFxEnabled { get; set; }

    /// <summary>4.3 Typing FX style name ("Ripple", "Pulse", "Line", "Area", "Fireworks", "Typewriter", "Matrix").</summary>
    public string RgbTypingFxStyle { get; set; } = "Ripple";

    /// <summary>4.3 Typing FX: also drive non-keyboard devices (RAM, GPU, strips) from keystrokes.</summary>
    public bool RgbTypingFxAllDevices { get; set; } = true;

    /// <summary>Last overlay position in screen pixels; null = default (top-right of the primary screen).</summary>
    public int? OverlayX { get; set; }
    public int? OverlayY { get; set; }

    /// <summary>In-app toast notifications (temperature, anomaly, OpenRGB, profile alerts); added in v4, default on.</summary>
    public bool ToastNotificationsEnabled { get; set; } = true;

    /// <summary>"Reduce motion": no gauge sweeps, number counts or looping loader animations; added in v5, default off.</summary>
    public bool ReduceMotion { get; set; }

    /// <summary>Overlay layout: compact = header + gauges only, expanded = gauges + bars + sparkline; added in v5, default expanded.</summary>
    public bool OverlayCompact { get; set; }

    /// <summary>v9.0 Floating Ball Form: collapses the desktop overlay into a circular glowing orb with 1-click expand.</summary>
    public bool OverlayBallMode { get; set; }

    /// <summary>
    /// Running temperature line around the main window frame (blue cold, green stable, red hot); added in 4.1,
    /// default on. Older settings files lack the field, so they pick up the default without a migration step.
    /// </summary>
    public bool ThermalFrameEnabled { get; set; } = true;

    // ── 4.6 ──────────────────────────────────────────────────────────────────

    /// <summary>4.6 AEDi Autopilot: one switch, AEDi sets the fans for what the PC is doing. Off until the user turns it on.</summary>
    public bool AutopilotEnabled { get; set; }

    /// <summary>4.6 Autopilot goal: "Quiet", "Balanced" or "Cool".</summary>
    public string AutopilotGoal { get; set; } = "Balanced";

    /// <summary>4.6 Autopilot: Silent curve between 22:00 and 07:00 unless gaming / working hard.</summary>
    public bool AutopilotQuietHours { get; set; } = true;

    /// <summary>
    /// 4.6 RGB: close other lighting-only apps (Aura, Mystic Light, RGB Fusion, Polychrome, SignalRGB, RAM tools)
    /// automatically, for the session, so FANZi's colours are not overwritten. Suites that also run cooling or
    /// peripherals are never closed automatically. Default on.
    /// </summary>
    public bool RgbAutoTakeOver { get; set; } = true;

    /// <summary>4.7: per-device owner ("Vendor" = left to its own app, "Off" = dark), keyed by RgbDeviceOwnership.Key.</summary>
    public Dictionary<string, string> RgbDeviceOwners { get; set; } = new();

    /// <summary>4.7: FANZi's colour follows Windows Dynamic Lighting (its colour, or the Windows accent colour).</summary>
    public bool RgbFollowWindows { get; set; }

    /// <summary>4.7: start the RGB apps FANZi closed for the session again when FANZi exits.</summary>
    public bool RgbRestoreAppsOnExit { get; set; } = true;

    /// <summary>4.7: Dynamic Lighting devices FANZi switched off (registry names), so "Give back" can switch them on again.</summary>
    public List<string> DynamicLightingTakenOver { get; set; } = new();

    /// <summary>4.6: the AEDi side bar (search, quick ping, Google profile) is folded into a slim rail.</summary>
    // v15.0.8: the AEDi sidebar is tucked away (slim rail) by default; the left studios rail is pull-out only.
    public bool SidebarCollapsed { get; set; } = true;

    /// <summary>v15.0.8: hide the left studios icon rail until the pull tab is clicked.</summary>
    public bool LeftStudioRailCollapsed { get; set; } = true;

    /// <summary>4.6: SMTP server for alert e-mails (was kept in memory only — alerts stopped after every restart).</summary>
    public string SmtpHost { get; set; } = string.Empty;
    public int SmtpPort { get; set; } = 587;
    public string SmtpUser { get; set; } = string.Empty;

    // ── 4.8: Local KB-capped telemetry logs + strictly optional Firebase sharing ──
    /// <summary>Save compact local FANZi telemetry snapshots under %APPDATA%\FANZI\telemetry (hard-capped at 512 KB).</summary>
    public bool LocalTelemetryLogsEnabled { get; set; } = true;

    /// <summary>Strictly opt-in: share anonymized KB-sized telemetry summaries (~1-2 KB, max 4 KB) with Ionity Firebase. Default off.</summary>
    public bool ShareTelemetryWithFirebase { get; set; }

    /// <summary>Anonymized random install hash (zero personal info) used only when Firebase telemetry sharing is enabled.</summary>
    public string TelemetryInstallId { get; set; } = string.Empty;

    // v15: dedicated local folder for all stats, logs and metrics (blank = %APPDATA%\FANZI).
    /// <summary>User-chosen root folder for FANZi logs, telemetry, network/GPU metric logs and exports. Blank = default.</summary>
    public string DiagnosticsFolder { get; set; } = string.Empty;

    /// <summary>Days of per-minute network and GPU metric logs kept on disk (1-365, default 30).</summary>
    public int DiagnosticsRetentionDays { get; set; } = 30;

    /// <summary>Record per-minute network usage history (who used what, when, where) to the diagnostics folder.</summary>
    public bool NetworkUsageHistoryEnabled { get; set; } = true;

    /// <summary>Record per-minute GPU process samples (VRAM / utilisation per process) to the diagnostics folder.</summary>
    public bool GpuUsageHistoryEnabled { get; set; } = true;

    /// <summary>v15 Watchman: built-in Ai telemetry worker that watches temps, VRAM and RAM.</summary>
    public bool WatchmanEnabled { get; set; } = true;

    /// <summary>v15 Watchman: show his warnings as tray / toast notifications (off = silent, status only).</summary>
    public bool WatchmanTrayNotifications { get; set; } = true;

    /// <summary>v15 VRAM Guard: native self-healing watchdog (ported from Install-Ionity-VRAM-Guard.ps1).</summary>
    public bool VramGuardEnabled { get; set; } = true;

    /// <summary>v15 VRAM Guard: when true it closes respawned NVIDIA Overlay, restarts explorer.exe above 600 MB VRAM and respawns dwm.exe above 1800 MB; off = warnings only.</summary>
    public bool VramGuardAutoHeal { get; set; } = true;

    /// <summary>Firebase project ID for optional KB-capped telemetry summaries.</summary>
    public string FirebaseProjectId { get; set; } = "fanzi-io-nity";

    /// <summary>4.8: Version string of the Terms &amp; Conditions last accepted by the user (shown after install &amp; each update).</summary>
    public string AcceptedTermsVersion { get; set; } = string.Empty;

    // ── 5.0 Apex Edition ─────────────────────────────────────────────────────

    /// <summary>5.0 / 9.0: Outer border tracer style ("LightBlue", "NeonRGB", "CustomColor", "Thermal", "Platinum", "Off").</summary>
    public string NeonFrameStyle { get; set; } = "LightBlue";

    /// <summary>9.0: Custom RGB hex color for the running border line when NeonFrameStyle == "CustomColor" (e.g. "#38BDF8").</summary>
    public string BorderCustomColorHex { get; set; } = "#38BDF8";

    /// <summary>9.0: Automated RAM Guard — automatically trims process working sets when system RAM exceeds 80%.</summary>
    public bool AutoRamTrimEnabled { get; set; } = true;

    /// <summary>5.0: Outer neon frame glow opacity (0.0 – 1.0).</summary>
    public double NeonFrameGlowIntensity { get; set; } = 0.68;

    /// <summary>5.0: Live Gaming HUD Strip mode on the overlay (FPS, Frame-Time ms, Ping, Watts, Temps).</summary>
    public bool OverlayGamingHudMode { get; set; }

    /// <summary>5.0: True once the user has completed or skipped the built-in Live Visual Tour.</summary>
    public bool HasCompletedVisualTour { get; set; }

    /// <summary>5.0: Automatically switch Fan + RGB + Power + NetLimiter when games or render apps launch.</summary>
    public bool AutoProfilesEnabled { get; set; } = true;

    /// <summary>5.0: Emergency Thermal &amp; Pump-Stall Watchdog (forces 100% fans + red frame above ceiling).</summary>
    public bool ThermalWatchdogEnabled { get; set; } = true;

    /// <summary>5.0: Emergency CPU/GPU temperature ceiling (°C) that triggers instant 100% fan override.</summary>
    public double ThermalEmergencyCeilingC { get; set; } = 95.0;

    // ── 7.3: Controllable CPU + Motherboard Cooling + Multi-Layer Safety Guard + Universal Global RGB ──

    /// <summary>7.3: Multi-layer Hardware Safety Guard (anti-stall floor, CPU ceiling, Motherboard/VRM ceiling, pump guard).</summary>
    public bool SafetyGuardEnabled { get; set; } = true;

    /// <summary>7.3: Minimum fan duty floor (%) so controllable CPU/Motherboard fans never stall at 0 RPM unless intended (15–60%).</summary>
    public double MinFanFloorPercent { get; set; } = 25.0;

    /// <summary>7.3: Motherboard VRM / Chipset / System temperature ceiling (°C) that triggers automatic 100% board cooling (65–100 °C).</summary>
    public double BoardSafetyCeilingC { get; set; } = 82.0;

    /// <summary>7.3: Target duty (%) for motherboard VRM / Chipset / System fan headers (20–100%).</summary>
    public double MotherboardCoolingDutyPercent { get; set; } = 55.0;

    /// <summary>7.3: Link motherboard/case fan headers dynamically to max(CPU, Motherboard VRM/Chipset) temperature.</summary>
    public bool LinkBoardFansToVrmTemp { get; set; } = true;

    /// <summary>7.3: OS/Silicon thermal boost mode ("QuietCool", "Efficient", "Balanced", "MaxTurbo").</summary>
    public string CpuCoolingBoostMode { get; set; } = "Balanced";

    /// <summary>7.3: Windows ACPI System Cooling Policy (true = Active Fan First before throttling).</summary>
    public bool ActiveCoolingPolicy { get; set; } = true;

    /// <summary>v15.0.4: scheduled 20 s whole-system cooling cycle interval in minutes (0 = off, 15/30/60/120).</summary>
    public int CoolingCycleIntervalMinutes { get; set; } = 60;

    /// <summary>v15.0.4: as-needed cooling cycle when CPU/GPU get hot (CPU >= 82 °C or GPU >= 80 °C, 5 min gap).</summary>
    public bool CoolingCycleAsNeeded { get; set; } = true;

    /// <summary>7.3: Universal Any-Board Global RGB sync (drives OpenRGB SMBus/HID + Windows Dynamic Lighting + Neon Frame together).</summary>
    public bool GlobalRgbAnyBoardSync { get; set; } = true;

    /// <summary>9.0: Ionity Super-Mario &amp; Cyber UI sound effects (hover coin, click jump, boost power-up, clean 1-up, tab pipe).</summary>
    public bool MarioSoundEnabled { get; set; } = true;
    public bool MarioHoverCoinEnabled { get; set; } = true;
    public string MarioSoundPack { get; set; } = "MarioPack";
    public double MarioSoundVolume { get; set; } = 0.28;

    /// <summary>9.0: Mouse-following sensing aura &amp; readout spotlight (sss.ionity.co.za / ambient.js style).</summary>
    public bool MouseFollowAuraEnabled { get; set; } = true;

    /// <summary>9.1: Universal multi-language preference ("auto" = auto-detect OS language, or ISO code e.g. "en", "af", "de", "fr", "es", "zh-CN", "ja").</summary>
    public string LanguagePreference { get; set; } = "auto";

    // ── 11.0 Automation Center ────────────────────────────────────────────────

    /// <summary>11.0: master switch for the Automation Center — scheduled and event-driven rules run only while on.</summary>
    public bool AutomationEnabled { get; set; } = true;

    /// <summary>11.0: saved automation rules (daily schedules and event triggers).</summary>
    public List<AutomationRule> AutomationRules { get; set; } = new();

    // ── 12.0 Local-only log settings ──────────────────────────────────────────

    /// <summary>12.0: write daily local diagnostic log files (%APPDATA%\FANZi\logs) — local only, default on.</summary>
    public bool LocalAppLogEnabled { get; set; } = true;

    /// <summary>12.0: detail written to the local log file: "All" (Info+Warn+Error), "Warn" (Warn+Error) or "Error".</summary>
    public string LogLevel { get; set; } = "All";

    /// <summary>12.0: how many days of local log files are kept (1–30, default 7).</summary>
    public int LogRetentionDays { get; set; } = 7;

    // ── 13.0 Browser & Network Care tab ───────────────────────────────────────

    /// <summary>13.0: show the Browser &amp; Network Care tab (modular sections).</summary>
    public bool ShowBrowserTab { get; set; } = true;

    /// <summary>15.0.8: show the Duplicates &amp; Security tab (duplicate cleaner, Basic AV, NetGuard, utilities).</summary>
    public bool ShowCareTab { get; set; } = true;

    /// <summary>15.1.0: show the Cache X-Ray tab (cache viewer + network connection change log).</summary>
    public bool ShowCacheTab { get; set; } = true;
    /// <summary>15.4.0: show the AI Models tab (local AI/ML model folders - moved out of Cache X-Ray).</summary>
    public bool ShowModelsTab { get; set; } = true;
    /// <summary>15.4.0: "TRACK THE TRACKER" - log every resolved endpoint (org, ASN, reverse DNS, VPN/hosting) to the local tracker log.</summary>
    public bool TrackerLogEnabled { get; set; } = true;
    /// <summary>15.4.0: log every network change with its endpoint location + tracker details (ARCHIVE) - on by default.</summary>
    public bool NetworkLocationLogEnabled { get; set; } = true;

    /// <summary>15.0.8: last folder chosen in the Duplicate File Cleaner (empty = Downloads).</summary>
    public string DuplicateScanFolder { get; set; } = string.Empty;

    /// <summary>13.0: last browser picked in the Browser tab (exe path); empty = default browser.</summary>
    public string BrowserPreferredPath { get; set; } = string.Empty;

    /// <summary>13.0: home / start page for the Browser tab launcher.</summary>
    public string BrowserHomeUrl { get; set; } = "https://www.ionity.co.za";

    /// <summary>13.0 Cookie Guard: back up cookies to %APPDATA%\FANZi\browser-guard before any cookie wipe.</summary>
    public bool BrowserCookieGuard { get; set; } = true;

    /// <summary>13.0: FANZi Ad &amp; tracker blocker applied to the Windows hosts file (between FANZi markers).</summary>
    public bool BrowserAdBlockEnabled { get; set; }

    /// <summary>13.0: user-added domains blocked by the hosts ad blocker.</summary>
    public List<string> BrowserBlockedDomains { get; set; } = new();

    /// <summary>13.0: saved quick links (URLs) shown as chips in the Browser tab.</summary>
    public List<string> BrowserQuickLinks { get; set; } = new();

    /// <summary>13.0: URLs opened from FANZi's Browser tab (local history only).</summary>
    public List<string> BrowserLocalHistory { get; set; } = new();

    // ── 14.0 Smart Care, alerts, email reports & legal usage telemetry ────────

    /// <summary>14.0: AEDi smart cooling — learns PC stats over time + local weather to pick the best temperature settings.</summary>
    public bool SmartCoolingEnabled { get; set; } = true;

    /// <summary>14.0: city name for weather ("auto" = approximate location from IP).</summary>
    public string WeatherLocation { get; set; } = "auto";

    /// <summary>14.0: run a quick health / startup / registry scan when FANZi starts.</summary>
    public bool MaintenanceAtStartup { get; set; } = true;

    /// <summary>14.0: watch startup (Run) entries for new or broken items every 30 minutes.</summary>
    public bool RegistryStartupWatch { get; set; } = true;

    /// <summary>14.0: scheduled RAM trim — 0 Off, 1 every 5 min, 2 every 15 min, 3 every 30 min, 4 every 60 min. Never clears the clipboard.</summary>
    public int RamTrimIntervalIndex { get; set; } = 2;

    /// <summary>14.0: play a Mario warning sound when the CPU temperature alert fires.</summary>
    public bool MarioAlertSoundEnabled { get; set; } = true;

    /// <summary>14.0: legal, privacy-friendly usage telemetry — anonymous user count and basic hardware/app stats only.</summary>
    public bool ShareUsageTelemetry { get; set; } = true;

    public string TelemetryLastPingDate { get; set; } = string.Empty;
    public string WeeklyReportLastUtc { get; set; } = string.Empty;

    /// <summary>v15: UTC time of the last automatic Google Drive backup (runs daily at 12:00 local).</summary>
    public string LastCloudAutoSyncUtc { get; set; } = string.Empty;

    /// <summary>4.6: SMTP password protected with Windows DPAPI ("dpapi:…"); never clear text. Null = not saved.</summary>
    public string? SmtpPasswordProtected { get; set; }

    /// <summary>Settings schema version written by this build.</summary>
    public const int CurrentVersion = 9;

    /// <summary>
    /// Applies one-time migrations for settings created by older builds.
    /// v1 → v2: old installs had OverlayTransparent=true (buggy AcrylicBlur on Win11).
    /// v2 → v3: adds OverlayTopmost / OverlayX / OverlayY — the new fields keep their defaults
    /// and every existing user value is left untouched.
    /// v3 → v4: adds ToastNotificationsEnabled — switched on for upgraded installs (the field did not
    /// exist before, so no user choice is overwritten); everything else is left untouched.
    /// v4 → v5: adds ReduceMotion (off) and OverlayCompact (off = expanded, the only layout before v5);
    /// both keep their defaults, so upgraded installs look and move exactly as before.
    /// </summary>
    public void Migrate()
    {
        if (SettingsVersion < 2)
        {
            OverlayTransparent = false;
            OverlayOpacity = 0.90;
        }

        if (SettingsVersion < 4)
            ToastNotificationsEnabled = true;

        // v5 → v6 (FANZi 4.0.1): real-time dashboard. Installs still on the old 3 s default move to 1 s;
        // a value the user picked themselves (anything but 3) is kept.
        if (SettingsVersion < 6 && PollingIntervalSeconds == 3)
            PollingIntervalSeconds = 1;

        // 4.5: Simple mode is the default for new installs only — an upgrade keeps every RGB section visible.
        if (SettingsVersion is >= 1 and < 7)
            RgbSimpleMode = false;

        // 4.6: the RGB tab opens in the Simple view for everyone (On / Off, Auto, brightness, themes). The Advanced
        // switch on the tab brings every section back; no lighting setting is changed by this.
        if (SettingsVersion is >= 1 and < 8)
            RgbSimpleMode = true;
        SettingsVersion = Math.Max(SettingsVersion, CurrentVersion);
    }

    /// <summary>
    /// Repairs values a hand-edited or damaged settings file can contain: polling intervals are
    /// clamped (a 0 or negative interval would spin the refresh loop) and null profiles are dropped.
    /// Call after <see cref="Migrate"/>.
    /// </summary>
    public void Normalize()
    {
        PollingIntervalSeconds = Math.Clamp(PollingIntervalSeconds, 1, 60);
        ReducedPollingIntervalSeconds = Math.Clamp(ReducedPollingIntervalSeconds, 2, 120);
        Profiles = (Profiles ?? new List<FanProfile>()).Where(profile => profile is not null).ToList();
        PumpMaxPercent = Math.Clamp(PumpMaxPercent, 60, 100);
        SystemFansPercent = Math.Clamp(SystemFansPercent, 20, 100);
        MinFanFloorPercent = Math.Clamp(MinFanFloorPercent, 15, 60);
        BoardSafetyCeilingC = Math.Clamp(BoardSafetyCeilingC, 65, 100);
        MotherboardCoolingDutyPercent = Math.Clamp(MotherboardCoolingDutyPercent, 20, 100);
        if (CpuCoolingBoostMode is not ("QuietCool" or "Efficient" or "Balanced" or "MaxTurbo"))
            CpuCoolingBoostMode = "Balanced";
        FanChannelRoles ??= new();
        RgbZones ??= new();
        RgbDeviceOwners ??= new();
        DynamicLightingTakenOver ??= new();
        if (RgbSmbusPolicy is not ("Auto" or "Vendor" or "Fanzi")) RgbSmbusPolicy = "Auto";
        if (AutopilotGoal is not ("Quiet" or "Balanced" or "Cool")) AutopilotGoal = "Balanced";
        LanguagePreference = Fanzi.FanControl.Services.LocalizationService.NormalizePreferenceCode(LanguagePreference);
        // v11 Automation Center: drop null / invalid rules and clamp the hour to a real clock hour.
        AutomationRules = (AutomationRules ?? new List<AutomationRule>()).Where(r => r is not null).ToList();
        foreach (var rule in AutomationRules)
        {
            if (string.IsNullOrWhiteSpace(rule.Id)) rule.Id = Guid.NewGuid().ToString("N");
            if (!AutomationActions.IsValid(rule.Action)) rule.Action = AutomationActions.Balanced;
            if (!AutomationTriggers.IsValid(rule.Trigger)) rule.Trigger = AutomationTriggers.Daily;
            rule.Hour = Math.Clamp(rule.Hour, 0, 23);
        }
        if (LogLevel is not ("All" or "Warn" or "Error")) LogLevel = "All";
        LogRetentionDays = Math.Clamp(LogRetentionDays, 1, 30);
        DiagnosticsFolder = (DiagnosticsFolder ?? string.Empty).Trim();
        DiagnosticsRetentionDays = Math.Clamp(DiagnosticsRetentionDays, 1, 365);
        BrowserPreferredPath ??= string.Empty;
        if (string.IsNullOrWhiteSpace(BrowserHomeUrl)) BrowserHomeUrl = "https://www.ionity.co.za";
        RamTrimIntervalIndex = Math.Clamp(RamTrimIntervalIndex, 0, 4);
        WeatherLocation = string.IsNullOrWhiteSpace(WeatherLocation) ? "auto" : WeatherLocation.Trim();
        TelemetryLastPingDate ??= string.Empty;
        WeeklyReportLastUtc ??= string.Empty;
        LastCloudAutoSyncUtc ??= string.Empty;
        BrowserBlockedDomains = (BrowserBlockedDomains ?? new List<string>()).Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d.Trim().ToLowerInvariant()).Distinct().ToList();
        BrowserQuickLinks = (BrowserQuickLinks ?? new List<string>()).Where(u => !string.IsNullOrWhiteSpace(u)).Distinct().ToList();
        BrowserLocalHistory = (BrowserLocalHistory ?? new List<string>()).Where(u => !string.IsNullOrWhiteSpace(u)).ToList();
        // 12.0: logs and telemetry are local only — never upload.
        ShareTelemetryWithFirebase = false;
        SmtpHost ??= string.Empty;
        SmtpUser ??= string.Empty;
        if (SmtpPort is < 1 or > 65535) SmtpPort = 587;
        foreach (var profile in Profiles)
        {
            // A hand-edited / downloaded profile can carry nulls where the app expects collections.
            profile.FanChannelPercents ??= new();
            profile.FanCurve ??= new();
            profile.NotificationEmail ??= string.Empty;
            if (string.IsNullOrWhiteSpace(profile.Name)) profile.Name = "Profile";
        }
    }
}

/// <summary>4.5: persisted settings of one RGB zone (see ZoneEffectViewModel / ZoneSegmentRenderer).</summary>
public sealed class RgbZoneSettings
{
    public bool Enabled { get; set; } = true;
    public string Effect { get; set; } = "Static";
    public string Source { get; set; } = "CpuTemperature";
    public string PrimaryHex { get; set; } = "#0064FF";
    public string SecondaryHex { get; set; } = "#00C8FF";
    public int Segments { get; set; } = 1;
    public string Pattern { get; set; } = "Solid";
    public string Direction { get; set; } = "Forward";
    public double Brightness { get; set; } = 1.0;
    public double Speed { get; set; } = 1.0;
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services;

/// <summary>One VRAM Guard check: the numbers it saw plus the latest action/warning it logged.</summary>
public sealed record VramGuardStatus(
    DateTime CheckedLocal,
    double? GpuUsedMb,
    double? GpuTotalMb,
    double? ExplorerMb,
    double? DwmMb,
    IReadOnlyList<string> TopHolders,
    string Summary,
    string? LastEvent);

/// <summary>
/// v15: native "Ionity VRAM Guard" self-healing watchdog (built into FANZi, no PowerShell script needed).
/// Ported from Install-Ionity-VRAM-Guard.ps1: every 30 s it checks the GPU process sample FANZi already collects and
///  - closes respawned "NVIDIA Overlay" processes,
///  - restarts explorer.exe only when its dedicated VRAM passes 2048 MB, at most once per 30 minutes and max two
///    times per session (v15.0.8: the old 600 MB / every-30-s restart loop made the screen blink off and on),
///  - respawns dwm.exe (kills it; winlogon restarts the DWM) when it passes 1800 MB, at most once per 30 minutes,
///  - logs a HIGH-VRAM warning above 8500 MB with the top five VRAM holders.
/// It writes to gpu\vram_guard.log in the dedicated diagnostics folder and never deletes files or touches other apps.
/// </summary>
public sealed class VramGuardService : IDisposable
{
    // v15.0.8: 600 MB was below explorer's normal dedicated-VRAM reading on Windows 11 (it immediately reads ~700 MB
    // again after a restart), so the guard restarted explorer.exe every 30 s - the desktop disappeared and came back
    // over and over ("screen keeps going off and on"). The limit is now 2048 MB, with a 30-minute cooldown and at most
    // two automatic explorer restarts per session so a stuck/high reading can never loop.
    public const double ExplorerLimitMb = 2048;
    public const double DwmLimitMb = 1800;
    public const double HighVramWarnMb = 8500;
    public static readonly TimeSpan DwmCooldown = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan ExplorerCooldown = TimeSpan.FromMinutes(30);
    public const int MaxExplorerRestartsPerSession = 2;
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(30);

    private readonly object _sync = new();
    private readonly Func<DateTime> _utcNow;
    private readonly string? _logDirectoryOverride;

    private DateTime _lastCheckUtc = DateTime.MinValue;
    private DateTime _lastDwmHealUtc = DateTime.MinValue;
    private DateTime _lastExplorerHealUtc = DateTime.MinValue;
    private DateTime _lastExplorerNoteUtc = DateTime.MinValue;
    private int _explorerRestartsThisSession;
    private bool _overlayNoticeLogged;
    private bool _disposed;

    public VramGuardService(string? logDirectoryOverride = null, Func<DateTime>? utcNow = null)
    {
        _logDirectoryOverride = string.IsNullOrWhiteSpace(logDirectoryOverride) ? null : logDirectoryOverride;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>Master switch for the watchdog checks.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>When false VRAM Guard only warns (in the log) and never closes / restarts anything.</summary>
    public bool AutoHeal { get; set; } = true;

    /// <summary>Minimum time between checks (the GPU sample arrives every 3 s; the guard acts every 30 s).</summary>
    public TimeSpan Interval { get; set; } = DefaultInterval;

    public int WarningsLogged { get; private set; }
    public int HealActions { get; private set; }
    public string LastAction { get; private set; } = string.Empty;
    public VramGuardStatus? LastStatus { get; private set; }

    public string LogPath => Path.Combine(_logDirectoryOverride ?? DiagnosticsFolder.GpuDirectory, "vram_guard.log");

    /// <summary>
    /// Evaluates one GPU sample (throttled to <see cref="Interval"/>). Returns the new status when a check ran,
    /// otherwise null. Safe to call on the UI thread: process action happens off the hot path and awaited.
    /// </summary>
    public async Task<VramGuardStatus?> ObserveAsync(GpuUsageSample? sample, CancellationToken ct = default)
    {
        if (!Enabled || sample is null || _disposed) return null;
        DateTime now = _utcNow();
        lock (_sync)
        {
            if (_lastCheckUtc != DateTime.MinValue && now >= _lastCheckUtc && now - _lastCheckUtc < Interval) return null;
            _lastCheckUtc = now;
        }

        var events = new List<string>();

        // 1) NVIDIA Overlay respawns itself; the VRAM Guard closes it again whenever it appears.
        int overlaySeen = 0;
        try
        {
            Process[] overlays = Process.GetProcessesByName("NVIDIA Overlay");
            overlaySeen = overlays.Length;
            if (overlays.Length > 0)
            {
                if (AutoHeal)
                {
                    int killed = 0;
                    foreach (Process p in overlays)
                    {
                        try { if (!p.HasExited) { p.Kill(); killed++; } }
                        catch { /* protected / already gone */ }
                        finally { p.Dispose(); }
                    }
                    if (killed > 0)
                    {
                        HealActions++;
                        events.Add($"[AUTO-HEAL] Stopped respawned NVIDIA Overlay process ({killed}).");
                        _overlayNoticeLogged = true;
                    }
                }
                else if (!_overlayNoticeLogged)
                {
                    _overlayNoticeLogged = true;
                    events.Add($"NVIDIA Overlay is running ({overlays.Length} process) - auto-heal is off, not closed.");
                }
            }
            else
            {
                foreach (Process p in overlays) p.Dispose();
                _overlayNoticeLogged = false;
            }
        }
        catch { }

        // 2) GPU VRAM pressure warning.
        double? used = sample.Summary.MemoryUsedMb;
        double? total = sample.Summary.MemoryTotalMb;
        var top = sample.Processes.Where(p => p.DedicatedMb > 0).OrderByDescending(p => p.DedicatedMb).Take(5).ToList();
        if (used is double u && u > HighVramWarnMb)
        {
            WarningsLogged++;
            string holders = string.Join(", ", top.Select(p => $"{p.ProcessName}:{p.DedicatedMb:F0}MB"));
            events.Add($"[HIGH-VRAM-WARN] GPU at {u:F0}/{total?.ToString("F0") ?? "?"} MiB ({sample.Summary.PowerW?.ToString("F0") ?? "?"} W, {sample.Summary.TemperatureC?.ToString("F0") ?? "?"} °C) | Top: {holders}");
        }

        // 3) explorer.exe VRAM leak -> restart the shell (only at a genuinely extreme reading, with a 30-minute
        // cooldown and a hard cap of two restarts per session - a restart must never turn into a screen-blinking loop).
        GpuProcessReading? explorer = sample.Processes.FirstOrDefault(p => p.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase));
        if (explorer is { DedicatedMb: > ExplorerLimitMb })
        {
            bool cooldown = _lastExplorerHealUtc != DateTime.MinValue && now >= _lastExplorerHealUtc && now - _lastExplorerHealUtc < ExplorerCooldown;
            bool noteDue = _lastExplorerNoteUtc == DateTime.MinValue || now < _lastExplorerNoteUtc || now - _lastExplorerNoteUtc >= TimeSpan.FromMinutes(5);
            if (!AutoHeal)
            {
                if (noteDue)
                {
                    _lastExplorerNoteUtc = now;
                    events.Add($"explorer.exe at {explorer.DedicatedMb:F0} MB VRAM (over {ExplorerLimitMb:F0} MB) - auto-heal is off.");
                }
            }
            else if (_explorerRestartsThisSession >= MaxExplorerRestartsPerSession)
            {
                if (noteDue)
                {
                    _lastExplorerNoteUtc = now;
                    events.Add($"explorer.exe at {explorer.DedicatedMb:F0} MB VRAM - automatic restart limit reached for this session ({MaxExplorerRestartsPerSession}); left alone (no screen blink loop).");
                }
            }
            else if (cooldown)
            {
                if (noteDue)
                {
                    _lastExplorerNoteUtc = now;
                    events.Add($"explorer.exe at {explorer.DedicatedMb:F0} MB VRAM - restart skipped ({(ExplorerCooldown.TotalMinutes - (now - _lastExplorerHealUtc).TotalMinutes):F0} min cooldown).");
                }
            }
            else
            {
                _lastExplorerHealUtc = now;
                _lastExplorerNoteUtc = now;
                _explorerRestartsThisSession++;
                events.Add(await RestartExplorerAsync(explorer.Pid, explorer.DedicatedMb, now, ct));
                HealActions++;
            }
        }

        // 4) dwm.exe VRAM leak -> let winlogon respawn the desktop window manager (30 minute cooldown).
        GpuProcessReading? dwm = sample.Processes.FirstOrDefault(p => p.ProcessName.Equals("dwm", StringComparison.OrdinalIgnoreCase));
        if (dwm is { DedicatedMb: > DwmLimitMb })
        {
            if (!AutoHeal)
                events.Add($"dwm.exe at {dwm.DedicatedMb:F0} MB VRAM (over {DwmLimitMb:F0} MB) - auto-heal is off.");
            else if (_lastDwmHealUtc != DateTime.MinValue && now >= _lastDwmHealUtc && now - _lastDwmHealUtc < DwmCooldown)
                events.Add($"dwm.exe at {dwm.DedicatedMb:F0} MB - DWM reset skipped ({DwmCooldown.TotalMinutes:F0} min cooldown).");
            else
            {
                _lastDwmHealUtc = now;
                bool killed = TryKillPid(dwm.Pid);
                if (killed) HealActions++;
                events.Add(killed
                    ? $"[AUTO-HEAL] dwm.exe leaked to {dwm.DedicatedMb:F0} MB (PID {dwm.Pid}). Respawning dwm.exe via winlogon."
                    : $"dwm.exe at {dwm.DedicatedMb:F0} MB (PID {dwm.Pid}) - reset failed (access denied).");
            }
        }

        foreach (string ev in events) AppendLog(now, ev);
        // Surface the HIGH-VRAM warning first (it is the most important event of the check), else the newest action.
        LastAction = events.FirstOrDefault(e => e.Contains("[HIGH-VRAM-WARN]", StringComparison.Ordinal)) ?? events.LastOrDefault() ?? string.Empty;

        static string F(double? v) => v.HasValue ? v.Value.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) : "?";
        string summary = $"Guard check {now.ToLocalTime():HH:mm:ss} · GPU {F(used)}/{F(total)} MiB · explorer {F(explorer?.DedicatedMb)} MB · dwm {F(dwm?.DedicatedMb)} MB · {HealActions} heal(s), {WarningsLogged} warning(s) this session";
        var status = new VramGuardStatus(
            now.ToLocalTime(), used, total, explorer?.DedicatedMb, dwm?.DedicatedMb,
            top.Select(p => $"{p.ProcessName} {p.DedicatedMb:F0} MB").ToList(), summary, LastAction);
        LastStatus = status;
        return status;
    }

    private static async Task<string> RestartExplorerAsync(int pid, double leakedMb, DateTime now, CancellationToken ct)
    {
        bool killed = TryKillPid(pid);
        if (!killed) return $"explorer.exe at {leakedMb:F0} MB (PID {pid}) - restart failed (access denied).";
        try { await Task.Delay(2000, ct).ConfigureAwait(false); } catch (OperationCanceledException) { }
        bool running;
        try { running = Process.GetProcessesByName("explorer").Any(); } catch { running = false; }
        if (!running)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true }); } catch { }
        }
        return $"[AUTO-HEAL] explorer.exe leaked to {leakedMb:F0} MB (PID {pid}). Restarting explorer.exe...";
    }

    private static bool TryKillPid(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            if (p.HasExited) return false;
            p.Kill();
            return true;
        }
        catch { return false; }
    }

    private void AppendLog(DateTime utcNow, string message)
    {
        try
        {
            string path = LogPath;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            // Roll an oversized log to .old (rename, never deleted).
            var fi = new FileInfo(path);
            if (fi.Exists && fi.Length > 2 * 1024 * 1024)
            {
                string old = Path.Combine(Path.GetDirectoryName(path)!, "vram_guard.old.log");
                try { File.Move(path, old, overwrite: true); } catch { }
            }
            string line = $"[{utcNow.ToLocalTime():yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}";
            File.AppendAllText(path, line, Encoding.UTF8);
        }
        catch (Exception ex) { AppLog.Warn("VRAM Guard: could not write guard log", ex); }
    }

    public void Dispose()
    {
        _disposed = true;
    }
}

using Fanzi.FanControl.Models;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Fanzi.FanControl.Services;

/// <summary>One telemetry reading handed to Watchman.</summary>
public sealed record WatchmanReading(
    double? CpuTempC,
    double? GpuTempC,
    double? GpuLoadPercent,
    double? VramUsedMb,
    double? VramTotalMb,
    double? RamUsedPercent,
    double? CpuLoadPercent,
    double? CpuAlertThresholdC = null,
    string? CpuName = null,
    string? GpuName = null);

/// <summary>An alert Watchman wants the user to see (in-app toast when visible, tray tooltip when in the tray).</summary>
public sealed record WatchmanAlert(string Key, AppAlertLevel Level, string Title, string Message, DateTime TimeUtc);

/// <summary>
/// Watchman - FANZi's built-in Ai telemetry worker (v15). Watches temperatures, GPU load, VRAM and RAM
/// against the user's alert line and hardware-safe caps, with a per-topic cooldown so it never spams.
/// Pure logic (injectable clock) - the view model turns its alerts into tray / toast notifications.
/// </summary>
public sealed class WatchmanService
{
    public const double DefaultCpuAlertC = 95;
    public const double CpuCriticalOffsetC = 5;
    public const double GpuTempWarnC = 85;
    public const double GpuTempCriticalC = 92;
    public const double VramWarnPct = 90;
    public const double VramCriticalPct = 97;
    public const double RamWarnPct = 90;
    public const double RamCriticalPct = 96;
    public static readonly TimeSpan DefaultCooldown = TimeSpan.FromMinutes(10);

    private readonly Dictionary<string, DateTime> _lastUtc = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<DateTime> _utcNow;

    public WatchmanService(Func<DateTime>? utcNow = null)
    {
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>Master switch: when false <see cref="Evaluate"/> returns nothing and raises nothing.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Same topic (CPU temp, VRAM, ...) is reported at most once per cooldown window.</summary>
    public TimeSpan Cooldown { get; set; } = DefaultCooldown;

    /// <summary>How many alerts Watchman has raised this session.</summary>
    public int AlertsRaised { get; private set; }

    /// <summary>Evaluates one reading and returns only the alerts that are new (not in cooldown).</summary>
    public IReadOnlyList<WatchmanAlert> Evaluate(WatchmanReading r)
    {
        var result = new List<WatchmanAlert>();
        if (!Enabled || r is null) return result;

        DateTime nowUtc = _utcNow();
        DateTime local = nowUtc.Kind == DateTimeKind.Utc ? nowUtc.ToLocalTime() : nowUtc;
        var candidates = new List<WatchmanAlert>();

        // CPU temperature against the user's own alert threshold (default 95 °C).
        if (r.CpuTempC is double cpu)
        {
            double threshold = r.CpuAlertThresholdC is double t && t > 0 ? t : DefaultCpuAlertC;
            if (cpu >= threshold)
            {
                AppAlertLevel level = cpu >= threshold + CpuCriticalOffsetC ? AppAlertLevel.Error : AppAlertLevel.Warning;
                string load = r.CpuLoadPercent is double cl ? $"{cl:F0}% CPU load" : "load unknown";
                candidates.Add(new WatchmanAlert("cpu-temp", level,
                    $"Watchman: CPU at {cpu:F0} °C",
                    $"that is above your {threshold:F0} °C alert line ({load}). Watchman suggests checking fans / the cooling profile or easing the load.",
                    local));
            }
        }

        // GPU temperature.
        if (r.GpuTempC is double gpu && gpu >= GpuTempWarnC)
        {
            AppAlertLevel level = gpu >= GpuTempCriticalC ? AppAlertLevel.Error : AppAlertLevel.Warning;
            string extra = (r.GpuLoadPercent is double gl ? $"{gl:F0}% GPU load" : "load unknown") +
                           (r.VramUsedMb is double vu && r.VramTotalMb is double vt && vt > 0 ? $", VRAM {vu:F0}/{vt:F0} MB" : "");
            candidates.Add(new WatchmanAlert("gpu-temp", level,
                $"Watchman: GPU at {gpu:F0} °C",
                $"running hot ({extra}). Improve airflow, clean the cooler or lower game settings before the driver starts throttling or resetting.",
                local));
        }

        // VRAM exhaustion - a known trigger for nvlddmkm driver resets.
        if (r.VramUsedMb is double used && r.VramTotalMb is double total && total > 0)
        {
            double pct = used / total * 100.0;
            if (pct >= VramWarnPct)
            {
                AppAlertLevel level = pct >= VramCriticalPct ? AppAlertLevel.Error : AppAlertLevel.Warning;
                candidates.Add(new WatchmanAlert("vram", level,
                    $"Watchman: VRAM at {pct:F0}%",
                    $"{used:F0} of {total:F0} MB in use. Close a heavy game or browser tabs, or run AiP's HARDEN VRAM step - VRAM exhaustion causes driver resets (nvlddmkm).",
                    local));
            }
        }

        // System RAM.
        if (r.RamUsedPercent is double ram && ram >= RamWarnPct)
        {
            AppAlertLevel level = ram >= RamCriticalPct ? AppAlertLevel.Error : AppAlertLevel.Warning;
            candidates.Add(new WatchmanAlert("ram", level,
                $"Watchman: RAM at {ram:F0}%",
                "committed memory is nearly full. Close apps or use Cleaner -> Trim RAM before Windows starts paging heavily.",
                local));
        }

        foreach (WatchmanAlert alert in candidates)
        {
            if (_lastUtc.TryGetValue(alert.Key, out DateTime last) && nowUtc - last < Cooldown && nowUtc >= last)
                continue;
            _lastUtc[alert.Key] = nowUtc;
            AlertsRaised++;
            result.Add(alert);
        }
        return result;
    }

    /// <summary>Forgets all cooldowns so the next evaluation reports over-limit topics again.</summary>
    public void ResetCooldowns() => _lastUtc.Clear();

    /// <summary>One-line "what Watchman sees now" summary for the UI.</summary>
    public static string Summarise(WatchmanReading r)
    {
        static string Num(double? v, string fmt, string suffix) =>
            v.HasValue ? v.Value.ToString(fmt, CultureInfo.InvariantCulture) + suffix : "n/a";
        string vram = r.VramUsedMb is double u && r.VramTotalMb is double t && t > 0
            ? $"{u.ToString("F0", CultureInfo.InvariantCulture)}/{t.ToString("F0", CultureInfo.InvariantCulture)} MB ({u / t * 100.0:F0}%)"
            : "n/a";
        return $"CPU {Num(r.CpuTempC, "F0", " °C")} · GPU {Num(r.GpuTempC, "F0", " °C")} · GPU load {Num(r.GpuLoadPercent, "F0", "%")} · VRAM {vram} · RAM {Num(r.RamUsedPercent, "F0", "%")} · CPU load {Num(r.CpuLoadPercent, "F0", "%")}";
    }
}

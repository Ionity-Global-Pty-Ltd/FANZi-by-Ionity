using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Models;
using Fanzi.FanControl.Services;

namespace Fanzi.FanControl.ViewModels;

/// <summary>v15.0.7: one optional one-click fix for a health finding on the dashboard.</summary>
public sealed record HealthFixItem(string Title, string Detail, string ActionLabel, string Kind, System.Windows.Input.ICommand Command);

/// <summary>
/// v15.0.7: "FIX" button under the IO-NITY HEALTH gauge. It opens an OPTIONAL list of one-click fixes that guide the
/// user to resolve the current health insights (high idle temps, hot CPU/GPU, fans at maximum, abnormal RPM, thermal
/// instability) - e.g. run a 20 s cooling cycle, switch to AEDi Balanced/Boost fan tuning, or auto-tune.
/// Also hosts the periodic self memory hygiene (GC + EmptyWorkingSet) that keeps FANZi's own working set small.
/// </summary>
public sealed partial class MainWindowViewModel
{
    public ObservableCollection<HealthFixItem> HealthFixes { get; } = new();
    [ObservableProperty] private bool _showHealthFixes;
    [ObservableProperty] private string _healthFixStatus = "";
    private string _healthFixesSignature = "";

    partial void OnShowHealthFixesChanged(bool value)
    {
        if (value && HealthFixes.Count == 0)
            HealthFixStatus = "No health problems to fix right now — everything is in the green.";
    }

    [RelayCommand]
    private void ToggleHealthFixes() => ShowHealthFixes = !ShowHealthFixes;

    [RelayCommand]
    private async Task ApplyHealthFixAsync(HealthFixItem? item)
    {
        if (item is null) return;
        AppLog.Info($"Health fix chosen: {item.Title} ({item.Kind})");
        switch (item.Kind)
        {
            case "cooling-cycle":
                await RunCoolingCycleCommand.ExecuteAsync(null);
                HealthFixStatus = "Cooling cycle applied — every controllable fan ran at 100% for 20 s, then returned to normal.";
                break;
            case "balanced":
                AediQuickModeCommand.Execute("Balanced");
                HealthFixStatus = "AEDi Balanced fan tune applied — fans ramp with load instead of sitting at maximum.";
                break;
            case "boost":
                AediQuickModeCommand.Execute("Boost");
                HealthFixStatus = "AEDi Boost fan tune applied — stronger early fan ramp.";
                break;
            case "maxcool":
                AediQuickModeCommand.Execute("MaxCool");
                HealthFixStatus = "AEDi Max Cool applied — all controllable fans at 100% (pump protected).";
                break;
            default:
                await AediAutoTuneCommand.ExecuteAsync(null);
                HealthFixStatus = "AEDi Auto-Tune applied.";
                break;
        }
        UpdateHealthFixes(null);
    }

    /// <summary>Called from the health update every poll. Rebuilds the optional fix list only when the conditions change.</summary>
    internal void UpdateHealthFixes(HardwareSnapshot? snapshot)
    {
        double cpu = snapshot?.CpuPackageTemperature ?? snapshot?.CpuAverageTemperature ?? CpuGaugeTempValue ?? 0;
        double gpu = snapshot?.GpuCoreTemperature ?? GpuCoreTempValue ?? 0;
        double cpuLoad = snapshot?.CpuTotalLoadPercent ?? CpuLoadValue;
        double? fanPct = snapshot?.CpuFan?.CurrentControlPercent ?? (CpuFanControl.EndsWith('%') && double.TryParse(CpuFanControl.TrimEnd('%'), out double fp) ? fp : (double?)null);
        double? fanRpm = snapshot?.CpuFan?.SpeedRpm ?? (CpuFanRpmValue > 0 ? CpuFanRpmValue : null);
        var insights = HealthInsights ?? "";

        var fixes = new List<(string Title, string Detail, string ActionLabel, string Kind)>();

        bool hot = cpu >= 75 || gpu >= 80 || insights.Contains("CPU running hot", StringComparison.OrdinalIgnoreCase)
                   || insights.Contains("thermal limit", StringComparison.OrdinalIgnoreCase)
                   || insights.Contains("temperatures elevated", StringComparison.OrdinalIgnoreCase);
        bool idleDust = insights.Contains("High idle temps", StringComparison.OrdinalIgnoreCase)
                        || insights.Contains("dust buildup", StringComparison.OrdinalIgnoreCase)
                        || (cpuLoad < 20 && cpu > 60);
        if (idleDust)
            fixes.Add(("Clear heat with a 20 s cooling cycle", "Runs every controllable fan at 100% for 20 s (pumps stay protected), then restores your fan settings / BIOS control.", "FIX: COOL DOWN", "cooling-cycle"));
        else if (hot)
            fixes.Add(("Cool the system now", "20 s full-blast cooling cycle across every controllable fan, then back to normal.", "FIX: COOL DOWN", "cooling-cycle"));

        if (insights.Contains("Fans at maximum", StringComparison.OrdinalIgnoreCase) || (fanPct.HasValue && fanPct.Value > 90))
            fixes.Add(("Reduce fan noise with AEDi Balanced", "Switches fan control to the Balanced autopilot curve so the fans ramp with load instead of staying at maximum.", "FIX: BALANCE FANS", "balanced"));
        else if (insights.Contains("Fans at", StringComparison.OrdinalIgnoreCase) && insights.Contains("maximum", StringComparison.OrdinalIgnoreCase))
            fixes.Add(("Balance fan acoustics", "Use the AEDi Balanced curve.", "FIX: BALANCE FANS", "balanced"));

        if (insights.Contains("abnormally low", StringComparison.OrdinalIgnoreCase)
            || (fanRpm.HasValue && fanRpm.Value < 200 && fanPct.HasValue && fanPct.Value > 30))
        {
            fixes.Add(("Boost fan duty & re-check RPM", "Applies the AEDi Boost curve with a higher fan floor; check the fan header / cable if RPM stays low.", "FIX: BOOST FANS", "boost"));
            fixes.Add(("Run Max Cool", "Runs every controllable fan at 100% (pump protected) to clear an obstruction or spin up a stalled fan.", "FIX: MAX COOL", "maxcool"));
        }

        if (insights.Contains("Thermal instability", StringComparison.OrdinalIgnoreCase) || insights.Contains("erratic temperature", StringComparison.OrdinalIgnoreCase))
            fixes.Add(("Stabilise thermals with a cooling cycle", "A 20 s full-blast cycle removes heat soak, then your normal fan curve resumes.", "FIX: STABILISE", "cooling-cycle"));

        if (fixes.Count == 0)
            fixes.Add(("Keep it cool (optional)", "No health problems detected — you can still run a 20 s cooling cycle any time.", "COOL DOWN", "cooling-cycle"));

        string signature = string.Join("|", fixes.Select(f => f.Kind + ":" + f.Title));
        if (!string.Equals(signature, _healthFixesSignature, StringComparison.Ordinal))
        {
            _healthFixesSignature = signature;
            HealthFixes.Clear();
            foreach (var f in fixes)
                HealthFixes.Add(new HealthFixItem(f.Title, f.Detail, f.ActionLabel, f.Kind, ApplyHealthFixCommand));
        }
    }

    // ── v15.0.7 self memory hygiene: GC + EmptyWorkingSet every few minutes ──

    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    private DateTime _lastSelfTrimUtc = DateTime.UtcNow.AddSeconds(-230);

    /// <summary>Called every poll: every ~5 min compacts the GC heap and trims FANZi's own working set (keeps its RAM small).</summary>
    internal void TickMemoryHygiene()
    {
        var now = DateTime.UtcNow;
        if ((now - _lastSelfTrimUtc).TotalSeconds < 300) return;
        _lastSelfTrimUtc = now;
        _ = Task.Run(() =>
        {
            try
            {
                GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: true);
                Thread.Sleep(150);
                using var self = Process.GetCurrentProcess();
                EmptyWorkingSet(self.Handle);
            }
            catch { /* best effort */ }
        });
    }
}

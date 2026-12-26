using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Services;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v15.0.4: COOLING CYCLES — a 20-second whole-system purge. Every controllable fan (including motherboard headers
/// currently on the BIOS Smart Fan curve, so BIOS fan speeds are accurately taken over) runs at 100 % for 20 s,
/// protected pumps stay on BIOS/firmware, then each fan returns to its previous speed / verified BIOS control.
/// Runs on a chosen interval (Off / 15 / 30 / 60 / 120 min), "as needed" when CPU &gt;= 82 °C or GPU &gt;= 80 °C, or
/// when the user presses the button.
/// </summary>
public sealed partial class MainWindowViewModel
{
    public const int CoolingCycleDurationSeconds = 20;
    public const double CoolingCycleAsNeededCpuC = 82.0;
    public const double CoolingCycleAsNeededGpuC = 80.0;
    public const double CoolingCycleScheduledMinTempC = 65.0;
    public const double CoolingCycleScheduledMinLoadPct = 35.0;
    public const double CoolingCycleMinGapMinutes = 5.0;

    public IReadOnlyList<string> CoolingCycleIntervalOptions { get; } =
        new[] { "Off", "Every 15 min", "Every 30 min", "Every 60 min", "Every 120 min" };
    private static readonly int[] CoolingCycleIntervals = { 0, 15, 30, 60, 120 };

    [ObservableProperty] private int _coolingCycleIntervalIndex = 3;
    [ObservableProperty] private bool _coolingCycleAsNeeded = true;
    [ObservableProperty] private bool _isCoolingCycleRunning;
    [ObservableProperty] private int _coolingCycleSecondsLeft;
    [ObservableProperty] private double _coolingCycleProgress;
    [ObservableProperty] private string _coolingCycleStatus =
        "Cooling cycle ready — 20 s at 100% on every controllable fan, then straight back to your settings.";
    [ObservableProperty] private string _coolingCycleNextText = "Next scheduled cycle: watching temperature and load…";

    private DateTime _lastCoolingCycleUtc = DateTime.MinValue;
    private DateTime _coolingCycleArmedUtc = DateTime.MinValue;
    private bool _loadingCoolingCycleSettings;

    public int CoolingCycleIntervalMinutes => CoolingCycleIntervals[Math.Clamp(CoolingCycleIntervalIndex, 0, CoolingCycleIntervals.Length - 1)];

    public string CoolingCycleButtonText => IsCoolingCycleRunning
        ? $"COOLING… {CoolingCycleSecondsLeft}s"
        : $"❄ RUN {CoolingCycleDurationSeconds}s COOLING CYCLE";

    partial void OnIsCoolingCycleRunningChanged(bool value) => OnPropertyChanged(nameof(CoolingCycleButtonText));
    partial void OnCoolingCycleSecondsLeftChanged(int value) => OnPropertyChanged(nameof(CoolingCycleButtonText));

    partial void OnCoolingCycleIntervalIndexChanged(int value)
    {
        if (_loadingCoolingCycleSettings) return;
        if (!_suppressProfileSync)
        {
            _appSettings.CoolingCycleIntervalMinutes = CoolingCycleIntervalMinutes;
            _ = SaveSettingsAsync();
        }
        UpdateCoolingCycleNextText();
    }

    partial void OnCoolingCycleAsNeededChanged(bool value)
    {
        if (_loadingCoolingCycleSettings) return;
        if (!_suppressProfileSync)
        {
            _appSettings.CoolingCycleAsNeeded = value;
            _ = SaveSettingsAsync();
        }
        UpdateCoolingCycleNextText();
    }

    internal void ApplyCoolingCycleSettings(int intervalMinutes, bool asNeeded)
    {
        _loadingCoolingCycleSettings = true;
        try
        {
            int idx = Array.IndexOf(CoolingCycleIntervals, intervalMinutes);
            CoolingCycleIntervalIndex = idx >= 0 ? idx : 3;
            CoolingCycleAsNeeded = asNeeded;
        }
        finally { _loadingCoolingCycleSettings = false; }
        UpdateCoolingCycleNextText();
    }

    [RelayCommand]
    private async Task RunCoolingCycleAsync()
    {
        if (IsCoolingCycleRunning) return;
        IsCoolingCycleRunning = true;
        _lastCoolingCycleUtc = DateTime.UtcNow;
        CoolingCycleSecondsLeft = CoolingCycleDurationSeconds;
        CoolingCycleProgress = 0;
        CoolingCycleStatus = $"Cooling cycle running — every controllable fan at 100% for {CoolingCycleDurationSeconds} s. Pumps stay on BIOS/firmware; fans return to their previous speed / BIOS control after.";
        CoolingCycleNextText = "Cooling cycle in progress…";
        AppLog.Info($"Cooling cycle started by user/system ({CoolingCycleDurationSeconds} s, all controllable fans 100%)");
        try
        {
            var task = _hardwareMonitorService.RunCoolingCycleAsync(
                TimeSpan.FromSeconds(CoolingCycleDurationSeconds), _disposeTokenSource.Token);
            for (int s = CoolingCycleDurationSeconds; s > 0 && !task.IsCompleted; s--)
            {
                CoolingCycleSecondsLeft = s;
                CoolingCycleProgress = (CoolingCycleDurationSeconds - s) * 100.0 / CoolingCycleDurationSeconds;
                await Task.Delay(1000);
            }
            var result = await task;
            CoolingCycleStatus = result.Message;
            AppLog.Info("Cooling cycle: " + result.Message);
            LogStatsEvent("cooling.cycle", $"Cooling cycle {CoolingCycleDurationSeconds}s at 100%: {result.Message}");
        }
        catch (OperationCanceledException) { CoolingCycleStatus = "Cooling cycle stopped."; }
        catch (Exception ex)
        {
            CoolingCycleStatus = "Cooling cycle failed: " + ex.Message;
            AppLog.Warn("Cooling cycle failed", ex);
        }
        finally
        {
            _lastCoolingCycleUtc = DateTime.UtcNow;
            IsCoolingCycleRunning = false;
            CoolingCycleSecondsLeft = 0;
            CoolingCycleProgress = 0;
            UpdateCoolingCycleNextText();
        }
    }

    /// <summary>
    /// v15.0.8: minutes since the last cooling cycle, or since the scheduler was armed when no cycle has run yet in
    /// this session. Before this the first tick saw DateTime.MinValue (infinite minutes) and launched a 20 s 100 %
    /// fan burst on every launch whenever the PC was warm or loaded.
    /// </summary>
    internal static double CoolingCycleMinutesSince(DateTime nowUtc, DateTime lastCycleUtc, DateTime armedUtc)
    {
        DateTime baseline = lastCycleUtc == DateTime.MinValue ? armedUtc : lastCycleUtc;
        return Math.Max(0, (nowUtc - baseline).TotalMinutes);
    }

    /// <summary>Called every poll from RefreshAsync (UI thread): decides whether a scheduled / as-needed cycle is due.</summary>
    internal void TickCoolingCycles()
    {
        if (IsCoolingCycleRunning)
        {
            CoolingCycleNextText = "Cooling cycle in progress…";
            return;
        }

        var now = DateTime.UtcNow;
        // v15.0.8: the scheduled interval is measured from the first tick / last cycle - never from DateTime.MinValue,
        // otherwise every launch immediately ran a 20 s 100% fan blast when the system was merely warm/loaded.
        if (_coolingCycleArmedUtc == DateTime.MinValue) _coolingCycleArmedUtc = now;
        double minutesSince = CoolingCycleMinutesSince(now, _lastCoolingCycleUtc, _coolingCycleArmedUtc);
        double cpu = CpuGaugeTempValue ?? 0;
        double gpu = GpuCoreTempValue ?? 0;
        double load = Math.Max(CpuLoadValue, GpuLoadValue);
        bool hot = cpu >= CoolingCycleAsNeededCpuC || gpu >= CoolingCycleAsNeededGpuC;
        int interval = CoolingCycleIntervalMinutes;
        bool worthScheduled = cpu >= CoolingCycleScheduledMinTempC || gpu >= 60 || load >= CoolingCycleScheduledMinLoadPct;

        if (CoolingCycleAsNeeded && hot)
        {
            if (minutesSince >= CoolingCycleMinGapMinutes)
            {
                CoolingCycleStatus = $"As-needed cooling cycle - CPU {cpu:F0}°C / GPU {gpu:F0}°C reached the hot trigger.";
                _ = RunCoolingCycleCommand.ExecuteAsync(null);
                return;
            }
            CoolingCycleNextText = $"Hot right now - next as-needed cycle allowed in {Math.Ceiling(CoolingCycleMinGapMinutes - minutesSince):F0} min (min gap {CoolingCycleMinGapMinutes:F0} min).";
            return;
        }

        if (interval > 0)
        {
            double remaining = interval - minutesSince;
            if (remaining <= 0 && worthScheduled)
            {
                CoolingCycleStatus = $"Scheduled {interval}-minute cooling cycle - system is warm/loaded (CPU {cpu:F0}°C, {load:F0}% load).";
                _ = RunCoolingCycleCommand.ExecuteAsync(null);
                return;
            }
            CoolingCycleNextText = remaining <= 0
                ? $"Every {interval} min — waiting for load/temperature (≥ {CoolingCycleScheduledMinTempC:F0}°C or ≥ {CoolingCycleScheduledMinLoadPct:F0}% load)."
                : $"Next scheduled cycle in {Math.Ceiling(remaining):F0} min (every {interval} min)";
        }
        else
        {
            CoolingCycleNextText = "Scheduled interval: Off";
        }

        if (CoolingCycleAsNeeded)
            CoolingCycleNextText += $" · as needed: CPU ≥ {CoolingCycleAsNeededCpuC:F0}°C / GPU ≥ {CoolingCycleAsNeededGpuC:F0}°C (min gap {CoolingCycleMinGapMinutes:F0} min)";
        else
            CoolingCycleNextText += " · as-needed trigger: Off";
    }

    private void UpdateCoolingCycleNextText()
    {
        if (IsCoolingCycleRunning) return;
        int interval = CoolingCycleIntervalMinutes;
        string scheduled = interval > 0 ? $"Every {interval} min when warm/loaded (≥ {CoolingCycleScheduledMinTempC:F0}°C or ≥ {CoolingCycleScheduledMinLoadPct:F0}% load)" : "Scheduled interval off";
        string needed = CoolingCycleAsNeeded ? $"as needed at CPU ≥ {CoolingCycleAsNeededCpuC:F0}°C / GPU ≥ {CoolingCycleAsNeededGpuC:F0}°C (min gap {CoolingCycleMinGapMinutes:F0} min)" : "as-needed trigger off";
        CoolingCycleNextText = $"{scheduled} · {needed}";
    }
}

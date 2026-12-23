using CommunityToolkit.Mvvm.ComponentModel;
using Fanzi.FanControl.Models;
using Fanzi.FanControl.Services;
using System;
using System.Collections.ObjectModel;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v15: Watchman - the built-in Ai telemetry worker. Reads every hardware frame (throttled to 5 s),
/// watches CPU/GPU temperature, VRAM and RAM and notifies in-app / in the tray. Both "on" and
/// "tray notifications" can be switched off from the Watchman card in Settings.
/// </summary>
public partial class MainWindowViewModel
{
    private readonly WatchmanService _watchman = new();
    private DateTime _watchmanLastEvalUtc = DateTime.MinValue;

    public ObservableCollection<string> WatchmanLog { get; } = new();

    [ObservableProperty] private bool _watchmanEnabled = true;
    [ObservableProperty] private bool _watchmanTrayNotifications = true;
    [ObservableProperty] private string _watchmanTitle = "Watchman - built-in Ai telemetry worker";
    [ObservableProperty] private string _watchmanStatus = "Watchman is on duty - waiting for the first telemetry frame.";
    [ObservableProperty] private string _watchmanReadingText = "";
    [ObservableProperty] private string _watchmanLastAlertText = "";
    [ObservableProperty] private string _watchmanBadgeText = "ON DUTY";
    [ObservableProperty] private string _watchmanBadgeColor = "#34D399";

    partial void OnWatchmanEnabledChanged(bool value)
    {
        _watchman.Enabled = value;
        _watchmanLastEvalUtc = DateTime.MinValue;
        UpdateWatchmanStatus();
        if (_suppressProfileSync) return;
        _appSettings.WatchmanEnabled = value;
        _ = SaveSettingsAsync();
    }

    partial void OnWatchmanTrayNotificationsChanged(bool value)
    {
        UpdateWatchmanStatus();
        if (_suppressProfileSync) return;
        _appSettings.WatchmanTrayNotifications = value;
        _ = SaveSettingsAsync();
    }

    private void ApplyWatchmanSettings()
    {
        WatchmanEnabled = _appSettings.WatchmanEnabled;
        WatchmanTrayNotifications = _appSettings.WatchmanTrayNotifications;
        _watchman.Enabled = WatchmanEnabled;
        UpdateWatchmanStatus();
    }

    private void UpdateWatchmanStatus()
    {
        WatchmanBadgeText = WatchmanEnabled ? (WatchmanTrayNotifications ? "ON DUTY" : "ON DUTY · SILENT") : "OFF";
        WatchmanBadgeColor = WatchmanEnabled ? (WatchmanTrayNotifications ? "#34D399" : "#FBBF24") : "#64748B";
        WatchmanStatus = WatchmanEnabled
            ? $"On duty - checks telemetry every 5 s · tray notifications {(WatchmanTrayNotifications ? "ON" : "OFF")} · {_watchman.AlertsRaised} alert(s) this session"
            : "Watchman is OFF - nothing is watched and no notifications are sent. Tick 'Watchman on' to put him back on duty.";
    }

    /// <summary>Called from every hardware refresh; Watchman evaluates at most once per 5 seconds.</summary>
    internal void ObserveWatchman(HardwareSnapshot snapshot)
    {
        if (!WatchmanEnabled)
        {
            UpdateWatchmanStatus();
            return;
        }
        DateTime nowUtc = DateTime.UtcNow;
        if (nowUtc - _watchmanLastEvalUtc < TimeSpan.FromSeconds(5)) return;
        _watchmanLastEvalUtc = nowUtc;

        double? cpuTemp = snapshot.CpuPackageTemperature ?? snapshot.CpuHotspotTemperature ?? snapshot.CpuAverageTemperature;
        var (vramUsedMb, vramTotalMb) = ResolveVram(snapshot.GpuMemoryUsedMb, snapshot.GpuMemoryTotalMb);
        var reading = new WatchmanReading(
            CpuTempC: cpuTemp,
            GpuTempC: snapshot.GpuCoreTemperature,
            GpuLoadPercent: snapshot.GpuLoadPercent,
            VramUsedMb: vramUsedMb,
            VramTotalMb: vramTotalMb,
            RamUsedPercent: RamUsedPercentValue > 0 ? RamUsedPercentValue : null,
            CpuLoadPercent: snapshot.CpuTotalLoadPercent,
            CpuAlertThresholdC: CpuWarningThresholdDegrees,
            CpuName: snapshot.CpuName,
            GpuName: snapshot.GpuName);

        WatchmanReadingText = "Watchman sees: " + WatchmanService.Summarise(reading);
        foreach (WatchmanAlert alert in _watchman.Evaluate(reading))
            PublishWatchmanAlert(alert);
        UpdateWatchmanStatus();
    }

    private void PublishWatchmanAlert(WatchmanAlert alert)
    {
        DateTime localNow = DateTime.Now;
        string line = $"[{localNow:HH:mm:ss}] {alert.Title} - {alert.Message}";
        WatchmanLastAlertText = line;
        WatchmanLog.Add(line);
        while (WatchmanLog.Count > 60) WatchmanLog.RemoveAt(0);
        AppLog.Warn("Watchman alert: " + alert.Title + " - " + alert.Message);

        if (!WatchmanTrayNotifications) return;

        var notification = new AppNotification(AppAlertKind.Anomaly, alert.Level, alert.Title, alert.Message, DateTime.UtcNow);
        // In-app toast when the window is visible (honours the general toast setting), tray tooltip otherwise.
        if (_isWindowVisible && !_isWindowMinimized && ToastNotificationsEnabled && ToastRequested is not null)
            ToastRequested?.Invoke(this, notification);
        ShowTrayAlert(notification);
    }
}

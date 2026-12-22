using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Fanzi.FanControl.Models;
using Fanzi.FanControl.Services;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v14 Smart Care: best-temperature detection from rolling PC stats + outdoor weather, startup / registry /
/// RAM quick maintenance, 95 °C alert email through the connected Google account, weekly stats e-mail and
/// legal, anonymous usage telemetry (user count + basic hardware/app data only).
/// </summary>
public partial class MainWindowViewModel
{
    [ObservableProperty] private bool _smartCoolingEnabled = true;
    [ObservableProperty] private string _weatherLocation = "auto";
    [ObservableProperty] private bool _maintenanceAtStartup = true;
    [ObservableProperty] private bool _registryStartupWatch = true;
    [ObservableProperty] private int _ramTrimIntervalIndex = 2;
    [ObservableProperty] private bool _marioAlertSoundEnabled = true;
    [ObservableProperty] private bool _shareUsageTelemetry = true;

    [ObservableProperty] private string _smartCareStatusText = "Smart Care: learning your PC temperatures…";
    [ObservableProperty] private string _weatherStatusText = "Weather: not checked yet.";
    [ObservableProperty] private string _maintenanceStatusText = "Quick scan has not run yet.";
    [ObservableProperty] private string _reportStatusText = "";

    public IReadOnlyList<string> RamTrimIntervalChoices { get; } = new[]
    {
        "Off", "Every 5 minutes", "Every 15 minutes", "Every 30 minutes", "Every 60 minutes",
    };

    private double _statCpuSum, _statGpuSum;
    private int _statCount;
    private DateTime _lastSmartEvalUtc = DateTime.MinValue;
    private DateTime _lastTrimUtc = DateTime.MinValue;
    private DateTime _lastRegistryWatchUtc = DateTime.MinValue;
    private DateTime _lastUsagePingUtc = DateTime.MinValue;
    private DateTime _lastWeatherRequestUtc = DateTime.MinValue;
    private string _startupFingerprint = "";
    private bool _startupScanDone;

    private void InitSmartCareFromSettings(AppSettings s)
    {
        SmartCoolingEnabled = s.SmartCoolingEnabled;
        WeatherLocation = s.WeatherLocation;
        MaintenanceAtStartup = s.MaintenanceAtStartup;
        RegistryStartupWatch = s.RegistryStartupWatch;
        RamTrimIntervalIndex = s.RamTrimIntervalIndex;
        MarioAlertSoundEnabled = s.MarioAlertSoundEnabled;
        ShareUsageTelemetry = s.ShareUsageTelemetry;
        _startupScanDone = false;
    }

    partial void OnSmartCoolingEnabledChanged(bool value) { if (_suppressProfileSync) return; _appSettings.SmartCoolingEnabled = value; _ = SaveSettingsAsync(); }
    partial void OnWeatherLocationChanged(string value) { if (_suppressProfileSync) return; _appSettings.WeatherLocation = string.IsNullOrWhiteSpace(value) ? "auto" : value.Trim(); _lastWeatherRequestUtc = DateTime.MinValue; _ = SaveSettingsAsync(); }
    partial void OnMaintenanceAtStartupChanged(bool value) { if (_suppressProfileSync) return; _appSettings.MaintenanceAtStartup = value; _ = SaveSettingsAsync(); }
    partial void OnRegistryStartupWatchChanged(bool value) { if (_suppressProfileSync) return; _appSettings.RegistryStartupWatch = value; _ = SaveSettingsAsync(); }
    partial void OnRamTrimIntervalIndexChanged(int value) { if (_suppressProfileSync) return; _appSettings.RamTrimIntervalIndex = Math.Clamp(value, 0, 4); _lastTrimUtc = DateTime.UtcNow; _ = SaveSettingsAsync(); }
    partial void OnMarioAlertSoundEnabledChanged(bool value) { if (_suppressProfileSync) return; _appSettings.MarioAlertSoundEnabled = value; _ = SaveSettingsAsync(); }
    partial void OnShareUsageTelemetryChanged(bool value) { if (_suppressProfileSync) return; _appSettings.ShareUsageTelemetry = value; _ = SaveSettingsAsync(); }

    /// <summary>Runs once per hardware poll from RefreshAsync — accumulates stats and drives scheduled Smart Care jobs.</summary>
    internal void TickSmartCare(double? cpuTempC, double? gpuTempC, double? cpuLoadPct)
    {
        if (_suppressProfileSync || IsLoading) return;
        var now = DateTime.UtcNow;
        if (cpuTempC is double c) { _statCpuSum += c; _statCount++; }
        if (gpuTempC is double g) _statGpuSum += g;

        // Startup quick scan (startup / registry Run entries + RAM + sensors) — never clears the clipboard.
        if (!_startupScanDone)
        {
            _startupScanDone = true;
            _lastRegistryWatchUtc = now;
            _startupFingerprint = StartupFingerprint();
            if (MaintenanceAtStartup) RunQuickScan();
        }

        // Registry / startup watch every 30 minutes.
        if (RegistryStartupWatch && (now - _lastRegistryWatchUtc).TotalMinutes >= 30)
        {
            _lastRegistryWatchUtc = now;
            string fp = StartupFingerprint();
            if (_startupFingerprint.Length > 0 && fp != _startupFingerprint)
            {
                MaintenanceStatusText = $"Startup change detected at {DateTime.Now:HH:mm} — review startup apps in Tools → App Master.";
                AppLog.Info("Smart Care: startup (Run) entries changed");
            }
            _startupFingerprint = fp;
        }

        // Scheduled RAM trim (never touches the clipboard — only the explicit buttons do).
        int trimMinutes = RamTrimIntervalIndex switch { 1 => 5, 2 => 15, 3 => 30, 4 => 60, _ => 0 };
        if (trimMinutes > 0 && (now - _lastTrimUtc).TotalMinutes >= trimMinutes)
        {
            _lastTrimUtc = now;
            _ = SystemCleanerVm.TrimRamCommand.ExecuteAsync(null);
        }

        // Smart temperature settings: every 5 minutes (or after 30 samples on the first pass).
        if (_statCount > 0 && ((_lastSmartEvalUtc == DateTime.MinValue && _statCount >= 30) || (now - _lastSmartEvalUtc).TotalMinutes >= 5))
        {
            _lastSmartEvalUtc = now;
            double avgCpu = _statCpuSum / _statCount;
            double avgGpu = _statCount > 0 ? _statGpuSum / _statCount : avgCpu;
            _statCpuSum = _statGpuSum = 0; _statCount = 0;
            if (SmartCoolingEnabled && (now - _lastWeatherRequestUtc).TotalMinutes >= 30)
            {
                _lastWeatherRequestUtc = now;
                _ = EvaluateSmartCoolingAsync(avgCpu, avgGpu);
            }
            else if (SmartCoolingEnabled)
            {
                var cached = SmartCareService.CachedWeather;
                var (goal, reason) = SmartCareService.RecommendGoal(avgCpu, avgGpu, cached.TempC);
                SmartCareStatusText = "Smart Care: " + reason + (AutopilotEnabled ? "" : " Turn Autopilot on to apply automatically.");
                if (AutopilotEnabled) ApplySmartGoal(goal);
            }
        }

        // Weekly stats e-mail through the connected Google account.
        if (IsLoggedInGoogle && !string.IsNullOrWhiteSpace(GoogleUserEmail))
        {
            var last = DateTime.TryParse(_appSettings.WeeklyReportLastUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var w)
                ? w.ToUniversalTime() : DateTime.MinValue;
            if (now - last >= TimeSpan.FromDays(7))
            {
                _appSettings.WeeklyReportLastUtc = now.ToString("O", CultureInfo.InvariantCulture);
                _ = SaveSettingsAsync();
                _ = SendWeeklyReportAsync();
            }
        }

        // v15: automatic Google Drive cloud backup every day at 12:00 local (no manual Sync Up / Sync Down needed).
        if (IsLoggedInGoogle && !string.IsNullOrWhiteSpace(GoogleUserEmail))
        {
            DateTime? lastAutoUtc = DateTime.TryParse(_appSettings.LastCloudAutoSyncUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var lastAuto)
                ? lastAuto.ToUniversalTime() : null;
            if (IsDailyCloudSyncDue(DateTime.Now, lastAutoUtc))
            {
                MarkCloudAutoSyncNow();
                _ = RunDailyCloudSyncAsync();
            }
        }

        // Legal, anonymous usage telemetry - one tiny ping a day (user count + basic hardware/app data only).
        string today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (ShareUsageTelemetry && _appSettings.TelemetryLastPingDate != today && now - _lastUsagePingUtc > TimeSpan.FromMinutes(1))
        {
            _lastUsagePingUtc = now;
            _appSettings.TelemetryLastPingDate = today;
            _ = SaveSettingsAsync();
            _ = SendUsagePingAsync();
        }
    }

    private static string StartupFingerprint() =>
        string.Join("|", SmartCareService.ReadStartupEntries().Select(e => e.Name + "=" + e.Command).OrderBy(x => x, StringComparer.OrdinalIgnoreCase));

    /// <summary>Runs the quick startup / registry / RAM scan and shows the result.</summary>
    internal string RunQuickScan()
    {
        string result = SmartCareService.QuickScan("", FanChannels.Count, CpuReadings.Count + GpuReadings.Count,
            RamUsedPercentValue > 0 ? RamUsedPercentValue : null);
        MaintenanceStatusText = result;
        AppLog.Info("Smart Care: " + result);
        return result;
    }

    private async Task EvaluateSmartCoolingAsync(double avgCpu, double avgGpu)
    {
        var (temp, place) = await SmartCareService.GetWeatherAsync(WeatherLocation);
        var (goal, reason) = SmartCareService.RecommendGoal(avgCpu, avgGpu, temp);
        string weather = temp is double t ? $"Weather: {place} · {t:F0} °C outside" : $"Weather: {place}";
        string status = "Smart Care: " + reason + (AutopilotEnabled ? " Applied to Autopilot." : " Turn Autopilot on to apply automatically.");
        void Publish()
        {
            WeatherStatusText = weather;
            SmartCareStatusText = status;
            if (AutopilotEnabled) ApplySmartGoal(goal);
        }
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Publish();
        else Avalonia.Threading.Dispatcher.UIThread.Post(Publish);
    }

    private void ApplySmartGoal(string goal)
    {
        if (goal == "Cool") IsAutopilotCool = true;
        else if (goal == "Quiet") IsAutopilotQuiet = true;
        else IsAutopilotBalanced = true;
    }

    internal string BuildWeeklyReportText()
    {
        double avg = _statCount > 0 ? _statCpuSum / _statCount : 0;
        var sb = new StringBuilder();
        sb.AppendLine("FANZi by Ionity — Weekly Stats Report");
        sb.AppendLine($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"App: {AppVersion.ProductTitle}");
        sb.AppendLine($"PC: {CpuName} · {GpuName}");
        sb.AppendLine($"Health: {HealthScore}/100 ({HealthGrade})");
        sb.AppendLine($"CPU now: {CpuPackageTemperature} · GPU now: {GpuCoreTemperature} · Fan: {CpuFanSpeed}");
        if (avg > 0) sb.AppendLine($"Average CPU temperature (recent samples): {avg:F0} °C");
        sb.AppendLine($"Automation rules: {AutomationRules.Count} · Browser tab: enabled");
        sb.AppendLine($"Alert threshold: {CpuWarningThresholdDegrees:F0} °C · Toasts: {(ToastNotificationsEnabled ? "on" : "off")}");
        sb.AppendLine();
        sb.AppendLine("Sent from your connected Google account by FANZi — Ionity Global (Pty) Ltd · Building Tomorrow, Today.");
        return sb.ToString();
    }

    private async Task SendWeeklyReportAsync()
    {
        try
        {
            var (ok, msg) = await _googleProfile.SendEmailAsync("FANZi weekly stats report", BuildWeeklyReportText());
            string text = ok ? $"Weekly stats report emailed to {GoogleUserEmail}." : msg;
            AppLog.Info("Smart Care: " + text);
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) ReportStatusText = text;
            else Avalonia.Threading.Dispatcher.UIThread.Post(() => ReportStatusText = text);
        }
        catch (Exception ex) { AppLog.Warn("Weekly report failed", ex); }
    }

    /// <summary>Legal, minimal usage ping: anonymous install id, app version, OS, CPU/GPU names, language, date. No personal data.</summary>
    private async Task SendUsagePingAsync()
    {
        try
        {
            string project = string.IsNullOrWhiteSpace(_appSettings.FirebaseProjectId) ? "fanzi-io-nity" : _appSettings.FirebaseProjectId;
            string url = $"https://firestore.googleapis.com/v1/projects/{Uri.EscapeDataString(project)}/databases/(default)/documents/fanzi_usage";
            object S(string v) => new { stringValue = v };
            var fields = new Dictionary<string, object>
            {
                ["installId"] = S(_appSettings.TelemetryInstallId),
                ["version"] = S(AppVersion.Display),
                ["os"] = S(Environment.OSVersion.VersionString),
                ["cpu"] = S(CpuName ?? ""),
                ["gpu"] = S(GpuName ?? ""),
                ["language"] = S(_appSettings.LanguagePreference),
                ["day"] = S(DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                ["timestamp"] = S(DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)),
            };
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            using var content = new StringContent(JsonSerializer.Serialize(new { fields }), Encoding.UTF8, "application/json");
            await http.PostAsync(url, content).ConfigureAwait(false);
        }
        catch { /* anonymous usage telemetry is best-effort and never affects the app */ }
    }
}

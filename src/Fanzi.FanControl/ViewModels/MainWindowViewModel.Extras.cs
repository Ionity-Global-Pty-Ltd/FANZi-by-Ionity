using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Services;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v15 extras: dashboard layout presets (driven by the existing Modular Sections), one-click support
/// bundle export for ai@ionity.today, and RGB scenes tied to weather + time of day.
/// </summary>
public partial class MainWindowViewModel
{
    // ── Dashboard layout presets ──────────────────────────────────────────────
    public IReadOnlyList<string> DashboardLayoutPresets { get; } = new[]
    {
        "Simple — core monitoring only",
        "Gamer — cooling, RGB, power & network",
        "Creator — sensors, bench, tools & cleaner",
        "IT Pro — every tab, sidebars & logs",
    };

    [ObservableProperty] private int _selectedDashboardLayoutIndex;
    [ObservableProperty] private string _layoutStatusText = "Layout: default";

    partial void OnSelectedDashboardLayoutIndexChanged(int value)
    {
        if (_suppressProfileSync || IsLoading) return;
        ApplyDashboardLayout(value);
        SelectedDashboardLayoutIndex = 0;
    }

    [RelayCommand]
    private void ApplyLayoutPreset(string? indexText)
    {
        if (int.TryParse(indexText, out int i)) ApplyDashboardLayout(i);
    }

    /// <summary>Applies one of the four curated layout presets through the existing Modular Sections.</summary>
    internal void ApplyDashboardLayout(int preset)
    {
        switch (preset)
        {
            case 0: // Simple
                ShowTaskManagerTab = false; ShowNetworkManagerTab = false; ShowPowerMonitorTab = false;
                ShowSystemCleanerTab = false; ShowToolsTab = false; ShowBenchTab = false; ShowBrowserTab = false; ShowCareTab = false; ShowCacheTab = false; ShowModelsTab = false;
                LayoutStatusText = "Layout: Simple - Dashboard, Fans, Sensors, RGB, Alerts, Settings.";
                break;
            case 1: // Gamer
                ShowTaskManagerTab = false; ShowNetworkManagerTab = true; ShowPowerMonitorTab = true;
                ShowSystemCleanerTab = false; ShowToolsTab = false; ShowBenchTab = true; ShowBrowserTab = false; ShowCareTab = false; ShowCacheTab = false; ShowModelsTab = false;
                OverlayTopmost = true;
                LayoutStatusText = "Layout: Gamer — Fans, RGB, Power, Network, Bench; overlay always on top.";
                break;
            case 2: // Creator
                ShowTaskManagerTab = true; ShowNetworkManagerTab = false; ShowPowerMonitorTab = true;
                ShowSystemCleanerTab = true; ShowToolsTab = true; ShowBenchTab = true; ShowBrowserTab = false; ShowCareTab = true; ShowCacheTab = true; ShowModelsTab = true;
                LayoutStatusText = "Layout: Creator - Sensors, Tasks, Power, Cleaner, Tools, Bench, Care, Cache.";
                break;
            default: // IT Pro
                ShowTaskManagerTab = true; ShowNetworkManagerTab = true; ShowPowerMonitorTab = true;
                ShowSystemCleanerTab = true; ShowToolsTab = true; ShowBenchTab = true; ShowBrowserTab = true; ShowCareTab = true; ShowCacheTab = true; ShowModelsTab = true;
                LayoutStatusText = "Layout: IT Pro - all tabs enabled.";
                break;
        }
        // Keep the current tab valid when it becomes hidden.
        if (SelectedTabIndex == BrowserTabIndex && !ShowBrowserTab) SelectedTabIndex = 0;
        if (SelectedTabIndex == CareTabIndex && !ShowCareTab) SelectedTabIndex = 0;
        if (SelectedTabIndex == CacheTabIndex && !ShowCacheTab) SelectedTabIndex = 0;
        if (SelectedTabIndex == ModelsTabIndex && !ShowModelsTab) SelectedTabIndex = 0;
        StatusMessage = LayoutStatusText;
    }

    // ── Support bundle export → ai@ionity.today ───────────────────────────────
    [ObservableProperty] private string _supportBundleStatus = "";

    [RelayCommand]
    private async Task ExportSupportBundle()
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FANZi", "Support");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, $"FANZi-support-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            var sb = new StringBuilder();
            sb.AppendLine("FANZi by Ionity — Support Bundle");
            sb.AppendLine($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"App: {AppVersion.ProductTitle}");
            sb.AppendLine($"OS: {Environment.OSVersion.VersionString} · .NET {Environment.Version}");
            sb.AppendLine($"PC: {CpuName} · {GpuName}");
            sb.AppendLine($"Health: {HealthScore}/100 ({HealthGrade}) — {HealthSummary}");
            sb.AppendLine($"CPU now: {CpuPackageTemperature} · GPU now: {GpuCoreTemperature} · Fan: {CpuFanSpeed}");
            sb.AppendLine($"Smart Care: {SmartCareStatusText} · {WeatherStatusText}");
            sb.AppendLine($"Maintenance: {MaintenanceStatusText}");
            sb.AppendLine($"Browser: {BrowserVm.BrowserInventoryText}");
            sb.AppendLine($"Automation rules: {AutomationRules.Count} · Logs: {LocalTelemetrySizeText}");
            sb.AppendLine();
            sb.AppendLine("Recent log lines (local app log):");
            foreach (var line in _telemetryLogs.ReadRecentAppLogs(60, "All")) sb.AppendLine(line);
            await File.WriteAllTextAsync(file, sb.ToString());
            SupportBundleStatus = $"Support bundle saved: {file}";
            string mailto = $"mailto:ai@ionity.today?subject={Uri.EscapeDataString("FANZi support bundle " + AppVersion.Display)}&body={Uri.EscapeDataString("Hi Ionity team,\r\n\r\nPlease find my support bundle attached (saved at: " + file + ").\r\n\r\nThanks!")}";
            try { Process.Start(new ProcessStartInfo(mailto) { UseShellExecute = true }); } catch { }
            StatusMessage = SupportBundleStatus;
        }
        catch (Exception ex)
        {
            SupportBundleStatus = "Support bundle failed: " + ex.Message;
        }
    }

    /// <summary>v15: RGB scene tied to time of day + cached/local weather (used by the Smart scene automation action).</summary>
    internal async Task ApplyWeatherTimeRgbSceneAsync()
    {
        var local = DateTime.Now.TimeOfDay;
        double? ambient = SmartCareService.CachedWeather.TempC;
        if (ambient is null)
        {
            var (temp, _) = await SmartCareService.GetWeatherAsync(WeatherLocation).ConfigureAwait(false);
            ambient = temp;
        }
        string scene;
        if (local >= TimeSpan.FromHours(22) || local < TimeSpan.FromHours(6))
            scene = "StealthOff";
        else if (ambient is double hot && hot >= 28)
            scene = "ThermalSync";
        else if (ambient is double cold && cold <= 12)
            scene = "CyberViolet";
        else if (local < TimeSpan.FromHours(10))
            scene = "IonityCyan";
        else
            scene = "HyperRainbow";
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            RgbControl.ApplyStudioSceneCommand.Execute(scene);
            StatusMessage = $"RGB scene set to {scene} (time + weather{(ambient is double a ? $" {a:F0} °C" : "")}).";
        });
    }
}

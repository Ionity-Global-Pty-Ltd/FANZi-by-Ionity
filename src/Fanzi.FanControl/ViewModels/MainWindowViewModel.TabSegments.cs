using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Services;

namespace Fanzi.FanControl.ViewModels;

/// <summary>v15.4.1: one row in the right-side tab dropdown (a segment of the current tab).</summary>
public sealed record TabSegmentItem(string Label, string Hint, System.Windows.Input.ICommand Command, object? Parameter = null, bool IsStatsGroup = false);

/// <summary>
/// v15.4.1: the floating right-side pill is now a DROPDOWN that lists every segment of the open tab (sections, presets
/// and quick actions) so anything is two clicks away. On the dashboard the stats group (Power · Daily · Network ·
/// Process · Care) is minimised inside the dropdown.
/// </summary>
public partial class MainWindowViewModel
{
    public ObservableCollection<TabSegmentItem> TabSegments { get; } = new();

    [ObservableProperty] private bool _isTabSegmentsOpen;

    /// <summary>v15.4.1: true while the dashboard pulse strip (POWER · DAILY · NETWORK · PROCESS · CARE) is minimised into the dropdown.</summary>
    [ObservableProperty] private bool _isDashboardStatsMinimized;

    [RelayCommand]
    private void ToggleTabSegments()
    {
        if (!IsTabSegmentsOpen) RebuildTabSegments();
        IsTabSegmentsOpen = !IsTabSegmentsOpen;
    }

    [RelayCommand]
    private void ToggleDashboardStatsMinimized() => IsDashboardStatsMinimized = !IsDashboardStatsMinimized;

    [RelayCommand]
    private void RunTabSegment(TabSegmentItem? item)
    {
        if (item is null) return;
        IsTabSegmentsOpen = false;
        try
        {
            if (item.Command.CanExecute(item.Parameter)) item.Command.Execute(item.Parameter);
        }
        catch (Exception ex) { AppLog.Warn("Tab segment action failed: " + item.Label, ex); }
    }

    /// <summary>Builds the segment list for the currently selected tab.</summary>
    internal void RebuildTabSegments()
    {
        TabSegments.Clear();
        int tab = SelectedTabIndex;
        void Add(string label, string hint, System.Windows.Input.ICommand command, object? param = null)
            => TabSegments.Add(new TabSegmentItem(label, hint, command, param));

        switch (tab)
        {
            case 0: // Dashboard - stats minimised in the drop
                TabSegments.Add(new TabSegmentItem(
                    IsDashboardStatsMinimized ? "Show dashboard stats" : "Minimize dashboard stats",
                    "Power · daily energy · network · process · care", ToggleDashboardStatsMinimizedCommand));
                Add("Apply AEDi tune", "Apply the AEDi automatic tune for current conditions", AediAutoTuneCommand);
                Add("Toggle health FIX", "Show the optional one-click health fixes", ToggleHealthFixesCommand);
                Add("Refresh sensors", "Read all sensors now (F5)", RefreshCommand);
                break;
            case 1: // Fans
                Add("Apply all fans", "Apply all fan settings (curves / duty targets)", ApplyAllFansCommand);
                Add("All to Auto", "Hand every channel back to automatic / BIOS control", AllFansAutoCommand);
                Add("Apply system fans", "Apply the system-fan group speed", ApplySystemFansCommand);
                Add("AEDi Whisper", "Quiet autopilot mode", AediQuickModeCommand, "Whisper");
                Add("AEDi Balanced", "Balanced autopilot mode", AediQuickModeCommand, "Balanced");
                Add("AEDi Boost", "Early ramp for gaming", AediQuickModeCommand, "Boost");
                Add("AEDi Max Cool", "All controllable fans at 100% (pump protected)", AediQuickModeCommand, "MaxCool");
                Add("Reset fan curve", "Back to the default Balanced curve", ResetFanCurveCommand);
                break;
            case 2: // Sensors
                Add("Scan sensors", "Read all hardware sensors", RefreshCommand);
                break;
            case 3: // RGB
                Add("Apply RGB", "Apply the current lighting", RgbControl.ApplyRgbCommand);
                Add("Revert RGB", "Revert to the previous lighting", RgbControl.RevertRgbCommand);
                break;
            case 4: // Tasks
                Add("Scan processes", "Refresh the running process list", TaskManagerVm.RefreshNowCommand);
                break;
            case 5: // Network
                Add("Traffic & QoS", "Bandwidth, limits & traffic", NetworkManagerVm.SelectNetworkSectionCommand, "0");
                Add("Advisor", "IP / DNS / Wi-Fi / security advisor", NetworkManagerVm.SelectNetworkSectionCommand, "1");
                Add("Radios", "Wi-Fi, Bluetooth & all connections", NetworkManagerVm.SelectNetworkSectionCommand, "2");
                Add("Scan network", "Refresh adapters, limits and usage", NetworkManagerVm.RefreshNowCommand);
                break;
            case 6: // Power
                Add("Scan power", "Power plans, battery and stay-awake state", PowerMonitorVm.RefreshNowCommand);
                Add("Ultra Eco Saver", "Power saver + 70% CPU cap", PowerMonitorVm.ApplyPowerPresetCommand, "UltraEco");
                Add("Balanced Eco", "Balanced power plan", PowerMonitorVm.ApplyPowerPresetCommand, "Balanced");
                Add("High Performance", "High performance plan", PowerMonitorVm.ApplyPowerPresetCommand, "HighPerf");
                Add("Ultimate Performance", "Uncapped workstation plan", PowerMonitorVm.ApplyPowerPresetCommand, "Ultimate");
                Add("Compact hibernation 40%", "Shrink hiberfil.sys, keep Fast Startup", PowerMonitorVm.EnableReducedHibernationCommand);
                break;
            case 7: // Cleaner
                Add("Scan cleaner", "Scan for cleanable space & junk", SystemCleanerVm.ScanCommand);
                break;
            case 8: // Tools - the studio sections
                Add("Format Master", "USB / ISO formatter", ToolsVm.SelectToolsSectionCommand, "4");
                Add("Folder-Tree", "Disk space analyser", ToolsVm.SelectToolsSectionCommand, "2");
                Add("7-Zip Studio", "Archives", ToolsVm.SelectToolsSectionCommand, "3");
                Add("Drivers & Disk", "Drivers and disk maintenance", ToolsVm.SelectToolsSectionCommand, "0");
                Add("Clipboard Viewer", "Clipboard history", ToolsVm.SelectToolsSectionCommand, "13");
                Add("Resolution & DPI", "Display scale", ToolsVm.SelectToolsSectionCommand, "14");
                Add("Capture & Screens", "Screen capture", ToolsVm.SelectToolsSectionCommand, "5");
                Add("App Master", "Installed apps", ToolsVm.SelectToolsSectionCommand, "11");
                Add("OS Diagnostics", "Windows error diagnostics", ToolsVm.SelectToolsSectionCommand, "1");
                Add("Support Readout", "Export support pack", ToolsVm.SelectToolsSectionCommand, "9");
                Add("BSOD & Crashes", "Crash dumps", ToolsVm.SelectToolsSectionCommand, "10");
                Add("Security & Bench", "Security quick bench", ToolsVm.SelectToolsSectionCommand, "12");
                Add("Phone, Vault & AV", "Shizuku, vault, antivirus", ToolsVm.SelectToolsSectionCommand, "15");
                Add("BIOS & TPM", "Firmware & TPM", ToolsVm.SelectToolsSectionCommand, "6");
                Add("USB Port Debug", "USB devices", ToolsVm.SelectToolsSectionCommand, "7");
                Add("Safe Mode Boot", "Boot mode switch", ToolsVm.SelectToolsSectionCommand, "8");
                Add("Scan health", "Scan system health", ToolsVm.RefreshHealthCommand);
                break;
            case 9: // Bench
                Add("Run / stop bench", "Start or stop the thermal benchmark", BenchVm.StartStopCommand);
                break;
            case 10: // Alerts
                Add("Run self-doctor", "Run the AEDi Self-Doctor checks", RunDoctorCommand);
                Add("Send test email", "Send a test e-mail through Google sign-in / SMTP", SendTestEmailCommand);
                break;
            case 11: // Settings
                Add("Run AiP protection", "Run AiP protection", RunAipProtectionCommand);
                break;
            case 12: // Browser
                Add("Scan browser", "Refresh browser profiles, cookies and sessions", BrowserVm.RefreshBrowserDataCommand);
                break;
            case 13: // Care - sections
                Add("Analytics", "Care analytics dashboard", CareVm.SelectCareSectionCommand, "0");
                Add("Duplicate Files", "Folder duplicate cleaner", CareVm.SelectCareSectionCommand, "1");
                Add("Antivirus & Spyware", "Antivirus Basic & spyware definitions", CareVm.SelectCareSectionCommand, "2");
                Add("NetGuard Firewall", "NetGuard firewall rules", CareVm.SelectCareSectionCommand, "3");
                Add("Utilities & Format", "Snipping Tool, Calculator, Clipboard Fixer", CareVm.SelectCareSectionCommand, "4");
                Add(CareVm.MainActionLabel, "Run the main action for the open Care section", CareVm.MainActionCommand);
                break;
            case 14: // Cache X-Ray
                Add("Scan caches", "Measure every cache location", CacheVm.ScanCachesCommand);
                Add("Check connections", "Snapshot active TCP connections now", CacheVm.CheckConnectionsNowCommand);
                Add("Read DNS cache", "Read the OS DNS resolver cache", CacheVm.ReadDnsCacheCommand);
                Add("Flush DNS", "Flush the OS DNS cache", CacheVm.FlushDnsCacheCommand);
                break;
            case 15: // Models
                Add("Scan models", "Measure the local AI model folders", ModelsVm.ScanCachesCommand);
                break;
        }
        // v15.4.5: the dropdown is never an empty bordered box - always has at least the refresh action.
        if (TabSegments.Count == 0)
            Add("Refresh", "Read all sensors now (F5)", RefreshCommand);
    }
}

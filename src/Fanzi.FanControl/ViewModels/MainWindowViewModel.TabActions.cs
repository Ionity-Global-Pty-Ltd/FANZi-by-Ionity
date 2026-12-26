using CommunityToolkit.Mvvm.Input;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v15: one primary action ("Apply" / "Scan" / "Run") for whichever tab is open. Shown as a floating pill in the
/// ionity.co.za gradient at the bottom-right of the tab area, so every tab has one clear main button.
/// </summary>
public partial class MainWindowViewModel
{
    public IRelayCommand? TabMainActionCommand => SelectedTabIndex switch
    {
        0 => AediAutoTuneCommand,              // Dashboard - apply the AEDi tune
        1 => ApplyAllFansCommand,              // Fans - apply all fan settings
        2 => RefreshCommand,                   // Sensors - scan hardware sensors
        3 => RgbControl.ApplyRgbCommand,       // RGB - apply lighting
        4 => TaskManagerVm.RefreshNowCommand,  // Tasks - scan processes
        5 => NetworkManagerVm.RefreshNowCommand, // Network - scan network
        6 => PowerMonitorVm.RefreshNowCommand, // Power - scan power plans / battery
        7 => SystemCleanerVm.ScanCommand,      // Cleaner - scan for cleanable space
        8 => ToolsVm.RefreshHealthCommand,     // Tools - scan system health
        9 => BenchVm.StartStopCommand,         // Bench - run / stop the thermal bench
        10 => RunDoctorCommand,                // Alerts - run the AEDi self-doctor
        11 => RunAipProtectionCommand,         // Settings - run AiP protection
        12 => BrowserVm.RefreshBrowserDataCommand, // Browser - scan browser data
        13 => CareVm.MainActionCommand,        // Care - section-specific main action
        14 => CacheVm.ScanCachesCommand,       // Cache X-Ray - measure caches
        _ => RefreshCommand,
    };

    public string TabMainActionLabel => SelectedTabIndex switch
    {
        0 => "APPLY AEDi TUNE",
        1 => "APPLY FANS",
        2 => "SCAN SENSORS",
        3 => "APPLY RGB",
        4 => "SCAN PROCESSES",
        5 => "SCAN NETWORK",
        6 => "SCAN POWER",
        7 => "SCAN CLEANER",
        8 => "SCAN HEALTH",
        9 => "RUN BENCH",
        10 => "RUN SELF-DOCTOR",
        11 => "RUN AiP PROTECTION",
        12 => "SCAN BROWSER",
        13 => CareVm.MainActionLabel,
        14 => "SCAN CACHES",
        _ => "SCAN",
    };

    public string TabMainActionHint => SelectedTabIndex switch
    {
        0 => "Apply the AEDi automatic tune for the current conditions",
        1 => "Apply all fan settings (fan curves / duty targets)",
        2 => "Scan the hardware sensors for fresh readings",
        3 => "Apply the current RGB colours and effects",
        4 => "Scan running processes (CPU / RAM)",
        5 => "Scan adapters, limits, speed test and usage",
        6 => "Scan power plans, battery and stay-awake state",
        7 => "Scan for cleanable space & junk",
        8 => "Scan system health for the current tool section",
        9 => "Start or stop the thermal benchmark",
        10 => "Run the AEDi Self-Doctor checks",
        11 => "Run AiP protection (see the AiP card for Diagnostics-only / Deep / HARDEN VRAM options)",
        12 => "Scan browser profile, cookies and session data",
        13 => "Run the main action for the open Duplicates & Security section (scan duplicates, run security scan, scan NetGuard, reset clipboard)",
        14 => "Measure cache locations on this PC and refresh the network connection change log",
        _ => "Run the main action for this tab",
    };

    internal void NotifyTabMainActionChanged()
    {
        IsTabSegmentsOpen = false;
        RebuildTabSegments();
        OnPropertyChanged(nameof(TabMainActionCommand));
        OnPropertyChanged(nameof(TabMainActionLabel));
        OnPropertyChanged(nameof(TabMainActionHint));
    }
}

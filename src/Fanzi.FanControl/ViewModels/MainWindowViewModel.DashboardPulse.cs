using System;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Fanzi.FanControl.Models;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v15.0.2: the dashboard "Power · Daily · Network · Process" pulse strip under the hero gauges.
/// Reads the live Power / Network / Tasks view-models so the dashboard shows power draw, energy accrued today,
/// live download/upload, the top network app and the busiest process - with bars, not just numbers.
/// </summary>
public sealed partial class MainWindowViewModel
{
    [ObservableProperty] private string _dashPowerText = "— W";
    [ObservableProperty] private string _dashPowerDetail = "Waiting for a power sample…";
    [ObservableProperty] private double _dashPowerBar;

    [ObservableProperty] private string _dashDailyEnergyText = "0.000 kWh";
    [ObservableProperty] private string _dashDailyEnergyDetail = "Energy tracked today while FANZi runs";
    [ObservableProperty] private double _dashDailyEnergyBar;

    [ObservableProperty] private string _dashNetworkDownText = "↓ —";
    [ObservableProperty] private string _dashNetworkUpText = "↑ —";
    [ObservableProperty] private double _dashNetworkDownBar;
    [ObservableProperty] private double _dashNetworkUpBar;
    [ObservableProperty] private string _dashTopNetworkText = "Top network app: —";

    [ObservableProperty] private string _dashTopProcessName = "—";
    [ObservableProperty] private string _dashTopProcessDetail = "Waiting for the process list…";
    [ObservableProperty] private double _dashTopProcessCpuBar;
    [ObservableProperty] private double _dashTopProcessRamBar;
    [ObservableProperty] private string _dashProcessesText = "0 processes";

    // v15.0.8: Care & Security pulse tile - security score, firewall state and reclaimable duplicates.
    [ObservableProperty] private string _dashCareText = "—";
    [ObservableProperty] private string _dashCareDetail = "Open the Care tab to scan duplicates, security and firewall.";
    [ObservableProperty] private double _dashCareBar;

    /// <summary>Called from RefreshAsync on the UI thread with every hardware snapshot.</summary>
    internal void UpdateDashboardPulse(HardwareSnapshot? snapshot)
    {
        // ── Power + daily energy (PowerMonitorViewModel integrates the live estimate) ──
        double watts = PowerMonitorVm.EstimatedSystemWattsValue;
        // v15.4.1: the dashboard itself feeds the daily energy integrator - before this the ENERGY TODAY tile only
        // accumulated while the Power tab was open ("avg 0 W" after every restart). Fallback estimate from CPU+GPU W.
        if (watts <= 0 && snapshot is not null)
            watts = Math.Max(0, (snapshot.CpuPackagePowerWatts ?? 0) + (snapshot.GpuPowerWatts ?? 0) + 55);
        if (watts > 0) PowerMonitorVm.AccumulateEnergy(watts, DateTime.Now);
        if (watts > 0)
        {
            DashPowerText = $"{watts:F0} W";
            DashPowerBar = Math.Clamp(watts / 650.0 * 100.0, 0, 100);
            string cpu = snapshot?.CpuPackagePowerWatts is double cp ? $"{cp:F0} W CPU" : "CPU —";
            string gpu = snapshot?.GpuPowerWatts is double gp ? $"{gp:F0} W GPU" : "GPU —";
            DashPowerDetail = $"{cpu} · {gpu} · system estimate";
        }
        DashDailyEnergyText = PowerMonitorVm.TodayEnergyText;
        DashDailyEnergyDetail = PowerMonitorVm.TodayEnergyDetail;
        DashDailyEnergyBar = PowerMonitorVm.TodayEnergyBarPercent;

        // ── Live network + top network app ──
        DashNetworkDownText = "↓ " + NetworkManagerVm.TotalDownloadRate;
        DashNetworkUpText = "↑ " + NetworkManagerVm.TotalUploadRate;
        DashNetworkDownBar = NetworkManagerVm.DownloadBarPercent;
        DashNetworkUpBar = NetworkManagerVm.UploadBarPercent;
        DashTopNetworkText = NetworkManagerVm.TopNetworkProcess == "—"
            ? "Top network app: —"
            : $"Top network app: {NetworkManagerVm.TopNetworkProcess} · {NetworkManagerVm.TopNetworkProcessDetail}";

        // ── Processes (Tasks view-model keeps its list live every 2 s) ──
        var procs = TaskManagerVm.Processes;
        DashProcessesText = $"{TaskManagerVm.ProcessCount} processes · {TaskManagerVm.TotalCpuPercent:F0}% total CPU · {TaskManagerVm.TotalMemoryGb:F1} GB RAM";
        // v15.0.7: the dashboard TOP PROCESS tile reports the busiest application - never FANZi monitoring itself.
        int selfPid = Environment.ProcessId;
        var top = procs.Count == 0
            ? null
            : procs.Where(p => p.Pid != selfPid).OrderByDescending(p => p.CpuPercent).ThenByDescending(p => p.MemoryMb).FirstOrDefault();
        if (top is not null)
        {
            DashTopProcessName = top.Name;
            DashTopProcessDetail = $"{top.CpuPercent:F1}% CPU · {top.MemoryMb:F0} MB RAM · {top.Threads} threads";
            DashTopProcessCpuBar = Math.Clamp(top.CpuPercent, 0, 100);
            // Memory bar is relative to system RAM (32 GB typical; 4 GB = 12.5 % -> readable minimum width for small apps).
            double totalGb = Math.Max(8.0, TaskManagerVm.TotalMemoryGb);
            DashTopProcessRamBar = Math.Clamp(top.MemoryMb / 1024.0 / totalGb * 100.0, 0, 100);
        }

        // ── Care & Security (v15.0.8) ──
        DashCareText = CareVm.CareMetricSecurity == "—" ? "NO SCAN" : CareVm.CareMetricSecurity;
        DashCareBar = CareVm.CareMetricSecurityBar;
        DashCareDetail = $"Firewall {CareVm.CareMetricFirewall} · {CareVm.CareMetricDuplicates} duplicate(s) · {CareVm.CareMetricReclaim} reclaimable";
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Fanzi.FanControl.Models;
using Fanzi.FanControl.Services;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v15.4.0: "ALL STATS logged" - a local JSONL journal (diagnostics\stats\stats-YYYYMMDD.jsonl) of every fan, the
/// cooling loop, power draw, the active app/game and health, plus an event line for every fan / cooling / profile
/// action. Local only, never uploaded.
/// </summary>
public partial class MainWindowViewModel
{
    private LocalStatsLog? _statsLog;
    private DateTime _lastStatsSampleUtc = DateTime.MinValue;

    /// <summary>Cadence of the periodic stats sample (~15 s).</summary>
    internal static readonly TimeSpan StatsSampleInterval = TimeSpan.FromSeconds(15);

    internal LocalStatsLog StatsLog => _statsLog ??= new LocalStatsLog();

    /// <summary>Called every hardware poll; writes one sample at most every <see cref="StatsSampleInterval"/>.</summary>
    internal void TickStatsLog(HardwareSnapshot snapshot)
    {
        var now = DateTime.UtcNow;
        if ((now - _lastStatsSampleUtc) < StatsSampleInterval) return;
        _lastStatsSampleUtc = now;
        try
        {
            var fans = snapshot.Fans.Select(f => new FanStat(
                f.Name, f.Role.ToString(),
                f.SpeedRpm is double r ? (int)Math.Round(r) : null,
                f.CurrentControlPercent,
                f.CanControl)).ToList();

            var sample = new StatsSample(
                TimeLocal: DateTime.Now,
                MachineId: MachineId.Value,
                AppVersion: AppVersion.Display,
                Kind: "sample",
                CpuTempC: snapshot.CpuPackageTemperature ?? snapshot.CpuAverageTemperature,
                GpuTempC: snapshot.GpuCoreTemperature,
                CpuLoadPct: snapshot.CpuTotalLoadPercent,
                GpuLoadPct: snapshot.GpuLoadPercent,
                RamUsedPct: RamUsedPercentValue,
                CpuPowerW: snapshot.CpuPackagePowerWatts,
                GpuPowerW: snapshot.GpuPowerWatts,
                SystemPowerW: PowerMonitorVm.TotalSystemWatts,
                HealthScore: HealthScoreValue,
                HealthGrade: HealthGrade,
                ActiveApp: IsGameMode ? DetectedGame : DashTopProcessName,
                GameMode: IsGameMode ? GameModeStatus : "Desktop",
                Fans: fans,
                Cooling: new CoolingStat(
                    HasCoolingLoop ? CoolingLoopTitle : null,
                    HasCoolingLoop ? CoolantText : null,
                    HasCoolingLoop ? LoopPumpText : null,
                    HasCoolingLoop ? FlowText : null,
                    PumpGuardStatus,
                    CoolingEmergencyActive));
            StatsLog.Append(sample);
        }
        catch (Exception ex) { AppLog.Warn("Stats sample failed", ex); }
    }

    /// <summary>Logs one action event (fan applied, cooling cycle, profile / auto-profile switch, watchdog, pump guard...).</summary>
    internal void LogStatsEvent(string evt, string detail)
    {
        try
        {
            StatsLog.Append(new StatsEvent(
                TimeLocal: DateTime.Now,
                MachineId: MachineId.Value,
                AppVersion: AppVersion.Display,
                Kind: "event",
                Event: evt,
                Detail: detail,
                ActiveApp: IsGameMode ? DetectedGame : DashTopProcessName));
        }
        catch (Exception ex) { AppLog.Warn("Stats event failed", ex); }
    }
}

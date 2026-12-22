using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.AI.Watcher;
using Fanzi.FanControl.Models;
using Fanzi.FanControl.Services;
using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v15: Watcher — the local neuro-symbolic Ai worker living in FANZi (AI/Watcher). Every hardware frame
/// (throttled to 15 s) it builds the signal relation graph, runs the tiny native attention + GRU cell, then
/// states ONLY what the exact rational symbolic verifier proved. Guardrails filter claims/actions, and a
/// stripped numeric usage line is captured locally in &lt;diagnostics&gt;\watcher.
/// </summary>
public partial class MainWindowViewModel
{
    private readonly WatcherEngine _watcherEngine = new();
    private DateTime _watcherLastUtc = DateTime.MinValue;
    private WatcherObservation? _lastWatcherObservation;
    private IRelayCommand? _runWatcherNowCommand;
    private IRelayCommand? _openWatcherFolderCommand;

    public ObservableCollection<string> WatcherClaims { get; } = new();

    [ObservableProperty] private string _watcherHeadline = "Watcher is waking up — waiting for the first telemetry frame.";
    [ObservableProperty] private string _watcherSeverityColor = "#7A5CFF";
    [ObservableProperty] private string _watcherBadgeText = "VERIFIED";
    [ObservableProperty] private string _watcherStatusText = "Local neuro-symbolic worker · Neumathway-style exact rational verifier · guardrails on · details stripped · nothing leaves this PC";
    [ObservableProperty] private string _watcherRelationText = "";
    [ObservableProperty] private string _watcherActionText = "";

    public IRelayCommand RunWatcherNowCommand => _runWatcherNowCommand ??= new RelayCommand(RunWatcherNow);
    public IRelayCommand OpenWatcherFolderCommand => _openWatcherFolderCommand ??= new RelayCommand(OpenWatcherFolder);

    /// <summary>Called from every hardware refresh; Watcher evaluates at most once per 15 seconds.</summary>
    internal void ObserveWatcher(HardwareSnapshot snapshot)
    {
        DateTime nowUtc = DateTime.UtcNow;
        if (_watcherLastUtc != DateTime.MinValue && nowUtc - _watcherLastUtc < TimeSpan.FromSeconds(15)) return;
        _watcherLastUtc = nowUtc;

        double? cpuTemp = CpuGaugeTempValue > 0
            ? CpuGaugeTempValue
            : snapshot.CpuPackageTemperature ?? snapshot.CpuHotspotTemperature ?? snapshot.CpuAverageTemperature;
        var observation = new WatcherObservation(
            CpuTempC: cpuTemp,
            CpuLoadPercent: snapshot.CpuTotalLoadPercent,
            CpuFanRpm: snapshot.CpuFan?.SpeedRpm,
            GpuTempC: snapshot.GpuCoreTemperature,
            GpuLoadPercent: snapshot.GpuLoadPercent,
            VramUsedMb: snapshot.GpuMemoryUsedMb,
            VramTotalMb: snapshot.GpuMemoryTotalMb,
            RamUsedPercent: RamUsedPercentValue > 0 ? RamUsedPercentValue : null,
            HealthScore: HealthScoreValue > 0 ? HealthScoreValue : null,
            CpuAlertThresholdC: CpuWarningThresholdDegrees);

        _lastWatcherObservation = observation;
        ApplyWatcherInsight(_watcherEngine.Analyze(observation));
    }

    private void RunWatcherNow()
    {
        if (_lastWatcherObservation is null) return;
        ApplyWatcherInsight(_watcherEngine.Analyze(_lastWatcherObservation));
    }

    private void ApplyWatcherInsight(WatcherInsight insight)
    {
        WatcherHeadline = insight.Headline;
        (WatcherSeverityColor, string label) = insight.Severity switch
        {
            "critical" => ("#F87171", "CRITICAL"),
            "warn" => ("#FBBF24", "WARNING"),
            "notice" => ("#38BDF8", "NOTICE"),
            _ => ("#34D399", "OK"),
        };
        WatcherBadgeText = insight.GuardrailPassed
            ? $"{label} · {insight.Confidence * 100:F0}% CONF"
            : $"{label} · GUARDRAILS";
        WatcherClaims.Clear();
        foreach (WatcherClaim claim in insight.Claims)
            WatcherClaims.Add($"✓ {claim.Text}   [{claim.Verification}]");
        WatcherRelationText = insight.Relations.Count > 0
            ? "Relations: " + string.Join("   ·   ", insight.Relations.GetRangeSafe(4))
            : string.Empty;
        WatcherActionText = insight.Actions.Count > 0 ? "Watcher suggests: " + string.Join(" ", insight.Actions) : string.Empty;
        WatcherStatusText = $"Analysed {DateTime.Now:HH:mm:ss} · {_watcherEngine.Observations} observation(s) captured (details stripped) · neural anomaly {insight.NeuralAnomaly:0.00} · {WatcherEngine.EngineNote}";
    }

    private void OpenWatcherFolder()
    {
        try
        {
            string dir = _watcherEngine.CaptureDirectory;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex) { AppLog.Warn("Could not open Watcher folder", ex); }
    }
}

internal static class WatcherListExtensions
{
    /// <summary>First <paramref name="count"/> items without LINQ (keeps the order).</summary>
    public static System.Collections.Generic.IReadOnlyList<T> GetRangeSafe<T>(this System.Collections.Generic.IReadOnlyList<T> list, int count)
    {
        int n = Math.Min(count, list?.Count ?? 0);
        var result = new System.Collections.Generic.List<T>(n);
        for (int i = 0; i < n; i++) result.Add(list![i]);
        return result;
    }
}

using System;
using System.Collections.Generic;

namespace Fanzi.FanControl.AI.Watcher;

/// <summary>One telemetry reading handed to Watcher. Unknown values are null and are simply left out of the reasoning.</summary>
public sealed record WatcherObservation(
    double? CpuTempC,
    double? CpuLoadPercent,
    double? CpuFanRpm,
    double? GpuTempC,
    double? GpuLoadPercent,
    double? VramUsedMb,
    double? VramTotalMb,
    double? RamUsedPercent,
    double? HealthScore,
    double? CpuAlertThresholdC)
{
    public static WatcherObservation Empty { get; } = new(null, null, null, null, null, null, null, null, null, null);

    /// <summary>Count of finite, non-negative signals that were actually available for this analysis.</summary>
    public int SignalCount
    {
        get
        {
            int n = 0;
            foreach (double? v in new[] { CpuTempC, CpuLoadPercent, CpuFanRpm, GpuTempC, GpuLoadPercent, VramUsedMb, VramTotalMb, RamUsedPercent, HealthScore, CpuAlertThresholdC })
                if (v is double d && double.IsFinite(d) && d >= 0) n++;
            return n;
        }
    }
}

/// <summary>One verified statement: the sentence Watcher says plus how the symbolic verifier checked it.</summary>
public sealed record WatcherClaim(string Topic, string Text, string Verification);

/// <summary>Watcher's complete answer for one observation (always evidence-backed; see <see cref="GuardrailPassed"/>).</summary>
public sealed record WatcherInsight(
    DateTime TimeLocal,
    string Headline,
    string Severity,          // "ok" | "notice" | "warn" | "critical"
    double Confidence,        // 0..1
    IReadOnlyList<WatcherClaim> Claims,
    IReadOnlyList<string> Relations,
    IReadOnlyList<string> Actions,
    double NeuralAnomaly,     // 0..1 from the tiny native attention + GRU cell
    bool GuardrailPassed,
    string EngineNote,
    string PrimaryTopic = "system");

/// <summary>A directed relation between two telemetry signals (the edges of Watcher's relation graph).</summary>
public sealed record WatcherRelation(string From, string To, string Kind, double Weight, double Attention);

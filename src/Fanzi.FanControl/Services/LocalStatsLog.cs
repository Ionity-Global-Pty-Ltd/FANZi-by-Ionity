using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Fanzi.FanControl.Services;

/// <summary>
/// v15.4.0: local "ALL STATS" journal - one JSONL line per sample (default every 15 s) plus one line per action event,
/// written under the diagnostics folder's <c>stats\</c> directory (stats-YYYYMMDD.jsonl). Captures: machine id,
/// temperatures, every fan channel (RPM / duty / role), liquid cooling (coolant, pump, flow, pump guard), power
/// (CPU package W, GPU board W, estimated system W, energy today), the active app/game and the top process, health.
/// Local only, never uploaded, pruned by the configured retention (days).
/// </summary>
public sealed class LocalStatsLog
{
    private readonly object _lock = new();
    private readonly Func<string> _directory;
    private readonly int _retentionDays;

    public LocalStatsLog(Func<string>? directory = null, int retentionDays = 30)
    {
        _directory = directory ?? (() => Path.Combine(DiagnosticsFolder.Root, "stats"));
        _retentionDays = Math.Clamp(retentionDays, 1, 365);
    }

    public string DirectoryPath => _directory();
    public string FileFor(DateTime localDate) => Path.Combine(DirectoryPath, $"stats-{localDate:yyyyMMdd}.jsonl");

    /// <summary>Appends one JSON object (camelCase keys) to today's stats file. Never throws.</summary>
    public void Append(object record, DateTime? localNow = null)
    {
        try
        {
            var now = localNow ?? DateTime.Now;
            string dir = DirectoryPath;
            Directory.CreateDirectory(dir);
            lock (_lock)
            {
                string line = JsonSerializer.Serialize(record, JsonOptions);
                File.AppendAllText(FileFor(now), line + Environment.NewLine, Encoding.UTF8);
                Prune(now.Date);
            }
        }
        catch (Exception ex) { AppLog.Warn("Stats log append failed", ex); }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private void Prune(DateTime today)
    {
        try
        {
            var cutoff = today.AddDays(-_retentionDays);
            foreach (string f in System.IO.Directory.EnumerateFiles(DirectoryPath, "stats-*.jsonl"))
            {
                if (File.GetLastWriteTime(f) < cutoff) File.Delete(f);
            }
        }
        catch { /* best effort */ }
    }
}

/// <summary>v15.4.0: one periodic "all stats" sample.</summary>
public sealed record StatsSample(
    DateTime TimeLocal,
    string MachineId,
    string AppVersion,
    string Kind, // "sample"
    double? CpuTempC,
    double? GpuTempC,
    double? CpuLoadPct,
    double? GpuLoadPct,
    double? RamUsedPct,
    double? CpuPowerW,
    double? GpuPowerW,
    string? SystemPowerW,
    double? HealthScore,
    string? HealthGrade,
    string? ActiveApp,
    string? GameMode,
    IReadOnlyList<FanStat> Fans,
    CoolingStat Cooling);

/// <summary>v15.4.0: one fan channel in a stats sample.</summary>
public sealed record FanStat(string Name, string Role, int? Rpm, double? DutyPct, bool Controlled);

/// <summary>v15.4.0: liquid cooling snapshot in a stats sample.</summary>
public sealed record CoolingStat(string? Cooler, string? Coolant, string? Pump, string? Flow, string? PumpGuard, bool Emergency);

/// <summary>v15.4.0: one action event (fan applied, cooling cycle, profile/auto-profile switch, watchdog, etc.).</summary>
public sealed record StatsEvent(
    DateTime TimeLocal,
    string MachineId,
    string AppVersion,
    string Kind, // "event"
    string Event,
    string Detail,
    string? ActiveApp = null);

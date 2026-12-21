using System;
using System.Collections.Generic;
using System.Linq;
using Fanzi.FanControl.Models;

namespace Fanzi.FanControl.Services;

/// <summary>Live values the automation engine watches.</summary>
public readonly record struct AutomationSignals(
    DateTime LocalNow,
    bool IsGameMode,
    double? CpuTempC,
    double? CpuLoadPct);

/// <summary>
/// v11 Automation Center engine — pure decision logic (no I/O, no UI) so it can be unit-tested.
/// <list type="bullet">
/// <item><b>Daily</b>: during the rule's hour, once per calendar day (deduplicated by date key).</item>
/// <item><b>Startup</b>: once per FANZi session (deduplicated by the session key).</item>
/// <item><b>OnGame / OnHot / OnIdle</b>: on the rising edge of their condition (once per occurrence).</item>
/// </list>
/// </summary>
public sealed class AutomationEngine
{
    /// <summary>CPU temperature (°C) at which the OnHot trigger fires.</summary>
    public const double HotThresholdC = 80.0;
    /// <summary>CPU load (%) under which the OnIdle trigger fires.</summary>
    public const double IdleLoadThresholdPct = 15.0;

    private readonly Dictionary<string, bool> _wasActive = new(StringComparer.Ordinal);

    /// <summary>Drops the edge memory for a rule (e.g. after it was removed or re-created).</summary>
    public void Forget(string ruleId) => _wasActive.Remove(ruleId);

    /// <summary>Clears every latched edge (e.g. when the engine is reset).</summary>
    public void Reset() => _wasActive.Clear();

    /// <summary>
    /// Returns the rules that are due right now. Updates each rule's <see cref="AutomationRule.LastRunKey"/>
    /// as it is returned so the same occurrence never fires twice.
    /// </summary>
    public IReadOnlyList<AutomationRule> Evaluate(IEnumerable<AutomationRule> rules, AutomationSignals signals, string sessionKey)
    {
        var due = new List<AutomationRule>();
        foreach (var rule in rules ?? Enumerable.Empty<AutomationRule>())
        {
            if (rule is null || !rule.Enabled) continue;
            if (!AutomationActions.IsValid(rule.Action) || !AutomationTriggers.IsValid(rule.Trigger)) continue;

            string key = rule.Id ?? "";
            switch (rule.Trigger)
            {
                case AutomationTriggers.Daily:
                {
                    int hour = Math.Clamp(rule.Hour, 0, 23);
                    string dayKey = signals.LocalNow.ToString("yyyy-MM-dd");
                    if (signals.LocalNow.Hour == hour && !string.Equals(rule.LastRunKey, dayKey, StringComparison.Ordinal))
                    {
                        rule.LastRunKey = dayKey;
                        due.Add(rule);
                    }
                    break;
                }
                case AutomationTriggers.Startup:
                {
                    string startupKey = "startup:" + sessionKey;
                    if (!string.IsNullOrEmpty(sessionKey) && !string.Equals(rule.LastRunKey, startupKey, StringComparison.Ordinal))
                    {
                        rule.LastRunKey = startupKey;
                        due.Add(rule);
                    }
                    break;
                }
                case AutomationTriggers.OnGame:
                {
                    bool active = signals.IsGameMode;
                    bool was = _wasActive.TryGetValue(key, out var w) && w;
                    _wasActive[key] = active;
                    if (active && !was) due.Add(rule);
                    break;
                }
                case AutomationTriggers.OnHot:
                {
                    bool active = signals.CpuTempC is double t && t >= HotThresholdC;
                    bool was = _wasActive.TryGetValue(key, out var w) && w;
                    _wasActive[key] = active;
                    if (active && !was) due.Add(rule);
                    break;
                }
                case AutomationTriggers.OnIdle:
                {
                    bool active = signals.CpuLoadPct is double l && l < IdleLoadThresholdPct;
                    bool was = _wasActive.TryGetValue(key, out var w) && w;
                    _wasActive[key] = active;
                    if (active && !was) due.Add(rule);
                    break;
                }
            }
        }
        return due;
    }

    /// <summary>Human label of a rule's time, e.g. "08:00" for daily rules or "Event" otherwise.</summary>
    public static string HourLabel(int hour) => $"{Math.Clamp(hour, 0, 23):D2}:00";
}

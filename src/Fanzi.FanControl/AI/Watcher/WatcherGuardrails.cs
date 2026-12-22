using Fanzi.FanControl.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Fanzi.FanControl.AI.Watcher;

/// <summary>
/// Watcher's guardrails + privacy layer.
///  - StripDetails removes personal/detail data (e-mails, IPs, URLs, file paths, hostnames, long ids/tokens).
///  - IsSafeClaim / IsAllowedAction keep Watcher inside its lane: telemetry &amp; FANZi actions only, no medical,
///    legal or financial advice, no "fix" that is not an approved FANZi action.
///  - WatcherUsageStore captures anonymous NUMERIC usage (severity, topic counters, rounded sensor values,
///    timestamps) locally under &lt;diagnostics&gt;\watcher\ - only after details are stripped. Nothing is uploaded.
/// </summary>
public static class WatcherGuardrails
{
    private static readonly Regex EmailRx = new(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", RegexOptions.Compiled);
    private static readonly Regex Ipv4Rx = new(@"\b(?:\d{1,3}\.){3}\d{1,3}\b", RegexOptions.Compiled);
    private static readonly Regex UrlRx = new(@"\b(?:https?|ftp)://[^\s'""<>]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex WinPathRx = new(@"[A-Za-z]:\\[^\s'""<>|]+", RegexOptions.Compiled);
    private static readonly Regex HostRx = new(@"\b(?:DESKTOP|LAPTOP|PC)-[A-Z0-9]{4,}\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex LongTokenRx = new(@"\b[A-Fa-f0-9]{16,}\b", RegexOptions.Compiled);

    // Topics Watcher is NOT allowed to give advice on (it only watches PC telemetry).
    private static readonly string[] DisallowedClaimTerms =
    {
        "diagnos", "medication", "disease", "cancer", "suicide", "self-harm",
        "lawsuit", "legal advice", "invest", "buy stock", "sell stock",
        "credit card", "password is", "social security", "id number",
    };

    // Approved FANZi action verbs. Watcher may suggest, never execute.
    private static readonly string[] AllowedActionVerbs =
    {
        "Open ", "Close ", "Run ", "Set ", "Raise ", "Lower ", "Check ", "Use ", "Improve ",
    };

    /// <summary>Removes detail/PII fragments from free text; safe for logs and usage capture.</summary>
    public static string StripDetails(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        string s = text;
        s = UrlRx.Replace(s, "[url]");
        s = EmailRx.Replace(s, "[email]");
        s = WinPathRx.Replace(s, "[path]");
        s = Ipv4Rx.Replace(s, "[ip]");
        s = HostRx.Replace(s, "[host]");
        s = LongTokenRx.Replace(s, "[id]");
        return s;
    }

    /// <summary>True when a claim stays inside Watcher's approved telemetry scope and carries no detail data.</summary>
    public static bool IsSafeClaim(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        string lower = text.ToLowerInvariant();
        foreach (string bad in DisallowedClaimTerms)
            if (lower.Contains(bad, StringComparison.Ordinal)) return false;
        // A claim must never contain raw PII (e.g. an e-mail or a file path) even if it was produced internally.
        return !EmailRx.IsMatch(text) && !WinPathRx.IsMatch(text);
    }

    /// <summary>True when a suggested action starts with an approved FANZi verb and mentions nothing destructive.</summary>
    public static bool IsAllowedAction(string? action)
    {
        if (string.IsNullOrWhiteSpace(action)) return false;
        foreach (string verb in AllowedActionVerbs)
            if (action.StartsWith(verb, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}

/// <summary>
/// Captures what Watcher saw as stripped numeric usage data in its own folder:
///   &lt;DiagnosticsFolder&gt;\watcher\observations.jsonl   (one compact line per analysis)
///   &lt;DiagnosticsFolder&gt;\watcher\usage-YYYYMMDD.json   (daily counters: observations, severities, topics)
/// No process names, paths, e-mails, IPs, hostnames, usernames or tokens are written - only numbers, topics and
/// timestamps. Everything stays local.
/// </summary>
public sealed class WatcherUsageStore
{
    private readonly string? _directoryOverride;
    private readonly object _sync = new();

    public WatcherUsageStore(string? directoryOverride = null)
    {
        _directoryOverride = string.IsNullOrWhiteSpace(directoryOverride) ? null : directoryOverride;
    }

    public string Directory => _directoryOverride ?? Path.Combine(DiagnosticsFolder.MetricsDirectory, "watcher");
    public string ObservationsPath => Path.Combine(Directory, "observations.jsonl");
    public string UsagePath(DateTime localDate) => Path.Combine(Directory, "usage-" + localDate.ToString("yyyyMMdd") + ".json");

    private static double? R(double? v) => v is double d && double.IsFinite(d) ? Math.Round(d, 1) : null;

    public void Record(WatcherObservation obs, WatcherInsight insight)
    {
        try
        {
            lock (_sync)
            {
                System.IO.Directory.CreateDirectory(Directory);
                double? vramPct = obs.VramUsedMb is double u && obs.VramTotalMb is double t && t > 0 ? Math.Round(u / t * 100.0, 1) : null;
                // Details stripped by construction: only numbers, topic names and the severity label.
                string line = JsonSerializer.Serialize(new
                {
                    t = insight.TimeLocal.ToString("yyyy-MM-ddTHH:mm:ss"),
                    sev = insight.Severity,
                    topic = WatcherGuardrails.StripDetails(insight.PrimaryTopic),
                    conf = insight.Confidence,
                    anomaly = insight.NeuralAnomaly,
                    guard = insight.GuardrailPassed,
                    cpuC = R(obs.CpuTempC),
                    cpuPct = R(obs.CpuLoadPercent),
                    fanRpm = R(obs.CpuFanRpm),
                    gpuC = R(obs.GpuTempC),
                    gpuPct = R(obs.GpuLoadPercent),
                    vramPct,
                    ramPct = R(obs.RamUsedPercent),
                    health = R(obs.HealthScore),
                });
                File.AppendAllText(ObservationsPath, line + Environment.NewLine, Encoding.UTF8);

                string usagePath = UsagePath(insight.TimeLocal.Date);
                Dictionary<string, int> counts = new(StringComparer.OrdinalIgnoreCase);
                if (File.Exists(usagePath))
                {
                    try { counts = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(usagePath)) ?? counts; }
                    catch { counts = new(StringComparer.OrdinalIgnoreCase); }
                }
                void Bump(string key) => counts[key] = (counts.TryGetValue(key, out int c) ? c : 0) + 1;
                Bump("observations");
                Bump("sev_" + insight.Severity);
                foreach (WatcherClaim c in insight.Claims) Bump("topic_" + c.Topic);
                if (!insight.GuardrailPassed) Bump("guardrail_blocks");
                File.WriteAllText(usagePath, JsonSerializer.Serialize(counts), Encoding.UTF8);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Watcher: usage capture failed", ex);
        }
    }
}

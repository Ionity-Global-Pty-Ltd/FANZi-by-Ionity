using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Fanzi.FanControl.AI.Watcher;

/// <summary>
/// Watcher — FANZi's local neuro-symbolic Ai worker (its own folder: AI/Watcher).
/// Pipeline: telemetry → relation graph (attention over signal edges) → tiny GRU cell (anomaly hint) →
/// symbolic rules with EXACT rational verification → guardrails → stripped local usage capture.
/// Every sentence Watcher is allowed to say is backed by a symbolic check; the neural half only contributes an
/// anomaly score and relation weights. Self-contained: no Python, no NuGet, no network, no model download.
/// Inspired by Neumathway's "exact rational verification" idea — it is a native C# engine, not the 2.47M
/// pretrained Neumathway checkpoint.
/// </summary>
public sealed class WatcherEngine
{
    public const string EngineNote = "local attention+GRU cell + exact rational verifier · guardrails on · details stripped · nothing leaves this PC";

    private static readonly (string From, string To, string Kind)[] RelationEdges =
    {
        ("CPU load", "CPU temp", "heats"),
        ("CPU fan", "CPU temp", "cools"),
        ("GPU load", "GPU temp", "heats"),
        ("VRAM", "GPU temp", "pressures"),
        ("VRAM", "Health pressure", "pressures"),
        ("GPU temp", "Health pressure", "threatens"),
        ("CPU temp", "Health pressure", "threatens"),
        ("RAM", "Health pressure", "pressures"),
    };

    private readonly WatcherAttentionGru _cell = new();
    private readonly WatcherUsageStore _store;
    private readonly object _sync = new();
    private int _observations;

    public WatcherEngine(string? captureDirectoryOverride = null)
    {
        _store = new WatcherUsageStore(captureDirectoryOverride);
    }

    /// <summary>How many analyses Watcher has run this session.</summary>
    public int Observations { get { lock (_sync) return _observations; } }

    /// <summary>Where the stripped usage capture lives (&lt;diagnostics&gt;\watcher).</summary>
    public string CaptureDirectory => _store.Directory;

    /// <summary>Analyse one observation. <paramref name="capture"/>=false is used for previews / unit tests.</summary>
    public WatcherInsight Analyze(WatcherObservation? observation, bool capture = true)
    {
        WatcherObservation obs = Sanitize(observation ?? WatcherObservation.Empty);
        DateTime now = DateTime.Now;

        WatcherAttentionGru.Result neural;
        lock (_sync) neural = _cell.Evaluate(obs);

        var claims = new List<WatcherClaim>();
        var actions = new List<string>();
        string severity = "ok";
        string headline = "All watched signals are inside safe ranges.";
        string primaryTopic = "system";

        void Raise(string newSeverity, string newHeadline, string topic)
        {
            if (Rank(newSeverity) > Rank(severity)) { severity = newSeverity; headline = newHeadline; primaryTopic = topic; }
        }

        // 1) CPU temperature against the user's alert line (default 95 °C). Exact rational comparison.
        if (obs.CpuTempC is double cpuC)
        {
            WatcherRational threshold = obs.CpuAlertThresholdC is double th ? WatcherRational.FromDouble(th) : WatcherRational.FromLong(95);
            WatcherRational temp = WatcherRational.FromDouble(cpuC);
            WatcherRational critical = threshold + 5;
            if (temp >= threshold)
            {
                bool crit = temp >= critical;
                claims.Add(new WatcherClaim("cpu",
                    $"CPU at {F(cpuC, "0.#")} °C is at/above the {threshold.ToFractionString()} °C alert line.",
                    $"exact: {temp.ToFractionString()} >= {threshold.ToFractionString()}{(crit ? $" and >= {critical.ToFractionString()}" : "")}"));
                Raise(crit ? "critical" : "warn", crit ? "CPU is critically hot." : "CPU is above your alert threshold.", "cpu");
                actions.Add(crit ? "Lower the load or set a stronger fan curve now." : "Check the cooling profile and fan curve.");
            }
            else
            {
                claims.Add(new WatcherClaim("cpu",
                    $"CPU at {F(cpuC, "0.#")} °C is below the {threshold.ToFractionString()} °C alert line.",
                    $"exact: {temp.ToFractionString()} < {threshold.ToFractionString()}"));
            }

            if (obs.CpuFanRpm is double rpm && temp >= 85 && rpm < 800)
            {
                claims.Add(new WatcherClaim("fan",
                    $"CPU fan is only {F(rpm, "0")} RPM while the CPU is at {F(cpuC, "0.#")} °C.",
                    $"exact: {temp.ToFractionString()} >= 85 and {WatcherRational.FromDouble(rpm).ToFractionString()} < 800"));
                Raise("warn", "CPU is hot while the fan is running slowly.", "fan");
                actions.Add("Raise the CPU fan curve floor or check the fan header.");
            }
        }

        // 2) GPU temperature (85 °C warn, 92 °C critical).
        if (obs.GpuTempC is double gpuC)
        {
            WatcherRational temp = WatcherRational.FromDouble(gpuC);
            if (temp >= 92) { claims.Add(new WatcherClaim("gpu", $"GPU at {F(gpuC, "0.#")} °C is at/above the 92 °C critical line.", $"exact: {temp.ToFractionString()} >= 92")); Raise("critical", "GPU is overheating.", "gpu"); actions.Add("Improve airflow or lower the GPU load."); }
            else if (temp >= 85) { claims.Add(new WatcherClaim("gpu", $"GPU at {F(gpuC, "0.#")} °C is at/above the 85 °C warning line.", $"exact: {temp.ToFractionString()} >= 85")); Raise("warn", "GPU is running hot.", "gpu"); actions.Add("Improve airflow or lower the GPU load."); }
            else claims.Add(new WatcherClaim("gpu", $"GPU at {F(gpuC, "0.#")} °C is below the 85 °C warning line.", $"exact: {temp.ToFractionString()} < 85"));
        }

        // 3) VRAM pressure as an exact rational percentage of total (90 % warn, 97 % critical).
        if (obs.VramUsedMb is double used && obs.VramTotalMb is double total)
        {
            WatcherRational ratio = WatcherRational.FromDouble(used) / WatcherRational.FromDouble(total);
            decimal pct = ratio.RoundPercent2();
            string ps = pct.ToString("0.00", CultureInfo.InvariantCulture);
            string verify = $"exact: {WatcherRational.FromDouble(used).RoundToInteger().ToString(CultureInfo.InvariantCulture)}/{WatcherRational.FromDouble(total).RoundToInteger().ToString(CultureInfo.InvariantCulture)} = {ratio.ToFractionString()} = {ps}%";
            string usage = $"{F(used, "0")} of {F(total, "0")} MB";
            WatcherRational warnRatio = new(9, 10), critRatio = new(97, 100);
            if (ratio >= critRatio)
            {
                claims.Add(new WatcherClaim("vram", $"VRAM is all but full: {ps}% used ({usage}).", verify + " >= 97%"));
                Raise("critical", "VRAM is almost full.", "vram"); actions.Add("Close the largest VRAM holder or run AiP HARDEN VRAM.");
            }
            else if (ratio >= warnRatio)
            {
                claims.Add(new WatcherClaim("vram", $"VRAM is under pressure: {ps}% used ({usage}).", verify + " >= 90%"));
                Raise("warn", "VRAM is above 90 %.", "vram"); actions.Add("Close heavy games or browser tabs, or run AiP HARDEN VRAM.");
            }
            else
            {
                claims.Add(new WatcherClaim("vram", $"VRAM at {ps}% ({usage}) is below the 90 % warning line.", verify + " < 90%"));
            }
        }

        // 4) System RAM (90 % warn, 96 % critical).
        if (obs.RamUsedPercent is double ram)
        {
            WatcherRational r = WatcherRational.FromDouble(ram);
            if (r >= 96) { claims.Add(new WatcherClaim("ram", $"RAM at {F(ram, "0.#")}% is at/above the 96% critical line.", $"exact: {r.ToFractionString()} >= 96")); Raise("critical", "System memory is nearly exhausted.", "ram"); actions.Add("Close memory-heavy apps or use Cleaner to trim RAM."); }
            else if (r >= 90) { claims.Add(new WatcherClaim("ram", $"RAM at {F(ram, "0.#")}% is at/above the 90% warning line.", $"exact: {r.ToFractionString()} >= 90")); Raise("warn", "System memory is above 90%.", "ram"); actions.Add("Close memory-heavy apps or use Cleaner to trim RAM."); }
            else claims.Add(new WatcherClaim("ram", $"RAM at {F(ram, "0.#")}% is below the 90% warning line.", $"exact: {r.ToFractionString()} < 90"));
        }

        if (claims.Count == 0)
            claims.Add(new WatcherClaim("system", "Not enough telemetry was available to verify any threshold.", "exact: no finite readings supplied"));

        // 5) Guardrails: only safe claims survive; actions must use an approved FANZi verb; confidence follows evidence.
        var safeClaims = claims.Where(c => WatcherGuardrails.IsSafeClaim(c.Text)).ToList();
        var safeActions = actions.Where(WatcherGuardrails.IsAllowedAction).Distinct().ToList();
        bool guardrailPassed = safeClaims.Count == claims.Count && safeActions.Count == actions.Count && safeClaims.Count > 0;
        if (!guardrailPassed) Raise("notice", "A claim was withheld by the guardrails.", primaryTopic);
        double confidence = Math.Clamp(0.55 + 0.07 * safeClaims.Count + (guardrailPassed ? 0.08 : -0.30), 0.05, 0.98);

        // 6) Relation sentences with the measured values (the "why" chain Watcher followed).
        var relations = new List<string>();
        foreach (var (from, to, kind) in RelationEdges)
        {
            string? f = SignalText(from, obs);
            string? t = SignalText(to, obs);
            if (f is null || t is null) continue;
            relations.Add($"{f}  →{kind}→  {t}");
        }

        var insight = new WatcherInsight(
            now, headline, severity, Math.Round(confidence, 2), safeClaims, relations.Take(6).ToList(), safeActions,
            Math.Round(neural.AnomalyScore, 2), guardrailPassed, EngineNote, primaryTopic);

        lock (_sync) _observations++;
        if (capture)
        {
            try { _store.Record(obs, insight); }
            catch { /* usage capture must never break monitoring */ }
        }
        return insight;
    }

    private static string F(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>Rejects NaN / infinity / negative readings before they reach the engine.</summary>
    internal static WatcherObservation Sanitize(WatcherObservation obs)
    {
        static double? Ok(double? v) => v is double d && double.IsFinite(d) && d >= 0 ? d : null;
        return obs with
        {
            CpuTempC = Ok(obs.CpuTempC),
            CpuLoadPercent = Ok(obs.CpuLoadPercent),
            CpuFanRpm = Ok(obs.CpuFanRpm),
            GpuTempC = Ok(obs.GpuTempC),
            GpuLoadPercent = Ok(obs.GpuLoadPercent),
            VramUsedMb = Ok(obs.VramUsedMb),
            VramTotalMb = Ok(obs.VramTotalMb) is > 0 ? Ok(obs.VramTotalMb) : null,
            RamUsedPercent = Ok(obs.RamUsedPercent),
            HealthScore = Ok(obs.HealthScore),
            CpuAlertThresholdC = Ok(obs.CpuAlertThresholdC) is > 0 ? Ok(obs.CpuAlertThresholdC) : null,
        };
    }

    private static string? SignalText(string signal, WatcherObservation o) => signal switch
    {
        "CPU load" => o.CpuLoadPercent is double c ? $"CPU load {F(c, "0")}%" : null,
        "CPU temp" => o.CpuTempC is double ct ? $"CPU {F(ct, "0.#")} °C" : null,
        "CPU fan" => o.CpuFanRpm is double rpm ? $"CPU fan {F(rpm, "0")} RPM" : null,
        "GPU load" => o.GpuLoadPercent is double g ? $"GPU load {F(g, "0")}%" : null,
        "GPU temp" => o.GpuTempC is double gt ? $"GPU {F(gt, "0.#")} °C" : null,
        "VRAM" => o.VramUsedMb is double u && o.VramTotalMb is double t && t > 0 ? $"VRAM {F(u / t * 100, "0.00")}%" : null,
        "RAM" => o.RamUsedPercent is double r ? $"RAM {F(r, "0.#")}%" : null,
        "Health pressure" => o.HealthScore is double h ? $"health {F(h, "0")}/100" : null,
        _ => null,
    };

    private static int Rank(string s) => s switch { "critical" => 3, "warn" => 2, "notice" => 1, _ => 0 };
}

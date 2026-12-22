using Fanzi.FanControl.AI.Watcher;
using System;
using System.IO;
using System.Linq;

namespace Fanzi.FanControl.Tests;

/// <summary>v15: Watcher — local neuro-symbolic worker (exact rational verifier, guardrails, privacy-stripped usage capture).</summary>
public sealed class WatcherV15Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fanzi-watcher-v15-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static WatcherObservation Healthy => new(
        CpuTempC: 64, CpuLoadPercent: 30, CpuFanRpm: 1100,
        GpuTempC: 60, GpuLoadPercent: 25, VramUsedMb: 3000, VramTotalMb: 10240,
        RamUsedPercent: 45, HealthScore: 92, CpuAlertThresholdC: 95);

    [Fact]
    public void Rational_IsExact_AndRoundsHalfUp()
    {
        var ratio = WatcherRational.FromDouble(9466) / WatcherRational.FromDouble(10240);
        Assert.Equal("4733/5120", ratio.ToFractionString());
        Assert.Equal(92.44m, ratio.RoundPercent2());
        Assert.True(ratio >= new WatcherRational(9, 10));
        Assert.False(ratio >= new WatcherRational(97, 100));

        Assert.Equal("1/2", new WatcherRational(2, 4).ToFractionString());
        Assert.Equal(1, new WatcherRational(1, 2).RoundToInteger());
        Assert.Equal(2, new WatcherRational(3, 2).RoundToInteger());
        Assert.Equal(3, new WatcherRational(5, 2).RoundToInteger());
        Assert.Equal("-1/2", new WatcherRational(1, -2).ToFractionString());
        Assert.Throws<DivideByZeroException>(() => new WatcherRational(1, 0));
        Assert.Equal(50.00m, new WatcherRational(1, 2).RoundPercent2());
    }

    [Fact]
    public void HealthyTelemetry_IsOk_WithExactVerifiedClaims()
    {
        var engine = new WatcherEngine(_dir);
        WatcherInsight insight = engine.Analyze(Healthy, capture: false);

        Assert.Equal("ok", insight.Severity);
        Assert.Contains("safe ranges", insight.Headline);
        Assert.True(insight.GuardrailPassed);
        Assert.True(insight.Confidence >= 0.8);
        Assert.Empty(insight.Actions);
        Assert.NotEmpty(insight.Claims);
        Assert.All(insight.Claims, c => Assert.StartsWith("exact:", c.Verification));
        Assert.All(insight.Claims, c => Assert.True(WatcherGuardrails.IsSafeClaim(c.Text)));
        WatcherClaim vramClaim = insight.Claims.Single(c => c.Topic == "vram");
        Assert.Contains("29.30%", vramClaim.Text);
        Assert.Contains("< 90%", vramClaim.Verification);
        Assert.Contains(insight.Claims, c => c.Topic == "cpu" && c.Verification.Contains("< 95"));
        Assert.InRange(insight.NeuralAnomaly, 0.0, 1.0);
        Assert.NotEmpty(insight.Relations);
        Assert.Contains(insight.Relations, r => r.Contains("heats"));
        Assert.Contains(insight.Relations, r => r.Contains("cools"));
        Assert.Contains("attention+GRU", insight.EngineNote);
        Assert.Contains("nothing leaves this PC", insight.EngineNote);
    }

    [Fact]
    public void Vram9424Percent_Warns_WithExactFractionAndPercent()
    {
        var engine = new WatcherEngine(_dir);
        WatcherInsight insight = engine.Analyze(Healthy with { VramUsedMb = 9466 }, capture: false);

        Assert.Equal("warn", insight.Severity);
        Assert.Equal("VRAM is above 90 %.", insight.Headline);
        WatcherClaim claim = insight.Claims.Single(c => c.Topic == "vram");
        Assert.Contains("92.44%", claim.Text);
        Assert.Contains("4733/5120", claim.Verification);
        Assert.Contains("92.44%", claim.Verification);
        Assert.Contains(">= 90%", claim.Verification);
        Assert.Contains(insight.Actions, a => a.Contains("HARDEN VRAM"));
        Assert.True(insight.GuardrailPassed);
    }

    [Fact]
    public void VramAt97Percent_IsCritical()
    {
        var insight = new WatcherEngine(_dir).Analyze(Healthy with { VramUsedMb = 9940 }, capture: false);
        Assert.Equal("critical", insight.Severity);
        Assert.Contains(insight.Claims, c => c.Topic == "vram" && c.Verification.Contains(">= 97%"));
    }

    [Theory]
    [InlineData(95, "warn", "CPU is above your alert threshold.")]
    [InlineData(99, "warn", "CPU is above your alert threshold.")]
    [InlineData(100, "critical", "CPU is critically hot.")]
    [InlineData(110, "critical", "CPU is critically hot.")]
    public void CpuTemperature_UsesAlertThreshold_WithCriticalAtPlusFive(double cpuTemp, string severity, string headline)
    {
        var insight = new WatcherEngine(_dir).Analyze(Healthy with { CpuTempC = cpuTemp }, capture: false);
        Assert.Equal(severity, insight.Severity);
        Assert.Equal(headline, insight.Headline);
        Assert.Contains(insight.Claims, c => c.Topic == "cpu" && c.Verification.Contains(">= 95"));
    }

    [Theory]
    [InlineData(84, "ok")]
    [InlineData(85, "warn")]
    [InlineData(91.9, "warn")]
    [InlineData(92, "critical")]
    public void GpuTemperature_Thresholds(double gpuTemp, string severity)
    {
        var insight = new WatcherEngine(_dir).Analyze(Healthy with { GpuTempC = gpuTemp }, capture: false);
        Assert.Equal(severity, insight.Severity);
    }

    [Theory]
    [InlineData(89.9, "ok")]
    [InlineData(90, "warn")]
    [InlineData(95.9, "warn")]
    [InlineData(96, "critical")]
    public void Ram_Thresholds(double ram, string severity)
    {
        var insight = new WatcherEngine(_dir).Analyze(Healthy with { RamUsedPercent = ram }, capture: false);
        Assert.Equal(severity, insight.Severity);
    }

    [Fact]
    public void HotCpuWithSlowFan_AddsFanClaimAndWarning()
    {
        var insight = new WatcherEngine(_dir).Analyze(Healthy with { CpuTempC = 88, CpuFanRpm = 600 }, capture: false);
        Assert.Equal("warn", insight.Severity);
        WatcherClaim claim = insight.Claims.Single(c => c.Topic == "fan");
        Assert.Contains("600 RPM", claim.Text);
        Assert.Contains("< 800", claim.Verification);
        Assert.Contains(insight.Actions, a => a.Contains("fan curve"));
    }

    [Fact]
    public void MissingAndInvalidReadings_AreSanitised_AndDoNotThrow()
    {
        var engine = new WatcherEngine(_dir);
        WatcherInsight empty = engine.Analyze(WatcherObservation.Empty, capture: false);
        Assert.Equal("ok", empty.Severity);
        Assert.True(empty.GuardrailPassed);
        Assert.Contains("Not enough telemetry", empty.Claims[0].Text);

        WatcherInsight bad = engine.Analyze(new WatcherObservation(double.NaN, -5, double.PositiveInfinity, null, null, 100, 0, null, null, -1), capture: false);
        Assert.Equal("ok", bad.Severity);
        Assert.True(bad.GuardrailPassed);
    }

    [Fact]
    public void NeuralCell_IsDeterministic_AndAttentionIsNormalised()
    {
        var a = new WatcherAttentionGru();
        var b = new WatcherAttentionGru();
        var r1 = a.Evaluate(Healthy with { VramUsedMb = 9466 });
        var r2 = b.Evaluate(Healthy with { VramUsedMb = 9466 });

        Assert.Equal(r1.AnomalyScore, r2.AnomalyScore);
        Assert.InRange(r1.AnomalyScore, 0.0, 1.0);
        Assert.Equal(8, r1.Relations.Count);
        foreach (var target in r1.Relations.GroupBy(r => r.To))
        {
            Assert.Equal(1.0, target.Sum(r => r.Attention), 9);
            Assert.All(target, r => Assert.InRange(r.Attention, 0.0, 1.0));
        }
        Assert.All(r1.Relations, r => Assert.InRange(r.Weight, 0.05, 1.0));
    }

    [Fact]
    public void Analyze_CapturesStrippedNumericUsageLocally()
    {
        var engine = new WatcherEngine(_dir);
        WatcherInsight insight = engine.Analyze(Healthy with { VramUsedMb = 9466 }, capture: true);

        Assert.Equal(1, engine.Observations);
        string obsFile = Path.Combine(_dir, "observations.jsonl");
        Assert.True(File.Exists(obsFile));
        string line = File.ReadAllLines(obsFile).Single();
        Assert.Contains("\"sev\":\"warn\"", line);
        Assert.Contains("\"topic\":\"vram\"", line);
        Assert.Contains("\"vramPct\":92.4", line);
        Assert.Contains("\"guard\":true", line);
        // Captured user data is numeric/categorical only - no paths, names, e-mails or tokens.
        Assert.DoesNotContain("C:\\\\", line);
        Assert.DoesNotContain("@", line);
        Assert.DoesNotContain("Users", line);

        string usageFile = Path.Combine(_dir, "usage-" + insight.TimeLocal.ToString("yyyyMMdd") + ".json");
        Assert.True(File.Exists(usageFile));
        string usage = File.ReadAllText(usageFile);
        Assert.Contains("\"observations\":1", usage);
        Assert.Contains("\"sev_warn\":1", usage);
        Assert.Contains("\"topic_vram\":1", usage);

        // capture:false (unit tests / preview) writes nothing extra.
        engine.Analyze(Healthy, capture: false);
        Assert.Single(File.ReadAllLines(obsFile));
        Assert.Equal(2, engine.Observations);
    }

    [Fact]
    public void Guardrails_StripDetails_AndBlockUnsafeClaimsAndActions()
    {
        string stripped = WatcherGuardrails.StripDetails("Mail john@example.com about C:\\Users\\Johan\\secret.txt at 192.168.1.20 https://x.test/a DESKTOP-AB12CD token 0123456789abcdef0123");
        Assert.DoesNotContain("john@example.com", stripped);
        Assert.DoesNotContain("Johan", stripped);
        Assert.DoesNotContain("192.168.1.20", stripped);
        Assert.DoesNotContain("https://x.test/a", stripped);
        Assert.DoesNotContain("DESKTOP-AB12CD", stripped);
        Assert.DoesNotContain("0123456789abcdef0123", stripped);
        Assert.Contains("[email]", stripped);
        Assert.Contains("[path]", stripped);
        Assert.Contains("[ip]", stripped);

        Assert.False(WatcherGuardrails.IsSafeClaim("You should get a medical diagnosis"));
        Assert.False(WatcherGuardrails.IsSafeClaim("Contact me at a@b.co"));
        Assert.False(WatcherGuardrails.IsSafeClaim("open C:\\Windows\\System32"));
        Assert.True(WatcherGuardrails.IsSafeClaim("VRAM is under pressure: 92.44% used (9466 of 10240 MB)."));

        Assert.True(WatcherGuardrails.IsAllowedAction("Close the largest VRAM holder or run AiP HARDEN VRAM."));
        Assert.True(WatcherGuardrails.IsAllowedAction("Run AiP protection."));
        Assert.True(WatcherGuardrails.IsAllowedAction("Raise the CPU fan curve floor or check the fan header."));
        Assert.False(WatcherGuardrails.IsAllowedAction("Delete everything in System32"));
        Assert.False(WatcherGuardrails.IsAllowedAction(""));
    }

    [Fact]
    public void Engine_EmptySuggestionDoesNotFailGuardrails_OnHealthyReading()
    {
        var insight = new WatcherEngine(_dir).Analyze(Healthy, capture: false);
        Assert.True(insight.GuardrailPassed);
        Assert.Empty(insight.Actions); // nothing to do -> no invented advice
    }
}

using System.Text.Json;
using Fanzi.FanControl.Models;
using Fanzi.FanControl.Services;

namespace Fanzi.FanControl.Tests;

public sealed class V11AutomationTests
{
    private static AutomationRule Rule(string action, string trigger, int hour = 8, bool enabled = true) => new()
    {
        Action = action,
        Trigger = trigger,
        Hour = hour,
        Enabled = enabled,
    };

    [Fact]
    public void Daily_rule_fires_once_in_its_hour_each_day()
    {
        var engine = new AutomationEngine();
        var rule = Rule(AutomationActions.Quiet, AutomationTriggers.Daily, hour: 8);
        var rules = new[] { rule };

        // 07:59 — too early
        Assert.Empty(engine.Evaluate(rules, new AutomationSignals(new DateTime(2026, 12, 21, 7, 59, 0), false, 45, 10), "s1"));
        // 08:00 — fires
        Assert.Single(engine.Evaluate(rules, new AutomationSignals(new DateTime(2026, 12, 21, 8, 0, 0), false, 45, 10), "s1"));
        // 08:00:01 — already ran today
        Assert.Empty(engine.Evaluate(rules, new AutomationSignals(new DateTime(2026, 12, 21, 8, 0, 1), false, 45, 10), "s1"));
        Assert.Equal("2026-12-21", rule.LastRunKey);
        // Next day 08:05 — fires again
        Assert.Single(engine.Evaluate(rules, new AutomationSignals(new DateTime(2026, 12, 22, 8, 5, 0), false, 45, 10), "s1"));
    }

    [Fact]
    public void Startup_rule_fires_once_per_session_and_not_for_a_new_session_until_reset()
    {
        var engine = new AutomationEngine();
        var rule = Rule(AutomationActions.Balanced, AutomationTriggers.Startup);
        var rules = new[] { rule };
        var now = new DateTime(2026, 12, 21, 9, 0, 0);

        Assert.Single(engine.Evaluate(rules, new AutomationSignals(now, false, 45, 10), "session-a"));
        Assert.Empty(engine.Evaluate(rules, new AutomationSignals(now, false, 45, 10), "session-a"));
        // A fresh session token behaves like a new app launch.
        Assert.Single(engine.Evaluate(rules, new AutomationSignals(now, false, 45, 10), "session-b"));
    }

    [Fact]
    public void OnGame_fires_on_rising_edge_only()
    {
        var engine = new AutomationEngine();
        var rule = Rule(AutomationActions.Cool, AutomationTriggers.OnGame);
        var rules = new[] { rule };
        var now = new DateTime(2026, 12, 21, 12, 0, 0);

        Assert.Empty(engine.Evaluate(rules, new AutomationSignals(now, false, 50, 10), "s"));
        Assert.Single(engine.Evaluate(rules, new AutomationSignals(now, true, 50, 60), "s"));
        Assert.Empty(engine.Evaluate(rules, new AutomationSignals(now, true, 50, 70), "s"));
        Assert.Empty(engine.Evaluate(rules, new AutomationSignals(now, false, 50, 20), "s"));
        Assert.Single(engine.Evaluate(rules, new AutomationSignals(now, true, 50, 60), "s"));
    }

    [Fact]
    public void OnHot_fires_when_cpu_reaches_80_and_rearms_after_cooling()
    {
        var engine = new AutomationEngine();
        var rule = Rule(AutomationActions.Cool, AutomationTriggers.OnHot);
        var rules = new[] { rule };
        var now = new DateTime(2026, 12, 21, 12, 0, 0);

        Assert.Empty(engine.Evaluate(rules, new AutomationSignals(now, false, 79.9, 50), "s"));
        Assert.Single(engine.Evaluate(rules, new AutomationSignals(now, false, 80.0, 50), "s"));
        Assert.Empty(engine.Evaluate(rules, new AutomationSignals(now, false, 85.0, 50), "s"));
        Assert.Empty(engine.Evaluate(rules, new AutomationSignals(now, false, 70.0, 50), "s"));
        Assert.Single(engine.Evaluate(rules, new AutomationSignals(now, false, 82.0, 50), "s"));
    }

    [Fact]
    public void OnIdle_fires_when_cpu_load_drops_under_15_percent()
    {
        var engine = new AutomationEngine();
        var rule = Rule(AutomationActions.PowerEco, AutomationTriggers.OnIdle);
        var rules = new[] { rule };
        var now = new DateTime(2026, 12, 21, 12, 0, 0);

        Assert.Empty(engine.Evaluate(rules, new AutomationSignals(now, false, 45, 20), "s"));
        Assert.Single(engine.Evaluate(rules, new AutomationSignals(now, false, 45, 14.9), "s"));
        Assert.Empty(engine.Evaluate(rules, new AutomationSignals(now, false, 45, 5), "s"));
    }

    [Fact]
    public void Disabled_or_invalid_rules_never_fire()
    {
        var engine = new AutomationEngine();
        var disabled = Rule(AutomationActions.Cool, AutomationTriggers.Startup, enabled: false);
        var invalid = Rule("bogus", AutomationTriggers.Startup);
        var now = new DateTime(2026, 12, 21, 12, 0, 0);
        Assert.Empty(engine.Evaluate(new[] { disabled, invalid }, new AutomationSignals(now, true, 99, 0), "s"));
    }

    [Fact]
    public void Settings_Normalize_fixes_rules_and_round_trips_through_json()
    {
        var settings = new AppSettings
        {
            AutomationEnabled = true,
            AutomationRules = new List<AutomationRule>
            {
                new() { Action = "nope", Trigger = "nope", Hour = 99 },
                new() { Action = AutomationActions.RgbIonity, Trigger = AutomationTriggers.OnGame, Hour = -5 },
            },
        };
        settings.Normalize();

        Assert.Equal(2, settings.AutomationRules.Count);
        Assert.Equal(AutomationActions.Balanced, settings.AutomationRules[0].Action);
        Assert.Equal(AutomationTriggers.Daily, settings.AutomationRules[0].Trigger);
        Assert.Equal(23, settings.AutomationRules[0].Hour);
        Assert.Equal(AutomationActions.RgbIonity, settings.AutomationRules[1].Action);
        Assert.Equal(0, settings.AutomationRules[1].Hour);

        string json = JsonSerializer.Serialize(settings);
        var copy = JsonSerializer.Deserialize<AppSettings>(json)!;
        copy.Normalize();
        Assert.True(copy.AutomationEnabled);
        Assert.Equal(2, copy.AutomationRules.Count);
        Assert.Equal(AutomationActions.RgbIonity, copy.AutomationRules[1].Action);
        Assert.NotNull(copy.AutomationRules[1].Id);
    }

    [Fact]
    public void Action_and_trigger_lists_match_the_localization_choice_order()
    {
        var loc = LocalizationService.Instance;
        var actions = new[]
        {
            loc.ActionBalanced, loc.ActionQuiet, loc.ActionCool,
            loc.ActionRgbIonity, loc.ActionRgbViolet, loc.ActionRgbThermal, loc.ActionRgbRainbow, loc.ActionRgbBlackout,
            loc.ActionClean, loc.ActionTrimRam, loc.ActionSelfHeal,
            loc.ActionPowerEco, loc.ActionPowerPerf,
            loc.ActionSmartTune, loc.ActionHealthScan,
        };
        Assert.Equal(actions, loc.AutomationActionChoices);
        Assert.Equal(AutomationActions.All.Count, loc.AutomationActionChoices.Count);
        Assert.Equal(AutomationTriggers.All.Count, loc.AutomationTriggerChoices.Count);
        Assert.Equal(24, loc.AutomationHourChoices.Count);
        Assert.Equal("08:00", AutomationEngine.HourLabel(8));
    }
}

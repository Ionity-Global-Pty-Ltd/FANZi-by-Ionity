using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using Fanzi.FanControl.Services;

namespace Fanzi.FanControl.Models;

/// <summary>
/// v11: one scheduled or event-driven automation rule from the Automation Center.
/// Rules are persisted in <see cref="AppSettings.AutomationRules"/> and evaluated by
/// <see cref="Services.AutomationEngine"/> on every hardware poll.
/// </summary>
public sealed partial class AutomationRule : ObservableObject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>What the rule runs. One of <see cref="AutomationActions.All"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionLabel))]
    [NotifyPropertyChangedFor(nameof(Summary))]
    [NotifyPropertyChangedFor(nameof(TriggerIcon))]
    private string _action = AutomationActions.Balanced;

    /// <summary>What causes it to run. One of <see cref="AutomationTriggers.All"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TriggerLabel))]
    [NotifyPropertyChangedFor(nameof(Summary))]
    [NotifyPropertyChangedFor(nameof(HourLabel))]
    [NotifyPropertyChangedFor(nameof(TriggerIcon))]
    private string _trigger = AutomationTriggers.Daily;

    /// <summary>Hour of day (0–23) for a Daily rule.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HourLabel))]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private int _hour = 8;

    /// <summary>On/off switch per rule; a disabled rule never runs but stays saved.</summary>
    [ObservableProperty]
    private bool _enabled = true;

    /// <summary>Deduplication key of the last run ("2026-12-21" for a daily rule, a session token for startup).</summary>
    public string? LastRunKey { get; set; }

    /// <summary>Short human status of the last run ("Ran 21 Dec 08:00").</summary>
    [ObservableProperty]
    private string? _lastRunStatus;

    /// <summary>Local date/time of the last run (null = never).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastRunLabel))]
    private DateTime? _lastRunAt;

    // ── Display helpers (localized live from LocalizationService) ─────────────
    public string ActionLabel => LocalizationService.Instance.AutomationActionLabelFor(Action);
    public string TriggerLabel => LocalizationService.Instance.AutomationTriggerLabelFor(Trigger);
    public string TriggerIcon => Trigger switch
    {
        AutomationTriggers.Startup => "⚡",
        AutomationTriggers.OnGame => "🎮",
        AutomationTriggers.OnHot => "🌡",
        AutomationTriggers.OnIdle => "🌙",
        _ => "🕒",
    };
    public string HourLabel => AutomationEngine.HourLabel(Hour);
    public string Summary => Trigger == AutomationTriggers.Daily
        ? $"{TriggerIcon} {TriggerLabel} {HourLabel} → {ActionLabel}"
        : $"{TriggerIcon} {TriggerLabel} → {ActionLabel}";
    public string LastRunLabel => LastRunAt is DateTime at ? $"{at:dd MMM HH:mm}" : LocalizationService.Instance.AutomationNever;

    /// <summary>Raises change notifications for the localized display helpers (call on language switch).</summary>
    public void RefreshLanguage()
    {
        OnPropertyChanged(nameof(ActionLabel));
        OnPropertyChanged(nameof(TriggerLabel));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(LastRunLabel));
        OnPropertyChanged(nameof(HourLabel));
    }

    public AutomationRule Clone() => (AutomationRule)MemberwiseClone();
}

/// <summary>v11: the actions an automation rule can run.</summary>
public static class AutomationActions
{
    public const string Balanced = "Cooling.Balanced";
    public const string Quiet = "Cooling.Quiet";
    public const string Cool = "Cooling.Cool";
    public const string RgbIonity = "Rgb.IonityBlue";
    public const string RgbViolet = "Rgb.CyberViolet";
    public const string RgbThermal = "Rgb.Thermal";
    public const string RgbRainbow = "Rgb.HyperRainbow";
    public const string RgbBlackout = "Rgb.NightBlackout";
    public const string Clean = "Cleaner.Express";
    public const string TrimRam = "Cleaner.TrimRam";
    public const string SelfHeal = "Alerts.ArmSelfHeal";
    public const string PowerEco = "Power.UltraEco";
    public const string PowerPerf = "Power.HighPerformance";
    /// <summary>v14: detect the best temperature settings from PC stats over time + outdoor weather.</summary>
    public const string SmartTune = "Smart.AutoTune";
    /// <summary>v14: quick health / startup / registry scan (never touches the clipboard).</summary>
    public const string HealthScan = "Health.QuickScan";

    public static readonly IReadOnlyList<string> All = new[]
    {
        Balanced, Quiet, Cool,
        RgbIonity, RgbViolet, RgbThermal, RgbRainbow, RgbBlackout,
        Clean, TrimRam, SelfHeal,
        PowerEco, PowerPerf,
        SmartTune, HealthScan,
    };

    public static bool IsValid(string? action)
    {
        if (action is null) return false;
        for (int i = 0; i < All.Count; i++) if (string.Equals(All[i], action, StringComparison.Ordinal)) return true;
        return false;
    }
}

/// <summary>v11: the triggers an automation rule can listen to.</summary>
public static class AutomationTriggers
{
    /// <summary>Fires once a day during the selected hour.</summary>
    public const string Daily = "Daily";
    /// <summary>Fires once when FANZi starts.</summary>
    public const string Startup = "Startup";
    /// <summary>Fires when Game Mode starts (rising edge).</summary>
    public const string OnGame = "OnGame";
    /// <summary>Fires when the CPU reaches 80 °C (rising edge).</summary>
    public const string OnHot = "OnHot";
    /// <summary>Fires when CPU load drops under 15 % (rising edge).</summary>
    public const string OnIdle = "OnIdle";

    public static readonly IReadOnlyList<string> All = new[] { Daily, Startup, OnGame, OnHot, OnIdle };

    public static bool IsValid(string? trigger)
    {
        if (trigger is null) return false;
        for (int i = 0; i < All.Count; i++) if (string.Equals(All[i], trigger, StringComparison.Ordinal)) return true;
        return false;
    }

    public static bool IsEvent(string trigger) =>
        trigger is OnGame or OnHot or OnIdle;
}

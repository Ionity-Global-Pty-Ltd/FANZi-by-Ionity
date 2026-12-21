using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Models;
using Fanzi.FanControl.Services;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v11 Automation Center: schedule cooling profiles, RGB scenes, cleaner tune-ups, power plans and the
/// safety guard to run by themselves — daily at a chosen hour, at startup, or on events (game start,
/// hot CPU, idle PC). The scheduling logic lives in <see cref="AutomationEngine"/>.
/// </summary>
public partial class MainWindowViewModel
{
    private readonly AutomationEngine _automationEngine = new();
    private readonly string _automationSessionKey = Guid.NewGuid().ToString("N")[..8];
    private bool _automationInitialised;

    public ObservableCollection<AutomationRule> AutomationRules { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutomationStatusText))]
    private bool _automationEnabled = true;

    [ObservableProperty] private int _newAutomationActionIndex;
    [ObservableProperty] private int _newAutomationTriggerIndex;
    [ObservableProperty] private int _newAutomationHourIndex = 8;

    [ObservableProperty] private string _automationMessage = "";
    [ObservableProperty] private bool _hasAutomationRules;

    public bool ShowAutomationEmpty => !HasAutomationRules;

    /// <summary>Dashboard quick-add dropdown index (-1 = placeholder shown).</summary>
    [ObservableProperty] private int _selectedAutomationQuickPresetIndex = -1;

    /// <summary>One-click scheduled rule presets shown in the Dashboard automation bar (localized live).</summary>
    public IReadOnlyList<string> AutomationQuickPresets => new[]
    {
        $"{Loc.ActionQuiet} · {Loc.TriggerDaily} 22:00",
        $"{Loc.ActionBalanced} · {Loc.TriggerDaily} 08:00",
        $"{Loc.ActionCool} · {Loc.TriggerOnGame}",
        $"{Loc.ActionRgbIonity} · {Loc.TriggerDaily} 18:00",
        $"{Loc.ActionPowerEco} · {Loc.TriggerOnIdle}",
    };

    /// <summary>Compact one-line summary for the Dashboard automation bar.</summary>
    public string AutomationDashboardSummary => !AutomationEnabled
        ? Loc.AutomationStatusPaused
        : AutomationRules.Count == 0
            ? Loc.AutomationStatusIdle
            : AutomationStatusText;

    partial void OnSelectedAutomationQuickPresetIndexChanged(int value)
    {
        if (value < 0) return;
        var (action, trigger, hour) = value switch
        {
            0 => (AutomationActions.Quiet, AutomationTriggers.Daily, 22),
            1 => (AutomationActions.Balanced, AutomationTriggers.Daily, 8),
            2 => (AutomationActions.Cool, AutomationTriggers.OnGame, 0),
            3 => (AutomationActions.RgbIonity, AutomationTriggers.Daily, 18),
            4 => (AutomationActions.PowerEco, AutomationTriggers.OnIdle, 0),
            _ => (AutomationActions.Balanced, AutomationTriggers.Daily, 8),
        };
        AddAutomationRuleInternal(action, trigger, hour);
        SelectedAutomationQuickPresetIndex = -1;
    }

    /// <summary>Jumps to the Settings tab where the Automation Center card sits at the top.</summary>
    [RelayCommand]
    private void OpenAutomationCenter()
    {
        SelectedTabIndex = SettingsTabIndex;
    }

    private void AddAutomationRuleInternal(string action, string trigger, int hour)
    {
        var rule = new AutomationRule
        {
            Action = action,
            Trigger = trigger,
            Hour = Math.Clamp(hour, 0, 23),
            Enabled = true,
        };
        HookAutomationRule(rule);
        AutomationRules.Add(rule);
        AutomationMessage = Loc.AutomationSaved;
        RefreshAutomationSummary(save: true);
        if (!IsLoading && !_suppressProfileSync) MarioSoundService.Play("coin", 0.50);
    }

    public string AutomationStatusText
    {
        get
        {
            if (!AutomationEnabled) return Loc.AutomationStatusPaused;
            if (AutomationRules.Count == 0) return Loc.AutomationStatusIdle;
            var next = AutomationRules
                .Where(r => r.Enabled && r.Trigger == AutomationTriggers.Daily)
                .OrderBy(r => r.Hour)
                .FirstOrDefault();
            return next is null
                ? $"{Loc.AutomationTitle} · {AutomationRules.Count(x => x.Enabled)}"
                : $"{Loc.AutomationStatusNext} {next.ActionLabel} · {Loc.TriggerDaily} {next.HourLabel}";
        }
    }

    /// <summary>Loads the saved rules (called from ApplySettingsToVm during startup).</summary>
    private void InitAutomationFromSettings(AppSettings settings)
    {
        if (!_automationInitialised)
        {
            _automationInitialised = true;
            LocalizationService.Instance.LanguageChanged += (_, _) =>
            {
                foreach (var r in AutomationRules) r.RefreshLanguage();
                OnPropertyChanged(nameof(AutomationStatusText));
                OnPropertyChanged(nameof(AutomationMessage));
                OnPropertyChanged(nameof(AutomationQuickPresets));
                OnPropertyChanged(nameof(AutomationDashboardSummary));
            };
        }

        AutomationEnabled = settings.AutomationEnabled;
        AutomationRules.Clear();
        foreach (var rule in settings.AutomationRules)
        {
            HookAutomationRule(rule);
            AutomationRules.Add(rule);
        }
        RefreshAutomationSummary(save: false);
    }

    private void HookAutomationRule(AutomationRule rule)
    {
        rule.PropertyChanged -= OnAutomationRulePropertyChanged;
        rule.PropertyChanged += OnAutomationRulePropertyChanged;
    }

    private void OnAutomationRulePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_suppressProfileSync || IsLoading) return;
        if (e.PropertyName is not (nameof(AutomationRule.Enabled) or nameof(AutomationRule.Action)
            or nameof(AutomationRule.Trigger) or nameof(AutomationRule.Hour))) return;
        RefreshAutomationSummary(save: true);
    }

    partial void OnAutomationEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(AutomationStatusText));
        OnPropertyChanged(nameof(AutomationDashboardSummary));
        if (_suppressProfileSync || IsLoading) return;
        _appSettings.AutomationEnabled = value;
        AutomationMessage = value ? Loc.AutomationStatusIdle : Loc.AutomationStatusPaused;
        _ = SaveSettingsAsync();
    }

    /// <summary>Adds the rule chosen in the three dropdowns above the list.</summary>
    [RelayCommand]
    private void AddAutomationRule()
    {
        int actionIndex = Math.Clamp(NewAutomationActionIndex, 0, AutomationActions.All.Count - 1);
        int triggerIndex = Math.Clamp(NewAutomationTriggerIndex, 0, AutomationTriggers.All.Count - 1);
        AddAutomationRuleInternal(AutomationActions.All[actionIndex], AutomationTriggers.All[triggerIndex], NewAutomationHourIndex);
    }

    [RelayCommand]
    private void RemoveAutomationRule(AutomationRule? rule)
    {
        if (rule is null) return;
        rule.PropertyChanged -= OnAutomationRulePropertyChanged;
        AutomationRules.Remove(rule);
        _automationEngine.Forget(rule.Id);
        AutomationMessage = Loc.AutomationSaved;
        RefreshAutomationSummary(save: true);
    }

    [RelayCommand]
    private async Task RunAutomationRuleNow(AutomationRule? rule)
    {
        if (rule is null) return;
        await ExecuteAutomationRuleAsync(rule);
    }

    /// <summary>Runs the chosen rule's action immediately and stamps its last-run status.</summary>
    private async Task ExecuteAutomationRuleAsync(AutomationRule rule)
    {
        string action = rule.Action ?? "";
        switch (action)
        {
            case AutomationActions.Balanced:
                SafetyGuardEnabled = true;
                AutoProfilesEnabled = true;
                AediQuickModeCommand.Execute("Balanced");
                break;
            case AutomationActions.Quiet:
                SafetyGuardEnabled = true;
                _ = SetCoolingBoostModeCommand.ExecuteAsync("QuietCool");
                AediQuickModeCommand.Execute("Whisper");
                break;
            case AutomationActions.Cool:
                SafetyGuardEnabled = true;
                _ = SetCoolingBoostModeCommand.ExecuteAsync("MaxTurbo");
                AediQuickModeCommand.Execute("Boost");
                break;
            case AutomationActions.RgbIonity:
                await RgbControl.QuickGlobalColorCommand.ExecuteAsync("#38BDF8");
                break;
            case AutomationActions.RgbViolet:
                RgbControl.ApplyStudioSceneCommand.Execute("CyberViolet");
                break;
            case AutomationActions.RgbThermal:
                RgbControl.ApplyStudioSceneCommand.Execute("ThermalSync");
                break;
            case AutomationActions.RgbRainbow:
                RgbControl.ApplyStudioSceneCommand.Execute("HyperRainbow");
                break;
            case AutomationActions.RgbBlackout:
                RgbControl.ApplyStudioSceneCommand.Execute("StealthOff");
                break;
            case AutomationActions.Clean:
                await SystemCleanerVm.TrimRamCommand.ExecuteAsync(null);
                await SystemCleanerVm.FlushDnsCommand.ExecuteAsync(null);
                break;
            case AutomationActions.TrimRam:
                await SystemCleanerVm.TrimRamCommand.ExecuteAsync(null);
                break;
            case AutomationActions.SelfHeal:
                SafetyGuardEnabled = true;
                ToastNotificationsEnabled = true;
                AediAnalyzeSystemCommand.Execute(null);
                break;
            case AutomationActions.PowerEco:
                PowerMonitorVm.ApplyPowerPresetCommand.Execute("UltraEco");
                break;
            case AutomationActions.PowerPerf:
                PowerMonitorVm.ApplyPowerPresetCommand.Execute("HighPerf");
                break;
            case AutomationActions.SmartTune:
            {
                double cpuNow = CpuGaugeTempValue ?? 0, gpuNow = GpuCoreTempValue ?? 0;
                var (outside, place) = await SmartCareService.GetWeatherAsync(WeatherLocation);
                var (goal, reason) = SmartCareService.RecommendGoal(cpuNow, gpuNow, outside);
                AutopilotEnabled = true;
                ApplySmartGoal(goal);
                SmartCareStatusText = "Smart Care: " + reason + (outside is double t ? $" · {place} {t:F0} °C outside." : " · " + place + ".");
                break;
            }
            case AutomationActions.HealthScan:
                RunQuickScan();
                break;
        }

        var now = DateTime.Now;
        rule.LastRunAt = now;
        rule.LastRunStatus = $"{Loc.AutomationRan} {now:HH:mm}";
        AutomationMessage = $"{rule.ActionLabel} — {Loc.AutomationRan} {now:HH:mm}";
        OnPropertyChanged(nameof(AutomationStatusText));
        OnPropertyChanged(nameof(AutomationDashboardSummary));
        PersistAutomationRules();
        if (!IsLoading && !_suppressProfileSync) MarioSoundService.Play("powerup", 0.50);
    }

    /// <summary>
    /// Called on every hardware poll from <see cref="RefreshAsync"/>: evaluates the rules and runs the
    /// ones that are due. Never throws (the poll step isolation catches anything unexpected).
    /// </summary>
    internal void TickAutomation(double? cpuTempC, double? cpuLoadPct)
    {
        if (_suppressProfileSync || IsLoading || !AutomationEnabled || AutomationRules.Count == 0) return;
        var signals = new AutomationSignals(DateTime.Now, IsGameMode, cpuTempC, cpuLoadPct);
        var due = _automationEngine.Evaluate(AutomationRules, signals, _automationSessionKey);
        foreach (var rule in due)
        {
            // Fire-and-forget: the rule is already stamped with its LastRunKey by the engine.
            _ = ExecuteAutomationRuleAsync(rule);
        }
    }

    private void RefreshAutomationSummary(bool save)
    {
        HasAutomationRules = AutomationRules.Count > 0;
        OnPropertyChanged(nameof(ShowAutomationEmpty));
        OnPropertyChanged(nameof(AutomationStatusText));
        OnPropertyChanged(nameof(AutomationDashboardSummary));
        if (save) PersistAutomationRules();
    }

    private void PersistAutomationRules()
    {
        if (_suppressProfileSync) return;
        _appSettings.AutomationEnabled = AutomationEnabled;
        _appSettings.AutomationRules = AutomationRules.ToList();
        _ = SaveSettingsAsync();
    }
}

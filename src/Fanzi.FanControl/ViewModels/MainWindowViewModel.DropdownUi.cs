using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v15.3.0: DogGuard-style dropdown layout for the Fans/overview sections - each section is a one-line header
/// with a compact dropdown and a chevron that opens the full controls (collapsed by default). "Kak" copy is removed;
/// explanatory text lives in the tooltip / hover layer only.
/// </summary>
public partial class MainWindowViewModel
{
    // ── v15.3.0: dashboard HUD tiles combined into 2 compact cards (System: CPU+GPU · Health: fan+RAM+health) ──
    [ObservableProperty] private bool _isHudSystemExpanded;
    [ObservableProperty] private bool _isHudHealthExpanded;

    [RelayCommand] private void ToggleHudSystem() => IsHudSystemExpanded = !IsHudSystemExpanded;
    [RelayCommand] private void ToggleHudHealth() => IsHudHealthExpanded = !IsHudHealthExpanded;

    // ── v15.4.8: Dashboard section dropdowns - every big dashboard card gets a chevron header (open by default) ──
    [ObservableProperty] private bool _isHardwarePanelsOpen = true;
    [ObservableProperty] private bool _isThermalHistoryOpen = true;
    [ObservableProperty] private bool _isCoolingCardOpen = true;
    [ObservableProperty] private bool _isAediCardsOpen = true;
    [ObservableProperty] private bool _isCarouselOpen = true;
    [ObservableProperty] private bool _isCoolingCyclesOpen = true;

    [RelayCommand] private void ToggleHardwarePanels() => IsHardwarePanelsOpen = !IsHardwarePanelsOpen;
    [RelayCommand] private void ToggleThermalHistory() => IsThermalHistoryOpen = !IsThermalHistoryOpen;
    [RelayCommand] private void ToggleCoolingCard() => IsCoolingCardOpen = !IsCoolingCardOpen;
    [RelayCommand] private void ToggleAediCards() => IsAediCardsOpen = !IsAediCardsOpen;
    [RelayCommand] private void ToggleCarousel() => IsCarouselOpen = !IsCarouselOpen;
    [RelayCommand] private void ToggleCoolingCycles() => IsCoolingCyclesOpen = !IsCoolingCyclesOpen;

    // ── Dropdown 1: Auto cooling (auto / cooling mode presets) ─────────────
    /// <summary>v15.3.0: what the Auto Cooling dropdown currently points at - index 0 is "Auto (AEDi)"; 1..4 are the presets.</summary>
    public IReadOnlyList<string> CoolingModeOptions { get; } = new[]
    {
        "Auto (AEDi)",
        "Dual-Sensor (CPU + Board)",
        "Quiet Cool",
        "Balanced",
        "Gaming Ramp",
        "Heavy Render",
        "Max Cool (Pumps safe)",
        "Custom curve",
    };

    [ObservableProperty] private int _selectedCoolingModeIndex;
    [ObservableProperty] private bool _isCoolingDropdownOpen;
    [ObservableProperty] private string _coolingModeSummary = "AEDi picks the fan curve automatically";

    partial void OnSelectedCoolingModeIndexChanged(int value)
    {
        if (_suppressProfileSync || IsLoading) return;
        if (value < 0 || value >= CoolingModeOptions.Count) return;
        ApplyCoolingMode(value);
    }

    private void ApplyCoolingMode(int value)
    {
        switch (value)
        {
            case 0:
                CoolingModeSummary = "AEDi picks the fan curve automatically";
                AediQuickModeCommand.Execute("Balanced");
                break;
            case 1:
                CoolingModeSummary = "Scales board & case fans from the hotter of CPU and VRM";
                LinkBoardFansToVrmTemp = true;
                SafetyGuardEnabled = true;
                _ = ApplyCpuAndBoardCoolingCommand.ExecuteAsync(null);
                break;
            case 2:
                CoolingModeSummary = "Quiet Cool - lowers CPU turbo voltage spikes";
                _ = SetCoolingBoostModeCommand.ExecuteAsync("QuietCool");
                break;
            case 3:
                CoolingModeSummary = "Balanced - comfortable noise, good cooling";
                _ = SetCoolingBoostModeCommand.ExecuteAsync("Balanced");
                break;
            case 4:
                CoolingModeSummary = "Gaming early ramp - 75% burners above 49 °C";
                SetCpuFanDesiredPercent(75);
                MotherboardCoolingDutyPercent = 72;
                _ = ApplyCpuAndBoardCoolingCommand.ExecuteAsync(null);
                break;
            case 5:
                CoolingModeSummary = "Heavy render soak - 90% CPU and board";
                SetCpuFanDesiredPercent(90);
                MotherboardCoolingDutyPercent = 88;
                _ = ApplyCpuAndBoardCoolingCommand.ExecuteAsync(null);
                break;
            case 6:
                CoolingModeSummary = "Max Cool - every controllable fan at 100%, pump protected";
                _ = MaxBlastAllCoolingCommand.ExecuteAsync(null);
                break;
        }
    }

    // ── Dropdown 2: per-app / per-game auto profiles ──────────────────────
    /// <summary>v15.3.0: one dropdown with the rules; selecting one shows its summary. Built from AutoProfileRules.</summary>
    public ObservableCollection<string> AutoProfileOptions { get; } = new();
    [ObservableProperty] private int _selectedAutoProfileIndex = -1;
    [ObservableProperty] private bool _isAutoProfileDropdownOpen;
    [ObservableProperty] private string _autoProfileSummary = "No profile active - idle Whisper/Eco";

    partial void OnSelectedAutoProfileIndexChanged(int value)
    {
        if (value < 0 || value >= AutoProfileRules.Count) { AutoProfileSummary = "Pick a profile to view its settings."; return; }
        var r = AutoProfileRules[value];
        AutoProfileSummary = $"{r.DisplayName} · {r.SummaryLine} · {r.ProcessNamesCsv}";
    }

    [RelayCommand]
    private void ToggleAutoProfileDropdown() => IsAutoProfileDropdownOpen = !IsAutoProfileDropdownOpen;

    [RelayCommand]
    private void ToggleCoolingDropdown() => IsCoolingDropdownOpen = !IsCoolingDropdownOpen;

    /// <summary>Rebuilds the per-app profile dropdown names (called after rules load / add / remove).</summary>
    internal void RebuildAutoProfileDropdown()
    {
        AutoProfileOptions.Clear();
        foreach (var r in AutoProfileRules)
            AutoProfileOptions.Add(r.DisplayName);
        if (AutoProfileOptions.Count == 0)
        {
            AutoProfileOptions.Add("No per-app profiles yet");
            SelectedAutoProfileIndex = 0;
        }
        else if (SelectedAutoProfileIndex < 0 || SelectedAutoProfileIndex >= AutoProfileOptions.Count)
        {
            AutoProfileSummary = "Pick a profile to view its settings.";
        }
        else
        {
            var r = AutoProfileRules[SelectedAutoProfileIndex];
            AutoProfileSummary = $"{r.DisplayName} · {r.SummaryLine} · {r.ProcessNamesCsv}";
        }
    }

    // ── Dropdown 3: thermal safety watchdog ────────────────────────────────
    public IReadOnlyList<string> WatchdogModeOptions { get; } = new[]
    {
        "Armed",
        "Off",
    };
    [ObservableProperty] private int _selectedWatchdogModeIndex;

    partial void OnSelectedWatchdogModeIndexChanged(int value)
    {
        if (_suppressProfileSync || IsLoading) return;
        ThermalWatchdogEnabled = value == 0;
    }

    // ── Dropdown 4: pump controllers / liquid coolers ──────────────────────
    /// <summary>v15.3.0: the cooler inventory collapsed into a dropdown - the selected item names the controller.</summary>
    public ObservableCollection<string> CoolerInventoryOptions { get; } = new();
    [ObservableProperty] private int _selectedCoolerIndex;
    [ObservableProperty] private bool _isCoolerDropdownOpen;
    [ObservableProperty] private string _selectedCoolerDetail = "";

    partial void OnSelectedCoolerIndexChanged(int value)
    {
        if (value < 0 || value >= CoolerInventory.Count) { SelectedCoolerDetail = ""; return; }
        var c = CoolerInventory[value];
        SelectedCoolerDetail = $"{c.Name} · {c.Support} · {c.Note}";
    }

    [RelayCommand]
    private void ToggleCoolerDropdown() => IsCoolerDropdownOpen = !IsCoolerDropdownOpen;

    private void RebuildCoolerDropdown()
    {
        CoolerInventoryOptions.Clear();
        foreach (var c in CoolerInventory)
            CoolerInventoryOptions.Add($"{c.Name}  ·  {c.Support}");
        if (CoolerInventoryOptions.Count == 0)
        {
            CoolerInventoryOptions.Add("No liquid cooler / pump controller found");
            SelectedCoolerIndex = 0;
            SelectedCoolerDetail = "Air cooling, or a pump without USB / tachometer";
        }
        else
        {
            SelectedCoolerIndex = Math.Clamp(SelectedCoolerIndex, 0, CoolerInventoryOptions.Count - 1);
            var c = CoolerInventory[SelectedCoolerIndex];
            SelectedCoolerDetail = $"{c.Name} · {c.Support} · {c.Note}";
        }
    }
}

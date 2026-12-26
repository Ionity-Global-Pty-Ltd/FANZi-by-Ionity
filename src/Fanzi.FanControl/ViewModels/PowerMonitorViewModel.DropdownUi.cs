using System.Runtime.Versioning;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v15.3.0: DogGuard-style dropdown layout for the Power tab. Every big card collapses to a one-line dropdown
/// header; expanding shows the controls. The verbose slide carousel and "kak" helper text are removed.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class PowerMonitorViewModel
{
    // Actual states
    [ObservableProperty] private bool _isPowerModesOpen;
    [ObservableProperty] private bool _isHibernationOpen;
    [ObservableProperty] private bool _isTimersOpen = true;   // most-used card: open by default
    [ObservableProperty] private bool _isStayAwakeOpen;
    [ObservableProperty] private bool _isComponentsOpen;
    [ObservableProperty] private bool _isStorageOpen;

    [RelayCommand] private void TogglePowerModes() => IsPowerModesOpen = !IsPowerModesOpen;
    [RelayCommand] private void ToggleHibernation() => IsHibernationOpen = !IsHibernationOpen;
    [RelayCommand] private void ToggleTimers() => IsTimersOpen = !IsTimersOpen;
    [RelayCommand] private void ToggleStayAwake() => IsStayAwakeOpen = !IsStayAwakeOpen;
    [RelayCommand] private void ToggleComponents() => IsComponentsOpen = !IsComponentsOpen;
    [RelayCommand] private void ToggleStorage() => IsStorageOpen = !IsStorageOpen;

    // Instant action dropdown (one dropdown instead of 4 buttons)
    public string[] InstantActionOptions { get; } = new[] { "Quick action...", "Sleep now", "Hibernate now", "Display off", "Lock PC" };
    [ObservableProperty] private int _selectedInstantActionIndex;

    partial void OnSelectedInstantActionIndexChanged(int value)
    {
        switch (value)
        {
            case 1: SleepNowCommand.Execute(null); break;
            case 2: HibernateNowCommand.Execute(null); break;
            case 3: DisplayOffNowCommand.Execute(null); break;
            case 4: LockPcNowCommand.Execute(null); break;
        }
        if (value != 0) Avalonia.Threading.Dispatcher.UIThread.Post(() => SelectedInstantActionIndex = 0);
    }

    // Hibernation mode dropdown (one dropdown instead of 3 buttons)
    public string[] HibernationOptions { get; } = new[] { "Enable full", "Enable compact (40%)", "Disable (free GBs)" };
    [ObservableProperty] private int _selectedHibernationIndex = -1;

    partial void OnSelectedHibernationIndexChanged(int value)
    {
        switch (value)
        {
            case 0: EnableHibernationCommand.Execute(null); break;
            case 1: EnableReducedHibernationCommand.Execute(null); break;
            case 2: DisableHibernationCommand.Execute(null); break;
        }
    }
}

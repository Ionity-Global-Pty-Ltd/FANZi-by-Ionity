using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Services;
using System;
using System.Diagnostics;
using System.IO;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v15: VRAM Guard settings (shown inside the Watchman card in Settings). The watchdog itself runs in
/// <see cref="Services.VramGuardService"/> driven by the GPU sample in TaskManagerViewModel.
/// </summary>
public partial class MainWindowViewModel
{
    [ObservableProperty] private bool _vramGuardEnabled = true;
    [ObservableProperty] private bool _vramGuardAutoHeal = true;

    public IRelayCommand OpenVramGuardLogCommand { get; private set; } = null!;

    private void InitializeVramGuard()
    {
        OpenVramGuardLogCommand = new RelayCommand(OpenVramGuardLog);
    }

    partial void OnVramGuardEnabledChanged(bool value)
    {
        if (_suppressProfileSync) return;
        _appSettings.VramGuardEnabled = value;
        TaskManagerVm.ConfigureVramGuard(value, VramGuardAutoHeal);
        AppLog.Info("VRAM Guard " + (value ? "ON" : "OFF"));
        _ = SaveSettingsAsync();
    }

    partial void OnVramGuardAutoHealChanged(bool value)
    {
        if (_suppressProfileSync) return;
        _appSettings.VramGuardAutoHeal = value;
        TaskManagerVm.ConfigureVramGuard(VramGuardEnabled, value);
        AppLog.Info("VRAM Guard auto-heal " + (value ? "ON" : "OFF"));
        _ = SaveSettingsAsync();
    }

    private void ApplyVramGuardSettings()
    {
        VramGuardEnabled = _appSettings.VramGuardEnabled;
        VramGuardAutoHeal = _appSettings.VramGuardAutoHeal;
        TaskManagerVm.ConfigureVramGuard(VramGuardEnabled, VramGuardAutoHeal);
    }

    private void OpenVramGuardLog()
    {
        try
        {
            string log = Path.Combine(DiagnosticsFolder.GpuDirectory, "vram_guard.log");
            if (File.Exists(log))
                Process.Start(new ProcessStartInfo(log) { UseShellExecute = true });
            else
                OpenFolder(DiagnosticsFolder.GpuDirectory);
        }
        catch (Exception ex) { AppLog.Warn("Could not open VRAM Guard log", ex); }
    }
}

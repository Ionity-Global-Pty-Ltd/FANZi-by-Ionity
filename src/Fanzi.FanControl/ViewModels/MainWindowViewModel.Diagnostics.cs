using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v15: dedicated local folder for every stat, log and metric (Settings -> Logs &amp; Diagnostics).
/// The folder is shared by the app log, telemetry snapshots, network usage history and GPU samples.
/// </summary>
public partial class MainWindowViewModel
{
    [ObservableProperty] private string _diagnosticsFolderPath = DiagnosticsFolder.Root;
    [ObservableProperty] private string _diagnosticsFolderStatus = "Using the default FANZi folder.";
    [ObservableProperty] private bool _diagnosticsFolderIsCustom;
    [ObservableProperty] private bool _networkUsageHistoryEnabled = true;
    [ObservableProperty] private bool _gpuUsageHistoryEnabled = true;
    [ObservableProperty] private int _diagnosticsRetentionIndex = 2;

    /// <summary>Days of per-minute network/GPU history to keep, per index in <see cref="DiagnosticsRetentionChoices"/>.</summary>
    public IReadOnlyList<string> DiagnosticsRetentionChoices { get; } = new[] { "Keep 7 days", "Keep 14 days", "Keep 30 days", "Keep 90 days", "Keep 365 days" };

    private static int RetentionDaysForIndex(int index) => index switch { 0 => 7, 1 => 14, 3 => 90, 4 => 365, _ => 30 };

    private static int RetentionIndexForDays(int days) => days switch { <= 7 => 0, <= 14 => 1, <= 30 => 2, <= 90 => 3, _ => 4 };

    partial void OnNetworkUsageHistoryEnabledChanged(bool value)
    {
        if (_suppressProfileSync) return;
        _appSettings.NetworkUsageHistoryEnabled = value;
        NetworkManagerVm.ConfigureUsageTracking(value, DiagnosticsFolder.RetentionDays);
        AppLog.Info("Network usage history recording " + (value ? "ON" : "OFF"));
        _ = SaveSettingsAsync();
    }

    partial void OnGpuUsageHistoryEnabledChanged(bool value)
    {
        if (_suppressProfileSync) return;
        _appSettings.GpuUsageHistoryEnabled = value;
        TaskManagerVm.ConfigureGpuTracking(value, DiagnosticsFolder.RetentionDays);
        AppLog.Info("GPU usage history recording " + (value ? "ON" : "OFF"));
        _ = SaveSettingsAsync();
    }

    partial void OnDiagnosticsRetentionIndexChanged(int value)
    {
        int days = RetentionDaysForIndex(value);
        DiagnosticsFolder.RetentionDays = days;
        if (_suppressProfileSync) return;
        _appSettings.DiagnosticsRetentionDays = days;
        _ = SaveSettingsAsync();
    }

    public IRelayCommand OpenDiagnosticsFolderCommand { get; private set; } = null!;
    public IRelayCommand OpenNetworkLogsFolderCommand { get; private set; } = null!;
    public IRelayCommand OpenGpuLogsFolderCommand { get; private set; } = null!;
    public IAsyncRelayCommand<object> ChangeDiagnosticsFolderCommand { get; private set; } = null!;
    public IAsyncRelayCommand ResetDiagnosticsFolderCommand { get; private set; } = null!;
    public IAsyncRelayCommand OpenDiagnosticsFolderPickerCommand { get; private set; } = null!;

    private void InitializeDiagnosticsFolder()
    {
        OpenDiagnosticsFolderCommand = new RelayCommand(() => OpenFolder(DiagnosticsFolder.Root));
        OpenNetworkLogsFolderCommand = new RelayCommand(() => OpenFolder(DiagnosticsFolder.NetworkDirectory));
        OpenGpuLogsFolderCommand = new RelayCommand(() => OpenFolder(DiagnosticsFolder.GpuDirectory));
        OpenDiagnosticsFolderPickerCommand = new AsyncRelayCommand(ChangeDiagnosticsFolderWithPickerAsync);
        ChangeDiagnosticsFolderCommand = new AsyncRelayCommand<object>(async anchor => await ChangeDiagnosticsFolderAsync(anchor as Control));
        ResetDiagnosticsFolderCommand = new AsyncRelayCommand(() => ApplyDiagnosticsFolderAsync(string.Empty));
    }

    /// <summary>Called once the saved settings have been loaded (and after every folder change).</summary>
    internal void ApplyDiagnosticsFolderSettings()
    {
        DiagnosticsFolder.Apply(_appSettings.DiagnosticsFolder);
        DiagnosticsFolder.RetentionDays = Math.Clamp(_appSettings.DiagnosticsRetentionDays, 1, 365);
        // Mirror the saved settings into the bound toggles (handlers save again only on real user changes).
        NetworkUsageHistoryEnabled = _appSettings.NetworkUsageHistoryEnabled;
        GpuUsageHistoryEnabled = _appSettings.GpuUsageHistoryEnabled;
        DiagnosticsRetentionIndex = RetentionIndexForDays(DiagnosticsFolder.RetentionDays);
        AssignDiagnosticsFolderState();
        DiagnosticsFolderStatus = DiagnosticsFolder.UsingFallback
            ? DiagnosticsFolder.FallbackReason
            : DiagnosticsFolder.IsCustom
                ? "Custom folder in use - every log, stat and metric is saved here."
                : "Using the default FANZi folder.";

        // v15: trackers follow the same folder and the on/off + retention settings.
        try
        {
            NetworkManagerVm.ConfigureUsageTracking(_appSettings.NetworkUsageHistoryEnabled, DiagnosticsFolder.RetentionDays);
            TaskManagerVm.ConfigureGpuTracking(_appSettings.GpuUsageHistoryEnabled, DiagnosticsFolder.RetentionDays);
            ApplyWatchmanSettings();
            ApplyVramGuardSettings();
        }
        catch (Exception ex) { AppLog.Warn("Applying tracker settings failed", ex); }
    }

    private void AssignDiagnosticsFolderState()
    {
        DiagnosticsFolderPath = DiagnosticsFolder.Root;
        DiagnosticsFolderIsCustom = DiagnosticsFolder.IsCustom;
    }

    private async Task ChangeDiagnosticsFolderWithPickerAsync()
    {
        // No control anchor available from a keyboard shortcut: the main window is a TopLevel itself.
        Control? anchor = null;
        try { anchor = Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d ? d.MainWindow : null; }
        catch { }
        await ChangeDiagnosticsFolderAsync(anchor);
    }

    private async Task ChangeDiagnosticsFolderAsync(Control? anchor)
    {
        try
        {
            var top = TopLevel.GetTopLevel(anchor)
                ?? (Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            if (top?.StorageProvider is not { } sp)
            {
                DiagnosticsFolderStatus = "The folder picker is not available right now - paste a path or press Open to browse the current folder.";
                return;
            }

            var picked = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Choose the FANZi stats, logs and metrics folder",
                AllowMultiple = false,
            });
            string? path = picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
            if (!string.IsNullOrWhiteSpace(path))
                await ApplyDiagnosticsFolderAsync(path);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Choosing the diagnostics folder failed", ex);
            DiagnosticsFolderStatus = "Could not open the folder picker: " + ex.Message;
        }
    }

    /// <summary>Points FANZi at <paramref name="chosen"/> (blank = default). Falls back safely when unwritable.</summary>
    internal async Task ApplyDiagnosticsFolderAsync(string? chosen)
    {
        string requested = chosen?.Trim() ?? string.Empty;
        DiagnosticsFolder.Apply(requested);
        bool fellBack = DiagnosticsFolder.UsingFallback;
        AssignDiagnosticsFolderState();

        if (fellBack)
        {
            // Keep the previous saved setting: the broken folder is not persisted.
            DiagnosticsFolderStatus = DiagnosticsFolder.FallbackReason;
            return;
        }

        _appSettings.DiagnosticsFolder = DiagnosticsFolder.IsCustom ? DiagnosticsFolder.Root : string.Empty;
        DiagnosticsFolderStatus = DiagnosticsFolder.IsCustom
            ? $"Saved - every log, stat and metric now goes to {DiagnosticsFolder.Root}"
            : "Back to the default FANZi folder.";
        AppLog.Info("Diagnostics folder set to " + DiagnosticsFolder.Root);
        await SaveSettingsAsync();
        RefreshLogs();
    }

    private void OpenFolder(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
        }
        catch (Exception ex) { AppLog.Warn("Could not open folder " + directory, ex); }
    }
}

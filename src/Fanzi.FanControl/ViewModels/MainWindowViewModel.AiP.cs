using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Services;
using Fanzi.FanControl.Services.Tools;
using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v15: AiP - Artificial Intelligence Protection by Ionity Global (Settings card).
/// One button runs the full protection pass with live progress (percent, current step, what it is doing),
/// lists every finding, applies only safe fixes and never deletes files.
/// </summary>
public partial class MainWindowViewModel
{
    private readonly AipProtectionService _aip = new();
    private CancellationTokenSource? _aipCts;
    private string? _aipLastReportPath;

    public ObservableCollection<string> AipLogEntries { get; } = new();
    public ObservableCollection<AipFindingVm> AipFindings { get; } = new();

    [ObservableProperty] private bool _isAipRunning;
    [ObservableProperty] private double _aipProgressPercent;
    [ObservableProperty] private string _aipProgressText = "0%";
    [ObservableProperty] private string _aipCurrentStep = "Idle - press 'Run AiP Protection & Fix' to start.";
    [ObservableProperty] private string _aipStatus = "AiP checks crashes, drivers, registry, live GPU / disk / network / memory holders and applies only safe fixes. It never deletes files.";
    [ObservableProperty] private string _aipVerdict = "";
    [ObservableProperty] private string _aipVerdictColor = "#38BDF8";
    [ObservableProperty] private string _aipSummaryText = "";
    [ObservableProperty] private bool _aipDeepScan = true;
    [ObservableProperty] private bool _aipVramHardening = true;
    [ObservableProperty] private bool _aipDiagnosticsOnly;
    [ObservableProperty] private bool _aipHasRun;
    [ObservableProperty] private bool _aipCanOpenReport;

    public IRelayCommand RunAipProtectionCommand { get; private set; } = null!;
    public IRelayCommand StopAipProtectionCommand { get; private set; } = null!;
    public IRelayCommand OpenAipReportCommand { get; private set; } = null!;
    public IRelayCommand OpenAipFolderCommand { get; private set; } = null!;

    private void InitializeAip()
    {
        RunAipProtectionCommand = new AsyncRelayCommand(RunAipProtectionAsync, () => !IsAipRunning);
        StopAipProtectionCommand = new RelayCommand(StopAipProtection, () => IsAipRunning);
        OpenAipReportCommand = new RelayCommand(OpenAipReport);
        OpenAipFolderCommand = new RelayCommand(OpenAipFolder);
    }

    partial void OnIsAipRunningChanged(bool value)
    {
        RunAipProtectionCommand?.NotifyCanExecuteChanged();
        StopAipProtectionCommand?.NotifyCanExecuteChanged();
    }

    partial void OnAipDeepScanChanged(bool value)
    {
        if (IsAipRunning) return;
        AipCurrentStep = value
            ? "Deep mode ON: AiP will also run DISM component-store repair and SFC /scannow (5-20 min)."
            : "Quick mode: DISM + SFC skipped. Crash, driver, registry and live checks still run (under a minute).";
    }

    private async Task RunAipProtectionAsync()
    {
        if (IsAipRunning) return;
        IsAipRunning = true;
        AipProgressPercent = 0;
        AipProgressText = "0%";
        AipFindings.Clear();
        AipLogEntries.Clear();
        AipVerdict = "";
        AipSummaryText = "";
        AipCanOpenReport = false;
        AipHasRun = false;
        AipCurrentStep = "Starting AiP...";
        AipStatus = AipDiagnosticsOnly
            ? "AiP diagnostics-only scan is running (read-only: crashes, drivers, DWM signature, live GPU/disk/network/memory holders). Nothing is changed."
            : AipDeepScan
                ? "AiP is running the full protection pass incl. DISM + SFC. This can take 5-20 minutes - progress is shown live below; you can Stop at any time."
                : "AiP quick protection pass is running...";

        _aip.DiagnosticsOnly = AipDiagnosticsOnly;
        _aip.DeepScan = AipDeepScan && !AipDiagnosticsOnly;
        _aip.VramHardening = AipVramHardening && !AipDiagnosticsOnly;
        _aipCts = new CancellationTokenSource();
        try
        {
            // Progress<T> is created on the UI thread, so every update is marshalled back to the UI safely.
            var progress = new Progress<AipProgressUpdate>(OnAipProgress);
            CancellationToken token = _aipCts.Token;
            AipReport report = await Task.Run(() => _aip.RunAsync(progress, token));
            ApplyAipReport(report);
        }
        catch (OperationCanceledException)
        {
            AipStatus = "AiP stopped by you - no further changes were made.";
            AipCurrentStep = "Stopped by user.";
        }
        catch (Exception ex)
        {
            AppLog.Warn("AiP protection run failed", ex);
            AipStatus = "AiP failed: " + ex.Message;
            AipCurrentStep = "Error.";
        }
        finally
        {
            IsAipRunning = false;
            _aipCts?.Dispose();
            _aipCts = null;
        }
    }

    private void OnAipProgress(AipProgressUpdate update)
    {
        AipProgressPercent = update.Percent;
        AipProgressText = update.Percent.ToString("F0", CultureInfo.InvariantCulture) + "%";
        AipCurrentStep = $"{update.StepTitle} - {update.Message}";
        if (!string.IsNullOrWhiteSpace(update.LogLine))
        {
            AipLogEntries.Add($"[{DateTime.Now:HH:mm:ss}] {update.LogLine}");
            while (AipLogEntries.Count > 400) AipLogEntries.RemoveAt(0);
        }
        AipStatus = update.Message;
    }

    private void ApplyAipReport(AipReport report)
    {
        AipHasRun = true;
        AipVerdict = report.Verdict;
        AipVerdictColor = report.VerdictColor;
        AipSummaryText = report.SummaryText;
        AipProgressPercent = 100;
        AipProgressText = "100%";
        AipCurrentStep = "Done - " + report.SummaryText;
        AipFindings.Clear();
        foreach (AipFinding finding in report.Findings)
            AipFindings.Add(new AipFindingVm(finding));
        _aipLastReportPath = report.ReportFilePath;
        AipCanOpenReport = !string.IsNullOrWhiteSpace(report.ReportFilePath);
        AipStatus = report.SummaryText + (AipCanOpenReport ? "  ·  report saved: " + report.ReportFilePath : "");
        AppLog.Info("AiP finished: " + report.SummaryText);
    }

    private void StopAipProtection()
    {
        try { _aipCts?.Cancel(); } catch { }
    }

    private void OpenAipReport()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_aipLastReportPath) && File.Exists(_aipLastReportPath))
                Process.Start(new ProcessStartInfo(_aipLastReportPath) { UseShellExecute = true });
            else
                OpenAipFolder();
        }
        catch (Exception ex) { AppLog.Warn("Could not open AiP report", ex); }
    }

    private void OpenAipFolder()
    {
        try
        {
            string dir = Path.Combine(DiagnosticsFolder.MetricsDirectory, "aip");
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex) { AppLog.Warn("Could not open AiP folder", ex); }
    }

    private void DisposeAip()
    {
        try { _aipCts?.Cancel(); } catch { }
        try { _aipCts?.Dispose(); } catch { }
        _aipCts = null;
    }
}

/// <summary>One finding row shown in the AiP card.</summary>
public sealed class AipFindingVm
{
    public AipFindingVm(AipFinding finding)
    {
        Area = finding.Area;
        SeverityText = finding.SeverityText;
        ColorHex = finding.ColorHex;
        Title = finding.Title;
        Detail = finding.Detail;
        Recommendation = finding.Recommendation;
        FixSummary = finding.FixSummary ?? string.Empty;
        HasFix = finding.Fixed && !string.IsNullOrWhiteSpace(finding.FixSummary);
        IsFixed = finding.Fixed;
    }

    public string Area { get; }
    public string SeverityText { get; }
    public string ColorHex { get; }
    public string Title { get; }
    public string Detail { get; }
    public string Recommendation { get; }
    public string FixSummary { get; }
    public bool HasFix { get; }
    public bool IsFixed { get; }
    public string FixLine => HasFix ? "FIXED: " + FixSummary : string.Empty;
}

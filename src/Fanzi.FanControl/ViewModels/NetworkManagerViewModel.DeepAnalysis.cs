using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Services;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v15.0.6: In-depth 30-second network analysis with an editable report.
/// The service samples throughput every 2 s, probes latency/DNS, inventories adapters/connections/listening ports and
/// builds a Markdown report saved to the diagnostics folder. The report is shown in an editable text box; "Save
/// edits to report" writes the user's changes back to the same file.
/// </summary>
public sealed partial class NetworkManagerViewModel
{
    public const int DeepAnalysisSeconds = DeepNetworkAnalysisService.DurationSeconds;
    private readonly DeepNetworkAnalysisService _deepAnalysis = new();

    [ObservableProperty] private bool _isDeepAnalysisRunning;
    [ObservableProperty] private double _deepAnalysisProgress;
    [ObservableProperty] private int _deepAnalysisSecondsLeft;
    [ObservableProperty] private string _deepAnalysisStatus =
        "Deep Network Analysis ready — 30 seconds: live throughput, latency/jitter/loss, DNS timing, adapters, connections & listening ports, findings + recommendations, and an editable report saved to the diagnostics folder.";
    [ObservableProperty] private string _deepAnalysisStep = "";
    [ObservableProperty] private string _deepAnalysisReportText = "";
    [ObservableProperty] private string _deepAnalysisReportPath = "";
    [ObservableProperty] private string _deepAnalysisSavedStatus = "";
    [ObservableProperty] private bool _hasDeepAnalysisReport;

    public string DeepAnalysisButtonText => IsDeepAnalysisRunning
        ? $"ANALYSING… {DeepAnalysisSecondsLeft}s"
        : "▶ RUN 30s DEEP ANALYSIS";

    partial void OnIsDeepAnalysisRunningChanged(bool value) => OnPropertyChanged(nameof(DeepAnalysisButtonText));
    partial void OnDeepAnalysisSecondsLeftChanged(int value) => OnPropertyChanged(nameof(DeepAnalysisButtonText));

    [RelayCommand]
    private async Task RunDeepAnalysisAsync()
    {
        if (IsDeepAnalysisRunning) return;
        IsDeepAnalysisRunning = true;
        DeepAnalysisProgress = 0;
        DeepAnalysisSecondsLeft = DeepAnalysisSeconds;
        DeepAnalysisStep = "Starting…";
        DeepAnalysisSavedStatus = "";
        DeepAnalysisStatus = "Running in-depth network analysis for 30 seconds — keep using the network normally so the report reflects real traffic.";
        AppLog.Info("Deep network analysis started (30 s)");

        var progress = new Progress<DeepNetworkProgress>(p =>
        {
            DeepAnalysisProgress = Math.Clamp(p.Percent, 0, 100);
            DeepAnalysisSecondsLeft = Math.Max(0, p.SecondsLeft);
            DeepAnalysisStep = p.Step;
        });

        try
        {
            var extras = BuildDeepAnalysisExtras();
            var result = await _deepAnalysis.RunAsync(progress, _cts.Token, extras).ConfigureAwait(true);
            DeepAnalysisProgress = 100;
            DeepAnalysisReportText = result.Markdown;
            DeepAnalysisReportPath = result.ReportPath;
            HasDeepAnalysisReport = true;
            DeepAnalysisSavedStatus = string.IsNullOrEmpty(result.ReportPath)
                ? "Report ready — but the diagnostics folder was not writable; copy or save from this box."
                : $"Report saved: {result.ReportPath} — edit below and press Save edits to report.";
            int warn = result.Findings.Count(f => f.Severity is "WARN" or "CRITICAL");
            DeepAnalysisStatus = $"Analysis complete ({result.Duration.TotalSeconds:F0} s): {result.Findings.Count} finding(s), {warn} needing attention · avg ↓ {DeepNetworkAnalysisService.FormatBps(result.AvgDownBps)} ↑ {DeepNetworkAnalysisService.FormatBps(result.AvgUpBps)} · peak ↓ {DeepNetworkAnalysisService.FormatBps(result.PeakDownBps)} ↑ {DeepNetworkAnalysisService.FormatBps(result.PeakUpBps)}.";
            DeepAnalysisStep = result.Findings.Count > 0
                ? string.Join(" · ", result.Findings.Where(f => f.Severity is "WARN" or "CRITICAL").Take(3).Select(f => f.Title))
                : "";
            AppLog.Info("Deep network analysis: " + DeepAnalysisStatus);
        }
        catch (OperationCanceledException)
        {
            DeepAnalysisStatus = "Deep network analysis stopped.";
            DeepAnalysisStep = "";
        }
        catch (Exception ex)
        {
            DeepAnalysisStatus = "Deep network analysis failed: " + ex.Message;
            AppLog.Warn("Deep network analysis failed", ex);
        }
        finally
        {
            IsDeepAnalysisRunning = false;
            DeepAnalysisSecondsLeft = 0;
        }
    }

    /// <summary>Live app / endpoint / QoS context captured at the start of the 30 s run and appended to the report.</summary>
    private IReadOnlyList<string> BuildDeepAnalysisExtras()
    {
        var sb = new StringBuilder();
        sb.AppendLine("## Live apps, endpoints & rules (captured at analysis start)");
        sb.AppendLine();
        string down = TotalDownloadRate;
        string up = TotalUploadRate;
        sb.AppendLine($"- **Live rates at start:** ↓ {down} · ↑ {up}");
        sb.AppendLine($"- **Top network app (last 60 min):** {TopNetworkProcess} · {TopNetworkProcessDetail}");
        sb.AppendLine($"- **ETW per-process tracker:** {UsageStatus}");
        var top = TopEndpoints.Take(10).ToList();
        if (top.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### Top endpoints (what → where, last 60 min)");
            sb.AppendLine();
            sb.AppendLine("| # | App | Where (host / IP:port / service) | Protocol | Bytes | Seen |");
            sb.AppendLine("|---|---|---|---|---|---|");
            foreach (var e in top)
                sb.AppendLine($"| {e.RankText} | {e.WhatText} | {e.WhereText} | {e.ProtocolText} | {e.BytesText} | {e.WhenText} |");
        }
        var limiting = ActiveLimits.ToList();
        if (limiting.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### Active QoS limits & firewall blocks");
            sb.AppendLine();
            foreach (var r in limiting.Take(20))
                sb.AppendLine($"- {r.PolicyName} · {r.Kind}: {r.AppExe} · {r.LimitDisplay}");
        }
        else
        {
            sb.AppendLine();
            sb.AppendLine("- **Active QoS limits / firewall blocks:** none");
        }
        var groups = ProcessGroups.Where(g => g.DownloadLimitKbps > 0 || g.UploadLimitKbps > 0).Take(10).ToList();
        if (groups.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### App group bandwidth profiles");
            sb.AppendLine();
            foreach (var g in groups)
                sb.AppendLine($"- {g.Name}: {g.ProcessList} · ↓ {g.DownloadLimitKbps} kbps · ↑ {g.UploadLimitKbps} kbps");
        }
        return new[] { sb.ToString() };
    }

    [RelayCommand]
    private void SaveDeepReport()
    {
        if (!HasDeepAnalysisReport)
        {
            DeepAnalysisSavedStatus = "Run the 30 s analysis first — there is no report to save yet.";
            return;
        }
        try
        {
            string path = DeepAnalysisReportPath;
            if (string.IsNullOrWhiteSpace(path))
            {
                string dir = Path.Combine(DiagnosticsFolder.NetworkDirectory, "deep");
                Directory.CreateDirectory(dir);
                path = Path.Combine(dir, $"network-analysis-edited-{DateTime.Now:yyyyMMdd-HHmmss}.md");
                DeepAnalysisReportPath = path;
            }
            File.WriteAllText(path, DeepAnalysisReportText ?? string.Empty, new UTF8Encoding(false));
            DeepAnalysisSavedStatus = $"✓ Edits saved at {DateTime.Now:HH:mm:ss} · {path}";
            DeepAnalysisStatus = "Edited report saved.";
            AppLog.Info("Deep network analysis report edits saved: " + path);
        }
        catch (Exception ex)
        {
            DeepAnalysisSavedStatus = "Could not save edits: " + ex.Message;
            AppLog.Warn("Deep network analysis: saving edits failed", ex);
        }
    }

    [RelayCommand]
    private void OpenDeepReportFolder()
    {
        try
        {
            string dir = string.IsNullOrWhiteSpace(DeepAnalysisReportPath)
                ? Path.Combine(DiagnosticsFolder.NetworkDirectory, "deep")
                : Path.GetDirectoryName(DeepAnalysisReportPath) ?? DiagnosticsFolder.NetworkDirectory;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex) { AppLog.Warn("Could not open deep analysis report folder", ex); }
    }
}

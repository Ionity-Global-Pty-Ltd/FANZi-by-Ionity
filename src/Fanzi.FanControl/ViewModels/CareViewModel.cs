using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Controls;
using Fanzi.FanControl.Services;
using Fanzi.FanControl.Services.Tools;

namespace Fanzi.FanControl.ViewModels;

public sealed partial class DuplicateFileVm : ObservableObject
{
    public DuplicateFileVm(string path, long sizeBytes, bool isKeep)
    {
        Path = path;
        IsKeep = isKeep;
        Name = System.IO.Path.GetFileName(path);
        Folder = System.IO.Path.GetDirectoryName(path) ?? "";
        SizeText = DuplicateFinderService.Format(sizeBytes);
        _isSelected = !isKeep;
    }
    public string Path { get; }
    public string Name { get; }
    public string Folder { get; }
    public string SizeText { get; }
    public bool IsKeep { get; }
    public string RoleLabel => IsKeep ? "KEEP (first copy)" : "duplicate";
    [ObservableProperty] private bool _isSelected;
}

public sealed partial class DuplicateFileGroupVm : ObservableObject
{
    public DuplicateFileGroupVm(DuplicateFileGroup group)
    {
        Index = group.Index;
        Hash = group.Hash;
        SizeBytes = group.SizeBytes;
        Title = $"Group #{group.Index} · {group.Files.Count} identical files · {DuplicateFinderService.Format(group.SizeBytes)} each · {DuplicateFinderService.Format((group.Files.Count - 1) * group.SizeBytes)} reclaimable";
        Files = new ObservableCollection<DuplicateFileVm>(group.Files.Select((f, i) => new DuplicateFileVm(f, group.SizeBytes, i == 0)));
    }
    public int Index { get; }
    public string Hash { get; }
    public long SizeBytes { get; }
    public string Title { get; }
    public ObservableCollection<DuplicateFileVm> Files { get; }
    public IEnumerable<string> SelectedPaths => Files.Where(f => !f.IsKeep && f.IsSelected).Select(f => f.Path);
}

/// <summary>v15.0.8: one statistics bar on the Care analytics dashboard (label, value, detail, bar %, colour).</summary>
public sealed record CareStatBarVm(string Label, string ValueText, string Detail, double BarPercent, string Color);

/// <summary>
/// v15.0.8: Duplicates &amp; Security tab - Duplicate File Cleaner (chosen folder only), Antivirus Basic + Spyware/Malware
/// definitions check, NetGuard (Windows Firewall basic), and Utilities (Snipping Tool, Calculator, Clipboard Fixer,
/// native IONITY Format Master launcher).
/// </summary>
public sealed partial class CareViewModel : ObservableObject
{
    private readonly SecurityGuardService _security = new();
    private CancellationTokenSource? _duplicateCts;
    private DuplicateScanResult? _lastDuplicateResult;
    private SecurityScanResult? _lastSecurityResult;
    private (bool Success, bool DomainOn, bool PrivateOn, bool PublicOn, string Summary) _lastFirewallState;
    private readonly List<ChartPoint> _securityScoreHistory = new();
    private readonly List<ChartPoint> _reclaimHistory = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnalyticsSection), nameof(IsDuplicatesSection), nameof(IsSecuritySection), nameof(IsNetGuardSection), nameof(IsUtilitiesSection))]
    private int _careSectionIndex;

    // 0 = Analytics dashboard (graphs, dials, statistics), 1 = Duplicate Files, 2 = Antivirus & Spyware, 3 = NetGuard, 4 = Utilities
    public bool IsAnalyticsSection => CareSectionIndex == 0;
    public bool IsDuplicatesSection => CareSectionIndex == 1;
    public bool IsSecuritySection => CareSectionIndex == 2;
    public bool IsNetGuardSection => CareSectionIndex == 3;
    public bool IsUtilitiesSection => CareSectionIndex == 4;

    public IRelayCommand<string> SelectCareSectionCommand { get; }
    public IRelayCommand MainActionCommand => CareSectionIndex switch
    {
        0 => RefreshCareAnalyticsCommand,
        1 => ScanDuplicatesCommand,
        2 => RunSecurityScanCommand,
        3 => RefreshNetGuardCommand,
        _ => ResetClipboardCommand,
    };
    public string MainActionLabel => CareSectionIndex switch
    {
        0 => "REFRESH ANALYTICS",
        1 => "SCAN DUPLICATES",
        2 => "RUN SECURITY SCAN",
        3 => "SCAN NETGUARD",
        _ => "RESET CLIPBOARD",
    };
    public Action? OpenFormatMasterRequested { get; set; }
    public Action<string>? SaveDuplicateFolderRequested { get; set; }

    /// <summary>v15.0.8: the live Network view model (set by MainWindowViewModel) so the Care analytics dashboard shows real network graphs and statistics.</summary>
    [ObservableProperty] private NetworkManagerViewModel? _networkVm;

    // Care analytics: statistics bars + scan history charts + score dial texts.
    public ObservableCollection<CareStatBarVm> CareStatBars { get; } = new();
    [ObservableProperty] private bool _hasCareStatBars;
    [ObservableProperty] private string _careMetricSecurityScore = "—";
    [ObservableProperty] private IReadOnlyList<ChartSeries>? _securityHistorySeries;
    [ObservableProperty] private DateTime? _securityHistoryStartUtc;
    [ObservableProperty] private DateTime? _securityHistoryEndUtc;
    [ObservableProperty] private string _securityHistoryText = "No security scans yet — run RUN SECURITY SCAN to build the score trend.";
    [ObservableProperty] private IReadOnlyList<ChartSeries>? _reclaimHistorySeries;
    [ObservableProperty] private DateTime? _reclaimHistoryStartUtc;
    [ObservableProperty] private DateTime? _reclaimHistoryEndUtc;
    [ObservableProperty] private string _reclaimHistoryText = "No duplicate scans yet — run SCAN DUPLICATES to build the reclaimable-space trend.";

    [RelayCommand]
    private void RefreshCareAnalytics()
    {
        RefreshNetGuard();
        _ = RefreshSecurityDefinitionsAsync();
        RebuildCareStatBars();
        UpdateCareHeadline();
    }

    // ══════════════════ CARE ANALYTICS / METRICS / DIALS ══════════════════
    [ObservableProperty] private string _careMetricDuplicates = "—";
    [ObservableProperty] private string _careMetricDuplicatesDetail = "Run SCAN DUPLICATES on a chosen folder";
    [ObservableProperty] private double _careMetricDuplicatesBar;
    [ObservableProperty] private string _careMetricReclaim = "0 B";
    [ObservableProperty] private string _careMetricReclaimDetail = "Reclaimable duplicate space";
    [ObservableProperty] private double _careMetricReclaimBar;
    [ObservableProperty] private string _careMetricSecurity = "—";
    [ObservableProperty] private string _careMetricSecurityDetail = "Run RUN SECURITY SCAN";
    [ObservableProperty] private double _careMetricSecurityBar;
    [ObservableProperty] private string _careMetricFirewall = "—";
    [ObservableProperty] private string _careMetricFirewallDetail = "Open NetGuard Firewall";
    [ObservableProperty] private double _careMetricFirewallBar;
    [ObservableProperty] private string _careAnalyticsHeadline = "CARE ANALYTICS — no scan yet";

    private void RefreshDuplicateMetricsFromGroups()
    {
        int groups = DuplicateFileGroups.Count;
        int extras = DuplicateFileGroups.Sum(g => Math.Max(0, g.Files.Count - 1));
        long reclaim = DuplicateFileGroups.Sum(g => Math.Max(0, g.Files.Count - 1) * g.SizeBytes);
        CareMetricDuplicates = $"{groups} group(s)";
        CareMetricDuplicatesDetail = $"{extras} extra copy(ies) · path + SHA-256 identical";
        CareMetricDuplicatesBar = Math.Clamp(groups * 2.0, 0, 100);
        CareMetricReclaim = DuplicateFinderService.Format(reclaim);
        CareMetricReclaimDetail = reclaim == 0 ? "Nothing left to reclaim" : "Quarantine or delete duplicates to reclaim";
        CareMetricReclaimBar = Math.Clamp(reclaim / (5.0 * 1024 * 1024 * 1024) * 100.0, 0, 100);

        // Reclaimable-space trend: one point per scan / cleanup, in MB.
        var now = DateTime.UtcNow;
        _reclaimHistory.Add(new ChartPoint(now, reclaim / 1048576.0));
        if (_reclaimHistory.Count > 60) _reclaimHistory.RemoveAt(0);
        ReclaimHistorySeries = new[]
        {
            new ChartSeries("Reclaimable MB", "#34D399", _reclaimHistory.ToList()),
        };
        var reclaimStart = _reclaimHistory[0].TimeUtc;
        var reclaimEnd = _reclaimHistory[^1].TimeUtc;
        ReclaimHistoryStartUtc = reclaimStart;
        ReclaimHistoryEndUtc = reclaimEnd > reclaimStart ? reclaimEnd : reclaimStart.AddMinutes(1);
        ReclaimHistoryText = $"{_reclaimHistory.Count} scan/cleanup point(s) · now {DuplicateFinderService.Format(reclaim)} reclaimable · {groups} group(s), {extras} extra copy(ies)";

        RebuildCareStatBars();
        UpdateCareHeadline();
    }

    private void RebuildCareStatBars()
    {
        var bars = new List<CareStatBarVm>();

        // Duplicates
        if (_lastDuplicateResult is { } dup)
        {
            bars.Add(new CareStatBarVm("Duplicate groups", dup.Groups.Count.ToString(), $"{dup.FilesScanned} files scanned · size + SHA-256 verified", Math.Clamp(dup.Groups.Count * 2.0, 0, 100), "#FBBF24"));
            bars.Add(new CareStatBarVm("Extra copies", dup.DuplicateFiles.ToString(), $"reclaimable {DuplicateFinderService.Format(dup.WastedBytes)}", Math.Clamp(dup.FilesScanned > 0 ? dup.DuplicateFiles * 100.0 / dup.FilesScanned * 4.0 : 0, 0, 100), "#34D399"));
            bars.Add(new CareStatBarVm("Reclaimable space", DuplicateFinderService.Format(dup.WastedBytes), $"scan took {dup.Duration.TotalSeconds:F1} s · folder {System.IO.Path.GetFileName(dup.Folder)}", Math.Clamp(dup.WastedBytes / (5.0 * 1024 * 1024 * 1024) * 100.0, 0, 100), "#38BDF8"));
        }
        else
        {
            bars.Add(new CareStatBarVm("Duplicate groups", "—", "Run SCAN DUPLICATES on a chosen folder", 0, "#FBBF24"));
        }

        // Security
        if (_lastSecurityResult is { } sec)
        {
            int crit = sec.Findings.Count(f => f.Severity == "CRITICAL");
            int warn = sec.Findings.Count(f => f.Severity == "WARN");
            int info = sec.Findings.Count(f => f.Severity == "INFO");
            double score = Math.Clamp(100 - crit * 25 - warn * 8 - info * 2, 0, 100);
            bars.Add(new CareStatBarVm("Security score", $"{score:F0}/100", $"critical {crit} · warning {warn} · info {info}", score, score >= 85 ? "#34D399" : score >= 60 ? "#FBBF24" : "#F87171"));
            bars.Add(new CareStatBarVm("Files scanned", sec.FilesScanned.ToString(), $"processes {sec.ProcessesChecked} · startup {sec.StartupEntriesChecked} · DNS {sec.DnsEntriesChecked}", Math.Clamp(sec.FilesScanned / 40.0, 0, 100), "#A78BFA"));
            bars.Add(new CareStatBarVm("Definitions", sec.DefinitionDomains.ToString("N0"), $"domains · {sec.DefinitionProcesses} process names · {sec.DefinitionsSource}", 100, "#F472B6"));
        }
        else
        {
            bars.Add(new CareStatBarVm("Security score", "—", $"definitions ready: {_security.DomainCount} domain(s) / {_security.ProcessCount} name(s) — run RUN SECURITY SCAN", 0, "#F472B6"));
        }

        // NetGuard firewall
        if (_lastFirewallState.Success)
        {
            int on = (_lastFirewallState.DomainOn ? 1 : 0) + (_lastFirewallState.PrivateOn ? 1 : 0) + (_lastFirewallState.PublicOn ? 1 : 0);
            bars.Add(new CareStatBarVm("Firewall profiles ON", $"{on}/3", $"Domain {(_lastFirewallState.DomainOn ? "ON" : "OFF")} · Private {(_lastFirewallState.PrivateOn ? "ON" : "OFF")} · Public {(_lastFirewallState.PublicOn ? "ON" : "OFF")}", on * 100.0 / 3.0, on == 3 ? "#34D399" : on == 0 ? "#F87171" : "#FBBF24"));
            bars.Add(new CareStatBarVm("Live TCP connections", NetGuardConnections.Count.ToString(), $"{NetGuardConnections.Count(c => !c.IsLoopback)} external · {NetGuardConnections.Count(c => c.IsLoopback)} loopback", Math.Clamp(NetGuardConnections.Count * 4.0, 0, 100), "#38BDF8"));
        }
        else
        {
            bars.Add(new CareStatBarVm("Firewall profiles ON", "—", "Open NetGuard Firewall or press REFRESH ANALYTICS", 0, "#38BDF8"));
        }

        CareStatBars.Clear();
        foreach (var b in bars) CareStatBars.Add(b);
        HasCareStatBars = CareStatBars.Count > 0;
    }

    private void UpdateCareHeadline() =>
        CareAnalyticsHeadline = $"CARE ANALYTICS · Duplicates {CareMetricDuplicates} ({CareMetricReclaim} reclaimable) · Security {CareMetricSecurity} · Firewall {CareMetricFirewall} · {NetGuardConnections.Count} live connection(s)";

    public CareViewModel()
    {
        SelectCareSectionCommand = new RelayCommand<string>(s =>
        {
            CareSectionIndex = int.TryParse(s, out int i) ? Math.Clamp(i, 0, 4) : 0;
            OnPropertyChanged(nameof(MainActionCommand));
            OnPropertyChanged(nameof(MainActionLabel));
            if (CareSectionIndex == 3 || CareSectionIndex == 0) RefreshNetGuard();
            if (CareSectionIndex == 2 || CareSectionIndex == 0) _ = RefreshSecurityDefinitionsAsync();
        });
        DuplicateFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        NetGuardAppName = "chrome.exe";
        NetGuardStatus = "NetGuard ready — press Refresh to read Windows Firewall state and active connections.";
        FirewallStatusText = "Press Refresh to read Windows Firewall.";
        SecurityStatus = "Antivirus Basic ready — definitions load automatically; press RUN SECURITY SCAN.";
        SecurityDefinitionsSummary = "Definitions: loading…";
        UtilitiesStatus = "Snipping Tool, Calculator, Clipboard Fixer and IONITY Format Master are ready.";
        RebuildCareStatBars();
        _ = RefreshSecurityDefinitionsAsync();
    }

    // ══════════════════ DUPLICATES ══════════════════

    [ObservableProperty] private string _duplicateFolder = "";
    [ObservableProperty] private bool _duplicateIncludeSubfolders = true;
    [ObservableProperty] private double _duplicateMinSizeKb = 64;
    [ObservableProperty] private bool _isDuplicateScanning;
    [ObservableProperty] private string _duplicateStatus = "SETUP: choose a folder (your chosen folder ONLY — optionally its subfolders), set the minimum file size and press SCAN DUPLICATES.";
    [ObservableProperty] private string _duplicateSummary = "No scan yet.";
    [ObservableProperty] private bool _hasDuplicateFileGroups;
    [ObservableProperty] private bool _isDuplicateDeleteArmed;
    [ObservableProperty] private string _duplicateSelectionText = "0 duplicate file(s) selected · 0 B selected";
    public ObservableCollection<DuplicateFileGroupVm> DuplicateFileGroups { get; } = new();

    [RelayCommand]
    private async Task PickDuplicateFolderAsync(Control? anchor)
    {
        try
        {
            if (TopLevel.GetTopLevel(anchor) is not { StorageProvider: { } sp }) return;
            var picked = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose the folder to scan for duplicates (only this folder)", AllowMultiple = false });
            string? p = picked.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(p))
            {
                DuplicateFolder = p;
                DuplicateStatus = $"Folder chosen: {p} — only this folder{(DuplicateIncludeSubfolders ? " and its subfolders" : "")} will be scanned.";
            }
        }
        catch (Exception ex) { DuplicateStatus = "Folder picker failed: " + ex.Message; }
    }

    [RelayCommand]
    private void UseDownloadsFolder() => DuplicateFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    partial void OnDuplicateFolderChanged(string value)
    {
        DuplicateStatus = string.IsNullOrWhiteSpace(value)
            ? "SETUP: choose a folder first."
            : $"Folder set: {value} - only this folder{(DuplicateIncludeSubfolders ? " (with subfolders)" : "")} will be scanned.";
        if (!string.IsNullOrWhiteSpace(value)) SaveDuplicateFolderRequested?.Invoke(value);
    }

    [RelayCommand]
    private async Task ScanDuplicatesAsync()
    {
        if (IsDuplicateScanning) return;
        string folder = (DuplicateFolder ?? "").Trim();
        if (folder.Length == 0 || !Directory.Exists(folder))
        {
            DuplicateStatus = "SETUP: choose an existing folder first (Browse… or Use Downloads).";
            return;
        }
        IsDuplicateScanning = true;
        IsDuplicateDeleteArmed = false;
        DuplicateFileGroups.Clear();
        HasDuplicateFileGroups = false;
        DuplicateSummary = "Scanning…";
        DuplicateStatus = $"Scanning ONLY {folder}{(DuplicateIncludeSubfolders ? " (including subfolders)" : "")}…";
        _duplicateCts?.Cancel(); _duplicateCts?.Dispose();
        var cts = _duplicateCts = new CancellationTokenSource();
        try
        {
            long minBytes = (long)Math.Max(0, DuplicateMinSizeKb) * 1024;
            var progress = new Progress<DuplicateScanProgress>(p => DuplicateStatus = p.Status);
            var result = await DuplicateFinderService.ScanAsync(folder, DuplicateIncludeSubfolders, minBytes, progress, cts.Token);
            _lastDuplicateResult = result;
            foreach (var g in result.Groups) DuplicateFileGroups.Add(new DuplicateFileGroupVm(g));
            HasDuplicateFileGroups = DuplicateFileGroups.Count > 0;
            DuplicateSummary = $"{result.FilesScanned} files scanned · {result.Groups.Count} duplicate group(s) · {result.DuplicateFiles} extra copy(ies) · {DuplicateFinderService.Format(result.WastedBytes)} reclaimable · {result.Duration.TotalSeconds:F1} s";
            DuplicateStatus = DuplicateFileGroups.Count == 0
                ? "No duplicate files found in the chosen folder."
                : "Duplicates found — first copy of each group is kept; tick/untick files below, then Quarantine selected (reversible) or Delete permanently.";
            DuplicateSelectionText = $"0 duplicate file(s) selected · {DuplicateFinderService.Format(0)} selected";
            RefreshDuplicateMetricsFromGroups();
            AppLog.Info("Duplicate scan: " + DuplicateSummary + " · folder " + folder);
        }
        catch (OperationCanceledException) { DuplicateStatus = "Scan cancelled."; }
        catch (Exception ex) { DuplicateStatus = "Scan failed: " + ex.Message; AppLog.Warn("Duplicate scan failed", ex); }
        finally { IsDuplicateScanning = false; }
    }

    [RelayCommand]
    private void RefreshDuplicateSelection()
    {
        var paths = DuplicateFileGroups.SelectMany(g => g.SelectedPaths).ToList();
        long bytes = 0;
        foreach (var g in DuplicateFileGroups)
            bytes += g.SelectedPaths.Count() * g.SizeBytes;
        DuplicateSelectionText = $"{paths.Count} duplicate file(s) selected · {DuplicateFinderService.Format(bytes)} selected";
    }

    [RelayCommand]
    private void QuarantineSelectedDuplicates()
    {
        var paths = DuplicateFileGroups.SelectMany(g => g.SelectedPaths).ToList();
        if (paths.Count == 0) { DuplicateStatus = "Nothing selected — tick duplicate files first."; return; }
        _ = QuarantineSelectedAsync(paths);
    }

    private async Task QuarantineSelectedAsync(List<string> paths)
    {
        IsDuplicateDeleteArmed = false;
        DuplicateStatus = $"Moving {paths.Count} duplicate(s) to quarantine…";
        try
        {
            var r = await DuplicateFinderService.MoveToQuarantineAsync(paths, (_duplicateCts?.Token ?? CancellationToken.None));
            DuplicateStatus = r.Message + " (reversible: move them back from the quarantine folder).";
            AppLog.Info("Duplicates quarantined: " + r.Message);
            var selected = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var g in DuplicateFileGroups.ToList())
            {
                foreach (var f in g.Files.Where(f => selected.Contains(f.Path)).ToList()) g.Files.Remove(f);
                if (g.Files.Count <= 1) DuplicateFileGroups.Remove(g);
            }
            HasDuplicateFileGroups = DuplicateFileGroups.Count > 0;
            RefreshDuplicateSelection();
            RefreshDuplicateMetricsFromGroups();
        }
        catch (Exception ex) { DuplicateStatus = "Quarantine failed: " + ex.Message; }
    }

    [RelayCommand]
    private void ArmDeleteSelectedDuplicates()
    {
        int n = DuplicateFileGroups.SelectMany(g => g.SelectedPaths).Count();
        if (n == 0) { DuplicateStatus = "Nothing selected — tick duplicate files first."; return; }
        IsDuplicateDeleteArmed = true;
        DuplicateStatus = $"Confirm: {n} duplicate file(s) will be PERMANENTLY deleted (cannot be undone). Press Confirm permanent delete or Cancel.";
    }

    [RelayCommand]
    private void CancelDeleteSelectedDuplicates()
    {
        IsDuplicateDeleteArmed = false;
        DuplicateStatus = "Permanent delete cancelled — nothing was deleted.";
    }

    [RelayCommand]
    private async Task ConfirmDeleteSelectedDuplicatesAsync()
    {
        if (!IsDuplicateDeleteArmed) return;
        IsDuplicateDeleteArmed = false;
        var paths = DuplicateFileGroups.SelectMany(g => g.SelectedPaths).ToList();
        if (paths.Count == 0) { DuplicateStatus = "Nothing selected."; return; }
        await Task.Run(() =>
        {
            var (deleted, failed, freed, msg) = DuplicateFinderService.DeletePermanently(paths, (_duplicateCts?.Token ?? CancellationToken.None));
            DuplicateStatus = msg;
            AppLog.Info("Duplicates permanently deleted: " + msg);
        });
        var selected = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var g in DuplicateFileGroups.ToList())
        {
            foreach (var f in g.Files.Where(f => selected.Contains(f.Path)).ToList()) g.Files.Remove(f);
            if (g.Files.Count <= 1) DuplicateFileGroups.Remove(g);
        }
        HasDuplicateFileGroups = DuplicateFileGroups.Count > 0;
        RefreshDuplicateSelection();
        RefreshDuplicateMetricsFromGroups();
    }

    [RelayCommand]
    private void OpenQuarantineFolder()
    {
        try
        {
            string dir = Path.Combine(DiagnosticsFolder.Root, "quarantine");
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex) { DuplicateStatus = "Could not open quarantine folder: " + ex.Message; }
    }

    // ══════════════════ ANTIVIRUS BASIC + SPYWARE/MALWARE ══════════════════

    [ObservableProperty] private string _securityDefinitionsSummary = "Definitions: loading…";
    [ObservableProperty] private string _securityStatus = "";
    [ObservableProperty] private string _securitySummary = "No scan yet — Basic Antivirus scans Downloads, Desktop, Documents, Temp and Startup entries; Spyware check uses the pulled definitions.";
    [ObservableProperty] private bool _isSecurityScanning;
    [ObservableProperty] private double _securityProgress;
    [ObservableProperty] private bool _hasSecurityFindings;
    public ObservableCollection<SecurityFinding> SecurityFindings { get; } = new();

    private async Task RefreshSecurityDefinitionsAsync()
    {
        try
        {
            await _security.LoadDefinitionsAsync();
            SecurityDefinitionsSummary = "Definitions: " + _security.DefinitionsSummary;
            if (CareMetricSecurity == "-")
                CareMetricSecurityDetail = $"Definitions: {_security.DomainCount} spyware/malware domain(s) · {_security.ProcessCount} process name(s)";
            RebuildCareStatBars();
            UpdateCareHeadline();
        }
        catch (Exception ex) { SecurityDefinitionsSummary = "Definitions error: " + ex.Message; }
    }

    [RelayCommand]
    private async Task PullSecurityDefinitionsAsync()
    {
        SecurityStatus = "Pulling known spyware / malware definitions…";
        var progress = new Progress<SecurityProgress>(p => SecurityStatus = p.Status);
        var r = await _security.PullDefinitionsAsync(progress);
        SecurityDefinitionsSummary = "Definitions: " + _security.DefinitionsSummary;
        SecurityStatus = r.Message;
        AppLog.Info("Security definitions: " + r.Message);
    }

    [RelayCommand]
    private async Task RunSecurityScanAsync()
    {
        if (IsSecurityScanning) return;
        IsSecurityScanning = true;
        SecurityProgress = 0;
        SecurityFindings.Clear();
        HasSecurityFindings = false;
        SecurityStatus = "Running Basic Antivirus + Spyware/Malware scan…";
        try
        {
            var progress = new Progress<SecurityProgress>(p => { SecurityProgress = Math.Clamp(p.Percent, 0, 100); SecurityStatus = p.Status; });
            var res = await _security.ScanAsync(progress, CancellationToken.None);
            foreach (var f in res.Findings) SecurityFindings.Add(f);
            HasSecurityFindings = SecurityFindings.Count > 0;
            int crit = res.Findings.Count(f => f.Severity == "CRITICAL");
            int warn = res.Findings.Count(f => f.Severity == "WARN");
            int info = res.Findings.Count(f => f.Severity == "INFO");
            SecuritySummary = $"Scan {res.Duration.TotalSeconds:F1} s · {res.FilesScanned} files · {res.ProcessesChecked} processes · {res.StartupEntriesChecked} startup entries · {res.DnsEntriesChecked} DNS entries · definitions {res.DefinitionDomains} domains / {res.DefinitionProcesses} names ({res.DefinitionsSource}) → {crit} critical, {warn} warning, {info} info.";
            SecurityStatus = SecurityFindings.Count == 0 ? "Clean — no known spyware / malware indicators found." : "Findings listed below — review and use the recommendation on each row. Basic scan; Windows Defender does the deep scan.";
            SecurityProgress = 100;
            int score = Math.Clamp(100 - crit * 25 - warn * 8 - info * 2, 0, 100);
            _lastSecurityResult = res;
            CareMetricSecurity = $"{score}/100";
            CareMetricSecurityScore = score.ToString("F0");
            CareMetricSecurityBar = score;
            // Security score trend: one point per scan.
            var scanNow = DateTime.UtcNow;
            _securityScoreHistory.Add(new ChartPoint(scanNow, score));
            if (_securityScoreHistory.Count > 60) _securityScoreHistory.RemoveAt(0);
            SecurityHistorySeries = new[]
            {
                new ChartSeries("Security score", "#F472B6", _securityScoreHistory.ToList()),
            };
            var securityStart = _securityScoreHistory[0].TimeUtc;
            var securityEnd = _securityScoreHistory[^1].TimeUtc;
            SecurityHistoryStartUtc = securityStart;
            SecurityHistoryEndUtc = securityEnd > securityStart ? securityEnd : securityStart.AddMinutes(1);
            SecurityHistoryText = $"{_securityScoreHistory.Count} scan point(s) · latest score {score:F0}/100 · {res.Findings.Count} finding(s)";
            RebuildCareStatBars();
            CareMetricSecurityDetail = $"{res.Findings.Count} finding(s) · {crit} critical / {warn} warning / {info} info · defs {res.DefinitionDomains} domains / {res.DefinitionProcesses} names";
            UpdateCareHeadline();
            AppLog.Info("Security scan: " + SecuritySummary);
        }
        catch (Exception ex) { SecurityStatus = "Security scan failed: " + ex.Message; AppLog.Warn("Security scan failed", ex); }
        finally { IsSecurityScanning = false; }
    }

    // ══════════════════ NETGUARD — FIREWALL BASIC ══════════════════

    [ObservableProperty] private string _firewallStatusText = "Press Refresh to read Windows Firewall.";
    [ObservableProperty] private string _netGuardAppName = "chrome.exe";
    [ObservableProperty] private string _netGuardBlockIp = "";
    [ObservableProperty] private string _netGuardStatus = "";
    [ObservableProperty] private bool _hasNetGuardConnections;
    public ObservableCollection<NetGuardConnection> NetGuardConnections { get; } = new();

    [RelayCommand]
    private void RefreshNetGuard()
    {
        try
        {
            var st = SecurityGuardService.GetFirewallState();
            FirewallStatusText = st.Summary;
            var conns = SecurityGuardService.GetActiveConnections();
            NetGuardConnections.Clear();
            foreach (var c in conns) NetGuardConnections.Add(c);
            HasNetGuardConnections = NetGuardConnections.Count > 0;
            NetGuardStatus = $"{st.Summary} · {NetGuardConnections.Count} established connection(s) listed ({(HasNetGuardConnections ? "non-loopback first" : "none")}). Use Block app / Block IP below.";
            int on = (st.DomainOn ? 1 : 0) + (st.PrivateOn ? 1 : 0) + (st.PublicOn ? 1 : 0);
            CareMetricFirewall = st.Success ? (on == 3 ? "ON" : on == 0 ? "OFF" : $"{on}/3 ON") : "?";
            CareMetricFirewallDetail = $"{NetGuardConnections.Count} established TCP connection(s) · Domain {(st.DomainOn ? "ON" : "OFF")} / Private {(st.PrivateOn ? "ON" : "OFF")} / Public {(st.PublicOn ? "ON" : "OFF")}";
            CareMetricFirewallBar = st.Success ? on * 100.0 / 3.0 : 0;
            _lastFirewallState = st;
            RebuildCareStatBars();
            UpdateCareHeadline();
        }
        catch (Exception ex) { NetGuardStatus = "NetGuard refresh failed: " + ex.Message; }
    }

    [RelayCommand]
    private void BlockNetGuardApp()
    {
        var (_, msg) = SecurityGuardService.BlockApp(NetGuardAppName);
        NetGuardStatus = msg;
        AppLog.Info("NetGuard: " + msg);
    }

    [RelayCommand]
    private void UnblockNetGuardApp()
    {
        var (_, msg) = SecurityGuardService.UnblockApp(NetGuardAppName);
        NetGuardStatus = msg;
    }

    [RelayCommand]
    private void BlockNetGuardIp()
    {
        var (_, msg) = SecurityGuardService.BlockRemoteIp(NetGuardBlockIp);
        NetGuardStatus = msg;
        AppLog.Info("NetGuard: " + msg);
    }

    [RelayCommand]
    private void UnblockNetGuardIp()
    {
        var (_, msg) = SecurityGuardService.UnblockRemoteIp(NetGuardBlockIp);
        NetGuardStatus = msg;
    }

    [RelayCommand]
    private void EnableFirewall()
    {
        var (_, msg) = SecurityGuardService.SetFirewallEnabled(true);
        NetGuardStatus = msg;
        RefreshNetGuard();
    }

    [RelayCommand]
    private void DisableFirewall()
    {
        var (_, msg) = SecurityGuardService.SetFirewallEnabled(false);
        NetGuardStatus = msg;
        RefreshNetGuard();
    }

    // ══════════════════ UTILITIES — SNIPPING TOOL, CALCULATOR, CLIPBOARD FIXER, FORMAT MASTER ══════════════════

    [ObservableProperty] private string _utilitiesStatus = "";
    public string FormatMasterInfo => SystemUtilitiesService.FormatMasterFunctions;

    [RelayCommand]
    private void LaunchSnippingTool()
    {
        var (_, msg) = SystemUtilitiesService.LaunchSnippingTool();
        UtilitiesStatus = msg;
    }

    [RelayCommand]
    private void LaunchCalculator()
    {
        var (_, msg) = SystemUtilitiesService.LaunchCalculator();
        UtilitiesStatus = msg;
    }

    [RelayCommand]
    private void ClearClipboard()
    {
        var (_, msg) = SystemUtilitiesService.ClearClipboard();
        UtilitiesStatus = msg;
    }

    [RelayCommand]
    private void ResetClipboard()
    {
        var (_, msg) = SystemUtilitiesService.ResetClipboard();
        UtilitiesStatus = msg;
    }

    [RelayCommand]
    private void SetupClipboardHistory()
    {
        var (_, msg) = SystemUtilitiesService.EnableClipboardHistory();
        UtilitiesStatus = msg;
    }

    [RelayCommand]
    private void OpenFormatMaster() => OpenFormatMasterRequested?.Invoke();

    public void OnActivated()
    {
        OnPropertyChanged(nameof(MainActionCommand));
        OnPropertyChanged(nameof(MainActionLabel));
        if (CareSectionIndex == 3 || CareSectionIndex == 0) RefreshNetGuard();
    }
}

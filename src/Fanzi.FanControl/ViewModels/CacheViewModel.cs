using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Services;
using Fanzi.FanControl.Services.Tools;

namespace Fanzi.FanControl.ViewModels;

/// <summary>v15.1.0: one scanned cache / store row on the Cache X-Ray tab.</summary>
public sealed partial class CacheEntryVm : ObservableObject
{
    private readonly Action<string> _openFolder;

    public CacheEntryVm(CacheLocationScan scan, long totalBytes, Action<string> openFolder)
    {
        Scan = scan;
        _openFolder = openFolder;
        FirstPath = scan.Paths.FirstOrDefault() ?? "";
        SizeText = CacheInspectorService.FormatBytes(scan.SizeBytes);
        FileCountText = $"{scan.FileCount:N0} file{(scan.FileCount == 1 ? "" : "s")}";
        LastWriteText = scan.LastWriteLocal is DateTime lw
            ? $"{lw:yyyy-MM-dd HH:mm} ({RelativeAge(lw)})"
            : "never written";
        ShareText = totalBytes > 0 ? $"{scan.SizeBytes * 100.0 / totalBytes:F1}% of all cache" : "0% of all cache";
        BarPercent = totalBytes > 0 ? Math.Clamp(scan.SizeBytes * 100.0 / totalBytes, 0, 100) : 0;
        TopExtensionsText = scan.TopExtensions.Count == 0 ? "no files" : string.Join(" · ", scan.TopExtensions);
        DangerColor = ColorForDanger(scan.Danger);
        CriticalityColor = ColorForCriticality(scan.Criticality);
        _whatItsDoing = "Owner status not sampled yet.";
        _whereItsSending = scan.WhereFrom;
        OpenFolderCommand = new RelayCommand(() => _openFolder(FirstPath), () => FirstPath.Length > 0);
    }

    public CacheLocationScan Scan { get; }
    public string Id => Scan.Id;
    public string Name => Scan.Name;
    public string Category => Scan.Category;
    public string PathDisplay => Scan.PathDisplay;
    public string FirstPath { get; }
    public long SizeBytes => Scan.SizeBytes;
    public string SizeText { get; }
    public string FileCountText { get; }
    public string LastWriteText { get; }
    public string Criticality => Scan.Criticality;
    public string Danger => Scan.Danger;
    public string DangerColor { get; }
    public string CriticalityColor { get; }
    public string WhatItIs => Scan.WhatItIs;
    public string HowItsMade => Scan.HowItsMade;
    public string Encryption => Scan.Encryption;
    public string WhereItsFrom => Scan.WhereFrom;
    public string TopExtensionsText { get; }
    public string ShareText { get; }
    public double BarPercent { get; }
    public string Notes => Scan.Notes;
    public bool HasNotes => !string.IsNullOrWhiteSpace(Scan.Notes);
    public IReadOnlyList<string> OwnerProcessNames => Scan.OwnerProcessNames;
    public DateTime? LastWriteLocal => Scan.LastWriteLocal;
    public IRelayCommand OpenFolderCommand { get; }

    [ObservableProperty] private string _whatItsDoing;
    [ObservableProperty] private string _whereItsSending;

    internal static string ColorForDanger(string danger)
    {
        if (danger.StartsWith("Danger", StringComparison.OrdinalIgnoreCase)) return "#F87171";
        if (danger.StartsWith("Caution", StringComparison.OrdinalIgnoreCase) || danger.StartsWith("Do not", StringComparison.OrdinalIgnoreCase)) return "#FBBF24";
        if (danger.StartsWith("Safe", StringComparison.OrdinalIgnoreCase)) return "#34D399";
        return "#7DD3FC";
    }

    internal static string ColorForCriticality(string criticality) => criticality.ToLowerInvariant() switch
    {
        "critical" => "#F87171",
        "high" => "#FBBF24",
        "medium" => "#38BDF8",
        _ => "#34D399",
    };

    internal static string RelativeAge(DateTime whenLocal)
    {
        TimeSpan age = DateTime.Now - whenLocal;
        if (age.TotalSeconds < 5) return "just now";
        if (age.TotalSeconds < 90) return $"{age.TotalSeconds:F0} s ago";
        if (age.TotalMinutes < 90) return $"{age.TotalMinutes:F0} min ago";
        if (age.TotalHours < 36) return $"{age.TotalHours:F0} h ago";
        return $"{age.TotalDays:F0} d ago";
    }
}

/// <summary>v15.1.0: one network connection change row in the log.</summary>
public sealed class NetworkChangeEventVm
{
    public NetworkChangeEventVm(NetworkChangeEvent e)
    {
        Event = e;
        TimeText = e.TimeLocal.ToString("HH:mm:ss");
        ChangeColor = e.Change == "OPENED" ? "#34D399" : "#94A3B8";
        ProcessText = $"{e.ProcessName} (PID {e.Pid})";
        EndpointText = string.IsNullOrEmpty(e.Service) ? e.Remote : $"{e.Remote}  ·  {e.Service}";
        DangerColor = e.Danger == "Danger" ? "#F87171"
            : e.Danger.StartsWith("Caution", StringComparison.OrdinalIgnoreCase) ? "#FBBF24"
            : e.Danger == "Safe" ? "#34D399"
            : "#7DD3FC";
    }

    public NetworkChangeEvent Event { get; }
    public string TimeText { get; }
    public string Change => Event.Change;
    public string ChangeColor { get; }
    public string ProcessText { get; }
    public string EndpointText { get; }
    public string Protocol => Event.Protocol;
    public string Why => Event.Why;
    public string Danger => Event.Danger;
    public string DangerColor { get; }
    public string Detail => Event.Detail;
}

/// <summary>
/// v15.1.0: Cache X-Ray tab. Shows every known cache location on this PC - where it is, how much space it uses, how
/// critical / dangerous it is, what it is, where its data comes from, how it is made, how it is protected
/// (encryption / DPAPI), what it is doing right now and where its owner process is sending data. A live network
/// connection change log explains every opened/closed connection with a "why" and danger rating and archives it
/// under &lt;diagnostics&gt;\cache\network-changes-YYYYMMDD.jsonl. Read-only: nothing is cleared.
/// </summary>
public sealed partial class CacheViewModel : ObservableObject
{
    private readonly NetworkChangeTracker _tracker = new();
    private readonly List<CacheEntryVm> _all = new();
    private CancellationTokenSource? _scanCts;
    private bool _pageVisible;
    private bool _watchBusy;
    private bool _archiveLoaded;
    private DateTime _lastWatchUtc = DateTime.MinValue;
    private IReadOnlyList<ActiveTcpConnection> _lastConnections = Array.Empty<ActiveTcpConnection>();

    /// <summary>The Network view model (set by MainWindowViewModel) for recent per-process endpoint flows in "where it's sending".</summary>
    public NetworkManagerViewModel? NetworkVm { get; set; }

    // ── Scan / status ───────────────────────────────────────────────────────
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private double _scanProgress;
    [ObservableProperty] private string _scanStatus = "Press SCAN CACHES to measure every cache location on this PC (read-only).";
    [ObservableProperty] private string _headline = "CACHE X-RAY — no scan yet";
    [ObservableProperty] private bool _hasEntries;

    // ── KPI tiles ───────────────────────────────────────────────────────────
    [ObservableProperty] private string _totalCacheText = "—";
    [ObservableProperty] private string _totalCacheDetail = "Press SCAN CACHES";
    [ObservableProperty] private double _totalCacheBar;
    [ObservableProperty] private string _encryptedCacheText = "—";
    [ObservableProperty] private string _encryptedCacheDetail = "Encrypted / sensitive stores";
    [ObservableProperty] private string _locationCountText = "—";
    [ObservableProperty] private string _locationCountDetail = "Cache locations found";
    [ObservableProperty] private string _criticalCacheText = "—";
    [ObservableProperty] private string _criticalCacheDetail = "High / critical criticality";
    [ObservableProperty] private string _networkEventCountText = "0";
    [ObservableProperty] private string _networkEventDetail = "Connection changes in view · archive local";

    // ── Filters ─────────────────────────────────────────────────────────────
    [ObservableProperty] private string _searchText = "";
    public ObservableCollection<string> CategoryOptions { get; } = new() { "All categories" };
    public IReadOnlyList<string> SortOptions { get; } = new[] { "Largest first", "Name A-Z", "Most critical first", "Recently changed first" };
    [ObservableProperty] private int _selectedCategoryIndex;
    [ObservableProperty] private int _selectedSortIndex;
    public ObservableCollection<CacheEntryVm> Entries { get; } = new();

    // ── Network change log ──────────────────────────────────────────────────
    public ObservableCollection<NetworkChangeEventVm> NetworkEvents { get; } = new();
    [ObservableProperty] private bool _hasNetworkEvents;
    [ObservableProperty] private string _networkWatchStatus = "Network watch is paused until the Cache tab opens.";
    [ObservableProperty] private string _lastCheckText = "";
    [ObservableProperty] private string _archivePathDisplay = CacheInspectorService.CacheArchiveDirectory;

    public CacheViewModel()
    {
        SelectedCategoryIndex = 0;
        SelectedSortIndex = 0;
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();
    partial void OnSelectedCategoryIndexChanged(int value) => ApplyFilter();
    partial void OnSelectedSortIndexChanged(int value) => ApplyFilter();

    // ── Lifecycle ───────────────────────────────────────────────────────────

    public void OnActivated()
    {
        _pageVisible = true;
        if (!_archiveLoaded) LoadArchive();
        if (_all.Count == 0 && !IsScanning) _ = ScanCachesAsync();
        NetworkWatchStatus = "Watching active TCP connections every 3 s while this tab is open…";
        _ = CheckConnectionsAsync();
    }

    public void SetPageVisible(bool visible)
    {
        _pageVisible = visible;
        if (!visible)
            NetworkWatchStatus = "Watch paused (Cache tab hidden) — reopen the Cache tab to resume.";
    }

    /// <summary>Called from the UI heartbeat while this tab is selected; throttled to one netstat snapshot every 3 s.</summary>
    public void TickNetworkWatch()
    {
        if (!_pageVisible || _watchBusy) return;
        if ((DateTime.UtcNow - _lastWatchUtc).TotalMilliseconds < 3000) return;
        _ = CheckConnectionsAsync();
    }

    // ── Scan ────────────────────────────────────────────────────────────────

    [RelayCommand]
    private async Task ScanCachesAsync()
    {
        if (IsScanning) return;
        IsScanning = true;
        ScanProgress = 0;
        ScanStatus = "Scanning cache locations (browser, Windows, GPU, AI, developer, app caches)…";
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        var cts = _scanCts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<CacheScanProgress>(p =>
            {
                ScanProgress = Math.Clamp(p.Percent, 0, 100);
                ScanStatus = p.Status;
            });
            var connsTask = Task.Run(CacheInspectorService.GetActiveTcpConnections, cts.Token);
            var result = await CacheInspectorService.ScanAsync(progress, cts.Token);
            _lastConnections = await connsTask;

            _all.Clear();
            foreach (var e in result.Entries)
                _all.Add(new CacheEntryVm(e, result.TotalBytes, OpenFolderPath));

            // Category dropdown (rebuilt from what was actually found).
            string? previousCategory = SelectedCategoryIndex >= 0 && SelectedCategoryIndex < CategoryOptions.Count ? CategoryOptions[SelectedCategoryIndex] : null;
            CategoryOptions.Clear();
            CategoryOptions.Add("All categories");
            foreach (string cat in _all.Select(e => e.Category).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.OrdinalIgnoreCase))
                CategoryOptions.Add(cat);
            int newIndex = previousCategory is not null ? CategoryOptions.IndexOf(previousCategory) : 0;
            if (newIndex < 0) newIndex = 0;
            if (SelectedCategoryIndex != newIndex) SelectedCategoryIndex = newIndex; else ApplyFilter();

            UpdateSummary(result);
            ApplySendingInfo(_lastConnections);
            ScanProgress = 100;
            ScanStatus = $"{result.Entries.Count} cache location(s) measured in {result.Duration.TotalSeconds:F1} s · {CacheInspectorService.FormatBytes(result.TotalBytes)} across {result.TotalFiles:N0} file(s) · read-only, nothing cleared.";
            AppLog.Info("Cache scan: " + ScanStatus);
            UpdateWatchStatus();
        }
        catch (OperationCanceledException)
        {
            ScanStatus = "Cache scan cancelled.";
        }
        catch (Exception ex)
        {
            ScanStatus = "Cache scan failed: " + ex.Message;
            AppLog.Warn("Cache scan failed", ex);
        }
        finally
        {
            IsScanning = false;
        }
    }

    private void UpdateSummary(CacheScanResult result)
    {
        long total = result.TotalBytes;
        int count = result.Entries.Count;
        var sensitive = result.Entries.Where(e => e.Category.Contains("Encrypted", StringComparison.OrdinalIgnoreCase)
                                                  || e.Encryption.StartsWith("Encrypted", StringComparison.OrdinalIgnoreCase)).ToList();
        long sensitiveBytes = sensitive.Sum(e => e.SizeBytes);
        int highCritical = result.Entries.Count(e => CacheInspectorService.CriticalityRank(e.Criticality) >= 3);
        int caution = result.Entries.Count(e => e.Danger.StartsWith("Caution", StringComparison.OrdinalIgnoreCase) || e.Danger.StartsWith("Do not", StringComparison.OrdinalIgnoreCase));

        TotalCacheText = CacheInspectorService.FormatBytes(total);
        TotalCacheDetail = $"{count} location(s) · {result.TotalFiles:N0} file(s) · bar scale 20 GB";
        TotalCacheBar = Math.Clamp(total / (20.0 * 1024 * 1024 * 1024) * 100.0, 0, 100);
        EncryptedCacheText = CacheInspectorService.FormatBytes(sensitiveBytes);
        EncryptedCacheDetail = sensitive.Count == 0 ? "No encrypted stores found" : $"{sensitive.Count} encrypted / sensitive store(s)";
        LocationCountText = count.ToString();
        LocationCountDetail = $"{result.Entries.Count(e => e.Category.StartsWith("Browser", StringComparison.OrdinalIgnoreCase))} browser · {result.Entries.Count(e => e.Category.StartsWith("AI", StringComparison.OrdinalIgnoreCase))} AI/ML · {result.Entries.Count(e => e.Category.StartsWith("GPU", StringComparison.OrdinalIgnoreCase))} GPU";
        CriticalCacheText = highCritical.ToString();
        CriticalCacheDetail = $"{caution} need caution / do-not-delete";
        NetworkEventCountText = NetworkEvents.Count.ToString();
        NetworkEventDetail = "Connection changes in view · archive local";
        UpdateHeadline();
    }

    private void UpdateHeadline() =>
        Headline = $"CACHE X-RAY · {TotalCacheText} across {LocationCountText} location(s) · {EncryptedCacheText} encrypted/sensitive · {CriticalCacheText} high/critical · {NetworkEvents.Count} network change(s) in view";

    // ── Filtering ───────────────────────────────────────────────────────────

    private void ApplyFilter()
    {
        string q = (SearchText ?? "").Trim();
        string category = SelectedCategoryIndex >= 0 && SelectedCategoryIndex < CategoryOptions.Count ? CategoryOptions[SelectedCategoryIndex] : "All categories";
        IEnumerable<CacheEntryVm> items = _all;
        if (category != "All categories")
            items = items.Where(e => e.Category.Equals(category, StringComparison.OrdinalIgnoreCase));
        if (q.Length > 0)
            items = items.Where(e =>
                e.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.Category.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.PathDisplay.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.WhatItIs.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.WhereItsFrom.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.HowItsMade.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.Encryption.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.WhereItsSending.Contains(q, StringComparison.OrdinalIgnoreCase));

        items = SelectedSortIndex switch
        {
            1 => items.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase),
            2 => items.OrderByDescending(e => CacheInspectorService.CriticalityRank(e.Criticality)).ThenByDescending(e => e.SizeBytes),
            3 => items.OrderByDescending(e => e.LastWriteLocal ?? DateTime.MinValue),
            _ => items.OrderByDescending(e => e.SizeBytes).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase),
        };

        Entries.Clear();
        foreach (var e in items) Entries.Add(e);
        HasEntries = Entries.Count > 0;
    }

    // ── What it's doing / where it's sending ────────────────────────────────

    private void ApplySendingInfo(IReadOnlyList<ActiveTcpConnection> conns)
    {
        foreach (var entry in _all)
        {
            entry.WhatItsDoing = BuildDoing(entry);
            entry.WhereItsSending = BuildSending(entry, conns);
        }
    }

    private static string BuildDoing(CacheEntryVm e)
    {
        var running = new List<string>();
        foreach (string name in e.OwnerProcessNames)
        {
            try
            {
                var procs = Process.GetProcessesByName(name);
                if (procs.Length > 0)
                {
                    running.Add($"{name}.exe x{procs.Length} (PID {procs[0].Id})");
                }
                foreach (var p in procs) p.Dispose();
            }
            catch { }
        }
        string age = e.LastWriteLocal is DateTime lw ? CacheEntryVm.RelativeAge(lw) : "never";
        bool active = e.LastWriteLocal is DateTime l && (DateTime.Now - l).TotalMinutes < 2;
        string state = active ? "ACTIVE — files written within the last 2 minutes" : "idle on disk";
        return running.Count > 0
            ? $"Owner running: {string.Join(", ", running)} · {state} · last write {age}"
            : $"No owning process running · {state} · last write {age}";
    }

    private string BuildSending(CacheEntryVm e, IReadOnlyList<ActiveTcpConnection> conns)
    {
        var owners = e.OwnerProcessNames;
        if (owners.Count == 0)
            return $"{e.WhereItsFrom} — shared location with no single owning app; see the network change log below.";

        static bool Matches(string processName, string owner)
        {
            string p = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? processName[..^4] : processName;
            return p.Equals(owner, StringComparison.OrdinalIgnoreCase);
        }

        var live = conns
            .Where(c => !c.IsListening && c.RemotePort > 0 && owners.Any(o => Matches(c.ProcessName, o)))
            .OrderBy(c => c.IsLoopback ? 1 : 0)
            .ToList();

        var recent = new List<string>();
        try
        {
            var usage = NetworkVm?.RecentUsage;
            if (usage is not null)
            {
                foreach (var row in usage)
                {
                    if (!owners.Any(o => Matches(row.ProcessName, o))) continue;
                    foreach (var f in row.Flows.Take(2))
                        recent.Add($"{row.ProcessName} → {f.WhereText} ({f.BytesText})");
                    if (recent.Count >= 4) break;
                }
            }
        }
        catch { }

        if (live.Count > 0)
        {
            var external = live.Where(c => !c.IsLoopback).Take(3).ToList();
            var loop = live.Where(c => c.IsLoopback).Take(1).ToList();
            var parts = external.Select(c => $"{c.ProcessName} (PID {c.Pid}) → {c.Remote}{(c.Service.Length > 0 ? " (" + c.Service + ")" : "")}").ToList();
            int more = live.Count(c => !c.IsLoopback) - external.Count;
            if (parts.Count == 0)
                parts.AddRange(loop.Select(c => $"{c.ProcessName} (PID {c.Pid}) → {c.Remote} (loopback)"));
            string liveText = $"Live connection(s): {string.Join("; ", parts)}{(more > 0 ? $" +{more} more" : "")}";
            return recent.Count > 0 ? $"{liveText} · recent (60 min): {string.Join("; ", recent)}" : liveText;
        }
        if (recent.Count > 0)
            return $"No live external connection right now · recent traffic (60 min): {string.Join("; ", recent)}";
        return $"{e.WhereItsFrom} — no live connection from its owner right now.";
    }

    // ── Network connection changes ──────────────────────────────────────────

    private async Task CheckConnectionsAsync()
    {
        if (_watchBusy) return;
        _watchBusy = true;
        try
        {
            var conns = await Task.Run(CacheInspectorService.GetActiveTcpConnections);
            var events = _tracker.Diff(conns, DateTime.Now);
            _lastConnections = conns;
            if (events.Count > 0)
            {
                await Task.Run(() => CacheInspectorService.AppendNetworkChangeArchive(events));
                foreach (var e in events)
                    NetworkEvents.Insert(0, new NetworkChangeEventVm(e));
                while (NetworkEvents.Count > 200) NetworkEvents.RemoveAt(NetworkEvents.Count - 1);
                HasNetworkEvents = NetworkEvents.Count > 0;
            }
            ApplySendingInfo(conns);
            UpdateWatchStatus();
            UpdateHeadline();
        }
        catch { /* watch must never break the tab */ }
        finally
        {
            _watchBusy = false;
            _lastWatchUtc = DateTime.UtcNow;
        }
    }

    private void UpdateWatchStatus()
    {
        int active = _lastConnections.Count(c => !c.IsListening && c.RemotePort > 0);
        LastCheckText = $"Last check {DateTime.Now:HH:mm:ss}";
        NetworkWatchStatus = _pageVisible
            ? $"Watching every 3 s while this tab is open — {active} remote TCP connection(s), {_tracker.TrackedConnections} tracked · changes archived locally."
            : "Watch paused (Cache tab hidden) — reopen the Cache tab to resume.";
        NetworkEventCountText = NetworkEvents.Count.ToString();
        NetworkEventDetail = "Connection changes in view · archive local";
        ArchivePathDisplay = CacheInspectorService.ArchiveFileFor(DateTime.Now);
    }

    private void LoadArchive()
    {
        _archiveLoaded = true;
        try
        {
            var past = CacheInspectorService.LoadTodayNetworkChangeArchive(80);
            foreach (var e in past.Reverse())
                NetworkEvents.Add(new NetworkChangeEventVm(e));
            HasNetworkEvents = NetworkEvents.Count > 0;
        }
        catch { }
        ArchivePathDisplay = CacheInspectorService.ArchiveFileFor(DateTime.Now);
    }

    [RelayCommand]
    private void CheckConnectionsNow() => _ = CheckConnectionsAsync();

    [RelayCommand]
    private void ClearNetworkLogView()
    {
        NetworkEvents.Clear();
        HasNetworkEvents = false;
        UpdateWatchStatus();
        UpdateHeadline();
    }

    // ── Open folders / archive ──────────────────────────────────────────────

    [RelayCommand]
    private void OpenArchiveFolder() => OpenFolderPath(CacheInspectorService.CacheArchiveDirectory);

    private void OpenFolderPath(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string? dir = Directory.Exists(path) ? path
                : File.Exists(path) ? Path.GetDirectoryName(path)
                : null;
            if (string.IsNullOrWhiteSpace(dir)) return;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex) { ScanStatus = "Could not open folder: " + ex.Message; }
    }
}

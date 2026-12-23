using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Controls;
using Fanzi.FanControl.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v15: NetLimiter-plus usage history for the Network page.
/// "Last 60 minutes" (real per-process bytes, where they went, when, for how long) is rebuilt every
/// 3 seconds from the live minute + the history files; "History" loads any saved day from the
/// dedicated diagnostics folder. Both are charted and ranked top -> low.
/// </summary>
public sealed partial class NetworkManagerViewModel
{
    private readonly NetworkUsageTracker _usageTracker = new();
    private System.Timers.Timer? _usageTimer;
    private int _usageRefreshBusy;
    private readonly HashSet<string> _recentExpanded = new(StringComparer.Ordinal);
    private readonly HashSet<string> _historyExpanded = new(StringComparer.Ordinal);
    private bool _usageConfigured;
    /// <summary>Last real per-process rows from the 5 s usage timer, reused by the fast live-sync tick.</summary>
    private List<ProcessNetworkStats> _lastUsageProcs = new();

    public ObservableCollection<NetworkUsageRowVm> RecentUsage { get; } = new();
    public ObservableCollection<NetworkUsageRowVm> HistoryUsage { get; } = new();
    public ObservableCollection<string> HistoryDateOptions { get; } = new();

    [ObservableProperty] private string _usageStatus = "Starting network usage tracker...";
    [ObservableProperty] private bool _usagePerProcessAvailable;
    [ObservableProperty] private string _usageTotalsText = "No traffic recorded in the last 60 minutes yet.";
    [ObservableProperty] private string _usageHint = "Real per-app bytes and destinations for the last 60 minutes - ranked top to low.";
    [ObservableProperty] private IReadOnlyList<ChartSeries>? _usageChartSeries;
    [ObservableProperty] private DateTime _usageChartStartUtc = DateTime.UtcNow.AddMinutes(-60);
    [ObservableProperty] private DateTime _usageChartEndUtc = DateTime.UtcNow;
    [ObservableProperty] private bool _hasRecentUsage;
    // v15.0.2: top network app for the dashboard pulse strip.
    [ObservableProperty] private string _topNetworkProcess = "—";
    [ObservableProperty] private string _topNetworkProcessDetail = "";

    // v15.0.5: WHERE IT WENT — ranked process -> endpoint flows (what went where, last 60 min).
    public ObservableCollection<NetworkEndpointRowVm> TopEndpoints { get; } = new();
    [ObservableProperty] private bool _hasTopEndpoints;
    [ObservableProperty] private string _endpointSummary = "Waiting for per-connection endpoint data (kernel ETW tracker, needs Administrator)…";

    [ObservableProperty] private int _selectedHistoryDateIndex = -1;
    [ObservableProperty] private string _historyStatus = "Pick a day and press 'Load Day' to read the saved network history.";
    [ObservableProperty] private string _historyTotalsText = "";
    [ObservableProperty] private IReadOnlyList<ChartSeries>? _historyChartSeries;
    [ObservableProperty] private DateTime _historyChartStartUtc = DateTime.Today.ToUniversalTime();
    [ObservableProperty] private DateTime _historyChartEndUtc = DateTime.Today.AddDays(1).ToUniversalTime();
    [ObservableProperty] private bool _hasHistoryUsage;
    [ObservableProperty] private bool _isLoadingHistory;

    public IRelayCommand LoadHistoryCommand { get; private set; } = null!;
    public IRelayCommand RefreshHistoryDatesCommand { get; private set; } = null!;
    public IRelayCommand OpenNetworkLogsFolderCommand { get; private set; } = null!;

    // v15.0.1: per-process actions directly on the network usage rows (End process, Limit 1/5 Mbps, Block, Clear).
    [ObservableProperty] private string _usageActionStatus = "";
    public IRelayCommand<NetworkUsageRowVm> EndUsageProcessCommand { get; private set; } = null!;
    public IRelayCommand<NetworkUsageRowVm> LimitUsageProcess1MCommand { get; private set; } = null!;
    public IRelayCommand<NetworkUsageRowVm> LimitUsageProcess5MCommand { get; private set; } = null!;
    public IRelayCommand<NetworkUsageRowVm> BlockUsageProcessCommand { get; private set; } = null!;
    public IRelayCommand<NetworkUsageRowVm> ClearUsageProcessCommand { get; private set; } = null!;
    private readonly ProcessMonitorService _processKiller = new();

    private void InitializeUsageTracking()
    {
        LoadHistoryCommand = new AsyncRelayCommand(LoadHistoryAsync);
        RefreshHistoryDatesCommand = new RelayCommand(RefreshHistoryDates);
        OpenNetworkLogsFolderCommand = new RelayCommand(OpenNetworkLogsFolder);
        EndUsageProcessCommand = new RelayCommand<NetworkUsageRowVm>(EndUsageProcess);
        LimitUsageProcess1MCommand = new RelayCommand<NetworkUsageRowVm>(r => LimitUsageProcess(r, 1000));
        LimitUsageProcess5MCommand = new RelayCommand<NetworkUsageRowVm>(r => LimitUsageProcess(r, 5000));
        BlockUsageProcessCommand = new RelayCommand<NetworkUsageRowVm>(BlockUsageProcess);
        ClearUsageProcessCommand = new RelayCommand<NetworkUsageRowVm>(ClearUsageProcess);

        // A failed tracker must never block the rest of the Network page.
        RefreshHistoryDates();
        // v15 perf: 5 s cadence (was 3 s) - the 60-minute chart and ranking do not need faster refreshes.
        _usageTimer = new System.Timers.Timer(5000) { AutoReset = true };
        _usageTimer.Elapsed += (_, _) => _ = RefreshUsageAsync();
        _usageTimer.Start();
        _ = RefreshUsageAsync();
    }

    /// <summary>Called when settings are loaded / changed: starts or stops the tracker and applies retention.</summary>
    public void ConfigureUsageTracking(bool historyEnabled, int retentionDays)
    {
        _usageConfigured = true;
        _usageTracker.HistoryEnabled = historyEnabled;
        _usageTracker.RetentionDays = retentionDays;
        if (historyEnabled)
            _usageTracker.Start();
        else
            _usageTracker.Stop();
        UsagePerProcessAvailable = _usageTracker.PerProcessBytesAvailable;
        UsageStatus = _usageTracker.Status;
        UsageHint = historyEnabled
            ? $"Real per-app bytes and destinations for the last 60 minutes - saved to {DiagnosticsFolder.NetworkDirectory}"
            : "Network usage history is OFF in Settings -> Logs & Diagnostics. The live 60-minute view still works while FANZi is open.";
    }

    private void DisposeUsageTracking()
    {
        try { _usageTimer?.Stop(); } catch { }
        try { _usageTimer?.Dispose(); } catch { }
        _usageTimer = null;
        try { _usageTracker.Dispose(); } catch { }
    }

    private void OpenNetworkLogsFolder()
    {
        try
        {
            Directory.CreateDirectory(DiagnosticsFolder.NetworkDirectory);
            Process.Start(new ProcessStartInfo(DiagnosticsFolder.NetworkDirectory) { UseShellExecute = true });
        }
        catch (Exception ex) { AppLog.Warn("Could not open network history folder", ex); }
    }

    private void RefreshHistoryDates()
    {
        var dates = _usageTracker.GetAvailableDates();
        string? previous = SelectedHistoryDateIndex >= 0 && SelectedHistoryDateIndex < HistoryDateOptions.Count
            ? HistoryDateOptions[SelectedHistoryDateIndex] : null;
        HistoryDateOptions.Clear();
        foreach (var d in dates) HistoryDateOptions.Add(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (HistoryDateOptions.Count == 0)
        {
            SelectedHistoryDateIndex = -1;
            return;
        }
        int idx = previous is not null ? HistoryDateOptions.IndexOf(previous) : -1;
        SelectedHistoryDateIndex = idx >= 0 ? idx : HistoryDateOptions.Count - 1;
    }

    private async Task RefreshUsageAsync()
    {
        if (Interlocked.Exchange(ref _usageRefreshBusy, 1) == 1) return;
        try
        {
            var result = await Task.Run(BuildUsageSnapshot).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() => ApplyUsage(result.Snapshot, result.Procs));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Network usage refresh failed", ex);
        }
        finally
        {
            Interlocked.Exchange(ref _usageRefreshBusy, 0);
        }
    }

    /// <summary>Thread-safe (no UI objects): reads the last 60 minutes and derives live process rates.</summary>
    internal (NetworkUsageSnapshot Snapshot, List<ProcessNetworkStats> Procs) BuildUsageSnapshot()
    {
        NetworkUsageSnapshot snapshot = _usageTracker.GetRecentSnapshot(TimeSpan.FromMinutes(60));
        var procs = snapshot.Rows
            .Where(r => IsProcessAlive(r.Pid))
            .Select(r => new ProcessNetworkStats(r.Pid, r.ProcessName, r.PeakDownBps, r.PeakUpBps))
            .Take(50)
            .ToList();
        return (snapshot, procs);
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch { return false; }
    }

    private void EndUsageProcess(NetworkUsageRowVm? row)
    {
        if (row is null) return;
        if (row.Pid <= 0)
        {
            UsageActionStatus = "That row is Windows / idle - there is no process to end.";
            return;
        }
        bool ok = _processKiller.KillProcess(row.Pid);
        UsageActionStatus = ok
            ? $"Ended {row.ProcessName} (PID {row.Pid}) - its network traffic stops now."
            : $"Could not end {row.ProcessName} (PID {row.Pid}) - it may have exited already, or needs Administrator.";
        AppLog.Info("Network per-process: " + UsageActionStatus);
        if (ok) ShowPopup("Process Ended", "Network", $"{row.ProcessName} (PID {row.Pid}) - ended from the network usage list");
        else ShowPopup("End Process Failed", "Denied", $"{row.ProcessName} (PID {row.Pid})");
        _ = RefreshUsageAsync();
    }

    private void LimitUsageProcess(NetworkUsageRowVm? row, int kbps)
    {
        if (row is null) return;
        if (!row.HasProcess) { UsageActionStatus = "That row has no .exe behind it to limit."; return; }
        ApplyInlineProcessLimit(new ProcessNetworkStats(row.Pid, row.ProcessName, row.PeakDownBps, row.PeakUpBps), kbps);
        UsageActionStatus = RateLimitStatus;
        AppLog.Info("Network per-process: " + UsageActionStatus);
    }

    private void BlockUsageProcess(NetworkUsageRowVm? row)
    {
        if (row is null) return;
        if (!row.HasProcess) { UsageActionStatus = "That row has no .exe behind it to block."; return; }
        ApplyInlineProcessBlock(new ProcessNetworkStats(row.Pid, row.ProcessName, row.PeakDownBps, row.PeakUpBps));
        UsageActionStatus = RateLimitStatus;
        AppLog.Info("Network per-process: " + UsageActionStatus);
    }

    private void ClearUsageProcess(NetworkUsageRowVm? row)
    {
        if (row is null) return;
        if (!row.HasProcess) { UsageActionStatus = "That row has no .exe behind it."; return; }
        ApplyInlineProcessClear(new ProcessNetworkStats(row.Pid, row.ProcessName, row.PeakDownBps, row.PeakUpBps));
        UsageActionStatus = RateLimitStatus;
        AppLog.Info("Network per-process: " + UsageActionStatus);
    }

    private void ApplyUsage(NetworkUsageSnapshot snapshot, List<ProcessNetworkStats>? procs = null)
    {
        if (procs is not null) _lastUsageProcs = procs;
        UsagePerProcessAvailable = _usageTracker.PerProcessBytesAvailable;
        UsageStatus = _usageTracker.Status;

        UsageChartStartUtc = snapshot.FromUtc;
        UsageChartEndUtc = snapshot.ToUtc;
        UsageChartSeries = BuildNetworkSeries(snapshot);

        var topRow = snapshot.Rows.FirstOrDefault();
        TopNetworkProcess = topRow is null ? "—" : topRow.ProcessName;
        TopNetworkProcessDetail = topRow is null
            ? "No traffic in the last 60 minutes"
            : $"{FormatBytes(topRow.TotalBytes)} in 60 min" + (IsProcessAlive(topRow.Pid) ? " · running" : " · not running");

        // v15.0.5: rank every process -> endpoint flow (what went where) top -> low.
        var allFlows = new List<(NetworkUsageRow Row, NetworkFlowUsage Flow)>();
        foreach (var r in snapshot.Rows)
            foreach (var f in r.Flows) allFlows.Add((r, f));
        var topFlows = allFlows
            .OrderByDescending(x => x.Flow.DownBytes + x.Flow.UpBytes)
            .ThenByDescending(x => x.Flow.LastSeenUtc)
            .Take(14)
            .ToList();
        long windowBytes = Math.Max(1, snapshot.TotalDownBytes + snapshot.TotalUpBytes);
        long maxFlowBytes = topFlows.Count > 0 ? Math.Max(1, topFlows[0].Flow.DownBytes + topFlows[0].Flow.UpBytes) : 1;
        var endpointRows = topFlows
            .Select((x, i) => new NetworkEndpointRowVm(x.Row, x.Flow, i + 1, windowBytes, maxFlowBytes))
            .ToList();
        CollectionSync.Sync(TopEndpoints, endpointRows, r => r.Key);
        HasTopEndpoints = endpointRows.Count > 0;
        if (endpointRows.Count > 0)
        {
            var e = endpointRows[0];
            EndpointSummary = $"{allFlows.Count} process → endpoint flow{(allFlows.Count == 1 ? "" : "s")} in the last 60 min · top: {e.WhatText} → {e.WhereText} · {e.BytesText}";
            LiveEndpointText = $"Top endpoint (60 min): {e.WhatText} → {e.WhereText} · {e.BytesText}";
        }
        else
        {
            EndpointSummary = UsagePerProcessAvailable
                ? "No process → endpoint flows recorded in the last 60 minutes yet."
                : "Endpoint detail needs the elevated kernel ETW tracker (run FANZi as Administrator).";
            LiveEndpointText = "Top endpoint (60 min): waiting for traffic…";
        }

        if (snapshot.Rows.Count == 0)
        {
            RecentUsage.Clear();
            HasRecentUsage = false;
            UsageTotalsText = UsagePerProcessAvailable
                ? "No network traffic recorded in the last 60 minutes yet - browse, stream or download something and this fills in."
                : "Per-app usage is waiting for the elevated tracker - adapter totals are live above.";
        }
        else
        {
            HasRecentUsage = true;
            UsageTotalsText = $"{FormatBytes(snapshot.TotalDownBytes)} downloaded  ·  {FormatBytes(snapshot.TotalUpBytes)} uploaded  ·  {snapshot.Rows.Count} app{(snapshot.Rows.Count == 1 ? "" : "s")}";
            // Rows are immutable snapshots; BuildRows restores expansion from _recentExpanded.
            CollectionSync.Sync(RecentUsage, BuildRows(snapshot, _recentExpanded), r => r.Key);
        }
    }

    private async Task LoadHistoryAsync()
    {
        if (IsLoadingHistory) return;
        if (SelectedHistoryDateIndex < 0 || SelectedHistoryDateIndex >= HistoryDateOptions.Count)
        {
            HistoryStatus = "No saved network history yet. Days appear here after FANZi has recorded traffic.";
            return;
        }
        if (!DateTime.TryParseExact(HistoryDateOptions[SelectedHistoryDateIndex], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date))
            return;

        IsLoadingHistory = true;
        HistoryStatus = $"Loading {date:yyyy-MM-dd} from {DiagnosticsFolder.NetworkDirectory} ...";
        try
        {
            var snapshot = await Task.Run(() => _usageTracker.GetHistorySnapshot(date)).ConfigureAwait(true);
            HistoryChartStartUtc = snapshot.FromUtc;
            HistoryChartEndUtc = snapshot.ToUtc;
            HistoryChartSeries = BuildNetworkSeries(snapshot);
            HistoryUsage.Clear();
            if (snapshot.Rows.Count == 0)
            {
                HasHistoryUsage = false;
                HistoryTotalsText = "";
                HistoryStatus = $"No traffic rows saved for {date:yyyy-MM-dd}.";
            }
            else
            {
                foreach (var row in BuildRows(snapshot, _historyExpanded)) HistoryUsage.Add(row);
                HasHistoryUsage = true;
                HistoryTotalsText = $"{date:yyyy-MM-dd}  ·  {FormatBytes(snapshot.TotalDownBytes)} downloaded  ·  {FormatBytes(snapshot.TotalUpBytes)} uploaded  ·  {snapshot.Rows.Count} apps";
                HistoryStatus = $"Loaded {date:yyyy-MM-dd} from network-{date:yyyyMMdd}.jsonl";
            }
        }
        catch (Exception ex)
        {
            HistoryStatus = "Could not load history: " + ex.Message;
            AppLog.Warn("Network history load failed", ex);
        }
        finally
        {
            IsLoadingHistory = false;
        }
    }

    private static IReadOnlyList<ChartSeries> BuildNetworkSeries(NetworkUsageSnapshot snapshot)
    {
        var down = snapshot.Timeline.Select(p => new ChartPoint(p.MinuteUtc, p.DownBytes)).ToList();
        var up = snapshot.Timeline.Select(p => new ChartPoint(p.MinuteUtc, p.UpBytes)).ToList();
        return new[]
        {
            new ChartSeries("Download", "#34D399", down),
            new ChartSeries("Upload", "#38BDF8", up),
        };
    }

    private List<NetworkUsageRowVm> BuildRows(NetworkUsageSnapshot snapshot, HashSet<string> expandedSet)
    {
        long total = snapshot.TotalDownBytes + snapshot.TotalUpBytes;
        long max = snapshot.Rows.Count > 0 ? Math.Max(1, snapshot.Rows[0].TotalBytes) : 1;
        var list = new List<NetworkUsageRowVm>(snapshot.Rows.Count);
        int rank = 1;
        foreach (var row in snapshot.Rows)
        {
            string key = row.Pid + "|" + row.ProcessName + "|" + row.ExePath;
            list.Add(new NetworkUsageRowVm(row, rank++, total, max, expandedSet.Contains(key),
                (k, expanded) =>
                {
                    if (expanded) expandedSet.Add(k); else expandedSet.Remove(k);
                }, IsProcessAlive(row.Pid)));
        }
        return list;
    }

    internal static string FormatBytes(long bytes)
    {
        double v = Math.Max(0, bytes);
        if (v < 1024) return v.ToString("F0", CultureInfo.InvariantCulture) + " B";
        if (v < 1024 * 1024) return (v / 1024).ToString("F1", CultureInfo.InvariantCulture) + " KB";
        if (v < 1024 * 1024 * 1024) return (v / 1024 / 1024).ToString("F2", CultureInfo.InvariantCulture) + " MB";
        return (v / 1024 / 1024 / 1024).ToString("F2", CultureInfo.InvariantCulture) + " GB";
    }
}

/// <summary>One ranked process row in the network usage list (top -> low).</summary>
public sealed partial class NetworkUsageRowVm : ObservableObject
{
    private static readonly string[] Palette = { "#34D399", "#38BDF8", "#A78BFA", "#FBBF24", "#F472B6", "#22D3EE", "#FB923C", "#4ADE80" };

    private readonly Action<string, bool> _onExpanded;
    private bool _isExpanded;

    public NetworkUsageRowVm(NetworkUsageRow row, int rank, long windowTotal, long topTotal, bool expanded, Action<string, bool> onExpanded, bool isAlive = false)
    {
        _onExpanded = onExpanded;
        Key = row.Pid + "|" + row.ProcessName + "|" + row.ExePath;
        Row = row;
        Pid = row.Pid;
        IsLive = isAlive;
        Rank = rank;
        RankText = "#" + rank.ToString(CultureInfo.InvariantCulture);
        ProcessName = row.ProcessName;
        PidText = row.Pid > 0
            ? $"PID {row.Pid.ToString(CultureInfo.InvariantCulture)} · {(isAlive ? "running" : "not running")}"
            : "System / idle";
        ExePath = row.ExePath;
        Color = Palette[(Math.Max(1, rank) - 1) % Palette.Length];
        DownText = FormatBytes(row.DownBytes);
        UpText = FormatBytes(row.UpBytes);
        TotalText = FormatBytes(row.TotalBytes);
        BarPercent = Math.Clamp(row.TotalBytes / (double)Math.Max(1, topTotal) * 100.0, 0, 100);
        SharePercent = windowTotal > 0 ? row.TotalBytes / (double)windowTotal * 100.0 : 0;
        ShareText = SharePercent >= 0.1 ? SharePercent.ToString("F1", CultureInfo.InvariantCulture) + "%" : "<0.1%";
        int minutes = (int)Math.Round(row.ActiveDuration.TotalMinutes);
        ActiveText = minutes <= 0 ? "active <1 min" : $"active {minutes} min of 60";
        Flows = row.Flows.Select(f => new NetworkFlowVm(f, row.TotalBytes)).ToList();
        FlowsHeader = Flows.Count == 0
            ? "No destination recorded"
            : $"{Flows.Count} destination{(Flows.Count == 1 ? "" : "s")} - where the traffic went:";
        IsExpanded = expanded;
    }

    public string Key { get; }
    public NetworkUsageRow Row { get; }
    public int Pid { get; }
    public bool IsLive { get; }
    public bool HasProcess => Pid > 0 && !ProcessName.Equals("System", StringComparison.OrdinalIgnoreCase) && !ProcessName.Equals("Idle", StringComparison.OrdinalIgnoreCase);
    public bool CanEndProcess => HasProcess && IsLive;
    public double PeakDownBps => Row.PeakDownBps;
    public double PeakUpBps => Row.PeakUpBps;
    public int Rank { get; }
    public string RankText { get; }
    public string ProcessName { get; }
    public string PidText { get; }
    public string ExePath { get; }
    public string Color { get; }
    public string DownText { get; }
    public string UpText { get; }
    public string TotalText { get; }
    public string ActiveText { get; }
    public double BarPercent { get; }
    public double SharePercent { get; }
    public string ShareText { get; }
    public IReadOnlyList<NetworkFlowVm> Flows { get; }
    public string FlowsHeader { get; }
    public string FlowToggleText => IsExpanded ? "Hide destinations ▲" : $"Where? {Flows.Count} destination{(Flows.Count == 1 ? "" : "s")} ▼";

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (!SetProperty(ref _isExpanded, value)) return;
            OnPropertyChanged(nameof(FlowToggleText));
            _onExpanded(Key, value);
        }
    }

    private static string FormatBytes(long bytes)
    {
        double v = Math.Max(0, bytes);
        if (v < 1024) return v.ToString("F0", CultureInfo.InvariantCulture) + " B";
        if (v < 1024 * 1024) return (v / 1024).ToString("F1", CultureInfo.InvariantCulture) + " KB";
        if (v < 1024 * 1024 * 1024) return (v / 1024 / 1024).ToString("F1", CultureInfo.InvariantCulture) + " MB";
        return (v / 1024 / 1024 / 1024).ToString("F2", CultureInfo.InvariantCulture) + " GB";
    }
}

/// <summary>v15.0.5: one ranked process → endpoint flow row ("what went where"): process, host/IP:port, service, protocol, bytes, when.</summary>
public sealed class NetworkEndpointRowVm
{
    private static readonly string[] Palette = { "#34D399", "#38BDF8", "#A78BFA", "#FBBF24", "#F472B6", "#22D3EE", "#FB923C", "#4ADE80" };

    public NetworkEndpointRowVm(NetworkUsageRow row, NetworkFlowUsage flow, int rank, long windowBytes, long maxFlowBytes)
    {
        Key = row.Pid + "|" + row.ProcessName + "|" + flow.RemoteAddress + ":" + flow.RemotePort + "|" + flow.Protocol;
        RankText = "#" + rank.ToString(CultureInfo.InvariantCulture);
        WhatText = row.Pid > 0
            ? $"{row.ProcessName} (PID {row.Pid})"
            : row.ProcessName;
        string address = string.IsNullOrWhiteSpace(flow.RemoteAddress) ? "unknown" : flow.RemoteAddress;
        string service = NetworkUsageTracker.PortServiceName(flow.RemotePort);
        string host = string.IsNullOrWhiteSpace(flow.RemoteHost) || flow.RemoteHost == address ? "" : flow.RemoteHost;
        string endpoint = $"{address}:{flow.RemotePort}" + (service.Length > 0 ? $" ({service})" : "");
        WhereText = host.Length > 0 ? $"{host} · {endpoint}" : endpoint;
        string proto = flow.Protocol.StartsWith("TCP", StringComparison.OrdinalIgnoreCase) ? "TCP"
            : flow.Protocol.StartsWith("UDP", StringComparison.OrdinalIgnoreCase) ? "UDP" : flow.Protocol;
        ProtocolText = proto + (flow.Protocol.EndsWith("v6", StringComparison.OrdinalIgnoreCase) ? " · IPv6" : "");
        long total = flow.DownBytes + flow.UpBytes;
        BytesText = $"↓ {NetworkManagerViewModel.FormatBytes(flow.DownBytes)} · ↑ {NetworkManagerViewModel.FormatBytes(flow.UpBytes)}";
        DateTime firstLocal = flow.FirstSeenUtc.ToLocalTime();
        DateTime lastLocal = flow.LastSeenUtc.ToLocalTime();
        WhenText = firstLocal == lastLocal
            ? $"last seen {firstLocal:HH:mm}"
            : $"seen {firstLocal:HH:mm}–{lastLocal:HH:mm}";
        BarPercent = Math.Clamp(total / (double)Math.Max(1, maxFlowBytes) * 100.0, 0, 100);
        ShareText = windowBytes > 0 && total / (double)windowBytes >= 0.001
            ? (total / (double)windowBytes * 100.0).ToString("F1", CultureInfo.InvariantCulture) + "% of all traffic"
            : "<0.1% of all traffic";
        Color = Palette[(Math.Max(1, rank) - 1) % Palette.Length];
    }

    public string Key { get; }
    public string RankText { get; }
    public string WhatText { get; }
    public string WhereText { get; }
    public string ProtocolText { get; }
    public string BytesText { get; }
    public string WhenText { get; }
    public string ShareText { get; }
    public double BarPercent { get; }
    public string Color { get; }
}

/// <summary>One destination (remote endpoint) of a process: the "where" and "when".</summary>
public sealed class NetworkFlowVm
{
    public NetworkFlowVm(NetworkFlowUsage flow, long processTotal)
    {
        RemoteAddress = string.IsNullOrWhiteSpace(flow.RemoteAddress) ? "unknown" : flow.RemoteAddress;
        string service = NetworkUsageTracker.PortServiceName(flow.RemotePort);
        string host = string.IsNullOrWhiteSpace(flow.RemoteHost) || flow.RemoteHost == RemoteAddress ? "" : flow.RemoteHost;
        WhereText = host.Length > 0
            ? $"{host}  ({RemoteAddress}:{flow.RemotePort}{(service.Length > 0 ? " " + service : "")})"
            : $"{RemoteAddress}:{flow.RemotePort}{(service.Length > 0 ? "  (" + service + ")" : "")}";
        string proto = flow.Protocol.StartsWith("TCP", StringComparison.OrdinalIgnoreCase) ? "TCP"
            : flow.Protocol.StartsWith("UDP", StringComparison.OrdinalIgnoreCase) ? "UDP" : flow.Protocol;
        ProtocolText = proto + (flow.Protocol.EndsWith("v6", StringComparison.OrdinalIgnoreCase) ? " · IPv6" : "");
        BytesText = $"{NetworkManagerViewModel.FormatBytes(flow.DownBytes)} down · {NetworkManagerViewModel.FormatBytes(flow.UpBytes)} up";
        long total = flow.DownBytes + flow.UpBytes;
        double share = processTotal > 0 ? total / (double)processTotal * 100.0 : 0;
        SharePercent = Math.Clamp(share, 0, 100);
        ShareText = share >= 0.1 ? share.ToString("F1", CultureInfo.InvariantCulture) + "% of app" : "<0.1% of app";
        DateTime firstLocal = flow.FirstSeenUtc.ToLocalTime();
        DateTime lastLocal = flow.LastSeenUtc.ToLocalTime();
        WhenText = firstLocal == lastLocal
            ? $"last seen {firstLocal:HH:mm}"
            : $"seen {firstLocal:HH:mm}–{lastLocal:HH:mm} ({((int)Math.Max(1, (lastLocal - firstLocal).TotalMinutes) + 1)} min)";
    }

    public string RemoteAddress { get; }
    public string WhereText { get; }
    public string ProtocolText { get; }
    public string BytesText { get; }
    public string WhenText { get; }
    public double SharePercent { get; }
    public string ShareText { get; }
}

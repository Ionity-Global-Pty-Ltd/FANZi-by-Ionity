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
/// v15: "SHOW what processes are holding up the GPU" - the GPU Monitor inside the Task Manager.
/// Live: board summary line (temp, fan %, power W, VRAM used/total, GPU %) + processes ranked by VRAM and
/// engine utilisation. Last 60 minutes + saved days: charts and "held for X min" ranking, built from the
/// same 3-second sampler that writes gpu\gpu-YYYYMMDD.jsonl and gpu\vram_watch.txt.
/// </summary>
public sealed partial class TaskManagerViewModel
{
    private readonly GpuUsageTracker _gpuTracker = new();
    private readonly VramGuardService _vramGuard = new();
    private System.Timers.Timer? _gpuUiTimer;
    private int _gpuRefreshBusy;
    private GpuUsageSnapshot? _gpuRecentCache;
    private DateTime _gpuRecentCacheAt = DateTime.MinValue;
    private readonly HashSet<string> _gpuRecentExpanded = new(StringComparer.Ordinal);
    private readonly HashSet<string> _gpuHistoryExpanded = new(StringComparer.Ordinal);
    private bool _gpuConfigured;

    /// <summary>v15.0.8: latest nvidia-smi board summary (exact VRAM used / total) so the hero VRAM dial and Watchman use the real 10 GB total, not LHM's misread total.</summary>
    public GpuSummary? LatestGpuSummary => _gpuTracker.Latest?.Summary;

    public ObservableCollection<GpuProcessRowVm> GpuLiveProcesses { get; } = new();
    public ObservableCollection<GpuProcessUsageRowVm> GpuRecentRows { get; } = new();
    public ObservableCollection<GpuProcessUsageRowVm> GpuHistoryRows { get; } = new();
    public ObservableCollection<string> GpuHistoryDateOptions { get; } = new();

    [ObservableProperty] private string _gpuSummaryLine = "Reading GPU sensors...";
    [ObservableProperty] private string _gpuStatus = "GPU monitor is waiting for settings to load...";
    [ObservableProperty] private string _gpuLiveHeader = "WHO IS HOLDING THE GPU RIGHT NOW (TOP TO LOW)";
    [ObservableProperty] private bool _isGpuPanelExpanded = true;
    [ObservableProperty] private bool _isGpuHistoryExpanded;
    [ObservableProperty] private string _vramGuardStatus = "VRAM Guard is on - first check runs within 30 seconds.";
    [ObservableProperty] private string _vramGuardLastEvent = "";
    [ObservableProperty] private bool _hasGpuLiveProcesses;
    [ObservableProperty] private string _gpuRecentTotalsText = "No GPU samples in the last 60 minutes yet.";
    [ObservableProperty] private IReadOnlyList<ChartSeries>? _gpuChartSeries;
    [ObservableProperty] private DateTime _gpuChartStartUtc = DateTime.UtcNow.AddMinutes(-60);
    [ObservableProperty] private DateTime _gpuChartEndUtc = DateTime.UtcNow;
    [ObservableProperty] private bool _hasGpuRecentRows;

    [ObservableProperty] private int _gpuHistoryDateIndex = -1;
    [ObservableProperty] private string _gpuHistoryStatus = "Pick a day and press 'Load Day' to read the saved GPU history.";
    [ObservableProperty] private string _gpuHistoryTotalsText = "";
    [ObservableProperty] private IReadOnlyList<ChartSeries>? _gpuHistoryChartSeries;
    [ObservableProperty] private DateTime _gpuHistoryChartStartUtc = DateTime.Today.ToUniversalTime();
    [ObservableProperty] private DateTime _gpuHistoryChartEndUtc = DateTime.Today.AddDays(1).ToUniversalTime();
    [ObservableProperty] private bool _hasGpuHistoryRows;
    [ObservableProperty] private bool _isLoadingGpuHistory;

    public IRelayCommand ToggleGpuPanelCommand { get; private set; } = null!;
    public IRelayCommand RefreshGpuHistoryDatesCommand { get; private set; } = null!;
    public IRelayCommand LoadGpuHistoryCommand { get; private set; } = null!;
    public IRelayCommand OpenGpuLogsFolderCommand { get; private set; } = null!;
    public IRelayCommand OpenVramWatchCommand { get; private set; } = null!;

    private void InitializeGpuUi()
    {
        ToggleGpuPanelCommand = new RelayCommand(() => IsGpuPanelExpanded = !IsGpuPanelExpanded);
        RefreshGpuHistoryDatesCommand = new RelayCommand(RefreshGpuHistoryDates);
        LoadGpuHistoryCommand = new AsyncRelayCommand(LoadGpuHistoryAsync);
        OpenGpuLogsFolderCommand = new RelayCommand(OpenGpuLogsFolder);
        OpenVramWatchCommand = new RelayCommand(OpenVramWatch);

        RefreshGpuHistoryDates();
        // v15 perf: 5 s UI refresh (was 3 s); the sampler itself runs every 5 s too.
        _gpuUiTimer = new System.Timers.Timer(5000) { AutoReset = true };
        _gpuUiTimer.Elapsed += (_, _) => _ = RefreshGpuUiAsync();
        _gpuUiTimer.Start();
    }

    /// <summary>Called when settings are loaded / changed: starts sampling and applies history on/off + retention.</summary>
    public void ConfigureGpuTracking(bool historyEnabled, int retentionDays)
    {
        _gpuConfigured = true;
        _gpuTracker.HistoryEnabled = historyEnabled;
        _gpuTracker.RetentionDays = retentionDays;
        _gpuTracker.Start();
        GpuStatus = historyEnabled
            ? $"Sampling every 3 s - saved per minute to {DiagnosticsFolder.GpuDirectory}"
            : "History saving is OFF in Settings -> Logs & Diagnostics - live GPU view still works.";
        _ = RefreshGpuUiAsync();
    }

    /// <summary>v15: configures the native VRAM Guard (checks every 30 s using the GPU sample FANZi already collects).</summary>
    public void ConfigureVramGuard(bool enabled, bool autoHeal)
    {
        _vramGuard.Enabled = enabled;
        _vramGuard.AutoHeal = autoHeal;
        if (!enabled)
        {
            VramGuardStatus = "VRAM Guard is OFF - no automatic VRAM leak healing or HIGH-VRAM warnings.";
            VramGuardLastEvent = "";
        }
        else if (VramGuardStatus.StartsWith("VRAM Guard is OFF", StringComparison.Ordinal) || VramGuardStatus.Length == 0)
        {
            VramGuardStatus = "VRAM Guard is on - first check runs within 30 seconds.";
        }
    }

    private void DisposeGpuUi()
    {
        try { _gpuUiTimer?.Stop(); } catch { }
        try { _gpuUiTimer?.Dispose(); } catch { }
        _gpuUiTimer = null;
        try { _vramGuard.Dispose(); } catch { }
        try { _gpuTracker.Dispose(); } catch { }
    }

    private void OpenGpuLogsFolder()
    {
        try
        {
            Directory.CreateDirectory(DiagnosticsFolder.GpuDirectory);
            Process.Start(new ProcessStartInfo(DiagnosticsFolder.GpuDirectory) { UseShellExecute = true });
        }
        catch (Exception ex) { AppLog.Warn("Could not open GPU logs folder", ex); }
    }

    private void OpenVramWatch()
    {
        try
        {
            string path = _gpuTracker.VramWatchFilePath;
            if (File.Exists(path))
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            else
                OpenGpuLogsFolder();
        }
        catch (Exception ex) { AppLog.Warn("Could not open vram_watch.txt", ex); }
    }

    private void RefreshGpuHistoryDates()
    {
        var dates = _gpuTracker.GetAvailableDates();
        string? previous = GpuHistoryDateIndex >= 0 && GpuHistoryDateIndex < GpuHistoryDateOptions.Count
            ? GpuHistoryDateOptions[GpuHistoryDateIndex] : null;
        GpuHistoryDateOptions.Clear();
        foreach (var d in dates) GpuHistoryDateOptions.Add(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (GpuHistoryDateOptions.Count == 0) { GpuHistoryDateIndex = -1; return; }
        int idx = previous is not null ? GpuHistoryDateOptions.IndexOf(previous) : -1;
        GpuHistoryDateIndex = idx >= 0 ? idx : GpuHistoryDateOptions.Count - 1;
    }

    private async Task RefreshGpuUiAsync()
    {
        if (Interlocked.Exchange(ref _gpuRefreshBusy, 1) == 1) return;
        try
        {
            var live = _gpuTracker.Latest;
            // VRAM Guard runs at most every 30 s (throttled inside the service); it uses the same GPU sample.
            VramGuardStatus? guardStatus = live is null ? null : await _vramGuard.ObserveAsync(live).ConfigureAwait(false);
            // v15 perf: the 60-minute ranking/chart only needs a new snapshot every 15 s - re-reading today's
            // GPU JSONL every tick was wasted work. The live panel above still updates every 5 s.
            GpuUsageSnapshot recent;
            if (_gpuRecentCache is { } cached && DateTime.UtcNow - _gpuRecentCacheAt < TimeSpan.FromSeconds(15))
                recent = cached;
            else
            {
                recent = await Task.Run(() => _gpuTracker.GetRecentSnapshot(TimeSpan.FromMinutes(60))).ConfigureAwait(false);
                _gpuRecentCache = recent;
                _gpuRecentCacheAt = DateTime.UtcNow;
            }
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                ApplyGpuLive(live);
                ApplyGpuRecent(recent);
                if (guardStatus is not null)
                {
                    VramGuardStatus = guardStatus.Summary;
                    VramGuardLastEvent = guardStatus.LastEvent ?? string.Empty;
                }
            });
        }
        catch (Exception ex) { AppLog.Warn("GPU monitor refresh failed", ex); }
        finally { Interlocked.Exchange(ref _gpuRefreshBusy, 0); }
    }

    private void ApplyGpuLive(GpuUsageSample? sample)
    {
        if (sample is null)
        {
            GpuSummaryLine = "Waiting for the first GPU sample...";
            HasGpuLiveProcesses = false;
            return;
        }
        GpuSummary s = sample.Summary;
        GpuSummaryLine = GpuSummary.FormatNvidiaLine(s.TemperatureC, s.FanPercent, s.PowerW, s.MemoryUsedMb, s.MemoryTotalMb, s.GpuPercent)
                         + (string.IsNullOrWhiteSpace(s.PState) ? "" : "  · P-state " + s.PState);
        var rows = sample.Processes
            .Select(p => new GpuProcessRowVm(p))
            .ToList();
        double topVram = rows.Count > 0 ? Math.Max(1, rows.Max(r => r.DedicatedMb + r.SharedMb)) : 1;
        double topGpu = rows.Count > 0 ? Math.Max(1, rows.Max(r => r.GpuPercent)) : 1;
        foreach (var r in rows) r.SetBars(topVram, topGpu);
        CollectionSync.Sync(GpuLiveProcesses, rows, r => r.Pid + "|" + r.Name);
        HasGpuLiveProcesses = rows.Count > 0;
    }

    private void ApplyGpuRecent(GpuUsageSnapshot snapshot)
    {
        GpuChartStartUtc = snapshot.FromUtc;
        GpuChartEndUtc = snapshot.ToUtc;
        GpuChartSeries = BuildGpuSeries(snapshot);
        if (snapshot.Rows.Count == 0 && snapshot.SampleMinutes == 0)
        {
            GpuRecentRows.Clear();
            HasGpuRecentRows = false;
            GpuRecentTotalsText = "No GPU samples recorded in the last 60 minutes yet - the table above is live.";
            return;
        }
        HasGpuRecentRows = true;
        GpuRecentTotalsText = $"Last 60 min: peak {snapshot.PeakGpuPercent:F0}% GPU · peak {snapshot.PeakMemoryUsedMb:F0} MB VRAM · peak {snapshot.PeakTemperatureC:F0} °C · peak {snapshot.PeakPowerW:F0} W";
        CollectionSync.Sync(GpuRecentRows, BuildGpuRows(snapshot, 60, _gpuRecentExpanded), r => r.Key);
    }

    private async Task LoadGpuHistoryAsync()
    {
        if (IsLoadingGpuHistory) return;
        if (GpuHistoryDateIndex < 0 || GpuHistoryDateIndex >= GpuHistoryDateOptions.Count)
        {
            GpuHistoryStatus = "No saved GPU history yet. Days appear here after FANZi has recorded samples.";
            return;
        }
        if (!DateTime.TryParseExact(GpuHistoryDateOptions[GpuHistoryDateIndex], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date))
            return;
        IsLoadingGpuHistory = true;
        GpuHistoryStatus = $"Loading {date:yyyy-MM-dd} from {DiagnosticsFolder.GpuDirectory} ...";
        try
        {
            var snapshot = await Task.Run(() => _gpuTracker.GetHistorySnapshot(date)).ConfigureAwait(true);
            GpuHistoryChartStartUtc = snapshot.FromUtc;
            GpuHistoryChartEndUtc = snapshot.ToUtc;
            GpuHistoryChartSeries = BuildGpuSeries(snapshot);
            GpuHistoryRows.Clear();
            if (snapshot.Rows.Count == 0)
            {
                HasGpuHistoryRows = false;
                GpuHistoryTotalsText = "";
                GpuHistoryStatus = $"No GPU rows saved for {date:yyyy-MM-dd}.";
            }
            else
            {
                foreach (var row in BuildGpuRows(snapshot, 24 * 60, _gpuHistoryExpanded)) GpuHistoryRows.Add(row);
                HasGpuHistoryRows = true;
                GpuHistoryTotalsText = $"{date:yyyy-MM-dd}: peak {snapshot.PeakGpuPercent:F0}% GPU · peak {snapshot.PeakMemoryUsedMb:F0} MB VRAM · peak {snapshot.PeakTemperatureC:F0} °C · peak {snapshot.PeakPowerW:F0} W · {snapshot.SampleMinutes} sampled min";
                GpuHistoryStatus = $"Loaded {date:yyyy-MM-dd} from gpu-{date:yyyyMMdd}.jsonl";
            }
        }
        catch (Exception ex)
        {
            GpuHistoryStatus = "Could not load GPU history: " + ex.Message;
            AppLog.Warn("GPU history load failed", ex);
        }
        finally { IsLoadingGpuHistory = false; }
    }

    private static IReadOnlyList<ChartSeries> BuildGpuSeries(GpuUsageSnapshot snapshot)
    {
        var gpu = snapshot.Timeline.Select(p => new ChartPoint(p.MinuteUtc, p.GpuPercent)).ToList();
        var vram = snapshot.Timeline.Select(p => new ChartPoint(p.MinuteUtc, p.MemoryUsedMb)).ToList();
        return new[]
        {
            new ChartSeries("GPU %", "#A78BFA", gpu),
            new ChartSeries("VRAM MB", "#34D399", vram),
        };
    }

    private List<GpuProcessUsageRowVm> BuildGpuRows(GpuUsageSnapshot snapshot, int windowMinutes, HashSet<string> expandedSet)
    {
        int topHeld = snapshot.Rows.Count > 0 ? Math.Max(1, snapshot.Rows[0].HeldMinutes) : 1;
        double topVram = snapshot.Rows.Count > 0 ? Math.Max(1, snapshot.Rows.Max(r => r.PeakDedicatedMb)) : 1;
        var list = new List<GpuProcessUsageRowVm>(snapshot.Rows.Count);
        int rank = 1;
        foreach (var r in snapshot.Rows)
            list.Add(new GpuProcessUsageRowVm(r, rank++, windowMinutes, topHeld, topVram));
        return list;
    }
}

/// <summary>One live GPU process: engine utilisation % and VRAM (dedicated + shared).</summary>
public sealed class GpuProcessRowVm
{
    public GpuProcessRowVm(GpuProcessReading reading)
    {
        Pid = reading.Pid;
        Name = reading.ProcessName;
        PidText = "PID " + reading.Pid.ToString(CultureInfo.InvariantCulture);
        GpuPercent = reading.GpuPercent;
        DedicatedMb = reading.DedicatedMb;
        SharedMb = reading.SharedMb;
        GpuText = reading.GpuPercent.ToString("F1", CultureInfo.InvariantCulture) + "%";
        VramText = reading.DedicatedMb.ToString("F0", CultureInfo.InvariantCulture) + " MB VRAM" +
                   (reading.SharedMb >= 1 ? " · " + reading.SharedMb.ToString("F0", CultureInfo.InvariantCulture) + " MB shared" : "");
    }

    public int Pid { get; }
    public string Name { get; }
    public string PidText { get; }
    public double GpuPercent { get; }
    public double DedicatedMb { get; }
    public double SharedMb { get; }
    public string GpuText { get; }
    public string VramText { get; }
    public double VramBarPercent { get; private set; }
    public double GpuBarPercent { get; private set; }

    internal void SetBars(double topVram, double topGpu)
    {
        VramBarPercent = Math.Clamp((DedicatedMb + SharedMb) / topVram * 100.0, 0, 100);
        GpuBarPercent = Math.Clamp(GpuPercent / topGpu * 100.0, 0, 100);
    }
}

/// <summary>One process in the GPU history ranking: peak utilisation/VRAM and how long it held the GPU.</summary>
public sealed class GpuProcessUsageRowVm
{
    private static readonly string[] Palette = { "#A78BFA", "#34D399", "#38BDF8", "#FBBF24", "#F472B6", "#22D3EE", "#FB923C", "#4ADE80" };

    public GpuProcessUsageRowVm(GpuProcessUsageRow row, int rank, int windowMinutes, int topHeldMinutes, double topVramMb)
    {
        Key = row.Pid + "|" + row.ProcessName;
        RankText = "#" + rank.ToString(CultureInfo.InvariantCulture);
        Rank = rank;
        Pid = row.Pid;
        ProcessName = row.ProcessName;
        PidText = "PID " + row.Pid.ToString(CultureInfo.InvariantCulture);
        Color = Palette[(Math.Max(1, rank) - 1) % Palette.Length];
        int held = row.HeldMinutes;
        HeldText = held <= 0
            ? "only briefly (under 1 min)"
            : $"held the GPU for {held} min of the last {windowMinutes} min";
        HeldShortText = held <= 0 ? "<1 min" : held + " min";
        HeldBarPercent = Math.Clamp(held / (double)Math.Max(1, topHeldMinutes) * 100.0, 0, 100);
        PeakGpuText = row.PeakGpuPercent.ToString("F0", CultureInfo.InvariantCulture) + "%";
        PeakVramText = row.PeakDedicatedMb.ToString("F0", CultureInfo.InvariantCulture) + " MB";
        VramBarPercent = Math.Clamp(row.PeakDedicatedMb / Math.Max(1, topVramMb) * 100.0, 0, 100);
        DetailText = $"peak {PeakGpuText} GPU · peak {PeakVramText} VRAM" +
                     (row.PeakSharedMb >= 1 ? " · " + row.PeakSharedMb.ToString("F0", CultureInfo.InvariantCulture) + " MB shared" : "");
    }

    public string Key { get; }
    public string RankText { get; }
    public int Rank { get; }
    public int Pid { get; }
    public string ProcessName { get; }
    public string PidText { get; }
    public string Color { get; }
    public string HeldText { get; }
    public string HeldShortText { get; }
    public double HeldBarPercent { get; }
    public string PeakGpuText { get; }
    public string PeakVramText { get; }
    public double VramBarPercent { get; }
    public string DetailText { get; }
}

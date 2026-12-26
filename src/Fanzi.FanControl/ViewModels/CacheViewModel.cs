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
public sealed partial class NetworkChangeEventVm : ObservableObject
{
    public NetworkChangeEventVm(NetworkChangeEvent e)
    {
        Event = e;
        TimeText = e.TimeLocal.ToString("HH:mm:ss");
        ChangeColor = e.Change == "OPENED" ? "#34D399" : e.Danger == "Blocked" ? "#F87171" : "#94A3B8";
        ProcessText = $"{e.ProcessName} (PID {e.Pid})";
        EndpointText = string.IsNullOrEmpty(e.Service) ? e.Remote : $"{e.Remote}  ·  {e.Service}";
        DangerColor = e.Danger == "Blocked" ? "#F87171"
            : e.Danger == "Danger" ? "#F87171"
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

    /// <summary>v15.4.0: endpoint location (This PC / Private LAN / Country · City · ISP) captured with the event.</summary>
    public string Location => Event.Location;
    public bool HasLocation => !string.IsNullOrWhiteSpace(Event.Location);

    // ── v15.4.0 TRACK THE TRACKER details (the "Info" dropdown on every row) ──
    public string Origin => Event.Origin;
    public string Org => Event.Org;
    public string Asn => Event.Asn;
    public string ReverseDns => Event.ReverseDns;
    public bool IsVpn => Event.IsVpn;
    public bool IsTor => Event.IsTor;
    public bool IsHosting => Event.IsHosting;
    public string TrackerTag => Event.IsVpn ? "VPN" : Event.IsTor ? "TOR" : Event.IsHosting ? "HOSTING" : Event.Org.Length > 0 ? Event.Org : "";
    public bool HasTrackerTag => TrackerTag.Length > 0;
    public bool HasTrackerDetails => Event.Org.Length > 0 || Event.Asn.Length > 0 || Event.ReverseDns.Length > 0 || Event.IsVpn || Event.IsHosting || Event.IsTor;

    /// <summary>One-line tracker summary shown when the Info dropdown is opened.</summary>
    public string TrackerSummary
    {
        get
        {
            var parts = new List<string>();
            if (Event.Origin.Length > 0) parts.Add("Origin: " + Event.Origin);
            if (Event.Org.Length > 0) parts.Add("Org: " + Event.Org);
            if (Event.Asn.Length > 0) parts.Add("ASN: " + Event.Asn);
            if (Event.ReverseDns.Length > 0) parts.Add("Reverse DNS: " + Event.ReverseDns);
            if (Event.IsVpn) parts.Add("VPN exit node - pinned to the VPN provider's datacenter");
            if (Event.IsTor) parts.Add("Tor exit node");
            if (Event.IsHosting) parts.Add("Datacenter / hosting range");
            if (Event.MachineId.Length > 0) parts.Add("Machine: " + Event.MachineId);
            return parts.Count == 0 ? "No tracker data captured yet for this endpoint." : string.Join(" · ", parts);
        }
    }

    [ObservableProperty] private bool _isInfoOpen;
}

/// <summary>
/// v15.3.0: best-effort "where does this connection lead" in plain words - loopback, private LAN, link-local,
/// broadcast, or a public IP resolved to Country · City (ISP) by a free IP-geo HTTP API. Cached per IP; never
/// throws and never calls out for private / loopback addresses.
/// </summary>
public static class GeoLocationResolver
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Net.Http.HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };

    /// <summary>Sync, instant classification for local/private addresses. Returns "" when a lookup is needed.</summary>
    public static string DescribeLocal(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return "Local / loopback";
        var h = host.Trim('[', ']').Trim();
        if (h == "localhost" || h == "::1" || h == "0.0.0.0" || h == "*") return "This PC (loopback)";
        if (System.Net.IPAddress.TryParse(h, out var ip))
        {
            if (System.Net.IPAddress.IsLoopback(ip)) return "This PC (loopback)";
            var b = ip.GetAddressBytes();
            if (b.Length == 4)
            {
                if (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168)) return "Private LAN (" + h + ")";
                if (b[0] == 169 && b[1] == 254) return "Link-local (no network)";
                if (b[0] == 127) return "This PC (loopback)";
                if (b[0] >= 224) return "Multicast / reserved";
            }
            else if (ip.IsIPv6LinkLocal) return "Link-local (IPv6)";
            else if (ip.IsIPv6SiteLocal) return "Private LAN (IPv6)";
        }
        return "";
    }

    /// <summary>Resolves a remote host to a friendly location string. Public IPs use ipwho.is (free, no key) with cache.</summary>
    public static async Task<string> DescribeAsync(string host)
    {
        string local = DescribeLocal(host);
        if (local.Length > 0) return local;
        string key = host.Trim('[', ']');
        if (Cache.TryGetValue(key, out string? cached)) return cached;
        try
        {
            using var resp = await Http.GetAsync("https://ipwho.is/" + Uri.EscapeDataString(key), CancellationToken.None).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return "Public · location lookup unavailable";
            using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
            var root = doc.RootElement;
            if (root.TryGetProperty("success", out var ok) && ok.ValueKind == System.Text.Json.JsonValueKind.False)
            {
                string msg = root.TryGetProperty("message", out var m) ? m.GetString() ?? "lookup failed" : "lookup failed";
                Cache[key] = "Public · " + msg;
                return Cache[key];
            }
            string country = root.TryGetProperty("country", out var c) ? c.GetString() ?? "" : "";
            string city = root.TryGetProperty("city", out var ci) ? ci.GetString() ?? "" : "";
            string conn = root.TryGetProperty("connection", out var cn) && cn.TryGetProperty("isp", out var isp) ? isp.GetString() ?? "" : "";
            string place = string.Join(" · ", new[] { country, city, conn }.Where(s => !string.IsNullOrWhiteSpace(s)));
            string result = place.Length > 0 ? place : "Public IP";
            Cache[key] = result;
            return result;
        }
        catch
        {
            return "Public · location lookup unavailable";
        }
    }
}

/// <summary>v15.3.0: one row in the Cache X-Ray network dropdown - a listening port, a destination or a port closed from here.</summary>
public sealed partial class PortViewVm : ObservableObject
{
    private PortViewVm(string processName, int pid, string local, string remote, int port, string service, string location, bool isListening, bool isBlocked)
    {
        ProcessName = processName;
        Pid = pid;
        Local = local;
        Remote = remote;
        Port = port;
        Service = service;
        _location = location;
        IsListening = isListening;
        IsBlocked = isBlocked;
    }

    public static PortViewVm FromListener(PortScanResult l) =>
        new(l.ProcessName ?? "System", l.ProcessId ?? 0, "0.0.0.0:" + l.Port, "Listening on port " + l.Port, l.Port,
            NetworkUsageTracker.PortServiceName(l.Port), "All interfaces (this PC)", isListening: true, isBlocked: false);

    public static PortViewVm FromListener(int port, string processName, int pid, string local) =>
        new(string.IsNullOrWhiteSpace(processName) ? "System" : processName, pid, string.IsNullOrWhiteSpace(local) ? "0.0.0.0:" + port : local,
            "Listening on port " + port, port, NetworkUsageTracker.PortServiceName(port), "All interfaces (this PC)", isListening: true, isBlocked: false);

    public static PortViewVm FromConnection(ActiveTcpConnection c) =>
        new(c.ProcessName, c.Pid, c.Local, c.Remote, c.RemotePort, c.Service, GeoLocationResolver.DescribeLocal(RemoteHost(c.Remote)),
            isListening: false, isBlocked: false);

    internal static string RemoteHost(string remote)
    {
        int i = remote.LastIndexOf(':');
        return i > 0 ? remote[..i] : remote;
    }

    public string ProcessName { get; }
    public int Pid { get; }
    public string Local { get; }
    public string Remote { get; }
    public int Port { get; }
    public string Service { get; }
    public bool IsListening { get; }
    [ObservableProperty] private bool _isBlocked;
    [ObservableProperty] private string _location;
    [ObservableProperty] private string _statusText = "";

    public string ProcessText => $"{ProcessName} (PID {Pid})";
    public string LocalText => Local;
    public string RemoteText => string.IsNullOrEmpty(Service) ? Remote : $"{Remote}  ·  {Service}";
    public string LocationText => Location.Length > 0 ? Location : "Public · hover or tap Locate";
    public string RemoteHostName => RemoteHost(Remote);
    public string KindBadge => IsBlocked ? "BLOCKED" : IsListening ? "LISTENING" : "OUTBOUND";
    public string KindColor => IsBlocked ? "#F87171" : IsListening ? "#34D399" : "#7DD3FC";
    public string ActionLabel => IsBlocked ? "Blocked ✓" : IsListening ? "Close port" : "Close";
    public bool CanClose => !IsBlocked;

    public void MarkBlocked(bool ok)
    {
        IsBlocked = true;
        StatusText = ok ? "Closed from FANZi · owning process stopped" : "Could not close (needs Administrator)";
        OnPropertyChanged(nameof(KindBadge)); OnPropertyChanged(nameof(KindColor)); OnPropertyChanged(nameof(ActionLabel)); OnPropertyChanged(nameof(CanClose));
    }

    public void SetLocation(string location) => Location = location;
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
    private readonly List<NetworkChangeEventVm> _allNetworkEvents = new();
    private readonly List<PortViewVm> _allPorts = new();
    private readonly PortScannerService _portScanner = new();

    /// <summary>v15.3.0: view filter for the network dropdown - "All", "Opened", "Closed", "Blocked" (ports closed from here).</summary>
    public IReadOnlyList<string> NetworkFilterOptions { get; } = new[] { "All connection changes", "Opened", "Closed", "Ports closed from here" };

    /// <summary>v15.3.0: which list the dropdown shows - "Connections" (live listeners + destinations with location) or "Ports &amp; blocked".</summary>
    public IReadOnlyList<string> NetworkModeOptions { get; } = new[] { "Live connections & places", "Listening ports & blocked ports" };

    public ObservableCollection<NetworkChangeEventVm> VisibleNetworkEvents { get; } = new();
    public ObservableCollection<PortViewVm> VisiblePorts { get; } = new();
    [ObservableProperty] private int _selectedNetworkFilterIndex;
    [ObservableProperty] private int _selectedNetworkModeIndex;
    [ObservableProperty] private bool _isNetworkPanelExpanded = true;
    [ObservableProperty] private string _networkSummaryText = "No connections measured yet.";
    [ObservableProperty] private string _portActionStatus = "";
    [ObservableProperty] private int _blockedCount;
    [ObservableProperty] private bool _hasVisibleNetworkItems;
    [ObservableProperty] private bool _isNetworkPortsMode;
    [ObservableProperty] private string _networkFilterSummary = "";

    partial void OnSelectedNetworkFilterIndexChanged(int value) => ApplyNetworkFilter();
    partial void OnSelectedNetworkModeIndexChanged(int value)
    {
        IsNetworkPortsMode = value == 1;
        ApplyNetworkFilter();
    }

    [RelayCommand]
    private void ToggleNetworkPanel()
    {
        IsNetworkPanelExpanded = !IsNetworkPanelExpanded;
        if (IsNetworkPanelExpanded) _ = CheckConnectionsAsync();
    }

    [RelayCommand]
    private void RefreshPorts() => RefreshPortLists();

    /// <summary>v15.3.0: close an open port / listening service (kills the owning process, same as the Network tab) and list it under blocked.</summary>
    [RelayCommand]
    private void ClosePortNow(PortViewVm? port)
    {
        if (port is null) return;
        bool ok = _portScanner.ClosePort(port.Port);
        port.MarkBlocked(ok);
        if (ok)
        {
            BlockedCount = _allPorts.Count(p => p.IsBlocked);
            // v15.3.0: closed ports also show in the connection log so the dropdown's OPENED/CLOSED view stays consistent.
            var closed = new NetworkChangeEvent(DateTime.Now, "CLOSED", port.ProcessName, port.Pid, port.Remote, port.Service,
                "TCP", $"Port {port.Port} closed from FANZi (owning process stopped)", "Blocked", $"Closed by you · {port.Service}")
            {
                Location = port.IsListening ? "All interfaces (this PC)" : port.Location,
                MachineId = MachineId.Value,
            };
            var vm = new NetworkChangeEventVm(closed);
            NetworkEvents.Insert(0, vm);
            _allNetworkEvents.Insert(0, vm);
            HasNetworkEvents = true;
            _ = Task.Run(() => CacheInspectorService.AppendNetworkChangeArchive(new[] { closed }));
        }
        PortActionStatus = ok
            ? $"Port {port.Port} ({port.ProcessName}) closed - moved to Blocked ports."
            : $"Could not close port {port.Port} (needs Administrator or the process is protected).";
        ApplyNetworkFilter();
        _ = CheckConnectionsAsync();
    }

    /// <summary>v15.3.0: where a connection/port leads, explained in one line (loopback, LAN, or public IP with country/city/org lookup).</summary>
    [RelayCommand]
    private async Task ShowPortLocationAsync(PortViewVm? port)
    {
        if (port is null) return;
        if (port.IsListening || port.IsBlocked || string.IsNullOrWhiteSpace(port.Location) || port.Location.StartsWith("Public", StringComparison.OrdinalIgnoreCase))
        {
            string host = port.IsListening ? "0.0.0.0" : PortViewVm.RemoteHost(port.Remote);
            string loc = await GeoLocationResolver.DescribeAsync(host);
            port.SetLocation(loc);
        }
        PortActionStatus = $"{port.ProcessName} (PID {port.Pid}) · {port.Local} → {port.Remote} · {port.LocationText}";
    }

    [ObservableProperty] private bool _hasNetworkEvents;
    [ObservableProperty] private string _networkWatchStatus = "Network watch is paused until the Cache tab opens.";
    [ObservableProperty] private string _lastCheckText = "";
    [ObservableProperty] private string _archivePathDisplay = CacheInspectorService.CacheArchiveDirectory;

    /// <summary>v15.4.0: what this instance scans - All (Cache X-Ray) or ModelsOnly (the AI model caches tab).</summary>
    private readonly CacheInspectorService.CacheScanKind _scanKind;

    /// <summary>v15.4.0: true for the Cache X-Ray instance (shows the network section + cache controls); false for the AI Models tab.</summary>
    public bool IsCacheXray => _scanKind != CacheInspectorService.CacheScanKind.ModelsOnly;
    public string Title => IsCacheXray ? "CACHE X-RAY" : "AI MODELS";
    public string Subtitle => IsCacheXray
        ? "Cache sizes, sensitivity and live network activity"
        : "Local AI model folders (Ollama, HuggingFace, LM Studio, PyTorch, Gemma/LiteRT) - read-only, never wiped with browser data";
    public string ScanButtonLabel => IsCacheXray ? "SCAN CACHES" : "SCAN MODELS";

    public CacheViewModel() : this(CacheInspectorService.CacheScanKind.All) { }

    public CacheViewModel(CacheInspectorService.CacheScanKind scanKind)
    {
        _scanKind = scanKind;
        SelectedCategoryIndex = 0;
        SelectedSortIndex = 0;
        if (scanKind == CacheInspectorService.CacheScanKind.ModelsOnly)
        {
            Headline = "AI MODELS - no scan yet";
            ScanStatus = "Press SCAN MODELS to measure the local AI model folders (read-only).";
        }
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
            var result = await CacheInspectorService.ScanAsync(_scanKind, progress, cts.Token);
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

    /// <summary>
    /// v15.4.0: adds the endpoint Location (geo) and the hashed MachineId to each event. Local/private endpoints are
    /// classified instantly; public IPs use the cached ipwho.is lookup (bounded parallelism, never blocks the watch).
    /// </summary>
    private async Task<List<NetworkChangeEvent>> EnrichEventsAsync(IReadOnlyList<NetworkChangeEvent> events)
    {
        string machine = MachineId.Value;
        var hosts = events.Select(e => PortViewVm.RemoteHost(e.Remote)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var hits = new System.Collections.Concurrent.ConcurrentDictionary<string, TrackerHit>(StringComparer.OrdinalIgnoreCase);
        // v15.4.0 TRACK THE TRACKER: resolve each endpoint's real origin (org / ASN / reverse DNS / VPN / hosting). Local
        // endpoints resolve synchronously; public ones use the cached ipwho.is lookup (bounded parallelism).
        var pending = new List<Task>();
        using var gate = new SemaphoreSlim(3);
        foreach (string host in hosts)
        {
            if (string.IsNullOrWhiteSpace(host)) continue;
            if (TrackerResolver.LocalOrNull(host) is { } local) { hits[host] = local; continue; }
            pending.Add(Task.Run(async () =>
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try { hits[host] = await TrackerResolver.ResolveAsync(host).ConfigureAwait(false); }
                catch { /* offline: leave blank */ }
                finally { gate.Release(); }
            }));
        }
        if (pending.Count > 0) await Task.WhenAll(pending).ConfigureAwait(false);

        bool trackerLog = TrackerLogEnabled;
        return events.Select(e =>
        {
            string host = PortViewVm.RemoteHost(e.Remote);
            hits.TryGetValue(host, out var hit);
            if (hit is not null)
            {
                if (trackerLog)
                    _ = Task.Run(() => TrackerResolver.Log(e.ProcessName, e.Pid, e.Remote, e.Service, hit));
                return e with
                {
                    Location = hit.Location, MachineId = machine, Org = hit.Org, Asn = hit.Asn,
                    ReverseDns = hit.ReverseDns, Origin = hit.Origin, IsVpn = hit.IsVpn, IsTor = hit.IsTor, IsHosting = hit.IsHosting,
                };
            }
            return e with { Location = "", MachineId = machine };
        }).ToList();
    }

    /// <summary>v15.4.0: when on, every resolved endpoint writes a line to &lt;diagnostics&gt;\cache\tracker-log-YYYYMMDD.jsonl (org, ASN, reverse DNS, VPN/hosting flag).</summary>
    public bool TrackerLogEnabled { get; set; } = true;

    // ── v15.4.0: DNS cache - read, log (enableable), flush ──
    public ObservableCollection<DnsCacheEntry> DnsEntries { get; } = new();
    [ObservableProperty] private bool _dnsCacheOpen;
    [ObservableProperty] private bool _dnsLogEnabled = true;
    [ObservableProperty] private string _dnsStatus = "DNS cache not read yet.";
    [ObservableProperty] private bool _hasDnsEntries;

    [RelayCommand]
    private async Task ReadDnsCacheAsync()
    {
        DnsStatus = "Reading the DNS resolver cache...";
        var entries = await DnsCacheService.ReadAsync().ConfigureAwait(false);
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            DnsEntries.Clear();
            foreach (var e in entries) DnsEntries.Add(e);
            HasDnsEntries = DnsEntries.Count > 0;
            DnsStatus = DnsEntries.Count == 0
                ? "No DNS cache entries read (empty cache, or resolving cache not available on this OS)."
                : $"{DnsEntries.Count} DNS cache entr{(DnsEntries.Count == 1 ? "y" : "ies")} · logged to {DnsCacheService.DnsLogFileFor(DateTime.Now)}";
            if (DnsLogEnabled && DnsEntries.Count > 0) DnsCacheService.LogSnapshot(entries.ToList());
        });
    }

    [RelayCommand]
    private async Task FlushDnsCacheAsync()
    {
        var (ok, msg) = await DnsCacheService.FlushAsync().ConfigureAwait(false);
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            DnsStatus = (ok ? "Flushed: " : "Flush failed: ") + msg;
            if (ok) { DnsEntries.Clear(); HasDnsEntries = false; }
        });
        if (ok) _ = ReadDnsCacheAsync();
    }

    /// <summary>v15.4.0: Info dropdown on a network change row - toggles the TRACK THE TRACKER details.</summary>
    [RelayCommand]
    private void ToggleNetworkEventInfo(NetworkChangeEventVm? row)
    {
        if (row is null) return;
        row.IsInfoOpen = !row.IsInfoOpen;
        if (row.IsInfoOpen && !row.HasTrackerDetails)
        {
            // Not resolved yet (event arrived before tracker lookup or app restarted): resolve now on demand.
            string host = PortViewVm.RemoteHost(row.Event.Remote);
            _ = Task.Run(async () =>
            {
                var hit = await TrackerResolver.ResolveAsync(host).ConfigureAwait(false);
                PortActionStatus = $"{row.ProcessText} → {row.EndpointText} · {hit.Origin}";
            });
        }
    }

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
                // v15.4.0: every captured connection change carries the endpoint location (loopback/LAN instant, public IP
                // resolved to Country · City · ISP, cached) and the hashed machine id - in the archive and in the UI.
                events = await EnrichEventsAsync(events);
                await Task.Run(() => CacheInspectorService.AppendNetworkChangeArchive(events));
                foreach (var e in events)
                {
                    var vm = new NetworkChangeEventVm(e);
                    NetworkEvents.Insert(0, vm);
                    _allNetworkEvents.Insert(0, vm);
                }
                while (NetworkEvents.Count > 200) NetworkEvents.RemoveAt(NetworkEvents.Count - 1);
                while (_allNetworkEvents.Count > 400) _allNetworkEvents.RemoveAt(_allNetworkEvents.Count - 1);
                HasNetworkEvents = NetworkEvents.Count > 0;
            }
            ApplySendingInfo(conns);
            RefreshPortListsCore(conns);
            UpdateWatchStatus();
            ApplyNetworkFilter();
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
            {
                var vm = new NetworkChangeEventVm(e);
                NetworkEvents.Add(vm);
                _allNetworkEvents.Add(vm);
            }
            HasNetworkEvents = NetworkEvents.Count > 0;
        }
        catch { }
        ArchivePathDisplay = CacheInspectorService.ArchiveFileFor(DateTime.Now);
        ApplyNetworkFilter();
    }

    [RelayCommand]
    private void CheckConnectionsNow() => _ = CheckConnectionsAsync();

    [RelayCommand]
    private void ClearNetworkLogView()
    {
        NetworkEvents.Clear();
        _allNetworkEvents.Clear();
        HasNetworkEvents = false;
        UpdateWatchStatus();
        ApplyNetworkFilter();
        UpdateHeadline();
    }

    // ── v15.3.0: network dropdown lists (live destinations + listening ports + closed/blocked ports) ──

    private void RefreshPortListsCore(IReadOnlyList<ActiveTcpConnection> conns)
    {
        // Keep blocked entries first so a port closed from this session stays visible under "Ports closed from here".
        var blocked = _allPorts.Where(p => p.IsBlocked).ToList();
        _allPorts.Clear();
        _allPorts.AddRange(blocked);
        var seen = new HashSet<string>(blocked.Select(b => (b.IsListening ? "L:" : "C:") + b.Pid + ":" + b.Port), StringComparer.OrdinalIgnoreCase);
        // v15.3.0: listening sockets come from the same netstat snapshot as outbound connections so each row has the real PID
        // and process name (PortScannerService returns PID 0 for listeners). Fall back to the port scanner when netstat is empty.
        var listen = conns.Where(c => c.IsListening).Select(c => new { c.ProcessName, c.Pid, c.Local, Port = CacheInspectorService.ParsePortOf(c.Local) })
            .GroupBy(c => c.Port).Select(g => g.First()).OrderBy(l => l.Port).Take(80).ToList();
        if (listen.Count > 0)
        {
            foreach (var l in listen)
            {
                var vm = PortViewVm.FromListener(l.Port, l.ProcessName, l.Pid, l.Local);
                if (seen.Add("L:" + vm.Pid + ":" + vm.Port)) _allPorts.Add(vm);
            }
        }
        else
        {
            try
            {
                foreach (var l in _portScanner.GetListeningPorts().OrderBy(l => l.Port).Take(80))
                {
                    var vm = PortViewVm.FromListener(l);
                    if (seen.Add("L:" + vm.Pid + ":" + vm.Port)) _allPorts.Add(vm);
                }
            }
            catch { }
        }
        foreach (var c in conns.Where(c => !c.IsListening && c.RemotePort > 0)
                     .OrderByDescending(c => !c.IsLoopback).ThenBy(c => c.ProcessName, StringComparer.OrdinalIgnoreCase).Take(120))
        {
            var vm = PortViewVm.FromConnection(c);
            if (seen.Add("C:" + vm.Pid + ":" + vm.Port + ":" + vm.Remote)) _allPorts.Add(vm);
        }
        BlockedCount = _allPorts.Count(p => p.IsBlocked);
        OnPropertyChanged(nameof(BlockedCount));
    }

    private void RefreshPortLists()
    {
        RefreshPortListsCore(_lastConnections);
        ApplyNetworkFilter();
    }

    /// <summary>v15.3.0: fills VisibleNetworkEvents / VisiblePorts from the dropdown choices and updates the one-line summary.</summary>
    private void ApplyNetworkFilter()
    {
        VisibleNetworkEvents.Clear();
        VisiblePorts.Clear();
        IsNetworkPortsMode = SelectedNetworkModeIndex == 1;
        int filter = SelectedNetworkFilterIndex;

        if (!IsNetworkPortsMode)
        {
            IEnumerable<NetworkChangeEventVm> src = _allNetworkEvents;
            if (filter == 1) src = src.Where(e => e.Change == "OPENED");
            else if (filter == 2) src = src.Where(e => e.Change == "CLOSED");
            else if (filter == 3) src = src.Where(e => e.Danger.StartsWith("Blocked", StringComparison.OrdinalIgnoreCase) || e.Why.Contains("closed port", StringComparison.OrdinalIgnoreCase));
            var list = src.Take(120).ToList();
            foreach (var e in list) VisibleNetworkEvents.Add(e);
            NetworkFilterSummary = filter switch
            {
                1 => $"{list.Count} opened connection(s)",
                2 => $"{list.Count} closed connection(s)",
                3 => $"{list.Count} closed/blocked port(s)",
                _ => $"{list.Count} connection change(s) · {_lastConnections.Count(c => !c.IsListening && c.RemotePort > 0)} live now",
            };
            NetworkSummaryText = list.Count == 0
                ? "Nothing to show for this choice yet - pick another filter or check connections."
                : NetworkFilterSummary;
        }
        else
        {
            IEnumerable<PortViewVm> src = _allPorts;
            if (filter == 2) src = src.Where(p => p.IsBlocked);
            else if (filter == 1) src = src.Where(p => p.IsListening && !p.IsBlocked);
            else if (filter == 3) src = src.Where(p => !p.IsListening && !p.IsBlocked);
            var list = src.OrderBy(p => p.IsBlocked ? 0 : p.IsListening ? 1 : 2).ThenBy(p => p.Port).Take(160).ToList();
            foreach (var p in list) VisiblePorts.Add(p);
            int open = _allPorts.Count(p => p.IsListening && !p.IsBlocked);
            int outbound = _allPorts.Count(p => !p.IsListening && !p.IsBlocked);
            NetworkFilterSummary = $"{open} listening port(s) · {outbound} outbound connection(s) · {BlockedCount} closed from here";
            NetworkSummaryText = NetworkFilterSummary;
        }
        HasVisibleNetworkItems = IsNetworkPortsMode ? VisiblePorts.Count > 0 : VisibleNetworkEvents.Count > 0;
        OnPropertyChanged(nameof(IsNetworkPortsMode));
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

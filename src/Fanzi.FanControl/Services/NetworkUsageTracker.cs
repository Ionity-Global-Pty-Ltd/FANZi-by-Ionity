using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Microsoft.Diagnostics.Tracing.Session;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services;

/// <summary>One endpoint (remote IP:port) a process talked to, aggregated over the requested window.</summary>
public sealed record NetworkFlowUsage(
    string RemoteAddress,
    int RemotePort,
    string RemoteHost,
    string Protocol,
    long DownBytes,
    long UpBytes,
    DateTime FirstSeenUtc,
    DateTime LastSeenUtc);

/// <summary>One process ranked in the network usage window (what, how much, for how long, where to).</summary>
public sealed record NetworkUsageRow(
    int Pid,
    string ProcessName,
    string ExePath,
    long DownBytes,
    long UpBytes,
    TimeSpan ActiveDuration,
    IReadOnlyList<NetworkFlowUsage> Flows,
    double PeakDownBps = 0,
    double PeakUpBps = 0)
{
    public long TotalBytes => DownBytes + UpBytes;
}

/// <summary>One minute on the network timeline (chart series).</summary>
public sealed record NetworkMinutePoint(DateTime MinuteUtc, long DownBytes, long UpBytes);

/// <summary>Aggregated network usage for a window (last 60 minutes or a historical day).</summary>
public sealed record NetworkUsageSnapshot(
    DateTime FromUtc,
    DateTime ToUtc,
    long TotalDownBytes,
    long TotalUpBytes,
    IReadOnlyList<NetworkUsageRow> Rows,
    IReadOnlyList<NetworkMinutePoint> Timeline);

/// <summary>
/// v15: real per-process network usage history ("NetLimiter-plus").
/// Uses a kernel ETW session (Microsoft-Windows-Kernel-Network) to attribute every TCP/UDP byte to a PID
/// and remote endpoint, keeps the current minute in memory, and writes one compact JSONL row per
/// (minute, process, endpoint) to the dedicated diagnostics folder. The last-60-minutes view is rebuilt
/// from disk + the live minute, so it survives restarts.
/// Needs an elevated process for the kernel session (the installed FANZi manifest is requireAdministrator);
/// without elevation the tracker reports that honestly instead of inventing byte counts.
/// </summary>
public sealed class NetworkUsageTracker : IDisposable
{
    public const string FilePrefix = "network";
    public static readonly TimeSpan MaxRecentWindow = TimeSpan.FromMinutes(60);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly object _sync = new();
    private readonly Dictionary<string, FlowBucket> _current = new(StringComparer.Ordinal);
    private readonly Dictionary<int, ProcessIdentity> _processCache = new();
    private readonly Dictionary<string, DnsEntry> _dnsCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dnsPending = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _directoryOverride;
    private readonly Func<DateTime> _utcNow;

    private TraceEventSession? _session;
    private Task? _processing;
    private DateTime _currentMinuteUtc = DateTime.MinValue;
    private bool _disposed;
    private long _packetsSeen;

    public NetworkUsageTracker(string? directoryOverride = null, Func<DateTime>? utcNow = null)
    {
        _directoryOverride = string.IsNullOrWhiteSpace(directoryOverride) ? null : directoryOverride;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>When false the live 60-minute view still works, but nothing is written to the dedicated folder.</summary>
    public bool HistoryEnabled { get; set; } = true;

    /// <summary>Days of day files to keep. 0 = follow <see cref="DiagnosticsFolder.RetentionDays"/>.</summary>
    public int RetentionDays { get; set; }

    /// <summary>True while the kernel ETW session is running (real per-process byte counts available).</summary>
    public bool PerProcessBytesAvailable { get; private set; }

    /// <summary>Plain-language state of the tracker for the UI (never throws, never fakes numbers).</summary>
    public string Status { get; private set; } = "Network usage tracking has not started.";

    public DateTime? LastFlushUtc { get; private set; }

    public string Directory => _directoryOverride ?? DiagnosticsFolder.NetworkDirectory;

    private int EffectiveRetentionDays => RetentionDays > 0 ? RetentionDays : DiagnosticsFolder.RetentionDays;

    /// <summary>Starts the kernel ETW session. Safe to call more than once.</summary>
    public bool Start()
    {
        lock (_sync)
        {
            if (_disposed) return false;
            if (PerProcessBytesAvailable) return true;
        }

        if (!OperatingSystem.IsWindows())
        {
            Status = "Network usage history is available on Windows only.";
            return false;
        }

        try
        {
            if (TraceEventSession.IsElevated() != true)
            {
                Status = "Per-app network bytes need an elevated FANZi (kernel ETW session). Live adapter totals below are still accurate.";
                return false;
            }

            // Unique per process so two FANZi instances or a stale session never collide.
            var session = new TraceEventSession("FANZi-NetworkUsage-" + Environment.ProcessId) { StopOnDispose = true };
            session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);

            var source = session.Source;
            source.Kernel.TcpIpSend += d => OnPacket(d.ProcessID, d.daddr, d.dport, d.size, upload: true, "TCP");
            source.Kernel.TcpIpRecv += d => OnPacket(d.ProcessID, d.daddr, d.dport, d.size, upload: false, "TCP");
            source.Kernel.TcpIpSendIPV6 += d => OnPacket(d.ProcessID, d.daddr, d.dport, d.size, upload: true, "TCPv6");
            source.Kernel.TcpIpRecvIPV6 += d => OnPacket(d.ProcessID, d.daddr, d.dport, d.size, upload: false, "TCPv6");
            source.Kernel.UdpIpSend += d => OnPacket(d.ProcessID, d.daddr, d.dport, d.size, upload: true, "UDP");
            source.Kernel.UdpIpRecv += d => OnPacket(d.ProcessID, d.daddr, d.dport, d.size, upload: false, "UDP");
            source.Kernel.UdpIpSendIPV6 += d => OnPacket(d.ProcessID, d.daddr, d.dport, d.size, upload: true, "UDPv6");
            source.Kernel.UdpIpRecvIPV6 += d => OnPacket(d.ProcessID, d.daddr, d.dport, d.size, upload: false, "UDPv6");

            _session = session;
            _processing = Task.Run(() =>
            {
                try { source.Process(); }
                catch (Exception ex) { AppLog.Warn("Network usage ETW processing stopped", ex); }
                finally
                {
                    lock (_sync)
                    {
                        PerProcessBytesAvailable = false;
                        if (!_disposed) Status = "The network usage session stopped unexpectedly - press Refresh or restart FANZi.";
                    }
                }
            });

            PerProcessBytesAvailable = true;
            Status = "Tracking per-app network usage in real time (kernel ETW session).";
            return true;
        }
        catch (Exception ex)
        {
            try { _session?.Dispose(); } catch { }
            _session = null;
            PerProcessBytesAvailable = false;
            Status = "Per-app network tracking could not start: " + ex.Message;
            AppLog.Warn("Network usage tracker could not start", ex);
            return false;
        }
    }

    /// <summary>Stops the ETW session and flushes the current minute to disk.</summary>
    public void Stop()
    {
        TraceEventSession? session;
        lock (_sync)
        {
            FlushCurrentLocked();
            session = _session;
            _session = null;
            PerProcessBytesAvailable = false;
        }
        try { session?.Dispose(); } catch { }
        try { _processing?.Wait(1000); } catch { }
    }

    // ────────────────────────────── live ingest ──────────────────────────────

    private void OnPacket(int pid, IPAddress? remote, int port, int size, bool upload, string protocol)
    {
        if (pid <= 0 || size <= 0 || remote is null) return;
        if (remote.AddressFamily != AddressFamily.InterNetwork && remote.AddressFamily != AddressFamily.InterNetworkV6) return;
        if (IPAddress.IsLoopback(remote)) return; // local IPC is not network usage
        string ip = remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4().ToString() : remote.ToString();
        if (IsLocalOnly(ip)) return;

        DateTime now = _utcNow();
        DateTime minute = TruncateToMinute(now);

        lock (_sync)
        {
            if (_disposed) return;
            if (_currentMinuteUtc == DateTime.MinValue) _currentMinuteUtc = minute;
            else if (minute != _currentMinuteUtc) RollMinuteLocked(minute, now);

            string key = BucketKey(minute, pid, ip, port, protocol);
            if (!_current.TryGetValue(key, out FlowBucket? bucket))
            {
                ProcessIdentity id = ResolveProcessLocked(pid, now);
                bucket = new FlowBucket
                {
                    MinuteUtc = minute,
                    Pid = pid,
                    ProcessName = id.Name,
                    ExePath = id.ExePath,
                    RemoteAddress = ip,
                    RemotePort = port,
                    Protocol = protocol,
                    RemoteHost = DescribeHost(ip, LookupDnsLocked(ip)),
                    FirstSeenUtc = now,
                };
                _current[key] = bucket;
                EnsureDnsLocked(ip, now);
            }

            if (upload) bucket.UpBytes += size; else bucket.DownBytes += size;
            bucket.LastSeenUtc = now;
            _packetsSeen++;
        }
    }

    /// <summary>Writes the finished minute to disk and resets the live buffer.</summary>
    private void RollMinuteLocked(DateTime newMinute, DateTime now)
    {
        FlushCurrentLocked();
        _currentMinuteUtc = newMinute;

        // Housekeeping at most once a minute: drop stale process names and oversized DNS cache entries.
        if (_processCache.Count > 512)
        {
            foreach (int pid in _processCache.Where(kv => now - kv.Value.At > TimeSpan.FromMinutes(5)).Select(kv => kv.Key).ToList())
                _processCache.Remove(pid);
        }
        if (_dnsCache.Count > 4096)
        {
            foreach (string ip in _dnsCache.Where(kv => now - kv.Value.At > TimeSpan.FromHours(24)).Select(kv => kv.Key).ToList())
                _dnsCache.Remove(ip);
        }
    }

    private void FlushCurrentLocked()
    {
        if (_current.Count == 0) return;
        if (HistoryEnabled)
        {
            try
            {
                foreach (var day in _current.Values.GroupBy(b => b.MinuteUtc.ToLocalTime().Date))
                {
                    var lines = day.Select(b => JsonSerializer.Serialize(ToRow(b), JsonOptions)).ToList();
                    MetricsLogFile.AppendLines(Directory, FilePrefix, day.Key, lines, EffectiveRetentionDays);
                }
                LastFlushUtc = _utcNow();
            }
            catch (Exception ex)
            {
                AppLog.Warn("Network usage: flushing minute failed", ex);
            }
        }
        _current.Clear();
    }

    // ────────────────────────────── snapshots ──────────────────────────────

    /// <summary>Per-process usage for the last <paramref name="window"/> (capped at 60 minutes), top talkers first.</summary>
    public NetworkUsageSnapshot GetRecentSnapshot(TimeSpan window)
    {
        if (window <= TimeSpan.Zero) window = MaxRecentWindow;
        if (window > MaxRecentWindow) window = MaxRecentWindow;

        DateTime now = _utcNow();
        List<FlowBucket> pending;
        lock (_sync)
        {
            DateTime minute = TruncateToMinute(now);
            if (_currentMinuteUtc == DateTime.MinValue) _currentMinuteUtc = minute;
            else if (minute != _currentMinuteUtc) RollMinuteLocked(minute, now);
            pending = _current.Values.Select(Clone).ToList();
        }

        DateTime from = now - window;
        DateTime fromMinute = TruncateToMinute(from);
        var buckets = new List<FlowBucket>();
        foreach (FlowBucket row in ReadBuckets(from, now, applyDns: true))
            if (row.MinuteUtc >= fromMinute && row.MinuteUtc <= now)
                buckets.Add(row);
        buckets.AddRange(pending);

        return Aggregate(from, now, buckets, includeEmptyMinutes: true);
    }

    /// <summary>Per-process usage for one local calendar day, rebuilt from the persisted history file.</summary>
    public NetworkUsageSnapshot GetHistorySnapshot(DateTime localDate)
    {
        DateTime dayStartLocal = localDate.Date;
        DateTime fromUtc = dayStartLocal.ToUniversalTime();
        DateTime toLocal = dayStartLocal.AddDays(1);
        DateTime toUtc = toLocal.ToUniversalTime();
        var buckets = ReadBuckets(fromUtc, toUtc, applyDns: true).ToList();
        // Window is half-open [dayStart, nextDay): drop the midnight row of the next day.
        buckets = buckets.Where(b => b.MinuteUtc >= TruncateToMinute(fromUtc) && b.MinuteUtc < TruncateToMinute(toUtc)).ToList();
        // Half-open window [dayStart, nextDay): the next day's 00:00 minute is not part of this day.
        return Aggregate(fromUtc, toUtc, buckets, includeEmptyMinutes: true, includeEndMinute: false);
    }

    /// <summary>Local days that have a network history file, oldest first.</summary>
    public IReadOnlyList<DateTime> GetAvailableDates() => MetricsLogFile.AvailableDates(Directory, FilePrefix);

    private IEnumerable<FlowBucket> ReadBuckets(DateTime fromUtc, DateTime toUtc, bool applyDns)
    {
        DateTime firstDay = fromUtc.ToLocalTime().Date;
        DateTime lastDay = toUtc.ToLocalTime().Date;
        // Guard against a runaway range: the history view is one day, the live view one hour.
        if ((lastDay - firstDay).TotalDays > 31) lastDay = firstDay.AddDays(31);

        for (DateTime day = firstDay; day <= lastDay; day = day.AddDays(1))
        {
            foreach (string line in MetricsLogFile.ReadLines(Directory, FilePrefix, day))
            {
                NetworkLogRow? row;
                try { row = JsonSerializer.Deserialize<NetworkLogRow>(line, JsonOptions); }
                catch { continue; }
                if (row is null || string.IsNullOrWhiteSpace(row.T)) continue;
                if (!DateTime.TryParse(row.T, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime minute)) continue;
                if (minute < TruncateToMinute(fromUtc) || minute > toUtc) continue;

                string host = row.H ?? string.Empty;
                if (applyDns)
                {
                    string? dns = LookupDns(row.R);
                    string label = DescribeHost(row.R, dns);
                    if (label.Length > 0) host = label;
                }

                yield return new FlowBucket
                {
                    MinuteUtc = minute,
                    Pid = row.Pid,
                    ProcessName = string.IsNullOrWhiteSpace(row.P) ? "PID " + row.Pid.ToString() : row.P,
                    ExePath = row.Exe ?? string.Empty,
                    RemoteAddress = row.R ?? string.Empty,
                    RemotePort = row.Rp,
                    RemoteHost = host,
                    Protocol = row.Proto ?? string.Empty,
                    DownBytes = row.D,
                    UpBytes = row.U,
                    FirstSeenUtc = minute,
                    LastSeenUtc = minute,
                };
            }
        }
    }

    private NetworkUsageSnapshot Aggregate(DateTime fromUtc, DateTime toUtc, List<FlowBucket> buckets, bool includeEmptyMinutes, bool includeEndMinute = true)
    {
        // Merge duplicates (e.g. a mid-minute flush after restart plus the live pending minute).
        var merged = new Dictionary<string, FlowBucket>(StringComparer.Ordinal);
        foreach (FlowBucket b in buckets)
        {
            string key = BucketKey(b.MinuteUtc, b.Pid, b.RemoteAddress, b.RemotePort, b.Protocol);
            if (merged.TryGetValue(key, out FlowBucket? existing))
            {
                existing.DownBytes += b.DownBytes;
                existing.UpBytes += b.UpBytes;
                if (b.LastSeenUtc > existing.LastSeenUtc) existing.LastSeenUtc = b.LastSeenUtc;
                if (b.FirstSeenUtc < existing.FirstSeenUtc) existing.FirstSeenUtc = b.FirstSeenUtc;
                if (!string.IsNullOrEmpty(b.RemoteHost)) existing.RemoteHost = b.RemoteHost;
            }
            else
            {
                merged[key] = Clone(b);
            }
        }
        var rowsIn = merged.Values.ToList();

        var rows = new List<NetworkUsageRow>();
        foreach (var byPid in rowsIn.GroupBy(b => b.Pid))
        {
            var ordered = byPid.OrderBy(b => b.MinuteUtc).ToList();
            FlowBucket latest = ordered[^1];
            var flows = ordered
                .GroupBy(b => (b.RemoteAddress, b.RemotePort, b.Protocol))
                .Select(g => new NetworkFlowUsage(
                    g.Key.RemoteAddress,
                    g.Key.RemotePort,
                    string.IsNullOrEmpty(g.Key.RemoteAddress) ? "" : DescribeHost(g.Key.RemoteAddress, LookupDns(g.Key.RemoteAddress), g.First().RemoteHost),
                    g.Key.Protocol,
                    g.Sum(x => x.DownBytes),
                    g.Sum(x => x.UpBytes),
                    g.Min(x => x.MinuteUtc),
                    g.Max(x => x.MinuteUtc)))
                .OrderByDescending(f => f.DownBytes + f.UpBytes)
                .ToList();

            rows.Add(new NetworkUsageRow(
                Pid: byPid.Key,
                ProcessName: latest.ProcessName,
                ExePath: ordered.Select(b => b.ExePath).LastOrDefault(e => !string.IsNullOrEmpty(e)) ?? string.Empty,
                DownBytes: ordered.Sum(b => b.DownBytes),
                UpBytes: ordered.Sum(b => b.UpBytes),
                ActiveDuration: TimeSpan.FromMinutes(ordered.Select(b => b.MinuteUtc).Distinct().Count()),
                Flows: flows,
                // Peak per-minute rate = how fast the process actually pulled/pushed while it was active.
                PeakDownBps: ordered.GroupBy(b => b.MinuteUtc).Select(g => g.Sum(x => x.DownBytes) / 60.0).DefaultIfEmpty(0).Max(),
                PeakUpBps: ordered.GroupBy(b => b.MinuteUtc).Select(g => g.Sum(x => x.UpBytes) / 60.0).DefaultIfEmpty(0).Max()));
        }
        rows = rows.OrderByDescending(r => r.DownBytes + r.UpBytes)
                   .ThenByDescending(r => r.ActiveDuration)
                   .ThenBy(r => r.ProcessName, StringComparer.OrdinalIgnoreCase)
                   .ToList();

        var timeline = new List<NetworkMinutePoint>();
        DateTime cursor = TruncateToMinute(fromUtc);
        DateTime end = TruncateToMinute(toUtc);
        var perMinute = rowsIn.GroupBy(b => b.MinuteUtc)
                              .ToDictionary(g => g.Key, g => (Down: g.Sum(x => x.DownBytes), Up: g.Sum(x => x.UpBytes)));
        int guard = 0;
        while ((includeEndMinute ? cursor <= end : cursor < end) && guard++ < 2000)
        {
            perMinute.TryGetValue(cursor, out var totals);
            if (includeEmptyMinutes || totals.Down > 0 || totals.Up > 0)
                timeline.Add(new NetworkMinutePoint(cursor, totals.Down, totals.Up));
            cursor = cursor.AddMinutes(1);
        }

        return new NetworkUsageSnapshot(
            FromUtc: fromUtc,
            ToUtc: toUtc,
            TotalDownBytes: rowsIn.Sum(b => b.DownBytes),
            TotalUpBytes: rowsIn.Sum(b => b.UpBytes),
            Rows: rows,
            Timeline: timeline);
    }

    // ────────────────────────────── process / DNS / host labels ──────────────────────────────

    private ProcessIdentity ResolveProcessLocked(int pid, DateTime now)
    {
        if (_processCache.TryGetValue(pid, out ProcessIdentity cached) && now - cached.At < TimeSpan.FromSeconds(20))
            return cached;

        string name = cached.Name ?? string.Empty;
        string exe = cached.ExePath ?? string.Empty;
        try
        {
            using var p = Process.GetProcessById(pid);
            name = p.ProcessName;
            try { exe = p.MainModule?.FileName ?? exe; } catch { /* protected process */ }
        }
        catch
        {
            if (name.Length == 0) name = "Process " + pid;
        }
        var id = new ProcessIdentity(name, exe, now);
        _processCache[pid] = id;
        return id;
    }

    private string? LookupDns(string ip)
    {
        lock (_sync) return _dnsCache.TryGetValue(ip, out DnsEntry? e) ? e.Host : null;
    }

    private string? LookupDnsLocked(string ip) => _dnsCache.TryGetValue(ip, out DnsEntry? e) ? e.Host : null;

    private void EnsureDnsLocked(string ip, DateTime now)
    {
        if (_dnsPending.Contains(ip)) return;
        if (_dnsCache.TryGetValue(ip, out DnsEntry? cached))
        {
            TimeSpan ttl = cached.Host is null ? TimeSpan.FromMinutes(30) : TimeSpan.FromHours(24);
            if (now - cached.At < ttl) return;
        }
        if (IsPrivate(ip))
        {
            _dnsCache[ip] = new DnsEntry(null, now);
            return;
        }

        _dnsPending.Add(ip);
        _ = Task.Run(async () =>
        {
            string? host = null;
            try
            {
                // v15 fix: pass a real timeout token AND observe the lookup task's exception even when it
                // completes after the timeout. Previously a slow reverse lookup faulted later ("No such host
                // is known") unobserved and CrashGuard wrote an UnobservedTaskException log every minute.
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
                Task<IPHostEntry> lookup = Dns.GetHostEntryAsync(ip, cts.Token);
                try { host = (await lookup.ConfigureAwait(false)).HostName; }
                catch { /* no PTR record, timed out or offline */ }
                _ = lookup.ContinueWith(t => _ = t.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            catch { /* no PTR record or offline */ }
            lock (_sync)
            {
                _dnsCache[ip] = new DnsEntry(host, _utcNow());
                _dnsPending.Remove(ip);
            }
        });
    }

    private static readonly (string Needle, string Label)[] KnownHosts =
    {
        ("googlevideo", "YouTube"),
        ("youtube", "YouTube"),
        ("ytimg", "YouTube"),
        ("ggpht", "Google"),
        ("1e100.net", "Google"),
        ("googleusercontent", "Google"),
        ("googleapis", "Google"),
        ("gstatic", "Google"),
        ("google.com", "Google"),
        ("fbcdn", "Meta / Facebook"),
        ("facebook", "Meta / Facebook"),
        ("instagram", "Meta / Facebook"),
        ("whatsapp", "Meta / WhatsApp"),
        ("akamaitechnologies", "Akamai CDN"),
        ("akamaiedge", "Akamai CDN"),
        ("akamai.net", "Akamai CDN"),
        ("edgesuite", "Akamai CDN"),
        ("one.one.one.one", "Cloudflare"),
        ("cloudflare", "Cloudflare"),
        ("cloudfront", "Amazon CloudFront"),
        ("amazonaws", "Amazon AWS"),
        ("windows.net", "Microsoft"),
        ("microsoft", "Microsoft"),
        ("msn.com", "Microsoft"),
        ("live.com", "Microsoft"),
        ("office365", "Microsoft 365"),
        ("office.com", "Microsoft 365"),
        ("azure", "Microsoft Azure"),
        ("nflxvideo", "Netflix"),
        ("netflix", "Netflix"),
        ("steamserver", "Steam"),
        ("steampowered", "Steam"),
        ("steamcontent", "Steam"),
        ("valvesoftware", "Steam"),
        ("discord", "Discord"),
        ("spotify", "Spotify"),
        ("scdn.co", "Spotify"),
        ("icloud", "Apple"),
        ("mzstatic", "Apple"),
        ("apple.com", "Apple"),
        ("github", "GitHub"),
        ("githubusercontent", "GitHub"),
        ("twitch", "Twitch"),
        ("ttvnw", "Twitch"),
        ("tiktokcdn", "TikTok"),
        ("tiktokv", "TikTok"),
        ("byteoversea", "TikTok"),
        ("fastly", "Fastly CDN"),
        ("jsdelivr", "jsDelivr CDN"),
        ("telegram", "Telegram"),
        ("t.me", "Telegram"),
        ("dropbox", "Dropbox"),
        ("onedrive", "Microsoft OneDrive"),
        ("1drv", "Microsoft OneDrive"),
        ("whatsapp.net", "Meta / WhatsApp"),
    };

    /// <summary>
    /// Friendly label for a remote address: a provider name when the PTR name is a known CDN/cloud,
    /// otherwise the PTR hostname itself, otherwise "" (never guesses a brand from an raw IP).
    /// </summary>
    public static string DescribeHost(string? ip, string? reverseDns, string? fallback = null)
    {
        string addr = ip ?? string.Empty;
        if (IsLoopbackAddress(addr)) return "This PC";
        if (IsPrivate(addr)) return "Local network";
        string rev = (reverseDns ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();
        if (rev.Length > 0)
        {
            foreach (var (needle, label) in KnownHosts)
                if (rev.Contains(needle, StringComparison.Ordinal)) return label;
            return reverseDns!.Trim().TrimEnd('.');
        }
        if (!string.IsNullOrWhiteSpace(fallback) && fallback != addr) return fallback;
        return string.Empty;
    }

    /// <summary>Common port names so "where" reads like "443 · https" instead of only a number.</summary>
    public static string PortServiceName(int port) => port switch
    {
        80 => "http",
        443 => "https",
        53 => "dns",
        853 => "dns-over-tls",
        123 => "ntp",
        22 => "ssh",
        25 or 465 or 587 => "smtp",
        993 => "imaps",
        3478 or 5349 => "stun/turn",
        5222 or 5223 => "xmpp",
        8080 => "http-alt",
        8443 => "https-alt",
        25565 => "minecraft",
        27015 or 27031 or 27036 => "steam",
        3074 or 3479 or 3480 => "call-of-duty",
        4433 or 4434 => "wss",
        _ => string.Empty,
    };

    private static bool IsLoopbackAddress(string addr) =>
        addr.StartsWith("127.", StringComparison.Ordinal) || addr == "::1" || addr == "0.0.0.0" || addr == "::";

    internal static bool IsPrivate(string? ip)
    {
        if (string.IsNullOrWhiteSpace(ip)) return true;
        string a = ip.Trim();
        if (a.StartsWith("10.", StringComparison.Ordinal)) return true;
        if (a.StartsWith("192.168.", StringComparison.Ordinal)) return true;
        if (a.StartsWith("172.", StringComparison.Ordinal))
        {
            string[] parts = a.Split('.');
            if (parts.Length >= 2 && int.TryParse(parts[1], out int second) && second is >= 16 and <= 31) return true;
        }
        if (a.StartsWith("169.254.", StringComparison.Ordinal)) return true;
        if (a.StartsWith("127.", StringComparison.Ordinal)) return true;
        if (a.StartsWith("fe80:", StringComparison.OrdinalIgnoreCase)) return true;
        if (a.StartsWith("fc", StringComparison.OrdinalIgnoreCase) || a.StartsWith("fd", StringComparison.OrdinalIgnoreCase)) return true; // unique local IPv6
        if (a.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase)) return IsPrivate(a[7..]);
        return false;
    }

    private static bool IsLocalOnly(string ip) => IsLoopbackAddress(ip) || ip.IndexOf(':') < 0 && ip.StartsWith("0.", StringComparison.Ordinal);

    private static DateTime TruncateToMinute(DateTime value)
    {
        DateTime utc = value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();
        long ticks = utc.Ticks - (utc.Ticks % TimeSpan.TicksPerMinute);
        return new DateTime(ticks, DateTimeKind.Utc);
    }

    private static string BucketKey(DateTime minuteUtc, int pid, string ip, int port, string protocol) =>
        minuteUtc.Ticks.ToString() + "|" + pid + "|" + ip + "|" + port + "|" + protocol;

    private static NetworkLogRow ToRow(FlowBucket b) => new()
    {
        T = b.MinuteUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
        Pid = b.Pid,
        P = b.ProcessName,
        Exe = string.IsNullOrEmpty(b.ExePath) ? null : b.ExePath,
        R = b.RemoteAddress,
        Rp = b.RemotePort,
        H = string.IsNullOrEmpty(b.RemoteHost) ? null : b.RemoteHost,
        Proto = b.Protocol,
        D = b.DownBytes,
        U = b.UpBytes,
    };

    private static FlowBucket Clone(FlowBucket b) => new()
    {
        MinuteUtc = b.MinuteUtc,
        Pid = b.Pid,
        ProcessName = b.ProcessName,
        ExePath = b.ExePath,
        RemoteAddress = b.RemoteAddress,
        RemotePort = b.RemotePort,
        RemoteHost = b.RemoteHost,
        Protocol = b.Protocol,
        DownBytes = b.DownBytes,
        UpBytes = b.UpBytes,
        FirstSeenUtc = b.FirstSeenUtc,
        LastSeenUtc = b.LastSeenUtc,
    };

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
        }
        Stop();
    }

    private sealed class FlowBucket
    {
        public DateTime MinuteUtc;
        public int Pid;
        public string ProcessName = string.Empty;
        public string ExePath = string.Empty;
        public string RemoteAddress = string.Empty;
        public int RemotePort;
        public string RemoteHost = string.Empty;
        public string Protocol = string.Empty;
        public long DownBytes;
        public long UpBytes;
        public DateTime FirstSeenUtc;
        public DateTime LastSeenUtc;
    }

    private sealed class NetworkLogRow
    {
        [JsonPropertyName("t")] public string T { get; set; } = string.Empty;
        [JsonPropertyName("pid")] public int Pid { get; set; }
        [JsonPropertyName("p")] public string P { get; set; } = string.Empty;
        [JsonPropertyName("exe")] public string? Exe { get; set; }
        [JsonPropertyName("r")] public string R { get; set; } = string.Empty;
        [JsonPropertyName("rp")] public int Rp { get; set; }
        [JsonPropertyName("h")] public string? H { get; set; }
        [JsonPropertyName("proto")] public string Proto { get; set; } = string.Empty;
        [JsonPropertyName("d")] public long D { get; set; }
        [JsonPropertyName("u")] public long U { get; set; }
    }

    private readonly record struct ProcessIdentity(string Name, string ExePath, DateTime At);

    private sealed record DnsEntry(string? Host, DateTime At);
}

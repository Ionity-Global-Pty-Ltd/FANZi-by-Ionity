using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services;

public sealed record DeepNetworkProgress(int Percent, int SecondsLeft, string Step);

public sealed record DeepNetworkRateSample(DateTime TimeUtc, double DownBps, double UpBps);

public sealed record DeepNetworkLatencyStat(string Target, int Sent, int Received, double LossPercent, double MinMs, double AvgMs, double MaxMs, double JitterMs);

public sealed record DeepNetworkDnsStat(string Host, int Probes, int Failures, double AvgMs, double MaxMs, string Addresses);

public sealed record DeepNetworkFinding(string Severity, string Area, string Title, string Detail, string Recommendation);

public sealed record DeepNetworkAnalysisResult(
    string ReportPath,
    string Markdown,
    DateTime StartedUtc,
    DateTime CompletedUtc,
    TimeSpan Duration,
    double AvgDownBps,
    double AvgUpBps,
    double PeakDownBps,
    double PeakUpBps,
    long TotalBytesDown,
    long TotalBytesUp,
    IReadOnlyList<DeepNetworkRateSample> Samples,
    IReadOnlyList<DeepNetworkLatencyStat> Latency,
    IReadOnlyList<DeepNetworkDnsStat> Dns,
    IReadOnlyList<DeepNetworkFinding> Findings);

/// <summary>
/// v15.0.6: In-depth 30-second network analysis. Samples adapter throughput every 2 s for 30 s, probes latency and
/// jitter to 8.8.8.8 / 1.1.1.1, times DNS lookups for 3 hosts, inventories adapter configuration (IP / gateway / DNS /
/// link speed), active TCP connections and listening ports (flagging exposed risky services), then writes a
/// Markdown report to the diagnostics folder. The report is returned as text so the Network page can show it in an
/// editable box and save edits back to disk.
/// </summary>
public sealed class DeepNetworkAnalysisService
{
    public const int DurationSeconds = 30;
    private const int SampleIntervalMs = 2000;
    private static readonly int[] RiskyPorts = { 21, 23, 135, 139, 445, 3389, 5900, 5985, 5986 };
    private static readonly string[] PingTargets = { "8.8.8.8", "1.1.1.1" };
    private static readonly string[] DnsHosts = { "www.google.com", "cloudflare.com", "www.microsoft.com" };

    public async Task<DeepNetworkAnalysisResult> RunAsync(
        IProgress<DeepNetworkProgress>? progress = null,
        CancellationToken ct = default,
        IReadOnlyList<string>? extraReportSections = null)
    {
        var started = DateTime.UtcNow;
        var configLines = new List<string>();
        var activeAdapters = new List<NetworkInterface>();

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                bool up = ni.OperationalStatus == OperationalStatus.Up;
                var props = ni.GetIPProperties();
                string ipv4 = string.Join(", ", props.UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(a => a.Address.ToString() + "/" + a.IPv4Mask));
                string gw = string.Join(", ", props.GatewayAddresses.Select(g => g.Address.ToString()).Where(s => s != "0.0.0.0"));
                string dns = string.Join(", ", props.DnsAddresses.Select(d => d.ToString()));
                double speedMbps = ni.Speed > 0 && ni.Speed < long.MaxValue / 1_000_000 ? ni.Speed / 1_000_000.0 : 0;
                configLines.Add($"| {ni.Name} | {ni.Description} | {(up ? "Up" : ni.OperationalStatus.ToString())} | {ni.NetworkInterfaceType} | {(speedMbps > 0 ? speedMbps.ToString("F0", CultureInfo.InvariantCulture) + " Mbps" : "—")} | {(ipv4.Length > 0 ? ipv4 : "—")} | {(gw.Length > 0 ? gw : "—")} | {(dns.Length > 0 ? dns : "—")} |");
                if (up) activeAdapters.Add(ni);
            }
        }
        catch (Exception ex) { configLines.Add($"| (adapter enumeration failed) | {ex.Message} | | | | | | |"); }

        // Active connections / listeners snapshot at the start of the run.
        int established = 0, totalTcp = 0, listeningAny = 0;
        var listeningLines = new List<string>();
        var listeningPorts = new HashSet<int>();
        try
        {
            var ipProps = IPGlobalProperties.GetIPGlobalProperties();
            var conns = ipProps.GetActiveTcpConnections();
            totalTcp = conns.Length;
            established = conns.Count(c => c.State == TcpState.Established);
            foreach (int port in ipProps.GetActiveTcpListeners().Select(e => e.Port)
                         .Concat(ipProps.GetActiveUdpListeners().Select(e => e.Port))
                         .Where(p => p > 0).Distinct().OrderBy(p => p))
            {
                listeningPorts.Add(port);
                bool any = ipProps.GetActiveTcpListeners().Any(e => e.Port == port && (e.Address.Equals(IPAddress.Any) || e.Address.Equals(IPAddress.IPv6Any)))
                           || ipProps.GetActiveUdpListeners().Any(e => e.Port == port && (e.Address.Equals(IPAddress.Any) || e.Address.Equals(IPAddress.IPv6Any)));
                if (any) listeningAny++;
                bool risky = RiskyPorts.Contains(port);
                if (risky || listeningLines.Count < 40)
                    listeningLines.Add($"- {port} · {NetworkUsageTracker.PortServiceName(port)} · {(any ? "all interfaces" : "loopback only")}{(risky ? " · **EXPOSED / RISKY**" : "")}");
            }
        }
        catch (Exception ex) { listeningLines.Add($"- (connection enumeration failed: {ex.Message})"); }

        long TotalRx() => activeAdapters.Sum(n => { try { return n.GetIPStatistics().BytesReceived; } catch { return 0L; } });
        long TotalTx() => activeAdapters.Sum(n => { try { return n.GetIPStatistics().BytesSent; } catch { return 0L; } });

        long startRx = TotalRx(), startTx = TotalTx();
        long prevRx = startRx, prevTx = startTx;
        var prevTime = Stopwatch.GetTimestamp();
        var samples = new List<DeepNetworkRateSample>();
        var pingStats = PingTargets.ToDictionary(t => t, _ => (Sent: 0, Received: 0, Times: new List<double>()));
        var dnsStats = DnsHosts.ToDictionary(h => h, _ => (Probes: 0, Failures: 0, Times: new List<double>(), Addresses: new HashSet<string>()));
        int tick = 0;

        progress?.Report(new DeepNetworkProgress(0, DurationSeconds, "Starting 30-second in-depth network analysis…"));

        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < DurationSeconds)
        {
            ct.ThrowIfCancellationRequested();
            var sw = Stopwatch.StartNew();
            int elapsedSec = (int)Math.Floor(clock.Elapsed.TotalSeconds);
            int left = Math.Max(0, DurationSeconds - elapsedSec);

            // Latency probe (alternating targets).
            string pingTarget = PingTargets[tick % PingTargets.Length];
            try
            {
                using var ping = new Ping();
                var reply = await ping.SendPingAsync(pingTarget, 1500).ConfigureAwait(false);
                var entry = pingStats[pingTarget];
                entry.Sent++;
                if (reply.Status == IPStatus.Success)
                {
                    entry.Received++;
                    entry.Times.Add(reply.RoundtripTime);
                }
                pingStats[pingTarget] = entry;
            }
            catch
            {
                var entry = pingStats[pingTarget];
                entry.Sent++;
                pingStats[pingTarget] = entry;
            }

            // DNS probe (one host per tick, 2 s deadline).
            string dnsHost = DnsHosts[tick % DnsHosts.Length];
            var dns = dnsStats[dnsHost];
            dns.Probes++;
            double dnsMs = 0;
            var dnsSw = Stopwatch.StartNew();
            try
            {
                using var dnsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                dnsCts.CancelAfter(2000);
                var resolve = Dns.GetHostAddressesAsync(dnsHost, dnsCts.Token);
                var addrs = await resolve.ConfigureAwait(false);
                dnsMs = dnsSw.Elapsed.TotalMilliseconds;
                if (addrs.Length == 0) dns.Failures++;
                foreach (var a in addrs.Take(4)) dns.Addresses.Add(a.ToString());
                dns.Times.Add(dnsMs);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { dns.Failures++; }
            dnsStats[dnsHost] = dns;

            // Throughput sample (bytes -> bits/s over the real interval).
            long rx = TotalRx(), tx = TotalTx();
            double dt = Math.Max(0.05, Stopwatch.GetElapsedTime(prevTime).TotalSeconds);
            double downBps = Math.Max(0, (rx - prevRx) * 8.0 / dt);
            double upBps = Math.Max(0, (tx - prevTx) * 8.0 / dt);
            samples.Add(new DeepNetworkRateSample(DateTime.UtcNow, downBps, upBps));
            prevRx = rx; prevTx = tx; prevTime = Stopwatch.GetTimestamp();

            int percent = Math.Clamp((int)(clock.Elapsed.TotalSeconds / DurationSeconds * 100.0), 0, 99);
            progress?.Report(new DeepNetworkProgress(percent, Math.Max(0, DurationSeconds - (int)clock.Elapsed.TotalSeconds),
                $"Sampling throughput ↓ {FormatBps(downBps)} ↑ {FormatBps(upBps)} · ping {pingTarget} · DNS {dnsHost} ({left}s left)"));

            tick++;
            int sleep = SampleIntervalMs - (int)sw.ElapsedMilliseconds;
            if (sleep > 0) await Task.Delay(sleep, ct).ConfigureAwait(false);
        }

        long endRx = TotalRx(), endTx = TotalTx();
        long totalDown = Math.Max(0, endRx - startRx);
        long totalUp = Math.Max(0, endTx - startTx);
        double actualSeconds = Math.Max(1, clock.Elapsed.TotalSeconds);

        var latency = new List<DeepNetworkLatencyStat>();
        foreach (string target in PingTargets)
        {
            var e = pingStats[target];
            double loss = e.Sent > 0 ? (e.Sent - e.Received) * 100.0 / e.Sent : 0;
            if (e.Times.Count == 0)
            {
                latency.Add(new DeepNetworkLatencyStat(target, e.Sent, e.Received, loss, 0, 0, 0, 0));
                continue;
            }
            double avg = e.Times.Average();
            double jitter = e.Times.Count > 1 ? e.Times.Zip(e.Times.Skip(1), (a, b) => Math.Abs(b - a)).Average() : 0;
            latency.Add(new DeepNetworkLatencyStat(target, e.Sent, e.Received, loss, e.Times.Min(), avg, e.Times.Max(), jitter));
        }

        var dnsList = new List<DeepNetworkDnsStat>();
        foreach (string host in DnsHosts)
        {
            var e = dnsStats[host];
            dnsList.Add(new DeepNetworkDnsStat(host, e.Probes, e.Failures,
                e.Times.Count > 0 ? e.Times.Average() : 0,
                e.Times.Count > 0 ? e.Times.Max() : 0,
                string.Join(", ", e.Addresses.Take(3))));
        }

        double avgDown = samples.Count > 0 ? samples.Average(s => s.DownBps) : 0;
        double avgUp = samples.Count > 0 ? samples.Average(s => s.UpBps) : 0;
        double peakDown = samples.Count > 0 ? samples.Max(s => s.DownBps) : 0;
        double peakUp = samples.Count > 0 ? samples.Max(s => s.UpBps) : 0;

        var findings = BuildFindings(activeAdapters, latency, dnsList, listeningPorts, established, totalTcp, avgDown, avgUp, totalDown, totalUp);

        progress?.Report(new DeepNetworkProgress(99, 0, "Building report and saving to the diagnostics folder…"));
        var completed = DateTime.UtcNow;
        string markdown = BuildMarkdown(started, completed, actualSeconds, configLines, samples, avgDown, avgUp, peakDown, peakUp,
            totalDown, totalUp, latency, dnsList, listeningLines, established, totalTcp, listeningAny, listeningPorts, findings, extraReportSections);

        string dir = Path.Combine(DiagnosticsFolder.NetworkDirectory, "deep");
        string reportPath = Path.Combine(dir, $"network-analysis-{started.ToLocalTime():yyyyMMdd-HHmmss}.md");
        try
        {
            Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(reportPath, markdown, new UTF8Encoding(false), ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Deep network analysis: could not save report file", ex);
        }

        progress?.Report(new DeepNetworkProgress(100, 0, $"Done — report saved to {reportPath}"));
        return new DeepNetworkAnalysisResult(reportPath, markdown, started, completed, TimeSpan.FromSeconds(actualSeconds),
            avgDown, avgUp, peakDown, peakUp, totalDown, totalUp, samples, latency, dnsList, findings);
    }

    private static List<DeepNetworkFinding> BuildFindings(
        List<NetworkInterface> adapters, List<DeepNetworkLatencyStat> latency, List<DeepNetworkDnsStat> dns,
        HashSet<int> listeningPorts, int established, int totalTcp, double avgDown, double avgUp, long totalDown, long totalUp)
    {
        var f = new List<DeepNetworkFinding>();

        if (adapters.Count == 0)
            f.Add(new("CRITICAL", "Adapter", "No active network adapter", "No non-loopback adapter is Up.", "Check Wi-Fi / Ethernet cable and adapter status (ncpa.cpl)."));
        else
            f.Add(new("OK", "Adapter", $"{adapters.Count} active adapter(s)", string.Join(", ", adapters.Select(a => $"{a.Name} ({a.NetworkInterfaceType})")), "None needed."));

        foreach (var l in latency)
        {
            if (l.Sent == 0)
                f.Add(new("INFO", "Latency", $"{l.Target}: no probes", "The 30 s run made no probe to this target.", "Re-run the analysis."));
            else if (l.Received == 0)
                f.Add(new("CRITICAL", "Latency", $"{l.Target}: 100% packet loss", $"{l.Sent} probes, all failed.", "Check the gateway / ISP link; ICMP may be blocked on some networks — verify with a web page or ping from the router."));
            else
            {
                string sev = l.LossPercent > 5 || l.AvgMs > 150 ? "CRITICAL" : l.LossPercent > 1 || l.AvgMs > 80 || l.JitterMs > 30 ? "WARN" : "OK";
                string rec = sev == "OK" ? "None needed." : "Check Wi-Fi signal / cable, close bandwidth-heavy apps, or restart the router if this persists.";
                f.Add(new(sev, "Latency", $"{l.Target}: {l.AvgMs:F1} ms avg · jitter {l.JitterMs:F1} ms · loss {l.LossPercent:F1}%",
                    $"min {l.MinMs:F0} / max {l.MaxMs:F0} ms over {l.Received}/{l.Sent} probes.", rec));
            }
        }

        int dnsFailures = dns.Sum(d => d.Failures);
        double dnsAvg = dns.Where(d => d.Probes > 0).SelectMany(d => Enumerable.Repeat(d.AvgMs, 1)).DefaultIfEmpty(0).Average();
        var slowDns = dns.Where(d => d.Failures > 0 || d.AvgMs > 250).ToList();
        if (dnsFailures > 0 || slowDns.Count > 0)
            f.Add(new("WARN", "DNS", $"Slow or failing DNS ({dnsFailures} failure(s))",
                string.Join("; ", dns.Select(d => $"{d.Host}: {(d.Failures > 0 ? $"{d.Failures}/{d.Probes} failed" : $"{d.AvgMs:F0} ms avg")}")),
                "Try a faster DNS (e.g. 1.1.1.1 / 8.8.8.8) in Network Advisor → DNS, then Flush DNS."));
        else
            f.Add(new("OK", "DNS", "DNS lookups healthy", string.Join("; ", dns.Select(d => $"{d.Host}: {d.AvgMs:F0} ms avg ({d.Addresses})")), "None needed."));

        var risky = listeningPorts.Where(p => RiskyPorts.Contains(p)).OrderBy(p => p).ToList();
        if (risky.Count > 0)
            f.Add(new("WARN", "Listening services", $"Sensitive port(s) listening: {string.Join(", ", risky)}",
                string.Join(", ", risky.Select(p => $"{p} {NetworkUsageTracker.PortServiceName(p)}")),
                "Disable the service if you do not use it (e.g. RDP 3389, SMB 445, WinRM 5985/5986) or block it at the firewall."));
        else
            f.Add(new("OK", "Listening services", "No sensitive ports exposed", $"Listening ports checked: {listeningPorts.Count}.", "None needed."));

        string connSev = established > 500 ? "WARN" : "OK";
        f.Add(new(connSev, "Connections", $"{established} established · {totalTcp} total TCP connection(s)",
            "Counted at the start of the 30 s run.", connSev == "WARN" ? "Find the busiest apps in Tasks / Network usage and end or limit them." : "None needed."));

        f.Add(new("INFO", "Throughput", $"Moved ↓ {FormatBytes(totalDown)} · ↑ {FormatBytes(totalUp)} in 30 s",
            $"Average ↓ {FormatBps(avgDown)} · ↑ {FormatBps(avgUp)}.", "Use the live graph and Where It Went table to see which app used it."));
        return f;
    }

    private static string BuildMarkdown(
        DateTime startedUtc, DateTime completedUtc, double seconds, List<string> configLines,
        List<DeepNetworkRateSample> samples, double avgDown, double avgUp, double peakDown, double peakUp,
        long totalDown, long totalUp, List<DeepNetworkLatencyStat> latency, List<DeepNetworkDnsStat> dns,
        List<string> listeningLines, int established, int totalTcp, int listeningAny, HashSet<int> listeningPorts,
        List<DeepNetworkFinding> findings, IReadOnlyList<string>? extraSections)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# FANZi IO-nity — In-Depth Network Analysis (30 s)");
        sb.AppendLine();
        sb.AppendLine($"- **Started:** {startedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"- **Completed:** {completedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} ({seconds:F1} s)");
        sb.AppendLine($"- **Machine:** {Environment.MachineName} · {Environment.UserName}");
        sb.AppendLine($"- **App:** {AppVersion.ProductTitle}");
        sb.AppendLine();
        sb.AppendLine("## Summary");
        sb.AppendLine();
        sb.AppendLine($"- **Data moved in 30 s:** ↓ {FormatBytes(totalDown)} · ↑ {FormatBytes(totalUp)}");
        sb.AppendLine($"- **Average throughput:** ↓ {FormatBps(avgDown)} · ↑ {FormatBps(avgUp)}");
        sb.AppendLine($"- **Peak throughput:** ↓ {FormatBps(peakDown)} · ↑ {FormatBps(peakUp)}");
        sb.AppendLine($"- **Connections:** {established} established / {totalTcp} total TCP · {listeningPorts.Count} listening ports ({listeningAny} on all interfaces)");
        sb.AppendLine();
        sb.AppendLine("## Findings & recommendations");
        sb.AppendLine();
        foreach (var x in findings.OrderBy(x => x.Severity switch { "CRITICAL" => 0, "WARN" => 1, "INFO" => 2, _ => 3 }))
            sb.AppendLine($"- **[{x.Severity}] {x.Area} — {x.Title}**  \n  {x.Detail}  \n  → {x.Recommendation}");
        sb.AppendLine();
        sb.AppendLine("## Adapters & configuration");
        sb.AppendLine();
        sb.AppendLine("| Adapter | Description | Status | Type | Link | IPv4 | Gateway | DNS |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var l in configLines) sb.AppendLine(l);
        sb.AppendLine();
        sb.AppendLine("## Latency & packet loss");
        sb.AppendLine();
        sb.AppendLine("| Target | Sent | Received | Loss % | Min ms | Avg ms | Max ms | Jitter ms |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var l in latency)
            sb.AppendLine($"| {l.Target} | {l.Sent} | {l.Received} | {l.LossPercent:F1} | {l.MinMs:F1} | {l.AvgMs:F1} | {l.MaxMs:F1} | {l.JitterMs:F1} |");
        sb.AppendLine();
        sb.AppendLine("## DNS resolution");
        sb.AppendLine();
        sb.AppendLine("| Host | Probes | Failures | Avg ms | Max ms | Addresses |");
        sb.AppendLine("|---|---|---|---|---|---|");
        foreach (var d in dns)
            sb.AppendLine($"| {d.Host} | {d.Probes} | {d.Failures} | {d.AvgMs:F1} | {d.MaxMs:F1} | {d.Addresses} |");
        sb.AppendLine();
        sb.AppendLine("## Throughput samples (every 2 s)");
        sb.AppendLine();
        sb.AppendLine("| Time | Download | Upload |");
        sb.AppendLine("|---|---|---|");
        foreach (var s in samples)
            sb.AppendLine($"| {s.TimeUtc.ToLocalTime():HH:mm:ss} | {FormatBps(s.DownBps)} | {FormatBps(s.UpBps)} |");
        sb.AppendLine();
        sb.AppendLine("## Listening ports (snapshot at start)");
        sb.AppendLine();
        foreach (var l in listeningLines) sb.AppendLine(l);
        sb.AppendLine();
        if (extraSections is { Count: > 0 })
        {
            foreach (var sec in extraSections)
            {
                sb.AppendLine(sec);
                sb.AppendLine();
            }
        }
        sb.AppendLine("## Editable notes");
        sb.AppendLine();
        sb.AppendLine("_Edit anything in this report on the Network tab and press **Save edits to report**._");
        return sb.ToString();
    }

    internal static string FormatBytes(long bytes)
    {
        double v = Math.Max(0, bytes);
        if (v < 1024) return v.ToString("F0", CultureInfo.InvariantCulture) + " B";
        if (v < 1024 * 1024) return (v / 1024).ToString("F1", CultureInfo.InvariantCulture) + " KB";
        if (v < 1024 * 1024 * 1024) return (v / 1024 / 1024).ToString("F2", CultureInfo.InvariantCulture) + " MB";
        return (v / 1024 / 1024 / 1024).ToString("F2", CultureInfo.InvariantCulture) + " GB";
    }

    internal static string FormatBps(double bitsPerSecond)
    {
        double v = Math.Max(0, bitsPerSecond);
        if (v < 1000) return v.ToString("F0", CultureInfo.InvariantCulture) + " bps";
        if (v < 1_000_000) return (v / 1000).ToString("F1", CultureInfo.InvariantCulture) + " Kbps";
        if (v < 1_000_000_000) return (v / 1_000_000).ToString("F2", CultureInfo.InvariantCulture) + " Mbps";
        return (v / 1_000_000_000).ToString("F2", CultureInfo.InvariantCulture) + " Gbps";
    }
}

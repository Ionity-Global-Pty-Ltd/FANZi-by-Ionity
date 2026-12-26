using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services.Tools;

/// <summary>
/// v15.4.0: "TRACK THE TRACKER" - pins an endpoint back to its real origin:
/// reverse DNS hostname (PTR), owning IP range (CIDR), ASN, organisation / ISP / domain, Country · City,
/// and whether the endpoint is a VPN, proxy, Tor exit or datacenter/hosting provider (the VPN "unmasking" hint:
/// the exit node's hosting company is shown instead of the hidden user). Cached per IP; safe on private/loopback.
/// </summary>
public sealed record TrackerHit(
    string Host,
    string Location,
    string Asn,
    string Org,
    string Isp,
    string Domain,
    string ReverseDns,
    string Network,
    bool IsVpn,
    bool IsTor,
    bool IsHosting,
    bool IsProxy,
    string Origin)
{
    public string Summary => string.Join(" · ", new[] { Location, Org, Asn, ReverseDns }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

/// <summary>v15.4.0: endpoint → tracker resolver + JSONL tracker log (enableable in Settings).</summary>
public static class TrackerResolver
{
    private static readonly ConcurrentDictionary<string, TrackerHit> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    /// <summary>Local/private endpoints (sync, no lookup) or null when a public lookup is needed.</summary>
    public static TrackerHit? LocalOrNull(string host)
    {
        string local = DescribeLocal(host);
        if (local.Length == 0) return null;
        string h = host.Trim('[', ']').Trim();
        return new TrackerHit(h, local, "", "This PC / local network", "", "", h == "localhost" ? "localhost" : "", "", false, false, false, false, local);
    }

    private static string DescribeLocal(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return "Local / loopback";
        var h = host.Trim('[', ']').Trim();
        if (h == "localhost" || h == "::1" || h == "0.0.0.0" || h == "*") return "This PC (loopback)";
        if (IPAddress.TryParse(h, out var ip))
        {
            if (IPAddress.IsLoopback(ip)) return "This PC (loopback)";
            var b = ip.GetAddressBytes();
            if (b.Length == 4)
            {
                if (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168)) return "Private LAN (" + h + ")";
                if (b[0] == 169 && b[1] == 254) return "Link-local (no network)";
                if (b[0] >= 224) return "Multicast / reserved";
            }
            else if (ip.IsIPv6LinkLocal) return "Link-local (IPv6)";
            else if (ip.IsIPv6SiteLocal) return "Private LAN (IPv6)";
        }
        return "";
    }

    /// <summary>Resolves (and caches) the origin of <paramref name="host"/>. Never throws; returns a best-effort hit.</summary>
    public static async Task<TrackerHit> ResolveAsync(string host, CancellationToken ct = default)
    {
        string key = (host ?? "").Trim('[', ']').Trim();
        if (key.Length == 0) return Empty(key);
        if (LocalOrNull(key) is { } loc) return loc;
        if (Cache.TryGetValue(key, out var cached)) return cached;

        string location = "", asn = "", org = "", isp = "", domain = "", network = "";
        bool vpn = false, tor = false, hosting = false, proxy = false;
        try
        {
            using var resp = await Http.GetAsync("https://ipwho.is/" + Uri.EscapeDataString(key), ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                string country = Get(root, "country"), city = Get(root, "city");
                if (root.TryGetProperty("connection", out var cn))
                {
                    asn = cn.TryGetProperty("asn", out var a) ? a.ToString() ?? "" : "";
                    org = cn.TryGetProperty("org", out var o) ? o.GetString() ?? "" : "";
                    isp = cn.TryGetProperty("isp", out var i) ? i.GetString() ?? "" : "";
                    domain = cn.TryGetProperty("domain", out var d) ? d.GetString() ?? "" : "";
                }
                if (root.TryGetProperty("security", out var sec))
                {
                    vpn = sec.TryGetProperty("vpn", out var v) && v.ValueKind == JsonValueKind.True;
                    tor = sec.TryGetProperty("tor", out var t) && t.ValueKind == JsonValueKind.True;
                    hosting = sec.TryGetProperty("hosting", out var h) && h.ValueKind == JsonValueKind.True;
                    proxy = sec.TryGetProperty("proxy", out var p) && p.ValueKind == JsonValueKind.True;
                }
                if (root.TryGetProperty("timezone", out var tz) && tz.TryGetProperty("id", out var tzid)) network = tzid.GetString() ?? "";
                location = string.Join(" · ", new[] { country, city, org.Length > 0 ? org : isp }.Where(s => !string.IsNullOrWhiteSpace(s)));
                // Heuristic VPN/hosting detection when the API's security block is unavailable.
                string probe = (org + " " + isp + " " + domain).ToLowerInvariant();
                if (probe.Contains("vpn") || probe.Contains("proxy") || probe.Contains("tunnel")) vpn |= true;
                if (probe.Contains("hosting") || probe.Contains("datacenter") || probe.Contains("data center") || probe.Contains("cloud") || probe.Contains("server"))
                    hosting |= probe.Length > 0 && !probe.Contains("microsoft") && !probe.Contains("google") && !probe.Contains("amazon");
            }
        }
        catch { /* offline: return partial */ }

        string ptr = "";
        try
        {
            if (IPAddress.TryParse(key, out var parsed))
            {
                var lookupTask = Dns.GetHostEntryAsync(parsed);
                if (await Task.WhenAny(lookupTask, Task.Delay(1500, ct)).ConfigureAwait(false) == lookupTask)
                    ptr = lookupTask.Result.HostName ?? "";
            }
        }
        catch { }

        string origin = location.Length > 0 ? location
            : (vpn ? "VPN exit node" : tor ? "Tor exit node" : hosting ? "Datacenter / hosting" : proxy ? "Proxy" : "Public");
        if (vpn && origin == location) origin = "VPN " + location;
        var hit = new TrackerHit(key, location.Length > 0 ? location : "Public", asn, org, isp, domain, ptr, network, vpn, tor, hosting, proxy, origin);
        Cache[key] = hit;
        return hit;
    }

    private static string Get(JsonElement root, string name)
        => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static TrackerHit Empty(string host) => new(host, "Unknown", "", "", "", "", "", "", false, false, false, false, "Unknown");

    /// <summary>Log path for the tracker log (JSONL).</summary>
    public static string TrackerLogFileFor(DateTime localDate)
        => Path.Combine(DiagnosticsFolder.Root, "cache", $"tracker-log-{localDate:yyyyMMdd}.jsonl");

    /// <summary>Appends a tracker hit to the local tracker log (when tracker logging is enabled). Never throws.</summary>
    public static void Log(string processName, int pid, string remote, string service, TrackerHit hit, DateTime? localNow = null)
    {
        try
        {
            var now = localNow ?? DateTime.Now;
            string file = TrackerLogFileFor(now);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var record = new
            {
                TimeLocal = now,
                MachineId = MachineId.Value,
                Process = processName,
                Pid = pid,
                Endpoint = remote,
                Service = service,
                hit.Host, hit.Location, hit.Asn, hit.Org, hit.Isp, hit.Domain, hit.ReverseDns, hit.Network,
                hit.IsVpn, hit.IsTor, hit.IsHosting, hit.IsProxy, hit.Origin,
            };
            string line = JsonSerializer.Serialize(record);
            lock (typeof(TrackerResolver)) File.AppendAllText(file, line + Environment.NewLine, Encoding.UTF8);
        }
        catch { /* best effort */ }
    }
}

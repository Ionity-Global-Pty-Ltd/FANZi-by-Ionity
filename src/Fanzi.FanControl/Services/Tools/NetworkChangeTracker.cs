using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;

namespace Fanzi.FanControl.Services.Tools;

/// <summary>
/// v15.1.0: diffs consecutive active-TCP-connection snapshots and explains every opened / closed connection:
/// what opened or closed, the remote endpoint + service, a plain-English "why", and whether it is safe, worth a look
/// or dangerous. The first snapshot only establishes the baseline (no invented events). Pure and deterministic - tested.
/// </summary>
public sealed class NetworkChangeTracker
{
    private Dictionary<string, ActiveTcpConnection> _previous = new(StringComparer.OrdinalIgnoreCase);
    private bool _hasSnapshot;

    public int TrackedConnections { get; private set; }
    public bool HasSnapshot => _hasSnapshot;

    public void Reset()
    {
        _previous = new Dictionary<string, ActiveTcpConnection>(StringComparer.OrdinalIgnoreCase);
        _hasSnapshot = false;
        TrackedConnections = 0;
    }

    public IReadOnlyList<NetworkChangeEvent> Diff(IReadOnlyList<ActiveTcpConnection> current, DateTime timeLocal, int maxEvents = 40)
    {
        var significant = new Dictionary<string, ActiveTcpConnection>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in current)
        {
            if (c.IsListening) continue;
            if (c.RemotePort <= 0) continue;
            string host = HostOf(c.Remote);
            if (host is "0.0.0.0" or "::" or "*") continue;
            if (c.State.Equals("TIME_WAIT", StringComparison.OrdinalIgnoreCase)) continue;
            if (c.State.Equals("CLOSE_WAIT", StringComparison.OrdinalIgnoreCase) && c.IsLoopback) continue;
            significant[c.Key] = c;
        }

        var events = new List<NetworkChangeEvent>();
        if (_hasSnapshot)
        {
            foreach (var kv in significant)
            {
                if (!_previous.ContainsKey(kv.Key))
                    events.Add(BuildEvent(kv.Value, timeLocal, opened: true));
            }
            foreach (var kv in _previous)
            {
                if (!significant.ContainsKey(kv.Key))
                    events.Add(BuildEvent(kv.Value, timeLocal, opened: false));
            }
        }

        _previous = significant;
        _hasSnapshot = true;
        TrackedConnections = significant.Count;

        // Opened events first (most important), then closed; newest/remote-first ordering is handled by the UI list.
        return events
            .OrderBy(e => e.Change == "OPENED" ? 0 : 1)
            .ThenByDescending(e => e.Danger == "Danger")
            .ThenByDescending(e => e.Danger.StartsWith("Caution", StringComparison.Ordinal))
            .Take(Math.Max(0, maxEvents))
            .ToList();
    }

    private static NetworkChangeEvent BuildEvent(ActiveTcpConnection c, DateTime timeLocal, bool opened)
    {
        string service = c.Service;
        string remote = c.Remote;
        string why = Explain(c, opened);
        string danger = ClassifyDanger(c, opened);
        string change = opened ? "OPENED" : "CLOSED";
        string detail = opened
            ? $"{c.ProcessName} (PID {c.Pid}) {c.State.ToLowerInvariant()} {c.Local} -> {remote}"
            : $"{c.ProcessName} (PID {c.Pid}) closed connection {c.Local} -> {remote}";
        return new NetworkChangeEvent(timeLocal, change, c.ProcessName, c.Pid, remote, service, "TCP", why, danger, detail);
    }

    private static string HostOf(string endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) return "";
        int i = endpoint.LastIndexOf(':');
        string host = i >= 0 ? endpoint[..i] : endpoint;
        return host.Trim('[', ']');
    }

    private static bool IsPrivateHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        if (IPAddress.TryParse(host, out var ip))
        {
            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                byte[] b = ip.GetAddressBytes();
                return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
            }
            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
            {
                if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal) return true;
                byte[] b = ip.GetAddressBytes();
                return (b[0] & 0xFE) == 0xFC; // unique local fc00::/7
            }
        }
        return host.Contains(".local", StringComparison.OrdinalIgnoreCase) || host.Contains(".lan", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsBrowser(string proc) => proc is "chrome" or "msedge" or "firefox" or "brave" or "opera" or "vivaldi" or "chromium" or "chrome_proxy" or "msedgewebview2" or "webviewhost";

    private static bool IsAiTool(string proc) => proc is "python" or "pythonw" or "py" or "node" or "ollama" or "ollama app" or "lm studio" or "lm-studio" or "comfyui" or "litert" or "litert-lm" or "jupyter" or "cursor" or "claude" or "windsurf" or "code"
        || proc.Contains("litert", StringComparison.OrdinalIgnoreCase) || proc.Contains("ollama", StringComparison.OrdinalIgnoreCase) || proc.Contains("lmstudio", StringComparison.OrdinalIgnoreCase)
        || proc.Contains("lm-studio", StringComparison.OrdinalIgnoreCase) || proc.Contains("comfy", StringComparison.OrdinalIgnoreCase) || proc.Contains("jupyter", StringComparison.OrdinalIgnoreCase);

    private static bool IsWindowsComponent(string proc) => proc is "svchost" or "system" or "system idle process" or "msmpeng" or "tiworker" or "wuauclt" or "usocoreworker" or "backgroundtaskhost" or "runtimebroker" or "searchhost" or "searchapp" or "widgets" or "startmenuexperiencehost" or "shellexperiencehost" or "dwm" or "explorer" or "msiexec" or "trustedinstaller" or "spoolsv" or "lsass" or "services" or "smartscreen" or "securityhealthservice" or "microsoftedgeupdate" or "googleupdate" or "wuapihost" or "devicecensus" or "wsappx" or "ctfmon"
        || proc.StartsWith("windows", StringComparison.OrdinalIgnoreCase) || proc.StartsWith("microsoft", StringComparison.OrdinalIgnoreCase);

    private static bool IsDesktopApp(string proc) => proc is "teams" or "ms-teams" or "slack" or "discord" or "spotify" or "onedrive" or "dropbox" or "steam" or "steamwebhelper" or "epicgameslauncher" or "code" or "telegram" or "whatsapp" or "signal" or "zoom" or "skype" or "firefox developer edition";

    private static bool IsSuspiciousName(string proc)
    {
        string l = proc.ToLowerInvariant();
        return l.Contains("mimikatz") || l.Contains("xmrig") || l.Contains("njrat") || l.Contains("remcos") || l.Contains("asyncrat") || l.Contains("keylogger") || l.Contains("darkcomet") || l.Contains("formbook") || l.Contains("redline");
    }

    /// <summary>Plain-English explanation of why this connection opened or closed (deterministic, testable).</summary>
    internal static string Explain(ActiveTcpConnection c, bool opened)
    {
        string proc = string.IsNullOrWhiteSpace(c.ProcessName) ? "unknown app" : c.ProcessName.Trim();
        string lower = proc.ToLowerInvariant();
        string host = HostOf(c.Remote);
        string service = c.Service;
        string portLabel = c.RemotePort > 0 ? $"port {c.RemotePort}{(service.Length > 0 ? $" ({service})" : "")}" : "remote port";

        if (!opened)
        {
            if (c.IsLoopback) return "Local loopback connection closed - an app finished talking to a service on this PC.";
            return $"Connection closed - the request finished, timed out, or {proc} released the socket.";
        }

        if (c.IsLoopback) return "Local loopback - an app talking to a service on this PC (no internet egress).";
        if (IsPrivateHost(host)) return $"Local network (LAN) connection to {host} over {portLabel} - device or local service.";
        if (IsSuspiciousName(proc)) return $"WARNING: {proc} opened an outbound connection to {host} over {portLabel} - process name matches known malware/spyware.";
        if (lower.Contains("fanzi")) return $"FANZi app request over {portLabel} - update check, cloud sync, weather or telemetry.";
        if (IsBrowser(lower)) return $"Browser web request over {portLabel} ({service} ) - page load, CDN asset, cache refresh, sync or background tab.".Replace("( )", "");
        if (IsAiTool(lower)) return $"Local AI tool / agent '{proc}' calling a model or API endpoint over {portLabel} ({host}).";
        if (IsWindowsComponent(lower)) return $"Windows component / service background request over {portLabel} - update, telemetry, sync or content delivery.";
        if (IsDesktopApp(lower)) return $"Desktop app '{proc}' online request over {portLabel} - sync, content or messaging.";
        if (c.RemotePort == 53) return $"DNS lookup from {proc} to {host}:53.";
        if (c.RemotePort == 123) return $"Time sync (NTP) from {proc} to {host}.";
        if (c.RemotePort is 80 or 443 or 8080 or 8443) return $"Web request from {proc} over {portLabel} ({host}).";
        return $"New outbound TCP connection from {proc} to {host} over {portLabel} - review if you do not recognise this app.";
    }

    /// <summary>Danger rating: Safe / Info / Caution / Danger (deterministic, testable).</summary>
    internal static string ClassifyDanger(ActiveTcpConnection c, bool opened)
    {
        string proc = (c.ProcessName ?? "").Trim().ToLowerInvariant();
        string host = HostOf(c.Remote);
        int port = c.RemotePort;

        if (IsSuspiciousName(proc)) return "Danger";
        if (c.IsLoopback) return "Safe";
        if (!opened) return "Info";

        // Remote administration / legacy cleartext ports on non-loopback are always worth a caution.
        if (port is 21 or 23 or 135 or 139 or 445 or 1433 or 3306 or 3389 or 5900)
            return port is 23 or 445 ? "Danger" : "Caution";

        if (IsBrowser(proc) || IsWindowsComponent(proc) || proc.Contains("fanzi"))
            return "Safe";
        if (IsPrivateHost(host))
            return "Safe";
        if (IsAiTool(proc) || IsDesktopApp(proc))
            return port is 80 or 443 or 8080 or 8443 ? "Safe" : "Caution";

        // Unknown app + external host: standard web ports are "Caution - review", anything else is also Caution.
        if (port is 80 or 443 or 8080 or 8443)
            return "Caution - unknown app";
        return "Caution - unknown app / port";
    }
}

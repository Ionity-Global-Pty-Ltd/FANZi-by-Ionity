using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Fanzi.FanControl.Services.Tools;

public sealed record SecurityProgress(int Percent, string Status);
public sealed record SecurityFinding(string Severity, string Kind, string Title, string Detail, string Recommendation, int Pid = 0, string? Path = null);
public sealed record SecurityScanResult(
    DateTime StartedUtc,
    TimeSpan Duration,
    int FilesScanned,
    int ProcessesChecked,
    int StartupEntriesChecked,
    int DnsEntriesChecked,
    int DefinitionDomains,
    int DefinitionProcesses,
    string DefinitionsSource,
    DateTime DefinitionsUpdatedUtc,
    IReadOnlyList<SecurityFinding> Findings);
public sealed record DefinitionsPullResult(bool Success, int Domains, string Message);
public sealed record NetGuardConnection(string Remote, int Port, string State, string Service, bool IsLoopback)
{
    public string Display => $"{Remote}:{Port} ({(Service.Length > 0 ? Service + " · " : "")}{State})";
}

public sealed class SecurityDefinitions
{
    public string Version { get; set; } = "1";
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public string Source { get; set; } = "FANZi built-in";
    public List<string> MalwareDomains { get; set; } = new();
    public List<string> SpywareProcessNames { get; set; } = new();
}

/// <summary>
/// v15.0.8: Basic Antivirus + Spyware/Malware check + NetGuard firewall helpers.
/// AV is honest about being BASIC: signature/heuristic checks only (EICAR test signature, known spyware/malware
/// process names, suspicious startup commands, risky double extensions, script patterns) - not a replacement for
/// Windows Defender. Spyware definitions can be pulled from the public StevenBlack malware/adware hosts list and are
/// checked against the Windows hosts file and DNS cache; built-in definitions always work offline.
/// NetGuard wraps Windows Firewall: profile state, per-app block/unblock, remote-IP block/unblock, live connections.
/// </summary>
public sealed class SecurityGuardService
{
    public const string DefinitionsUrl = "https://raw.githubusercontent.com/StevenBlack/hosts/master/hosts";
    private const string EicarSignature = "X5O!P%@AP[4\\PZX54(P^)7CC)7}$EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*";
    private static readonly string[] BuiltInProcessNames =
    {
        "mimikatz", "keylogger", "njrat", "remcos", "quasar", "asyncrat", "darkcomet", "orcus", "nanocore", "formbook",
        "redline", "vidar", "lokibot", "agenttesla", "smokeloader", "cobaltstrike", "xmrig", "amadey", "raccine",
        "netwire", "azorult", "hawkeye", "pupy", "metasploit",
    };
    private static readonly string[] BuiltInDomains =
    {
        "malware.testing.google.test", "malware.wicar.org", "eicar.org",
    };
    private static readonly HashSet<string> RiskyDoubleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf.exe", ".doc.exe", ".docx.exe", ".jpg.exe", ".jpeg.exe", ".png.exe", ".txt.exe", ".mp3.exe", ".mp4.exe",
        ".zip.exe", ".rar.exe", ".pdf.scr", ".jpg.scr", ".doc.scr", ".xls.exe", ".ppt.exe", ".html.exe", ".htm.exe",
        ".pdf.js", ".doc.js", ".jpg.vbs", ".pdf.bat", ".jpg.cmd", ".txt.ps1",
    };
    private static readonly string[] ScriptPatterns =
    {
        "downloadstring", "downloadfile", "-encodedcommand", " -enc ", "frombase64string", "invoke-expression",
        "wscript.shell", "mshta ", "urlopen(", "shell.application", "start-process -windowstyle hidden",
    };

    private readonly HttpClient _http = CreateHttp();
    private SecurityDefinitions _defs = BuiltIn();
    private bool _loaded;
    private readonly HashSet<string> _domainSet = new(StringComparer.OrdinalIgnoreCase);

    private static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(40) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"FANZi-IO-nity/{AppVersion.Display}");
        return c;
    }

    private static SecurityDefinitions BuiltIn() => new()
    {
        Version = "1",
        UpdatedUtc = DateTime.UtcNow,
        Source = "FANZi built-in",
        MalwareDomains = BuiltInDomains.ToList(),
        SpywareProcessNames = BuiltInProcessNames.ToList(),
    };

    public string DefinitionsPath => Path.Combine(DiagnosticsFolder.Root, "security", "definitions.json");
    public int DomainCount => _defs.MalwareDomains.Count;
    public int ProcessCount => _defs.SpywareProcessNames.Count;
    public string DefinitionsSource => _defs.Source;
    public DateTime DefinitionsUpdatedUtc => _defs.UpdatedUtc;
    public string DefinitionsSummary => $"{_defs.Source} · {_defs.MalwareDomains.Count} spyware/malware domain(s) · {_defs.SpywareProcessNames.Count} process name(s) · updated {_defs.UpdatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}";

    public async Task<SecurityDefinitions> LoadDefinitionsAsync(CancellationToken ct = default)
    {
        if (_loaded) return _defs;
        _loaded = true;
        try
        {
            if (File.Exists(DefinitionsPath))
            {
                var loaded = JsonSerializer.Deserialize<SecurityDefinitions>(await File.ReadAllTextAsync(DefinitionsPath, ct).ConfigureAwait(false));
                if (loaded is not null && loaded.MalwareDomains.Count > 0)
                {
                    foreach (string p in BuiltInProcessNames) if (!loaded.SpywareProcessNames.Contains(p, StringComparer.OrdinalIgnoreCase)) loaded.SpywareProcessNames.Add(p);
                    _defs = loaded;
                }
            }
        }
        catch { _defs = BuiltIn(); }
        RebuildDomainSet();
        return _defs;
    }

    private void RebuildDomainSet()
    {
        _domainSet.Clear();
        foreach (string d in _defs.MalwareDomains) if (!string.IsNullOrWhiteSpace(d)) _domainSet.Add(d.Trim().TrimEnd('.'));
    }

    /// <summary>Pulls the public StevenBlack malware/adware hosts list; only the official https URL is used.</summary>
    public async Task<DefinitionsPullResult> PullDefinitionsAsync(IProgress<SecurityProgress>? progress = null, CancellationToken ct = default)
    {
        await LoadDefinitionsAsync(ct).ConfigureAwait(false);
        progress?.Report(new SecurityProgress(10, "Connecting to definitions source…"));
        try
        {
            string text = await _http.GetStringAsync(DefinitionsUrl, ct).ConfigureAwait(false);
            progress?.Report(new SecurityProgress(60, "Parsing malware / spyware definitions…"));
            var domains = ParseHostsDomains(text);
            if (domains.Count == 0) return new DefinitionsPullResult(false, _defs.MalwareDomains.Count, "Definitions source returned no usable domains — kept existing definitions.");
            var merged = new HashSet<string>(domains, StringComparer.OrdinalIgnoreCase);
            foreach (string b in BuiltInDomains) merged.Add(b);
            _defs.MalwareDomains = merged.Take(200_000).ToList();
            _defs.SpywareProcessNames = _defs.SpywareProcessNames.Count > 0 ? _defs.SpywareProcessNames : BuiltInProcessNames.ToList();
            _defs.Source = "StevenBlack malware/adware hosts (pulled)";
            _defs.UpdatedUtc = DateTime.UtcNow;
            RebuildDomainSet();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(DefinitionsPath)!);
                await File.WriteAllTextAsync(DefinitionsPath, JsonSerializer.Serialize(_defs), ct).ConfigureAwait(false);
            }
            catch { /* in-memory definitions still work */ }
            progress?.Report(new SecurityProgress(100, $"Definitions updated — {_defs.MalwareDomains.Count} domains"));
            return new DefinitionsPullResult(true, _defs.MalwareDomains.Count, $"Pulled {_defs.MalwareDomains.Count} spyware / malware domains from StevenBlack hosts. Updated {_defs.UpdatedUtc.ToLocalTime():HH:mm}.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new DefinitionsPullResult(false, _defs.MalwareDomains.Count, "Could not pull definitions: " + ex.Message + " — built-in definitions remain active.");
        }
    }

    /// <summary>Parses "0.0.0.0 domain" / "127.0.0.1 domain" hosts lines into unique hostnames. Pure - unit-tested.</summary>
    public static IReadOnlyList<string> ParseHostsDomains(string text)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in (text ?? "").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            int hash = line.IndexOf('#');
            if (hash >= 0) line = line[..hash].Trim();
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            if (parts[0] is not ("0.0.0.0" or "127.0.0.1" or "::" or "::1")) continue;
            foreach (string host in parts.Skip(1))
            {
                string h = host.Trim().TrimEnd('.').ToLowerInvariant();
                if (h.Length == 0 || h == "localhost" || h == "localhost.localdomain" || h == "local" || h == "broadcasthost" || h == "ip6-localhost" || h == "ip6-loopback") continue;
                if (h.Contains(' ') || h.Contains('/')) continue;
                set.Add(h);
            }
        }
        return set.ToList();
    }

    public static IReadOnlyList<string> DefaultScanFolders()
    {
        var list = new List<string>();
        void Add(string? p) { if (!string.IsNullOrWhiteSpace(p) && Directory.Exists(p) && !list.Contains(p, StringComparer.OrdinalIgnoreCase)) list.Add(p); }
        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        Add(Path.GetTempPath());
        Add(Environment.GetFolderPath(Environment.SpecialFolder.Startup));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup));
        return list;
    }

    public async Task<SecurityScanResult> ScanAsync(IProgress<SecurityProgress>? progress = null, CancellationToken ct = default)
    {
        var started = DateTime.UtcNow;
        var sw = Stopwatch.StartNew();
        await LoadDefinitionsAsync(ct).ConfigureAwait(false);
        var findings = new List<SecurityFinding>();
        int files = 0, startup = 0, dnsChecked = 0;
        var procTokens = new HashSet<string>(_defs.SpywareProcessNames.Select(p => p.ToLowerInvariant()), StringComparer.OrdinalIgnoreCase);

        // 1) Running processes — known spyware / malware / miner names.
        progress?.Report(new SecurityProgress(6, "Checking running processes against known spyware / malware names…"));
        var procs = Process.GetProcesses();
        foreach (var p in procs)
        {
            ct.ThrowIfCancellationRequested();
            string name = "";
            int pid = 0;
            try { name = p.ProcessName; pid = p.Id; } catch { }
            finally { p.Dispose(); }
            if (name.Length == 0) continue;
            string lower = name.ToLowerInvariant();
            string? hit = procTokens.FirstOrDefault(t => t.Length >= 4 && lower.Contains(t, StringComparison.OrdinalIgnoreCase));
            if (hit is not null)
                findings.Add(new SecurityFinding("CRITICAL", "Process", $"Suspicious process: {name} (PID {pid})",
                    $"Process name matches known spyware / malware / miner token \"{hit}\".",
                    "If you do not recognise it, end the process on the Tasks tab and run a full Windows Defender scan.", pid));
        }
        progress?.Report(new SecurityProgress(16, $"Processes checked: {procs.Length}"));

        // 2) Startup entries (Run / RunOnce keys + Startup folders) — suspicious commands.
        foreach (var f in CheckStartup(procTokens, ref startup, ct)) findings.Add(f);
        progress?.Report(new SecurityProgress(26, $"Startup entries checked: {startup}"));

        // 3) Files in the basic scan folders — EICAR test signature, risky double extensions, suspicious scripts.
        var folders = DefaultScanFolders();
        int totalEstimate = 0;
        var filesToScan = new List<string>();
        var enumOpts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
        foreach (string folder in folders)
        {
            try
            {
                foreach (string f in Directory.EnumerateFiles(folder, "*", enumOpts))
                {
                    filesToScan.Add(f);
                    if (filesToScan.Count >= 4000) break;
                }
            }
            catch { }
            if (filesToScan.Count >= 4000) break;
        }
        totalEstimate = filesToScan.Count;
        foreach (string file in filesToScan)
        {
            ct.ThrowIfCancellationRequested();
            files++;
            if (files % 100 == 0)
                progress?.Report(new SecurityProgress(26 + (int)(files * 50.0 / Math.Max(1, totalEstimate)), $"Scanning files… {files}/{totalEstimate}"));
            try
            {
                var fi = new FileInfo(file);
                string lowerName = fi.Name.ToLowerInvariant();
                string? ext = RiskyDoubleExtensions.FirstOrDefault(e => lowerName.EndsWith(e, StringComparison.OrdinalIgnoreCase));
                if (ext is not null)
                {
                    findings.Add(new SecurityFinding("WARN", "File", $"Suspicious double extension: {fi.Name}",
                        $"{file} ends with {ext} — a common disguise for executables/scripts.", "Do not open it; delete it if you did not create it.", 0, file));
                    continue;
                }
                string? nameToken = procTokens.FirstOrDefault(t => t.Length >= 5 && lowerName.Contains(t, StringComparison.OrdinalIgnoreCase));
                if (nameToken is not null)
                {
                    findings.Add(new SecurityFinding("WARN", "File", $"File name matches a known malware / spyware token: {fi.Name}",
                        $"{file} · token \"{nameToken}\".", "Check the file's origin; quarantine/delete it if unexpected.", 0, file));
                    continue;
                }
                if (fi.Length > 8_000_000) continue;
                byte[] bytes = await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false);
                if (bytes.Length <= 2_000_000)
                {
                    string text = Encoding.ASCII.GetString(bytes);
                    if (text.Contains(EicarSignature, StringComparison.Ordinal))
                        findings.Add(new SecurityFinding("WARN", "File", "EICAR antivirus test signature detected",
                            $"{file} contains the EICAR test string (harmless test file, but proves the scanner works).", "Delete the test file.", 0, file));
                    string lext = Path.GetExtension(file).ToLowerInvariant();
                    if (lext is ".ps1" or ".bat" or ".cmd" or ".vbs" or ".js" or ".hta" or ".wsf")
                    {
                        string lower = text.ToLowerInvariant();
                        string? pattern = ScriptPatterns.FirstOrDefault(p => lower.Contains(p, StringComparison.Ordinal));
                        if (pattern is not null)
                            findings.Add(new SecurityFinding("WARN", "Script", $"Suspicious script pattern in {fi.Name}",
                                $"{file} contains \"{pattern.Trim()}\".", "Review the script before running it; delete it if it arrived by email/download.", 0, file));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException) { if (ex is OperationCanceledException) throw; }
        }

        // 4) Spyware / adware / malware domains in hosts file + DNS cache against definitions.
        progress?.Report(new SecurityProgress(80, "Checking hosts file and DNS cache against spyware / malware definitions…"));
        foreach (var hit in CheckHostsFile(_domainSet)) findings.Add(hit);
        var dnsDomains = ReadDnsCacheDomains(ct);
        dnsChecked = dnsDomains.Count;
        int dnsHits = 0;
        foreach (string d in dnsDomains)
        {
            if (!DomainMatchesDefinitions(d)) continue;
            dnsHits++;
            if (dnsHits > 30) break;
            findings.Add(new SecurityFinding("INFO", "Spyware domain", $"Spyware / adware domain seen in DNS cache: {d}",
                "Matches the pulled malware / adware definitions. DNS cache only shows a recent lookup — it is not proof of infection.",
                "Check which app/browser contacted it (Network tab → Where It Went); run Windows Defender if unexpected."));
        }
        progress?.Report(new SecurityProgress(96, $"Checked {files} file(s), {startup} startup entries, {dnsChecked} DNS cache entries"));

        findings = findings
            .OrderBy(f => f.Severity switch { "CRITICAL" => 0, "WARN" => 1, "INFO" => 2, _ => 3 })
            .Take(120).ToList();
        progress?.Report(new SecurityProgress(100, $"Scan complete — {findings.Count} finding(s)"));
        return new SecurityScanResult(started, sw.Elapsed, files, procs.Length, startup, dnsChecked,
            _defs.MalwareDomains.Count, _defs.SpywareProcessNames.Count, _defs.Source, _defs.UpdatedUtc, findings);
    }

    private IEnumerable<SecurityFinding> CheckStartup(HashSet<string> procTokens, ref int count, CancellationToken ct)
    {
        var list = new List<SecurityFinding>();
        var keys = new[]
        {
            (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run"),
            (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\RunOnce"),
            (Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run"),
            (Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\RunOnce"),
            (Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"),
        };
        foreach (var (root, path) in keys)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var key = root.OpenSubKey(path);
                if (key is null) continue;
                foreach (string name in key.GetValueNames())
                {
                    count++;
                    string data = key.GetValue(name)?.ToString() ?? "";
                    string lower = (name + " " + data).ToLowerInvariant();
                    if (lower.Contains("powershell") && (lower.Contains("-enc") || lower.Contains("encodedcommand") || lower.Contains("downloadstring") || lower.Contains("invoke-webrequest") || lower.Contains("hidden")))
                        list.Add(new SecurityFinding("CRITICAL", "Startup", $"Suspicious PowerShell startup entry: {name}",
                            $@"{path}\{name} = {data}", "Disable it in Tools → Startup Apps / Windows Task Manager → Startup, then run Windows Defender.", 0, data));
                    else if (lower.Contains("mshta") || lower.Contains("regsvr32") && lower.Contains("/i:http") || lower.Contains("wscript") && (lower.Contains("\\temp\\") || lower.Contains("\\appdata\\")))
                        list.Add(new SecurityFinding("CRITICAL", "Startup", $"Suspicious script startup entry: {name}",
                            $@"{path}\{name} = {data}", "Disable this startup entry and check the referenced script.", 0, data));
                    else
                    {
                        string? token = procTokens.FirstOrDefault(t => t.Length >= 5 && lower.Contains(t, StringComparison.OrdinalIgnoreCase));
                        if (token is not null)
                            list.Add(new SecurityFinding("WARN", "Startup", $"Startup entry matches known malware token: {name}",
                                $"{path}\\{name} = {data} (token \"{token}\")", "Disable it if you do not recognise it.", 0, data));
                    }
                }
            }
            catch { }
        }
        foreach (string dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup) })
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
            foreach (string file in Directory.EnumerateFiles(dir).Take(200))
            {
                count++;
                string lower = Path.GetFileName(file).ToLowerInvariant();
                string? token = procTokens.FirstOrDefault(t => t.Length >= 5 && lower.Contains(t, StringComparison.OrdinalIgnoreCase));
                if (token is not null || RiskyDoubleExtensions.Any(e => lower.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
                    list.Add(new SecurityFinding("WARN", "Startup", $"Suspicious startup file: {Path.GetFileName(file)}",
                        file, "Remove it from the Startup folder if you did not put it there.", 0, file));
            }
        }
        return list;
    }

    private static IEnumerable<SecurityFinding> CheckHostsFile(HashSet<string> domains)
    {
        var list = new List<SecurityFinding>();
        try
        {
            string hosts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");
            if (!File.Exists(hosts)) yield break;
            foreach (string raw in File.ReadLines(hosts))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                int hash = line.IndexOf('#'); if (hash >= 0) line = line[..hash].Trim();
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                foreach (string host in parts.Skip(1))
                {
                    string h = host.Trim().TrimEnd('.').ToLowerInvariant();
                    if (DomainMatchesStatic(h, domains))
                        list.Add(new SecurityFinding("WARN", "Hosts file", $"Hosts file entry for spyware / adware domain: {h}",
                            $"{parts[0]} {h} in {hosts}", "Remove the entry if you did not add it intentionally; malware sometimes redirects domains via hosts."));
                }
            }
        }
        catch { }
        foreach (var f in list) yield return f;
    }

    private bool DomainMatchesDefinitions(string domain) => DomainMatchesStatic(domain, _domainSet);
    private static bool DomainMatchesStatic(string domain, HashSet<string> domains)
    {
        if (domains.Count == 0 || string.IsNullOrWhiteSpace(domain)) return false;
        string d = domain.Trim().TrimEnd('.').ToLowerInvariant();
        if (domains.Contains(d)) return true;
        int dot = d.IndexOf('.');
        while (dot > 0 && dot < d.Length - 1)
        {
            d = d[(dot + 1)..];
            if (domains.Contains(d)) return true;
            dot = d.IndexOf('.');
        }
        return false;
    }

    private static List<string> ReadDnsCacheDomains(CancellationToken ct)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var p = Process.Start(new ProcessStartInfo("ipconfig.exe", "/displaydns")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            });
            if (p is null) return new List<string>();
            var t = p.StandardOutput.ReadToEndAsync(ct);
            p.WaitForExit(6000);
            string output = t.GetAwaiter().GetResult();
            foreach (string raw in output.Split('\n'))
            {
                string line = raw.Trim();
                int idx = line.IndexOf("Record Name", StringComparison.OrdinalIgnoreCase);
                if (idx < 0) continue;
                int colon = line.IndexOf(':', idx);
                if (colon < 0) continue;
                string d = line[(colon + 1)..].Trim();
                int sp = d.IndexOf(' '); if (sp > 0) d = d[..sp];
                if (d.Length > 0 && !d.Contains(' ')) result.Add(d);
            }
        }
        catch { }
        return result.ToList();
    }

    // ── NetGuard (Windows Firewall helpers) ──────────────────────────────────

    public static (bool Success, bool DomainOn, bool PrivateOn, bool PublicOn, string Summary) GetFirewallState()
    {
        string raw = RunCapture("netsh.exe", "advfirewall show allprofiles state", 7000);
        bool d = false, p = false, u = false;
        string? section = null;
        foreach (string line in raw.Split('\n'))
        {
            string t = line.Trim();
            if (t.StartsWith("Domain Profile", StringComparison.OrdinalIgnoreCase)) section = "d";
            else if (t.StartsWith("Private Profile", StringComparison.OrdinalIgnoreCase)) section = "p";
            else if (t.StartsWith("Public Profile", StringComparison.OrdinalIgnoreCase)) section = "u";
            else if (t.StartsWith("State", StringComparison.OrdinalIgnoreCase))
            {
                bool on = t.Contains("ON", StringComparison.OrdinalIgnoreCase) && !t.Contains("OFF", StringComparison.OrdinalIgnoreCase);
                if (section == "d") d = on; else if (section == "p") p = on; else if (section == "u") u = on;
            }
        }
        bool ok = raw.Length > 0 && (d || p || u || raw.Contains("ON", StringComparison.OrdinalIgnoreCase));
        string summary = ok
            ? $"Windows Firewall — Domain {(d ? "ON" : "OFF")} · Private {(p ? "ON" : "OFF")} · Public {(u ? "ON" : "OFF")}"
            : "Windows Firewall state could not be read (run FANZi as Administrator).";
        return (ok, d, p, u, summary);
    }

    public static (bool Success, string Message) SetFirewallEnabled(bool enabled)
    {
        string state = enabled ? "on" : "off";
        var (ok, output) = Run("netsh.exe", $"advfirewall set allprofiles state {state}", 8000);
        return (ok, ok ? $"Windows Firewall switched {(enabled ? "ON" : "OFF")} for all profiles." : "Firewall change failed (Administrator required?): " + output);
    }

    public static (bool Success, string Message) BlockApp(string exe)
    {
        if (string.IsNullOrWhiteSpace(exe)) return (false, "Enter an app exe name (e.g. chrome.exe).");
        bool ok = new NetworkMonitorService().BlockAppNetwork(exe);
        return (ok, ok ? $"NetGuard: blocked internet for {NetworkMonitorService.NormalizeExeName(exe)} (Windows Firewall inbound + outbound)." : $"NetGuard: could not block {exe} — run as Administrator.");
    }

    public static (bool Success, string Message) UnblockApp(string exe)
    {
        if (string.IsNullOrWhiteSpace(exe)) return (false, "Enter an app exe name (e.g. chrome.exe).");
        bool ok = new NetworkMonitorService().UnblockAppNetwork(exe);
        return (ok, $"NetGuard: removed firewall block for {NetworkMonitorService.NormalizeExeName(exe)}.");
    }

    public static IReadOnlyList<NetGuardConnection> GetActiveConnections()
    {
        var list = new List<NetGuardConnection>();
        try
        {
            foreach (var c in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections())
            {
                if (c.State != TcpState.Established) continue;
                var ep = c.RemoteEndPoint;
                if (ep is null) continue;
                string ip = ep.Address.ToString();
                bool loop = IPAddress.IsLoopback(ep.Address);
                list.Add(new NetGuardConnection(ip, ep.Port, c.State.ToString(), NetworkUsageTracker.PortServiceName(ep.Port), loop));
            }
        }
        catch { }
        return list.OrderBy(c => c.IsLoopback ? 1 : 0).ThenBy(c => c.Remote).ThenBy(c => c.Port).Take(60).ToList();
    }

    public static (bool Success, string Message) BlockRemoteIp(string? ipText)
    {
        if (!IPAddress.TryParse(ipText?.Trim(), out var ip)) return (false, "Enter a valid IP address to block (e.g. 203.0.113.10).");
        if (ip.AddressFamily != AddressFamily.InterNetwork) return (false, "NetGuard basic block supports IPv4 addresses.");
        string rule = $"FANZi NetGuard Block {ip}";
        var (ok, output) = Run("netsh.exe", $"advfirewall firewall add rule name=\"{rule}\" dir=out remoteip={ip} action=block enable=yes profile=any", 8000);
        return (ok, ok ? $"NetGuard: blocked outbound traffic to {ip}." : "Could not add firewall rule: " + output);
    }

    public static (bool Success, string Message) UnblockRemoteIp(string? ipText)
    {
        if (!IPAddress.TryParse(ipText?.Trim(), out var ip)) return (false, "Enter a valid IP address to unblock.");
        string rule = $"FANZi NetGuard Block {ip}";
        var (ok, output) = Run("netsh.exe", $"advfirewall firewall delete rule name=\"{rule}\" dir=out remoteip={ip}", 8000);
        return (ok, ok ? $"NetGuard: removed block for {ip}." : "Could not remove firewall rule (it may not exist): " + output.Trim());
    }

    private static (bool Ok, string Output) Run(string file, string args, int timeoutMs)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            });
            if (p is null) return (false, "process did not start");
            string o = p.StandardOutput.ReadToEnd();
            string e = p.StandardError.ReadToEnd();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return (false, "timed out"); }
            return (p.ExitCode == 0, (o + " " + e).Trim());
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    private static string RunCapture(string file, string args, int timeoutMs) => Run(file, args, timeoutMs).Output;
}

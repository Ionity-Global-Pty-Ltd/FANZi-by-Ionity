using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services.Tools;

/// <summary>v15.4.0: one Windows DNS resolver cache entry (from "ipconfig /displaydns").</summary>
public sealed record DnsCacheEntry(string Name, string Type, string Data, string Ttl);

/// <summary>
/// v15.4.0: DNS resolver cache inspection + logging - reads the OS DNS cache (Windows: ipconfig /displaydns;
/// Linux: resolvectl statistics / systemd-resolved summary where available), writes snapshots to
/// &lt;diagnostics&gt;\cache\dns-cache-YYYYMMDD.jsonl (when logging is on), and can flush the cache.
/// Read-only unless Flush is called. Never throws.
/// </summary>
public static class DnsCacheService
{
    public static string DnsLogDirectory => Path.Combine(DiagnosticsFolder.Root, "cache");
    public static string DnsLogFileFor(DateTime localDate) => Path.Combine(DnsLogDirectory, $"dns-cache-{localDate:yyyyMMdd}.jsonl");

    private static readonly Regex RecordSection = new(@"(?im)^\s*(?:Record Name|Name)\s*(?:\.\s*)*:\s*(?<name>\S+)", RegexOptions.Compiled);
    private static readonly Regex RecordType = new(@"(?im)^\s*Record Type\s*(?:\.\s*)*:\s*(?<v>.+)$", RegexOptions.Compiled);
    private static readonly Regex RecordData = new(@"(?im)^\s*(?:A \(Host\) Record|AAAA Record|CNAME Record|PTR Record|Data)\s*(?:\.\s*)*:\s*(?<v>.+)$", RegexOptions.Compiled);
    private static readonly Regex RecordTtl = new(@"(?im)^\s*Time to Live\s*(?:\.\s*)*:\s*(?<v>.+)$", RegexOptions.Compiled);

    /// <summary>Reads the current DNS cache entries (best effort, bounded to <paramref name="max"/>).</summary>
    public static async Task<IReadOnlyList<DnsCacheEntry>> ReadAsync(int max = 400, CancellationToken ct = default)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                string output = await RunAsync("ipconfig", "/displaydns", ct).ConfigureAwait(false);
                return ParseDisplayDns(output, max);
            }
            // Linux / macOS: systemd-resolved statistics or resolvectl cache (may need root); best effort summary only.
            if (OperatingSystem.IsLinux())
            {
                string stat = await RunAsync("resolvectl", "statistics", ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(stat))
                {
                    return new[] { new DnsCacheEntry("systemd-resolved", "Cache statistics", stat.Trim().Replace(Environment.NewLine, " | "), "") };
                }
            }
            return Array.Empty<DnsCacheEntry>();
        }
        catch { return Array.Empty<DnsCacheEntry>(); }
    }

    /// <summary>Pure parser for "ipconfig /displaydns" text. Unit-tested.</summary>
    public static IReadOnlyList<DnsCacheEntry> ParseDisplayDns(string text, int max = 400)
    {
        var list = new List<DnsCacheEntry>();
        if (string.IsNullOrWhiteSpace(text)) return list;
        foreach (string block in SplitBlocks(text))
        {
            var nm = RecordSection.Match(block);
            if (!nm.Success) continue;
            string name = nm.Groups["name"].Value.Trim().TrimEnd('.');
            string type = RecordType.Match(block) is { Success: true } t ? t.Groups["v"].Value.Trim() : "";
            string data = RecordData.Match(block) is { Success: true } d ? d.Groups["v"].Value.Trim() : "";
            string ttl = RecordTtl.Match(block) is { Success: true } l ? l.Groups["v"].Value.Trim() : "";
            if (data.Length == 0) continue;
            list.Add(new DnsCacheEntry(name, type, data, ttl));
            if (list.Count >= max) break;
        }
        return list;
    }

    private static IEnumerable<string> SplitBlocks(string text)
    {
        // Each record starts with "Record Name" (ASCII) or "Name" / "Name" (localized); treat blank-line groups as blocks.
        var sb = new StringBuilder();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Trim().Length == 0 && sb.Length > 0)
            {
                yield return sb.ToString();
                sb.Clear();
            }
            else sb.AppendLine(line);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    /// <summary>Appends a snapshot line (timestamp + machine id + entries count) to today's dns-cache JSONL log. Never throws.</summary>
    public static void LogSnapshot(IReadOnlyList<DnsCacheEntry> entries, DateTime? localNow = null)
    {
        try
        {
            var now = localNow ?? DateTime.Now;
            Directory.CreateDirectory(DnsLogDirectory);
            var record = new
            {
                TimeLocal = now,
                MachineId = MachineId.Value,
                Count = entries.Count,
                Entries = entries.Take(400).Select(e => new { e.Name, e.Type, e.Data, e.Ttl }).ToList(),
            };
            string line = JsonSerializer.Serialize(record);
            lock (typeof(DnsCacheService))
            {
                File.AppendAllText(DnsLogFileFor(now), line + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch { /* best effort */ }
    }

    /// <summary>Flushes the OS DNS resolver cache (ipconfig /flushdns on Windows; resolvectl flush-caches on Linux).</summary>
    public static async Task<(bool Ok, string Message)> FlushAsync(CancellationToken ct = default)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                string o = await RunAsync("ipconfig", "/flushdns", ct).ConfigureAwait(false);
                return (true, string.IsNullOrWhiteSpace(o) ? "DNS cache flushed." : o.Trim());
            }
            if (OperatingSystem.IsLinux())
            {
                string o = await RunAsync("resolvectl", "flush-caches", ct).ConfigureAwait(false);
                return (true, string.IsNullOrWhiteSpace(o) ? "DNS cache flushed." : o.Trim());
            }
            return (false, "DNS flush is not supported on this OS.");
        }
        catch (Exception ex) { return (false, "DNS flush failed: " + ex.Message); }
    }

    private static async Task<string> RunAsync(string file, string args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        using var p = Process.Start(psi);
        if (p is null) return "";
        var outTask = p.StandardOutput.ReadToEndAsync(ct);
        string err = await p.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
        string output = await outTask.ConfigureAwait(false);
        p.WaitForExit(5000);
        return string.IsNullOrWhiteSpace(output) ? err : output;
    }
}

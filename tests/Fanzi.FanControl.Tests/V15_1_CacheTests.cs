using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Fanzi.FanControl.Services.Tools;
using Fanzi.FanControl.ViewModels;
using Xunit;

namespace Fanzi.FanControl.Tests;

/// <summary>v15.1.0: Cache X-Ray — cache measurement, netstat parsing, connection change diff/why/danger classification.</summary>
public sealed class V15_1_CacheTests
{
    [Fact]
    public void Cache_scan_measures_size_files_extensions_and_last_write()
    {
        string dir = Path.Combine(Path.GetTempPath(), "fanzi-cache-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "nested"));
        try
        {
            byte[] data = new byte[10_000];
            new Random(3).NextBytes(data);
            File.WriteAllBytes(Path.Combine(dir, "a.bin"), data);
            File.WriteAllBytes(Path.Combine(dir, "b.bin"), data);
            File.WriteAllText(Path.Combine(dir, "nested", "c.txt"), "hello cache");
            File.WriteAllText(Path.Combine(dir, "single.dat"), "single");

            var folder = CacheInspectorService.ScanPaths(new[] { dir });
            Assert.Equal(10_000 + 10_000 + 11 + 6, folder.SizeBytes);
            Assert.Equal(4, folder.FileCount);
            Assert.NotNull(folder.LastWriteLocal);
            Assert.Equal(".bin", folder.TopExtensions[0].Ext);
            Assert.Equal(50, folder.TopExtensions[0].Percent, 3);

            var single = CacheInspectorService.ScanPaths(new[] { Path.Combine(dir, "single.dat") });
            Assert.Equal(1, single.FileCount);
            Assert.Equal(6, single.SizeBytes);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Netstat_output_parses_remote_loopback_listening_and_process_names()
    {
        string sample =
            "Active Connections\n" +
            "  Proto  Local Address          Foreign Address        State           PID\n" +
            "  TCP    127.0.0.1:5150         0.0.0.0:0              LISTENING       19064\n" +
            "  TCP    192.168.1.20:50000     142.250.72.14:443      ESTABLISHED     5678\n" +
            "  TCP    127.0.0.1:50001        127.0.0.1:5150         ESTABLISHED     9999\n" +
            "  TCP    [::1]:50002            [::1]:9379             ESTABLISHED     8888\n" +
            "  TCP    192.168.1.20:50003     203.0.113.5:23         SYN_SENT        7777\n" +
            "  UDP    192.168.1.20:5353      0.0.0.0:0              *               1234\n" +
            "  not a netstat line\n";
        var names = new System.Collections.Generic.Dictionary<int, string>
        {
            [19064] = "MaxsunSyncService", [5678] = "chrome", [9999] = "Fanzi.FanControl",
            [8888] = "litert-lm", [7777] = "unknownapp",
        };
        var conns = CacheInspectorService.ParseNetstatOutput(sample, pid => names.TryGetValue(pid, out var n) ? n : "PID " + pid);
        Assert.Equal(5, conns.Count); // UDP + junk skipped

        var listen = Assert.Single(conns, c => c.Pid == 19064);
        Assert.True(listen.IsListening);
        Assert.Equal(0, listen.RemotePort);

        var web = Assert.Single(conns, c => c.Pid == 5678);
        Assert.Equal("chrome", web.ProcessName);
        Assert.Equal(443, web.RemotePort);
        Assert.Equal("https", web.Service);
        Assert.False(web.IsLoopback);
        Assert.False(web.IsListening);

        Assert.True(Assert.Single(conns, c => c.Pid == 9999).IsLoopback);
        Assert.True(Assert.Single(conns, c => c.Pid == 8888).IsLoopback);
        Assert.Equal(23, Assert.Single(conns, c => c.Pid == 7777).RemotePort);
    }

    [Fact]
    public void Network_change_tracker_baseline_is_silent_then_reports_opened_and_closed_with_why_and_danger()
    {
        var tracker = new NetworkChangeTracker();
        var t0 = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Local);
        var baseline = new[]
        {
            Conn(100, "chrome", "192.168.1.20:50000", "142.250.72.14:443", "ESTABLISHED"),
        };
        Assert.Empty(tracker.Diff(baseline, t0));
        Assert.True(tracker.HasSnapshot);
        Assert.Equal(1, tracker.TrackedConnections);

        var next = new[]
        {
            Conn(200, "unknownapp", "192.168.1.20:50010", "203.0.113.9:4444", "ESTABLISHED"),
            Conn(300, "python", "192.168.1.20:50011", "104.18.32.7:443", "ESTABLISHED"),
            Conn(400, "mimikatz", "192.168.1.20:50012", "198.51.100.4:443", "ESTABLISHED"),
            Conn(500, "chrome", "127.0.0.1:50013", "127.0.0.1:5150", "ESTABLISHED"),
        };
        var events = tracker.Diff(next, t0.AddSeconds(3));
        var opened = events.Where(e => e.Change == "OPENED").ToList();
        var closed = events.Where(e => e.Change == "CLOSED").ToList();
        Assert.Equal(4, opened.Count);
        Assert.Single(closed);
        Assert.Equal("chrome", closed[0].ProcessName);
        Assert.Contains("closed", closed[0].Why, StringComparison.OrdinalIgnoreCase);

        var unknown = Assert.Single(opened, e => e.ProcessName == "unknownapp");
        Assert.StartsWith("Caution", unknown.Danger);
        Assert.Contains("unknownapp", unknown.Why, StringComparison.OrdinalIgnoreCase);

        var ai = Assert.Single(opened, e => e.ProcessName == "python");
        Assert.Equal("Safe", ai.Danger);
        Assert.Contains("AI", ai.Why, StringComparison.OrdinalIgnoreCase);

        var bad = Assert.Single(opened, e => e.ProcessName == "mimikatz");
        Assert.Equal("Danger", bad.Danger);
        Assert.Contains("known malware", bad.Why, StringComparison.OrdinalIgnoreCase);

        var loop = Assert.Single(opened, e => e.ProcessName == "chrome");
        Assert.Equal("Safe", loop.Danger);
        Assert.Contains("loopback", loop.Why, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Risky_remote_ports_and_unknown_processes_are_classified()
    {
        var tracker = new NetworkChangeTracker();
        var t0 = new DateTime(2026, 12, 25, 11, 0, 0, DateTimeKind.Local);
        tracker.Diff(Array.Empty<ActiveTcpConnection>(), t0);
        var next = new[]
        {
            Conn(1, "someapp", "10.0.0.5:55000", "198.51.100.20:23", "ESTABLISHED"),   // telnet -> Danger
            Conn(2, "someapp", "10.0.0.5:55001", "198.51.100.21:3389", "ESTABLISHED"), // RDP -> Caution
            Conn(3, "someapp", "10.0.0.5:55002", "192.168.1.9:8080", "ESTABLISHED"),  // private LAN -> Safe
            Conn(4, "chrome", "10.0.0.5:55003", "203.0.113.8:443", "ESTABLISHED"),     // browser -> Safe
        };
        var events = tracker.Diff(next, t0.AddSeconds(2));
        Assert.Equal("Danger", Assert.Single(events, e => e.Remote.EndsWith(":23")).Danger);
        Assert.Equal("Caution", Assert.Single(events, e => e.Remote.EndsWith(":3389")).Danger);
        var lan = events.Where(e => e.Remote.EndsWith(":8080")).ToList(); // someapp private -> Safe; wait Caution? IsPrivate runs after known widgets? ClassifyDanger puts IsPrivate before unknown => Safe
        Assert.Equal("Safe", Assert.Single(lan).Danger);
        var browser = events.Where(e => e.ProcessName == "chrome").ToList();
        Assert.Contains(browser, e => e.Danger == "Safe");
    }

    [Fact]
    public void Cache_entry_labels_format_bytes_colors_and_relative_age()
    {
        Assert.Equal("0 B", CacheInspectorService.FormatBytes(0));
        Assert.Equal("1.0 KB", CacheInspectorService.FormatBytes(1024));
        Assert.Equal("1.0 MB", CacheInspectorService.FormatBytes(1024 * 1024));
        Assert.Equal("2.00 GB", CacheInspectorService.FormatBytes(2L * 1024 * 1024 * 1024));
        Assert.Equal("#F87171", CacheEntryVm.ColorForDanger("Danger"));
        Assert.Equal("#FBBF24", CacheEntryVm.ColorForDanger("Caution — signs you out"));
        Assert.Equal("#FBBF24", CacheEntryVm.ColorForDanger("Do not delete manually"));
        Assert.Equal("#34D399", CacheEntryVm.ColorForDanger("Safe"));
        Assert.Equal("#FBBF24", CacheEntryVm.ColorForCriticality("High"));
        Assert.Equal("#34D399", CacheEntryVm.ColorForCriticality("Low"));
        Assert.Equal("just now", CacheEntryVm.RelativeAge(DateTime.Now));
        Assert.Contains("min ago", CacheEntryVm.RelativeAge(DateTime.Now.AddMinutes(-5)));
        Assert.Contains("h ago", CacheEntryVm.RelativeAge(DateTime.Now.AddHours(-3)));
        Assert.Contains("d ago", CacheEntryVm.RelativeAge(DateTime.Now.AddDays(-4)));
        Assert.EndsWith(Path.Combine("cache", "network-changes-20261225.jsonl"), CacheInspectorService.ArchiveFileFor(new DateTime(2026, 12, 25)));
    }

    [Fact]
    public async Task Real_cache_scan_returns_measured_locations_with_full_metadata()
    {
        var result = await CacheInspectorService.ScanAsync();
        Assert.NotNull(result);
        Assert.NotEmpty(result.Entries); // the user Temp folder always exists on Windows
        Assert.True(result.TotalBytes > 0);
        foreach (var e in result.Entries.Take(10))
        {
            Assert.False(string.IsNullOrWhiteSpace(e.Name));
            Assert.False(string.IsNullOrWhiteSpace(e.Category));
            Assert.False(string.IsNullOrWhiteSpace(e.PathDisplay));
            Assert.False(string.IsNullOrWhiteSpace(e.WhatItIs));
            Assert.False(string.IsNullOrWhiteSpace(e.HowItsMade));
            Assert.False(string.IsNullOrWhiteSpace(e.Encryption));
            Assert.False(string.IsNullOrWhiteSpace(e.WhereFrom));
            Assert.False(string.IsNullOrWhiteSpace(e.Criticality));
            Assert.False(string.IsNullOrWhiteSpace(e.Danger));
            Assert.NotEmpty(e.Paths);
        }
        Assert.Contains(result.Entries, e => e.Name.Contains("Temp", StringComparison.OrdinalIgnoreCase));
    }

    private static ActiveTcpConnection Conn(int pid, string name, string local, string remote, string state)
    {
        int colon = remote.LastIndexOf(':');
        int port = int.TryParse(remote[(colon + 1)..], out int p) ? p : 0;
        string host = remote[..colon].Trim('[', ']');
        bool loop = host.StartsWith("127.", StringComparison.Ordinal) || host == "::1";
        return new ActiveTcpConnection(pid, name, local, remote, port, state, loop, IsListening: false);
    }
}

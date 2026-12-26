using System;
using System.IO;
using System.Linq;
using Fanzi.FanControl.Services;
using Fanzi.FanControl.Services.Tools;
using Xunit;

namespace Fanzi.FanControl.Tests;

/// <summary>v15.4.0: TRACK THE TRACKER, DNS cache parser/log, cookie-tracker blocklist, cert/shader cache locations.</summary>
public sealed class V15_4_TrackerTests
{
    [Fact]
    public void TrackerResolver_local_endpoints_resolve_without_network()
    {
        var local = TrackerResolver.LocalOrNull("192.168.0.230");
        Assert.NotNull(local);
        Assert.Contains("Private LAN", local!.Location);
        Assert.False(local.IsVpn);
        var loop = TrackerResolver.LocalOrNull("127.0.0.1");
        Assert.NotNull(loop);
        Assert.Contains("loopback", loop!.Location, StringComparison.OrdinalIgnoreCase);
        // Public IP needs a lookup (null means "call ResolveAsync")
        Assert.Null(TrackerResolver.LocalOrNull("1.1.1.1"));
    }

    [Fact]
    public void DnsCache_parser_reads_windows_displaydns_blocks()
    {
        const string text = "Windows IP Configuration\r\n\r\n    Record Name . . . . . : example.com\r\n    Record Type . . . . . : 1\r\n    Time to Live  . . . . : 3600\r\n    Data Length . . . . . : 4\r\n    Section . . . . . . . : Answer\r\n    A (Host) Record . . . : 93.184.216.34\r\n\r\n    Record Name . . . . . : cdn.example.net\r\n    Record Type . . . . . : 5\r\n    Time to Live  . . . . : 120\r\n    CNAME Record . . . . .: edge.example.net\r\n";
        var entries = DnsCacheService.ParseDisplayDns(text);
        Assert.Equal(2, entries.Count);
        Assert.Equal("example.com", entries[0].Name);
        Assert.Equal("93.184.216.34", entries[0].Data);
        Assert.Equal("3600", entries[0].Ttl);
        Assert.Equal("cdn.example.net", entries[1].Name);
    }

    [Fact]
    public void DnsCache_log_snapshot_writes_jsonl_with_machine_id()
    {
        var entries = new[] { new DnsCacheEntry("example.com", "1", "93.184.216.34", "3600") };
        // Log to the default diagnostics folder; verify the file line contains the machine id and the entry.
        DnsCacheService.LogSnapshot(entries);
        string file = DnsCacheService.DnsLogFileFor(DateTime.Now);
        Assert.True(File.Exists(file));
        string last = File.ReadLines(file).Last();
        Assert.Contains("\"MachineId\":\"" + MachineId.Value + "\"", last);
        Assert.Contains("example.com", last);
    }

    [Fact]
    public void Cookie_tracker_domains_cover_ad_and_cookie_sync_networks()
    {
        Assert.Contains("doubleclick.net", TrackerGuardService.CookieTrackerDomains);
        Assert.Contains("criteo.com", TrackerGuardService.CookieTrackerDomains);
        Assert.Contains("connect.facebook.net", TrackerGuardService.CookieTrackerDomains);
        Assert.Contains("hotjar.com", TrackerGuardService.CookieTrackerDomains);
        Assert.True(TrackerGuardService.CookieTrackerDomains.Count >= 40);
        Assert.Equal(TrackerGuardService.CookieTrackerDomains.Count, TrackerGuardService.CookieTrackerDomains.Distinct().Count());
    }

    [Fact]
    public void Cookie_tracker_log_writes_jsonl()
    {
        TrackerGuardService.LogCookieTracker("Chrome", "Default", @"C:\fake\Cookies", 12345, 3);
        string file = TrackerGuardService.CookieLogFileFor(DateTime.Now);
        Assert.True(File.Exists(file));
        Assert.Contains("\"Browser\":\"Chrome\"", File.ReadLines(file).Last());
    }

    [Fact]
    public void Cert_and_shader_cache_locations_are_enumerable()
    {
        var certs = TrackerGuardService.CertificateStoreFolders();
        var shaders = TrackerGuardService.ShaderCacheFolders();
        Assert.NotNull(certs);
        Assert.NotNull(shaders);
        Assert.Contains("guard-backups", TrackerGuardService.BackupRoot, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Models_tab_excludes_AI_models_from_cache_xray_scan_kind()
    {
        // The Models tab uses ModelsOnly; Cache X-Ray uses All. The scan kind filters AI / ML categories.
        Assert.NotEqual(CacheInspectorService.CacheScanKind.ModelsOnly, CacheInspectorService.CacheScanKind.CachesOnly);
        var models = new Fanzi.FanControl.ViewModels.CacheViewModel(CacheInspectorService.CacheScanKind.ModelsOnly);
        Assert.False(models.IsCacheXray);
        Assert.Equal("AI MODELS", models.Title);
        var cache = new Fanzi.FanControl.ViewModels.CacheViewModel();
        Assert.True(cache.IsCacheXray);
        Assert.Equal("CACHE X-RAY", cache.Title);
    }
}

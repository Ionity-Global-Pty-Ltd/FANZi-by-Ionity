using Fanzi.FanControl.Services;

namespace Fanzi.FanControl.Tests;

public sealed class V13BrowserTests
{
    [Theory]
    [InlineData("example.com", "https://example.com/")]
    [InlineData("https://ionity.co.za/fanzi", "https://ionity.co.za/fanzi")]
    [InlineData("http://localhost:8080", "http://localhost:8080")]
    [InlineData("fan control software", "https://duckduckgo.com/?q=fan%20control%20software")]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("file:///C:/Windows/System32", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void NormalizeUrl_AcceptsWebAddressesAndSearch_RejectsDangerousSchemes(string? input, string? expected)
    {
        string? actual = BrowserGuardService.NormalizeUrl(input);
        if (expected is null) Assert.Null(actual);
        else Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("https://Ads.Example.com/track?x=1", "ads.example.com")]
    [InlineData("  WWW.Tracker.NET ", "tracker.net")]
    [InlineData("not a domain", null)]
    [InlineData("localhost", null)]
    [InlineData("", null)]
    public void NormalizeDomain_CleansUserInput(string input, string? expected)
    {
        Assert.Equal(expected, BrowserGuardService.NormalizeDomain(input));
    }

    [Fact]
    public void BuildHostsBlock_ContainsMarkersBuiltInAndCustomDomains()
    {
        string block = BrowserGuardService.BuildHostsBlock(new[] { "ads.custom.test", "doubleclick.net" });
        Assert.StartsWith(BrowserGuardService.HostsBeginMarker, block);
        Assert.EndsWith(BrowserGuardService.HostsEndMarker, block);
        Assert.Contains("0.0.0.0 ads.custom.test", block);
        // duplicate custom domain does not add a second line
        Assert.Single(block.Split('\n'), l => l.Trim() == "0.0.0.0 doubleclick.net");
    }

    [Fact]
    public void MergeHostsContent_PreservesUserEntries_ReplacesAndRemovesTheFanziBlock()
    {
        const string original = "127.0.0.1 localhost\n# my own line\n10.0.0.5 nas.local\n";
        string on = BrowserGuardService.MergeHostsContent(original, enabled: true, new[] { "x.test" });
        Assert.Contains("127.0.0.1 localhost", on);
        Assert.Contains("# my own line", on);
        Assert.Contains("10.0.0.5 nas.local", on);
        Assert.Contains(BrowserGuardService.HostsBeginMarker, on);
        Assert.Contains("0.0.0.0 x.test", on);

        // Re-merging (e.g. after adding a domain) must not stack a second block.
        string on2 = BrowserGuardService.MergeHostsContent(on, enabled: true, new[] { "x.test", "y.test" });
        Assert.Equal(1, CountOccurrences(on2, BrowserGuardService.HostsBeginMarker));
        Assert.Contains("0.0.0.0 y.test", on2);

        string off = BrowserGuardService.MergeHostsContent(on2, enabled: false, null);
        Assert.DoesNotContain(BrowserGuardService.HostsBeginMarker, off);
        Assert.Contains("127.0.0.1 localhost", off);
        Assert.Contains("10.0.0.5 nas.local", off);
    }

    [Fact]
    public void ApplyHostsBlock_WritesCountsAndRemovesUsingAnOverridePath()
    {
        string temp = Path.Combine(Path.GetTempPath(), "fanzi-hosts-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(temp, "127.0.0.1 localhost\n");
            var on = BrowserGuardService.ApplyHostsBlock(true, new[] { "custom.block.test" }, hostsPathOverride: temp);
            Assert.True(on.Ok, on.Message);
            Assert.Equal(BrowserGuardService.DefaultBlockedDomains.Count + 1, BrowserGuardService.CountBlockedInHosts(temp));
            Assert.Contains("custom.block.test", File.ReadAllText(temp));

            var off = BrowserGuardService.ApplyHostsBlock(false, Array.Empty<string>(), hostsPathOverride: temp);
            Assert.True(off.Ok, off.Message);
            Assert.Equal(0, BrowserGuardService.CountBlockedInHosts(temp));
            Assert.DoesNotContain("custom.block.test", File.ReadAllText(temp));
            Assert.Contains("127.0.0.1 localhost", File.ReadAllText(temp));
        }
        finally { try { File.Delete(temp); } catch { } }
    }

    [Fact]
    public void BuildDnsArguments_UsesStaticPrimaryAndSecondary_OrDhcp()
    {
        var dhcp = BrowserGuardService.BuildDnsArguments("Wi-Fi", null, null);
        Assert.Single(dhcp);
        Assert.Contains("source=dhcp", dhcp[0]);

        var staticDns = BrowserGuardService.BuildDnsArguments("Ethernet", "1.1.1.1", "1.0.0.1");
        Assert.Equal(2, staticDns.Count);
        Assert.Contains("name=\"Ethernet\" source=static address=1.1.1.1", staticDns[0]);
        Assert.Contains("add dnsservers name=\"Ethernet\" address=1.0.0.1 index=2", staticDns[1]);
    }

    [Fact]
    public void ExtractExecutable_HandlesQuotedAndUnquotedCommands()
    {
        Assert.Equal(@"C:\Program Files\Google\Chrome\Application\chrome.exe",
            BrowserGuardService.ExtractExecutable("\"C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe\" --single-argument"));
        Assert.Equal(@"C:\Program Files\Mozilla Firefox\firefox.exe",
            BrowserGuardService.ExtractExecutable("C:\\Program Files\\Mozilla Firefox\\firefox.exe -osint -url %1"));
        Assert.Null(BrowserGuardService.ExtractExecutable(""));
    }

    [Fact]
    public void CookieGuard_BacksUpRestoresAndWipesAFakeProfile()
    {
        string root = Path.Combine(Path.GetTempPath(), "fanzi-browser-" + Guid.NewGuid().ToString("N"));
        string browserName = "FANZiTestBrowser13";
        try
        {
            string profileDir = Path.Combine(root, "Profile");
            Directory.CreateDirectory(Path.Combine(profileDir, "Network"));
            Directory.CreateDirectory(Path.Combine(profileDir, "Cache"));
            Directory.CreateDirectory(Path.Combine(profileDir, "Local Storage"));
            string cookies = Path.Combine(profileDir, "Network", "Cookies");
            string history = Path.Combine(profileDir, "History");
            File.WriteAllText(cookies, "COOKIE-DATA-V1");
            File.WriteAllText(history, "HISTORY-DATA");
            File.WriteAllText(Path.Combine(profileDir, "Cache", "c.bin"), new string('c', 2048));
            File.WriteAllText(Path.Combine(profileDir, "Local Storage", "lvl.dat"), new string('s', 512));

            var profile = new BrowserProfileInfo(browserName, "TestProfile", profileDir, true, false, cookies, history, profileDir);

            // sizes
            Assert.Equal(14, BrowserGuardService.FileSizeOrZero(cookies));
            Assert.True(BrowserGuardService.GetCacheBytes(profile) >= 2048);
            Assert.True(BrowserGuardService.GetSiteDataBytes(profile) >= 512);

            // Cookie Guard backup + export
            var backup = BrowserGuardService.BackupCookies(profile);
            Assert.True(backup.Ok, backup.Message);
            Assert.NotNull(backup.BackupPath);
            Assert.True(File.Exists(Path.Combine(backup.BackupPath!, "Cookies")));

            var export = BrowserGuardService.ExportCookies(profile);
            Assert.True(export.Ok, export.Message);
            Assert.True(File.Exists(Path.Combine(export.BackupPath!, "Cookies")));

            // guarded clear removes the live cookie file but keeps the backup
            var cleared = BrowserGuardService.ClearCookies(profile, cookieGuard: true);
            Assert.True(cleared.Ok, cleared.Message);
            Assert.False(File.Exists(cookies));

            // restore brings it back
            var restored = BrowserGuardService.RestoreLatestCookies(profile);
            Assert.True(restored.Ok, restored.Message);
            Assert.Equal("COOKIE-DATA-V1", File.ReadAllText(cookies));

            // caches / site data / history
            Assert.True(BrowserGuardService.ClearCaches(profile).Ok);
            Assert.False(Directory.Exists(Path.Combine(profileDir, "Cache")));
            Assert.True(BrowserGuardService.WipeSiteData(profile).Ok);
            Assert.False(Directory.Exists(Path.Combine(profileDir, "Local Storage")));
            Assert.True(BrowserGuardService.ClearHistory(profile).Ok);
            Assert.False(File.Exists(history));

            // wipe everything
            var wipe = BrowserGuardService.WipeEverything(profile, cookieGuard: true);
            Assert.True(wipe.Ok, wipe.Message);
            Assert.False(File.Exists(cookies));
            Assert.NotNull(wipe.BackupPath);

            // cleanup the export + guard folders created for the test browser
            string exportDir = Path.Combine(BrowserGuardService.ExportRoot);
            foreach (var d in Directory.GetDirectories(exportDir, $"cookies-{browserName}-*")) { try { Directory.Delete(d, true); } catch { } }
            foreach (var d in Directory.GetDirectories(BrowserGuardService.GuardRoot, $"{browserName}-*")) { try { Directory.Delete(d, true); } catch { } }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0, i = 0;
        while ((i = text.IndexOf(value, i, StringComparison.Ordinal)) >= 0) { count++; i += value.Length; }
        return count;
    }
}

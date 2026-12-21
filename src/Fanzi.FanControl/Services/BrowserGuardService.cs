using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Fanzi.FanControl.Services;

/// <summary>An installed desktop browser found in the registry / App Paths / known locations.</summary>
public sealed record InstalledBrowser(string Name, string ExePath, string? UserDataRoot, bool IsChromium, bool IsFirefox, bool IsDefault);

/// <summary>One browser profile with its cookie / history / cache locations.</summary>
public sealed record BrowserProfileInfo(
    string BrowserName, string ProfileName, string ProfilePath,
    bool IsChromium, bool IsFirefox,
    string CookiesPath, string HistoryPath, string? LocalCachePath)
{
    /// <summary>Stable key used for Cookie Guard backups.</summary>
    public string Key => $"{BrowserName}-{ProfileName}".Replace(' ', '-');
    public string DisplayLabel => $"{BrowserName} · {ProfileName}";
}

/// <summary>An extension installed in a browser profile (chromium unpacked folder or firefox xpi).</summary>
public sealed record BrowserExtensionInfo(string Name, string Version, string Id, string Path);

/// <summary>Outcome of a Browser/Network Care action.</summary>
public sealed record BrowserActionResult(bool Ok, string Message, string? BackupPath = null, long BytesFreed = 0);

/// <summary>
/// v13.0 Browser &amp; Network Care backend: detects installed browsers and profiles, exports / backs up /
/// clears cookies, history, caches and site data, audits extensions, manages the hosts-file ad &amp; tracker
/// blocker and switches DNS / resets the Windows network stack. Local only — nothing leaves this PC.
/// </summary>
public static class BrowserGuardService
{
    public const string HostsBeginMarker = "# FANZi AdBlocker BEGIN";
    public const string HostsEndMarker = "# FANZi AdBlocker END";

    /// <summary>Built-in ad / tracker / telemetry domains blocked by the hosts blocker (not CDNs or site assets).</summary>
    public static IReadOnlyList<string> DefaultBlockedDomains { get; } = new[]
    {
        "doubleclick.net", "googleadservices.com", "googlesyndication.com", "google-analytics.com",
        "googletagmanager.com", "googletagservices.com", "adservice.google.com", "pagead2.googlesyndication.com",
        "adnxs.com", "adsrvr.org", "rubiconproject.com", "pubmatic.com", "openx.net", "criteo.com", "criteo.net",
        "taboola.com", "outbrain.com", "scorecardresearch.com", "quantserve.com", "hotjar.com", "mixpanel.com",
        "segment.io", "amplitude.com", "branch.io", "appsflyer.com", "adjust.com", "adcolony.com", "applovin.com",
        "unityads.unity3d.com", "inmobi.com", "mopub.com", "smartadserver.com", "casalemedia.com", "contextweb.com",
        "teads.tv", "tribalfusion.com", "zedo.com", "adform.net", "flashtalking.com", "serving-sys.com",
        "mathtag.com", "demdex.net", "omtrdc.net", "everesttech.net", "krxd.net", "bluekai.com", "exelator.com",
        "bidswitch.net", "sharethrough.com", "3lift.com", "spotxchange.com", "springserve.com", "teads.com",
    };

    /// <summary>DNS presets shown in the Browser tab dropdown (label, primary, secondary; null = automatic/DHCP).</summary>
    public static readonly (string Label, string? Primary, string? Secondary)[] DnsPresets =
    {
        ("Automatic (DHCP / ISP)", null, null),
        ("Cloudflare — 1.1.1.1 / 1.0.0.1", "1.1.1.1", "1.0.0.1"),
        ("Google — 8.8.8.8 / 8.8.4.4", "8.8.8.8", "8.8.4.4"),
        ("Quad9 — 9.9.9.9 / 149.112.112.112", "9.9.9.9", "149.112.112.112"),
        ("AdGuard DNS — 94.140.14.14 / 94.140.15.15", "94.140.14.14", "94.140.15.15"),
        ("OpenDNS — 208.67.222.222 / 208.67.220.220", "208.67.222.222", "208.67.220.220"),
    };

    // ── URL helpers ───────────────────────────────────────────────────────────

    /// <summary>Turns "example.com" into "https://example.com", a search phrase into a DuckDuckGo query; rejects script/file schemes.</summary>
    public static string? NormalizeUrl(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        string s = input.Trim();
        if (s.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("vbscript:", StringComparison.OrdinalIgnoreCase))
            return null;
        if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return Uri.TryCreate(s, UriKind.Absolute, out _) ? s : null;
        bool looksLikeHost = !s.Contains(' ') && (s.Contains('.') || s.StartsWith("localhost", StringComparison.OrdinalIgnoreCase));
        if (looksLikeHost)
            return Uri.TryCreate("https://" + s, UriKind.Absolute, out var uri) ? uri.ToString() : null;
        return "https://duckduckgo.com/?q=" + Uri.EscapeDataString(s);
    }

    /// <summary>Normalises a domain typed by the user for the hosts ad blocker ("https://Ads.Example.com/x" → "ads.example.com").</summary>
    public static string? NormalizeDomain(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        string s = input.Trim().ToLowerInvariant();
        s = Regex.Replace(s, @"^[a-z]+://", "");
        int slash = s.IndexOf('/');
        if (slash >= 0) s = s[..slash];
        if (s.StartsWith("www.", StringComparison.Ordinal))
            s = s[4..];
        if (s.Length is < 3 or > 253 || !s.Contains('.') || s.Contains(' ') || !Regex.IsMatch(s, @"^[a-z0-9.-]+$"))
            return null;
        return s;
    }

    // ── Browser detection ─────────────────────────────────────────────────────

    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string RoamingAppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    /// <summary>All desktop browsers found on this PC, default browser first.</summary>
    public static IReadOnlyList<InstalledBrowser> GetInstalledBrowsers()
    {
        var found = new Dictionary<string, (string Name, string Exe)>(StringComparer.OrdinalIgnoreCase);
        if (OperatingSystem.IsWindows()) DiscoverRegistryBrowsers(found);

        void Fallback(string name, params string[] candidates)
        {
            foreach (var rel in candidates)
            {
                string expanded = Environment.ExpandEnvironmentVariables(rel);
                if (File.Exists(expanded) && !found.ContainsKey(expanded))
                {
                    found[expanded] = (name, expanded);
                    break;
                }
            }
        }
        Fallback("Microsoft Edge", @"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe", @"%ProgramFiles%\Microsoft\Edge\Application\msedge.exe");
        Fallback("Google Chrome", @"%ProgramFiles%\Google\Chrome\Application\chrome.exe", @"%ProgramFiles(x86)%\Google\Chrome\Application\chrome.exe", @"%LOCALAPPDATA%\Google\Chrome\Application\chrome.exe");
        Fallback("Mozilla Firefox", @"%ProgramFiles%\Mozilla Firefox\firefox.exe", @"%ProgramFiles(x86)%\Mozilla Firefox\firefox.exe");
        Fallback("Brave", @"%ProgramFiles%\BraveSoftware\Brave-Browser\Application\brave.exe", @"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\Application\brave.exe");
        Fallback("Vivaldi", @"%LOCALAPPDATA%\Vivaldi\Application\vivaldi.exe");
        Fallback("Opera", @"%LOCALAPPDATA%\Programs\Opera\opera.exe", @"%ProgramFiles%\Opera\opera.exe");

        string? defaultExe = GetDefaultBrowserExe();
        var list = found.Values.Select(v =>
        {
            string file = Path.GetFileName(v.Exe).ToLowerInvariant();
            bool firefox = file.Contains("firefox") || file.Contains("librewolf") || file.Contains("waterfox");
            bool chromium = file is "chrome.exe" or "msedge.exe" or "brave.exe" or "vivaldi.exe" or "opera.exe" or "chromium.exe" or "thorium.exe" || file.Contains("chrome");
            string? root = ResolveUserDataRoot(v.Name, v.Exe, chromium, firefox);
            bool isDefault = defaultExe is not null && string.Equals(Path.GetFullPath(defaultExe), Path.GetFullPath(v.Exe), StringComparison.OrdinalIgnoreCase);
            return new InstalledBrowser(v.Name, v.Exe, root, chromium, firefox, isDefault);
        })
        .OrderByDescending(b => b.IsDefault)
        .ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
        .ToList();
        return list;
    }

    [SupportedOSPlatform("windows")]
    private static void DiscoverRegistryBrowsers(Dictionary<string, (string Name, string Exe)> found)
    {
        void Scan(RegistryKey hive, string path)
        {
            try
            {
                using var clients = hive.OpenSubKey(path);
                if (clients is null) return;
                foreach (string sub in clients.GetSubKeyNames())
                {
                    try
                    {
                        using var client = clients.OpenSubKey(sub);
                        if (client is null) continue;
                        string name = client.GetValue(null) as string ?? sub;
                        using var cmdKey = client.OpenSubKey(@"shell\open\command");
                        string? command = cmdKey?.GetValue(null) as string;
                        string? exe = ExtractExecutable(command);
                        if (exe is not null && File.Exists(exe) && !found.ContainsKey(exe))
                            found[exe] = (FriendlyBrowserName(name, sub, exe), exe);
                    }
                    catch { }
                }
            }
            catch { }
        }
        Scan(Registry.LocalMachine, @"SOFTWARE\Clients\StartMenuInternet");
        Scan(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Clients\StartMenuInternet");
        Scan(Registry.CurrentUser, @"SOFTWARE\Clients\StartMenuInternet");
    }

    private static string FriendlyBrowserName(string raw, string keyName, string exe)
    {
        string id = (raw + " " + keyName + " " + Path.GetFileName(exe)).ToLowerInvariant();
        if (id.Contains("edge")) return "Microsoft Edge";
        if (id.Contains("chrome")) return "Google Chrome";
        if (id.Contains("firefox")) return "Mozilla Firefox";
        if (id.Contains("brave")) return "Brave";
        if (id.Contains("vivaldi")) return "Vivaldi";
        if (id.Contains("opera")) return "Opera";
        return string.IsNullOrWhiteSpace(raw) ? Path.GetFileNameWithoutExtension(exe) : raw;
    }

    internal static string? ExtractExecutable(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        string c = command.Trim();
        if (c.StartsWith('"'))
        {
            int end = c.IndexOf('"', 1);
            return end > 1 ? Environment.ExpandEnvironmentVariables(c[1..end]) : null;
        }
        int idx = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return idx > 0 ? Environment.ExpandEnvironmentVariables(c[..(idx + 4)].Trim()) : null;
    }

    /// <summary>Resolves the executable of the current Windows default web browser (null when unknown).</summary>
    public static string? GetDefaultBrowserExe()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var choice = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\http\UserChoice");
            string? progId = choice?.GetValue("ProgId") as string;
            if (string.IsNullOrWhiteSpace(progId)) return null;
            using var cmd = Registry.ClassesRoot.OpenSubKey($@"{progId}\shell\open\command");
            return ExtractExecutable(cmd?.GetValue(null) as string);
        }
        catch { return null; }
    }

    /// <summary>Display-friendly label of the Windows default HTTP handler (ProgId), e.g. "MSEdgeHTM".</summary>
    public static string GetDefaultBrowserLabel()
    {
        if (!OperatingSystem.IsWindows()) return "Default browser";
        try
        {
            using var choice = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\http\UserChoice");
            string? progId = choice?.GetValue("ProgId") as string ?? "";
            if (progId.Contains("Edge", StringComparison.OrdinalIgnoreCase)) return "Microsoft Edge";
            if (progId.Contains("Chrome", StringComparison.OrdinalIgnoreCase)) return "Google Chrome";
            if (progId.Contains("Firefox", StringComparison.OrdinalIgnoreCase)) return "Mozilla Firefox";
            if (progId.Contains("Brave", StringComparison.OrdinalIgnoreCase)) return "Brave";
            if (progId.Contains("Vivaldi", StringComparison.OrdinalIgnoreCase)) return "Vivaldi";
            if (progId.Contains("Opera", StringComparison.OrdinalIgnoreCase)) return "Opera";
            return string.IsNullOrWhiteSpace(progId) ? "Default browser" : progId;
        }
        catch { return "Default browser"; }
    }

    internal static string? ResolveUserDataRoot(string name, string exe, bool chromium, bool firefox)
    {
        if (firefox)
        {
            string ff = Path.Combine(RoamingAppData, "Mozilla", "Firefox");
            return Directory.Exists(Path.Combine(ff, "Profiles")) ? ff : null;
        }
        if (!chromium) return null;
        string file = Path.GetFileName(exe).ToLowerInvariant();
        string? candidate = file switch
        {
            "msedge.exe" => Path.Combine(LocalAppData, "Microsoft", "Edge", "User Data"),
            "chrome.exe" => Path.Combine(LocalAppData, "Google", "Chrome", "User Data"),
            "brave.exe" => Path.Combine(LocalAppData, "BraveSoftware", "Brave-Browser", "User Data"),
            "vivaldi.exe" => Path.Combine(LocalAppData, "Vivaldi", "User Data"),
            "opera.exe" => Path.Combine(RoamingAppData, "Opera Software", "Opera Stable"),
            _ => null,
        };
        if (candidate is not null && Directory.Exists(candidate)) return candidate;
        // Unknown chromium flavour: look for a sibling "User Data" folder next to the version directory.
        try
        {
            var appDir = new DirectoryInfo(Path.GetDirectoryName(exe)!);
            string? userData = appDir?.Parent?.FullName is { } p ? Path.Combine(p, "User Data") : null;
            if (userData is not null && Directory.Exists(userData)) return userData;
        }
        catch { }
        return null;
    }

    /// <summary>All profiles (Default, Profile 1…) for a browser.</summary>
    public static IReadOnlyList<BrowserProfileInfo> GetProfiles(InstalledBrowser browser)
    {
        var profiles = new List<BrowserProfileInfo>();
        if (browser.IsFirefox)
        {
            string profilesDir = Path.Combine(browser.UserDataRoot ?? Path.Combine(RoamingAppData, "Mozilla", "Firefox"), "Profiles");
            if (Directory.Exists(profilesDir))
            {
                foreach (var dir in Directory.GetDirectories(profilesDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    string localCache = Path.Combine(LocalAppData, "Mozilla", "Firefox", "Profiles", Path.GetFileName(dir), "cache2");
                    profiles.Add(new BrowserProfileInfo(browser.Name, Path.GetFileName(dir), dir, false, true,
                        Path.Combine(dir, "cookies.sqlite"), Path.Combine(dir, "places.sqlite"),
                        Directory.Exists(localCache) ? localCache : null));
                }
            }
            return profiles;
        }

        if (browser.UserDataRoot is null || !Directory.Exists(browser.UserDataRoot)) return profiles;
        // Opera and some flavours keep the profile directly in the root (no Default sub-folder).
        if (File.Exists(Path.Combine(browser.UserDataRoot, "Preferences")) || Directory.Exists(Path.Combine(browser.UserDataRoot, "Network")))
        {
            string root = browser.UserDataRoot;
            profiles.Add(MakeChromiumProfile(browser.Name, "Default", root));
            return profiles;
        }
        foreach (var dir in Directory.GetDirectories(browser.UserDataRoot))
        {
            string name = Path.GetFileName(dir);
            if (!File.Exists(Path.Combine(dir, "Preferences")) && !name.Equals("Default", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase))
                continue;
            profiles.Add(MakeChromiumProfile(browser.Name, name, dir));
        }
        // Default first, then Profile 1, 2…
        return profiles.OrderBy(p => p.ProfileName.Equals("Default", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                       .ThenBy(p => p.ProfileName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static BrowserProfileInfo MakeChromiumProfile(string browser, string profile, string dir) =>
        new(browser, profile, dir, true, false,
            Path.Combine(dir, "Network", "Cookies"), Path.Combine(dir, "History"), dir);

    // ── Audit & helpers ───────────────────────────────────────────────────────

    public static long FileSizeOrZero(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : 0; } catch { return 0; }
    }

    public static long DirectorySize(string? dir)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return 0;
        long sum = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { sum += new FileInfo(f).Length; } catch { }
            }
        }
        catch { }
        return sum;
    }

    public static long GetCacheBytes(BrowserProfileInfo p)
    {
        if (p.IsFirefox)
            return DirectorySize(p.LocalCachePath) + DirectorySize(Path.Combine(p.ProfilePath, "startupCache"));
        long sum = 0;
        foreach (var sub in ChromiumCacheFolders) sum += DirectorySize(Path.Combine(p.ProfilePath, sub));
        return sum;
    }

    public static long GetSiteDataBytes(BrowserProfileInfo p)
    {
        long sum = 0;
        foreach (var sub in p.IsFirefox ? FirefoxSiteDataFolders : ChromiumSiteDataFolders)
            sum += DirectorySize(Path.Combine(p.ProfilePath, sub));
        return sum;
    }

    private static readonly string[] ChromiumCacheFolders =
    {
        "Cache", "Code Cache", "GPUCache", "GrShaderCache", "ShaderCache", "DawnCache", "DawnGraphiteCache",
        "DawnWebGPUCache", "Media Cache", @"Service Worker\CacheStorage",
    };

    private static readonly string[] ChromiumSiteDataFolders =
    {
        "Local Storage", "Session Storage", "IndexedDB", "WebStorage", "Databases", "File System",
        "Service Worker", "Shared Dictionary", "Shared Storage", "blob_storage", "Media Cache",
    };

    private static readonly string[] FirefoxSiteDataFolders =
    {
        "storage", "sessionstore-backups", "startupCache", "thumbnails", "safebrowsing", "crashes",
    };

    /// <summary>Lists installed extensions for a profile (reads manifest.json names where readable).</summary>
    public static IReadOnlyList<BrowserExtensionInfo> GetExtensions(BrowserProfileInfo profile)
    {
        var list = new List<BrowserExtensionInfo>();
        try
        {
            if (profile.IsFirefox)
            {
                string extDir = Path.Combine(profile.ProfilePath, "extensions");
                if (!Directory.Exists(extDir)) return list;
                foreach (var entry in Directory.EnumerateFileSystemEntries(extDir))
                {
                    string name = Path.GetFileNameWithoutExtension(entry);
                    if (name.StartsWith("{") || name.Contains('@'))
                        list.Add(new BrowserExtensionInfo(name, "", name, entry));
                }
                return list;
            }
            string root = Path.Combine(profile.ProfilePath, "Extensions");
            if (!Directory.Exists(root)) return list;
            foreach (var extDir in Directory.GetDirectories(root))
            {
                string id = Path.GetFileName(extDir);
                string? versionDir = Directory.GetDirectories(extDir).OrderByDescending(d => d).FirstOrDefault();
                if (versionDir is null) continue;
                string manifest = Path.Combine(versionDir, "manifest.json");
                string extName = id;
                string version = Path.GetFileName(versionDir);
                try
                {
                    if (File.Exists(manifest))
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
                        if (doc.RootElement.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                            extName = n.GetString() ?? id;
                        if (doc.RootElement.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String)
                            version = v.GetString() ?? version;
                    }
                }
                catch { }
                if (extName.StartsWith("__MSG_", StringComparison.Ordinal)) extName = id;
                list.Add(new BrowserExtensionInfo(extName, version, id, versionDir));
            }
        }
        catch { }
        return list.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ── Cookie Guard / export / wipe ──────────────────────────────────────────

    public static string ExportRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FANZi", "BrowserExport");
    public static string GuardRoot => Path.Combine(RoamingAppData, "FANZi", "browser-guard", "backups");

    private static string[] CookieSidecars(string cookiesPath)
    {
        var files = new List<string> { cookiesPath };
        foreach (var suffix in new[] { "-journal", "-wal", "-shm" })
            if (File.Exists(cookiesPath + suffix)) files.Add(cookiesPath + suffix);
        return files.ToArray();
    }

    private static bool CopyShared(string source, string dest)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            using var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None);
            src.CopyTo(dst);
            return true;
        }
        catch { return false; }
    }

    private static string[] CopyCookiesTo(BrowserProfileInfo profile, string destDir)
    {
        var copied = new List<string>();
        foreach (var src in CookieSidecars(profile.CookiesPath))
        {
            string dest = Path.Combine(destDir, Path.GetFileName(src));
            if (CopyShared(src, dest)) copied.Add(dest);
        }
        return copied.ToArray();
    }

    /// <summary>Copies the selected profile's cookie store (and its journal/WAL files) to Documents\FANZi\BrowserExport.</summary>
    public static BrowserActionResult ExportCookies(BrowserProfileInfo profile)
    {
        if (!File.Exists(profile.CookiesPath))
            return new BrowserActionResult(false, $"No cookie file found for {profile.DisplayLabel} — open {profile.BrowserName} once, then refresh.");
        string dest = Path.Combine(ExportRoot, $"cookies-{Sanitize(profile.Key)}-{DateTime.Now:yyyyMMdd-HHmmss}");
        var copied = CopyCookiesTo(profile, dest);
        if (copied.Length == 0)
            return new BrowserActionResult(false, $"Could not read the cookie file — close {profile.BrowserName} and try again.");
        long bytes = copied.Sum(p => FileSizeOrZero(p));
        return new BrowserActionResult(true, $"Exported {copied.Length} cookie file(s) ({Kb(bytes)}) to {dest}", dest, bytes);
    }

    /// <summary>Cookie Guard: stores a timestamped backup of this profile's cookies before they are wiped.</summary>
    public static BrowserActionResult BackupCookies(BrowserProfileInfo profile)
    {
        if (!File.Exists(profile.CookiesPath))
            return new BrowserActionResult(false, $"Nothing to back up — no cookie file for {profile.DisplayLabel}.");
        string dest = Path.Combine(GuardRoot, $"{Sanitize(profile.Key)}-{DateTime.Now:yyyyMMdd-HHmmss}");
        var copied = CopyCookiesTo(profile, dest);
        if (copied.Length == 0)
            return new BrowserActionResult(false, $"Cookie Guard could not read the cookie file — close {profile.BrowserName} and try again.");
        try
        {
            File.WriteAllText(Path.Combine(dest, "guard-manifest.txt"),
                $"FANZi Cookie Guard backup\nBrowser: {profile.BrowserName}\nProfile: {profile.ProfileName}\nSource: {profile.CookiesPath}\nSaved: {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n");
        }
        catch { }
        return new BrowserActionResult(true, $"Cookie Guard backed up {copied.Length} file(s) to {dest}", dest, copied.Sum(p => FileSizeOrZero(p)));
    }

    /// <summary>Finds the newest Cookie Guard backup folder for a profile (null when none).</summary>
    public static string? FindLatestBackup(BrowserProfileInfo profile)
    {
        try
        {
            if (!Directory.Exists(GuardRoot)) return null;
            string prefix = Sanitize(profile.Key) + "-";
            return Directory.GetDirectories(GuardRoot, prefix + "*")
                .OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal)
                .FirstOrDefault();
        }
        catch { return null; }
    }

    /// <summary>Restores the newest Cookie Guard backup into the profile (close the browser first).</summary>
    public static BrowserActionResult RestoreLatestCookies(BrowserProfileInfo profile)
    {
        string? latest = FindLatestBackup(profile);
        if (latest is null) return new BrowserActionResult(false, $"No Cookie Guard backup found for {profile.DisplayLabel}.");
        int restored = 0;
        foreach (var file in Directory.GetFiles(latest))
        {
            string name = Path.GetFileName(file);
            if (name.Equals("guard-manifest.txt", StringComparison.OrdinalIgnoreCase)) continue;
            if (CopyShared(file, profile.CookiesPath[..^Path.GetFileName(profile.CookiesPath).Length] + name)) restored++;
        }
        return restored > 0
            ? new BrowserActionResult(true, $"Restored {restored} cookie file(s) from {latest}. Restart {profile.BrowserName}.", latest)
            : new BrowserActionResult(false, $"Restore failed — close {profile.BrowserName} completely and try again.", latest);
    }

    private static int TryDeleteFiles(IEnumerable<string> files)
    {
        int n = 0;
        foreach (var f in files)
        {
            try { if (File.Exists(f)) { File.Delete(f); n++; } } catch { }
        }
        return n;
    }

    /// <summary>Deletes the profile's cookies (Cookie Guard backup first when enabled).</summary>
    public static BrowserActionResult ClearCookies(BrowserProfileInfo profile, bool cookieGuard)
    {
        string? backup = null;
        if (cookieGuard && File.Exists(profile.CookiesPath))
        {
            var b = BackupCookies(profile);
            backup = b.BackupPath;
            if (!b.Ok) return b;
        }
        var files = CookieSidecars(profile.CookiesPath).ToList();
        if (profile.IsFirefox)
        {
            string dir = profile.ProfilePath;
            files.AddRange(new[] { "cookies.sqlite-wal", "cookies.sqlite-shm", "cookies.sqlite-journal" }.Select(n => Path.Combine(dir, n)).Where(File.Exists));
        }
        int deleted = TryDeleteFiles(files);
        if (deleted == 0)
            return new BrowserActionResult(false, $"No cookies were cleared — close {profile.BrowserName} completely (check the tray) and try again.", backup);
        return new BrowserActionResult(true,
            $"Cleared cookies for {profile.DisplayLabel}{(backup is not null ? " — Cookie Guard backup saved" : "")}. Restart {profile.BrowserName}.", backup);
    }

    /// <summary>Clears the profile's browsing history files.</summary>
    public static BrowserActionResult ClearHistory(BrowserProfileInfo profile)
    {
        var files = profile.IsFirefox
            ? new[] { "places.sqlite", "places.sqlite-wal", "places.sqlite-shm", "formhistory.sqlite", "downloads.sqlite", "sessionstore.jsonlz4" }
                .Select(n => Path.Combine(profile.ProfilePath, n))
            : new[] { "History", "History-journal", "Top Sites", "Top Sites-journal", "Visited Links", "Shortcuts", "Shortcuts-journal", "Network Action Predictor" }
                .Select(n => Path.Combine(profile.ProfilePath, n));
        int deleted = TryDeleteFiles(files.Where(File.Exists));
        return deleted > 0
            ? new BrowserActionResult(true, $"Cleared browsing history for {profile.DisplayLabel}. Restart {profile.BrowserName}.")
            : new BrowserActionResult(false, $"No history files could be cleared — close {profile.BrowserName} completely and try again.");
    }

    /// <summary>Deletes browser-level caches (disk/GPU/shader/service-worker caches). Returns bytes freed.</summary>
    public static BrowserActionResult ClearCaches(BrowserProfileInfo profile)
    {
        long before = GetCacheBytes(profile);
        var dirs = profile.IsFirefox
            ? new[] { profile.LocalCachePath, Path.Combine(profile.ProfilePath, "startupCache"), Path.Combine(profile.ProfilePath, "cache2") }
            : ChromiumCacheFolders.Select(f => Path.Combine(profile.ProfilePath, f)).ToArray();
        int removed = 0;
        foreach (var dir in dirs)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
            try { Directory.Delete(dir, recursive: true); removed++; } catch { }
        }
        long after = GetCacheBytes(profile);
        long freed = Math.Max(0, before - after);
        return removed > 0
            ? new BrowserActionResult(true, $"Cleared browser caches for {profile.DisplayLabel} — freed {Kb(freed)}. Restart {profile.BrowserName}.", null, freed)
            : new BrowserActionResult(false, $"No cache folders could be cleared — close {profile.BrowserName} completely and try again.");
    }

    /// <summary>Wipes site data: local/session storage, IndexedDB, service workers, databases, file system storage.</summary>
    public static BrowserActionResult WipeSiteData(BrowserProfileInfo profile)
    {
        long before = GetSiteDataBytes(profile);
        var folders = profile.IsFirefox ? FirefoxSiteDataFolders : ChromiumSiteDataFolders;
        int removed = 0;
        foreach (var sub in folders)
        {
            string dir = Path.Combine(profile.ProfilePath, sub);
            if (!Directory.Exists(dir)) continue;
            try { Directory.Delete(dir, recursive: true); removed++; } catch { }
        }
        long after = GetSiteDataBytes(profile);
        long freed = Math.Max(0, before - after);
        return removed > 0
            ? new BrowserActionResult(true, $"Wiped site data for {profile.DisplayLabel} — freed {Kb(freed)} (cookies stay unless cleared). Restart {profile.BrowserName}.", null, freed)
            : new BrowserActionResult(false, $"No site-data folders could be wiped — close {profile.BrowserName} completely and try again.");
    }

    /// <summary>One-click repair: Cookie Guard backup, cookies + history + caches + site data (without touching passwords/bookmarks).</summary>
    public static BrowserActionResult WipeEverything(BrowserProfileInfo profile, bool cookieGuard)
    {
        var notes = new List<string>();
        string? backup = null;
        if (cookieGuard && File.Exists(profile.CookiesPath))
        {
            var b = BackupCookies(profile);
            if (b.Ok) { backup = b.BackupPath; notes.Add("cookies backed up"); }
            else notes.Add("cookie backup failed");
        }
        long freed = 0;
        var cache = ClearCaches(profile); if (cache.Ok) freed += cache.BytesFreed; notes.Add(cache.Ok ? $"cache freed {Kb(cache.BytesFreed)}" : "cache locked");
        var site = WipeSiteData(profile); if (site.Ok) freed += site.BytesFreed; notes.Add(site.Ok ? $"site data freed {Kb(site.BytesFreed)}" : "site data locked");
        var cookies = ClearCookies(profile, cookieGuard: false); notes.Add(cookies.Ok ? "cookies cleared" : "cookies locked");
        var history = ClearHistory(profile); notes.Add(history.Ok ? "history cleared" : "history locked");
        bool anyOk = cache.Ok || site.Ok || cookies.Ok || history.Ok;
        return new BrowserActionResult(anyOk,
            (anyOk ? $"Wiped browser data for {profile.DisplayLabel}: " : $"Could not wipe {profile.DisplayLabel} — close {profile.BrowserName} completely: ") + string.Join(", ", notes) + ".",
            backup, freed);
    }


    /// <summary>v15: all Cookie Guard backup folders for a profile, newest first.</summary>
    public static IReadOnlyList<string> ListBackups(BrowserProfileInfo profile)
    {
        try
        {
            if (!Directory.Exists(GuardRoot)) return Array.Empty<string>();
            return Directory.GetDirectories(GuardRoot, Sanitize(profile.Key) + "-*")
                .OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal).ToList();
        }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>v15: human-readable cookie diff — live cookie store vs the latest Cookie Guard backup and the export count.</summary>
    public static string CookieDiff(BrowserProfileInfo profile)
    {
        long live = FileSizeOrZero(profile.CookiesPath);
        var backups = ListBackups(profile);
        string latest = backups.Count > 0 ? backups[0] : "";
        long backupSize = latest.Length > 0 ? FileSizeOrZero(Path.Combine(latest, Path.GetFileName(profile.CookiesPath))) : 0;
        int exports = 0;
        try { if (Directory.Exists(ExportRoot)) exports = Directory.GetDirectories(ExportRoot, $"cookies-{Sanitize(profile.Key)}-*").Length; } catch { }
        if (live == 0 && backupSize == 0) return "Cookie diff: no live cookies and no Cookie Guard backup found.";
        string delta = backupSize == 0 ? "no backup to compare" : live > backupSize ? $"+{Kb(live - backupSize)} since backup" : live < backupSize ? $"-{Kb(backupSize - live)} since backup" : "identical to backup";
        return $"Cookie diff — live: {(live > 0 ? Kb(live) : "none")} · latest backup{(latest.Length > 0 ? " (" + Path.GetFileName(latest) + ")" : "")}: {(backupSize > 0 ? Kb(backupSize) : "none")} · {delta} · {backups.Count} backup(s), {exports} export(s).";
    }
    private static string Kb(long bytes) => bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:F1} MB" : $"{bytes / 1024.0:F1} KB";
    private static string Sanitize(string s) => Regex.Replace(s, @"[^A-Za-z0-9._-]+", "-");

    // ── Hosts-file ad & tracker blocker ───────────────────────────────────────

    /// <summary>The hosts block for the built-in + custom domains, wrapped in FANZi markers (pure; unit-tested).</summary>
    public static string BuildHostsBlock(IEnumerable<string>? customDomains)
    {
        var domains = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in DefaultBlockedDomains.Concat(customDomains ?? Enumerable.Empty<string>()))
        {
            string? n = NormalizeDomain(d);
            if (n is not null && seen.Add(n)) domains.Add(n);
        }
        var sb = new StringBuilder();
        sb.Append(HostsBeginMarker).AppendLine(" (managed by FANZi Browser & Network Care — do not edit inside these markers)");
        foreach (var d in domains) sb.Append("0.0.0.0 ").Append(d).AppendLine();
        sb.Append(HostsEndMarker);
        return sb.ToString();
    }

    public static string HostsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");

    /// <summary>Removes any previous FANZi block from the hosts text and (when enabled) appends the fresh block.</summary>
    public static string MergeHostsContent(string existingHosts, bool enabled, IEnumerable<string>? customDomains)
    {
        var sb = new StringBuilder();
        bool inside = false;
        foreach (var line in (existingHosts ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            if (line.StartsWith(HostsBeginMarker, StringComparison.Ordinal)) { inside = true; continue; }
            if (line.StartsWith(HostsEndMarker, StringComparison.Ordinal)) { inside = false; continue; }
            if (!inside) sb.AppendLine(line);
        }
        string clean = sb.ToString().TrimEnd();
        if (!enabled) return clean.Length > 0 ? clean + "\n" : "";
        return (clean.Length > 0 ? clean + "\n\n" : "") + BuildHostsBlock(customDomains) + "\n";
    }

    public static int CountBlockedInHosts(string hostsPath)
    {
        try
        {
            if (!File.Exists(hostsPath)) return 0;
            bool inside = false; int n = 0;
            foreach (var line in File.ReadAllLines(hostsPath))
            {
                if (line.StartsWith(HostsBeginMarker, StringComparison.Ordinal)) { inside = true; continue; }
                if (line.StartsWith(HostsEndMarker, StringComparison.Ordinal)) { inside = false; continue; }
                if (inside && line.StartsWith("0.0.0.0 ", StringComparison.Ordinal)) n++;
            }
            return n;
        }
        catch { return 0; }
    }

    /// <summary>Writes the hosts file with the FANZi block on or off. Requires administrator; returns the blocked count.</summary>
    public static BrowserActionResult ApplyHostsBlock(bool enabled, IEnumerable<string>? customDomains, string? hostsPathOverride = null)
    {
        string path = hostsPathOverride ?? HostsPath;
        try
        {
            string existing = File.Exists(path) ? File.ReadAllText(path) : "";
            string merged = MergeHostsContent(existing, enabled, customDomains);
            if (hostsPathOverride is null && !OperatingSystem.IsWindows())
                return new BrowserActionResult(false, "The hosts ad blocker is Windows-only.");
            // The hosts file may carry the read-only attribute.
            if (File.Exists(path))
            {
                var attrs = File.GetAttributes(path);
                if (attrs.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
            }
            File.WriteAllText(path, merged, new UTF8Encoding(false));
            int count = enabled ? CountBlockedInHosts(path) : 0;
            return new BrowserActionResult(true, enabled
                ? $"Ad & tracker blocker ON — {count} domain(s) blocked system-wide via the hosts file (flush DNS or restart the browser)."
                : "Ad & tracker blocker OFF — FANZi's hosts entries were removed.");
        }
        catch (UnauthorizedAccessException)
        {
            return new BrowserActionResult(false, "Access denied to the hosts file — run FANZi as Administrator to apply the ad blocker.");
        }
        catch (Exception ex)
        {
            return new BrowserActionResult(false, $"Could not update the hosts file: {ex.Message}");
        }
    }

    // ── Network repair / DNS ──────────────────────────────────────────────────

    /// <summary>Pure: builds the netsh arguments for a static DNS preset (or DHCP when primary is null).</summary>
    public static IReadOnlyList<string> BuildDnsArguments(string interfaceName, string? primary, string? secondary)
    {
        var args = new List<string>();
        string quoted = "\"" + interfaceName.Replace("\"", "") + "\"";
        if (string.IsNullOrWhiteSpace(primary))
        {
            args.Add($"interface ipv4 set dnsservers name={quoted} source=dhcp");
            return args;
        }
        args.Add($"interface ipv4 set dnsservers name={quoted} source=static address={primary.Trim()} register=primary validate=no");
        if (!string.IsNullOrWhiteSpace(secondary))
            args.Add($"interface ipv4 add dnsservers name={quoted} address={secondary.Trim()} index=2 validate=no");
        return args;
    }

    /// <summary>Name of the active network adapter (prefers an interface with a default gateway and DNS).</summary>
    public static string? GetActiveInterfaceName()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                            n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.Ppp)
                .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Count > 0)
                .ThenByDescending(n => n.Speed)
                .Select(n => n.Name)
                .FirstOrDefault();
        }
        catch { return null; }
    }

    public static (bool Ok, string Output) RunProcess(string fileName, string arguments, int timeoutMs = 20000)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var proc = Process.Start(psi);
            if (proc is null) return (false, "Could not start " + fileName);
            string output = proc.StandardOutput.ReadToEnd() + proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(timeoutMs)) { try { proc.Kill(true); } catch { } return (false, "Timed out"); }
            return (proc.ExitCode == 0, output.Trim());
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    /// <summary>Applies a DNS preset (or DHCP when primary is null) to the active adapter.</summary>
    public static BrowserActionResult SetDns(string label, string? primary, string? secondary)
    {
        if (!OperatingSystem.IsWindows()) return new BrowserActionResult(false, "DNS switching is Windows-only.");
        string? iface = GetActiveInterfaceName();
        if (iface is null) return new BrowserActionResult(false, "No active network adapter was found.");
        var outputs = new List<string>();
        foreach (var args in BuildDnsArguments(iface, primary, secondary))
        {
            var r = RunProcess("netsh", args);
            if (!r.Ok) return new BrowserActionResult(false, $"DNS change failed on '{iface}': {r.Output}");
            if (r.Output.Length > 0) outputs.Add(r.Output);
        }
        return new BrowserActionResult(true, primary is null
            ? $"DNS on '{iface}' is back to Automatic (DHCP / ISP)."
            : $"DNS on '{iface}' set to {label}.");
    }

    public static BrowserActionResult FlushDns()
    {
        if (!OperatingSystem.IsWindows()) return new BrowserActionResult(false, "Flush DNS is Windows-only.");
        var r = RunProcess("ipconfig", "/flushdns");
        return new BrowserActionResult(r.Ok, r.Ok ? "DNS cache flushed (browser sockets will resolve fresh addresses)." : $"Flush DNS failed: {r.Output}");
    }

    public static BrowserActionResult RenewIp()
    {
        if (!OperatingSystem.IsWindows()) return new BrowserActionResult(false, "IP renew is Windows-only.");
        var r = RunProcess("ipconfig", "/renew", 60000);
        return new BrowserActionResult(r.Ok, r.Ok ? "DHCP lease renewed." : $"Renew failed: {r.Output}");
    }

    /// <summary>Resets Winsock, TCP/IP, the WinHTTP proxy and flushes DNS — the standard fix for slow loads / weird page glitches.</summary>
    public static BrowserActionResult ResetNetworkStack()
    {
        if (!OperatingSystem.IsWindows()) return new BrowserActionResult(false, "Network stack reset is Windows-only.");
        var results = new List<string>();
        bool allOk = true;
        foreach (var (file, args, label) in new[]
                 {
                     ("netsh", "winsock reset", "Winsock"),
                     ("netsh", "int ip reset", "TCP/IP"),
                     ("netsh", "winhttp reset proxy", "WinHTTP proxy"),
                     ("ipconfig", "/flushdns", "DNS cache"),
                 })
        {
            var r = RunProcess(file, args, 30000);
            results.Add($"{label}: {(r.Ok ? "ok" : "failed")}");
            allOk &= r.Ok;
        }
        return new BrowserActionResult(allOk, (allOk ? "Network stack reset complete — restart Windows to finish." : "Network reset partly failed — run as Administrator and restart Windows.")
            + " (" + string.Join(", ", results) + ")");
    }

    public static void OpenWith(string exePath, string url)
    {
        try { Process.Start(new ProcessStartInfo(exePath) { ArgumentList = { url }, UseShellExecute = true }); }
        catch (Exception ex) { AppLog.Warn($"Could not launch browser '{exePath}'", ex); }
    }

    public static void OpenFolder(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return;
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) { AppLog.Warn($"Could not open folder '{path}'", ex); }
    }
}

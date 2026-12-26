using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services.Tools;

public sealed record CacheScanProgress(int Percent, string Status);

/// <summary>v15.1.0: one scanned cache / encrypted store on disk, with origin, format, encryption, criticality and danger.</summary>
public sealed record CacheLocationScan(
    string Id,
    string Name,
    string Category,
    string PathDisplay,
    IReadOnlyList<string> Paths,
    long SizeBytes,
    int FileCount,
    DateTime? LastWriteLocal,
    string Criticality,
    string Danger,
    string WhatItIs,
    string HowItsMade,
    string Encryption,
    string WhereFrom,
    IReadOnlyList<string> TopExtensions,
    IReadOnlyList<string> OwnerProcessNames,
    string Notes);

public sealed record CacheScanResult(
    DateTime ScannedLocal,
    TimeSpan Duration,
    IReadOnlyList<CacheLocationScan> Entries,
    long TotalBytes,
    int TotalFiles);

/// <summary>v15.1.0: one active TCP connection snapshot (from netstat -ano) used for "where it's sending" and the change log.</summary>
public sealed record ActiveTcpConnection(
    int Pid,
    string ProcessName,
    string Local,
    string Remote,
    int RemotePort,
    string State,
    bool IsLoopback,
    bool IsListening)
{
    public string Key => $"{Pid}|{ProcessName}|{Remote}";
    public string Service => NetworkUsageTracker.PortServiceName(RemotePort);
}

/// <summary>v15.1.0: one network connection change (opened / closed) with an inferred "why" and danger rating.</summary>
public sealed record NetworkChangeEvent(
    DateTime TimeLocal,
    string Change,
    string ProcessName,
    int Pid,
    string Remote,
    string Service,
    string Protocol,
    string Why,
    string Danger,
    string Detail)
{
    /// <summary>v15.4.0: where the endpoint leads - This PC (loopback) / Private LAN / Country · City · ISP (best-effort geo lookup, safe to be blank).</summary>
    public string Location { get; init; } = "";

    /// <summary>v15.4.0: hashed machine id (MachineId.Value) so captures are attributable to a machine without exposing the OS id.</summary>
    public string MachineId { get; init; } = "";

    // ── v15.4.0 "TRACK THE TRACKER" (pins the endpoint back past a VPN: the real hosting company is shown) ──
    /// <summary>Owning organisation / hosting company (ipwho.is connection.org) - e.g. the VPN provider's datacenter.</summary>
    public string Org { get; init; } = "";
    /// <summary>AS number (e.g. AS13335).</summary>
    public string Asn { get; init; } = "";
    /// <summary>Reverse DNS hostname (PTR) of the endpoint.</summary>
    public string ReverseDns { get; init; } = "";
    /// <summary>Plain-English origin: VPN exit node / Tor exit node / Datacenter / Proxy / Country · City · Org.</summary>
    public string Origin { get; init; } = "";
    public bool IsVpn { get; init; }
    public bool IsTor { get; init; }
    public bool IsHosting { get; init; }
}

/// <summary>
/// v15.1.0: Cache X-Ray backend. Knows the common cache locations on Windows (browsers, Windows system caches, GPU shader
/// caches, AI model caches, developer package caches, app caches, encrypted cookie stores), measures each one on disk
/// (size, file count, last write, top file types, EFS-encrypted files), and reports what it is, where its data comes
/// from, how it is made, how it is protected (encryption), and how critical / dangerous it is. It also parses active
/// TCP connections so the UI can show where a cache owner is sending data and log connection changes with a plain
/// "why" and danger rating. Read-only: this service never clears or deletes anything.
/// </summary>
public sealed class CacheInspectorService
{
    // ── Name / label helpers ────────────────────────────────────────────────

    public static string FormatBytes(long bytes)
    {
        double v = Math.Max(0, bytes);
        if (v < 1024) return v.ToString("F0", CultureInfo.InvariantCulture) + " B";
        if (v < 1024 * 1024) return (v / 1024).ToString("F1", CultureInfo.InvariantCulture) + " KB";
        if (v < 1024L * 1024 * 1024) return (v / 1024 / 1024).ToString("F1", CultureInfo.InvariantCulture) + " MB";
        return (v / 1024 / 1024 / 1024).ToString("F2", CultureInfo.InvariantCulture) + " GB";
    }

    internal static int CriticalityRank(string? criticality) => (criticality ?? "").ToLowerInvariant() switch
    {
        "critical" => 4,
        "high" => 3,
        "medium" => 2,
        _ => 1,
    };

    // ── Scan ────────────────────────────────────────────────────────────────

    /// <summary>v15.4.0: which kind of locations a scan measures - Everything (Cache X-Ray), Models only (AI/ML model tab), or Caches only (no AI models).</summary>
    public enum CacheScanKind { All, ModelsOnly, CachesOnly }

    public static Task<CacheScanResult> ScanAsync(IProgress<CacheScanProgress>? progress = null, CancellationToken ct = default)
        => ScanAsync(CacheScanKind.All, progress, ct);

    public static Task<CacheScanResult> ScanAsync(CacheScanKind kind, IProgress<CacheScanProgress>? progress = null, CancellationToken ct = default)
        => Task.Run(() => Scan(progress, ct, kind), ct);

    private static bool IsModelCategory(string category)
        => category.StartsWith("AI / ML", StringComparison.OrdinalIgnoreCase);

    private static CacheScanResult Scan(IProgress<CacheScanProgress>? progress, CancellationToken ct, CacheScanKind kind = CacheScanKind.All)
    {
        var sw = Stopwatch.StartNew();
        var defs = BuildDefinitions();
        // v15.4.0: AI/ML model caches moved to their own Models tab - Cache X-Ray no longer lists (or risks wiping) them.
        if (kind == CacheScanKind.ModelsOnly) defs = defs.Where(d => IsModelCategory(d.Category)).ToList();
        else if (kind == CacheScanKind.CachesOnly) defs = defs.Where(d => !IsModelCategory(d.Category)).ToList();
        var bag = new System.Collections.Concurrent.ConcurrentBag<CacheLocationScan>();
        int done = 0;
        // Definitions touch independent folders: a small parallel fan-out keeps the scan quick on SSDs without
        // hammering the disk (MaxDegreeOfParallelism = 4).
        var options = new ParallelOptions
        {
            CancellationToken = ct,
            MaxDegreeOfParallelism = Math.Min(4, Math.Max(2, Environment.ProcessorCount / 2)),
        };

        Parallel.ForEach(defs, options, def =>
        {
            ct.ThrowIfCancellationRequested();
            int index = Interlocked.Increment(ref done);
            progress?.Report(new CacheScanProgress(defs.Count == 0 ? 100 : (int)((index - 1) * 96.0 / defs.Count), $"Measuring {def.Name}…"));
            var paths = def.Paths.Where(PathExists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (paths.Count == 0) return;

            FolderScan scan;
            try { scan = ScanPaths(paths, ct); }
            catch (OperationCanceledException) { throw; }
            catch { return; }

            string topExt = scan.TopExtensions.Count == 0
                ? "no files"
                : string.Join(", ", scan.TopExtensions.Select(e => $"{e.Ext} {e.Percent:F0}%"));
            string howMade = def.HowItsMade;
            if (!string.IsNullOrEmpty(topExt)) howMade += $" · top files: {topExt}";
            if (scan.FileCount > 0) howMade += $" · {scan.FileCount:N0} file(s)";

            string encryption = def.Encryption;
            if (scan.EfsEncryptedFiles > 0)
                encryption += $" · {scan.EfsEncryptedFiles:N0} file(s) carry the Windows EFS encrypted attribute";

            bag.Add(new CacheLocationScan(
                def.Id, def.Name, def.Category,
                FormatPathDisplay(paths),
                paths,
                scan.SizeBytes, scan.FileCount, scan.LastWriteLocal,
                def.Criticality, def.Danger,
                def.WhatItIs, howMade, encryption, def.WhereFrom,
                scan.TopExtensions.Select(e => $"{e.Ext} {e.Percent:F0}%").ToList(),
                def.OwnerProcessNames, def.Notes));
        });

        var entries = bag.OrderByDescending(e => e.SizeBytes).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
        progress?.Report(new CacheScanProgress(100, $"Done — {entries.Count} cache location(s), {FormatBytes(entries.Sum(e => e.SizeBytes))}"));
        return new CacheScanResult(DateTime.Now, sw.Elapsed, entries, entries.Sum(e => e.SizeBytes), entries.Sum(e => e.FileCount));
    }

    private static bool PathExists(string path)
    {
        try { return File.Exists(path) || Directory.Exists(path); } catch { return false; }
    }

    private static string FormatPathDisplay(IReadOnlyList<string> paths)
    {
        string first = CompactPath(paths[0]);
        return paths.Count <= 1 ? first : $"{first}  (+{paths.Count - 1} more path(s))";
    }

    private static string CompactPath(string path)
    {
        try
        {
            (string Root, string Token)[] roots =
            {
                (Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "%LOCALAPPDATA%"),
                (Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "%APPDATA%"),
                (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "%USERPROFILE%"),
                (Environment.GetFolderPath(Environment.SpecialFolder.Windows), "%WINDIR%"),
                (Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "%PROGRAMDATA%"),
            };
            foreach (var (root, token) in roots)
            {
                if (root.Length > 3 && path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    return token + path[root.Length..];
            }
        }
        catch { }
        return path;
    }

    internal sealed record ExtShare(string Ext, double Percent);
    internal sealed record FolderScan(long SizeBytes, int FileCount, DateTime? LastWriteLocal, int EfsEncryptedFiles, IReadOnlyList<ExtShare> TopExtensions);

    /// <summary>Measures a set of directories and/or individual files (read-only). Unit-testable with temp folders.</summary>
    internal static FolderScan ScanPaths(IEnumerable<string> paths, CancellationToken ct = default)
    {
        long size = 0;
        int files = 0, efs = 0;
        DateTime? lastWrite = null;
        var extCounts = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            ReturnSpecialDirectories = false,
        };

        void AddFile(FileInfo fi)
        {
            long len;
            DateTime write;
            FileAttributes attrs;
            try
            {
                len = fi.Length;
                write = fi.LastWriteTime;
                attrs = fi.Attributes;
            }
            catch { return; }
            files++;
            size += len;
            if (!lastWrite.HasValue || write > lastWrite.Value) lastWrite = write;
            if ((attrs & FileAttributes.Encrypted) != 0) efs++;
            string ext = fi.Extension;
            if (string.IsNullOrEmpty(ext)) ext = "(no ext)";
            if (ext.Length > 14) ext = ext[..14];
            extCounts[ext] = (extCounts.TryGetValue(ext, out long c) ? c : 0) + 1;
        }

        foreach (string path in paths)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (File.Exists(path))
                {
                    AddFile(new FileInfo(path));
                    continue;
                }
                if (!Directory.Exists(path)) continue;
                foreach (string file in Directory.EnumerateFiles(path, "*", opts))
                {
                    ct.ThrowIfCancellationRequested();
                    if (files >= 500_000) break;
                    AddFile(new FileInfo(file));
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }

        var top = extCounts.OrderByDescending(kv => kv.Value).Take(4)
            .Select(kv => new ExtShare(kv.Key, files > 0 ? kv.Value * 100.0 / files : 0)).ToList();
        return new FolderScan(size, files, lastWrite, efs, top);
    }

    // ── Known cache definitions ─────────────────────────────────────────────

    private sealed record CacheDef(
        string Id, string Name, string Category, IReadOnlyList<string> Paths,
        string Criticality, string Danger, string WhatItIs, string HowItsMade, string Encryption,
        string WhereFrom, IReadOnlyList<string> OwnerProcessNames, string Notes = "");

    private static void AddChromiumCaches(
        List<CacheDef> list, string id, string browser, string userDataDir, string ownerCsv, string source)
    {
        if (!Directory.Exists(userDataDir)) return;
        var profileDirs = new List<string>();
        try
        {
            foreach (string d in Directory.EnumerateDirectories(userDataDir))
            {
                string n = Path.GetFileName(d);
                if (n.Equals("Default", StringComparison.OrdinalIgnoreCase)
                    || n.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase)
                    || n.Equals("Guest Profile", StringComparison.OrdinalIgnoreCase))
                    profileDirs.Add(d);
            }
        }
        catch { }

        List<string> UnderProfiles(params string[] rels)
        {
            var res = new List<string>();
            foreach (string p in profileDirs)
                foreach (string rel in rels)
                {
                    string full = Path.Combine(p, rel);
                    if (PathExists(full)) res.Add(full);
                }
            return res;
        }
        List<string> UnderRoot(params string[] rels)
            => rels.Select(r => Path.Combine(userDataDir, r)).Where(PathExists).ToList();

        var owners = ownerCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        void Add(string suffix, string name, string category, List<string> paths, string crit, string danger,
            string what, string how, string enc, string from, string notes = "")
        {
            if (paths.Count == 0) return;
            list.Add(new CacheDef($"{id}-{suffix}", name, category, paths, crit, danger, what, how, enc, from, owners, notes));
        }

        Add("http", $"{browser} — HTTP cache", "Browser cache",
            UnderProfiles("Cache"), "Low", "Safe",
            "Cached web pages, images, scripts, styles and fonts so sites open faster and use less data.",
            "Chromium disk cache (index + entry/data blocks, Simple Cache)",
            "Not encrypted — plain cached web content on disk",
            $"Fetched by {browser} from websites and CDNs you visited ({source})");

        Add("code", $"{browser} — JavaScript code cache", "Browser cache",
            UnderProfiles("Code Cache"), "Low", "Safe",
            "Compiled JavaScript / WebAssembly so pages start faster next time.",
            "V8 code cache blobs",
            "Not encrypted — compiled web code",
            $"Produced locally by {browser}'s JavaScript engine");

        Add("gpu", $"{browser} — GPU / shader cache", "Browser cache",
            UnderProfiles("GPUCache", "DawnCache", "DawnGraphiteCache", "GrShaderCache", "ShaderCache")
                .Concat(UnderRoot("ShaderCache", "GrShaderCache", "GraphiteDawnCache")).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            "Low", "Safe",
            "GPU shader and compositor caches — sites render faster; clearing causes brief recompilation.",
            "Binary GPU shader/texture cache blobs",
            "Not encrypted — shader programs and textures",
            $"Compiled locally by {browser} through the GPU driver");

        Add("sw", $"{browser} — Service Worker / offline cache", "Browser cache",
            UnderProfiles(@"Service Worker\CacheStorage", @"Service Worker\ScriptCache"), "Low", "Safe",
            "Offline web-app caches and service worker scripts from sites you use.",
            "Cache Storage entries + service worker script cache",
            "Not encrypted — cached app resources",
            $"Written by service workers of websites you visited in {browser}");

        Add("cookies", $"{browser} — Cookies (encrypted store)", "Encrypted store",
            UnderProfiles(@"Network\Cookies", "Cookies"), "High", "Caution — signs you out",
            "Session tokens and site cookies — NOT a cache. Clearing signs you out of websites.",
            "SQLite database; cookie values are sealed per-value",
            "Encrypted at rest — values sealed with Windows DPAPI / app-bound key (AES-GCM); hostnames and names stay plaintext",
            $"Set by websites while you browse in {browser}",
            "Sensitive: contains login sessions. Treat as credentials; never share this folder.");

        var storage = UnderProfiles(@"Local Storage\leveldb", @"Session Storage", "IndexedDB");
        Add("storage", $"{browser} — Local / Session storage & IndexedDB", "Browser cache",
            storage, "Medium", "Caution",
            "Website local data, offline databases and session storage — some sites need it to stay logged in or keep drafts.",
            "LevelDB / IndexedDB binary stores",
            "Mostly not encrypted — site data is readable; some app tokens may be sealed by the browser",
            $"Written by websites you use in {browser}");
    }

    private static void AddFirefoxCaches(List<CacheDef> list, string localApp, string roamingApp)
    {
        string localProfiles = Path.Combine(localApp, "Mozilla", "Firefox", "Profiles");
        string roamProfiles = Path.Combine(roamingApp, "Mozilla", "Firefox", "Profiles");
        if (!Directory.Exists(localProfiles) && !Directory.Exists(roamProfiles)) return;

        List<string> Collect(string root, string rel)
        {
            var res = new List<string>();
            if (!Directory.Exists(root)) return res;
            try
            {
                foreach (string p in Directory.EnumerateDirectories(root))
                {
                    string full = Path.Combine(p, rel);
                    if (PathExists(full)) res.Add(full);
                }
            }
            catch { }
            return res;
        }

        void Add(string suffix, string name, string cat, List<string> paths, string crit, string danger,
            string what, string how, string enc, string from, string notes = "")
        {
            if (paths.Count == 0) return;
            list.Add(new CacheDef($"firefox-{suffix}", name, cat, paths, crit, danger, what, how, enc, from,
                new[] { "firefox" }, notes));
        }

        Add("http", "Mozilla Firefox — HTTP cache", "Browser cache", Collect(localProfiles, "cache2"), "Low", "Safe",
            "Cached web pages, images and scripts for faster browsing.",
            "Firefox cache2 entry files + index",
            "Not encrypted — cached web content",
            "Fetched by Firefox from websites and CDNs you visited");
        Add("startup", "Mozilla Firefox — Startup cache", "Browser cache", Collect(localProfiles, "startupCache"), "Low", "Safe",
            "Pre-compiled browser start-up data.", "Firefox startupCache archives", "Not encrypted — local compiled data",
            "Produced locally by Firefox");
        Add("cookies", "Mozilla Firefox — Cookies", "Encrypted store", Collect(roamProfiles, "cookies.sqlite"), "High", "Caution — signs you out",
            "Session cookies — NOT a cache. Clearing signs you out of websites.",
            "SQLite database (cookies.sqlite)", "Not encrypted by default — cookie values are stored in plaintext in the SQLite file",
            "Set by websites while you browse in Firefox",
            "Sensitive: contains login sessions. Treat as credentials; never share this folder.");
    }

    private static List<CacheDef> BuildDefinitions()
    {
        var list = new List<CacheDef>();
        string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roamingApp = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string temp = Path.GetTempPath().TrimEnd('\\');

        void Add(string id, string name, string cat, IEnumerable<string> paths, string crit, string danger,
            string what, string how, string enc, string from, string owners, string notes = "")
        {
            var existing = paths.Where(PathExists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (existing.Count == 0) return;
            list.Add(new CacheDef(id, name, cat, existing, crit, danger, what, how, enc, from,
                owners.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), notes));
        }

        // Browsers
        AddChromiumCaches(list, "chrome", "Google Chrome", Path.Combine(localApp, @"Google\Chrome\User Data"), "chrome", "Google Chrome");
        AddChromiumCaches(list, "edge", "Microsoft Edge", Path.Combine(localApp, @"Microsoft\Edge\User Data"), "msedge", "Microsoft Edge");
        AddChromiumCaches(list, "brave", "Brave", Path.Combine(localApp, @"BraveSoftware\Brave-Browser\User Data"), "brave", "Brave");
        AddChromiumCaches(list, "vivaldi", "Vivaldi", Path.Combine(localApp, @"Vivaldi\User Data"), "vivaldi", "Vivaldi");
        AddChromiumCaches(list, "chromium", "Chromium", Path.Combine(localApp, @"Chromium\User Data"), "chrome,chromium", "Chromium");
        AddFirefoxCaches(list, localApp, roamingApp);
        Add("opera-cache", "Opera — HTTP cache", "Browser cache",
            new[]
            {
                Path.Combine(localApp, @"Opera Software\Opera Stable\Cache"),
                Path.Combine(roamingApp, @"Opera Software\Opera Stable\Cache"),
                Path.Combine(localApp, @"Opera Software\Opera GX Stable\Cache"),
            }, "Low", "Safe", "Cached web pages and media.", "Chromium disk cache", "Not encrypted — cached web content",
            "Fetched by Opera from websites and CDNs you visited", "opera");

        // Windows system caches
        Add("inetcache", "Windows INetCache", "Windows cache",
            new[] { Path.Combine(localApp, @"Microsoft\Windows\INetCache") }, "Low", "Safe",
            "WinINet web cache shared by Windows apps and IE-based components (feeds, installers, thumbnails, update checks).",
            "WinINet cache containers (index + content files)",
            "Not encrypted — cached web content; some cookies/meta may be present",
            "Downloaded by Windows components and WinINet apps from the web", "msedgewebview2,explorer");

        Add("webcache", "Windows WebCache database", "Windows cache",
            new[] { Path.Combine(localApp, @"Microsoft\Windows\WebCache") }, "High", "Caution — Windows managed",
            "Windows web/session history database (WebCacheV01.dat) used by Edge and the Windows shell — not a disposable cache.",
            "ESE database (WebCacheV01.dat with .chk/.log/.jfm files)",
            "Not encrypted — Windows-managed database; files are locked while Windows runs",
            "Managed by the Windows WebCache service (svchost)",
            "svchost", "Do not delete manually: Windows keeps this database open and may recreate history indexes.");

        Add("thumbcache", "Explorer thumbnail & icon cache", "Windows cache",
            new[] { Path.Combine(localApp, @"Microsoft\Windows\Explorer") }, "Low", "Safe",
            "Thumbnail and icon images for File Explorer — rebuilt automatically when missing.",
            "thumbcache_*.db and iconcache_*.db binary stores",
            "Not encrypted — thumbnails and icons of files on this PC",
            "Generated locally by explorer.exe from your files", "explorer");

        Add("fontcache", "Windows Font Cache", "Windows cache",
            new[] { Path.Combine(localApp, @"Microsoft\Windows\FontCache") }, "Medium", "Do not delete manually",
            "Parsed font glyph caches used by DirectWrite — speeds up text rendering in every app.",
            "DirectWrite font cache data files",
            "Not encrypted — font glyph metrics",
            "Built locally by the Windows Font Cache service (FontCache) from installed fonts",
            "svchost", "Let Windows rebuild it; manual deletion while apps run can corrupt the cache.");

        Add("cryptnet", "Cryptnet URL / certificate cache", "Windows cache",
            new[]
            {
                Path.Combine(localApp, @"Microsoft\Windows\CryptnetUrlCache"),
                Path.Combine(winDir, @"System32\config\systemprofile\AppData\LocalLow\Microsoft\CryptnetUrlCache"),
                Path.Combine(winDir, @"ServiceProfiles\LocalService\AppData\LocalLow\Microsoft\CryptnetUrlCache"),
            }, "Low", "Safe — Windows refetches",
            "Cached certificate revocation lists (CRL), OCSP responses and trusted certificate lists.",
            "Cryptnet cache blobs + metadata",
            "Not encrypted — public certificate revocation data",
            "Downloaded over HTTPS from certificate authorities and Microsoft trust services",
            "svchost");

        Add("wu-download", "Windows Update download cache", "Windows cache",
            new[] { Path.Combine(winDir, @"SoftwareDistribution\Download") }, "Medium", "Caution",
            "Downloaded Windows Update packages waiting to install or already installed.",
            "CAB / PSF / ESD update packages and manifests",
            "Not encrypted — signed Microsoft update packages (signatures, not encryption)",
            "Downloaded from Microsoft Update servers by Windows Update (wuauserv)",
            "svchost", "Not a browser cache: clearing may force Windows to re-download updates.");

        Add("prefetch", "Windows Prefetch", "Windows cache",
            new[] { Path.Combine(winDir, "Prefetch") }, "Low", "Do not delete (tiny, speeds boot)",
            "Prefetch traces (.pf) that help Windows and apps start faster; also used for ReadyBoot.",
            "Prefetch .pf files + ReadyBoot trace",
            "Not encrypted — application launch traces",
            "Generated locally by the Windows kernel from apps you run",
            "System", "Small and useful — not worth clearing; Windows normally manages it.");

        Add("temp-user", "User Temp folder", "Temp",
            new[] { temp, Path.Combine(localApp, "Temp") }, "Low", "Safe",
            "Temporary files left by installers, extractors, browsers and apps during normal work.",
            "Mixed file types — installer caches, temp extracts, logs",
            "Not encrypted — plain temp files (may contain fragments of documents)",
            "Created locally by apps and installers; some downloads are staged here",
            "");

        Add("temp-windows", "Windows Temp folder", "Temp",
            new[] { Path.Combine(winDir, "Temp") }, "Low", "Safe",
            "System temporary files used by Windows services and installers.",
            "Mixed file types — logs, installer extracts, update temp data",
            "Not encrypted — plain temp files",
            "Created locally by Windows services and installers", "System");

        Add("wer", "Windows Error Reporting archive", "Windows cache",
            new[]
            {
                Path.Combine(programData, @"Microsoft\Windows\WER\ReportArchive"),
                Path.Combine(programData, @"Microsoft\Windows\WER\ReportQueue"),
            }, "Low", "Caution — loses crash diagnostics",
            "Crash and error reports kept by Windows Error Reporting (diagnostic evidence, not a cache).",
            "WER .cab / .wer report files",
            "Not encrypted — crash dumps and report metadata (may contain memory fragments)",
            "Created locally by WerFault.exe when an app crashes", "WerFault");

        Add("store-apps", "Microsoft Store app caches", "App cache",
            TryEnumerateTopDirs(Path.Combine(localApp, "Packages"), "*", d => Path.Combine(d, "LocalCache"))
                .Concat(TryEnumerateTopDirs(Path.Combine(localApp, "Packages"), "*", d => Path.Combine(d, "AC", "INetCache")))
                .Where(Directory.Exists),
            "Low", "Safe",
            "Cached data for Microsoft Store / UWP apps (WebView caches, local app caches).",
            "Per-package LocalCache / INetCache files",
            "Not encrypted — app cache files (some UWP apps may add their own protection)",
            "Written locally by Store apps; some data is re-downloaded when cleared",
            "ApplicationFrameHost");

        // GPU shader caches
        Add("d3d", "DirectX shader cache", "GPU / shader cache",
            new[] { Path.Combine(localApp, "D3DSCache") }, "Low", "Safe",
            "Compiled DirectX shaders for games and GPU apps — clearing causes a one-time recompile (brief stutter).",
            "D3D shader cache blobs",
            "Not encrypted — compiled GPU shader programs",
            "Compiled locally by the DirectX driver from shaders inside apps/games", "");

        Add("nvidia", "NVIDIA shader caches (DX / GL / NV_Cache)", "GPU / shader cache",
            new[]
            {
                Path.Combine(localApp, @"NVIDIA\DXCache"),
                Path.Combine(localApp, @"NVIDIA\GLCache"),
                Path.Combine(localApp, @"NVIDIA Corporation\NV_Cache"),
            }, "Low", "Safe",
            "Compiled NVIDIA GPU shader caches for DirectX and OpenGL apps/games.",
            "Binary shader cache files",
            "Not encrypted — compiled GPU shaders",
            "Compiled locally by the NVIDIA driver", "");

        Add("amd-gpu", "AMD shader caches (DX / GL)", "GPU / shader cache",
            new[] { Path.Combine(localApp, @"AMD\DxCache"), Path.Combine(localApp, @"AMD\GLCache") }, "Low", "Safe",
            "Compiled AMD GPU shader caches.", "Binary shader cache files", "Not encrypted — compiled GPU shaders",
            "Compiled locally by the AMD driver", "");

        Add("intel-gpu", "Intel shader cache", "GPU / shader cache",
            new[] { Path.Combine(localApp, @"Intel\ShaderCache") }, "Low", "Safe",
            "Compiled Intel GPU shader cache.", "Binary shader cache files", "Not encrypted — compiled GPU shaders",
            "Compiled locally by the Intel driver", "");

        // AI / ML model caches
        Add("ollama", "Ollama model cache", "AI / ML cache",
            new[] { Path.Combine(userProfile, @".ollama\models") }, "High", "Caution — huge re-download",
            "Downloaded local LLM model weights used by Ollama (multi-GB).",
            "GGUF model blobs + manifests (content-addressed files)",
            "Not encrypted — model weights and metadata are plain binary files",
            "Downloaded from the Ollama model registry when a model is pulled",
            "ollama,ollama app", "Clearing forces a full model re-download; keep if you use local AI.");

        Add("huggingface", "HuggingFace model cache", "AI / ML cache",
            new[] { Path.Combine(userProfile, @".cache\huggingface"), Path.Combine(localApp, "huggingface") }, "High", "Caution — huge re-download",
            "Downloaded ML models, tokenizers and datasets used by Python AI tools.",
            "Content-addressed blobs + snapshot links (safetensors / bin files)",
            "Not encrypted — model weights and tokenizer files",
            "Downloaded from huggingface.co or the HuggingFace Hub by ML scripts",
            "python,pythonw,node", "Clearing forces re-download from the Hub.");

        Add("lmstudio", "LM Studio model cache", "AI / ML cache",
            new[] { Path.Combine(userProfile, @".lmstudio\models"), Path.Combine(userProfile, @".cache\lm-studio") }, "High", "Caution — huge re-download",
            "Local LLM models managed by LM Studio.",
            "GGUF model files + metadata",
            "Not encrypted — model weights",
            "Downloaded by LM Studio from model catalogs (HuggingFace)", "LM Studio,lm-studio");

        Add("torch", "PyTorch hub / extension cache", "AI / ML cache",
            new[] { Path.Combine(userProfile, @".cache\torch") }, "Medium", "Caution",
            "Compiled PyTorch extensions and pretrained model hub downloads.",
            "Compiled .dll/.so kernels + model checkpoints",
            "Not encrypted — compiled kernels and weights",
            "Built locally or downloaded by PyTorch scripts", "python,pythonw");

        Add("litert", "Local Gemma / LiteRT model folder", "AI / ML cache",
            new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".gemma\models") },
            "High", "Do not delete — local AI weights",
            "Local ARM/Gemma LiteRT model weights used by the local AI assistant.",
            "LiteRT-LM weight packs + XNNPack caches",
            "Not encrypted — local model weights",
            "Downloaded or provisioned for local AI use", "");

        // Developer package caches
        Add("pip", "pip package cache", "Developer cache",
            new[] { Path.Combine(localApp, @"pip\Cache") }, "Medium", "Safe",
            "Downloaded Python wheels and source packages so pip installs are faster.",
            "pip HTTP cache + wheel cache (hash-named files)",
            "Not encrypted — Python packages and metadata",
            "Downloaded from PyPI and package indexes by pip", "python,pythonw,pip");

        Add("npm", "npm cache", "Developer cache",
            new[] { Path.Combine(localApp, "npm-cache"), Path.Combine(roamingApp, "npm-cache") }, "Medium", "Safe",
            "Downloaded npm packages and registry metadata for Node projects.",
            "Cacache content-addressable store (_cacache)",
            "Not encrypted — npm package tarballs and metadata",
            "Downloaded from the npm registry by npm/node", "node,npm");

        Add("nuget", "NuGet package cache", "Developer cache",
            new[] { Path.Combine(userProfile, @".nuget\packages") }, "Medium", "Safe",
            "Extracted NuGet packages used by .NET builds — restored again on build if cleared.",
            "Extracted .nupkg folders + .nupkg.sha512 markers",
            "Not encrypted — .NET packages and metadata",
            "Downloaded from nuget.org or feeds by dotnet/Visual Studio", "dotnet,msbuild,devenv");

        Add("yarn", "Yarn package cache", "Developer cache",
            new[] { Path.Combine(localApp, @"Yarn\Cache") }, "Medium", "Safe",
            "Downloaded Yarn packages for JavaScript projects.",
            "Yarn cache tarballs and metadata", "Not encrypted — packages",
            "Downloaded from package registries by Yarn", "node");

        Add("cargo", "Cargo registry cache", "Developer cache",
            new[] { Path.Combine(userProfile, @".cargo\registry\cache") }, "Medium", "Safe",
            "Downloaded Rust crates for builds.",
            "Crate archives (.crate) and index cache", "Not encrypted — Rust crates",
            "Downloaded from crates.io by Cargo", "cargo,rustc");

        Add("gradle", "Gradle cache", "Developer cache",
            new[] { Path.Combine(userProfile, @".gradle\caches") }, "Medium", "Safe",
            "Downloaded Gradle dependencies and build caches for JVM/Android projects.",
            "Gradle module/dependency caches", "Not encrypted — Java/Android dependencies",
            "Downloaded from Maven/Gradle repositories", "java,gradle");

        Add("go-build", "Go build cache", "Developer cache",
            new[] { Path.Combine(localApp, "go-build") }, "Low", "Safe",
            "Compiled Go build artifacts so rebuilds are faster.",
            "Go build cache blobs", "Not encrypted — compiled build objects",
            "Generated locally by the Go toolchain", "go");

        // Desktop app caches
        Add("discord", "Discord cache", "App cache",
            new[] { Path.Combine(roamingApp, @"discord\Cache"), Path.Combine(roamingApp, @"discord\Code Cache"), Path.Combine(roamingApp, @"discord\GPUCache") },
            "Low", "Safe", "Discord's web/CDN cache, emoji/avatars and GPU cache.",
            "Chromium disk cache + GPU cache blobs", "Not encrypted — cached media and web content",
            "Fetched by Discord from its CDN and servers", "Discord");

        Add("slack", "Slack cache", "App cache",
            new[] { Path.Combine(roamingApp, @"Slack\Cache"), Path.Combine(roamingApp, @"Slack\Code Cache"), Path.Combine(roamingApp, @"Slack\Service Worker\CacheStorage") },
            "Low", "Safe", "Slack's web cache, workspace assets and offline app data.",
            "Chromium disk cache + service worker storage", "Not encrypted — cached workspace assets",
            "Fetched by Slack from its servers", "slack");

        Add("spotify", "Spotify cache", "App cache",
            new[] { Path.Combine(localApp, @"Spotify\Storage") }, "Low", "Safe",
            "Spotify's cached album art, metadata and streamed audio buffer.",
            "Spotify binary storage cache", "Not encrypted — cached media/metadata",
            "Streamed by Spotify from its content servers", "Spotify");

        Add("vscode", "Visual Studio Code cache", "App cache",
            new[] { Path.Combine(roamingApp, @"Code\Cache"), Path.Combine(roamingApp, @"Code\CachedData"), Path.Combine(roamingApp, @"Code\Code Cache"), Path.Combine(roamingApp, @"Code\GPUCache") },
            "Low", "Safe", "VS Code's UI cache, compiled extensions cache and GPU cache.",
            "Chromium disk cache + compiled extension cache", "Not encrypted — cached UI/extension data",
            "Built locally by VS Code", "Code");

        Add("teams", "Microsoft Teams cache", "App cache",
            new[] { Path.Combine(roamingApp, @"Microsoft\Teams\Cache"), Path.Combine(roamingApp, @"Microsoft\Teams\Code Cache"), Path.Combine(roamingApp, @"Microsoft\Teams\GPUCache") },
            "Low", "Safe", "Teams' web/UI cache and attachments previews.",
            "Chromium disk cache + GPU cache blobs", "Not encrypted — cached Teams content",
            "Fetched by Microsoft Teams from Microsoft services", "ms-teams");

        return list;
    }

    private static IEnumerable<string> TryEnumerateTopDirs(string root, string pattern, Func<string, string> map)
    {
        if (!Directory.Exists(root)) yield break;
        string[] dirs;
        try { dirs = Directory.GetDirectories(root, pattern); } catch { yield break; }
        foreach (string d in dirs)
        {
            string mapped;
            try { mapped = map(d); } catch { continue; }
            yield return mapped;
        }
    }

    // ── Active TCP connections (netstat -ano) ───────────────────────────────

    public static IReadOnlyList<ActiveTcpConnection> GetActiveTcpConnections()
    {
        try
        {
            var psi = new ProcessStartInfo("netstat.exe", "-ano -p tcp")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            using var p = Process.Start(psi);
            if (p is null) return Array.Empty<ActiveTcpConnection>();
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(6000);
            return ParseNetstatOutput(output);
        }
        catch { return Array.Empty<ActiveTcpConnection>(); }
    }

    /// <summary>Parses "netstat -ano -p tcp" output into active TCP connections. Pure - unit-tested.</summary>
    internal static IReadOnlyList<ActiveTcpConnection> ParseNetstatOutput(string text, Func<int, string>? processNameResolver = null)
    {
        var result = new List<ActiveTcpConnection>();
        var cache = new Dictionary<int, string>();
        string NameFor(int pid)
        {
            if (cache.TryGetValue(pid, out var n)) return n;
            if (processNameResolver is not null)
            {
                try { n = processNameResolver(pid); } catch { n = ""; }
            }
            else
            {
                try { using var p = Process.GetProcessById(pid); n = p.ProcessName; }
                catch { n = pid == 4 ? "System" : pid == 0 ? "Idle" : "PID " + pid; }
            }
            if (string.IsNullOrWhiteSpace(n)) n = pid == 4 ? "System" : "PID " + pid;
            cache[pid] = n;
            return n;
        }

        foreach (string raw in (text ?? "").Split('\n'))
        {
            string line = raw.Trim();
            if (!line.StartsWith("TCP", StringComparison.OrdinalIgnoreCase)) continue;
            string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 5) continue;
            if (!int.TryParse(parts[^1], out int pid)) continue;
            string state = parts[^2];
            string local = parts[1];
            string remote = parts[2];
            int remotePort = ParsePort(remote);
            string remoteHost = ParseHost(remote);
            bool loopback = remoteHost.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                            || (IPAddress.TryParse(remoteHost, out var ip) && IPAddress.IsLoopback(ip));
            bool listening = state.Equals("LISTENING", StringComparison.OrdinalIgnoreCase);
            result.Add(new ActiveTcpConnection(pid, NameFor(pid), local, remote, remotePort, state, loopback, listening));
        }
        return result;
    }

    /// <summary>v15.3.0: port of an endpoint like "0.0.0.0:445" or "[::]:8080" (0 when none).</summary>
    internal static int ParsePortOf(string endpoint) => ParsePort(endpoint ?? "");

    private static int ParsePort(string endpoint)
    {
        int i = endpoint.LastIndexOf(':');
        return i >= 0 && int.TryParse(endpoint[(i + 1)..], out int p) ? p : 0;
    }

    private static string ParseHost(string endpoint)
    {
        int i = endpoint.LastIndexOf(':');
        string host = i >= 0 ? endpoint[..i] : endpoint;
        return host.Trim('[', ']');
    }

    // ── Archive log (network changes) ───────────────────────────────────────

    public static string CacheArchiveDirectory => Path.Combine(DiagnosticsFolder.Root, "cache");
    public static string ArchiveFileFor(DateTime localDay) => Path.Combine(CacheArchiveDirectory, $"network-changes-{localDay:yyyyMMdd}.jsonl");

    public static void AppendNetworkChangeArchive(IEnumerable<NetworkChangeEvent> events)
    {
        try
        {
            var list = events.ToList();
            if (list.Count == 0) return;
            Directory.CreateDirectory(CacheArchiveDirectory);
            string file = ArchiveFileFor(DateTime.Now);
            var sb = new StringBuilder();
            foreach (var e in list)
                sb.AppendLine(System.Text.Json.JsonSerializer.Serialize(e));
            File.AppendAllText(file, sb.ToString(), Encoding.UTF8);
        }
        catch { /* logging must never break the viewer */ }
    }

    public static IReadOnlyList<NetworkChangeEvent> LoadTodayNetworkChangeArchive(int max = 120)
    {
        try
        {
            string file = ArchiveFileFor(DateTime.Now);
            if (!File.Exists(file)) return Array.Empty<NetworkChangeEvent>();
            var lines = File.ReadLines(file).TakeLast(max);
            var list = new List<NetworkChangeEvent>();
            foreach (string line in lines)
            {
                try
                {
                    var e = System.Text.Json.JsonSerializer.Deserialize<NetworkChangeEvent>(line);
                    if (e is not null) list.Add(e);
                }
                catch { }
            }
            return list;
        }
        catch { return Array.Empty<NetworkChangeEvent>(); }
    }
}

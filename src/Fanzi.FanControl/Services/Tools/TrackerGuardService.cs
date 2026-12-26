using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Fanzi.FanControl.Services.Tools;

/// <summary>v15.4.0: backup / location result for certificates, shader cache and DNS cache (reuses BrowserGuardService's BrowserActionResult).</summary>
public static class TrackerGuardService
{
    public static string BackupRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FANZi", "guard-backups");

    /// <summary>Known tracker / cookie-sync / fingerprinting domains blocked by "Block new cookie trackers totally" (hosts file).</summary>
    public static IReadOnlyList<string> CookieTrackerDomains { get; } = new[]
    {
        // Ad & tracking networks that set/read cross-site cookie trackers
        "doubleclick.net", "googleadservices.com", "googlesyndication.com", "google-analytics.com", "googletagmanager.com",
        "googletagservices.com", "adservice.google.com", "scorecardresearch.com", "quantserve.com", "criteo.com", "criteo.net",
        "taboola.com", "outbrain.com", "adsrvr.org", "casalemedia.com", "pubmatic.com", "rubiconproject.com", "openx.net",
        "indexww.com", "demdex.net", "omtrdc.net", "everesttech.net", "2o7.net", "adsafeprotected.com", "moatads.com",
        "amazon-adsystem.com", "adnxs.com", "adsrvr.com", "bluekai.com", "krxd.net", "exelator.com", "mathtag.com",
        "tapad.com", "agkn.com", "rlcdn.com", "lijit.com", "zemanta.com", "turn.com", "yieldmo.com", "sharethrough.com",
        // Session replay / fingerprinting / cookie sync
        "hotjar.com", "fullstory.com", "mouseflow.com", "smartlook.com", "clarity.ms", "luckyorange.com", "inspectlet.com",
        "fingerprintjs.com", "fpjs.io", "deviceatlas.com", "siftscience.com", "optimizely.com", "mixpanel.com", "segment.io",
        "branch.io", "adjust.com", "appsflyer.com", "kochava.com", "newrelic.com", "nr-data.net", "bugsnag.com", "sentry.io",
        "facebook.net", "connect.facebook.net", "analytics.twitter.com", "static.ads-twitter.com", "ads.linkedin.com",
        "analytics.tiktok.com", "business-api.tiktok.com", "px.ads.linkedin.com", "bat.bing.com", "c.bing.com",
    };

    // ── Certificates ─────────────────────────────────────────────────────────

    /// <summary>Where the OS keeps user certificates (Windows: CurrentUser My/ROOT/CA stores; Linux: NSS DB; macOS: keychain - best effort).</summary>
    public static IReadOnlyList<string> CertificateStoreFolders()
    {
        var list = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            string app = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            foreach (string store in new[] { "My", "Root", "CA", "TrustedPeople", "Disallowed" })
            {
                string dir = Path.Combine(app, "Microsoft", "SystemCertificates", store, "Certificates");
                if (Directory.Exists(dir)) list.Add(dir);
            }
        }
        else if (OperatingSystem.IsLinux())
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (string dir in new[] { Path.Combine(home, ".pki", "nssdb"), "/etc/ssl/certs", "/usr/local/share/ca-certificates" })
                if (Directory.Exists(dir)) list.Add(dir);
        }
        else if (OperatingSystem.IsMacOS())
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (string dir in new[] { Path.Combine(home, "Library/Keychains"), "/Library/Keychains" })
                if (Directory.Exists(dir)) list.Add(dir);
        }
        return list;
    }

    /// <summary>Backs up the certificate store folders to &lt;guard-backups&gt;\certs-YYYYMMDD-HHmmss (zip). Returns the zip path.</summary>
    public static BrowserActionResult BackupCertificates()
    {
        var dirs = CertificateStoreFolders();
        if (dirs.Count == 0) return new BrowserActionResult(false, "No certificate store folders found to back up on this OS.");
        string destDir = Path.Combine(BackupRoot, $"certs-{DateTime.Now:yyyyMMdd-HHmmss}");
        string zip = destDir + ".zip";
        try
        {
            Directory.CreateDirectory(BackupRoot);
            string staging = destDir + ".staging";
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            Directory.CreateDirectory(staging);
            long bytes = 0; int files = 0;
            foreach (string dir in dirs)
            {
                string label = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar)) + "-" + Math.Abs(dir.GetHashCode() % 1000);
                string target = Path.Combine(staging, label);
                Directory.CreateDirectory(target);
                foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        File.Copy(f, Path.Combine(target, Path.GetFileName(f)), overwrite: true);
                        bytes += new FileInfo(f).Length; files++;
                    }
                    catch { /* locked or access denied: skip */ }
                }
            }
            File.WriteAllText(Path.Combine(staging, "manifest.txt"),
                $"FANZi certificate backup\nSaved: {DateTime.Now:yyyy-MM-dd HH:mm:ss}\nMachine: {MachineId.Value}\nFolders: {string.Join("; ", dirs)}\nFiles: {files}\n");
            if (File.Exists(zip)) File.Delete(zip);
            ZipFile.CreateFromDirectory(staging, zip, CompressionLevel.Optimal, includeBaseDirectory: false);
            try { Directory.Delete(staging, true); } catch { }
            return new BrowserActionResult(true, $"Backed up {files} certificate file(s) ({bytes / 1024} KB) to {zip}", zip, bytes);
        }
        catch (Exception ex) { return new BrowserActionResult(false, "Certificate backup failed: " + ex.Message, zip); }
    }

    // ── Shader caches ───────────────────────────────────────────────────────

    /// <summary>Shader cache folders (GPU drivers + browsers + DirectX).</summary>
    public static IReadOnlyList<string> ShaderCacheFolders()
    {
        var list = new List<string>();
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            foreach (string sub in new[] { "D3DSCache", "NVIDIA\\DXCache", "NVIDIA\\GLCache", "NVIDIA\\ComputeCache", "NVIDIA\\OptixCache", "AMD\\DxCache", "AMD\\DxcCache", "AMD\\VkCache", "AMD\\GLCache", "Intel\\ShaderCache", "Intel\\GraphicsCache" })
            {
                string d = Path.Combine(local, sub);
                if (Directory.Exists(d)) list.Add(d);
            }
        }
        else
        {
            foreach (string d in new[] { Path.Combine(home, ".cache", "mesa_shader_cache"), Path.Combine(home, ".cache", "mesa_shader_cache_db"), Path.Combine(home, ".cache", "nvidia", "GLCache"), Path.Combine(home, ".cache", "nvidia", "DXCache"), Path.Combine(home, ".cache", "radv_builtin_shaders"), "/var/cache/mesa_shader_cache" })
                if (Directory.Exists(d)) list.Add(d);
        }
        // Browsers keep GPU shader caches inside their GPU Cache folders.
        foreach (string root in new[] { Path.Combine(local, "Google", "Chrome", "User Data"), Path.Combine(local, "Microsoft", "Edge", "User Data"), Path.Combine(home, ".config", "google-chrome"), Path.Combine(home, ".config", "chromium"), Path.Combine(home, ".mozilla", "firefox") })
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (string d in Directory.EnumerateDirectories(root, "*GPU*Cache*", SearchOption.AllDirectories).Take(8)) list.Add(d);
                foreach (string d in Directory.EnumerateDirectories(root, "shader-cache", SearchOption.AllDirectories).Take(4)) list.Add(d);
            }
            catch { }
        }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Backs up every shader cache folder to &lt;guard-backups&gt;\shadercache-YYYYMMDD-HHmmss.zip.</summary>
    public static BrowserActionResult BackupShaderCaches()
    {
        var dirs = ShaderCacheFolders();
        if (dirs.Count == 0) return new BrowserActionResult(false, "No GPU / browser shader cache folders found.");
        string destDir = Path.Combine(BackupRoot, $"shadercache-{DateTime.Now:yyyyMMdd-HHmmss}");
        string zip = destDir + ".zip";
        try
        {
            Directory.CreateDirectory(BackupRoot);
            string staging = destDir + ".staging";
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            Directory.CreateDirectory(staging);
            long bytes = 0; int files = 0;
            foreach (string dir in dirs)
            {
                string label = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar)) + "-" + Math.Abs(dir.GetHashCode() % 10000);
                string target = Path.Combine(staging, label);
                Directory.CreateDirectory(target);
                foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Take(20000))
                {
                    try { File.Copy(f, Path.Combine(target, Path.GetFileName(f)), overwrite: true); bytes += new FileInfo(f).Length; files++; }
                    catch { }
                }
            }
            File.WriteAllText(Path.Combine(staging, "manifest.txt"),
                $"FANZi shader cache backup\nSaved: {DateTime.Now:yyyy-MM-dd HH:mm:ss}\nMachine: {MachineId.Value}\nFolders: {string.Join("; ", dirs)}\nFiles: {files}\n");
            if (File.Exists(zip)) File.Delete(zip);
            ZipFile.CreateFromDirectory(staging, zip, CompressionLevel.Fastest, includeBaseDirectory: false);
            try { Directory.Delete(staging, true); } catch { }
            return new BrowserActionResult(true, $"Backed up {files} shader cache file(s) ({bytes / 1024} KB) to {zip}", zip, bytes);
        }
        catch (Exception ex) { return new BrowserActionResult(false, "Shader cache backup failed: " + ex.Message, zip); }
    }

    // ── Cookie tracker log ─────────────────────────────────────────────────

    public static string CookieLogFileFor(DateTime localDate)
        => Path.Combine(DiagnosticsFolder.Root, "cache", $"cookie-trackers-{localDate:yyyyMMdd}.jsonl");

    /// <summary>Logs a cookie-tracker observation (domain, cookie count, profile) to the local tracker log. Never throws.</summary>
    public static void LogCookieTracker(string browser, string profile, string cookiesPath, long bytes, int trackerDomainsHint = 0, DateTime? localNow = null)
    {
        try
        {
            var now = localNow ?? DateTime.Now;
            string file = CookieLogFileFor(now);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var rec = new { TimeLocal = now, MachineId = MachineId.Value, Browser = browser, Profile = profile, CookiesPath = cookiesPath, Bytes = bytes, TrackerDomains = trackerDomainsHint };
            lock (typeof(TrackerGuardService)) File.AppendAllText(file, JsonSerializer.Serialize(rec) + Environment.NewLine, Encoding.UTF8);
        }
        catch { }
    }
}

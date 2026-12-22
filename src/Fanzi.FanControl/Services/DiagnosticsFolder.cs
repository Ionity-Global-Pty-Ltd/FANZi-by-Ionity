using System;
using System.IO;

namespace Fanzi.FanControl.Services;

/// <summary>
/// v15: single source of truth for where FANZi stores every local stat, log and metric on this PC.
/// Default root is %APPDATA%\FANZI (the historic location); the user can point it at any dedicated folder
/// from Settings - Logs &amp; Diagnostics. When that folder is missing, unwritable or on a disconnected
/// drive FANZi falls back to the default root and reports why - logging must never crash the app.
/// </summary>
public static class DiagnosticsFolder
{
    public const int MinRetentionDays = 1;
    public const int MaxRetentionDays = 365;

    private static readonly object Sync = new();

    private static string _root = DefaultRootPath;
    private static bool _usingFallback;
    private static string _fallbackReason = string.Empty;

    /// <summary>%APPDATA%\FANZI - always available.</summary>
    public static string DefaultRootPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FANZI");

    /// <summary>The folder currently in use. Never blank.</summary>
    public static string Root
    {
        get { lock (Sync) return _root; }
    }

    public static bool IsCustom => !string.Equals(Root, DefaultRootPath.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the user's chosen folder could not be used and FANZi fell back to the default root.</summary>
    public static bool UsingFallback
    {
        get { lock (Sync) return _usingFallback; }
    }

    public static string FallbackReason
    {
        get { lock (Sync) return _fallbackReason; }
    }

    /// <summary>Days of per-minute network / GPU metric logs kept on disk (pruned by the daily writers).</summary>
    public static int RetentionDays { get; set; } = 30;

    public static string LogsDirectory => Path.Combine(Root, "logs");
    public static string TelemetryDirectory => Path.Combine(Root, "telemetry");
    public static string NetworkDirectory => Path.Combine(Root, "network");
    public static string GpuDirectory => Path.Combine(Root, "gpu");
    public static string MetricsDirectory => Path.Combine(Root, "metrics");
    public static string ExportsDirectory => Path.Combine(Root, "exports");

    /// <summary>
    /// Applies <paramref name="folder"/> (blank = default root). Creates the folder tree, updates <see cref="AppLog"/>
    /// and returns the root actually in use. Never throws.
    /// </summary>
    public static string Apply(string? folder)
    {
        string? requested = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();
        string target = requested ?? DefaultRootPath;
        bool fallback = false;
        string reason = string.Empty;

        if (!TryPrepare(target))
        {
            if (requested is not null)
            {
                fallback = true;
                reason = $"'{requested}' is not writable - using {DefaultRootPath} instead.";
                AppLog.Warn("Diagnostics folder unavailable: " + reason);
                target = DefaultRootPath;
                TryPrepare(target);
            }
        }

        lock (Sync)
        {
            _root = target;
            _usingFallback = fallback;
            _fallbackReason = reason;
        }

        // Create the known sub-folder tree (logs, telemetry, network, gpu, metrics, exports) up front.
        TryCreateSubfolders(target);

        // App logs follow the dedicated folder too.
        AppLog.Configure(directory: LogsDirectory);
        return target;
    }

    /// <summary>Creates every known sub-folder under the active root. Returns false when the root is unusable.</summary>
    public static bool EnsureCreated() => TryCreateSubfolders(Root);

    private static bool TryCreateSubfolders(string root)
    {
        try
        {
            foreach (string sub in new[] { "logs", "telemetry", "network", "gpu", "metrics", "exports" })
                Directory.CreateDirectory(Path.Combine(root, sub));
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>True when <paramref name="dir"/> can be created and written to (writes and removes a tiny probe file).</summary>
    public static bool TryPrepare(string dir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(dir)) return false;
            string full = Path.GetFullPath(dir);
            Directory.CreateDirectory(full);
            string probe = Path.Combine(full, ".fanzi-write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

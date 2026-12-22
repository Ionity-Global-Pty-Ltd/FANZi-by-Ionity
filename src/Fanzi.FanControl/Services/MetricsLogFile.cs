using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Fanzi.FanControl.Services;

/// <summary>
/// v15: tiny helper around the daily JSONL metric files kept in the dedicated diagnostics folder
/// (network\network-YYYYMMDD.jsonl, gpu\gpu-YYYYMMDD.jsonl). One line per aggregate; old days are pruned
/// according to the configured retention. Reads never block the live writer (FileShare.ReadWrite).
/// </summary>
public static class MetricsLogFile
{
    private static readonly ConcurrentDictionary<string, DateTime> LastPruned = new(StringComparer.OrdinalIgnoreCase);

    public static string PathFor(string directory, string prefix, DateTime localDate) =>
        Path.Combine(directory, prefix + "-" + localDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".jsonl");

    /// <summary>Appends pre-serialised lines to the day file; prunes expired day files at most once per day per folder.</summary>
    public static void AppendLines(string directory, string prefix, DateTime localDate, IReadOnlyList<string> lines, int retentionDays, DateTime? localNow = null)
    {
        if (lines.Count == 0) return;
        try
        {
            Directory.CreateDirectory(directory);
            string path = PathFor(directory, prefix, localDate);
            var sb = new StringBuilder();
            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                sb.Append(line).Append('\n');
            }
            if (sb.Length == 0) return;
            File.AppendAllText(path, sb.ToString(), Encoding.UTF8);

            DateTime today = (localNow ?? DateTime.Now).Date;
            string key = directory + "|" + prefix;
            if (!LastPruned.TryGetValue(key, out DateTime last) || last != today)
            {
                LastPruned[key] = today;
                Prune(directory, prefix, today, retentionDays);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("MetricsLogFile: could not write " + prefix + " log", ex);
        }
    }

    /// <summary>Deletes prefix-YYYYMMDD.jsonl files older than the retention window.</summary>
    public static void Prune(string directory, string prefix, DateTime todayLocal, int retentionDays)
    {
        try
        {
            if (!Directory.Exists(directory)) return;
            int keep = Math.Clamp(retentionDays, DiagnosticsFolder.MinRetentionDays, DiagnosticsFolder.MaxRetentionDays);
            DateTime cutoff = todayLocal.Date.AddDays(-(keep - 1));
            foreach (string file in Directory.EnumerateFiles(directory, prefix + "-*.jsonl"))
            {
                if (!TryParseDate(file, prefix, out DateTime fileDate)) continue;
                if (fileDate >= cutoff) continue;
                try { File.Delete(file); } catch { }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("MetricsLogFile: prune failed", ex);
        }
    }

    /// <summary>Local dates that have a log file for <paramref name="prefix"/>, oldest first.</summary>
    public static IReadOnlyList<DateTime> AvailableDates(string directory, string prefix)
    {
        var dates = new List<DateTime>();
        try
        {
            if (!Directory.Exists(directory)) return dates;
            foreach (string file in Directory.EnumerateFiles(directory, prefix + "-*.jsonl"))
                if (TryParseDate(file, prefix, out DateTime d)) dates.Add(d);
        }
        catch { }
        dates.Sort();
        return dates;
    }

    /// <summary>All non-empty lines of the day file; empty when the file does not exist.</summary>
    public static IEnumerable<string> ReadLines(string directory, string prefix, DateTime localDate)
    {
        string path = PathFor(directory, prefix, localDate);
        if (!File.Exists(path)) yield break;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs, Encoding.UTF8);
        while (sr.ReadLine() is { } line)
            if (!string.IsNullOrWhiteSpace(line))
                yield return line;
    }

    internal static bool TryParseDate(string file, string prefix, out DateTime date)
    {
        date = default;
        string name = Path.GetFileNameWithoutExtension(file);
        string start = prefix + "-";
        if (!name.StartsWith(start, StringComparison.OrdinalIgnoreCase)) return false;
        string stamp = name[start.Length..];
        return DateTime.TryParseExact(stamp, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }
}

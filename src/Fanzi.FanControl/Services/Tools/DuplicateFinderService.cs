using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services.Tools;

public sealed record DuplicateScanProgress(int Percent, string Status);
public sealed record DuplicateFileGroup(int Index, string Hash, long SizeBytes, IReadOnlyList<string> Files);
public sealed record DuplicateScanResult(
    string Folder,
    bool IncludeSubfolders,
    long MinBytes,
    int FilesScanned,
    int DuplicateFiles,
    long WastedBytes,
    IReadOnlyList<DuplicateFileGroup> Groups,
    TimeSpan Duration);
public sealed record DuplicateCleanResult(int Moved, int Failed, string Destination, string Message);

/// <summary>
/// v15.0.8: Duplicate File Cleaner. Scans ONLY the folder the user chose (optionally its subfolders), groups by
/// size first and verifies identical files with SHA-256. Duplicates can be moved to a quarantine folder (reversible)
/// or permanently deleted only when the caller explicitly asks for it - FANZi never deletes without that choice.
/// </summary>
public sealed class DuplicateFinderService
{
    public const int MaxGroups = 500;

    public static Task<DuplicateScanResult> ScanAsync(
        string folder, bool includeSubfolders, long minBytes, IProgress<DuplicateScanProgress>? progress = null, CancellationToken ct = default)
    {
        return Task.Run(() => Scan(folder, includeSubfolders, minBytes, progress, ct), ct);
    }

    private static DuplicateScanResult Scan(
        string folder, bool includeSubfolders, long minBytes, IProgress<DuplicateScanProgress>? progress, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        string root = Path.GetFullPath(folder);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Folder not found: " + root);

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = includeSubfolders,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
            ReturnSpecialDirectories = false,
        };
        var bySize = new Dictionary<long, List<string>>();
        int scanned = 0;
        foreach (string file in Directory.EnumerateFiles(root, "*", options))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var fi = new FileInfo(file);
                if (fi.Length < minBytes) continue;
                scanned++;
                if (!bySize.TryGetValue(fi.Length, out var list)) bySize[fi.Length] = list = new List<string>();
                list.Add(file);
                if (scanned % 100 == 0) progress?.Report(new DuplicateScanProgress(20, $"Scanning files… {scanned} checked"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        var candidates = bySize.Where(kv => kv.Value.Count > 1).ToList();
        var groups = new List<DuplicateFileGroup>();
        long wasted = 0;
        int dupFiles = 0;
        int done = 0;
        foreach (var (size, files) in candidates)
        {
            ct.ThrowIfCancellationRequested();
            done++;
            int pct = candidates.Count > 0 ? 20 + (int)(done * 75.0 / candidates.Count) : 95;
            progress?.Report(new DuplicateScanProgress(pct, $"Hashing {files.Count} candidate(s) of {Format(size)}…"));
            var byHash = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in files)
            {
                ct.ThrowIfCancellationRequested();
                string? hash = TryHash(file);
                if (hash is null) continue;
                if (!byHash.TryGetValue(hash, out var same)) byHash[hash] = same = new List<string>();
                same.Add(file);
            }
            foreach (var (hash, same) in byHash.Where(kv => kv.Value.Count > 1).OrderByDescending(kv => kv.Key.Length))
            {
                if (groups.Count >= MaxGroups) break;
                var ordered = same.OrderBy(p => p.Length).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
                groups.Add(new DuplicateFileGroup(groups.Count + 1, hash, size, ordered));
                dupFiles += ordered.Count - 1;
                wasted += (ordered.Count - 1) * size;
            }
        }

        groups = groups.OrderByDescending(g => (g.Files.Count - 1) * g.SizeBytes).ToList();
        progress?.Report(new DuplicateScanProgress(100, $"Done — {groups.Count} duplicate group(s), {dupFiles} extra file(s), {Format(wasted)} reclaimable"));
        return new DuplicateScanResult(root, includeSubfolders, minBytes, scanned, dupFiles, wasted, groups, sw.Elapsed);
    }

    private static string? TryHash(string path)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch { return null; }
    }

    public static async Task<DuplicateCleanResult> MoveToQuarantineAsync(IEnumerable<string> paths, CancellationToken ct = default)
    {
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string dest = Path.Combine(DiagnosticsFolder.Root, "quarantine", "duplicates-" + stamp);
        Directory.CreateDirectory(dest);
        int moved = 0, failed = 0;
        foreach (string path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!File.Exists(path)) continue;
                // Preserve uniqueness inside the quarantine folder (same file name from different subfolders).
                string name = Path.GetFileName(path);
                string target = Path.Combine(dest, name);
                int n = 1;
                while (File.Exists(target))
                {
                    target = Path.Combine(dest, Path.GetFileNameWithoutExtension(name) + $" ({n++})" + Path.GetExtension(name));
                }
                File.Move(path, target);
                moved++;
            }
            catch { failed++; }
        }
        return new DuplicateCleanResult(moved, failed, dest, $"Moved {moved} duplicate file(s) to quarantine{(failed > 0 ? $" ({failed} failed — in use or access denied)" : "")}: {dest}");
    }

    public static (int Deleted, int Failed, long BytesFreed, string Message) DeletePermanently(IEnumerable<string> paths, CancellationToken ct = default)
    {
        int deleted = 0, failed = 0;
        long freed = 0;
        foreach (string path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!File.Exists(path)) continue;
                long len = new FileInfo(path).Length;
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
                deleted++; freed += len;
            }
            catch { failed++; }
        }
        return (deleted, failed, freed, $"Deleted {deleted} duplicate file(s), freed {Format(freed)}{(failed > 0 ? $" ({failed} failed)" : "")}");
    }

    internal static string Format(long bytes)
    {
        double v = Math.Max(0, bytes);
        if (v < 1024) return v.ToString("F0") + " B";
        if (v < 1024 * 1024) return (v / 1024).ToString("F1") + " KB";
        if (v < 1024L * 1024 * 1024) return (v / 1024 / 1024).ToString("F1") + " MB";
        return (v / 1024 / 1024 / 1024).ToString("F2") + " GB";
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services;

/// <summary>GPU board summary (temperature, fan, power, VRAM, utilisation) - the line printed by nvidia-smi.</summary>
public sealed record GpuSummary(
    double? TemperatureC,
    double? FanPercent,
    double? PowerW,
    double? MemoryUsedMb,
    double? MemoryTotalMb,
    double? GpuPercent,
    string? PState = null)
{
    /// <summary>"73.25 °C, 64 %, 179.07 W, 2699 MiB, 10240 MiB, 32 %" - same order as the nvidia-smi query.</summary>
    public static string FormatNvidiaLine(double? temp, double? fan, double? powerW, double? memUsedMb, double? memTotalMb, double? utilPercent)
    {
        static string F(double? v, string fmt) => v.HasValue ? v.Value.ToString(fmt, CultureInfo.InvariantCulture) : "N/A";
        string memUsed = memUsedMb.HasValue ? memUsedMb.Value.ToString("F0", CultureInfo.InvariantCulture) + " MiB" : "N/A";
        string memTotal = memTotalMb.HasValue ? memTotalMb.Value.ToString("F0", CultureInfo.InvariantCulture) + " MiB" : "N/A";
        return $"{F(temp, "F2")} \u00B0C, {F(fan, "F0")} %, {F(powerW, "F2")} W, {memUsed}, {memTotal}, {F(utilPercent, "F0")} %";
    }
}

/// <summary>One process using the GPU at one sample: GPU engine % (sum of engines) and VRAM in MB.</summary>
public sealed record GpuProcessReading(int Pid, string ProcessName, double GpuPercent, double DedicatedMb, double SharedMb);

/// <summary>One live GPU sample (board summary + processes), the raw input for history and the live panel.</summary>
public sealed record GpuUsageSample(DateTime TimeUtc, GpuSummary Summary, IReadOnlyList<GpuProcessReading> Processes);

/// <summary>One process aggregated over a GPU window: peak GPU %, VRAM and how long it held the GPU.</summary>
public sealed record GpuProcessUsageRow(
    int Pid,
    string ProcessName,
    double PeakGpuPercent,
    double PeakDedicatedMb,
    double PeakSharedMb,
    TimeSpan HeldDuration)
{
    public int HeldMinutes => (int)Math.Round(HeldDuration.TotalMinutes);
}

/// <summary>One minute on the GPU timeline (chart series).</summary>
public sealed record GpuMinutePoint(DateTime MinuteUtc, double GpuPercent, double MemoryUsedMb);

/// <summary>GPU usage for the last 60 minutes (live) or a saved day: who held the GPU, how long, and the curves.</summary>
public sealed record GpuUsageSnapshot(
    DateTime FromUtc,
    DateTime ToUtc,
    double PeakGpuPercent,
    double PeakMemoryUsedMb,
    double PeakTemperatureC,
    double PeakPowerW,
    double PeakFanPercent,
    double? MemoryTotalMb,
    int SampleMinutes,
    IReadOnlyList<GpuProcessUsageRow> Rows,
    IReadOnlyList<GpuMinutePoint> Timeline);

/// <summary>
/// v15: vendor-neutral GPU process sampler replacing the PowerShell vram_watch loop.
/// Uses the Windows performance counters Task Manager itself reads:
///   GPU Engine(*)\Utilization Percentage and GPU Process Memory(*)\Dedicated|Shared Usage
/// (instance name pid_1234_luid_..._eng_0_engtype_3D), so it works on NVIDIA, AMD and Intel without admin.
/// nvidia-smi, when installed, only enriches the board summary (temperature, fan, power, VRAM total).
/// </summary>
public sealed class GpuProcessSampler : IDisposable
{
    private static readonly Regex PidRegex = new(@"^pid_(\d+)_", RegexOptions.Compiled);
    private const string EngineCategory = "GPU Engine";
    private const string EngineCounter = "Utilization Percentage";
    private const string MemoryCategory = "GPU Process Memory";
    private const string AdapterMemoryCategory = "GPU Adapter Memory";

    private readonly Dictionary<string, PerformanceCounter> _engineCounters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (PerformanceCounter Dedicated, PerformanceCounter Shared)> _memoryCounters = new(StringComparer.Ordinal);
    private readonly Dictionary<int, (string Name, DateTime At)> _processNames = new();
    private readonly object _sync = new();
    private bool _engineCategoryChecked, _memoryCategoryChecked, _adapterCategoryChecked;
    private bool _hasEngineCategory, _hasMemoryCategory, _hasAdapterCategory;
    private DateTime _lastNvidiaSmiUtc = DateTime.MinValue;
    private GpuSummary? _lastNvidiaSummary;
    private bool _nvidiaSmiUnavailable;
    private bool _disposed;

    /// <summary>True when the Windows GPU performance counters are available on this machine.</summary>
    public bool CountersAvailable { get; private set; } = true;

    /// <summary>Optional override for tests: returns a summary instead of launching nvidia-smi.</summary>
    internal Func<GpuSummary?>? NvidiaSummaryOverride { get; set; }

    public GpuUsageSample Sample(DateTime utcNow)
    {
        if (!OperatingSystem.IsWindows() || _disposed)
            return new GpuUsageSample(utcNow, new GpuSummary(null, null, null, null, null, null), Array.Empty<GpuProcessReading>());

        var perPidUtil = new Dictionary<int, double>();
        var perEngineUtil = new Dictionary<string, double>();
        double totalDedicatedBytes = 0;
        var perPidDedicated = new Dictionary<int, double>();
        var perPidShared = new Dictionary<int, double>();

        lock (_sync)
        {
            // ── GPU Engine utilisation per process and per engine (Task Manager's source) ──
            if (TryEngineCategory())
            {
                try
                {
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (string instance in GetInstanceNames(EngineCategory))
                    {
                        seen.Add(instance);
                        if (!_engineCounters.TryGetValue(instance, out PerformanceCounter? counter))
                        {
                            try { counter = new PerformanceCounter(EngineCategory, EngineCounter, instance, readOnly: true); }
                            catch { continue; }
                            _engineCounters[instance] = counter;
                        }
                        double value;
                        try { value = counter.NextValue(); } catch { continue; }
                        if (value <= 0 || double.IsNaN(value)) continue;

                        Match m = PidRegex.Match(instance);
                        if (!m.Success || !int.TryParse(m.Groups[1].Value, out int pid) || pid <= 0) continue;
                        if (!perPidUtil.TryGetValue(pid, out double cur)) cur = 0;
                        perPidUtil[pid] = cur + value;

                        // Group by engine (luid + physical adapter + engine index) to get the overall GPU busy %.
                        string engineKey = EngineKey(instance);
                        perEngineUtil.TryGetValue(engineKey, out double e);
                        perEngineUtil[engineKey] = e + value;
                    }
                    DisposeMissing(_engineCounters, seen);
                }
                catch (Exception ex) { AppLog.Warn("GPU engine counters could not be read", ex); }
            }

            // ── GPU process memory: dedicated (VRAM) + shared ──
            if (TryMemoryCategory())
            {
                try
                {
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (string instance in GetInstanceNames(MemoryCategory))
                    {
                        seen.Add(instance);
                        Match m = PidRegex.Match(instance);
                        if (!m.Success || !int.TryParse(m.Groups[1].Value, out int pid) || pid <= 0) continue;
                        if (!_memoryCounters.TryGetValue(instance, out var pair))
                        {
                            try
                            {
                                pair = (new PerformanceCounter(MemoryCategory, "Dedicated Usage", instance, readOnly: true),
                                        new PerformanceCounter(MemoryCategory, "Shared Usage", instance, readOnly: true));
                            }
                            catch { continue; }
                            _memoryCounters[instance] = pair;
                        }
                        double ded = 0, sha = 0;
                        try { ded = pair.Dedicated.NextValue(); } catch { }
                        try { sha = pair.Shared.NextValue(); } catch { }
                        if (ded > 0) perPidDedicated[pid] = (perPidDedicated.TryGetValue(pid, out double d0) ? d0 : 0) + ded;
                        if (sha > 0) perPidShared[pid] = (perPidShared.TryGetValue(pid, out double s0) ? s0 : 0) + sha;
                    }
                    DisposeMissing(_memoryCounters, seen);
                }
                catch (Exception ex) { AppLog.Warn("GPU process memory counters could not be read", ex); }
            }
        }

        // Adapter-level dedicated VRAM fallback when nvidia-smi is absent.
        if (TryAdapterCategory())
        {
            try
            {
                var cat = new PerformanceCounterCategory(AdapterMemoryCategory);
                foreach (var inst in cat.ReadCategory()["Dedicated Usage"]?.Values)
                {
                    if (inst is InstanceData id && id.RawValue > 0) totalDedicatedBytes += id.RawValue;
                }
            }
            catch { }
        }

        double? overallGpu = perEngineUtil.Count > 0 ? Math.Clamp(perEngineUtil.Values.Max(), 0, 100) : null;

        // Processes = anything that used an engine, VRAM or shared GPU memory this sample.
        var pids = new HashSet<int>(perPidUtil.Keys);
        foreach (int pid in perPidDedicated.Keys) pids.Add(pid);
        foreach (int pid in perPidShared.Keys) pids.Add(pid);

        var processes = new List<GpuProcessReading>(pids.Count);
        foreach (int pid in pids)
        {
            double gpu = Math.Clamp(perPidUtil.TryGetValue(pid, out double g) ? g : 0, 0, 100);
            double dedMb = (perPidDedicated.TryGetValue(pid, out double d) ? d : 0) / 1048576.0;
            double shaMb = (perPidShared.TryGetValue(pid, out double s) ? s : 0) / 1048576.0;
            if (gpu < 0.05 && dedMb < 0.5 && shaMb < 0.5) continue;
            processes.Add(new GpuProcessReading(pid, ResolveProcessName(pid, utcNow), Math.Round(gpu, 1), Math.Round(dedMb, 1), Math.Round(shaMb, 1)));
        }
        processes = processes
            .OrderByDescending(p => p.DedicatedMb)
            .ThenByDescending(p => p.GpuPercent)
            .ThenBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase)
            .Take(40)
            .ToList();

        GpuSummary nvidia = ReadNvidiaSummary(utcNow);
        var summary = new GpuSummary(
            TemperatureC: nvidia.TemperatureC,
            FanPercent: nvidia.FanPercent,
            PowerW: nvidia.PowerW,
            MemoryUsedMb: nvidia.MemoryUsedMb ?? (totalDedicatedBytes > 0 ? Math.Round(totalDedicatedBytes / 1048576.0, 1) : null),
            MemoryTotalMb: nvidia.MemoryTotalMb,
            GpuPercent: nvidia.GpuPercent ?? overallGpu);

        return new GpuUsageSample(utcNow, summary, processes);
    }

    private bool TryEngineCategory()
    {
        if (_engineCategoryChecked) return _hasEngineCategory;
        _engineCategoryChecked = true;
        try { _hasEngineCategory = PerformanceCounterCategory.Exists(EngineCategory); }
        catch { _hasEngineCategory = false; }
        if (!_hasEngineCategory) CountersAvailable = false;
        return _hasEngineCategory;
    }

    private bool TryMemoryCategory()
    {
        if (_memoryCategoryChecked) return _hasMemoryCategory;
        _memoryCategoryChecked = true;
        try { _hasMemoryCategory = PerformanceCounterCategory.Exists(MemoryCategory); }
        catch { _hasMemoryCategory = false; }
        return _hasMemoryCategory;
    }

    private bool TryAdapterCategory()
    {
        if (_adapterCategoryChecked) return _hasAdapterCategory;
        _adapterCategoryChecked = true;
        try { _hasAdapterCategory = PerformanceCounterCategory.Exists(AdapterMemoryCategory); }
        catch { _hasAdapterCategory = false; }
        return _hasAdapterCategory;
    }

    private static string[] GetInstanceNames(string category)
    {
        try { return new PerformanceCounterCategory(category).GetInstanceNames(); }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>"pid_2044_luid_0x00000000_0x00012F1B_phys_0_eng_0_engtype_3D" -> "luid_.._phys_0_eng_0".</summary>
    private static string EngineKey(string instance)
    {
        int luid = instance.IndexOf("luid_", StringComparison.Ordinal);
        int engtype = instance.IndexOf("_engtype_", StringComparison.Ordinal);
        if (luid >= 0 && engtype > luid) return instance[luid..engtype];
        return instance;
    }

    private void DisposeMissing(Dictionary<string, PerformanceCounter> counters, HashSet<string> seen)
    {
        foreach (string key in counters.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            try { counters[key].Dispose(); } catch { }
            counters.Remove(key);
        }
    }

    private void DisposeMissing(Dictionary<string, (PerformanceCounter Dedicated, PerformanceCounter Shared)> counters, HashSet<string> seen)
    {
        foreach (string key in counters.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            try { counters[key].Dedicated.Dispose(); } catch { }
            try { counters[key].Shared.Dispose(); } catch { }
            counters.Remove(key);
        }
    }

    private string ResolveProcessName(int pid, DateTime now)
    {
        lock (_sync)
        {
            if (_processNames.TryGetValue(pid, out var cached) && now - cached.At < TimeSpan.FromSeconds(30))
                return cached.Name;
        }
        string name = "PID " + pid;
        try
        {
            using var p = Process.GetProcessById(pid);
            name = p.ProcessName;
        }
        catch { }
        lock (_sync)
        {
            _processNames[pid] = (name, now);
            // v15.0.7: prune stale PID cache entries (browser/GPU processes churn) so it never grows unbounded.
            if (_processNames.Count > 400)
            {
                foreach (int dead in _processNames.Where(kv => now - kv.Value.At > TimeSpan.FromSeconds(60)).Select(kv => kv.Key).Take(200).ToList())
                    _processNames.Remove(dead);
            }
        }
        return name;
    }

    // ── optional nvidia-smi enrichment (board temp / fan / power / VRAM total) ──
    private GpuSummary ReadNvidiaSummary(DateTime utcNow)
    {
        if (NvidiaSummaryOverride is { } custom) return custom() ?? new GpuSummary(null, null, null, null, null, null);
        if (_nvidiaSmiUnavailable) return new GpuSummary(null, null, null, null, null, null);
        lock (_sync)
        {
            // nvidia-smi is a process launch: at most once every 4 seconds.
            if (_lastNvidiaSummary is { } cached && utcNow - _lastNvidiaSmiUtc < TimeSpan.FromSeconds(4)) return cached;
        }

        GpuSummary result = new(null, null, null, null, null, null);
        try
        {
            var psi = new ProcessStartInfo("nvidia-smi",
                "--query-gpu=temperature.gpu,fan.speed,power.draw,memory.used,memory.total,utilization.gpu,pstate --format=csv,noheader,nounits")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var proc = Process.Start(psi);
            if (proc is null) { _nvidiaSmiUnavailable = true; return result; }
            string output = proc.StandardOutput.ReadToEnd();
            if (!proc.WaitForExit(2500)) { try { proc.Kill(); } catch { } }
            string? line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(line))
            {
                string[] parts = line.Split(',', StringSplitOptions.TrimEntries);
                if (parts.Length >= 6)
                {
                    static double? P(string? s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= 0 ? v : null;
                    string? pstate = parts.Length >= 7 && !parts[6].Equals("N/A", StringComparison.OrdinalIgnoreCase) && parts[6].Length > 0 ? parts[6] : null;
                    result = new GpuSummary(P(parts[0]), P(parts[1]), P(parts[2]), P(parts[3]), P(parts[4]), P(parts[5]), pstate);
                }
            }
        }
        catch
        {
            // No driver / nvidia-smi missing: vendor-neutral counters still cover utilisation + process VRAM.
            _nvidiaSmiUnavailable = true;
        }
        lock (_sync)
        {
            _lastNvidiaSmiUtc = utcNow;
            _lastNvidiaSummary = result;
        }
        return result;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var c in _engineCounters.Values) { try { c.Dispose(); } catch { } }
            foreach (var c in _memoryCounters.Values) { try { c.Dedicated.Dispose(); } catch { } try { c.Shared.Dispose(); } catch { } }
            _engineCounters.Clear();
            _memoryCounters.Clear();
        }
    }
}

/// <summary>
/// v15: GPU history recorder. Samples every 3 seconds through <see cref="GpuProcessSampler"/>, keeps the
/// current minute in memory and appends one JSONL row per process + one summary row per minute to
/// gpu\gpu-YYYYMMDD.jsonl in the dedicated diagnostics folder, plus a human-readable gpu\vram_watch.txt
/// block (same layout as the old PowerShell watch script). A process "held" the GPU in a minute when it
/// used >= 1 % of an engine or >= 10 MB of dedicated VRAM.
/// </summary>
public sealed class GpuUsageTracker : IDisposable
{
    public const string FilePrefix = "gpu";
    public const string VramWatchFileName = "vram_watch.txt";
    public const double ActiveGpuPercentThreshold = 1.0;
    public const double ActiveDedicatedMbThreshold = 10.0;
    public static readonly TimeSpan MaxRecentWindow = TimeSpan.FromMinutes(60);
    // v15 perf: 5 s sampling (was 3 s). Each sample reads ~700 Windows GPU counters + nvidia-smi (~0.5 s of
    // background work); 12 samples a minute still give accurate per-minute peaks for the history.
    public static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(5);

    private static readonly JsonSerializerOptions JsonOptions = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private static readonly Regex PidRegex = new(@"^pid_(\d+)_", RegexOptions.Compiled);

    private readonly GpuProcessSampler _sampler;
    private readonly object _sync = new();
    private readonly string? _directoryOverride;
    private readonly Func<DateTime> _utcNow;

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private DateTime _minuteUtc = DateTime.MinValue;
    private GpuMinuteAccumulator? _minute;
    private GpuUsageSample? _latest;
    private bool _disposed;
    private bool _sampling;

    public GpuUsageTracker(string? directoryOverride = null, Func<DateTime>? utcNow = null)
    {
        _directoryOverride = string.IsNullOrWhiteSpace(directoryOverride) ? null : directoryOverride;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _sampler = new GpuProcessSampler();
    }

    /// <summary>When false samples are still taken in memory (live panel works) but nothing is written to disk.</summary>
    public bool HistoryEnabled { get; set; } = true;

    /// <summary>Days of GPU day files to keep. 0 = follow <see cref="DiagnosticsFolder.RetentionDays"/>.</summary>
    public int RetentionDays { get; set; }

    public string Status { get; private set; } = "GPU tracking has not started.";

    public string Directory => _directoryOverride ?? DiagnosticsFolder.GpuDirectory;

    public string VramWatchFilePath => Path.Combine(Directory, VramWatchFileName);

    public DateTime? LastFlushUtc { get; private set; }

    /// <summary>Most recent raw sample (summary + live process list), or null before the first sample.</summary>
    public GpuUsageSample? Latest
    {
        get { lock (_sync) return _latest; }
    }

    public bool CounterSamplingAvailable => _sampler.CountersAvailable;

    private int EffectiveRetentionDays => RetentionDays > 0 ? RetentionDays : DiagnosticsFolder.RetentionDays;

    /// <summary>Starts the 3-second background sampling loop (idempotent).</summary>
    public void Start()
    {
        lock (_sync)
        {
            if (_disposed || _loopCts is not null) return;
            _loopCts = new CancellationTokenSource();
            CancellationToken token = _loopCts.Token;
            _loopTask = Task.Run(() => LoopAsync(token));
            Status = HistoryEnabled
                ? "Sampling GPU processes every 3 s - one row per minute is saved to the diagnostics folder."
                : "Sampling GPU processes every 3 s - history saving is OFF (live panel only).";
        }
    }

    /// <summary>Stops sampling and flushes the current minute.</summary>
    public void Stop()
    {
        CancellationTokenSource? cts;
        lock (_sync)
        {
            cts = _loopCts;
            _loopCts = null;
        }
        try { cts?.Cancel(); } catch { }
        try { _loopTask?.Wait(1500); } catch { }
        cts?.Dispose();
        lock (_sync)
        {
            if (!_disposed)
            {
                FlushMinuteLocked();
                Status = "GPU sampling stopped.";
            }
        }
    }

    // v15 perf: each sample reads ~700 Windows GPU counters + nvidia-smi (~0.5 s of CPU). When FANZi is
    // hidden in the tray with no overlay, sample every 30 s (VRAM Guard still gets a fresh sample every 30 s)
    // and wake immediately as soon as the main window or overlay becomes visible again.
    private static readonly TimeSpan BackgroundSampleInterval = TimeSpan.FromSeconds(30);

    private async Task LoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                bool fastWhenSampled = UiActivity.HasVisibleUi;
                long sampledAt = Stopwatch.GetTimestamp();
                try { SampleOnce(); }
                catch (Exception ex) { AppLog.Warn("GPU usage sample failed", ex); }

                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(250, ct).ConfigureAwait(false);
                    bool fast = UiActivity.HasVisibleUi;
                    if (fast && !fastWhenSampled) break; // UI just came back -> take a fresh sample now
                    TimeSpan due = fast ? SampleInterval : BackgroundSampleInterval;
                    if (Stopwatch.GetElapsedTime(sampledAt) >= due) break;
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Takes one sample, updates the live view and accumulates the current minute.</summary>
    internal GpuUsageSample SampleOnce()
    {
        GpuUsageSample sample;
        lock (_sync)
        {
            if (_disposed || _sampling) return _latest ?? new GpuUsageSample(_utcNow(), new GpuSummary(null, null, null, null, null, null), Array.Empty<GpuProcessReading>());
            _sampling = true;
        }
        try
        {
            sample = _sampler.Sample(_utcNow());
            lock (_sync)
            {
                AccumulateLocked(sample);
                _latest = sample;
            }
            return sample;
        }
        finally
        {
            lock (_sync) _sampling = false;
        }
    }

    private void AccumulateLocked(GpuUsageSample sample)
    {
        DateTime minute = TruncateToMinute(sample.TimeUtc);
        if (_minuteUtc == DateTime.MinValue)
        {
            _minuteUtc = minute;
            _minute = new GpuMinuteAccumulator { MinuteUtc = minute };
        }
        else if (minute != _minuteUtc)
        {
            FlushMinuteLocked();
            _minuteUtc = minute;
            _minute = new GpuMinuteAccumulator { MinuteUtc = minute };
        }
        GpuMinuteAccumulator acc = _minute ??= new GpuMinuteAccumulator { MinuteUtc = minute };

        GpuSummary s = sample.Summary;
        if (s.GpuPercent is double g) acc.MaxGpuPercent = Math.Max(acc.MaxGpuPercent ?? 0, g);
        if (s.MemoryUsedMb is double mu) acc.MaxMemoryUsedMb = Math.Max(acc.MaxMemoryUsedMb ?? 0, mu);
        if (s.MemoryTotalMb is double mt) acc.MemoryTotalMb = mt;
        if (s.TemperatureC is double t) acc.MaxTemperatureC = Math.Max(acc.MaxTemperatureC ?? 0, t);
        if (s.PowerW is double pw) acc.MaxPowerW = Math.Max(acc.MaxPowerW ?? 0, pw);
        if (s.FanPercent is double f) acc.MaxFanPercent = Math.Max(acc.MaxFanPercent ?? 0, f);

        foreach (GpuProcessReading p in sample.Processes)
        {
            if (p.GpuPercent < 0.05 && p.DedicatedMb < 0.5 && p.SharedMb < 0.5) continue;
            if (!acc.Processes.TryGetValue(p.Pid, out GpuProcessAccumulator? pa))
            {
                pa = new GpuProcessAccumulator { Pid = p.Pid };
                acc.Processes[p.Pid] = pa;
            }
            pa.Name = p.ProcessName;
            pa.PeakGpuPercent = Math.Max(pa.PeakGpuPercent, p.GpuPercent);
            pa.PeakDedicatedMb = Math.Max(pa.PeakDedicatedMb, p.DedicatedMb);
            pa.PeakSharedMb = Math.Max(pa.PeakSharedMb, p.SharedMb);
        }
    }

    private void FlushMinuteLocked()
    {
        if (_minute is null) return;
        try
        {
            if (HistoryEnabled)
            {
                GpuMinuteAccumulator acc = _minute;
                var lines = new List<string>();
                lines.Add(JsonSerializer.Serialize(new GpuLogRow
                {
                    T = acc.MinuteUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                    K = "s",
                    G = acc.MaxGpuPercent,
                    V = acc.MaxMemoryUsedMb,
                    Vt = acc.MemoryTotalMb,
                    Temp = acc.MaxTemperatureC,
                    Fan = acc.MaxFanPercent,
                    Pw = acc.MaxPowerW,
                }, JsonOptions));
                foreach (GpuProcessAccumulator p in acc.Processes.Values)
                {
                    if (p.PeakGpuPercent < 0.05 && p.PeakDedicatedMb < 0.5 && p.PeakSharedMb < 0.5) continue;
                    lines.Add(JsonSerializer.Serialize(new GpuLogRow
                    {
                        T = acc.MinuteUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                        K = "p",
                        Pid = p.Pid,
                        P = p.Name,
                        G = Math.Round(p.PeakGpuPercent, 1),
                        D = Math.Round(p.PeakDedicatedMb, 1),
                        S = Math.Round(p.PeakSharedMb, 1),
                    }, JsonOptions));
                }
                DateTime day = acc.MinuteUtc.ToLocalTime().Date;
                MetricsLogFile.AppendLines(Directory, FilePrefix, day, lines, EffectiveRetentionDays);
                AppendVramWatchLocked(acc);
                LastFlushUtc = _utcNow();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("GPU usage: flushing minute failed", ex);
        }
        _minute = null;
    }

    /// <summary>Appends one human-readable block in the same layout as the PowerShell vram_watch script.</summary>
    private void AppendVramWatchLocked(GpuMinuteAccumulator acc)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            string path = VramWatchFilePath;
            if (File.Exists(path) && new FileInfo(path).Length > 4 * 1024 * 1024)
            {
                try { File.Delete(path); } catch { }
            }
            var sb = new StringBuilder();
            DateTime local = acc.MinuteUtc.ToLocalTime();
            sb.Append("=== ").Append(local.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).AppendLine(" ===");
            sb.AppendLine(GpuSummary.FormatNvidiaLine(
                acc.MaxTemperatureC, acc.MaxFanPercent, acc.MaxPowerW, acc.MaxMemoryUsedMb, acc.MemoryTotalMb, acc.MaxGpuPercent));
            foreach (GpuProcessAccumulator p in acc.Processes.Values
                         .Where(p => p.PeakDedicatedMb >= 0.5 || p.PeakGpuPercent >= 0.5)
                         .OrderByDescending(p => p.PeakDedicatedMb)
                         .ThenByDescending(p => p.PeakGpuPercent)
                         .Take(10))
            {
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0,6:F0} MB | PID {1,-6} | {2}", p.PeakDedicatedMb, p.Pid, p.Name));
            }
            File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
        }
        catch (Exception ex)
        {
            AppLog.Warn("GPU usage: could not append vram_watch.txt", ex);
        }
    }

    // ────────────────────────────── snapshots ──────────────────────────────

    /// <summary>GPU usage for the last <paramref name="window"/> (capped at 60 minutes): disk rows + current minute.</summary>
    public GpuUsageSnapshot GetRecentSnapshot(TimeSpan window)
    {
        if (window <= TimeSpan.Zero) window = MaxRecentWindow;
        if (window > MaxRecentWindow) window = MaxRecentWindow;
        DateTime now = _utcNow();
        DateTime from = now - window;
        DateTime fromMinute = TruncateToMinute(from);
        List<GpuLogRow> rows;
        lock (_sync)
        {
            rows = ReadRows(fromMinute, now);
            if (_minute is { } acc && acc.MinuteUtc >= fromMinute)
            {
                AppendAccumulatorRows(rows, acc);
            }
        }
        return Aggregate(from, now, fromMinute, TruncateToMinute(now), rows, includeEmptyMinutes: true);
    }

    /// <summary>GPU usage for one local calendar day, rebuilt from gpu-YYYYMMDD.jsonl.</summary>
    public GpuUsageSnapshot GetHistorySnapshot(DateTime localDate)
    {
        DateTime fromUtc = localDate.Date.ToUniversalTime();
        DateTime toUtc = localDate.Date.AddDays(1).ToUniversalTime();
        DateTime fromMinute = TruncateToMinute(fromUtc);
        DateTime endMinute = TruncateToMinute(toUtc);
        List<GpuLogRow> rows = ReadRows(fromMinute, endMinute).Where(r => MinuteOf(r) < endMinute).ToList();
        return Aggregate(fromUtc, toUtc, fromMinute, endMinute.AddMinutes(-1), rows, includeEmptyMinutes: true);
    }

    public IReadOnlyList<DateTime> GetAvailableDates() => MetricsLogFile.AvailableDates(Directory, FilePrefix);

    internal static void AppendAccumulatorRows(List<GpuLogRow> rows, GpuMinuteAccumulator acc)
    {
        string stamp = acc.MinuteUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        rows.Add(new GpuLogRow
        {
            T = stamp, K = "s", G = acc.MaxGpuPercent, V = acc.MaxMemoryUsedMb, Vt = acc.MemoryTotalMb,
            Temp = acc.MaxTemperatureC, Fan = acc.MaxFanPercent, Pw = acc.MaxPowerW,
        });
        foreach (GpuProcessAccumulator p in acc.Processes.Values)
        {
            rows.Add(new GpuLogRow
            {
                T = stamp, K = "p", Pid = p.Pid, P = p.Name,
                G = Math.Round(p.PeakGpuPercent, 1), D = Math.Round(p.PeakDedicatedMb, 1), S = Math.Round(p.PeakSharedMb, 1),
            });
        }
    }

    private List<GpuLogRow> ReadRows(DateTime fromMinuteUtc, DateTime toMinuteUtc)
    {
        var rows = new List<GpuLogRow>();
        DateTime firstDay = fromMinuteUtc.ToLocalTime().Date;
        DateTime lastDay = toMinuteUtc.ToLocalTime().Date;
        if ((lastDay - firstDay).TotalDays > 31) lastDay = firstDay.AddDays(31);
        for (DateTime day = firstDay; day <= lastDay; day = day.AddDays(1))
        {
            foreach (string line in MetricsLogFile.ReadLines(Directory, FilePrefix, day))
            {
                GpuLogRow? row;
                try { row = JsonSerializer.Deserialize<GpuLogRow>(line, JsonOptions); }
                catch { continue; }
                if (row is null || string.IsNullOrWhiteSpace(row.T)) continue;
                DateTime minute = MinuteOf(row);
                if (minute == DateTime.MinValue || minute < fromMinuteUtc || minute > toMinuteUtc) continue;
                rows.Add(row);
            }
        }
        return rows;
    }

    private static DateTime MinuteOf(GpuLogRow row)
    {
        if (!DateTime.TryParse(row.T, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime minute))
            return DateTime.MinValue;
        return TruncateToMinute(minute);
    }

    /// <summary>
    /// Aggregates summary + process rows (max per minute - duplicates from a partial flush merge safely).
    /// </summary>
    internal static GpuUsageSnapshot Aggregate(DateTime fromUtc, DateTime toUtc, DateTime fromMinuteUtc, DateTime endMinuteUtc, List<GpuLogRow> rows, bool includeEmptyMinutes)
    {
        var summary = new Dictionary<DateTime, GpuMinuteSummary>();
        var procByMinute = new Dictionary<(DateTime Minute, int Pid), GpuProcMinute>();

        foreach (GpuLogRow row in rows)
        {
            DateTime minute = MinuteOf(row);
            if (minute < fromMinuteUtc || minute > endMinuteUtc) continue;
            if (row.K == "s")
            {
                if (!summary.TryGetValue(minute, out GpuMinuteSummary? s)) { s = new GpuMinuteSummary(); summary[minute] = s; }
                if (row.G is double g) s.Gpu = Math.Max(s.Gpu ?? 0, g);
                if (row.V is double v) s.MemoryUsed = Math.Max(s.MemoryUsed ?? 0, v);
                if (row.Vt is double vt) s.MemoryTotal = Math.Max(s.MemoryTotal ?? 0, vt);
                if (row.Temp is double t) s.Temp = Math.Max(s.Temp ?? 0, t);
                if (row.Fan is double f) s.Fan = Math.Max(s.Fan ?? 0, f);
                if (row.Pw is double pw) s.Power = Math.Max(s.Power ?? 0, pw);
            }
            else if (row.K == "p" && row.Pid is int pid && pid > 0)
            {
                var key = (minute, pid);
                if (!procByMinute.TryGetValue(key, out GpuProcMinute? p)) { p = new GpuProcMinute { Pid = pid }; procByMinute[key] = p; }
                if (!string.IsNullOrWhiteSpace(row.P)) p.Name = row.P!;
                p.Gpu = Math.Max(p.Gpu, row.G ?? 0);
                p.Dedicated = Math.Max(p.Dedicated, row.D ?? 0);
                p.Shared = Math.Max(p.Shared, row.S ?? 0);
            }
        }

        // Timeline: one point per minute in the window (0 when nothing was sampled).
        var timeline = new List<GpuMinutePoint>();
        DateTime cursor = fromMinuteUtc;
        int guard = 0;
        while (cursor <= endMinuteUtc && guard++ < 2000)
        {
            summary.TryGetValue(cursor, out GpuMinuteSummary? s);
            if (includeEmptyMinutes || s is not null)
                timeline.Add(new GpuMinutePoint(cursor, s?.Gpu ?? 0, s?.MemoryUsed ?? 0));
            cursor = cursor.AddMinutes(1);
        }

        // Per-process rows over the window.
        var procGroups = procByMinute.GroupBy(kv => kv.Key.Pid);
        var procRows = new List<GpuProcessUsageRow>();
        foreach (var grp in procGroups)
        {
            int heldMinutes = 0;
            double peakGpu = 0, peakDed = 0, peakSha = 0;
            string name = "PID " + grp.Key;
            foreach (var kv in grp)
            {
                GpuProcMinute p = kv.Value;
                if (!string.IsNullOrWhiteSpace(p.Name)) name = p.Name;
                peakGpu = Math.Max(peakGpu, p.Gpu);
                peakDed = Math.Max(peakDed, p.Dedicated);
                peakSha = Math.Max(peakSha, p.Shared);
                if (p.Gpu >= ActiveGpuPercentThreshold || p.Dedicated >= ActiveDedicatedMbThreshold) heldMinutes++;
            }
            procRows.Add(new GpuProcessUsageRow(grp.Key, name, Math.Round(peakGpu, 1), Math.Round(peakDed, 1), Math.Round(peakSha, 1), TimeSpan.FromMinutes(heldMinutes)));
        }
        procRows = procRows
            .OrderByDescending(r => r.HeldDuration)
            .ThenByDescending(r => r.PeakDedicatedMb)
            .ThenByDescending(r => r.PeakGpuPercent)
            .ThenBy(r => r.ProcessName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new GpuUsageSnapshot(
            FromUtc: fromUtc,
            ToUtc: toUtc,
            PeakGpuPercent: summary.Values.Select(s => s.Gpu ?? 0).DefaultIfEmpty(0).Max(),
            PeakMemoryUsedMb: summary.Values.Select(s => s.MemoryUsed ?? 0).DefaultIfEmpty(0).Max(),
            PeakTemperatureC: summary.Values.Select(s => s.Temp ?? 0).DefaultIfEmpty(0).Max(),
            PeakPowerW: summary.Values.Select(s => s.Power ?? 0).DefaultIfEmpty(0).Max(),
            PeakFanPercent: summary.Values.Select(s => s.Fan ?? 0).DefaultIfEmpty(0).Max(),
            MemoryTotalMb: summary.Values.Where(s => s.MemoryTotal is > 0).Select(s => s.MemoryTotal).Max(),
            SampleMinutes: summary.Count,
            Rows: procRows,
            Timeline: timeline);
    }

    private static DateTime TruncateToMinute(DateTime value)
    {
        DateTime utc = value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();
        long ticks = utc.Ticks - (utc.Ticks % TimeSpan.TicksPerMinute);
        return new DateTime(ticks, DateTimeKind.Utc);
    }

    /// <summary>Test hook: replaces nvidia-smi with a fixed summary so tests never launch a process.</summary>
    internal void SetNvidiaSummaryOverride(Func<GpuSummary?>? provider) => _sampler.NvidiaSummaryOverride = provider;

    /// <summary>Test hook: runs one accumulation/flush cycle without sampling hardware.</summary>
    internal GpuUsageSample InjectSampleForTests(GpuUsageSample sample)
    {
        lock (_sync)
        {
            AccumulateLocked(sample);
            _latest = sample;
        }
        return sample;
    }

    /// <summary>Test hook: flushes the current minute to disk.</summary>
    internal void FlushForTests()
    {
        lock (_sync) FlushMinuteLocked();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
        }
        Stop();
        lock (_sync)
        {
            _disposed = true;
            try { _sampler.Dispose(); } catch { }
        }
    }

    internal sealed class GpuMinuteAccumulator
    {
        public DateTime MinuteUtc;
        public double? MaxGpuPercent, MaxMemoryUsedMb, MemoryTotalMb, MaxTemperatureC, MaxFanPercent, MaxPowerW;
        public Dictionary<int, GpuProcessAccumulator> Processes { get; } = new();
    }

    internal sealed class GpuProcessAccumulator
    {
        public int Pid;
        public string Name = string.Empty;
        public double PeakGpuPercent, PeakDedicatedMb, PeakSharedMb;
    }

    private sealed class GpuMinuteSummary
    {
        public double? Gpu, MemoryUsed, MemoryTotal, Temp, Fan, Power;
    }

    private sealed class GpuProcMinute
    {
        public int Pid;
        public string Name = string.Empty;
        public double Gpu, Dedicated, Shared;
    }

    internal sealed class GpuLogRow
    {
        [JsonPropertyName("t")] public string T { get; set; } = string.Empty;
        [JsonPropertyName("k")] public string K { get; set; } = string.Empty;
        [JsonPropertyName("g")] public double? G { get; set; }
        [JsonPropertyName("v")] public double? V { get; set; }
        [JsonPropertyName("vt")] public double? Vt { get; set; }
        [JsonPropertyName("temp")] public double? Temp { get; set; }
        [JsonPropertyName("fan")] public double? Fan { get; set; }
        [JsonPropertyName("pw")] public double? Pw { get; set; }
        [JsonPropertyName("pid")] public int? Pid { get; set; }
        [JsonPropertyName("p")] public string? P { get; set; }
        [JsonPropertyName("d")] public double? D { get; set; }
        [JsonPropertyName("s")] public double? S { get; set; }
    }
}

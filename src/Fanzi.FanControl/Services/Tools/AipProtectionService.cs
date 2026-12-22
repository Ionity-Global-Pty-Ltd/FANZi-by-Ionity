using Fanzi.FanControl.Services;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services.Tools;

public enum AipSeverity
{
    Ok,
    Info,
    Warning,
    Critical,
}

/// <summary>One finding of the AiP protection run.</summary>
public sealed record AipFinding(
    string Area,
    AipSeverity Severity,
    string Title,
    string Detail,
    string Recommendation,
    bool Fixed,
    string? FixSummary)
{
    public string SeverityText => Fixed ? "FIXED" : Severity switch
    {
        AipSeverity.Critical => "CRITICAL",
        AipSeverity.Warning => "WARNING",
        AipSeverity.Info => "INFO",
        _ => "OK",
    };

    public string ColorHex => Fixed ? "#34D399" : Severity switch
    {
        AipSeverity.Critical => "#F87171",
        AipSeverity.Warning => "#FBBF24",
        AipSeverity.Info => "#38BDF8",
        _ => "#34D399",
    };
}

/// <summary>Live progress update: how far (Percent), where (StepTitle) and what it is doing (Message).</summary>
public sealed record AipProgressUpdate(
    double Percent,
    string StepId,
    string StepTitle,
    string Message,
    string? LogLine = null,
    bool IsStepCompleted = false);

/// <summary>Result of one AiP run.</summary>
public sealed record AipReport(
    DateTime StartedUtc,
    DateTime FinishedUtc,
    int HealthScore,
    string Verdict,
    string VerdictColor,
    bool DeepScanRan,
    bool Cancelled,
    IReadOnlyList<AipFinding> Findings,
    IReadOnlyList<string> FixesApplied,
    IReadOnlyList<string> LiveHolders,
    IReadOnlyList<string> StepsLog,
    string? ReportFilePath,
    bool DiagnosticsOnly = false)
{
    public string SummaryText => Cancelled
        ? "Stopped by user - nothing further was changed."
        : $"Finished in {(FinishedUtc - StartedUtc).TotalSeconds:F1} s - score {HealthScore}/100 ({Verdict}) - {FixesApplied.Count} fix{(FixesApplied.Count == 1 ? "" : "es")} applied";
}

/// <summary>Crash evidence summarised from the Windows System event log (read-only).</summary>
public sealed record AipCrashEvidence(
    int BugChecks,
    int KernelPowerEvents,
    int DriverResets,
    int WerDriverBlames,
    IReadOnlyList<string> SuspectedDrivers,
    IReadOnlyList<string> StopCodes,
    DateTime? LastCrashLocal,
    bool GpuDriverSuspect,
    string Summary);

/// <summary>Registry / boot hygiene snapshot (read-only).</summary>
public sealed record AipRegistrySnapshot(
    int? TdrDelay,
    int? TdrDdiDelay,
    int? CrashDumpEnabled,
    int? AutoReboot,
    bool RebootPending,
    bool WindowsUpdateRebootRequired,
    bool PendingFileRename,
    int StartupEntries);

/// <summary>One device / GPU from the device health query.</summary>
public sealed record AipDeviceInfo(string Kind, string Name, string Status, string DriverVersion, string DriverDate, int ProblemCode);

/// <summary>
/// AiP - Artificial Intelligence Protection by Ionity Global (v15).
/// One-button Windows protection run with live progress: crash forensics (BSOD, Kernel-Power 41, WER 1019,
/// display driver resets), driver &amp; device health, registry/boot hygiene (TDR, crash dump, pending reboot),
/// live GPU / disk I/O / network-connection / memory holders, then SAFE automatic repairs and an optional
/// deep Windows integrity pass (DISM component store + SFC system files).
/// It NEVER deletes files, dumps, caches or logs - every change is a setting or a repair command, and the
/// previous registry values are written into the saved report.
/// </summary>
public sealed class AipProtectionService
{
    // ── step table (weights are relative; the deep step is dropped when DeepScan is off) ──
    private static readonly (string Id, string Title, double Weight, bool DeepOnly)[] Steps =
    {
        ("snapshot", "System snapshot", 3, false),
        ("crashes", "Crash forensics (BSOD / Kernel-Power / WER / GPU resets)", 12, false),
        ("drivers", "Driver & device health", 12, false),
        ("registry", "Registry & boot hygiene", 10, false),
        ("live", "Live resource holders (GPU, disk, network, memory)", 15, false),
        ("repair", "Safe automatic repairs", 15, false),
        ("harden", "GPU / VRAM hardening (HAGS off, TDR 10 s, MPO off, transparency off, WU drivers blocked)", 14, false),
        ("deep", "Deep Windows integrity (DISM + SFC)", 25, true),
        ("verify", "Verification & report", 8, false),
    };

    private const string GraphicsDriversSubKey = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
    private const string CrashControlSubKey = @"SYSTEM\CurrentControlSet\Control\CrashControl";
    private const string CbsRebootKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending";
    private const string WuRebootKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired";
    private const string SessionManagerSubKey = @"SYSTEM\CurrentControlSet\Control\Session Manager";

    private static readonly Regex SysFileRegex = new(@"[A-Za-z0-9_\-\.]+\.sys\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex HexStopCodeRegex = new(@"0x[0-9A-Fa-f]{8}", RegexOptions.Compiled);

    private readonly ToolProcessRunner _runner = new();
    private readonly Func<DateTime> _localNow;
    private readonly string? _reportDirOverride;

    private sealed class FindingBuilder
    {
        public string Area = "";
        public AipSeverity Severity;
        public string Title = "";
        public string Detail = "";
        public string Recommendation = "";
        public string? FixId;
        public bool Fixed;
        public string? FixSummary;
    }

    public AipProtectionService(Func<DateTime>? localNow = null, string? reportDirOverride = null)
    {
        _localNow = localNow ?? (() => DateTime.Now);
        _reportDirOverride = string.IsNullOrWhiteSpace(reportDirOverride) ? null : reportDirOverride;
    }

    /// <summary>When true the DISM component-store check/repair and SFC /scannow run as well (can take 5-20 min).</summary>
    public bool DeepScan { get; set; } = true;

    /// <summary>
    /// When true AiP runs the GPU / VRAM hardening step ("HARDEN VRAM"): closes NVIDIA Overlay, sets
    /// HwSchMode=1, TdrDelay=10, TdrDdiDelay=10, DWM OverlayTestMode=5, EnableTransparency=0,
    /// ExcludeWUDriversInQualityUpdate=1, restarts explorer.exe and compares nvidia-smi before/after.
    /// </summary>
    public bool VramHardening { get; set; } = true;

    /// <summary>
    /// v15: read-only diagnostics scan - runs the crash / driver / registry / live-holder / DWM-signature checks
    /// and writes the report, but skips every repair, the VRAM hardening step and DISM/SFC. Nothing is changed.
    /// </summary>
    public bool DiagnosticsOnly { get; set; }

    /// <summary>Test/UI hook: when false the live GPU counter probe is skipped (deterministic tests).</summary>
    internal bool LiveGpuProbeEnabled { get; set; } = true;

    public async Task<AipReport> RunAsync(IProgress<AipProgressUpdate>? progress, CancellationToken ct)
    {
        DateTime started = _localNow();
        DateTime startedUtc = DateTime.UtcNow;
        var findings = new List<FindingBuilder>();
        var fixes = new List<string>();
        var liveHolders = new List<string>();
        var stepLog = new List<string>();
        bool cancelled = false;

        var active = Steps.Where(s => (!s.DeepOnly || DeepScan)
                                      && (s.Id != "harden" || VramHardening)
                                      && (!DiagnosticsOnly || (s.Id != "repair" && s.Id != "harden"))).ToList();
        double totalWeight = active.Sum(s => s.Weight);
        double doneWeight = 0;
        double Percent(double fractionInStep, string stepId)
        {
            var step = active.First(s => s.Id == stepId);
            double before = active.TakeWhile(s => s.Id != stepId).Sum(s => s.Weight);
            return Math.Clamp((before + step.Weight * Math.Clamp(fractionInStep, 0, 1)) / totalWeight * 100.0, 0, 100);
        }

        // Excluded steps (repair / harden in DiagnosticsOnly mode, harden when VramHardening is off, deep when
        // DeepScan is off) simply do not report - the percent maths only knows the active steps.
        void StepStart(string id)
        {
            var step = active.FirstOrDefault(s => s.Id == id);
            if (step.Id is null) return;
            progress?.Report(new AipProgressUpdate(Percent(0, id), id, step.Title, "Starting..."));
        }
        void StepLog(string id, string message, double fraction = -1)
        {
            var step = active.FirstOrDefault(s => s.Id == id);
            if (step.Id is null) return;
            stepLog.Add($"[{step.Title}] {message}");
            progress?.Report(new AipProgressUpdate(fraction >= 0 ? Percent(fraction, id) : Percent(0, id), id, step.Title, message, message));
        }
        void StepDone(string id, string message)
        {
            var step = active.FirstOrDefault(s => s.Id == id);
            if (step.Id is null) return;
            stepLog.Add($"[{step.Title}] DONE: {message}");
            progress?.Report(new AipProgressUpdate(Percent(1, id), id, step.Title, message, message, IsStepCompleted: true));
        }

        // ── 1. System snapshot ──────────────────────────────────────────────
        try
        {
            StepStart("snapshot");
            bool admin = IsElevated();
            string os = RuntimeInformation.OSDescription;
            TimeSpan uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
            string line = $"Windows: {os} · FANZi elevated: {(admin ? "yes" : "no")} · uptime {uptime.Days}d {uptime.Hours}h {uptime.Minutes}m";
            StepLog("snapshot", line);
            if (!admin)
                findings.Add(new FindingBuilder { Area = "System", Severity = AipSeverity.Info, Title = "FANZi is not running elevated", Detail = "Repairs such as DISM/SFC, PnP rescan and registry fixes need administrator rights. The installed FANZi runs elevated; portable builds may not.", Recommendation = "Run FANZi as administrator for full AiP repair power." });
            else
                findings.Add(new FindingBuilder { Area = "System", Severity = AipSeverity.Ok, Title = "FANZi is running elevated", Detail = line, Recommendation = "No action needed." });
            StepDone("snapshot", "System snapshot captured.");
        }
        catch (Exception ex) { StepDone("snapshot", "Snapshot failed: " + ex.Message); }
        ct.ThrowIfCancellationRequested();

        // ── 2. Crash forensics ──────────────────────────────────────────────
        AipCrashEvidence evidence = new(0, 0, 0, 0, Array.Empty<string>(), Array.Empty<string>(), null, false, "No crash events in the last 14 days.");
        try
        {
            StepStart("crashes");
            StepLog("crashes", "Reading System event log (IDs 41 Kernel-Power, 1001/1019 WER, 4101 Display TDR, 153 nvlddmkm)...");
            string json = await QueryCrashEventsJsonAsync(ct).ConfigureAwait(false);
            evidence = ParseCrashEvents(json);
            StepLog("crashes", evidence.Summary, 0.6);

            if (evidence.SuspectedDrivers.Count > 0)
            {
                bool gpu = evidence.GpuDriverSuspect;
                findings.Add(new FindingBuilder
                {
                    Area = "Crashes",
                    Severity = AipSeverity.Critical,
                    Title = (gpu ? "GPU driver crash evidence: " : "Driver crash evidence: ") + string.Join(", ", evidence.SuspectedDrivers),
                    Detail = evidence.Summary + (evidence.StopCodes.Count > 0 ? $" · bugcheck {string.Join(", ", evidence.StopCodes)}" : ""),
                    Recommendation = gpu
                        ? "Update / clean-install the GPU driver from the vendor, run AiP's Plug-and-Play rescan and TDR timeout fix, and check GPU temperatures & PSU cables. Avoid GPU overclocks until stable."
                        : "Update the blamed driver from the vendor, run Windows Update and AiP's Plug-and-Play rescan.",
                    FixId = "gpu-rescan",
                });
            }
            if (evidence.BugChecks > 0 && evidence.SuspectedDrivers.Count == 0)
            {
                string codes = evidence.StopCodes.Count > 0 ? string.Join(", ", evidence.StopCodes.Select(c => BsodCrashAnalyzerService.TranslateStopCode(c).StopLabel)) : "unknown stop code";
                findings.Add(new FindingBuilder
                {
                    Area = "Crashes",
                    Severity = AipSeverity.Critical,
                    Title = $"{evidence.BugChecks} blue screen{(evidence.BugChecks == 1 ? "" : "s")} in the last 14 days",
                    Detail = $"{evidence.Summary} · {codes}",
                    Recommendation = "Run the Deep Windows integrity pass (DISM + SFC), update chipset/GPU/storage drivers and check RAM with Windows Memory Diagnostic.",
                });
            }
            if (evidence.KernelPowerEvents > 0)
            {
                findings.Add(new FindingBuilder
                {
                    Area = "Crashes",
                    Severity = AipSeverity.Warning,
                    Title = $"{evidence.KernelPowerEvents} unexpected shutdown / reboot event{(evidence.KernelPowerEvents == 1 ? "" : "s")} (Kernel-Power 41)",
                    Detail = "Windows did not shut down cleanly. Often caused by a bugcheck (auto-reboot), PSU/power loss, or a hard reset while the GPU driver was hung.",
                    Recommendation = "If no bugcheck exists for those times, check PSU cables, disable Fast Startup, and make sure crash dumps are enabled so the next event can be analysed.",
                    FixId = "crash-dump",
                });
            }
            if (evidence.DriverResets > 0)
            {
                findings.Add(new FindingBuilder
                {
                    Area = "Crashes",
                    Severity = AipSeverity.Warning,
                    Title = $"{evidence.DriverResets} display driver reset{(evidence.DriverResets == 1 ? "" : "s")} (TDR / nvlddmkm events)",
                    Detail = "The GPU driver stopped responding and was reset by Windows. Long shader/compile stalls under a short TDR timeout are a common trigger.",
                    Recommendation = "Raise the TDR timeout with the AiP fix below, update the GPU driver, and lower/remove GPU overclocks.",
                });
            }
            if (evidence.BugChecks == 0 && evidence.KernelPowerEvents == 0 && evidence.DriverResets == 0)
                findings.Add(new FindingBuilder { Area = "Crashes", Severity = AipSeverity.Ok, Title = "No crashes in the last 14 days", Detail = evidence.Summary, Recommendation = "No action needed." });
            else
                StepLog("crashes", $"Found {evidence.BugChecks} bugcheck(s), {evidence.KernelPowerEvents} Kernel-Power 41, {evidence.DriverResets} driver reset event(s).", 0.95);
            StepDone("crashes", evidence.Summary);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { StepDone("crashes", "Crash scan failed: " + ex.Message); }
        ct.ThrowIfCancellationRequested();

        // ── 3. Driver & device health ───────────────────────────────────────
        List<AipDeviceInfo> devices = new();
        int problemDevices = 0;
        try
        {
            StepStart("drivers");
            StepLog("drivers", "Checking video controllers, Plug-and-Play problem devices and GPU kernel services...");
            devices = await QueryDevicesAsync(ct).ConfigureAwait(false);
            var gpus = devices.Where(d => d.Kind == "gpu").ToList();
            var problems = devices.Where(d => d.Kind != "service" && (d.ProblemCode != 0 || (d.Status.Length > 0 && !d.Status.Equals("OK", StringComparison.OrdinalIgnoreCase)))).ToList();
            var services = devices.Where(d => d.Kind == "service").ToList();
            problemDevices = problems.Count;

            foreach (var gpu in gpus)
            {
                string detail = $"{gpu.Name} · driver {gpu.DriverVersion} ({gpu.DriverDate}) · status {gpu.Status} · problem code {gpu.ProblemCode}";
                StepLog("drivers", "GPU: " + detail, 0.4);
                bool bad = gpu.ProblemCode != 0;
                findings.Add(new FindingBuilder
                {
                    Area = "Drivers",
                    Severity = bad ? AipSeverity.Critical : AipSeverity.Ok,
                    Title = (bad ? "GPU has a device problem: " : "GPU driver present: ") + gpu.Name,
                    Detail = detail,
                    Recommendation = bad
                        ? "Run the Plug-and-Play rescan fix, then reinstall the GPU driver from NVIDIA/AMD/Intel."
                        : "Keep the GPU driver current; 1-2 releases behind is fine if the system is stable.",
                    FixId = bad ? "gpu-rescan" : null,
                });
            }
            if (gpus.Count == 0)
                findings.Add(new FindingBuilder { Area = "Drivers", Severity = AipSeverity.Info, Title = "No video controller reported", Detail = "Win32_VideoController returned no GPUs (virtual machine or restricted WMI?).", Recommendation = "Check drivers with Windows Update if this is unexpected." });

            // Microsoft signature of the desktop window manager (matches the manual "DWM SIGNATURE" scan).
            string dwmSig = await QueryDwmSignatureAsync(ct).ConfigureAwait(false);
            StepLog("drivers", "DWM signature: " + dwmSig, 0.65);
            bool dwmValid = dwmSig.Equals("Valid", StringComparison.OrdinalIgnoreCase);
            findings.Add(new FindingBuilder
            {
                Area = "Drivers",
                Severity = dwmValid ? AipSeverity.Ok : dwmSig.Equals("unknown", StringComparison.OrdinalIgnoreCase) ? AipSeverity.Info : AipSeverity.Warning,
                Title = "DWM signature: " + dwmSig,
                Detail = "Get-AuthenticodeSignature on %WINDIR%\\System32\\dwm.exe - the desktop window manager composites the desktop and holds GPU/VRAM for every window.",
                Recommendation = dwmValid ? "No action needed." : "DWM is not reporting a valid Microsoft signature - run the Deep pass (DISM + SFC) and check for shell-replacement or unsigned visual tweak tools.",
            });

            if (problems.Count > 0)
            {
                string names = string.Join("; ", problems.Take(5).Select(p => $"{p.Name} (code {p.ProblemCode})"));
                findings.Add(new FindingBuilder
                {
                    Area = "Drivers",
                    Severity = AipSeverity.Warning,
                    Title = $"{problems.Count} Plug-and-Play device{(problems.Count == 1 ? "" : "s")} reporting a problem",
                    Detail = names,
                    Recommendation = "AiP runs pnputil /scan-devices to re-bind waiting hardware. Devices still flagged afterwards usually need a vendor driver or are unused/disabled.",
                    FixId = "gpu-rescan",
                });
            }
            else
                findings.Add(new FindingBuilder { Area = "Drivers", Severity = AipSeverity.Ok, Title = "No Plug-and-Play device problems", Detail = "Every present Plug-and-Play device reports status OK.", Recommendation = "No action needed." });

            foreach (var svc in services.Where(s => s.Status.Length > 0 && !s.Status.Equals("Running", StringComparison.OrdinalIgnoreCase)))
                findings.Add(new FindingBuilder { Area = "Drivers", Severity = AipSeverity.Warning, Title = $"GPU kernel service '{svc.Name}' is {svc.Status}", Detail = "The graphics kernel service is not running, so the GPU may be on the basic Microsoft display adapter.", Recommendation = "Reinstall the GPU driver and restart Windows.", FixId = "gpu-rescan" });

            StepDone("drivers", $"Checked {gpus.Count} GPU(s), {problems.Count} problem device(s), {services.Count} GPU service(s).");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { StepDone("drivers", "Device check failed: " + ex.Message); }
        ct.ThrowIfCancellationRequested();

        // ── 4. Registry & boot hygiene ──────────────────────────────────────
        AipRegistrySnapshot reg = new(null, null, null, null, false, false, false, 0);
        bool needTdrFix = false;
        bool needDumpFix = false;
        try
        {
            StepStart("registry");
            StepLog("registry", "Reading TDR graphics settings, crash-dump policy, pending-reboot flags and startup entries (read-only)...");
            reg = ReadRegistrySnapshot();

            if (evidence.GpuDriverSuspect || evidence.DriverResets > 0)
            {
                int tdr = reg.TdrDelay ?? 2;
                int tdrDdi = reg.TdrDdiDelay ?? 5;
                bool shortTimeout = tdr < 10 || tdrDdi < 10;
                if (shortTimeout)
                {
                    needTdrFix = true;
                    findings.Add(new FindingBuilder
                    {
                        Area = "Registry",
                        Severity = AipSeverity.Warning,
                        Title = "GPU TDR recovery timeout is short for this crash pattern",
                        Detail = $"TdrDelay = {(reg.TdrDelay.HasValue ? reg.TdrDelay.Value + " s" : "not set (Windows default 2 s)")}, TdrDdiDelay = {(reg.TdrDdiDelay.HasValue ? reg.TdrDdiDelay.Value + " s" : "not set (Windows default 5 s)")}. With GPU driver resets / nvlddmkm crashes recorded, a longer timeout gives the GPU time to recover instead of faulting.",
                        Recommendation = "AiP sets TdrDelay = 10 s and TdrDdiDelay = 10 s under HKLM\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers. A restart is required. The previous values are saved in the AiP report.",
                        FixId = "tdr",
                    });
                }
                else
                    findings.Add(new FindingBuilder { Area = "Registry", Severity = AipSeverity.Ok, Title = "GPU TDR timeout already generous", Detail = $"TdrDelay = {tdr} s, TdrDdiDelay = {tdrDdi} s.", Recommendation = "No change needed." });
            }
            else
            {
                findings.Add(new FindingBuilder { Area = "Registry", Severity = AipSeverity.Info, Title = "GPU TDR timeout: default", Detail = $"TdrDelay = {(reg.TdrDelay.HasValue ? reg.TdrDelay.Value + " s" : "Windows default 2 s")}. No GPU driver reset evidence, so AiP leaves it untouched.", Recommendation = "No action needed." });
            }

            if ((reg.CrashDumpEnabled ?? 7) == 0 && (evidence.BugChecks > 0 || evidence.KernelPowerEvents > 0))
            {
                needDumpFix = true;
                findings.Add(new FindingBuilder
                {
                    Area = "Registry",
                    Severity = AipSeverity.Warning,
                    Title = "Crash dumps are disabled while crashes are occurring",
                    Detail = "CrashControl\\CrashDumpEnabled = 0, so Windows cannot record why the next bugcheck happens.",
                    Recommendation = "AiP enables automatic memory dumps (CrashDumpEnabled = 7, AutoReboot = 0 so you can read the blue-screen code) and keeps existing dump files untouched.",
                    FixId = "crash-dump",
                });
            }
            else
                findings.Add(new FindingBuilder { Area = "Registry", Severity = AipSeverity.Ok, Title = "Crash dump policy is enabled", Detail = $"CrashDumpEnabled = {(reg.CrashDumpEnabled ?? 7)} (3 = small memory dump, 7 = automatic memory dump), AutoReboot = {(reg.AutoReboot ?? 1)}.", Recommendation = "No action needed." });

            if (reg.RebootPending || reg.WindowsUpdateRebootRequired || reg.PendingFileRename)
                findings.Add(new FindingBuilder { Area = "Registry", Severity = AipSeverity.Info, Title = "A restart is pending", Detail = $"{reg.RebootPending switch { true => "CBS RebootPending flag set; ", false => "" }}{reg.WindowsUpdateRebootRequired switch { true => "Windows Update RebootRequired; ", false => "" }}{reg.PendingFileRename switch { true => "PendingFileRenameOperations queued; ", false => "" }}some fixes only take effect after a restart.", Recommendation = "Restart when convenient - AiP does not force a reboot." });
            findings.Add(new FindingBuilder { Area = "Registry", Severity = AipSeverity.Info, Title = $"{reg.StartupEntries} startup/Run entr{(reg.StartupEntries == 1 ? "y" : "ies")} (informational)", Detail = "Read from HKCU/HKLM Run and RunOnce. AiP never removes startup entries automatically.", Recommendation = "Review them in Tasks -> Startup Apps if you want a faster boot." });

            StepLog("registry", $"TdrDelay={(reg.TdrDelay?.ToString(CultureInfo.InvariantCulture) ?? "default")} TdrDdiDelay={(reg.TdrDdiDelay?.ToString(CultureInfo.InvariantCulture) ?? "default")} CrashDumpEnabled={(reg.CrashDumpEnabled?.ToString(CultureInfo.InvariantCulture) ?? "unset")} RebootPending={reg.RebootPending || reg.WindowsUpdateRebootRequired || reg.PendingFileRename} StartupEntries={reg.StartupEntries}", 0.7);
            StepDone("registry", "Registry & boot hygiene checked (read-only).");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { StepDone("registry", "Registry check failed: " + ex.Message); }
        ct.ThrowIfCancellationRequested();

        // ── 5. Live resource holders ────────────────────────────────────────
        double memoryLoadPercent = -1;
        List<(int Pid, string Name, double Mb)> topMemory = new();
        IReadOnlyList<(string Name, double BytesPerSec)> topDisk = Array.Empty<(string, double)>();
        List<(int Pid, string Name, int Connections)> topConnections = new();
        try
        {
            StepStart("live");
            StepLog("live", "Sampling GPU engine/VRAM owners (3 s window), top disk I/O processes, established TCP connections per process and memory pressure...", 0.15);

            // GPU (same Windows counters as the GPU monitor panel).
            if (LiveGpuProbeEnabled && OperatingSystem.IsWindows())
            {
                try
                {
                    using var sampler = new GpuProcessSampler();
                    GpuUsageSample sample = await Task.Run(() => sampler.Sample(DateTime.UtcNow), ct).ConfigureAwait(false);
                    string summary = GpuSummary.FormatNvidiaLine(sample.Summary.TemperatureC, sample.Summary.FanPercent, sample.Summary.PowerW, sample.Summary.MemoryUsedMb, sample.Summary.MemoryTotalMb, sample.Summary.GpuPercent);
                    var topGpu = sample.Processes.Take(5).Select(p => $"{p.ProcessName} {p.DedicatedMb:F0} MB / {p.GpuPercent:F1}%").ToList();
                    string gpuLine = "GPU: " + summary + (topGpu.Count > 0 ? " - holders: " + string.Join(", ", topGpu) : "");
                    liveHolders.Add(gpuLine);
                    StepLog("live", gpuLine, 0.4);
                    if ((sample.Summary.GpuPercent ?? 0) >= 90)
                        findings.Add(new FindingBuilder { Area = "Live", Severity = AipSeverity.Info, Title = $"GPU is busy ({sample.Summary.GpuPercent:F0}%)", Detail = gpuLine, Recommendation = "If you are not gaming or rendering, check the holders above in Tasks -> GPU Monitor." });
                    if (sample.Processes.Count > 0 && sample.Processes[0].DedicatedMb > 0)
                    {
                        var holder = sample.Processes[0];
                        if (holder.ProcessName.Equals("System", StringComparison.OrdinalIgnoreCase) || holder.DedicatedMb >= 4000)
                            findings.Add(new FindingBuilder { Area = "Live", Severity = AipSeverity.Info, Title = $"Largest VRAM holder: {holder.ProcessName} ({holder.DedicatedMb:F0} MB)", Detail = gpuLine, Recommendation = "Large VRAM use is normal for browsers, games and creative apps; close it if the GPU is under pressure." });
                    }
                }
                catch (Exception ex) { StepLog("live", "GPU probe unavailable: " + ex.Message, 0.4); }
            }
            ct.ThrowIfCancellationRequested();

            // Disk I/O hogs (performance counters, 0.7 s delta).
            StepLog("live", "Measuring disk I/O per process (0.7 s delta)...", 0.45);
            topDisk = await SampleDiskIoAsync(ct).ConfigureAwait(false);
            if (topDisk.Count > 0)
            {
                string diskLine = "DISK I/O: " + string.Join(", ", topDisk.Select(d => $"{d.Name} {d.BytesPerSec / 1048576.0:F1} MB/s"));
                liveHolders.Add(diskLine);
                StepLog("live", diskLine, 0.6);
                if (topDisk[0].BytesPerSec > 20 * 1048576)
                    findings.Add(new FindingBuilder { Area = "Live", Severity = AipSeverity.Warning, Title = $"Heavy disk I/O: {topDisk[0].Name} ({topDisk[0].BytesPerSec / 1048576.0:F1} MB/s)", Detail = diskLine, Recommendation = "Pause the sync/backup/download if the PC feels slow. AiP never deletes files or caches to 'fix' disk load." });
            }
            else
                StepLog("live", "Disk I/O counters unavailable on this system.", 0.6);

            // Network connections per process (iphlpapi GetExtendedTcpTable, no PowerShell).
            StepLog("live", "Counting established TCP connections per process...", 0.65);
            topConnections = await Task.Run(() => SampleConnections(), ct).ConfigureAwait(false);
            if (topConnections.Count > 0)
            {
                string netLine = "NETWORK: " + string.Join(", ", topConnections.Select(c => $"{c.Name} {c.Connections} conns")) + $" (total {topConnections.Sum(c => c.Connections)})";
                liveHolders.Add(netLine);
                StepLog("live", netLine, 0.8);
            }
            else
                StepLog("live", "No established TCP connections found.", 0.8);

            // Memory pressure + top consumers.
            memoryLoadPercent = ReadMemoryLoadPercent();
            topMemory = await Task.Run(() => SampleTopMemory(), ct).ConfigureAwait(false);
            if (topMemory.Count > 0)
            {
                string memLine = (memoryLoadPercent >= 0 ? $"MEMORY: {memoryLoadPercent:F0}% committed - top: " : "MEMORY: top: ") +
                                 string.Join(", ", topMemory.Select(m => $"{m.Name} {m.Mb:F0} MB"));
                liveHolders.Add(memLine);
                StepLog("live", memLine, 0.95);
                if (memoryLoadPercent >= 85)
                    findings.Add(new FindingBuilder { Area = "Live", Severity = AipSeverity.Warning, Title = $"Memory pressure ({memoryLoadPercent:F0}% committed)", Detail = memLine, Recommendation = "AiP trims the working sets of the largest reclaimable processes (pages reload from disk on demand; no data is lost or deleted).", FixId = "ram-trim" });
                else
                    findings.Add(new FindingBuilder { Area = "Live", Severity = AipSeverity.Ok, Title = memoryLoadPercent >= 0 ? $"Memory pressure normal ({memoryLoadPercent:F0}% committed)" : "Memory pressure normal", Detail = memLine, Recommendation = "No action needed." });
            }
            StepDone("live", $"Live holders sampled: {liveHolders.Count} categories.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { StepDone("live", "Live sampling failed: " + ex.Message); }
        ct.ThrowIfCancellationRequested();

        // ── 6. Safe automatic repairs (no file deletions) ───────────────────
        if (!DiagnosticsOnly)
        {
        try
        {
            StepStart("repair");
            int fixesBefore = fixes.Count;

            bool needRescan = findings.Any(f => f.FixId == "gpu-rescan" && !f.Fixed);
            if (needRescan)
            {
                StepLog("repair", "Running Plug-and-Play rescan (pnputil /scan-devices) to bind waiting or faulted devices...", 0.1);
                var pnp = await _runner.RunAsync(new ToolCommand("AiP Plug-and-Play rescan", "pnputil.exe", "/scan-devices"), null, ct).ConfigureAwait(false);
                string pnpSummary = pnp.Succeeded
                    ? "Plug-and-Play rescan completed (pnputil /scan-devices, exit 0)."
                    : $"pnputil /scan-devices did not complete cleanly: {pnp.ErrorSummary ?? "exit " + pnp.ExitCode}";
                foreach (var f in findings.Where(f => f.FixId == "gpu-rescan" && !f.Fixed))
                {
                    f.Fixed = pnp.Succeeded;
                    f.FixSummary = pnpSummary;
                }
                if (pnp.Succeeded) { fixes.Add("GPU / device rescan: pnputil /scan-devices"); StepLog("repair", pnpSummary, 0.3); }
                else StepLog("repair", pnpSummary, 0.3);
            }
            ct.ThrowIfCancellationRequested();

            if (needTdrFix)
            {
                StepLog("repair", "Raising GPU TDR timeout (TdrDelay = 10 s, TdrDdiDelay = 10 s) with previous values recorded in the report...", 0.45);
                string result = SetTdrTimeout(10, 10);
                var tdrFindings = findings.Where(f => f.FixId == "tdr").ToList();
                bool ok = result.StartsWith("OK", StringComparison.Ordinal);
                foreach (var f in tdrFindings) { f.Fixed = ok; f.FixSummary = result; }
                if (ok) fixes.Add("Registry: TdrDelay/TdrDdiDelay raised (restart required)");
                StepLog("repair", result, 0.6);
            }

            if (needDumpFix)
            {
                StepLog("repair", "Enabling automatic memory dumps and disabling silent auto-reboot (no files touched)...", 0.65);
                string result = EnableCrashDumps();
                bool ok = result.StartsWith("OK", StringComparison.Ordinal);
                foreach (var f in findings.Where(f => f.FixId == "crash-dump" && !f.Fixed)) { f.Fixed = ok; f.FixSummary = result; }
                if (ok) fixes.Add("Registry: crash dumps enabled (CrashDumpEnabled = 7) and AutoReboot = 0");
                StepLog("repair", result, 0.75);
            }
            ct.ThrowIfCancellationRequested();

            if (findings.Any(f => f.FixId == "ram-trim" && !f.Fixed))
            {
                StepLog("repair", "Trimming working sets of the largest reclaimable processes...", 0.8);
                string result = await TrimWorkingSetsAsync(topMemory, ct).ConfigureAwait(false);
                bool ok = result.StartsWith("OK", StringComparison.Ordinal);
                foreach (var f in findings.Where(f => f.FixId == "ram-trim" && !f.Fixed)) { f.Fixed = ok; f.FixSummary = result; }
                if (ok) fixes.Add("Memory: working sets trimmed - " + result);
                StepLog("repair", result, 0.9);
            }

            // DNS only gets flushed when resolution is actually failing (cache fix, nothing is deleted).
            StepLog("repair", "Testing DNS resolution...", 0.92);
            bool dnsOk = await DnsResolvesAsync(ct).ConfigureAwait(false);
            if (!dnsOk)
            {
                StepLog("repair", "DNS resolution failed - flushing the resolver cache (ipconfig /flushdns)...", 0.95);
                var flush = await _runner.RunAsync(new ToolCommand("AiP DNS cache flush", "ipconfig.exe", "/flushdns"), null, ct).ConfigureAwait(false);
                bool resolved = await DnsResolvesAsync(ct).ConfigureAwait(false);
                findings.Add(new FindingBuilder { Area = "Network", Severity = resolved ? AipSeverity.Ok : AipSeverity.Warning, Title = resolved ? "DNS resolution restored after cache flush" : "DNS resolution is failing", Detail = resolved ? "The resolver cache was stale; flushing it restored name resolution." : "A public hostname could not be resolved even after ipconfig /flushdns. Check the adapter, router or VPN DNS settings.", Recommendation = resolved ? "No action needed." : "Check DNS servers in Network settings or your VPN/DNS filter." , Fixed = resolved && flush.Succeeded, FixSummary = resolved ? "ipconfig /flushdns" : null });
                if (resolved) fixes.Add("Network: DNS resolver cache flushed");
            }
            else
                findings.Add(new FindingBuilder { Area = "Network", Severity = AipSeverity.Ok, Title = "DNS resolution works", Detail = "www.msftconnecttest.com resolved.", Recommendation = "No action needed." });

            StepDone("repair", fixes.Count > fixesBefore ? $"Applied {fixes.Count - fixesBefore} safe fix(es)." : "Nothing needed a safe automatic fix.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { StepDone("repair", "Repair step failed: " + ex.Message); }
        }
        ct.ThrowIfCancellationRequested();

        // ── 6b. GPU / VRAM hardening ("HARDEN VRAM") ────────────────────────
        if (VramHardening && !DiagnosticsOnly)
        {
            try
            {
                StepStart("harden");
                StepLog("harden", "Reading GPU state (memory.used, memory.total, power.draw, temperature.gpu, pstate) with nvidia-smi...", 0.05);
                string? smiBefore = await QueryNvidiaSmiAsync(ct).ConfigureAwait(false);
                StepLog("harden", smiBefore is null ? "nvidia-smi not available - the vendor-neutral GPU counters are still used for the before/after check." : "nvidia-smi BEFORE: " + smiBefore, 0.12);

                StepLog("harden", "Closing NVIDIA Overlay (NVIDIA Overlay.exe) so it releases its GPU/VRAM and overlay hooks...", 0.2);
                string overlayResult = TerminateNvidiaOverlay();
                StepLog("harden", overlayResult, 0.28);
                ct.ThrowIfCancellationRequested();

                StepLog("harden", "Applying GPU / VRAM hardening registry values (HwSchMode=1, TdrDelay=10, TdrDdiDelay=10, OverlayTestMode=5, EnableTransparency=0, ExcludeWUDriversInQualityUpdate=1)...", 0.35);
                var hardening = ApplyVramHardeningRegistry();
                foreach (string detail in hardening.Details) StepLog("harden", detail, 0.5);
                ct.ThrowIfCancellationRequested();

                StepLog("harden", "Restarting Windows shell (explorer.exe) so the DWM / overlay changes load...", 0.62);
                string explorerResult = await RestartExplorerAsync(ct).ConfigureAwait(false);
                StepLog("harden", explorerResult, 0.7);

                // Same 2 second settle time as the manual hardening script, then re-read nvidia-smi.
                await Task.Delay(2000, ct).ConfigureAwait(false);
                string? smiAfter = await QueryNvidiaSmiAsync(ct).ConfigureAwait(false);
                StepLog("harden", smiAfter is null ? "nvidia-smi AFTER: not available" : "nvidia-smi AFTER: " + smiAfter, 0.86);
                if (smiBefore is not null || smiAfter is not null)
                    liveHolders.Add($"nvidia-smi hardening check (memory.used, memory.total, power.draw, temperature.gpu, pstate): {(smiBefore ?? "n/a")} -> {(smiAfter ?? "n/a")}");

                bool allOk = hardening.OkCount == hardening.Total;
                string detailText = hardening.Summary + " · " + overlayResult + " · " + explorerResult +
                                    (smiBefore is not null ? " · nvidia-smi before: " + smiBefore : "") +
                                    (smiAfter is not null ? " · after: " + smiAfter : "");
                findings.Add(new FindingBuilder
                {
                    Area = "GPU",
                    Severity = allOk ? AipSeverity.Ok : AipSeverity.Warning,
                    Title = allOk
                        ? "GPU / VRAM hardening applied (HARDEN VRAM)"
                        : $"GPU / VRAM hardening applied - {hardening.Total - hardening.OkCount} registry value(s) need administrator rights",
                    Detail = detailText,
                    Recommendation = "Restart Windows so HAGS off (HwSchMode=1), TDR 10 s, MPO off (OverlayTestMode=5) and the transparency / Windows Update driver changes take full effect. Each old value is listed in the report if you ever want to undo one.",
                    Fixed = allOk,
                });
                if (allOk) fixes.Add("HARDEN VRAM: " + hardening.Summary + "; " + overlayResult + "; " + explorerResult);
                StepDone("harden", $"VRAM hardening: {hardening.OkCount}/{hardening.Total} registry values set · {overlayResult} · {explorerResult}.");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { StepDone("harden", "VRAM hardening failed: " + ex.Message); }
            ct.ThrowIfCancellationRequested();
        }

        // ── 7. Deep Windows integrity (optional) ────────────────────────────
        if (DeepScan)
        {
            string stepId = "deep";
            try
            {
                StepStart(stepId);
                StepLog(stepId, "Checking the Windows component store (DISM /Online /Cleanup-Image /CheckHealth)...", 0.05);

                var check = await _runner.RunAsync(new ToolCommand("AiP DISM component store check", "DISM.exe", "/Online /Cleanup-Image /CheckHealth"), null, ct).ConfigureAwait(false);
                string dismVerdict = InterpretDismCheckHealth(check.Output);
                if (!check.Succeeded && dismVerdict == "unknown")
                    dismVerdict = "error";

                if (dismVerdict == "repairable")
                {
                    StepLog(stepId, "DISM reports the component store is repairable - running DISM /RestoreHealth (this can take 5-15 minutes)...", 0.15);
                    var restore = await _runner.RunAsync(new ToolCommand("AiP DISM RestoreHealth", "DISM.exe", "/Online /Cleanup-Image /RestoreHealth"),
                        new Progress<ToolProgress>(p => { if (p.Percent is double pct) StepLog(stepId, $"DISM RestoreHealth: {pct:F1}% complete", 0.15 + 0.45 * pct / 100.0); }), ct).ConfigureAwait(false);
                    string restoreVerdict = InterpretDismRestore(restore.Output, restore.Succeeded);
                    if (restoreVerdict == "ok")
                    {
                        fixes.Add("DISM /RestoreHealth repaired the Windows component store");
                        findings.Add(new FindingBuilder { Area = "Windows", Severity = AipSeverity.Warning, Title = "Component store corruption - repaired by DISM", Detail = "DISM /CheckHealth reported repairable corruption; /RestoreHealth completed successfully.", Recommendation = "Restart Windows to finish applying the repair.", Fixed = true, FixSummary = "DISM /Online /Cleanup-Image /RestoreHealth" });
                    }
                    else
                        findings.Add(new FindingBuilder { Area = "Windows", Severity = AipSeverity.Warning, Title = "Component store corruption - DISM could not repair it", Detail = FirstUsefulLine(restore.Output) ?? restore.ErrorSummary ?? "DISM /RestoreHealth did not report success.", Recommendation = "Run 'DISM /Online /Cleanup-Image /RestoreHealth' and 'sfc /scannow' in an elevated prompt; if it still fails, run 'DISM /Online /Cleanup-Image /StartComponentCleanup' and check CBS.log." });
                }
                else if (dismVerdict == "clean")
                {
                    StepLog(stepId, "DISM: no component store corruption detected.", 0.25);
                    findings.Add(new FindingBuilder { Area = "Windows", Severity = AipSeverity.Ok, Title = "Component store (DISM) is healthy", Detail = "DISM /CheckHealth: no component store corruption detected.", Recommendation = "No action needed." });
                }
                else
                {
                    StepLog(stepId, "DISM CheckHealth could not confirm component store health: " + (FirstUsefulLine(check.Output) ?? check.ErrorSummary ?? "unknown output"), 0.25);
                    findings.Add(new FindingBuilder { Area = "Windows", Severity = AipSeverity.Info, Title = "Component store (DISM) health unknown", Detail = FirstUsefulLine(check.Output) ?? check.ErrorSummary ?? "DISM CheckHealth returned no recognisable verdict.", Recommendation = "Run DISM /Online /Cleanup-Image /ScanHealth manually in an elevated prompt." });
                }
                ct.ThrowIfCancellationRequested();

                StepLog(stepId, "Verifying and repairing Windows system files (sfc /scannow) - this can take 3-10 minutes...", 0.3);
                double lastReported = 0.3;
                var sfc = await _runner.RunAsync(new ToolCommand("AiP System File Checker", "sfc.exe", "/scannow"),
                    new Progress<ToolProgress>(p =>
                    {
                        if (p.Percent is double pct)
                        {
                            double mapped = 0.3 + 0.68 * pct / 100.0;
                            if (mapped - lastReported >= 0.02) { lastReported = mapped; StepLog(stepId, $"SFC /scannow: {pct:F0}% complete", mapped); }
                        }
                    }), ct).ConfigureAwait(false);
                string sfcVerdict = InterpretSfcResult(sfc.Output);
                StepLog(stepId, "SFC finished: " + sfcVerdict, 0.99);
                switch (sfcVerdict)
                {
                    case "repaired":
                        fixes.Add("SFC repaired corrupt Windows system files");
                        findings.Add(new FindingBuilder { Area = "Windows", Severity = AipSeverity.Warning, Title = "System files were corrupt - repaired by SFC", Detail = "sfc /scannow found corrupt files and successfully repaired them.", Recommendation = "Restart Windows. If a specific driver keeps crashing, reinstall that vendor driver as well.", Fixed = true, FixSummary = "sfc /scannow" });
                        break;
                    case "clean":
                        findings.Add(new FindingBuilder { Area = "Windows", Severity = AipSeverity.Ok, Title = "System files (SFC) are clean", Detail = "sfc /scannow: Windows Resource Protection did not find any integrity violations.", Recommendation = "No action needed." });
                        break;
                    case "cannot-repair":
                        findings.Add(new FindingBuilder { Area = "Windows", Severity = AipSeverity.Warning, Title = "SFC found corrupt files it could not repair", Detail = FirstUsefulLine(sfc.Output) ?? "Windows Resource Protection found corrupt files but was unable to fix some of them.", Recommendation = "Run DISM /Online /Cleanup-Image /RestoreHealth first, then sfc /scannow again, and inspect C:\\Windows\\Logs\\CBS\\CBS.log." });
                        break;
                    default:
                        findings.Add(new FindingBuilder { Area = "Windows", Severity = AipSeverity.Info, Title = "SFC result could not be interpreted", Detail = FirstUsefulLine(sfc.Output) ?? sfc.ErrorSummary ?? "sfc /scannow returned no recognisable verdict.", Recommendation = "Run sfc /scannow manually in an elevated prompt and read the summary line." });
                        break;
                }
                StepDone(stepId, $"Deep integrity pass complete: DISM {dismVerdict}, SFC {sfcVerdict}.");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { StepDone(stepId, "Deep integrity pass failed: " + ex.Message); }
            ct.ThrowIfCancellationRequested();
        }

        // ── 8. Verification & report ────────────────────────────────────────
        string? reportPath = null;
        try
        {
            StepStart("verify");
            StepLog("verify", "Re-checking device problems after repairs...", 0.2);
            try
            {
                var after = await QueryDevicesAsync(ct).ConfigureAwait(false);
                int remaining = after.Count(d => d.Kind != "service" && (d.ProblemCode != 0 || (d.Status.Length > 0 && !d.Status.Equals("OK", StringComparison.OrdinalIgnoreCase))));
                foreach (var f in findings.Where(f => f.FixId == "gpu-rescan" && f.Fixed))
                    f.FixSummary = (f.FixSummary ?? "Plug-and-Play rescan executed.") + (remaining == 0 ? " Re-check: no device problems remain." : $" Re-check: {remaining} device problem(s) still flagged - vendor driver or hardware may be needed.");
                StepLog("verify", remaining == 0 ? "Device re-check: clean." : $"Device re-check: {remaining} problem device(s) remain.", 0.5);
            }
            catch (Exception ex) { StepLog("verify", "Device re-check skipped: " + ex.Message, 0.5); }

            int score = ComputeHealthScore(findings.Select(f => (f.Severity, f.Fixed)));
            var (verdict, color) = VerdictForScore(score);
            DateTime finished = _localNow();

            // Convert to public findings and save a plain-text report (written, never deleting anything).
            var publicFindings = findings.Select(f => new AipFinding(f.Area, f.Severity, f.Title, f.Detail, f.Recommendation, f.Fixed, f.FixSummary)).ToList();
            var report = new AipReport(startedUtc, DateTime.UtcNow, score, verdict, color, DeepScan && !DiagnosticsOnly, false, publicFindings, fixes, liveHolders, stepLog, null, DiagnosticsOnly);
            try
            {
                string dir = _reportDirOverride ?? Path.Combine(DiagnosticsFolder.MetricsDirectory, "aip");
                Directory.CreateDirectory(dir);
                reportPath = Path.Combine(dir, $"aip-{finished:yyyyMMdd-HHmmss}.txt");
                File.WriteAllText(reportPath, FormatReport(report, started, finished), Encoding.UTF8);
                report = report with { ReportFilePath = reportPath };
                StepLog("verify", "Report saved: " + reportPath, 0.85);
            }
            catch (Exception ex) { AppLog.Warn("AiP: could not save report", ex); }

            StepDone("verify", $"Score {score}/100 - {verdict}. " + report.SummaryText);
            progress?.Report(new AipProgressUpdate(100, "verify", "Verification & report", report.SummaryText, null, true));
            return report;
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            throw;
        }
    }

    // ────────────────────────────── pure helpers (unit-tested) ──────────────────────────────

    /// <summary>Summarises crash events JSON (from QueryCrashEventsJsonAsync) into counts, stop codes and suspected drivers.</summary>
    public static AipCrashEvidence ParseCrashEvents(string? json)
    {
        var events = new List<(DateTime Time, int Id, string Provider, string Message)>();
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var elements = doc.RootElement.ValueKind == JsonValueKind.Array
                    ? doc.RootElement.EnumerateArray().ToList()
                    : doc.RootElement.ValueKind == JsonValueKind.Object ? new List<JsonElement> { doc.RootElement } : new List<JsonElement>();
                foreach (var el in elements)
                {
                    DateTime time = DateTime.MinValue;
                    if (el.TryGetProperty("Time", out var t) && DateTime.TryParse(t.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime parsed)) time = parsed.ToLocalTime();
                    int id = el.TryGetProperty("Id", out var i) && i.ValueKind == JsonValueKind.Number ? i.GetInt32() : 0;
                    string prov = el.TryGetProperty("Provider", out var p) ? p.GetString() ?? "" : "";
                    string msg = el.TryGetProperty("Msg", out var m) ? m.GetString() ?? "" : "";
                    events.Add((time, id, prov, msg));
                }
            }
            catch { /* malformed output: treat as no evidence */ }
        }

        int bugChecks = 0, kernelPower = 0, driverResets = 0, werBlames = 0;
        var drivers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var stopCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        DateTime? last = null;

        void AddDriver(string name, bool gpuOnly = false)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            if (gpuOnly && !IsGpuDriverFile(name)) return;
            drivers[name] = drivers.TryGetValue(name, out int c) ? c + 1 : 1;
        }

        foreach (var e in events)
        {
            if (e.Time != DateTime.MinValue && (last is null || e.Time > last)) last = e.Time;
            bool wer = e.Provider.Contains("WER-SystemErrorReporting", StringComparison.OrdinalIgnoreCase);
            bool display = e.Provider.Equals("Display", StringComparison.OrdinalIgnoreCase);
            bool nv = e.Provider.Contains("nvlddmkm", StringComparison.OrdinalIgnoreCase);
            bool isBugCheck = e.Id == 1001 && (wer || e.Message.Contains("bugcheck", StringComparison.OrdinalIgnoreCase));
            bool isBlame = e.Id == 1019 && wer;

            if (e.Id == 41 && e.Provider.Contains("Kernel-Power", StringComparison.OrdinalIgnoreCase))
                kernelPower++;
            else if (isBugCheck)
            {
                bugChecks++;
                // Only the code right after "bugcheck was:" is the stop code; the parenthesised values are arguments.
                Match code = Regex.Match(e.Message, @"bugcheck was:?\s*(0x[0-9A-Fa-f]{8})", RegexOptions.IgnoreCase);
                if (!code.Success) code = HexStopCodeRegex.Match(e.Message);
                if (code.Success) stopCodes.Add(code.Groups[1].Value);
                foreach (Match m in SysFileRegex.Matches(e.Message)) AddDriver(m.Value);
            }
            else if (isBlame)
            {
                werBlames++;
                foreach (Match m in SysFileRegex.Matches(e.Message)) AddDriver(m.Value);
            }
            else if (e.Id == 4101 || (display && e.Message.Contains("stopped responding", StringComparison.OrdinalIgnoreCase)))
            {
                driverResets++;
                foreach (Match m in SysFileRegex.Matches(e.Message)) AddDriver(m.Value, gpuOnly: true);
                if (e.Message.Contains("nvlddmkm", StringComparison.OrdinalIgnoreCase) || e.Message.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) AddDriver("nvlddmkm.sys");
                if (e.Message.Contains("amdkmdag", StringComparison.OrdinalIgnoreCase)) AddDriver("amdkmdag.sys");
            }
            else if (nv)
            {
                driverResets++;
                AddDriver("nvlddmkm.sys");
            }
            else if (e.Id == 1001)
            {
                // WER 1001 without a bugcheck phrase: app crash, not a kernel event.
            }
        }

        var orderedDrivers = drivers.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).ToList();
        bool gpuSuspect = orderedDrivers.Any(IsGpuDriverFile);
        var orderedCodes = stopCodes.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList();

        string summary;
        if (events.Count == 0)
            summary = "No crash events in the last 14 days.";
        else
        {
            var parts = new List<string>();
            if (bugChecks > 0) parts.Add($"{bugChecks} bugcheck{(bugChecks == 1 ? "" : "s")}" + (orderedCodes.Count > 0 ? $" ({string.Join(", ", orderedCodes)})" : ""));
            if (werBlames > 0) parts.Add($"{werBlames} WER driver blame{(werBlames == 1 ? "" : "s")}");
            if (driverResets > 0) parts.Add($"{driverResets} driver reset{(driverResets == 1 ? "" : "s")}");
            if (kernelPower > 0) parts.Add($"{kernelPower} Kernel-Power 41 unexpected shutdown{(kernelPower == 1 ? "" : "s")}");
            if (orderedDrivers.Count > 0) parts.Add("suspected: " + string.Join(", ", orderedDrivers));
            if (last is DateTime lt) parts.Add("latest " + lt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            summary = string.Join(" · ", parts);
        }

        return new AipCrashEvidence(bugChecks, kernelPower, driverResets, werBlames, orderedDrivers, orderedCodes, last, gpuSuspect, summary);
    }

    private static bool IsGpuDriverFile(string file) =>
        file.Contains("nvlddmkm", StringComparison.OrdinalIgnoreCase) ||
        file.Contains("amdkmdag", StringComparison.OrdinalIgnoreCase) ||
        file.Contains("amdkmdap", StringComparison.OrdinalIgnoreCase) ||
        file.Contains("igkmd", StringComparison.OrdinalIgnoreCase) ||
        file.Contains("igdkmd", StringComparison.OrdinalIgnoreCase) ||
        file.Contains("dxgkrnl", StringComparison.OrdinalIgnoreCase) ||
        file.Contains("nvhda", StringComparison.OrdinalIgnoreCase);

    public static string InterpretDismCheckHealth(string? output)
    {
        string text = output ?? "";
        if (text.Contains("No component store corruption detected", StringComparison.OrdinalIgnoreCase)) return "clean";
        if (text.Contains("repairable", StringComparison.OrdinalIgnoreCase)) return "repairable";
        return "unknown";
    }

    public static string InterpretDismRestore(string? output, bool succeeded = true)
    {
        string text = output ?? "";
        if (text.Contains("The restore operation completed successfully", StringComparison.OrdinalIgnoreCase)) return "ok";
        if (text.Contains("operation completed successfully", StringComparison.OrdinalIgnoreCase)) return "ok";
        if (!succeeded) return "failed";
        return text.Contains("Error", StringComparison.OrdinalIgnoreCase) ? "failed" : "unknown";
    }

    public static string InterpretSfcResult(string? output)
    {
        string text = output ?? "";
        if (text.Contains("did not find any integrity violations", StringComparison.OrdinalIgnoreCase)) return "clean";
        if (text.Contains("successfully repaired", StringComparison.OrdinalIgnoreCase)) return "repaired";
        if (text.Contains("unable to fix", StringComparison.OrdinalIgnoreCase)) return "cannot-repair";
        return "unknown";
    }

    /// <summary>Health score 0-100 from findings: unresolved critical/warning items cost points, fixed ones only a little.</summary>
    public static int ComputeHealthScore(IEnumerable<(AipSeverity Severity, bool Fixed)> findings)
    {
        int score = 100;
        foreach (var (severity, isFixed) in findings)
        {
            score -= isFixed
                ? (severity >= AipSeverity.Warning ? 2 : 0)
                : severity switch
                {
                    AipSeverity.Critical => 22,
                    AipSeverity.Warning => 9,
                    AipSeverity.Info => 1,
                    _ => 0,
                };
        }
        return Math.Clamp(score, 0, 100);
    }

    public static (string Verdict, string Color) VerdictForScore(int score) => score switch
    {
        >= 90 => ("PROTECTED", "#34D399"),
        >= 75 => ("STABLE", "#38BDF8"),
        >= 55 => ("ATTENTION NEEDED", "#FBBF24"),
        _ => ("AT RISK", "#F87171"),
    };

    /// <summary>Plain-text report saved to the diagnostics folder (the same text the user can open).</summary>
    public static string FormatReport(AipReport report, DateTime startedLocal, DateTime finishedLocal)
    {
        var sb = new StringBuilder();
        sb.AppendLine("FANZi AiP - Artificial Intelligence Protection by Ionity Global");
        sb.AppendLine("================================================================");
        sb.AppendLine($"Started : {startedLocal:yyyy-MM-dd HH:mm:ss}   Finished: {finishedLocal:yyyy-MM-dd HH:mm:ss} ({(report.FinishedUtc - report.StartedUtc).TotalSeconds:F1} s)");
        sb.AppendLine($"Health  : {report.HealthScore}/100 - {report.Verdict}");
        sb.AppendLine($"Mode    : {(report.DiagnosticsOnly ? "Diagnostics scan only (read-only - no repairs, no hardening, no DISM/SFC)" : report.DeepScanRan ? "Protection + Deep Windows integrity (DISM + SFC)" : "Quick protection (DISM + SFC skipped)")}");
        sb.AppendLine("Safety  : no files, dumps, caches or logs are deleted by AiP.");
        sb.AppendLine();
        sb.AppendLine($"FIXES APPLIED ({report.FixesApplied.Count})");
        if (report.FixesApplied.Count == 0) sb.AppendLine(" - none needed");
        foreach (string fix in report.FixesApplied) sb.AppendLine(" - " + fix);
        sb.AppendLine();
        sb.AppendLine($"LIVE RESOURCE HOLDERS ({report.LiveHolders.Count})");
        if (report.LiveHolders.Count == 0) sb.AppendLine(" - not sampled");
        foreach (string line in report.LiveHolders) sb.AppendLine(" - " + line);
        sb.AppendLine();
        sb.AppendLine($"FINDINGS ({report.Findings.Count})");
        foreach (var f in report.Findings)
        {
            sb.AppendLine($" [{f.SeverityText}] {f.Area}: {f.Title}");
            if (!string.IsNullOrWhiteSpace(f.Detail)) sb.AppendLine("    detail : " + f.Detail);
            if (!string.IsNullOrWhiteSpace(f.Recommendation)) sb.AppendLine("    advice : " + f.Recommendation);
            if (!string.IsNullOrWhiteSpace(f.FixSummary)) sb.AppendLine("    fix    : " + f.FixSummary);
        }
        sb.AppendLine();
        sb.AppendLine($"STEP LOG ({report.StepsLog.Count})");
        foreach (string line in report.StepsLog) sb.AppendLine(" - " + line);
        return sb.ToString();
    }

    // ────────────────────────────── live probes ──────────────────────────────

    // ── GPU / VRAM hardening ("HARDEN VRAM") ──

    internal static readonly (string Hive, string SubKey, string Name, int Value)[] HardeningValues =
    {
        ("HKLM", @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 1),
        ("HKLM", @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "TdrDelay", 10),
        ("HKLM", @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "TdrDdiDelay", 10),
        ("HKLM", @"SOFTWARE\Microsoft\Windows\Dwm", "OverlayTestMode", 5),
        ("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 0),
        ("HKLM", @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "ExcludeWUDriversInQualityUpdate", 1),
    };

    /// <summary>
    /// Writes the GPU / VRAM hardening values exactly as listed in the FANZi README ("HARDEN VRAM").
    /// Each value is read back; the before -> after pairs go into the AiP report. Never deletes anything.
    /// </summary>
    internal static (int OkCount, int Total, string Summary, IReadOnlyList<string> Details) ApplyVramHardeningRegistry()
    {
        var details = new List<string>();
        if (!OperatingSystem.IsWindows())
            return (0, HardeningValues.Length, "Registry hardening skipped: Windows only.", new[] { "Registry hardening skipped: Windows only." });

        int ok = 0;
        foreach (var (hive, subKey, name, value) in HardeningValues)
        {
            try
            {
                RegistryKey root = hive == "HKLM" ? Registry.LocalMachine : Registry.CurrentUser;
                int? before;
                using (RegistryKey? read = root.OpenSubKey(subKey)) before = ReadInt(read, name);
                using (RegistryKey write = root.CreateSubKey(subKey, writable: true) ?? throw new InvalidOperationException("key could not be opened for writing"))
                    write.SetValue(name, value, RegistryValueKind.DWord);
                int? after;
                using (RegistryKey? verify = root.OpenSubKey(subKey)) after = ReadInt(verify, name);
                bool success = after == value;
                if (success) ok++;
                details.Add($"{(success ? "OK" : "FAILED")} {hive}\\{subKey}\\{name}: {before?.ToString(CultureInfo.InvariantCulture) ?? "not set"} -> {value} (read back {after?.ToString(CultureInfo.InvariantCulture) ?? "not set"})");
            }
            catch (Exception ex)
            {
                details.Add($"FAILED {hive}\\{subKey}\\{name} -> {value}: {ex.Message} (run FANZi as administrator)");
            }
        }

        string summary = $"{ok}/{HardeningValues.Length} values set: HwSchMode=1 (hardware-accelerated GPU scheduling OFF), TdrDelay=10 s, TdrDdiDelay=10 s, OverlayTestMode=5 (MPO off), EnableTransparency=0, ExcludeWUDriversInQualityUpdate=1 (no driver updates through Windows Update quality updates)";
        return (ok, HardeningValues.Length, summary, details);
    }

    /// <summary>Reads "memory.used, memory.total, power.draw, temperature.gpu, pstate" exactly like the manual hardening check.</summary>
    private async Task<string?> QueryNvidiaSmiAsync(CancellationToken ct)
    {
        try
        {
            var run = await _runner.RunAsync(
                new ToolCommand("AiP nvidia-smi GPU state", "nvidia-smi.exe",
                    "--query-gpu=memory.used,memory.total,power.draw,temperature.gpu,pstate --format=csv,noheader"),
                null, ct).ConfigureAwait(false);
            if (!run.Succeeded) return null;
            return run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    /// <summary>Closes "NVIDIA Overlay.exe" (the GeForce Experience / NVIDIA App overlay) if it is running.</summary>
    internal static string TerminateNvidiaOverlay()
    {
        try
        {
            Process[] procs = Process.GetProcessesByName("NVIDIA Overlay");
            try
            {
                if (procs.Length == 0) return "NVIDIA Overlay was not running";
                int killed = 0;
                foreach (Process p in procs)
                {
                    try { if (!p.HasExited) { p.Kill(); killed++; } }
                    catch { /* protected / already gone */ }
                }
                return killed > 0
                    ? $"NVIDIA Overlay closed ({killed} process{(killed == 1 ? "" : "es")})"
                    : "NVIDIA Overlay could not be closed (access denied or protected process)";
            }
            finally { foreach (Process p in procs) p.Dispose(); }
        }
        catch (Exception ex) { return "NVIDIA Overlay close failed: " + ex.Message; }
    }

    /// <summary>taskkill /F /IM explorer.exe then starts explorer.exe again so DWM / overlay settings reload.</summary>
    private async Task<string> RestartExplorerAsync(CancellationToken ct)
    {
        try
        {
            await _runner.RunAsync(new ToolCommand("AiP restart Windows shell", "taskkill.exe", "/F /IM explorer.exe"), null, ct).ConfigureAwait(false);
            await Task.Delay(1200, ct).ConfigureAwait(false);

            bool running = Process.GetProcessesByName("explorer").Any();
            if (!running)
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true }); }
                catch (Exception ex) { return "Explorer was stopped but could not be started again: " + ex.Message; }
                await Task.Delay(900, ct).ConfigureAwait(false);
                try { running = Process.GetProcessesByName("explorer").Any(); } catch { }
            }
            return running
                ? "Windows shell restarted (explorer.exe is running again)"
                : "Explorer was stopped; start it from Task Manager -> Run new task -> explorer.exe if Windows did not restart it";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return "Explorer restart failed: " + ex.Message; }
    }

    private static async Task<string> QueryCrashEventsJsonAsync(CancellationToken ct)
    {
        const string ps = """
            $since = (Get-Date).AddDays(-14)
            $out = @()
            $ev = Get-WinEvent -FilterHashtable @{ LogName='System'; Id=@(41,1001,1019,4101,153); StartTime=$since } -MaxEvents 80 -ErrorAction SilentlyContinue
            foreach ($e in $ev) {
                $msg = ([string]$e.Message -replace '\s+',' ')
                if ($msg.Length -gt 420) { $msg = $msg.Substring(0,420) }
                $out += [PSCustomObject]@{ Time=$e.TimeCreated.ToString('o'); Id=[int]$e.Id; Provider=[string]$e.ProviderName; Msg=$msg }
            }
            ConvertTo-Json -InputObject @($out) -Compress -Depth 3
            """;
        var (exit, stdout, _) = await RunPowerShellAsync(ps, ct).ConfigureAwait(false);
        if (exit != 0 || string.IsNullOrWhiteSpace(stdout)) return "[]";
        // PowerShell may prepend warnings/progress text; take the JSON payload line.
        string trimmed = stdout.Trim();
        int start = trimmed.IndexOf('[');
        int objStart = trimmed.IndexOf('{');
        if (start < 0 || (objStart >= 0 && objStart < start)) start = objStart;
        return start >= 0 ? trimmed[start..] : "[]";
    }

    private static async Task<List<AipDeviceInfo>> QueryDevicesAsync(CancellationToken ct)
    {
        const string ps = """
            $out = @()
            Get-CimInstance Win32_VideoController -ErrorAction SilentlyContinue | ForEach-Object {
                $d = ''
                if ($_.DriverDate) { try { $d = ([datetime]$_.DriverDate).ToString('yyyy-MM-dd') } catch { } }
                $out += [PSCustomObject]@{ Kind='gpu'; Name=[string]$_.Name; Status=[string]$_.Status; DriverVersion=[string]$_.DriverVersion; DriverDate=$d; ProblemCode=[int]$_.ConfigManagerErrorCode }
            }
            Get-CimInstance Win32_PnPEntity -Filter "ConfigManagerErrorCode <> 0" -ErrorAction SilentlyContinue | Where-Object { $_.Name } | Select-Object -First 12 | ForEach-Object {
                $out += [PSCustomObject]@{ Kind='pnp'; Name=[string]$_.Name; Status=[string]$_.Status; DriverVersion=''; DriverDate=''; ProblemCode=[int]$_.ConfigManagerErrorCode }
            }
            Get-Service -Name 'nvlddmkm','amdkmdag','igfx' -ErrorAction SilentlyContinue | ForEach-Object {
                $out += [PSCustomObject]@{ Kind='service'; Name=[string]$_.Name; Status=[string]$_.Status; DriverVersion=''; DriverDate=''; ProblemCode=0 }
            }
            ConvertTo-Json -InputObject @($out) -Compress -Depth 3
            """;
        var (exit, stdout, _) = await RunPowerShellAsync(ps, ct).ConfigureAwait(false);
        return exit == 0 ? ParseDevices(stdout) : new List<AipDeviceInfo>();
    }

    /// <summary>Authenticode status of dwm.exe ("Valid", "NotSigned", "HashMismatch", "NotTrusted", ... or "unknown").</summary>
    private static async Task<string> QueryDwmSignatureAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return "unknown";
        try
        {
            // RunPowerShellAsync resets PSModulePath to Windows PowerShell's own module folders, so
            // Get-AuthenticodeSignature (Microsoft.PowerShell.Security) always autoloads even when FANZi was
            // started from a PowerShell 7 shell / task that handed down a PS7 module path.
            const string ps = "(Get-AuthenticodeSignature -LiteralPath (Join-Path $env:WINDIR 'System32\\dwm.exe')).Status";
            var (exit, stdout, _) = await RunPowerShellAsync(ps, ct).ConfigureAwait(false);
            string status = (stdout ?? string.Empty).Trim().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "unknown";
            if (status.Length == 0) return "unknown";
            // PowerShell can print an enum name like "Valid" or a numeric value; keep the name when present.
            return status.Length > 40 ? status[..40] : status;
        }
        catch (OperationCanceledException) { throw; }
        catch { return "unknown"; }
    }

    internal static List<AipDeviceInfo> ParseDevices(string? json)
    {
        var list = new List<AipDeviceInfo>();
        if (string.IsNullOrWhiteSpace(json)) return list;
        try
        {
            using var doc = JsonDocument.Parse(json.Trim());
            var els = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray().ToList()
                : doc.RootElement.ValueKind == JsonValueKind.Object ? new List<JsonElement> { doc.RootElement } : new List<JsonElement>();
            foreach (var el in els)
            {
                string S(string name) => el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
                int I(string name) => el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int v) ? v : 0;
                list.Add(new AipDeviceInfo(S("Kind"), S("Name"), S("Status"), S("DriverVersion"), S("DriverDate"), I("ProblemCode")));
            }
        }
        catch { }
        return list;
    }

    internal static string FirstUsefulLine(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return "";
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.Trim().Trim('\r');
            if (line.Length < 6) continue;
            if (line.StartsWith("[=", StringComparison.Ordinal) || line.StartsWith("Deployment Image Servicing", StringComparison.OrdinalIgnoreCase)) continue;
            return line;
        }
        return "";
    }

    // ────────────────────────────── registry ──────────────────────────────

    internal static AipRegistrySnapshot ReadRegistrySnapshot()
    {
        if (!OperatingSystem.IsWindows()) return new AipRegistrySnapshot(null, null, null, null, false, false, false, 0);
        int? tdrDelay = null, tdrDdi = null, crashDump = null, autoReboot = null;
        bool cbsReboot = false, wuReboot = false, pendingRename = false;
        int startup = 0;

        try
        {
            using var gd = Registry.LocalMachine.OpenSubKey(GraphicsDriversSubKey);
            tdrDelay = ReadInt(gd, "TdrDelay");
            tdrDdi = ReadInt(gd, "TdrDdiDelay");
        }
        catch { }
        try
        {
            using var cc = Registry.LocalMachine.OpenSubKey(CrashControlSubKey);
            crashDump = ReadInt(cc, "CrashDumpEnabled");
            autoReboot = ReadInt(cc, "AutoReboot");
        }
        catch { }
        try { using var k = Registry.LocalMachine.OpenSubKey(CbsRebootKey); cbsReboot = k is not null; } catch { }
        try { using var k = Registry.LocalMachine.OpenSubKey(WuRebootKey); wuReboot = k is not null; } catch { }
        try
        {
            using var sm = Registry.LocalMachine.OpenSubKey(SessionManagerSubKey);
            pendingRename = sm?.GetValue("PendingFileRenameOperations") is string[] arr && arr.Length > 0;
        }
        catch { }

        foreach (var (hive, path) in new[]
                 {
                     (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"),
                     (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce"),
                     (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"),
                     (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce"),
                     (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"),
                 })
        {
            try { using var k = hive.OpenSubKey(path); if (k is not null) startup += k.ValueCount; } catch { }
        }

        return new AipRegistrySnapshot(tdrDelay, tdrDdi, crashDump, autoReboot, cbsReboot, wuReboot, pendingRename, startup);
    }

    private static int? ReadInt(RegistryKey? key, string name)
    {
        if (key?.GetValue(name) is { } value)
        {
            if (value is int i) return i;
            if (value is long l) return (int)l;
            if (value is string s && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)) return parsed;
        }
        return null;
    }

    /// <summary>Raises the graphics TDR timeout; returns a summary that starts with "OK" when written.</summary>
    internal string SetTdrTimeout(int tdrDelaySeconds, int tdrDdiDelaySeconds)
    {
        if (!OperatingSystem.IsWindows()) return "Registry fix skipped: Windows only.";
        try
        {
            var before = ReadRegistrySnapshot();
            using var key = Registry.LocalMachine.OpenSubKey(GraphicsDriversSubKey, writable: true)
                            ?? Registry.LocalMachine.CreateSubKey(GraphicsDriversSubKey);
            key.SetValue("TdrDelay", tdrDelaySeconds, RegistryValueKind.DWord);
            key.SetValue("TdrDdiDelay", tdrDdiDelaySeconds, RegistryValueKind.DWord);
            return $"OK TdrDelay {before.TdrDelay?.ToString(CultureInfo.InvariantCulture) ?? "not set"} -> {tdrDelaySeconds} s, TdrDdiDelay {before.TdrDdiDelay?.ToString(CultureInfo.InvariantCulture) ?? "not set"} -> {tdrDdiDelaySeconds} s. Restart Windows to apply. Previous values are in the AiP report.";
        }
        catch (Exception ex) { return "Could not write TDR settings (administrator required): " + ex.Message; }
    }

    /// <summary>Enables automatic memory dumps + disables silent auto-reboot; no files are touched.</summary>
    internal string EnableCrashDumps()
    {
        if (!OperatingSystem.IsWindows()) return "Registry fix skipped: Windows only.";
        try
        {
            var before = ReadRegistrySnapshot();
            using var key = Registry.LocalMachine.OpenSubKey(CrashControlSubKey, writable: true);
            if (key is null) return "Could not open CrashControl registry key (administrator required).";
            key.SetValue("CrashDumpEnabled", 7, RegistryValueKind.DWord);
            key.SetValue("AutoReboot", 0, RegistryValueKind.DWord);
            return $"OK CrashDumpEnabled {before.CrashDumpEnabled?.ToString(CultureInfo.InvariantCulture) ?? "unset"} -> 7 (automatic memory dump), AutoReboot {before.AutoReboot?.ToString(CultureInfo.InvariantCulture) ?? "unset"} -> 0. Existing dump files are kept.";
        }
        catch (Exception ex) { return "Could not update crash dump settings (administrator required): " + ex.Message; }
    }

    // ────────────────────────────── live sampling helpers ──────────────────────────────

    // Windows PowerShell 5.1 inherits PSModulePath from the parent process. When FANZi is launched from a
    // PowerShell 7 / VS Code / dev shell, that path points at PS7 modules first and 5.1 can no longer autoload
    // its own modules (Get-AuthenticodeSignature, Get-CimInstance, ...). Reset it to the 5.1 folders only.
    private const string WindowsPowerShellModulePathFix =
        "$env:PSModulePath = (Join-Path $env:WINDIR 'System32\\WindowsPowerShell\\v1.0\\Modules') + ';' + (Join-Path $env:ProgramFiles 'WindowsPowerShell\\Modules'); ";

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunPowerShellAsync(string script, CancellationToken ct)
    {
        try
        {
            script = WindowsPowerShellModulePathFix + script;
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -EncodedCommand {encoded}")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            if (proc is null) return (-1, "", "");
            Task<string> stdout = proc.StandardOutput.ReadToEndAsync(ct);
            Task<string> stderr = proc.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            await proc.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return (proc.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (-1, "", "PowerShell query timed out.");
        }
        catch (Exception ex) { AppLog.Warn("AiP: PowerShell query failed", ex); return (-1, "", ex.Message); }
    }

    private static bool IsElevated()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { return new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator); }
        catch { return false; }
    }

    private static async Task<IReadOnlyList<(string Name, double BytesPerSec)>> SampleDiskIoAsync(CancellationToken ct)
    {
        var result = new List<(string, double)>();
        if (!OperatingSystem.IsWindows()) return result;
        try
        {
            string[] instances = new PerformanceCounterCategory("Process").GetInstanceNames();
            var counters = new List<(string Base, PerformanceCounter Counter)>();
            foreach (string inst in instances)
            {
                if (inst.Equals("_Total", StringComparison.OrdinalIgnoreCase) || inst.Equals("Idle", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var c = new PerformanceCounter("Process", "IO Data Bytes/sec", inst, readOnly: true);
                    _ = c.NextValue(); // prime the rate counter
                    int hash = inst.IndexOf('#');
                    counters.Add((hash > 0 ? inst[..hash] : inst, c));
                }
                catch { }
            }
            await Task.Delay(700, ct).ConfigureAwait(false);
            var sums = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, counter) in counters)
            {
                try
                {
                    double v = counter.NextValue();
                    if (double.IsFinite(v) && v > 0) sums[name] = (sums.TryGetValue(name, out double cur) ? cur : 0) + v;
                }
                catch { }
                finally { try { counter.Dispose(); } catch { } }
            }
            result = sums.OrderByDescending(kv => kv.Value).Take(5).Select(kv => (kv.Key, kv.Value)).ToList();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { AppLog.Warn("AiP: disk I/O sample failed", ex); }
        return result;
    }

    private static double ReadMemoryLoadPercent()
    {
        if (!OperatingSystem.IsWindows()) return -1;
        try
        {
            using var counter = new PerformanceCounter("Memory", "% Committed Bytes In Use", readOnly: true);
            double v = counter.NextValue();
            return double.IsFinite(v) ? v : -1;
        }
        catch { return -1; }
    }

    private static async Task<List<(int Pid, string Name, double Mb)>> SampleTopMemory()
    {
        return await Task.Run(() =>
        {
            var list = new List<(int, string, double)>();
            Process[] procs = Process.GetProcesses();
            try
            {
                foreach (var p in procs)
                {
                    try
                    {
                        if (p.Id == Environment.ProcessId) continue;
                        double mb = p.WorkingSet64 / 1048576.0;
                        if (mb >= 1) list.Add((p.Id, p.ProcessName, mb));
                    }
                    catch { }
                }
            }
            finally { foreach (var p in procs) p.Dispose(); }
            return list.OrderByDescending(t => t.Item3).Take(5).ToList();
        });
    }

    private async Task<string> TrimWorkingSetsAsync(List<(int Pid, string Name, double Mb)> topMemory, CancellationToken ct)
    {
        var monitor = new ProcessMonitorService();
        double freed = 0;
        int trimmed = 0;
        foreach (var (pid, name, _) in topMemory.Take(5))
        {
            ct.ThrowIfCancellationRequested();
            if (name.Equals("System", StringComparison.OrdinalIgnoreCase) || name.Equals("Idle", StringComparison.OrdinalIgnoreCase)) continue;
            double f = await Task.Run(() => monitor.TrimProcessMemoryMb(pid), ct).ConfigureAwait(false);
            if (f > 0) { freed += f; trimmed++; }
        }
        return trimmed > 0
            ? $"OK trimmed {trimmed} process working set(s) and reclaimed {freed:F0} MB (pages reload on demand; nothing is closed or deleted)."
            : "Working-set trim reclaimed nothing (processes may be protected or already minimal).";
    }

    private static async Task<bool> DnsResolvesAsync(CancellationToken ct)
    {
        try
        {
            Task<IPAddress[]> lookup = Dns.GetHostAddressesAsync("www.msftconnecttest.com", ct);
            Task done = await Task.WhenAny(lookup, Task.Delay(3000, ct)).ConfigureAwait(false);
            return done == lookup && (await lookup.ConfigureAwait(false)).Length > 0;
        }
        catch { return false; }
    }

    // Established TCP connections per owning PID via iphlpapi (no PowerShell, no admin).
    private const int AfInet = 2;
    private const int TcpTableOwnerPidAll = 5;
    private const uint MibTcpStateEstablished = 5;

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcpRowOwnerPid
    {
        public uint State;
        public uint LocalAddr;
        public uint LocalPort;
        public uint RemoteAddr;
        public uint RemotePort;
        public uint OwningPid;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int dwOutBufLen, bool sort, int ipVersion, int tblClass, uint reserved);

    internal static List<(int Pid, string Name, int Connections)> SampleConnections()
    {
        var counts = new Dictionary<int, int>();
        if (OperatingSystem.IsWindows())
        {
            IntPtr buffer = IntPtr.Zero;
            try
            {
                int size = 0;
                _ = GetExtendedTcpTable(IntPtr.Zero, ref size, false, AfInet, TcpTableOwnerPidAll, 0);
                if (size > 0)
                {
                    buffer = Marshal.AllocHGlobal(size);
                    uint ret = GetExtendedTcpTable(buffer, ref size, false, AfInet, TcpTableOwnerPidAll, 0);
                    if (ret == 0)
                    {
                        int count = Marshal.ReadInt32(buffer, 0);
                        int offset = sizeof(int);
                        int rowSize = Marshal.SizeOf<MibTcpRowOwnerPid>();
                        for (int i = 0; i < count && offset + rowSize <= size; i++, offset += rowSize)
                        {
                            var row = Marshal.PtrToStructure<MibTcpRowOwnerPid>(IntPtr.Add(buffer, offset));
                            if (row.State != MibTcpStateEstablished) continue;
                            int pid = (int)row.OwningPid;
                            counts[pid] = counts.TryGetValue(pid, out int c) ? c + 1 : 1;
                        }
                    }
                }
            }
            catch (Exception ex) { AppLog.Warn("AiP: TCP table read failed", ex); }
            finally { if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer); }
        }

        var names = new Dictionary<int, string>();
        var result = new List<(int, string, int)>();
        foreach (var (pid, conns) in counts.OrderByDescending(kv => kv.Value).Take(8))
        {
            if (!names.TryGetValue(pid, out string? name))
            {
                name = "PID " + pid;
                try { using var p = Process.GetProcessById(pid); name = p.ProcessName; } catch { }
                names[pid] = name;
            }
            result.Add((pid, name, conns));
        }
        return result;
    }
}

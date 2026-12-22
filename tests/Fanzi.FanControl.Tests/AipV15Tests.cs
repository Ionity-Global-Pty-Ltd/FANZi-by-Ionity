using Fanzi.FanControl.Services.Tools;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Fanzi.FanControl.Tests;

public sealed class AipV15Tests
{
    private const string CrashJson = """
        [
          {"Time":"2026-12-22T02:44:12.0000000+02:00","Id":41,"Provider":"Microsoft-Windows-Kernel-Power","Msg":"The system has rebooted without cleanly shutting down first."},
          {"Time":"2026-12-22T02:42:55.0000000+02:00","Id":41,"Provider":"Microsoft-Windows-Kernel-Power","Msg":"The system has rebooted without cleanly shutting down first."},
          {"Time":"2026-12-22T02:21:35.0000000+02:00","Id":1019,"Provider":"Microsoft-Windows-WER-SystemErrorReporting","Msg":"The computer has rebooted from a bugcheck. Possibly related driver: nvlddmkm.sys."},
          {"Time":"2026-12-22T02:21:35.0000000+02:00","Id":1001,"Provider":"Microsoft-Windows-WER-SystemErrorReporting","Msg":"The computer has rebooted from a bugcheck. The bugcheck was: 0x00000050 (0xffffa30d4cb86000, 0x0000000000000000, 0xfffff800a4e0bd09, 0x0000000000000002). A dump was saved in: C:\\WINDOWS\\Minidump\\122226-22531-01.dmp."},
          {"Time":"2026-12-21T19:52:29.0000000+02:00","Id":153,"Provider":"nvlddmkm","Msg":"GPU driver reset event."},
          {"Time":"2026-12-21T19:52:28.0000000+02:00","Id":4101,"Provider":"Display","Msg":"Display driver nvlddmkm stopped responding and has successfully recovered."}
        ]
        """;

    [Fact]
    public void ParseCrashEvents_SummarisesRealWorldGpuCrashPattern()
    {
        AipCrashEvidence evidence = AipProtectionService.ParseCrashEvents(CrashJson);

        Assert.Equal(1, evidence.BugChecks);
        Assert.Equal(2, evidence.KernelPowerEvents);
        Assert.Equal(1, evidence.WerDriverBlames);
        Assert.Equal(2, evidence.DriverResets); // nvlddmkm 153 + Display 4101
        Assert.Equal(new[] { "nvlddmkm.sys" }, evidence.SuspectedDrivers.ToArray());
        // Only the stop code, never the parenthesised arguments.
        Assert.Equal(new[] { "0x00000050" }, evidence.StopCodes.ToArray());
        Assert.True(evidence.GpuDriverSuspect);
        Assert.NotNull(evidence.LastCrashLocal);
        Assert.Equal(2, evidence.LastCrashLocal!.Value.Hour);
        Assert.Contains("bugcheck", evidence.Summary);
        Assert.Contains("Kernel-Power 41", evidence.Summary);
        Assert.Contains("nvlddmkm.sys", evidence.Summary);
    }

    [Fact]
    public void ParseCrashEvents_EmptyOrGarbage_IsClean()
    {
        foreach (string? input in new[] { null, "", "[]", "not json", "{}" })
        {
            AipCrashEvidence e = AipProtectionService.ParseCrashEvents(input);
            Assert.Equal(0, e.BugChecks);
            Assert.Equal(0, e.KernelPowerEvents);
            Assert.Equal(0, e.DriverResets);
            Assert.False(e.GpuDriverSuspect);
            Assert.Empty(e.SuspectedDrivers);
        }
        Assert.Equal("No crash events in the last 14 days.", AipProtectionService.ParseCrashEvents("[]").Summary);
    }

    [Fact]
    public void ParseCrashEvents_NonGpuDriverBlame_IsNotGpuSuspect()
    {
        const string json = """
            [{"Time":"2026-12-20T10:00:00Z","Id":1019,"Provider":"Microsoft-Windows-WER-SystemErrorReporting","Msg":"Possibly related driver: rtwlane.sys."},
             {"Time":"2026-12-20T09:59:00Z","Id":1001,"Provider":"Microsoft-Windows-WER-SystemErrorReporting","Msg":"The bugcheck was: 0x000000D1 (0x0, 0x0, 0x0, 0x0)."}]
            """;
        AipCrashEvidence e = AipProtectionService.ParseCrashEvents(json);
        Assert.False(e.GpuDriverSuspect);
        Assert.Equal(new[] { "rtwlane.sys" }, e.SuspectedDrivers.ToArray());
        Assert.Equal(new[] { "0x000000D1" }, e.StopCodes.ToArray());
    }

    [Fact]
    public void ParseDevices_ReadsGpuProblemAndServiceRows()
    {
        const string json = """
            [{"Kind":"gpu","Name":"NVIDIA GeForce RTX 3080","Status":"OK","DriverVersion":"32.0.16.2147","DriverDate":"2026-11-28","ProblemCode":0},
             {"Kind":"pnp","Name":"PCI Simple Communications Controller","Status":"Error","DriverVersion":"","DriverDate":"","ProblemCode":28},
             {"Kind":"service","Name":"nvlddmkm","Status":"Running","DriverVersion":"","DriverDate":"","ProblemCode":0}]
            """;
        var devices = AipProtectionService.ParseDevices(json);
        Assert.Equal(3, devices.Count);
        Assert.Equal("NVIDIA GeForce RTX 3080", devices[0].Name);
        Assert.Equal("32.0.16.2147", devices[0].DriverVersion);
        Assert.Equal(28, devices[1].ProblemCode);
        Assert.Equal("service", devices[2].Kind);
        Assert.Empty(AipProtectionService.ParseDevices("garbage"));
        Assert.Empty(AipProtectionService.ParseDevices(null));
    }

    [Theory]
    [InlineData("No component store corruption detected.\r\nThe operation completed successfully.", "clean")]
    [InlineData("The component store is repairable.\r\nThe operation completed successfully.", "repairable")]
    [InlineData("", "unknown")]
    public void InterpretDismCheckHealth(string output, string expected)
        => Assert.Equal(expected, AipProtectionService.InterpretDismCheckHealth(output));

    [Theory]
    [InlineData("The restore operation completed successfully.", true, "ok")]
    [InlineData("Error: 0x800f081f", false, "failed")]
    [InlineData("Error: 0x800f081f", true, "failed")]
    [InlineData("something else", true, "unknown")]
    public void InterpretDismRestore(string output, bool succeeded, string expected)
        => Assert.Equal(expected, AipProtectionService.InterpretDismRestore(output, succeeded));

    [Theory]
    [InlineData("Windows Resource Protection did not find any integrity violations.", "clean")]
    [InlineData("Windows Resource Protection found corrupt files and successfully repaired them.", "repaired")]
    [InlineData("Windows Resource Protection found corrupt files but was unable to fix some of them.", "cannot-repair")]
    [InlineData("Verification 42% complete.", "unknown")]
    public void InterpretSfcResult(string output, string expected)
        => Assert.Equal(expected, AipProtectionService.InterpretSfcResult(output));

    [Fact]
    public void HealthScore_PenalisesUnresolvedFindings_FixedOnesBarely()
    {
        var ok = new[] { (AipSeverity.Ok, false), (AipSeverity.Info, false) };
        Assert.Equal(99, AipProtectionService.ComputeHealthScore(ok)); // info costs 1

        Assert.Equal(78, AipProtectionService.ComputeHealthScore(new[] { (AipSeverity.Critical, false), (AipSeverity.Ok, false) }));
        Assert.Equal(91, AipProtectionService.ComputeHealthScore(new[] { (AipSeverity.Warning, false) }));
        Assert.Equal(98, AipProtectionService.ComputeHealthScore(new[] { (AipSeverity.Critical, true) }));
        Assert.Equal(0, AipProtectionService.ComputeHealthScore(Enumerable.Repeat((AipSeverity.Critical, false), 10)));
        Assert.Equal(100, AipProtectionService.ComputeHealthScore(Array.Empty<(AipSeverity, bool)>()));
    }

    [Theory]
    [InlineData(100, "PROTECTED")]
    [InlineData(90, "PROTECTED")]
    [InlineData(89, "STABLE")]
    [InlineData(75, "STABLE")]
    [InlineData(74, "ATTENTION NEEDED")]
    [InlineData(55, "ATTENTION NEEDED")]
    [InlineData(54, "AT RISK")]
    [InlineData(0, "AT RISK")]
    public void VerdictForScore_Boundaries(int score, string expected)
        => Assert.Equal(expected, AipProtectionService.VerdictForScore(score).Verdict);

    [Fact]
    public void FormatReport_IncludesSafetyNoteFixesFindingsAndLiveHolders()
    {
        var startUtc = new DateTime(2026, 12, 22, 1, 0, 0, DateTimeKind.Utc);
        var report = new AipReport(
            startUtc, startUtc.AddSeconds(42.5), 78, "STABLE", "#38BDF8", DeepScanRan: true, Cancelled: false,
            Findings: new[]
            {
                new AipFinding("Crashes", AipSeverity.Critical, "GPU driver crash evidence: nvlddmkm.sys", "1 bugcheck · nvlddmkm.sys", "Update the GPU driver.", true, "pnputil /scan-devices"),
                new AipFinding("Windows", AipSeverity.Ok, "System files (SFC) are clean", "No integrity violations.", "No action needed.", false, null),
            },
            FixesApplied: new[] { "GPU / device rescan: pnputil /scan-devices" },
            LiveHolders: new[] { "GPU: 63 °C, top: dwm", "DISK I/O: chrome 2.1 MB/s" },
            StepsLog: new[] { "[System snapshot] DONE: ok" },
            ReportFilePath: @"C:\temp\aip-20261222-010000.txt");

        string text = AipProtectionService.FormatReport(report, startUtc.ToLocalTime(), startUtc.AddSeconds(42.5).ToLocalTime());

        Assert.Contains("FANZi AiP - Artificial Intelligence Protection by Ionity Global", text);
        Assert.Contains("78/100 - STABLE", text);
        Assert.Contains("FIXES APPLIED (1)", text);
        Assert.Contains("GPU / device rescan: pnputil /scan-devices", text);
        Assert.Contains("LIVE RESOURCE HOLDERS (2)", text);
        Assert.Contains("DISK I/O: chrome 2.1 MB/s", text);
        Assert.Contains("[FIXED] Crashes: GPU driver crash evidence: nvlddmkm.sys", text);
        Assert.Contains("fix    : pnputil /scan-devices", text);
        Assert.Contains("[OK] Windows: System files (SFC) are clean", text);
        Assert.Contains("no files, dumps, caches or logs are deleted", text);
        Assert.Contains("Deep Windows integrity (DISM + SFC)", text);
        Assert.Contains("STEP LOG (1)", text);
    }

    [Fact]
    public void RegistrySnapshot_IsReadOnlyAndNeverThrows()
    {
        AipRegistrySnapshot snap = AipProtectionService.ReadRegistrySnapshot();
        Assert.True(snap.StartupEntries >= 0);
        Assert.True(snap.TdrDelay is null or >= 0);
        Assert.True(snap.CrashDumpEnabled is null or >= 0);
    }

    [Fact]
    public void FirstUsefulLine_SkipsProgressAndDismBanner()
    {
        string output = "Deployment Image Servicing and Management tool\r\n[=====  25.0%  ]\r\nNo component store corruption detected.\r\n";
        Assert.Equal("No component store corruption detected.", AipProtectionService.FirstUsefulLine(output));
        Assert.Equal("", AipProtectionService.FirstUsefulLine(""));
    }

    [Fact]
    public void ReportViewModel_MapsFixBadgeAndColors()
    {
        var fixedFinding = new Fanzi.FanControl.ViewModels.AipFindingVm(
            new AipFinding("Registry", AipSeverity.Warning, "TDR", "detail", "advice", true, "TdrDelay -> 10"));
        Assert.Equal("FIXED", fixedFinding.SeverityText);
        Assert.Equal("#34D399", fixedFinding.ColorHex);
        Assert.True(fixedFinding.HasFix);
        Assert.Contains("TdrDelay -> 10", fixedFinding.FixLine);

        var openCritical = new Fanzi.FanControl.ViewModels.AipFindingVm(
            new AipFinding("Crashes", AipSeverity.Critical, "Crash", "detail", "advice", false, null));
        Assert.Equal("CRITICAL", openCritical.SeverityText);
        Assert.Equal("#F87171", openCritical.ColorHex);
        Assert.False(openCritical.HasFix);
    }
}

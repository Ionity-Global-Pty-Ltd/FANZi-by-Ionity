using Fanzi.FanControl.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Fanzi.FanControl.Tests;

// ───────────────────────────── diagnostics folder ─────────────────────────────

[Collection("AppLog")]
public sealed class DiagnosticsFolderV15Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fanzi-diag-v15-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        DiagnosticsFolder.Apply(string.Empty);
        AppLog.ResetToDefaults();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void Apply_CustomFolder_CreatesTree_RoutesLogsAndTelemetry()
    {
        string root = Path.Combine(_dir, "MyStats");
        string applied = DiagnosticsFolder.Apply(root);

        Assert.Equal(Path.GetFullPath(root), applied);
        Assert.True(DiagnosticsFolder.IsCustom);
        Assert.False(DiagnosticsFolder.UsingFallback);
        foreach (string sub in new[] { "logs", "telemetry", "network", "gpu", "metrics", "exports" })
            Assert.True(Directory.Exists(Path.Combine(root, sub)), sub + " sub-folder missing");
        Assert.Equal(Path.Combine(root, "logs"), AppLog.LogDirectory);
        Assert.Equal(Path.Combine(root, "network"), DiagnosticsFolder.NetworkDirectory);
        Assert.Equal(Path.Combine(root, "gpu"), DiagnosticsFolder.GpuDirectory);

        var telemetry = new TelemetryLogService();
        Assert.Equal(Path.Combine(root, "telemetry"), telemetry.TelemetryDirectory);
        Assert.Equal(Path.Combine(root, "logs"), telemetry.LogsDirectory);

        AppLog.Info("diagnostics-folder-v15-test");
        string logFile = Directory.GetFiles(Path.Combine(root, "logs"), "*.log").Single();
        Assert.Contains("diagnostics-folder-v15-test", File.ReadAllText(logFile));
    }

    [Fact]
    public void Apply_UnwritableFolder_FallsBackToDefaultAndSaysWhy()
    {
        Directory.CreateDirectory(_dir);
        string blocker = Path.Combine(_dir, "not-a-folder");
        File.WriteAllText(blocker, "x");

        string applied = DiagnosticsFolder.Apply(Path.Combine(blocker, "child"));

        Assert.Equal(DiagnosticsFolder.DefaultRootPath, applied);
        Assert.True(DiagnosticsFolder.UsingFallback);
        Assert.False(DiagnosticsFolder.IsCustom);
        Assert.Contains("not writable", DiagnosticsFolder.FallbackReason);
    }

    [Fact]
    public void Apply_Blank_ReturnsToDefaultRoot()
    {
        DiagnosticsFolder.Apply(Path.Combine(_dir, "custom"));
        Assert.True(DiagnosticsFolder.IsCustom);

        string applied = DiagnosticsFolder.Apply("   ");

        Assert.Equal(DiagnosticsFolder.DefaultRootPath, applied);
        Assert.False(DiagnosticsFolder.IsCustom);
        Assert.False(DiagnosticsFolder.UsingFallback);
        Assert.Equal(string.Empty, DiagnosticsFolder.FallbackReason);
    }

    [Fact]
    public void AppSettings_DefaultDiagnosticsOptions_AreSafe()
    {
        var settings = new Fanzi.FanControl.Models.AppSettings();
        Assert.Equal(string.Empty, settings.DiagnosticsFolder);
        Assert.Equal(30, settings.DiagnosticsRetentionDays);
        Assert.True(settings.NetworkUsageHistoryEnabled);
        Assert.True(settings.GpuUsageHistoryEnabled);

        settings.DiagnosticsFolder = "  ";
        settings.DiagnosticsRetentionDays = 99999;
        settings.Normalize();
        Assert.Equal(string.Empty, settings.DiagnosticsFolder);
        Assert.Equal(365, settings.DiagnosticsRetentionDays);

        settings.DiagnosticsRetentionDays = 0;
        settings.Normalize();
        Assert.Equal(1, settings.DiagnosticsRetentionDays);
    }
}

// ───────────────────────────── daily metric files ─────────────────────────────

public sealed class MetricsLogFileV15Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fanzi-metrics-v15-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void AppendLines_ThenReadLines_RoundTripsPerDay()
    {
        var day = new DateTime(2026, 12, 22);
        MetricsLogFile.AppendLines(_dir, "network", day, new[] { "{\"a\":1}", "{\"a\":2}" }, 30, day);
        MetricsLogFile.AppendLines(_dir, "network", day.AddDays(-1), new[] { "{\"a\":0}" }, 30, day);

        Assert.Equal(new[] { "{\"a\":1}", "{\"a\":2}" }, MetricsLogFile.ReadLines(_dir, "network", day).ToArray());
        Assert.Equal(new[] { "{\"a\":0}" }, MetricsLogFile.ReadLines(_dir, "network", day.AddDays(-1)).ToArray());
        Assert.Equal(new[] { day.AddDays(-1), day }, MetricsLogFile.AvailableDates(_dir, "network").ToArray());
        Assert.Empty(MetricsLogFile.ReadLines(_dir, "network", day.AddDays(-5)));
    }

    [Fact]
    public void Prune_RemovesDaysOlderThanRetention_AndKeepsBoundaryDay()
    {
        var today = new DateTime(2026, 12, 22);
        foreach (int age in new[] { 0, 6, 7, 8, 30 })
        {
            var day = today.AddDays(-age);
            MetricsLogFile.AppendLines(_dir, "gpu", day, new[] { "{\"t\":\"x\"}" }, 365, today);
        }

        MetricsLogFile.Prune(_dir, "gpu", today, retentionDays: 7);

        var dates = MetricsLogFile.AvailableDates(_dir, "gpu");
        Assert.Equal(new[] { today.AddDays(-6), today }, dates.ToArray());
    }
}

// ───────────────────────────── network usage tracker ─────────────────────────────

public sealed class NetworkUsageTrackerV15Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fanzi-net-v15-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime NowUtc = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static string Row(DateTime minuteUtc, int pid, string proc, string ip, int port, string? host, string proto, long down, long up)
    {
        string t = minuteUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        string h = host is null ? "" : $",\"h\":\"{host}\"";
        return $"{{\"t\":\"{t}\",\"pid\":{pid},\"p\":\"{proc}\",\"r\":\"{ip}\",\"rp\":{port}{h},\"proto\":\"{proto}\",\"d\":{down},\"u\":{up}}}";
    }

    private void WriteToday(params string[] rows)
    {
        Directory.CreateDirectory(_dir);
        string path = MetricsLogFile.PathFor(_dir, NetworkUsageTracker.FilePrefix, NowUtc.ToLocalTime().Date);
        File.WriteAllLines(path, rows);
    }

    [Fact]
    public void RecentSnapshot_RanksTopToLow_AndAggregatesDestinationsAndActiveMinutes()
    {
        WriteToday(
            Row(NowUtc.AddMinutes(-10), 100, "chrome", "142.250.1.10", 443, "Google", "TCP", 1_000_000, 1_000),
            Row(NowUtc.AddMinutes(-9), 100, "chrome", "142.250.1.10", 443, "Google", "TCP", 500_000, 500),
            Row(NowUtc.AddMinutes(-9), 100, "chrome", "151.101.1.5", 443, null, "TCP", 250_000, 0),
            Row(NowUtc.AddMinutes(-30), 200, "dwm", "20.1.2.3", 443, "Microsoft", "TCP", 100, 50),
            // 90 minutes old: outside the 60-minute window and must not count.
            Row(NowUtc.AddMinutes(-90), 300, "oldapp", "93.184.216.34", 80, null, "TCP", 9_000_000, 0));

        using var tracker = new NetworkUsageTracker(_dir, () => NowUtc);
        NetworkUsageSnapshot snap = tracker.GetRecentSnapshot(TimeSpan.FromMinutes(60));

        Assert.Equal(new[] { "chrome", "dwm" }, snap.Rows.Select(r => r.ProcessName).ToArray());
        NetworkUsageRow chrome = snap.Rows[0];
        Assert.Equal(1_750_000, chrome.DownBytes);
        Assert.Equal(1_500, chrome.UpBytes);
        Assert.Equal(TimeSpan.FromMinutes(2), chrome.ActiveDuration);
        Assert.Equal(2, chrome.Flows.Count);
        Assert.Equal("142.250.1.10", chrome.Flows[0].RemoteAddress);
        Assert.Equal(443, chrome.Flows[0].RemotePort);
        Assert.Equal(1_500_000, chrome.Flows[0].DownBytes);
        Assert.Equal("Google", chrome.Flows[0].RemoteHost);
        Assert.Equal("TCP", chrome.Flows[0].Protocol);
        Assert.Equal("dwm", snap.Rows[1].ProcessName);
        Assert.Equal(1_750_100, snap.TotalDownBytes);
        Assert.Equal(1_550, snap.TotalUpBytes);
        Assert.Equal(NowUtc.AddMinutes(-60), snap.FromUtc);
        Assert.Equal(NowUtc, snap.ToUtc);
        // 61 minute points (start minute .. current minute); the two busiest minutes carry the bytes.
        Assert.Equal(61, snap.Timeline.Count);
        Assert.Equal(1_000_000, snap.Timeline.Single(p => p.MinuteUtc == NowUtc.AddMinutes(-10)).DownBytes);
        Assert.Equal(750_000, snap.Timeline.Single(p => p.MinuteUtc == NowUtc.AddMinutes(-9)).DownBytes);
        Assert.DoesNotContain(snap.Timeline, p => p.DownBytes >= 9_000_000);
    }

    [Fact]
    public void HistorySnapshot_ReadsTheSavedDay_AggregatesByProcess()
    {
        DateTime localDay = NowUtc.ToLocalTime().Date;
        DateTime tenLocal = localDay.AddHours(10);
        DateTime elevenLocal = localDay.AddHours(11).AddMinutes(5);
        DateTime tenUtc = tenLocal.ToUniversalTime();
        DateTime elevenUtc = elevenLocal.ToUniversalTime();
        string path = MetricsLogFile.PathFor(_dir, NetworkUsageTracker.FilePrefix, localDay);
        Directory.CreateDirectory(_dir);
        File.WriteAllLines(path, new[]
        {
            Row(tenUtc, 7, "msedge", "52.1.2.3", 443, "Microsoft", "TCP", 4_000, 200),
            Row(elevenUtc, 7, "msedge", "52.1.2.3", 443, "Microsoft", "TCP", 6_000, 300),
            Row(elevenUtc, 7, "msedge", "1.1.1.1", 853, "Cloudflare", "TCP", 1_000, 0),
            Row(elevenUtc, 8, "onedrive", "13.1.2.3", 443, "Microsoft OneDrive", "TCP", 500, 500),
        });

        using var tracker = new NetworkUsageTracker(_dir, () => NowUtc);
        NetworkUsageSnapshot snap = tracker.GetHistorySnapshot(localDay);

        Assert.Equal(localDay, snap.FromUtc.ToLocalTime().Date);
        Assert.Equal(2, snap.Rows.Count);
        Assert.Equal("msedge", snap.Rows[0].ProcessName);
        Assert.Equal(11_000, snap.Rows[0].DownBytes);
        Assert.Equal(500, snap.Rows[0].UpBytes);
        Assert.Equal(TimeSpan.FromMinutes(2), snap.Rows[0].ActiveDuration);
        Assert.Equal(2, snap.Rows[0].Flows.Count);
        Assert.Equal("onedrive", snap.Rows[1].ProcessName);
        Assert.Equal(11_500, snap.TotalDownBytes);
        Assert.Equal(1000, snap.TotalUpBytes);
        Assert.Equal(1440, snap.Timeline.Count);
        Assert.Equal(6_000 + 1_000 + 500, snap.Timeline.Single(p => p.MinuteUtc == elevenUtc).DownBytes);
        Assert.Contains(localDay, tracker.GetAvailableDates());
    }

    [Fact]
    public void EmptyHistoryFile_ReturnsEmptySnapshot_NotAnException()
    {
        using var tracker = new NetworkUsageTracker(Path.Combine(_dir, "missing"), () => NowUtc);
        NetworkUsageSnapshot snap = tracker.GetRecentSnapshot(TimeSpan.FromMinutes(60));
        Assert.Empty(snap.Rows);
        Assert.Equal(0, snap.TotalDownBytes);
        Assert.Equal(61, snap.Timeline.Count);
        Assert.Empty(tracker.GetAvailableDates());
    }

    [Fact]
    public void Start_WithoutElevation_ReportsHonestStatus_NeverFakesBytes()
    {
        using var tracker = new NetworkUsageTracker(_dir, () => NowUtc);
        bool started = tracker.Start();
        if (!started)
        {
            Assert.False(tracker.PerProcessBytesAvailable);
            Assert.False(string.IsNullOrWhiteSpace(tracker.Status));
        }
        else
        {
            Assert.True(tracker.PerProcessBytesAvailable);
        }
        // Either way no per-process byte count exists without real capture.
        Assert.Empty(tracker.GetRecentSnapshot(TimeSpan.FromMinutes(60)).Rows);
    }

    [Theory]
    [InlineData("142.250.1.10", "ams15s36-in-f14.1e100.net", null, "Google")]
    [InlineData("142.250.1.10", "rr1---sn-abc.googlevideo.com", null, "YouTube")]
    [InlineData("20.1.2.3", "outlook.office365.com", null, "Microsoft 365")]
    [InlineData("151.101.1.5", "foo.fastly.net", null, "Fastly CDN")]
    [InlineData("192.168.1.20", "router", null, "Local network")]
    [InlineData("10.0.0.5", null, null, "Local network")]
    [InlineData("127.0.0.1", null, null, "This PC")]
    [InlineData("93.184.216.34", "example.com.", null, "example.com")]
    [InlineData("93.184.216.34", null, null, "")]
    [InlineData("93.184.216.34", null, "FallbackLabel", "FallbackLabel")]
    public void DescribeHost_LabelsProvidersAndFallsBackHonestly(string ip, string? ptr, string? fallback, string expected)
        => Assert.Equal(expected, NetworkUsageTracker.DescribeHost(ip, ptr, fallback));

    [Theory]
    [InlineData(443, "https")]
    [InlineData(80, "http")]
    [InlineData(53, "dns")]
    [InlineData(12345, "")]
    public void PortServiceName_MapsCommonPorts(int port, string expected)
        => Assert.Equal(expected, NetworkUsageTracker.PortServiceName(port));

    [Fact]
    public void NetworkManagerFormatsBytes_TopToLowFriendly()
    {
        Assert.Equal("0 B", NetworkManagerViewModelFormat(0));
        Assert.Equal("1.5 KB", NetworkManagerViewModelFormat(1536));
        Assert.Equal("2.00 MB", NetworkManagerViewModelFormat(2 * 1024 * 1024));
        Assert.Equal("1.00 GB", NetworkManagerViewModelFormat(1024L * 1024 * 1024));
    }

    private static string NetworkManagerViewModelFormat(long bytes) =>
        Fanzi.FanControl.ViewModels.NetworkManagerViewModel.FormatBytes(bytes);
}

// ───────────────────────────── GPU usage tracker ─────────────────────────────

public sealed class GpuUsageTrackerV15Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fanzi-gpu-v15-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static GpuUsageSample Sample(DateTime utc, double gpu, double mem, double temp, double fan, double power, params GpuProcessReading[] procs)
        => new(utc, new GpuSummary(temp, fan, power, mem, 10240, gpu), procs);

    [Fact]
    public void Samples_AreFlushedPerMinute_AndAggregatedForRecentAndHistory()
    {
        var t0 = new DateTime(2026, 12, 22, 10, 0, 10, DateTimeKind.Utc);
        DateTime now = t0;
        using var tracker = new GpuUsageTracker(_dir, () => now);
        tracker.HistoryEnabled = true;
        tracker.RetentionDays = 30;

        // Minute 10:00 - three samples, peaks must win.
        tracker.InjectSampleForTests(Sample(t0, 30, 3000, 70, 50, 150,
            new GpuProcessReading(100, "game", 40, 2500, 100), new GpuProcessReading(200, "dwm", 2, 200, 10)));
        tracker.InjectSampleForTests(Sample(t0.AddSeconds(3), 35, 3100, 72, 55, 160,
            new GpuProcessReading(100, "game", 45, 2600, 100)));
        tracker.InjectSampleForTests(Sample(t0.AddSeconds(6), 20, 3000, 71, 54, 155,
            new GpuProcessReading(100, "game", 20, 2600, 100)));
        // Minute 10:01 - rolls and flushes 10:00.
        tracker.InjectSampleForTests(Sample(t0.AddMinutes(1), 25, 2800, 68, 50, 140,
            new GpuProcessReading(100, "game", 30, 2400, 100)));
        now = t0.AddMinutes(1).AddSeconds(30);

        string today = t0.ToLocalTime().Date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        string file = Path.Combine(_dir, "gpu-" + today + ".jsonl");
        Assert.True(File.Exists(file));
        string[] lines = File.ReadAllLines(file);
        Assert.Equal(3, lines.Length); // 1 summary + 2 processes for 10:00; 10:01 still in memory
        Assert.Contains(lines, l => l.Contains("\"k\":\"s\"") && l.Contains("\"g\":35"));
        Assert.Contains(lines, l => l.Contains("\"p\":\"game\"") && l.Contains("\"d\":2600"));
        Assert.Contains(lines, l => l.Contains("\"p\":\"dwm\""));

        // vram_watch.txt is written in the same layout as the PowerShell watch loop.
        string watch = File.ReadAllText(Path.Combine(_dir, "vram_watch.txt"));
        Assert.Contains("=== 2026-12-22", watch);
        Assert.Contains("72.00 \u00B0C, 55 %, 160.00 W, 3100 MiB, 10240 MiB, 35 %", watch);
        Assert.Contains("2600 MB | PID 100    | game", watch);
        Assert.Contains("200 MB | PID 200    | dwm", watch);

        // Last 60 minutes = flushed 10:00 + live 10:01.
        GpuUsageSnapshot recent = tracker.GetRecentSnapshot(TimeSpan.FromMinutes(60));
        Assert.Equal(2, recent.SampleMinutes);
        Assert.Equal(35d, recent.PeakGpuPercent);
        Assert.Equal(3100d, recent.PeakMemoryUsedMb);
        Assert.Equal(72d, recent.PeakTemperatureC);
        Assert.Equal(160d, recent.PeakPowerW);
        Assert.Equal(55d, recent.PeakFanPercent);
        Assert.Equal(10240d, recent.MemoryTotalMb);
        Assert.Equal(61, recent.Timeline.Count);

        GpuProcessUsageRow game = recent.Rows.Single(r => r.ProcessName == "game");
        Assert.Equal(TimeSpan.FromMinutes(2), game.HeldDuration);
        Assert.Equal(45d, game.PeakGpuPercent);
        Assert.Equal(2600d, game.PeakDedicatedMb);
        GpuProcessUsageRow dwm = recent.Rows.Single(r => r.ProcessName == "dwm");
        Assert.Equal(TimeSpan.FromMinutes(1), dwm.HeldDuration);

        // Flush the live minute: the saved day must aggregate to the same numbers.
        tracker.FlushForTests();
        DateTime localDay = t0.ToLocalTime().Date;
        Assert.Contains(localDay, tracker.GetAvailableDates());
        GpuUsageSnapshot history = tracker.GetHistorySnapshot(localDay);
        Assert.Equal(2, history.SampleMinutes);
        Assert.Equal(35d, history.PeakGpuPercent);
        Assert.Equal(3100d, history.PeakMemoryUsedMb);
        Assert.Equal(2, history.Rows.Count);
        Assert.Equal(TimeSpan.FromMinutes(2), history.Rows.Single(r => r.ProcessName == "game").HeldDuration);
        Assert.Equal(1440, history.Timeline.Count);
        Assert.Equal(5, File.ReadAllLines(file).Length); // 10:00 (3) + 10:01 (2)
    }

    [Fact]
    public void HistoryOff_KeepsLiveSamplingButWritesNothing()
    {
        var t0 = new DateTime(2026, 12, 22, 10, 0, 10, DateTimeKind.Utc);
        using var tracker = new GpuUsageTracker(_dir, () => t0) { HistoryEnabled = false };
        tracker.InjectSampleForTests(Sample(t0, 30, 3000, 70, 50, 150, new GpuProcessReading(100, "game", 40, 2500, 100)));
        tracker.InjectSampleForTests(Sample(t0.AddMinutes(1), 20, 2900, 69, 50, 145, new GpuProcessReading(100, "game", 20, 2400, 100)));
        tracker.FlushForTests();

        Assert.NotNull(tracker.Latest);
        Assert.Equal("game", tracker.Latest!.Processes[0].ProcessName);
        Assert.False(Directory.Exists(_dir) && Directory.GetFiles(_dir).Length > 0);
        Assert.False(File.Exists(Path.Combine(_dir, "vram_watch.txt")));
    }

    [Fact]
    public void ProcessBelowActiveThresholds_IsNotCountedAsHoldingTheGpu()
    {
        var t0 = new DateTime(2026, 12, 22, 10, 0, 10, DateTimeKind.Utc);
        using var tracker = new GpuUsageTracker(_dir, () => t0);
        tracker.InjectSampleForTests(Sample(t0, 50, 5000, 70, 50, 150,
            new GpuProcessReading(300, "background", 0.5, 5, 0),   // below 1 % and 10 MB
            new GpuProcessReading(301, "vramhog", 0.2, 4000, 0))); // VRAM alone counts as holding the GPU
        tracker.FlushForTests();

        GpuUsageSnapshot snap = tracker.GetRecentSnapshot(TimeSpan.FromMinutes(60));
        Assert.Equal(0, snap.Rows.Single(r => r.ProcessName == "background").HeldMinutes);
        Assert.Equal(1, snap.Rows.Single(r => r.ProcessName == "vramhog").HeldMinutes);
    }

    [Fact]
    public void FormatNvidiaLine_MatchesTheWatchLoopLayout()
    {
        Assert.Equal("73.25 \u00B0C, 64 %, 179.07 W, 2699 MiB, 10240 MiB, 32 %",
            GpuSummary.FormatNvidiaLine(73.25, 64, 179.07, 2699, 10240, 32));
        Assert.Equal("73.00 \u00B0C, 64 %, 179.00 W, 2699 MiB, 10240 MiB, 32 %",
            GpuSummary.FormatNvidiaLine(73.0, 64.0, 179.0, 2699, 10240, 32));
        Assert.Contains("N/A", GpuSummary.FormatNvidiaLine(null, null, null, null, null, null));
    }

    [Fact]
    public void MetricsChart_FormatsValuesWithoutCrashingOnGarbage()
    {
        Assert.Equal("512 B", Fanzi.FanControl.Controls.MetricsChart.FormatValue(512, "bytes"));
        Assert.Equal("1.5 KB", Fanzi.FanControl.Controls.MetricsChart.FormatValue(1536, "bytes"));
        Assert.Equal("2.00 MB", Fanzi.FanControl.Controls.MetricsChart.FormatValue(2 * 1024 * 1024, "bytes"));
        Assert.Equal("32%", Fanzi.FanControl.Controls.MetricsChart.FormatValue(32, "percent"));
        Assert.Equal("1.5 GB", Fanzi.FanControl.Controls.MetricsChart.FormatValue(1536, "mb"));
        Assert.Equal("0%", Fanzi.FanControl.Controls.MetricsChart.FormatValue(double.NaN, "percent"));
    }
}

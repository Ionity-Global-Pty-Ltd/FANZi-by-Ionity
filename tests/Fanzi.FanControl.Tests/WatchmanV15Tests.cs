using Fanzi.FanControl.Models;
using Fanzi.FanControl.Services;
using Fanzi.FanControl.Services.Tools;
using System;
using System.Linq;

namespace Fanzi.FanControl.Tests;

public sealed class WatchmanV15Tests
{
    private static WatchmanReading Reading(
        double? cpu = 60, double? gpu = 60, double? gpuLoad = 30,
        double? vramUsed = 2000, double? vramTotal = 10000,
        double? ram = 40, double? cpuLoad = 20, double? threshold = 95)
        => new(cpu, gpu, gpuLoad, vramUsed, vramTotal, ram, cpuLoad, threshold);

    [Fact]
    public void CoolReading_ProducesNoAlerts_AndSummarises()
    {
        var watchman = new WatchmanService();
        Assert.Empty(watchman.Evaluate(Reading()));
        Assert.Equal(0, watchman.AlertsRaised);
        Assert.Equal("CPU 60 °C · GPU 60 °C · GPU load 30% · VRAM 2000/10000 MB (20%) · RAM 40% · CPU load 20%",
            WatchmanService.Summarise(Reading()));
    }

    [Theory]
    [InlineData(90, 0)]
    [InlineData(95, 1)]
    [InlineData(99, 1)]
    [InlineData(100, 1)]
    public void CpuTemperature_UsesTheUsersAlertThreshold(double cpuTemp, int expectedAlerts)
    {
        var watchman = new WatchmanService();
        var alerts = watchman.Evaluate(Reading(cpu: cpuTemp, threshold: 95));
        Assert.Equal(expectedAlerts, alerts.Count);
        if (expectedAlerts == 1)
        {
            Assert.Equal("cpu-temp", alerts[0].Key);
            Assert.Contains("95 °C alert line", alerts[0].Message);
        }
    }

    [Fact]
    public void CpuTemperature_WarningAtThreshold_ErrorAtThresholdPlusFive()
    {
        var low = new WatchmanService().Evaluate(Reading(cpu: 96, threshold: 95));
        Assert.Single(low);
        Assert.Equal(AppAlertLevel.Warning, low[0].Level);

        var high = new WatchmanService().Evaluate(Reading(cpu: 100, threshold: 95));
        Assert.Single(high);
        Assert.Equal(AppAlertLevel.Error, high[0].Level);
        Assert.Contains("CPU at 100 °C", high[0].Title);
    }

    [Fact]
    public void CpuTemperature_CustomThreshold_IsRespected()
    {
        Assert.Empty(new WatchmanService().Evaluate(Reading(cpu: 84, threshold: 85)));
        var alerts = new WatchmanService().Evaluate(Reading(cpu: 85, threshold: 85));
        Assert.Single(alerts);
        Assert.Contains("85 °C alert line", alerts[0].Message);
    }

    [Theory]
    [InlineData(84, 0, null)]
    [InlineData(85, 1, AppAlertLevel.Warning)]
    [InlineData(91, 1, AppAlertLevel.Warning)]
    [InlineData(92, 1, AppAlertLevel.Error)]
    [InlineData(97, 1, AppAlertLevel.Error)]
    public void GpuTemperature_WarnsAt85_ErrorsAt92(double gpuTemp, int expected, AppAlertLevel? level)
    {
        var alerts = new WatchmanService().Evaluate(Reading(gpu: gpuTemp));
        Assert.Equal(expected, alerts.Count);
        if (expected == 1)
        {
            Assert.Equal("gpu-temp", alerts[0].Key);
            Assert.Equal(level, alerts[0].Level);
            Assert.Contains("GPU at", alerts[0].Title);
        }
    }

    [Theory]
    [InlineData(8999, 10000, 0, null)]            // 89.99 %
    [InlineData(9000, 10000, 1, AppAlertLevel.Warning)]
    [InlineData(9699, 10000, 1, AppAlertLevel.Warning)]
    [InlineData(9700, 10000, 1, AppAlertLevel.Error)]
    public void Vram_WarnsAt90Percent_ErrorsAt97Percent(long usedMb, long totalMb, int expected, AppAlertLevel? level)
    {
        var alerts = new WatchmanService().Evaluate(Reading(vramUsed: usedMb, vramTotal: totalMb));
        Assert.Equal(expected, alerts.Count);
        if (expected == 1)
        {
            Assert.Equal("vram", alerts[0].Key);
            Assert.Equal(level, alerts[0].Level);
            Assert.Contains("HARDEN VRAM", alerts[0].Message);
        }
    }

    [Fact]
    public void Vram_UnknownTotal_DoesNotAlert()
    {
        Assert.Empty(new WatchmanService().Evaluate(Reading(vramUsed: 9000, vramTotal: null)));
        Assert.Empty(new WatchmanService().Evaluate(Reading(vramUsed: 9000, vramTotal: 0)));
    }

    [Theory]
    [InlineData(89, 0, null)]
    [InlineData(90, 1, AppAlertLevel.Warning)]
    [InlineData(95.9, 1, AppAlertLevel.Warning)]
    [InlineData(96, 1, AppAlertLevel.Error)]
    public void Ram_WarnsAt90_ErrorsAt96(double ram, int expected, AppAlertLevel? level)
    {
        var alerts = new WatchmanService().Evaluate(Reading(ram: ram));
        Assert.Equal(expected, alerts.Count);
        if (expected == 1)
        {
            Assert.Equal("ram", alerts[0].Key);
            Assert.Equal(level, alerts[0].Level);
        }
    }

    [Fact]
    public void SameTopic_RespectsCooldown_ThenAlertsAgain()
    {
        DateTime now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
        var watchman = new WatchmanService(() => now);
        var hot = Reading(cpu: 97, gpu: 93, ram: 92);

        var first = watchman.Evaluate(hot);
        Assert.Equal(3, first.Count); // cpu-temp, gpu-temp, ram
        Assert.Equal(3, watchman.AlertsRaised);

        now = now.AddMinutes(9);
        Assert.Empty(watchman.Evaluate(hot));

        now = now.AddMinutes(1);
        Assert.Equal(3, watchman.Evaluate(hot).Count);
        Assert.Equal(6, watchman.AlertsRaised);
    }

    [Fact]
    public void Cooldown_IsPerTopic_NewTopicStillAlerts()
    {
        DateTime now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
        var watchman = new WatchmanService(() => now);
        Assert.Single(watchman.Evaluate(Reading(cpu: 97)));
        now = now.AddMinutes(1);
        var next = watchman.Evaluate(Reading(cpu: 97, ram: 93));
        Assert.Single(next);
        Assert.Equal("ram", next[0].Key);
    }

    [Fact]
    public void DisabledWatchman_RaisesNothing()
    {
        var watchman = new WatchmanService { Enabled = false };
        Assert.Empty(watchman.Evaluate(Reading(cpu: 110, gpu: 100, vramUsed: 10000, vramTotal: 10000, ram: 100)));
        Assert.Equal(0, watchman.AlertsRaised);
    }

    [Fact]
    public void ResetCooldowns_LetsTheNextEvaluationAlertAgain()
    {
        DateTime now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
        var watchman = new WatchmanService(() => now);
        Assert.Single(watchman.Evaluate(Reading(cpu: 97)));
        Assert.Empty(watchman.Evaluate(Reading(cpu: 97)));
        watchman.ResetCooldowns();
        Assert.Single(watchman.Evaluate(Reading(cpu: 97)));
    }

    [Fact]
    public void Summarise_ShowsNaForMissingValues()
        => Assert.Contains("n/a", WatchmanService.Summarise(new WatchmanReading(null, null, null, null, null, null, null)));

    [Fact]
    public void HardeningPreset_MatchesTheReadmeHardenVramCommands()
    {
        var expected = new (string Hive, string SubKey, string Name, int Value)[]
        {
            ("HKLM", @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 1),
            ("HKLM", @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "TdrDelay", 10),
            ("HKLM", @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "TdrDdiDelay", 10),
            ("HKLM", @"SOFTWARE\Microsoft\Windows\Dwm", "OverlayTestMode", 5),
            ("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 0),
            ("HKLM", @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "ExcludeWUDriversInQualityUpdate", 1),
        };
        Assert.Equal(expected, AipProtectionService.HardeningValues);

        // Default flags: hardening + deep pass are part of the one-button run.
        var svc = new AipProtectionService();
        Assert.True(svc.VramHardening);
        Assert.True(svc.DeepScan);
    }

    [Fact]
    public void GpuSummary_KeepsPStateOptional()
    {
        var withoutPState = new GpuSummary(70, 50, 150, 3000, 10000, 30);
        Assert.Null(withoutPState.PState);
        Assert.Equal("73.25 °C, 64 %, 179.07 W, 2699 MiB, 10240 MiB, 32 %", GpuSummary.FormatNvidiaLine(73.25, 64, 179.07, 2699, 10240, 32));

        var withPState = new GpuSummary(70, 50, 150, 3000, 10000, 30, "P2");
        Assert.Equal("P2", withPState.PState);
    }
}

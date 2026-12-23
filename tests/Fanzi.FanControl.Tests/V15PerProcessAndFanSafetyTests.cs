using System;
using Fanzi.FanControl.Services;
using Fanzi.FanControl.ViewModels;
using Xunit;

namespace Fanzi.FanControl.Tests;

/// <summary>v15.0.1: per-process network actions, task sub-tab data, and the never-park-fans exit hold wording.</summary>
public sealed class V15PerProcessAndFanSafetyTests
{
    private static NetworkUsageRow Row(int pid, string name) =>
        new(pid, name, "", 100, 50, TimeSpan.FromMinutes(2), Array.Empty<NetworkFlowUsage>(), 40, 10);

    [Fact]
    public void Usage_row_exposes_per_process_actions_only_for_real_processes()
    {
        var live = new NetworkUsageRowVm(Row(1234, "chrome.exe"), 1, 150, 150, false, (_, _) => { }, isAlive: true);
        Assert.True(live.HasProcess);
        Assert.True(live.CanEndProcess);
        Assert.Contains("running", live.PidText);
        Assert.Equal(40, live.PeakDownBps);

        var dead = new NetworkUsageRowVm(Row(1234, "chrome.exe"), 1, 150, 150, false, (_, _) => { }, isAlive: false);
        Assert.True(dead.HasProcess);
        Assert.False(dead.CanEndProcess); // the End button is disabled for a process that already exited
        Assert.Contains("not running", dead.PidText);

        var idle = new NetworkUsageRowVm(Row(0, "System"), 2, 2, 2, false, (_, _) => { });
        Assert.False(idle.HasProcess);
        Assert.False(idle.CanEndProcess);
    }

    [Theory]
    [InlineData("Corsair iCUE LINK TITAN 360 RX", 3)]
    [InlineData("Corsair Hydro H150i ELITE CAPELLIX", 3)]
    [InlineData("Corsair Hydro H170i ELITE LCD", 3)]
    [InlineData("Corsair Hydro H115i RGB PRO XT", 2)]
    [InlineData("Corsair Hydro H100i RGB PLATINUM", 2)]
    [InlineData("Corsair Hydro H60", 1)]
    public void Corsair_AIO_radiator_fan_count_is_recognised(string model, int expected)
        => Assert.Equal(expected, CoolingChannelClassifier.CorsairRadiatorFanCount(model));

    [Fact]
    public void Corsair_cooler_pump_is_identified_and_protected()
    {
        var c = CoolingChannelClassifier.Classify("Pump", "Cooler", "Corsair iCUE LINK TITAN 360 RX");
        Assert.True(c.IsPump);
        string text = CoolingChannelClassifier.DescribePump("Pump", "Corsair iCUE LINK TITAN 360 RX");
        Assert.Contains("Corsair AIO", text);
        Assert.Contains("3-fan radiator", text);
        Assert.Equal("", CoolingChannelClassifier.DescribePump("Fan #3", "Nuvoton NCT6799D"));
    }

    [Fact]
    public void Cooling_cycle_defaults_are_scheduled_every_hour_and_as_needed()
    {
        var s = new Fanzi.FanControl.Models.AppSettings();
        Assert.Equal(60, s.CoolingCycleIntervalMinutes);
        Assert.True(s.CoolingCycleAsNeeded);
        Assert.Equal(20, MainWindowViewModel.CoolingCycleDurationSeconds);
    }

    [Fact]
    public void Deep_network_analysis_runs_30_seconds_and_formats_rates()
    {
        Assert.Equal(30, DeepNetworkAnalysisService.DurationSeconds);
        Assert.Equal("1.00 Mbps", DeepNetworkAnalysisService.FormatBps(1_000_000));
        Assert.Equal("500.0 Kbps", DeepNetworkAnalysisService.FormatBps(500_000));
        Assert.Equal("2.0 KB", DeepNetworkAnalysisService.FormatBytes(2048));
    }

    [Fact]
    public void Safe_exit_hold_never_parks_fans_at_zero()
    {
        string held = HardwareMonitorService.DescribeSafeExitHold(2);
        Assert.Contains("untouched", held);
        Assert.Contains("never lowered", held);
        Assert.Contains("never parked", held);
        Assert.Contains("nothing was changed", HardwareMonitorService.DescribeSafeExitHold(0));
        Assert.True(HardwareMonitorService.SafeFanHoldPercent >= 70f);
        Assert.True(HardwareMonitorService.SafePumpHoldPercent >= 100f);
    }
}

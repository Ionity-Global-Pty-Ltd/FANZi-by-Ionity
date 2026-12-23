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

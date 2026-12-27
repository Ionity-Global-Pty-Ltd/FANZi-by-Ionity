using Fanzi.FanControl.Services;
using Xunit;

namespace Fanzi.FanControl.Tests;

/// <summary>v15.4.3: the CPU power control is a CAP ONLY - it can never raise the CPU above the stock maximum (no overclocking).</summary>
public sealed class V15_4_3_PowerCapSafetyTests
{
    [Theory]
    [InlineData(-10, 50)]
    [InlineData(0, 50)]
    [InlineData(49, 50)]
    [InlineData(50, 50)]
    [InlineData(70, 70)]
    [InlineData(99, 99)]
    [InlineData(100, 99)] // 100 = uncapped/full boost is never written by a cap
    [InlineData(150, 99)]
    public void ClampCpuCap_never_exceeds_safe_max(int requested, int expected)
        => Assert.Equal(expected, PowerMonitorService.ClampCpuCap(requested));

    [Fact]
    public void CpuCap_max_is_below_stock_default_and_min_is_safe()
    {
        Assert.Equal(50, PowerMonitorService.CpuCapMinPercent);
        Assert.Equal(99, PowerMonitorService.CpuCapMaxPercent);
        Assert.True(PowerMonitorService.CpuCapMaxPercent < 100, "a cap must never write 100 % (uncapped boost)");
    }
}

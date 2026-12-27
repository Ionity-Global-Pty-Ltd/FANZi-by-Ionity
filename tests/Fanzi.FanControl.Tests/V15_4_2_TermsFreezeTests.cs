using System;
using System.Reflection;
using Fanzi.FanControl.Services;
using Fanzi.FanControl.ViewModels;
using Xunit;

namespace Fanzi.FanControl.Tests;

/// <summary>v15.4.2: the Terms gate must not freeze FANZi and nothing may run (hardware driver / OpenRGB) before acceptance.</summary>
public sealed class V15_4_2_TermsFreezeTests
{
    [Fact]
    public void HardwareMonitor_constructor_is_lazy_and_does_not_open_the_driver()
    {
        // v15.4.2: the LibreHardwareMonitor driver is opened only by EnsureOpen() AFTER the Terms gate - never in the ctor.
        var service = new HardwareMonitorService();
        var field = typeof(HardwareMonitorService).GetField("_computer", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        Assert.Null(field!.GetValue(service));
    }

    [Fact]
    public void RgbControlViewModel_has_deferred_background_start_for_the_terms_gate()
    {
        var method = typeof(RgbControlViewModel).GetMethod("StartBackgroundWork", BindingFlags.Instance | BindingFlags.Public);
        Assert.NotNull(method);
        Assert.Equal(typeof(void), method!.ReturnType);
    }
}

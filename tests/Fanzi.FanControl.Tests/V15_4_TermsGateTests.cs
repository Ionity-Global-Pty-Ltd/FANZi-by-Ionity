using Fanzi.FanControl.Services;
using Xunit;

namespace Fanzi.FanControl.Tests;

/// <summary>v15.4.0: hard Terms &amp; Conditions gate - FANZi does not activate until accepted, and closes when declined.</summary>
public sealed class V15_4_TermsGateTests
{
    [Fact]
    public void TermsGate_needs_acceptance_when_version_differs_or_blank()
    {
        Assert.True(TermsGateService.NeedsAcceptance("", "15.4.0"));
        Assert.True(TermsGateService.NeedsAcceptance(null, "15.4.0"));
        Assert.True(TermsGateService.NeedsAcceptance("15.3.2", "15.4.0"));
        Assert.False(TermsGateService.NeedsAcceptance("15.4.0", "15.4.0"));
        Assert.False(TermsGateService.NeedsAcceptance(" 15.4.0 ", "15.4.0"));
    }

    [Fact]
    public void TermsGate_blocks_features_until_accepted_but_tests_bypass()
    {
        Assert.False(TermsGateService.IsActivated("", "15.4.0", isTestHost: false));
        Assert.False(TermsGateService.IsActivated("15.3.2", "15.4.0", isTestHost: false));
        Assert.True(TermsGateService.IsActivated("15.4.0", "15.4.0", isTestHost: false));
        Assert.True(TermsGateService.IsActivated("", "15.4.0", isTestHost: true));
    }

    [Fact]
    public void Accept_stamps_the_current_version()
    {
        Assert.Equal("15.4.0", TermsGateService.Accept("15.4.0"));
        Assert.True(TermsGateService.IsActivated(TermsGateService.Accept("15.4.0"), "15.4.0", isTestHost: false));
    }
}

using System;
using Xunit;
using Fanzi.FanControl.ViewModels;

namespace Fanzi.FanControl.Tests;

/// <summary>v15.4.4: Google sub-profile name sanitizing + per-tab segment dropdown helper.</summary>
public sealed class V15_4_4_SubProfileTests
{
    [Theory]
    [InlineData("Gaming PC", "Gaming_PC")]
    [InlineData("  Quiet / night*  ", "Quiet__night")]
    [InlineData("", "")]
    [InlineData(null, "")]
    [InlineData("a:b\\c?d", "abcd")]
    public void SanitizeSubProfileName_strips_unsafe_path_characters(string? raw, string expected)
        => Assert.Equal(expected, MainWindowViewModel.SanitizeSubProfileName(raw));

    [Fact]
    public void SanitizeSubProfileName_is_bounded_to_40_chars()
        => Assert.True(MainWindowViewModel.SanitizeSubProfileName(new string('x', 100)).Length <= 40);
}

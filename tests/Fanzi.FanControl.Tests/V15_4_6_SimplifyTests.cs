using Fanzi.FanControl.Services;
using Fanzi.FanControl.ViewModels;

namespace Fanzi.FanControl.Tests;

/// <summary>v15.4.6 simplification pass: Browser dropdown toggles + English Gear/Studios labels without arrow glyphs.</summary>
public sealed class V15_4_6_SimplifyTests
{
    [Fact]
    public void Browser_Simplified_Dropdowns_StartClosed_AndToggle()
    {
        var vm = new BrowserViewModel();
        Assert.False(vm.IsBrowserLauncherMoreOpen);
        Assert.False(vm.IsBrowserFoldersOpen);
        Assert.False(vm.IsBrowserExtensionsOpen);
        Assert.StartsWith("Show extensions", vm.BrowserExtensionsToggleLabel);

        vm.ToggleBrowserLauncherMoreCommand.Execute(null);
        vm.ToggleBrowserFoldersCommand.Execute(null);
        vm.ToggleBrowserExtensionsCommand.Execute(null);
        Assert.True(vm.IsBrowserLauncherMoreOpen);
        Assert.True(vm.IsBrowserFoldersOpen);
        Assert.True(vm.IsBrowserExtensionsOpen);
        Assert.StartsWith("Hide extensions", vm.BrowserExtensionsToggleLabel);
    }

    [Fact]
    public void English_Gear_and_Studios_labels_HaveNoArrowGlyphs()
    {
        var loc = LocalizationService.Instance;
        loc.SetLanguage("en");
        try
        {
            Assert.Equal("Gear", loc.GearButtonLabel);
            Assert.Equal("Studios", loc.StudiosButtonLabel);
        }
        finally
        {
            loc.SetLanguage("auto");
        }
    }
}

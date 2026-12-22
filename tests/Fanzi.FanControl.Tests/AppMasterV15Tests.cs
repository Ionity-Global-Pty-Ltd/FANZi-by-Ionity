using Fanzi.FanControl.Services.Tools;
using Fanzi.FanControl.ViewModels;
using System;

namespace Fanzi.FanControl.Tests;

/// <summary>v15: App Master bulk actions - selectable wrappers and uninstaller launcher edge cases (no real uninstall is started).</summary>
public sealed class AppMasterV15Tests
{
    [Fact]
    public void SelectableStartupItem_NotifiesOnSelectionChange_AndMirrorsTheEntry()
    {
        var entry = new StartupEntryInfo("OneDrive", @"C:\Program Files\OneDrive\OneDrive.exe /background", "HKCU Run", true, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", false);
        int changes = 0;
        var item = new SelectableStartupItem(entry, () => changes++);

        Assert.Same(entry, item.Entry);
        Assert.Equal("OneDrive", item.Name);
        Assert.Equal("HKCU Run", item.Location);
        Assert.Equal("ENABLED", item.StatusBadge);
        Assert.Equal("Disable", item.ToggleLabel);
        Assert.False(item.IsSelected);

        item.IsSelected = true;
        Assert.Equal(1, changes);
        item.IsSelected = true;              // no actual change: no extra notification
        Assert.Equal(1, changes);
        item.IsSelected = false;
        Assert.Equal(2, changes);

        var disabled = new SelectableStartupItem(entry with { IsEnabled = false, Location = "HKCU Run (Disabled by FANZi)" }, () => { });
        Assert.Equal("DISABLED", disabled.StatusBadge);
        Assert.Equal("Enable", disabled.ToggleLabel);
    }

    [Fact]
    public void SelectableInstalledApp_NotifiesOnSelectionChange_AndMirrorsTheApp()
    {
        var app = new InstalledAppInfo("WindSurf (User)", "CodeLim", "2.3.14", 960512, @"C:\Users\x\AppData\Local\Programs\WindSurf\Uninstall.exe", @"C:\Users\x\AppData\Local\Programs\WindSurf");
        int changes = 0;
        var item = new SelectableInstalledApp(app, () => changes++);

        Assert.Same(app, item.App);
        Assert.Equal("WindSurf (User)", item.DisplayName);
        Assert.Equal("CodeLim · v2.3.14", item.Subtitle);
        Assert.Equal("938.0 MB", item.SizeDisplay);
        Assert.Equal(960512, item.EstimatedSizeKb);

        item.IsSelected = true;
        Assert.Equal(1, changes);
        item.IsSelected = false;
        Assert.Equal(2, changes);
    }

    [Fact]
    public void StartUninstaller_WithoutCommand_FailsCleanlyAndReturnsNoProcess()
    {
        var app = new InstalledAppInfo("No Uninstaller App", "Publisher", "1.0", 10, "", "");

        var (ok, message, process) = AppMasterService.StartUninstaller(app);

        Assert.False(ok);
        Assert.Null(process);
        Assert.Contains("No uninstaller command registered", message);
        Assert.Contains("No Uninstaller App", message);
    }

    [Fact]
    public void InstalledAppSize_FormatsKbAndUnknownSizes()
    {
        var small = new InstalledAppInfo("Tiny", "Pub", "1", 512, "x", "");
        Assert.Equal("512 KB", small.SizeDisplay);
        var unknown = new InstalledAppInfo("Unknown", "", "", 0, "x", "");
        Assert.Equal("—", unknown.SizeDisplay);
        Assert.Equal("Unknown Publisher · v—", unknown.Subtitle);
    }
}

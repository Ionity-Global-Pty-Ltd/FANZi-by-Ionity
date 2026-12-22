using Fanzi.FanControl.ViewModels;
using System;

namespace Fanzi.FanControl.Tests;

/// <summary>v15: Google Drive auto-sync runs once a day at 12:00 local time (no manual Sync Up / Sync Down).</summary>
public sealed class CloudAutoSyncV15Tests
{
    private static DateTime Local(int day, int hour, int minute) => new(2026, 12, day, hour, minute, 0, DateTimeKind.Local);
    private static DateTime? LastUtc(DateTime? local) => local is DateTime l ? l.ToUniversalTime() : null;

    [Fact]
    public void BeforeNoon_IsNeverDue()
    {
        Assert.False(MainWindowViewModel.IsDailyCloudSyncDue(Local(22, 9, 0), null));
        Assert.False(MainWindowViewModel.IsDailyCloudSyncDue(Local(22, 11, 59), null));
        // Even if yesterday's sync was missed, wait for today's 12:00.
        Assert.False(MainWindowViewModel.IsDailyCloudSyncDue(Local(22, 9, 0), LastUtc(Local(20, 12, 1))));
    }

    [Fact]
    public void AtOrAfterNoon_WithNoPreviousSync_IsDue()
    {
        Assert.True(MainWindowViewModel.IsDailyCloudSyncDue(Local(22, 12, 0), null));
        Assert.True(MainWindowViewModel.IsDailyCloudSyncDue(Local(22, 18, 30), null));
    }

    [Fact]
    public void AfterNoon_LastSyncBeforeTodaysNoon_IsDue()
    {
        Assert.True(MainWindowViewModel.IsDailyCloudSyncDue(Local(22, 12, 0), LastUtc(Local(22, 11, 59))));
        Assert.True(MainWindowViewModel.IsDailyCloudSyncDue(Local(22, 15, 0), LastUtc(Local(22, 11, 0))));
        Assert.True(MainWindowViewModel.IsDailyCloudSyncDue(Local(22, 15, 0), LastUtc(Local(21, 12, 1))));
    }

    [Fact]
    public void AfterNoon_LastSyncAtOrAfterTodaysNoon_IsNotDue()
    {
        Assert.False(MainWindowViewModel.IsDailyCloudSyncDue(Local(22, 15, 0), LastUtc(Local(22, 12, 0))));
        Assert.False(MainWindowViewModel.IsDailyCloudSyncDue(Local(22, 15, 0), LastUtc(Local(22, 12, 1))));
        Assert.False(MainWindowViewModel.IsDailyCloudSyncDue(Local(22, 23, 59), LastUtc(Local(22, 12, 30))));
    }

    [Fact]
    public void NextDay_IsDueAgainOnceNoonPasses()
    {
        DateTime yesterdaySync = LastUtc(Local(22, 12, 30))!.Value;
        Assert.False(MainWindowViewModel.IsDailyCloudSyncDue(Local(23, 11, 59), yesterdaySync));
        Assert.True(MainWindowViewModel.IsDailyCloudSyncDue(Local(23, 12, 0), yesterdaySync));
        Assert.False(MainWindowViewModel.IsDailyCloudSyncDue(Local(23, 12, 1), LastUtc(Local(23, 12, 0))));
    }
}

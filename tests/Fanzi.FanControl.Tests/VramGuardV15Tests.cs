using Fanzi.FanControl.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Tests;

/// <summary>v15: native Ionity VRAM Guard watchdog logic (auto-heal is OFF in these tests - no process is touched).</summary>
public sealed class VramGuardV15Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fanzi-vramguard-v15-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime T0 = new(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static GpuUsageSample Sample(double gpuUsedMb, double gpuTotalMb, double explorerMb, double dwmMb)
    {
        var procs = new List<GpuProcessReading>
        {
            new(2044, "dwm", 3, dwmMb, 5),
            new(11672, "explorer", 1, explorerMb, 2),
            new(19324, "chrome", 2, 300, 1),
        };
        return new GpuUsageSample(T0, new GpuSummary(65, 50, 180, gpuUsedMb, gpuTotalMb, 40, "P2"), procs);
    }

    [Fact]
    public async Task Disabled_ReturnsNull_AndWritesNothing()
    {
        using var guard = new VramGuardService(_dir, () => T0) { Enabled = false, AutoHeal = false };
        Assert.Null(await guard.ObserveAsync(Sample(9000, 10240, 700, 1900)));
        Assert.False(File.Exists(guard.LogPath));
        Assert.Null(guard.LastStatus);
    }

    [Fact]
    public async Task NullSample_IsIgnored()
    {
        using var guard = new VramGuardService(_dir, () => T0) { AutoHeal = false };
        Assert.Null(await guard.ObserveAsync(null));
    }

    [Fact]
    public async Task AutoHealOff_OnlyWarns_LogsHighVramAndLeaks_WithoutTouchingProcesses()
    {
        using var guard = new VramGuardService(_dir, () => T0) { AutoHeal = false, Interval = TimeSpan.Zero };

        VramGuardStatus? status = await guard.ObserveAsync(Sample(9100, 10240, 2100, 1900));

        Assert.NotNull(status);
        Assert.Equal(0, guard.HealActions);
        Assert.Equal(1, guard.WarningsLogged);
        Assert.Equal(2100, status!.ExplorerMb);
        Assert.Equal(1900, status.DwmMb);
        Assert.Equal(9100, status.GpuUsedMb);
        Assert.Equal(10240, status.GpuTotalMb);
        Assert.Equal(3, status.TopHolders.Count);
        Assert.Equal("explorer 2100 MB", status.TopHolders[0]);
        Assert.Contains("HIGH-VRAM-WARN", status.LastEvent);
        Assert.Contains("chrome:300MB", status.LastEvent);
        Assert.Contains("1 warning(s)", status.Summary);

        string log = File.ReadAllText(guard.LogPath);
        Assert.Contains("[HIGH-VRAM-WARN] GPU at 9100/10240 MiB (180 W, 65 °C)", log);
        Assert.Contains("explorer.exe at 2100 MB VRAM", log);
        Assert.Contains("dwm.exe at 1900 MB VRAM", log);
        Assert.Contains("auto-heal is off", log);
        Assert.DoesNotContain("[AUTO-HEAL]", log);
    }

    [Fact]
    public async Task Typical_Windows11_Explorer_700Mb_Does_Not_Trigger_The_Old_Restart_Loop()
    {
        // v15.0.8: explorer rests at ~700 MB dedicated VRAM on Windows 11 and goes straight back to ~700 MB after a
        // restart. That is below the new 2048 MB limit, so the guard must stay quiet (no warning, no restart).
        using var guard = new VramGuardService(_dir, () => T0) { AutoHeal = false, Interval = TimeSpan.Zero };
        VramGuardStatus? status = await guard.ObserveAsync(Sample(3000, 10240, 712, 400));
        Assert.NotNull(status);
        Assert.Equal(0, guard.HealActions);
        Assert.DoesNotContain("explorer.exe at", status!.LastEvent);
        if (File.Exists(guard.LogPath))
            Assert.DoesNotContain("explorer.exe at 712 MB VRAM", File.ReadAllText(guard.LogPath));
    }

    [Fact]
    public async Task BelowThresholds_IsQuiet_ButStillReportsStatus()
    {
        using var guard = new VramGuardService(_dir, () => T0) { AutoHeal = false, Interval = TimeSpan.Zero };

        VramGuardStatus? status = await guard.ObserveAsync(Sample(3000, 10240, 200, 400));

        Assert.NotNull(status);
        Assert.Equal(0, guard.HealActions);
        Assert.Equal(0, guard.WarningsLogged);
        // (A real "NVIDIA Overlay" process on the test machine may add an informational notice, but never a
        // VRAM warning or any leak message for these healthy readings.)
        Assert.DoesNotContain("HIGH-VRAM", status!.LastEvent);
        Assert.DoesNotContain("explorer.exe at", status.LastEvent);
        Assert.DoesNotContain("dwm.exe at", status.LastEvent);
        Assert.Contains("explorer 200 MB", status.Summary);
        Assert.Contains("dwm 400 MB", status.Summary);
        // No warning / heal line may be logged for healthy readings (an NVIDIA Overlay notice is allowed).
        if (File.Exists(guard.LogPath))
        {
            string logText = File.ReadAllText(guard.LogPath);
            Assert.DoesNotContain("HIGH-VRAM", logText);
            Assert.DoesNotContain("AUTO-HEAL", logText);
            Assert.DoesNotContain("explorer.exe at", logText);
            Assert.DoesNotContain("dwm.exe at", logText);
        }
    }

    [Fact]
    public async Task GuardCheck_IsThrottledToTheInterval()
    {
        DateTime now = T0;
        using var guard = new VramGuardService(_dir, () => now) { AutoHeal = false, Interval = TimeSpan.FromSeconds(30) };

        Assert.NotNull(await guard.ObserveAsync(Sample(3000, 10240, 200, 400)));
        Assert.Null(await guard.ObserveAsync(Sample(3000, 10240, 200, 400)));

        now = now.AddSeconds(29);
        Assert.Null(await guard.ObserveAsync(Sample(3000, 10240, 200, 400)));

        now = now.AddSeconds(1);
        Assert.NotNull(await guard.ObserveAsync(Sample(3000, 10240, 200, 400)));
    }

    [Fact]
    public async Task Defaults_MatchTheIonityVramGuardScriptThresholds()
    {
        using var guard = new VramGuardService(_dir, () => T0);
        Assert.True(guard.Enabled);
        Assert.True(guard.AutoHeal);
        Assert.Equal(TimeSpan.FromSeconds(30), guard.Interval);
        Assert.Equal(2048, VramGuardService.ExplorerLimitMb);
        Assert.Equal(1800, VramGuardService.DwmLimitMb);
        Assert.Equal(8500, VramGuardService.HighVramWarnMb);
        Assert.Equal(TimeSpan.FromMinutes(30), VramGuardService.DwmCooldown);
        Assert.Equal(TimeSpan.FromMinutes(30), VramGuardService.ExplorerCooldown);
        Assert.Equal(2, VramGuardService.MaxExplorerRestartsPerSession);
        Assert.EndsWith(Path.Combine("gpu", "vram_guard.log"), new VramGuardService().LogPath);
        await Task.CompletedTask;
    }
}

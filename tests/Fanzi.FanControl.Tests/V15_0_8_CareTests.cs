using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Fanzi.FanControl.Services.Tools;
using Fanzi.FanControl.ViewModels;
using Xunit;

namespace Fanzi.FanControl.Tests;

/// <summary>v15.0.8: Duplicates &amp; Security tab - duplicate cleaner, spyware definition parsing, native Format Master guardrails.</summary>
public sealed class V15_0_8_CareTests
{
    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "fanzi-care-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public async Task Duplicate_scan_groups_identical_files_by_size_and_sha256_only_in_the_chosen_folder()
    {
        string dir = NewTempDir();
        string nested = Path.Combine(dir, "nested");
        Directory.CreateDirectory(nested);
        try
        {
            byte[] payload = new byte[128 * 1024];
            new Random(7).NextBytes(payload);
            File.WriteAllBytes(Path.Combine(dir, "a.bin"), payload);
            File.WriteAllBytes(Path.Combine(dir, "b-copy.bin"), payload);
            byte[] different = (byte[])payload.Clone();
            different[0] ^= 0xFF;
            File.WriteAllBytes(Path.Combine(dir, "c-different.bin"), different);
            File.WriteAllBytes(Path.Combine(nested, "nested-copy.bin"), payload);
            File.WriteAllBytes(Path.Combine(dir, "small.txt"), new byte[10]);

            // Subfolders excluded: only a.bin and b-copy.bin are duplicates; nested-copy.bin is ignored.
            var flat = await DuplicateFinderService.ScanAsync(dir, includeSubfolders: false, minBytes: 1024);
            var group = Assert.Single(flat.Groups);
            Assert.Equal(2, group.Files.Count);
            Assert.Equal(128 * 1024, group.SizeBytes);
            Assert.Equal(128 * 1024, flat.WastedBytes);
            Assert.Equal(1, flat.DuplicateFiles);
            Assert.DoesNotContain(group.Files, f => f.Contains("nested", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(64, group.Hash.Length); // SHA-256 hex
            Assert.Contains(Path.Combine(dir, "a.bin"), group.Files);

            // Subfolders included: the nested copy joins the same group.
            var deep = await DuplicateFinderService.ScanAsync(dir, includeSubfolders: true, minBytes: 1024);
            var deepGroup = Assert.Single(deep.Groups);
            Assert.Equal(3, deepGroup.Files.Count);
            Assert.Equal(2 * 128 * 1024, deep.WastedBytes);
            Assert.Contains(Path.Combine(nested, "nested-copy.bin"), deepGroup.Files);
            Assert.Equal(4, deep.FilesScanned); // small.txt is filtered by the minimum size
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public async Task Duplicate_scan_respects_minimum_size_filter()
    {
        string dir = NewTempDir();
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "x1.bin"), new byte[2048]);
            File.WriteAllBytes(Path.Combine(dir, "x2.bin"), new byte[2048]);
            var skipped = await DuplicateFinderService.ScanAsync(dir, true, minBytes: 4096);
            Assert.Empty(skipped.Groups);
            Assert.Equal(0, skipped.WastedBytes);

            var found = await DuplicateFinderService.ScanAsync(dir, true, minBytes: 1024);
            Assert.Single(found.Groups);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Permanent_delete_removes_selected_duplicates_and_reports_bytes_freed()
    {
        string dir = NewTempDir();
        try
        {
            string a = Path.Combine(dir, "a.bin");
            string b = Path.Combine(dir, "b.bin");
            File.WriteAllBytes(a, new byte[4096]);
            File.WriteAllBytes(b, new byte[4096]);
            var (deleted, failed, freed, message) = DuplicateFinderService.DeletePermanently(new[] { b });
            Assert.Equal(1, deleted);
            Assert.Equal(0, failed);
            Assert.Equal(4096, freed);
            Assert.True(File.Exists(a));
            Assert.False(File.Exists(b));
            Assert.Contains("Deleted 1", message);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Hosts_parser_extracts_domains_and_ignores_localhost_comments_duplicates()
    {
        string hosts = """
            # comment
            127.0.0.1 localhost
            0.0.0.0 ads.example.com
            0.0.0.0 tracker.example.net # trailing
            0.0.0.0 ads.example.com
            127.0.0.1 localhost.localdomain
            ::1 ip6-localhost
            0.0.0.0 malware.test.org extra.test.org
            not a hosts line
            """;
        var domains = SecurityGuardService.ParseHostsDomains(hosts);
        Assert.Contains("ads.example.com", domains);
        Assert.Contains("tracker.example.net", domains);
        Assert.Contains("malware.test.org", domains);
        Assert.Contains("extra.test.org", domains);
        Assert.DoesNotContain("localhost", domains);
        Assert.DoesNotContain("localhost.localdomain", domains);
        Assert.DoesNotContain("ip6-localhost", domains);
        Assert.Equal(4, domains.Count);
    }

    [Fact]
    public void Hosts_parser_handles_empty_input()
    {
        Assert.Empty(SecurityGuardService.ParseHostsDomains(""));
        Assert.Empty(SecurityGuardService.ParseHostsDomains("# only comments\n127.0.0.1 localhost"));
    }

    [Fact]
    public void Format_master_locks_out_internal_and_system_disks()
    {
        var fixedDisk = new RemovableDriveInfo(0, "Internal NVMe", 1024L * 1024 * 1024 * 1000, "NVMe", "GPT", "C:", false);
        Assert.False(FormatMasterService.IsSafeRemovableTarget(fixedDisk));
        var systemUsb = new RemovableDriveInfo(3, "Windows To Go", 1024L * 1024 * 1024 * 64, "USB", "GPT", "C:", true);
        Assert.False(FormatMasterService.IsSafeRemovableTarget(systemUsb));
        var usb = new RemovableDriveInfo(4, "SanDisk USB", 1024L * 1024 * 1024 * 32, "USB", "MBR", "E:", false);
        Assert.True(FormatMasterService.IsSafeRemovableTarget(usb));
        Assert.False(FormatMasterService.IsSafeRemovableTarget(null));
    }

    [Fact]
    public void Format_master_script_is_native_and_uses_requested_scheme_filesystem_label_and_quick_flag()
    {
        var usb = new RemovableDriveInfo(4, "SanDisk USB", 1024L * 1024 * 1024 * 32, "USB", "MBR", "E:", false);
        var req = new FormatMasterRequest(usb, "IONITY USB!", "exFAT", "MBR", "8192", QuickFormat: true, IsoPath: null);
        string script = FormatMasterService.BuildDiskpartScript(req);
        Assert.Contains("select disk 4", script);
        Assert.Contains("clean", script);
        Assert.Contains("convert mbr", script);
        Assert.Contains("create partition primary", script);
        Assert.Contains("active", script);
        Assert.Contains("format fs=exfat label=\"IONITY USB\" unit=8192 quick", script);
        Assert.Contains("assign", script);

        var (valid, warning) = FormatMasterService.ValidateRequest(req);
        Assert.True(valid);
        Assert.Equal("", warning);

        var blocked = req with { TargetDisk = new RemovableDriveInfo(0, "Internal", 999L * 1024 * 1024 * 1024, "NVMe", "GPT", "C:", true) };
        var (blockedValid, blockedWarning) = FormatMasterService.ValidateRequest(blocked);
        Assert.False(blockedValid);
        Assert.Contains("removable", blockedWarning, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<InvalidOperationException>(() => FormatMasterService.BuildDiskpartScript(blocked));
    }

    [Theory]
    [InlineData("My Volume!", "exFAT", "My Volume")]
    [InlineData("A_Very_Long_Volume_Label", "FAT32", "A_Very_Long")]
    [InlineData("!!!", "NTFS", "IONITY_USB")]
    [InlineData("", "NTFS", "IONITY_USB")]
    public void Format_master_sanitizes_labels(string input, string fs, string expected)
    {
        Assert.Equal(expected, FormatMasterService.SanitizeVolumeLabel(input, fs));
    }

    [Fact]
    public void Scheduled_cooling_cycle_does_not_fire_on_launch_before_the_interval_elapsed()
    {
        var now = new DateTime(2026, 12, 23, 23, 0, 0, DateTimeKind.Utc);
        // Fresh launch: no cycle yet this session, scheduler armed right now -> 0 minutes elapsed, so a 60-minute
        // schedule is NOT due (previously DateTime.MinValue made it look infinitely overdue and blasted fans on launch).
        double atLaunch = MainWindowViewModel.CoolingCycleMinutesSince(now, DateTime.MinValue, now);
        Assert.Equal(0, atLaunch);
        Assert.True(atLaunch < 60);

        // Armed 5 minutes ago -> still not due.
        double fiveMinutes = MainWindowViewModel.CoolingCycleMinutesSince(now, DateTime.MinValue, now.AddMinutes(-5));
        Assert.Equal(5, fiveMinutes, 3);

        // A real cycle ran 61 minutes ago -> now due.
        double afterInterval = MainWindowViewModel.CoolingCycleMinutesSince(now, now.AddMinutes(-61), now.AddHours(-3));
        Assert.Equal(61, afterInterval, 3);
        Assert.True(afterInterval >= 60);

        // After a cycle this session the timer runs from that cycle, not from armed time.
        double sinceLastCycle = MainWindowViewModel.CoolingCycleMinutesSince(now, now.AddMinutes(-10), now.AddHours(-2));
        Assert.Equal(10, sinceLastCycle, 3);
    }

    [Fact]
    public void Hero_vram_uses_nvidia_smi_total_not_the_misread_lhm_total()
    {
        // Real RTX 3080 case: LHM snapshot read 2689 / 2689 MB (fake 100 %), nvidia-smi says 2903 / 10240 MiB.
        var nvidia = new Fanzi.FanControl.Services.GpuSummary(61, 30, 180, 2903, 10240, 25, "P2");
        var (used, total) = MainWindowViewModel.ResolveVramValues(2689, 2689, nvidia);
        Assert.Equal(2903, used);
        Assert.Equal(10240, total);

        // A bogus snapshot "used" above the real total never wins over nvidia-smi.
        var (u2, t2) = MainWindowViewModel.ResolveVramValues(99999, 2689, nvidia);
        Assert.Equal(2903, u2);
        Assert.Equal(10240, t2);

        // Without nvidia-smi (non-NVIDIA) the snapshot values are kept.
        var (u3, t3) = MainWindowViewModel.ResolveVramValues(1500, 8192, null);
        Assert.Equal(1500, u3);
        Assert.Equal(8192, t3);
    }

    [Fact]
    public void Format_master_capabilities_are_discoverable_and_native()
    {
        string text = SystemUtilitiesService.FormatMasterFunctions;
        Assert.Contains("FAT32", text);
        Assert.Contains("exFAT", text);
        Assert.Contains("NTFS", text);
        Assert.Contains("MBR", text);
        Assert.Contains("GPT", text);
        Assert.Contains("ISO", text);
        Assert.DoesNotContain("Rufus", text, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(SecurityGuardService.DefaultScanFolders());
    }
}

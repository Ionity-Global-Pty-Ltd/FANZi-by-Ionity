using System;
using System.IO;
using System.Linq;
using Fanzi.FanControl.Services;
using Fanzi.FanControl.Services.Tools;
using Xunit;

namespace Fanzi.FanControl.Tests;

/// <summary>v15.4.0: machine ID, local ALL-STATS journal and network capture location field.</summary>
public sealed class V15_4_StatsTests
{
    [Fact]
    public void MachineId_is_stable_non_empty_and_hashed()
    {
        string a = MachineId.Value;
        Assert.False(string.IsNullOrWhiteSpace(a));
        Assert.Equal(16, a.Length);
        Assert.Equal(a, MachineId.Value);
        Assert.Equal(MachineId.Hash("abc"), MachineId.Hash("abc"));
        Assert.NotEqual(MachineId.Hash("abc"), MachineId.Hash("abd"));
        Assert.DoesNotContain(Environment.MachineName, a, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Stats_log_writes_sample_and_event_jsonl_lines_in_dedicated_folder()
    {
        string dir = Path.Combine(Path.GetTempPath(), "fanzi-v154-stats-" + Guid.NewGuid().ToString("N"));
        try
        {
            var log = new LocalStatsLog(() => dir, retentionDays: 7);
            var sample = new StatsSample(DateTime.Now, MachineId.Value, "15.4.0", "sample", 55, 50, 12, 30, 41, 40, 90,
                "350 W", 92, "A", "chrome", "Desktop",
                new[] { new FanStat("CPU_FAN", "CpuFan", 1100, 45, true) },
                new CoolingStat("AIO", "38 °C", "2400 RPM", "—", "Pump guard: all good", false));
            log.Append(sample);
            log.Append(new StatsEvent(DateTime.Now, MachineId.Value, "15.4.0", "event", "cooling.cycle", "20s at 100%"));

            string file = log.FileFor(DateTime.Now);
            Assert.True(File.Exists(file));
            string[] lines = File.ReadAllLines(file);
            Assert.Equal(2, lines.Length);
            Assert.Contains("\"Kind\":\"sample\"", lines[0]);
            Assert.Contains("\"CPU_FAN\"", lines[0]);
            Assert.Contains("\"MachineId\":\"" + MachineId.Value + "\"", lines[0]);
            Assert.Contains("\"Event\":\"cooling.cycle\"", lines[1]);
            // deterministic field names survive JSON round-trip
            var back = System.Text.Json.JsonSerializer.Deserialize<StatsSample>(lines[0]);
            Assert.NotNull(back);
            Assert.Equal(92, back!.HealthScore);
            Assert.Single(back.Fans);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Network_change_event_carries_location_and_machine_id_in_archive()
    {
        var e = new NetworkChangeEvent(DateTime.Now, "OPENED", "chrome", 123, "8.8.8.8:443", "https", "TCP", "why", "Safe", "detail")
        {
            Location = "United States · Mountain View · Google LLC",
            MachineId = MachineId.Value,
        };
        string json = System.Text.Json.JsonSerializer.Serialize(e);
        Assert.Contains("\"Location\":\"United States", json);
        Assert.Contains("\"MachineId\":\"" + MachineId.Value + "\"", json);
        // old archive lines (without the new fields) still deserialize
        var old = System.Text.Json.JsonSerializer.Deserialize<NetworkChangeEvent>(
            "{\"TimeLocal\":\"2026-12-26T23:24:47+02:00\",\"Change\":\"OPENED\",\"ProcessName\":\"x\",\"Pid\":1,\"Remote\":\"1.1.1.1:443\",\"Service\":\"https\",\"Protocol\":\"TCP\",\"Why\":\"w\",\"Danger\":\"Safe\",\"Detail\":\"d\"}");
        Assert.NotNull(old);
        Assert.Equal("", old!.Location);
        Assert.Equal("", old.MachineId);
    }
}

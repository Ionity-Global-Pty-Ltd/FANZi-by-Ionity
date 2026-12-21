using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Fanzi.FanControl.Services;

/// <summary>A physical display with its device name, primary flag and current mode.</summary>
public sealed record MonitorOption(string DeviceName, bool IsPrimary, int Width, int Height, int RefreshHz)
{
    public string Label => $"{(IsPrimary ? "Primary · " : "")}{DeviceName}  —  {Width} × {Height} @ {RefreshHz} Hz";
    public override string ToString() => Label;
}

/// <summary>
/// v14 Smart Care backend: ambient weather by location (Open-Meteo, IP geolocation when "auto"), best-temperature
/// recommendation from rolling PC stats + ambient temperature, a fast startup/registry/RAM quick scan, and the
/// list of physical monitors for the resolution studio. Local-only except the optional weather lookup.
/// </summary>
public static class SmartCareService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };
    private static DateTime _weatherAtUtc = DateTime.MinValue;
    private static double? _weatherTemp;
    private static string _weatherPlace = "";

    public static (double? TempC, string Place) CachedWeather => (_weatherTemp, _weatherPlace);

    /// <summary>Current outdoor temperature (°C) for a city name or "auto" (IP-based). Cached for 30 minutes; never throws.</summary>
    public static async Task<(double? TempC, string Place)> GetWeatherAsync(string? location, CancellationToken ct = default)
    {
        if (DateTime.UtcNow - _weatherAtUtc < TimeSpan.FromMinutes(30) && _weatherAtUtc != DateTime.MinValue)
            return (_weatherTemp, _weatherPlace);
        try
        {
            double? lat = null, lon = null; string place = "";
            string loc = (location ?? "").Trim();
            if (loc.Length == 0 || loc.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                using var ipResp = await Http.GetAsync("https://ipwho.is/", ct).ConfigureAwait(false);
                if (ipResp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await ipResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("success", out var ok) || ok.ValueKind != JsonValueKind.False)
                    {
                        if (root.TryGetProperty("latitude", out var la) && la.TryGetDouble(out var d1) &&
                            root.TryGetProperty("longitude", out var lo) && lo.TryGetDouble(out var d2))
                        { lat = d1; lon = d2; }
                        if (root.TryGetProperty("city", out var city) && city.ValueKind == JsonValueKind.String) place = city.GetString() ?? "";
                    }
                }
            }
            else
            {
                string url = "https://geocoding-api.open-meteo.com/v1/search?count=1&language=en&format=json&name=" + Uri.EscapeDataString(loc);
                using var gResp = await Http.GetAsync(url, ct).ConfigureAwait(false);
                if (gResp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await gResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    if (doc.RootElement.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array && results.GetArrayLength() > 0)
                    {
                        var r0 = results[0];
                        if (r0.TryGetProperty("latitude", out var la) && la.TryGetDouble(out var d1) &&
                            r0.TryGetProperty("longitude", out var lo) && lo.TryGetDouble(out var d2))
                        { lat = d1; lon = d2; }
                        if (r0.TryGetProperty("name", out var nm) && nm.ValueKind == JsonValueKind.String) place = nm.GetString() ?? loc;
                    }
                }
            }
            if (lat is null || lon is null) { _weatherAtUtc = DateTime.UtcNow; _weatherTemp = null; _weatherPlace = "location unavailable"; return (null, _weatherPlace); }

            string wUrl = string.Create(CultureInfo.InvariantCulture, $"https://api.open-meteo.com/v1/forecast?latitude={lat.Value:F3}&longitude={lon.Value:F3}&current=temperature_2m");
            using var wResp = await Http.GetAsync(wUrl, ct).ConfigureAwait(false);
            if (wResp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await wResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                if (doc.RootElement.TryGetProperty("current", out var cur) && cur.TryGetProperty("temperature_2m", out var t) && t.TryGetDouble(out var temp))
                {
                    _weatherTemp = temp; _weatherPlace = string.IsNullOrWhiteSpace(place) ? "your area" : place; _weatherAtUtc = DateTime.UtcNow;
                    return (_weatherTemp, _weatherPlace);
                }
            }
            _weatherAtUtc = DateTime.UtcNow; _weatherTemp = null; _weatherPlace = "weather unavailable";
            return (null, _weatherPlace);
        }
        catch
        {
            _weatherAtUtc = DateTime.UtcNow; _weatherTemp = null; _weatherPlace = "weather offline";
            return (null, _weatherPlace);
        }
    }

    /// <summary>Best cooling goal for the observed PC temperatures and outdoor ambient temperature (pure, unit-tested).</summary>
    public static (string Goal, string Reason) RecommendGoal(double avgCpuC, double avgGpuC, double? ambientC)
    {
        double hottest = Math.Max(avgCpuC, avgGpuC);
        double amb = ambientC ?? 22;
        if (hottest >= 75 || (ambientC is not null && amb >= 30 && hottest >= 65))
            return ("Cool", $"CPU/GPU average {hottest:F0} °C with {amb:F0} °C outside — temperature first.");
        if (hottest > 0 && hottest <= 55 && amb <= 24)
            return ("Quiet", $"PC is cool ({hottest:F0} °C) and it is {amb:F0} °C outside — keep it quiet.");
        return ("Balanced", $"PC average {hottest:F0} °C, outside {amb:F0} °C — balanced cooling.");
    }

    private static readonly (string Hive, string SubKey)[] RunKeys =
    {
        ("HKCU", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"),
        ("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"),
        ("HKLM", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"),
    };

    /// <summary>Lists startup entries (command lines) from the Run keys. Pure enough to unit-test with a fake reader.</summary>
    public static IReadOnlyList<(string Name, string Command, string Hive)> ReadStartupEntries()
    {
        var list = new List<(string, string, string)>();
        if (!OperatingSystem.IsWindows()) return list;
        foreach (var (hive, sub) in RunKeys)
        {
            try
            {
                using var root = hive == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
                using var key = root.OpenSubKey(sub);
                if (key is null) continue;
                foreach (var name in key.GetValueNames())
                {
                    if (key.GetValue(name) is string cmd && !string.IsNullOrWhiteSpace(cmd))
                        list.Add((name, cmd, hive));
                }
            }
            catch { }
        }
        return list;
    }

    /// <summary>True when a Run command points at an executable that no longer exists on disk.</summary>
    public static bool IsBrokenStartupCommand(string command)
    {
        try
        {
            string exe = BrowserGuardService.ExtractExecutable(command) ?? "";
            if (exe.Length == 0) return false;
            return !File.Exists(exe);
        }
        catch { return false; }
    }

    /// <summary>Fast health &amp; maintenance scan: startup/registry Run entries (with broken entries) + RAM + sensor count. Never clears the clipboard.</summary>
    public static string QuickScan(string log = "", int fanChannelCount = 0, int sensorCount = 0, double? ramPercent = null)
    {
        var entries = ReadStartupEntries();
        var broken = entries.Where(e => IsBrokenStartupCommand(e.Command)).Select(e => e.Name).ToList();
        var sb = new StringBuilder();
        sb.Append($"Quick scan {DateTime.Now:HH:mm}: {entries.Count} startup item(s)");
        if (broken.Count > 0) sb.Append($" — {broken.Count} broken ({string.Join(", ", broken.Take(3))})");
        else sb.Append(" — no broken startup entries");
        if (ramPercent is double r) sb.Append($" · RAM {r:F0}% used");
        if (fanChannelCount > 0) sb.Append($" · {fanChannelCount} fan channel(s)");
        if (sensorCount > 0) sb.Append($" · {sensorCount} sensor(s)");
        sb.Append(". Clipboard untouched.");
        return sb.ToString();
    }

    // ── Monitors (Win32) ──────────────────────────────────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields;
        public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string? deviceName, int modeNum, ref DEVMODE devMode);

    /// <summary>All physical displays with their current resolution / refresh rate (empty on failure).</summary>
    public static IReadOnlyList<MonitorOption> GetMonitors()
    {
        var list = new List<MonitorOption>();
        if (!OperatingSystem.IsWindows()) return list;
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref RECT rect, IntPtr data) =>
            {
                var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>(), szDevice = "" };
                if (GetMonitorInfo(hMon, ref info))
                {
                    int w = rect.Right - rect.Left, h = rect.Bottom - rect.Top, hz = 60;
                    var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>(), dmDeviceName = "", dmFormName = "" };
                    if (EnumDisplaySettings(info.szDevice, -1, ref dm))
                    {
                        if (dm.dmPelsWidth > 0) w = dm.dmPelsWidth;
                        if (dm.dmPelsHeight > 0) h = dm.dmPelsHeight;
                        if (dm.dmDisplayFrequency > 0) hz = dm.dmDisplayFrequency;
                    }
                    bool primary = (info.dwFlags & 1) == 1;
                    list.Add(new MonitorOption(string.IsNullOrWhiteSpace(info.szDevice) ? $"Display {list.Count + 1}" : info.szDevice, primary, w, h, hz));
                }
                return true;
            }, IntPtr.Zero);
        }
        catch { }
        return list.OrderByDescending(m => m.IsPrimary).ToList();
    }
}

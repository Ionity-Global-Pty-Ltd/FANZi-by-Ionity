using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Fanzi.FanControl.Services;

/// <summary>
/// v15.4.0: stable, non-personal machine identifier for local stats/captures (NETWORK/SYSTEM calls it Machine ID).
/// Windows: HKLM\SOFTWARE\Microsoft\Cryptography\MachineGuid (hashed); Linux: /etc/machine-id (hashed);
/// macOS: IOPlatformUUID via ioreg (hashed); fallback: a stored random id. Cached per process.
/// </summary>
public static class MachineId
{
    private static readonly Lazy<string> Cached = new(Compute, isThreadSafe: true);

    /// <summary>Short hex fingerprint (16 chars) of the OS machine id - never the raw id.</summary>
    public static string Value => Cached.Value;

    private static string Compute()
    {
        string raw = OperatingSystem.IsWindows() ? ReadWindowsMachineGuid()
            : OperatingSystem.IsLinux() ? ReadTextFile("/etc/machine-id") ?? ReadTextFile("/var/lib/dbus/machine-id") ?? ""
            : OperatingSystem.IsMacOS() ? ReadMacPlatformUuid() ?? ""
            : "";
        if (string.IsNullOrWhiteSpace(raw)) raw = Environment.MachineName + "|" + Environment.UserName;
        return Hash(raw.Trim());
    }

    /// <summary>Short SHA-256 fingerprint (first 16 hex chars, uppercase).</summary>
    public static string Hash(string value)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(value ?? ""));
        return Convert.ToHexString(hash)[..16];
    }

    private static string? ReadTextFile(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path).Trim() : null; }
        catch { return null; }
    }

    private static string? ReadMacPlatformUuid()
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ioreg", "-rd1 -c IOPlatformExpertDevice")
            {
                RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
            });
            if (p is null) return null;
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(3000);
            int i = output.IndexOf("IOPlatformUUID", StringComparison.Ordinal);
            if (i < 0) return null;
            int q1 = output.IndexOf('"', output.IndexOf('=', i) + 1);
            int q2 = q1 >= 0 ? output.IndexOf('"', q1 + 1) : -1;
            return q1 >= 0 && q2 > q1 ? output[(q1 + 1)..q2] : null;
        }
        catch { return null; }
    }

    private static string ReadWindowsMachineGuid()
    {
        if (!OperatingSystem.IsWindows()) return "";
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            return key?.GetValue("MachineGuid") as string ?? "";
        }
        catch { return ""; }
    }
}

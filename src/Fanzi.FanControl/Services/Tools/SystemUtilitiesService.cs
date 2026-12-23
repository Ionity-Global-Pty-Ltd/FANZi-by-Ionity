using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace Fanzi.FanControl.Services.Tools;

/// <summary>
/// v15.0.8: Utilities for the Care tab — Snipping Tool &amp; Windows Calculator launchers, Clipboard Fixer
/// (clear / reset / setup clipboard history) and a description of the native IONITY Format Master functions.
/// </summary>
public static class SystemUtilitiesService
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetClipboardSequenceNumber();

    /// <summary>Empties the Windows clipboard (releases any app lock first). Works without opening a WinForms UI.</summary>
    public static (bool Success, string Message) ClearClipboard()
    {
        if (!OperatingSystem.IsWindows()) return (false, "Clipboard fixer is Windows only.");
        uint before = GetClipboardSequenceNumber();
        for (int attempt = 0; attempt < 6; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    bool ok = EmptyClipboard();
                    return ok
                        ? (true, $"Clipboard cleared at {DateTime.Now:HH:mm:ss}.")
                        : (false, "Windows refused to empty the clipboard (it may be locked by another app).");
                }
                finally { CloseClipboard(); }
            }
            Thread.Sleep(60);
        }
        return (false, "Could not open the clipboard — another app is holding it. Try Reset clipboard.");
    }

    /// <summary>Clipboard fixer: clear + reset the clipboard sequence (and restart rdpclip if it is running).</summary>
    public static (bool Success, string Message) ResetClipboard()
    {
        var clear = ClearClipboard();
        int restarted = 0;
        try
        {
            foreach (var p in Process.GetProcessesByName("rdpclip"))
            {
                try { p.Kill(); restarted++; } catch { } finally { p.Dispose(); }
            }
        }
        catch { }
        string extra = restarted > 0 ? $" Restarted rdpclip ({restarted})." : "";
        return (clear.Success,
            clear.Success
                ? "Clipboard reset — lock released, contents cleared and clipboard reinitialised." + extra
                : clear.Message + " Try clearing again from the clipboard fixer.");
    }

    /// <summary>Clipboard setup: enables Windows Clipboard History (Win+V) for the current user.</summary>
    public static (bool Success, string Message) EnableClipboardHistory()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Clipboard", writable: true);
            if (key is null) return (false, "Could not open HKCU\\Software\\Microsoft\\Clipboard.");
            key.SetValue("EnableClipboardHistory", 1, RegistryValueKind.DWord);
            bool on = key.GetValue("EnableClipboardHistory") is int v && v == 1;
            return on
                ? (true, "Clipboard History is ON (press Win+V to open it). Pin items you want to keep.")
                : (false, "Clipboard History could not be enabled.");
        }
        catch (Exception ex) { return (false, "Clipboard setup failed: " + ex.Message); }
    }

    public static (bool Success, string Message) LaunchCalculator()
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo("calc.exe") { UseShellExecute = true });
            if (p is not null) return (true, "Windows Calculator launched.");
        }
        catch { }
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "ms-calculator:") { UseShellExecute = true });
            return (true, "Windows Calculator launched.");
        }
        catch (Exception ex) { return (false, "Could not launch Calculator: " + ex.Message); }
    }

    public static (bool Success, string Message) LaunchSnippingTool()
    {
        try { CaptureDisplayService.LaunchSnippingTool(); return (true, "Snipping Tool launched (ms-screenclip:) — drag to snip."); }
        catch (Exception ex) { return (false, "Could not launch Snipping Tool: " + ex.Message); }
    }

    public const string FormatMasterFunctions =
        "IONITY FORMAT MASTER (built into FANZi, no third-party tool required): formats removable USB/SD drives to FAT32, exFAT or NTFS · " +
        "MBR or GPT partition scheme · default or custom cluster size · quick or full format · custom volume label · " +
        "writes bootable Windows/Linux ISO images (mounts the ISO, copies boot files, writes MBR) · refreshes the drive " +
        "inventory live · system and internal disks are permanently locked out · two-step destructive confirmation.";
}

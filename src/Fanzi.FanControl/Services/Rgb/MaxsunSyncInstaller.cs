using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Fanzi.FanControl.Services.Rgb;

/// <summary>
/// v15.0.1: installs / repairs MAXSUN Sync 2 (the official MAXSUN utility) and its <c>MaxsunSyncService</c>.
///
/// Why FANZi needs it on a MAXSUN board (MS-iCraft X870M and friends): OpenRGB has no driver for MAXSUN's
/// onboard / ARGB-header lighting and its ENE DRAM controller. MAXSUN Sync's LocalSystem service exposes both
/// through its own Aura-style HALs (<c>MaxSunNctLight</c> = the motherboard ARGB chain that drives box fans,
/// <c>KINGSTON DRAM LED</c> / ENE DRAM = the RGB sticks). <see cref="MaxsunSyncRgbService"/> talks to that
/// service on 127.0.0.1:5150, so once the service runs FANZi drives motherboard ARGB headers AND RGB RAM.
///
/// Only the official download host (download.maxsun.com.cn) is accepted, the installer's SHA-256 is pinned,
/// its Authenticode signature must verify and belong to MAXSUN, and the service binary is started from the
/// installed folder. Nothing here runs without an explicit click on the MAXSUN Sync banner or Self-Doctor.
/// </summary>
public static class MaxsunSyncInstaller
{
    public const string ServiceName = "MaxsunSyncService";

    /// <summary>Official MAXSUN Sync 2 v2.0.14.2 package (linked from maxsun.com.cn motherboard lighting downloads).</summary>
    public const string OfficialZipUrl =
        "https://download.maxsun.com.cn:8443/mb/driver/MAXSUN_Software/RGB/MaxsunSync2_v2.0.14.2.zip";

    /// <summary>Installer EXE inside the official zip (pinned).</summary>
    public const string InstallerFileName = "MaxsunSync2_v2.0.14.2.exe";

    internal const string ExpectedZipSha256 = "626333F8CAE4C1A9C54E4A9957A6CE3EB893E7EAFAD05D8EAF71AC589867A13C";
    internal const string ExpectedInstallerSha256 = "EDFB68755689B093FAD89E82E92EDBDBD47BB22F9F0985A1E56CEB6A77F597A0";

    /// <summary>MAXSUN's Authenticode subject is "CN=广州铭瑄信息科技有限公司, ..."; accept the English brand too.</summary>
    internal static readonly string[] TrustedSignerMarkers = { "铭瑄", "MAXSUN" };

    private const string StartupTaskName = "MaxsunSync2 Startup";
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"FANZi-IO-nity/{AppVersion.Display}");
        return c;
    }

    /// <summary>Outcome of an install / repair attempt.</summary>
    public sealed record Result(bool Success, bool RebootRequired, string Message);

    // ── Detection ─────────────────────────────────────────────────────────────

    /// <summary>True when the BIOS vendor strings identify a MAXSUN motherboard. Pure - unit-tested.</summary>
    public static bool IsMaxsunBoardName(string? manufacturer, string? product) =>
        (manufacturer ?? "").Contains("MAXSUN", StringComparison.OrdinalIgnoreCase)
        || (product ?? "").Contains("MAXSUN", StringComparison.OrdinalIgnoreCase)
        || (manufacturer ?? "").Contains("铭瑄", StringComparison.Ordinal);

    public static bool IsMaxsunBoard()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            string mfg = bios?.GetValue("BaseBoardManufacturer") as string ?? "";
            string product = bios?.GetValue("BaseBoardProduct") as string ?? "";
            return IsMaxsunBoardName(mfg, product);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Folder that holds MaxsunSync2.exe / MaxsunSyncService.exe, or null when not installed.</summary>
    public static string? FindInstallDir()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            foreach (string root in new[] { pf86, pf }.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                foreach (string vendor in new[] { "Maxsun", "MAXSUN" })
                {
                    string dir = Path.Combine(root, vendor, "MaxsunSync2");
                    if (File.Exists(Path.Combine(dir, "MaxsunSyncService.exe"))) return dir;
                }
            }
        }
        catch { /* treat as not installed */ }
        return null;
    }

    public static bool IsInstalled => FindInstallDir() is not null;

    public static bool IsServiceInstalled
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{ServiceName}");
                return key is not null;
            }
            catch
            {
                return false;
            }
        }
    }

    public static bool IsServiceRunning => ServiceProbe.IsRunning(ServiceName);

    /// <summary>Human state used by the banner and Self-Doctor.</summary>
    public static string DescribeState()
    {
        if (!IsMaxsunBoard()) return "";
        if (!IsInstalled) return "MAXSUN Sync 2 is not installed. FANZi installs the official MAXSUN package (download.maxsun.com.cn) and drives the motherboard ARGB headers (box fans) and RGB RAM through MaxsunSyncService.";
        if (!IsServiceInstalled) return "MAXSUN Sync 2 is installed but MaxsunSyncService is not registered yet - click Repair to finish the setup.";
        if (!IsServiceRunning) return "MaxsunSyncService is stopped - click Start to bring box-fan / board ARGB and RGB RAM control back.";
        return "MaxsunSyncService is running - FANZi drives the motherboard ARGB chain (box fans / case lighting) and RGB RAM through the official MAXSUN HALs.";
    }

    // ── Service control ───────────────────────────────────────────────────────

    /// <summary>Starts MaxsunSyncService if it is installed and stopped. Safe to call from background threads.</summary>
    public static bool TryStartService()
    {
        if (!OperatingSystem.IsWindows() || !IsServiceInstalled) return false;
        if (IsServiceRunning) return true;
        try
        {
            RunSc($"start \"{ServiceName}\"");
            for (int i = 0; i < 24; i++)
            {
                if (IsServiceRunning) return true;
                Thread.Sleep(250);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("MAXSUN Sync: could not start MaxsunSyncService", ex);
        }
        return IsServiceRunning;
    }

    /// <summary>
    /// Closes the MAXSUN Sync UI (MaxsunSync2.exe) but leaves MaxsunSyncService running. The UI streams its own
    /// saved effect to the same HAL devices, so FANZi closes it once FANZi's service path owns the lighting.
    /// </summary>
    public static int CloseUiProcesses()
    {
        int closed = 0;
        try
        {
            foreach (var p in Process.GetProcessesByName("MaxsunSync2"))
            {
                try
                {
                    if (!p.HasExited)
                    {
                        p.Kill(entireProcessTree: true);
                        closed++;
                    }
                }
                catch { /* already gone / access denied */ }
                finally { p.Dispose(); }
            }
        }
        catch (Exception ex)
        {
            AppLog.Info("MAXSUN Sync: closing its UI skipped - " + ex.Message);
        }
        if (closed > 0)
            AppLog.Info($"MAXSUN Sync: closed {closed} MAXSUN Sync UI process(es) - MaxsunSyncService keeps running for FANZi");
        return closed;
    }

    // ── Install / repair ──────────────────────────────────────────────────────

    /// <summary>
    /// Ensures the official MAXSUN Sync 2 package is installed, MaxsunSyncService is registered, set to
    /// automatic start and running. FANZi runs elevated, so the installer needs no extra UAC prompt.
    /// </summary>
    public static async Task<Result> InstallOrRepairAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return new Result(true, false, "MAXSUN Sync is only needed on Windows");

        string? dir = FindInstallDir();
        if (dir is null)
        {
            progress?.Report("Downloading MAXSUN Sync 2 from maxsun.com.cn…");
            string? installed = await DownloadAndInstallAsync(progress, ct).ConfigureAwait(false);
            if (installed is null)
                return new Result(false, false, "MAXSUN Sync 2 could not be installed - check the internet connection and try again");
            dir = installed;
        }

        if (!IsServiceInstalled)
        {
            progress?.Report("Registering MaxsunSyncService…");
            string uiExe = Path.Combine(dir, "MaxsunSync2.exe");
            if (!File.Exists(uiExe))
                return new Result(false, false, "MaxsunSync2.exe is missing from the MAXSUN Sync folder - reinstall MAXSUN Sync 2");

            try
            {
                // `MaxsunSync2.exe install` registers + starts MaxsunSyncService and creates its startup task,
                // then opens the MAXSUN Sync window. That window stays open, so it is closed once the service exists.
                using var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = uiExe,
                    Arguments = "install",
                    WorkingDirectory = dir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
                for (int i = 0; i < 80 && !IsServiceInstalled && !ct.IsCancellationRequested; i++)
                    await Task.Delay(500, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLog.Warn("MAXSUN Sync: service registration failed", ex);
            }

            await Task.Delay(600, ct).ConfigureAwait(false);
            CloseUiProcesses();
        }

        if (!IsServiceInstalled)
            return new Result(false, false, "MAXSUN Sync is installed but MaxsunSyncService could not be registered - open MAXSUN Sync once as Administrator");

        progress?.Report("Starting MaxsunSyncService…");
        // Auto-start at boot so FANZi finds the HAL devices right after sign-in.
        RunSc($"config \"{ServiceName}\" start= auto");
        if (!IsServiceRunning)
            RunSc($"start \"{ServiceName}\"");
        for (int i = 0; i < 30 && !IsServiceRunning && !ct.IsCancellationRequested; i++)
            await Task.Delay(300, ct).ConfigureAwait(false);

        if (!IsServiceRunning)
            return new Result(false, false, "MaxsunSyncService is registered but did not start - restart Windows and try again");

        // The UI opens with `install` and auto-starts at sign-in; FANZi's service path owns the colours instead.
        CloseUiProcesses();
        DisableStartupTask();

        AppLog.Info("MAXSUN Sync: MaxsunSyncService is running - board ARGB headers (box fans) and RGB RAM are controlled by FANZi");
        return new Result(true, false, "MAXSUN Sync service is running - motherboard ARGB headers (box fans) and RGB RAM are now controlled by FANZi");
    }

    private static async Task<string?> DownloadAndInstallAsync(IProgress<string>? progress, CancellationToken ct)
    {
        string workDir = Path.Combine(Path.GetTempPath(), "fanzi-maxsun-sync");
        string zipPath = Path.Combine(workDir, "MaxsunSync2.zip");
        string extractDir = Path.Combine(workDir, "extracted");
        try
        {
            if (Directory.Exists(workDir)) Directory.Delete(workDir, recursive: true);
            Directory.CreateDirectory(workDir);

            using (var resp = await Http.GetAsync(OfficialZipUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? -1;
                await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var dst = File.Create(zipPath);
                byte[] buffer = new byte[81920];
                long copied = 0;
                int lastPct = -1;
                int n;
                while ((n = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    copied += n;
                    if (total > 0)
                    {
                        int pct = (int)(copied * 100 / total);
                        if (pct != lastPct && pct % 10 == 0)
                        {
                            lastPct = pct;
                            progress?.Report($"Downloading MAXSUN Sync 2… {pct}%");
                        }
                    }
                }
            }

            if (!Sha256Equals(zipPath, ExpectedZipSha256))
                return null;

            ZipFile.ExtractToDirectory(zipPath, extractDir);
            string installer = Directory.GetFiles(extractDir, InstallerFileName, SearchOption.AllDirectories).FirstOrDefault()
                               ?? Directory.GetFiles(extractDir, "*.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (installer is null) return null;

            bool hashOk = Sha256Equals(installer, ExpectedInstallerSha256);
            bool trustOk = IsTrustedSigner(installer, out string signer);
            if (!hashOk || !trustOk)
            {
                AppLog.Warn($"MAXSUN Sync: installer rejected (hash ok: {hashOk}, signer: {signer})");
                return null;
            }

            progress?.Report("Installing MAXSUN Sync 2 (official MAXSUN package)…");
            using (var proc = Process.Start(new ProcessStartInfo
            {
                FileName = installer,
                // InstallShield setup launcher: silent MSI install.
                Arguments = "/s /v\"/qn\" /norestart",
                WorkingDirectory = extractDir,
                UseShellExecute = false,
                CreateNoWindow = true,
            }))
            {
                if (proc is not null)
                {
                    await proc.WaitForExitAsync(ct).ConfigureAwait(false);
                    // The launcher can exit with a non-zero code after the MSI itself succeeded, so the
                    // installed files are the source of truth below.
                    AppLog.Info($"MAXSUN Sync: installer exited with code {proc.ExitCode}");
                }
            }

            for (int i = 0; i < 60; i++)
            {
                if (FindInstallDir() is { } found) return found;
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
            return FindInstallDir();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Warn("MAXSUN Sync: install failed", ex);
            return null;
        }
        finally
        {
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, recursive: true); } catch { /* best effort */ }
        }
    }

    private static void DisableStartupTask()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", $"/Change /TN \"{StartupTaskName}\" /Disable")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            p?.WaitForExit(6000);
        }
        catch { /* the task is optional; FANZi starts the service itself */ }
    }

    private static void RunSc(string arguments)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("sc.exe", arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            p?.WaitForExit(10000);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"MAXSUN Sync: sc.exe {arguments.Split(' ')[0]} failed", ex);
        }
    }

    internal static bool Sha256Equals(string path, string expectedHex)
    {
        try
        {
            using var stream = File.OpenRead(path);
            byte[] hash = SHA256.HashData(stream);
            return Convert.ToHexString(hash).Equals(expectedHex, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>WinVerifyTrust + signer must be MAXSUN's certificate (铭瑄 / MAXSUN).</summary>
    internal static bool IsTrustedSigner(string path, out string signer)
    {
        signer = "unsigned";
        if (!WinTrust.Verify(path, out int trustResult))
        {
            signer = $"WinVerifyTrust 0x{trustResult:X8}";
            return false;
        }
        try
        {
#pragma warning disable SYSLIB0057 // CreateFromSignedFile: reads the embedded signer certificate
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            signer = cert.Subject;
            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            bool chainOk = chain.Build(cert);
            return chainOk && TrustedSignerMarkers.Any(m => cert.Subject.Contains(m, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            signer = ex.Message;
            return false;
        }
    }

    /// <summary>Minimal service state probe (advapi32) so the 15 s RGB watchdog does not spawn sc.exe.</summary>
    private static class ServiceProbe
    {
        private const uint ScManagerConnect = 0x0001;
        private const uint ServiceQueryStatus = 0x0004;
        private const uint ServiceRunning = 4;

        [StructLayout(LayoutKind.Sequential)]
        private struct ServiceStatus
        {
            public uint ServiceType;
            public uint CurrentState;
            public uint ControlsAccepted;
            public uint Win32ExitCode;
            public uint ServiceSpecificExitCode;
            public uint CheckPoint;
            public uint WaitHint;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr OpenSCManager(string? machineName, string? databaseName, uint desiredAccess);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr OpenService(IntPtr scManager, string serviceName, uint desiredAccess);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool QueryServiceStatus(IntPtr service, out ServiceStatus status);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool CloseServiceHandle(IntPtr handle);

        public static bool IsRunning(string name)
        {
            if (!OperatingSystem.IsWindows()) return false;
            IntPtr scm = IntPtr.Zero, svc = IntPtr.Zero;
            try
            {
                scm = OpenSCManager(null, null, ScManagerConnect);
                if (scm == IntPtr.Zero) return false;
                svc = OpenService(scm, name, ServiceQueryStatus);
                if (svc == IntPtr.Zero) return false;
                return QueryServiceStatus(svc, out var status) && status.CurrentState == ServiceRunning;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (svc != IntPtr.Zero) CloseServiceHandle(svc);
                if (scm != IntPtr.Zero) CloseServiceHandle(scm);
            }
        }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Fanzi.FanControl.Services;
using Fanzi.FanControl.Services.OpenRgb;
using Xunit;

namespace Fanzi.FanControl.Tests;

/// <summary>v15.4.0: Linux / Raspberry Pi / macOS support - OpenRGB AppImage resolution + install, no Windows .exe on Unix.</summary>
public sealed class V15_4_CrossPlatformTests
{
    private const string ReleasesHtml = """
        <tr><td class=platform><img src=/linux.svg alt=Linux><br>Linux
        <td><a href=https://codeberg.org/OpenRGB/OpenRGB/releases/download/release_1.0/OpenRGB_1.0_x86_64_81bbe18.AppImage>AppImage (x86_64)</a>
        <td><a href=https://codeberg.org/OpenRGB/OpenRGB/releases/download/release_1.0/OpenRGB_1.0_arm64_81bbe18.AppImage>AppImage (arm64)</a>
        <td><a href=https://codeberg.org/OpenRGB/OpenRGB/releases/download/release_1.0/OpenRGB_1.0_i386_81bbe18.AppImage>AppImage (i386)</a>
        <tr><td class=platform><img src=/windows.svg alt=Windows><br>Windows
        <td><a href=https://codeberg.org/OpenRGB/OpenRGB/releases/download/release_1.0/OpenRGB_1.0_Windows_64_81bbe18.zip>Portable (.zip)</a>
        """;

    [Fact]
    public void Linux_resolver_picks_AppImage_for_architecture()
    {
        var baseUri = new Uri("https://openrgb.org/");
        var x64 = OpenRgbReleaseResolver.ParseLinuxAppImageUrls(ReleasesHtml, baseUri, Architecture.X64);
        var arm = OpenRgbReleaseResolver.ParseLinuxAppImageUrls(ReleasesHtml, baseUri, Architecture.Arm64);
        Assert.Single(x64);
        Assert.EndsWith("OpenRGB_1.0_x86_64_81bbe18.AppImage", x64[0].AbsoluteUri);
        Assert.Single(arm);
        Assert.EndsWith("OpenRGB_1.0_arm64_81bbe18.AppImage", arm[0].AbsoluteUri);
    }

    [Fact]
    public void Linux_pinned_fallbacks_cover_rpi_arm64_and_x64()
    {
        Assert.Contains(OpenRgbReleaseResolver.LinuxPinnedFallbackUrls(Architecture.X64), u => u.AbsoluteUri.EndsWith(".AppImage"));
        Assert.Contains(OpenRgbReleaseResolver.LinuxPinnedFallbackUrls(Architecture.Arm64), u => u.AbsoluteUri.Contains("arm64") && u.AbsoluteUri.EndsWith(".AppImage"));
    }

    [Fact]
    public void Windows_OpenRGB_exe_is_never_a_usable_binary_on_unix()
    {
        Assert.True(OpenRgbServerManager.IsWindowsPortableExe("/home/carls/.local/share/FANZI/OpenRGB/OpenRGB.exe"));
        Assert.False(OpenRgbServerManager.IsWindowsPortableExe("/home/carls/.local/share/FANZI/OpenRGB/OpenRGB.AppImage"));
        if (OperatingSystem.IsWindows()) return;

        string dir = Path.Combine(Path.GetTempPath(), "fanzi-v154-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string exe = Path.Combine(dir, "OpenRGB.exe");
            string app = Path.Combine(dir, "OpenRGB.AppImage");
            File.WriteAllText(exe, "MZ");
            File.WriteAllText(app, "ELF");
            Assert.False(OpenRgbServerManager.IsUsableOpenRgbFile(exe));
            Assert.True(OpenRgbServerManager.IsUsableOpenRgbFile(app));
            // chmod helper sets the executable bit on Unix
            OpenRgbPackageInstaller.TryChmodExecutable(app);
            Assert.True(File.GetUnixFileMode(app).HasFlag(UnixFileMode.UserExecute));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Linux_AppImage_install_with_no_sources_fails_cleanly()
    {
        string dir = Path.Combine(Path.GetTempPath(), "fanzi-v154-bad-" + Guid.NewGuid().ToString("N"));
        try
        {
            var r = OpenRgbPackageInstaller.InstallLinuxAppImageAsync(Array.Empty<Uri>(), dir, ct: CancellationToken.None).GetAwaiter().GetResult();
            Assert.False(r.Success);
            Assert.Contains("AppImage", r.Error);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}

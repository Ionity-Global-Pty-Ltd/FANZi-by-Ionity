using System;

namespace Fanzi.FanControl.Services;

/// <summary>
/// v15.4.0: hard Terms &amp; Conditions gate. FANZi MUST NOT activate any function (hardware polling, fan/RGB control,
/// tray, update, server) until the user accepts the Terms for the running version, and it closes if they decline.
/// Pure helpers so the rule is unit-tested.
/// </summary>
public static class TermsGateService
{
    /// <summary>Test/render harnesses bypass the gate (they never show the overlay).</summary>
    public static bool IsTestHost
    {
        get
        {
            string? render = Environment.GetEnvironmentVariable("FANZI_RENDER_TESTS");
            return !string.IsNullOrEmpty(render)
                   || AppDomain.CurrentDomain.FriendlyName.Contains("testhost", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>True when the gate must be shown: the accepted version differs from the running version.</summary>
    public static bool NeedsAcceptance(string? acceptedVersion, string currentVersion)
        => !string.Equals((acceptedVersion ?? "").Trim(), (currentVersion ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>True while the app is allowed to run features.</summary>
    public static bool IsActivated(string? acceptedVersion, string currentVersion, bool isTestHost)
        => isTestHost || !NeedsAcceptance(acceptedVersion, currentVersion);

    /// <summary>Stamps the accepted version (the caller persists settings before starting any feature).</summary>
    public static string Accept(string currentVersion) => (currentVersion ?? "").Trim();
}

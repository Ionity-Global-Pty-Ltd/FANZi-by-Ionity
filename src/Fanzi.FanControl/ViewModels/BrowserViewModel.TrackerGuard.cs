using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Services;
using Fanzi.FanControl.Services.Tools;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v15.4.0: "Block new cookie trackers totally", cookie-tracker logging, and backup/location of certificates +
/// shader caches (same as the cookie backup) - all inside the Browser tab's Tracker &amp; Cookie Guard card.
/// </summary>
public sealed partial class BrowserViewModel
{
    /// <summary>v15.4.0: Block new cookie trackers totally - adds every known ad/tracker/cookie-sync domain to the hosts block list.</summary>
    [ObservableProperty] private bool _blockCookieTrackers;
    [ObservableProperty] private string _trackerGuardStatus = "Cookie tracker block is off.";
    [ObservableProperty] private string _lastGuardBackupPath = "";
    [ObservableProperty] private bool _hasLastGuardBackupPath;

    partial void OnBlockCookieTrackersChanged(bool value) => ApplyCookieTrackerBlock(value);

    private void ApplyCookieTrackerBlock(bool on)
    {
        int added = 0;
        if (on)
        {
            foreach (string domain in TrackerGuardService.CookieTrackerDomains)
                if (!BlockedDomains.Contains(domain, StringComparer.OrdinalIgnoreCase)) { BlockedDomains.Add(domain); added++; }
            if (!AdBlockEnabled) AdBlockEnabled = true;
        }
        else
        {
            foreach (string domain in TrackerGuardService.CookieTrackerDomains)
                BlockedDomains.Remove(domain);
        }
        Save();
        if (AdBlockEnabled) ApplyAdBlockCore();
        TrackerGuardStatus = on
            ? $"Block new cookie trackers: ON - {added} tracker domain(s) added, {BlockedDomains.Count} total blocked in hosts."
            : "Block new cookie trackers: OFF - tracker domains removed from the hosts block list.";
        StatusMessage = TrackerGuardStatus;
    }

    /// <summary>v15.4.0: logs the current browser's cookie stores (size, path, tracker-domain hint) into the local cookie-tracker log.</summary>
    [RelayCommand]
    private void LogCookieTrackers()
    {
        try
        {
            int logged = 0;
            foreach (var p in Profiles.Select(x => x.Profile))
            {
                if (!System.IO.File.Exists(p.CookiesPath)) continue;
                long bytes = new System.IO.FileInfo(p.CookiesPath).Length;
                TrackerGuardService.LogCookieTracker(p.BrowserName, p.ProfileName, p.CookiesPath, bytes);
                logged++;
            }
            TrackerGuardStatus = logged == 0
                ? "No cookie stores found to log yet."
                : $"Logged {logged} cookie store(s) to {TrackerGuardService.CookieLogFileFor(DateTime.Now)}";
            StatusMessage = TrackerGuardStatus;
        }
        catch (Exception ex) { TrackerGuardStatus = "Cookie tracker log failed: " + ex.Message; }
    }

    /// <summary>v15.4.0: backs up the OS certificate stores to a zip under the guard backups folder and shows the location.</summary>
    [RelayCommand]
    private async Task BackupCertificatesAsync()
    {
        TrackerGuardStatus = "Backing up certificates...";
        var r = await Task.Run(TrackerGuardService.BackupCertificates);
        SetGuardBackupResult(r);
    }

    /// <summary>v15.4.0: backs up GPU / browser shader caches to a zip under the guard backups folder and shows the location.</summary>
    [RelayCommand]
    private async Task BackupShaderCachesAsync()
    {
        TrackerGuardStatus = "Backing up shader caches...";
        var r = await Task.Run(TrackerGuardService.BackupShaderCaches);
        SetGuardBackupResult(r);
    }

    private void SetGuardBackupResult(BrowserActionResult r)
    {
        TrackerGuardStatus = r.Message;
        StatusMessage = r.Message;
        if (r.Ok && !string.IsNullOrWhiteSpace(r.BackupPath))
        {
            LastActionPath = r.BackupPath;
            LastGuardBackupPath = r.BackupPath;
            HasLastGuardBackupPath = true;
        }
    }
}

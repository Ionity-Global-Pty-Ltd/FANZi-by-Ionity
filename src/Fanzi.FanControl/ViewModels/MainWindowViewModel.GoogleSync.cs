using CommunityToolkit.Mvvm.ComponentModel;
using Fanzi.FanControl.Services;
using System;
using System.Globalization;
using System.Threading.Tasks;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v15: automatic Google Drive cloud backup — no manual Sync Up / Sync Down buttons. Once signed in to Google,
/// FANZi merges with the cloud bundle (if any) and pushes the result every day at <b>12:00 local time</b>.
/// If the PC was off at noon, the sync runs on the first tick after 12:00; it never runs more than once a day.
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>"Auto-sync daily at 12:00 · last: … · next: …" line in the Cloud Sync card.</summary>
    [ObservableProperty] private string _googleAutoSyncText = "";

    /// <summary>
    /// Daily cloud sync rule (unit-tested): due once it is 12:00 or later local time and the last auto-sync was
    /// before today's 12:00 (or never).
    /// </summary>
    internal static bool IsDailyCloudSyncDue(DateTime localNow, DateTime? lastSyncUtc)
    {
        DateTime noonToday = localNow.Date.AddHours(12);
        if (localNow < noonToday) return false;
        if (lastSyncUtc is not DateTime last) return true;
        DateTime lastLocal = (last.Kind == DateTimeKind.Utc ? last : last.ToUniversalTime()).ToLocalTime();
        return lastLocal < noonToday;
    }

    private void MarkCloudAutoSyncNow()
    {
        _appSettings.LastCloudAutoSyncUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        _ = SaveSettingsAsync();
        UpdateGoogleAutoSyncText();
    }

    internal void UpdateGoogleAutoSyncText()
    {
        if (!IsLoggedInGoogle || string.IsNullOrWhiteSpace(GoogleUserEmail)) { GoogleAutoSyncText = string.Empty; return; }

        DateTime? lastAutoUtc = DateTime.TryParse(_appSettings.LastCloudAutoSyncUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime lastAuto)
            ? lastAuto.ToUniversalTime() : null;
        DateTime? lastLocal = lastAutoUtc?.ToLocalTime();
        DateTime nowLocal = DateTime.Now;
        string lastText = lastLocal is DateTime l ? l.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "not yet";
        string nextText = IsDailyCloudSyncDue(nowLocal, lastAutoUtc)
            ? "due now"
            : nowLocal >= nowLocal.Date.AddHours(12) ? "tomorrow 12:00" : "today 12:00";
        GoogleAutoSyncText = $"Auto-sync daily at 12:00 · last: {lastText} · next: {nextText}";
    }

    /// <summary>Daily automatic two-way sync: merge the cloud bundle (if any), then push the merged result.</summary>
    private async Task RunDailyCloudSyncAsync()
    {
        if (!IsLoggedInGoogle || string.IsNullOrWhiteSpace(GoogleUserEmail)) return;
        try
        {
            GoogleSyncStatus = "Auto-sync: merging with Google Drive…";
            await GoogleSyncDownAsync();
            await GoogleSyncUpAsync();
            if (IsLoggedInGoogle)
            {
                GoogleSyncStatus = $"Auto-synced {DateTime.Now:HH:mm} · {Profiles.Count} profile(s) backed up to your Google Drive";
                AppLog.Info("Google Drive auto-sync complete");
            }
            UpdateGoogleAutoSyncText();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            GoogleSyncStatus = "Auto-sync failed: " + ex.Message;
            AppLog.Warn("Daily Google Drive auto-sync failed", ex);
        }
    }
}

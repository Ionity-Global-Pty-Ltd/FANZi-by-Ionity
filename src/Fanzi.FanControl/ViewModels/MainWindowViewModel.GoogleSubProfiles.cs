using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Models;
using Fanzi.FanControl.Services;

namespace Fanzi.FanControl.ViewModels;

/// <summary>
/// v15.4.4: "Program saves profile with Google LOGIN, then it's a SUB PROFILE dropdown" - named cloud sub-profiles
/// stored in the signed-in user's private Google Drive appDataFolder as fanzi_sub_&lt;name&gt;.json. The Google
/// account card in Settings shows a dropdown of saved sub-profiles to save / pick / load / delete.
/// </summary>
public partial class MainWindowViewModel
{
    private const string GoogleSubProfilePrefix = "fanzi_sub_";
    private const string GoogleSubProfileSuffix = ".json";

    /// <summary>Names of the sub-profiles in the user's Google Drive (without prefix/suffix).</summary>
    public ObservableCollection<string> GoogleSubProfiles { get; } = new();
    [ObservableProperty] private int _selectedGoogleSubProfileIndex = -1;
    [ObservableProperty] private string _newGoogleSubProfileName = "";
    [ObservableProperty] private string _googleSubProfileStatus = "";

    public bool HasGoogleSubProfiles => GoogleSubProfiles.Count > 0;
    public bool CanLoadGoogleSubProfile => IsLoggedInGoogle && SelectedGoogleSubProfileIndex >= 0 && SelectedGoogleSubProfileIndex < GoogleSubProfiles.Count;

    partial void OnSelectedGoogleSubProfileIndexChanged(int value)
    {
        OnPropertyChanged(nameof(CanLoadGoogleSubProfile));
        if (value >= 0 && value < GoogleSubProfiles.Count)
            GoogleSubProfileStatus = $"Sub-profile selected: {GoogleSubProfiles[value]}";
    }

    private void ResetGoogleSubProfiles()
    {
        GoogleSubProfiles.Clear();
        SelectedGoogleSubProfileIndex = -1;
        OnPropertyChanged(nameof(HasGoogleSubProfiles));
        OnPropertyChanged(nameof(CanLoadGoogleSubProfile));
    }

    /// <summary>Refreshes the sub-profile dropdown from the signed-in Google Drive (fanzi_sub_*.json).</summary>
    [RelayCommand]
    private async Task RefreshGoogleSubProfilesAsync()
    {
        if (!IsLoggedInGoogle) { GoogleSubProfileStatus = "Sign in with Google first."; return; }
        try
        {
            var files = await _googleProfile.ListCloudProfilesAsync(_disposeTokenSource.Token);
            var subs = files
                .Where(n => n.StartsWith(GoogleSubProfilePrefix, StringComparison.OrdinalIgnoreCase) && n.EndsWith(GoogleSubProfileSuffix, StringComparison.OrdinalIgnoreCase))
                .Select(n => n[GoogleSubProfilePrefix.Length..^GoogleSubProfileSuffix.Length])
                .Where(n => n.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
            string? keep = SelectedGoogleSubProfileIndex >= 0 && SelectedGoogleSubProfileIndex < GoogleSubProfiles.Count ? GoogleSubProfiles[SelectedGoogleSubProfileIndex] : null;
            GoogleSubProfiles.Clear();
            foreach (var s in subs) GoogleSubProfiles.Add(s);
            SelectedGoogleSubProfileIndex = keep is not null ? GoogleSubProfiles.IndexOf(keep) : (GoogleSubProfiles.Count > 0 ? 0 : -1);
            OnPropertyChanged(nameof(HasGoogleSubProfiles));
            OnPropertyChanged(nameof(CanLoadGoogleSubProfile));
            GoogleSubProfileStatus = GoogleSubProfiles.Count == 0
                ? "No saved Google sub-profiles yet - type a name and press Save."
                : $"{GoogleSubProfiles.Count} Google sub-profile(s) in your Drive";
        }
        catch (Exception ex) { GoogleSubProfileStatus = "Could not list Google sub-profiles: " + ex.Message; }
    }

    /// <summary>Builds the same sanitized cloud bundle as the daily sync (fan curves, duty targets, cooling prefs).</summary>
    private CloudProfileBundle BuildCloudBundle()
    {
        var sanitized = Profiles.Select(t => new FanProfile
        {
            Id = t.Profile.Id,
            Name = t.Profile.Name,
            CpuFanDesiredPercent = t.Profile.CpuFanDesiredPercent,
            CpuWarningThresholdDegrees = t.Profile.CpuWarningThresholdDegrees,
            NotificationEmail = string.Empty,
            FanCurve = t.Profile.FanCurve is not null ? new List<FanCurvePoint>(t.Profile.FanCurve) : new(),
            FanChannelPercents = t.Profile.FanChannelPercents is not null ? new Dictionary<string, double>(t.Profile.FanChannelPercents) : new(),
            UseFanCurve = t.Profile.UseFanCurve,
        }).ToList();
        return new CloudProfileBundle
        {
            SavedAtUtc = DateTime.UtcNow,
            ActiveProfileName = _activeProfileTab?.Profile.Name ?? sanitized.FirstOrDefault()?.Name ?? "",
            AutopilotGoal = _appSettings.AutopilotGoal.ToString(),
            AutopilotQuietHours = AutopilotQuietHours,
            Profiles = sanitized,
        };
    }

    /// <summary>Applies a cloud bundle to the local profiles (merges by name, adds missing, switches to the active one).</summary>
    private int ApplyCloudBundle(CloudProfileBundle? bundle)
    {
        if (bundle?.Profiles is not { Count: > 0 }) return 0;
        int updated = 0;
        foreach (var remote in bundle.Profiles)
        {
            var tab = Profiles.FirstOrDefault(p => string.Equals(p.Profile.Name, remote.Name, StringComparison.OrdinalIgnoreCase));
            if (tab is not null)
            {
                tab.Profile.CpuFanDesiredPercent = remote.CpuFanDesiredPercent;
                tab.Profile.CpuWarningThresholdDegrees = remote.CpuWarningThresholdDegrees;
                tab.Profile.FanCurve = remote.FanCurve ?? new();
                tab.Profile.FanChannelPercents = remote.FanChannelPercents ?? new();
                tab.Profile.UseFanCurve = remote.UseFanCurve;
                updated++;
            }
            else
            {
                remote.NotificationEmail ??= string.Empty;
                remote.FanCurve ??= new();
                remote.FanChannelPercents ??= new();
                _appSettings.Profiles.Add(remote);
                Profiles.Add(new ProfileTabViewModel(remote, OnSelectProfile, OnDeleteProfile, OnRenameProfile));
                updated++;
            }
        }
        if (Enum.TryParse<AI.AutopilotGoal>(bundle.AutopilotGoal, ignoreCase: true, out var goal))
            _appSettings.AutopilotGoal = goal.ToString();
        AutopilotQuietHours = bundle.AutopilotQuietHours;
        var target = Profiles.FirstOrDefault(p => string.Equals(p.Profile.Name, bundle.ActiveProfileName, StringComparison.OrdinalIgnoreCase))
                     ?? _activeProfileTab ?? Profiles.FirstOrDefault();
        if (target is not null) ActivateProfileTab(target, applyToVm: true);
        _ = SaveSettingsAsync();
        return updated;
    }

    /// <summary>v15.4.4: saves the current profiles + Autopilot settings as a named Google sub-profile (fanzi_sub_&lt;name&gt;.json).</summary>
    [RelayCommand]
    private async Task SaveGoogleSubProfileAsync()
    {
        if (!IsLoggedInGoogle) { GoogleSubProfileStatus = "Sign in with Google first."; return; }
        string name = SanitizeSubProfileName(NewGoogleSubProfileName);
        if (string.IsNullOrEmpty(name)) { name = SanitizeSubProfileName(_activeProfileTab?.Profile.Name ?? "Profile"); }
        if (string.IsNullOrEmpty(name)) { GoogleSubProfileStatus = "Type a sub-profile name first."; return; }
        try
        {
            string json = JsonSerializer.Serialize(BuildCloudBundle());
            bool ok = await _googleProfile.UploadProfileAsync(json, GoogleSubProfilePrefix + name + GoogleSubProfileSuffix, _disposeTokenSource.Token);
            GoogleSubProfileStatus = ok ? $"Saved sub-profile '{name}' to your Google Drive" : _googleProfile.Status;
            if (ok) { NewGoogleSubProfileName = ""; await RefreshGoogleSubProfilesAsync(); SelectedGoogleSubProfileIndex = GoogleSubProfiles.IndexOf(name); }
        }
        catch (Exception ex) { GoogleSubProfileStatus = "Save sub-profile failed: " + ex.Message; }
    }

    /// <summary>v15.4.4: loads the sub-profile picked in the Google dropdown and applies it locally.</summary>
    [RelayCommand]
    private async Task LoadGoogleSubProfileAsync()
    {
        if (!IsLoggedInGoogle) { GoogleSubProfileStatus = "Sign in with Google first."; return; }
        if (SelectedGoogleSubProfileIndex < 0 || SelectedGoogleSubProfileIndex >= GoogleSubProfiles.Count) { GoogleSubProfileStatus = "Pick a sub-profile first."; return; }
        string name = GoogleSubProfiles[SelectedGoogleSubProfileIndex];
        try
        {
            GoogleSubProfileStatus = $"Loading sub-profile '{name}' from Google Drive...";
            string? json = await _googleProfile.DownloadProfileAsync(GoogleSubProfilePrefix + name + GoogleSubProfileSuffix, _disposeTokenSource.Token);
            if (json is null) { GoogleSubProfileStatus = $"Sub-profile '{name}' not found in Google Drive."; return; }
            var bundle = JsonSerializer.Deserialize<CloudProfileBundle>(json);
            int n = ApplyCloudBundle(bundle);
            GoogleSubProfileStatus = n > 0 ? $"Loaded sub-profile '{name}' ({n} profile(s) applied)." : $"Sub-profile '{name}' is empty.";
        }
        catch (Exception ex) { GoogleSubProfileStatus = "Load sub-profile failed: " + ex.Message; }
    }

    /// <summary>v15.4.4: deletes the selected Google sub-profile file from Drive.</summary>
    [RelayCommand]
    private async Task DeleteGoogleSubProfileAsync()
    {
        if (!IsLoggedInGoogle || SelectedGoogleSubProfileIndex < 0 || SelectedGoogleSubProfileIndex >= GoogleSubProfiles.Count) return;
        string name = GoogleSubProfiles[SelectedGoogleSubProfileIndex];
        try
        {
            bool ok = await _googleProfile.DeleteCloudFileAsync(GoogleSubProfilePrefix + name + GoogleSubProfileSuffix, _disposeTokenSource.Token);
            GoogleSubProfileStatus = ok ? $"Deleted sub-profile '{name}' from Google Drive" : _googleProfile.Status;
            await RefreshGoogleSubProfilesAsync();
        }
        catch (Exception ex) { GoogleSubProfileStatus = "Delete sub-profile failed: " + ex.Message; }
    }

    internal static string SanitizeSubProfileName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var chars = (raw.Trim() ?? "").Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.').Take(40).ToArray();
        return new string(chars).Trim().Replace(' ', '_');
    }
}

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Models;
using Fanzi.FanControl.Services;

namespace Fanzi.FanControl.ViewModels;

/// <summary>Snapshot persisted by <see cref="MainWindowViewModel"/> into AppSettings.</summary>
public sealed record BrowserSettingsSnapshot(
    string PreferredPath, string HomeUrl, bool CookieGuard, bool AdBlock,
    List<string> BlockedDomains, List<string> QuickLinks, List<string> LocalHistory);

/// <summary>ComboBox entry for an installed browser.</summary>
public sealed record BrowserChoice(InstalledBrowser Browser)
{
    public string Label => Browser.IsDefault ? $"{Browser.Name}  ·  Windows default" : Browser.Name;
    public override string ToString() => Label;
}

/// <summary>ComboBox entry for a browser profile.</summary>
public sealed record BrowserProfileChoice(BrowserProfileInfo Profile)
{
    public override string ToString() => Profile.DisplayLabel;
}

/// <summary>
/// v13.0 Browser &amp; Network Care tab view model: launch the picked/default browser, audit profiles and
/// extensions, export / copy / clear cookies with Cookie Guard, clear history / caches / site data, wipe
/// everything, block ads via the hosts file, switch DNS presets and reset the network stack.
/// </summary>
public sealed partial class BrowserViewModel : ViewModelBase
{
    private bool _applyingSettings;

    public ObservableCollection<BrowserChoice> Browsers { get; } = new();
    public ObservableCollection<BrowserProfileChoice> Profiles { get; } = new();
    public ObservableCollection<BrowserExtensionInfo> Extensions { get; } = new();
    public ObservableCollection<string> QuickLinks { get; } = new();
    public ObservableCollection<string> LocalHistory { get; } = new();
    public ObservableCollection<string> BlockedDomains { get; } = new();

    // Computed visibility helpers (compiled bindings prefer bool over Count).
    public bool HasQuickLinks => QuickLinks.Count > 0;
    public bool HasExtensions => Extensions.Count > 0;
    public bool HasBlockedDomains => BlockedDomains.Count > 0;
    public bool HasLocalHistory => LocalHistory.Count > 0;
    public bool HasLastActionPath => !string.IsNullOrWhiteSpace(LastActionPath);

    public BrowserViewModel()
    {
        QuickLinks.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasQuickLinks));
        Extensions.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasExtensions));
            OnPropertyChanged(nameof(BrowserExtensionsToggleLabel));
        };
        BlockedDomains.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasBlockedDomains));
        LocalHistory.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasLocalHistory));
    }

    public IReadOnlyList<string> DnsPresetLabels { get; } = BrowserGuardService.DnsPresets.Select(p => p.Label).ToArray();

    /// <summary>Clipboard hook supplied by the view (TopLevel.Clipboard).</summary>
    public Func<string, Task>? CopyToClipboard { get; set; }

    private Action<BrowserSettingsSnapshot>? _persist;

    // ── Launcher ──────────────────────────────────────────────────────────────
    [ObservableProperty] private string _urlInput = "";
    [ObservableProperty] private string _homeUrl = "https://www.ionity.co.za";
    [ObservableProperty] private string _defaultBrowserLabel = "Detecting…";
    [ObservableProperty] private int _selectedBrowserIndex = -1;
    [ObservableProperty] private int _selectedProfileIndex = -1;

    // ── Status / audit text ───────────────────────────────────────────────────
    [ObservableProperty] private string _browserInventoryText = "";
    [ObservableProperty] private string _profileInfoText = "No browser profile selected.";
    [ObservableProperty] private string _cookiesSizeText = "Cookies: —";
    [ObservableProperty] private string _historySizeText = "History: —";
    [ObservableProperty] private string _cacheSizeText = "Caches: —";
    [ObservableProperty] private string _siteDataSizeText = "Site data: —";
    [ObservableProperty] private string _extensionsSummary = "No profile selected.";
    [ObservableProperty] private string _guardStatusText = "";
    [ObservableProperty] private string _adBlockStatusText = "Ad blocker is off.";
    [ObservableProperty] private string _networkStatusText = "DNS preset not applied yet.";
    [ObservableProperty] private string _statusMessage = "Pick a browser and profile to audit cookies, caches and extensions.";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastActionPath))]
    private string _lastActionPath = "";
    [ObservableProperty] private string _cookieDiffText = "Cookie diff: —";

    // v15.4.6: the Browser tab is simplified - the secondary launcher controls, the folder shortcuts and the long
    // extensions list are behind small "More…" / "Folders…" / "Extensions" dropdowns instead of a wall of rows.
    [ObservableProperty] private bool _isBrowserLauncherMoreOpen;
    [ObservableProperty] private bool _isBrowserFoldersOpen;
    [ObservableProperty] private bool _isBrowserExtensionsOpen;

    public string BrowserExtensionsToggleLabel => IsBrowserExtensionsOpen
        ? $"Hide extensions · {Extensions.Count}"
        : $"Show extensions · {Extensions.Count}";

    [RelayCommand] private void ToggleBrowserLauncherMore() => IsBrowserLauncherMoreOpen = !IsBrowserLauncherMoreOpen;
    [RelayCommand] private void ToggleBrowserFolders() => IsBrowserFoldersOpen = !IsBrowserFoldersOpen;
    [RelayCommand] private void ToggleBrowserExtensions() => IsBrowserExtensionsOpen = !IsBrowserExtensionsOpen;

    partial void OnIsBrowserExtensionsOpenChanged(bool value) => OnPropertyChanged(nameof(BrowserExtensionsToggleLabel));

    // ── Settings toggles ──────────────────────────────────────────────────────
    [ObservableProperty] private bool _cookieGuardEnabled = true;
    [ObservableProperty] private bool _adBlockEnabled;
    [ObservableProperty] private string _newBlockedDomain = "";
    [ObservableProperty] private int _selectedDnsIndex;

    private BrowserChoice? CurrentBrowser => SelectedBrowserIndex >= 0 && SelectedBrowserIndex < Browsers.Count ? Browsers[SelectedBrowserIndex] : null;
    private BrowserProfileChoice? CurrentProfile => SelectedProfileIndex >= 0 && SelectedProfileIndex < Profiles.Count ? Profiles[SelectedProfileIndex] : null;

    // ── Lifecycle ─────────────────────────────────────────────────────────────

    /// <summary>Loads saved browser settings, detects browsers/profiles and wires the persistence callback.</summary>
    public void ApplySettings(AppSettings settings, Action<BrowserSettingsSnapshot> persist)
    {
        _applyingSettings = true;
        _persist = persist;
        try
        {
            HomeUrl = string.IsNullOrWhiteSpace(settings.BrowserHomeUrl) ? "https://www.ionity.co.za" : settings.BrowserHomeUrl;
            CookieGuardEnabled = settings.BrowserCookieGuard;
            AdBlockEnabled = settings.BrowserAdBlockEnabled;
            BlockedDomains.Clear();
            foreach (var d in settings.BrowserBlockedDomains) BlockedDomains.Add(d);
            QuickLinks.Clear();
            foreach (var u in settings.BrowserQuickLinks) QuickLinks.Add(u);
            LocalHistory.Clear();
            foreach (var h in settings.BrowserLocalHistory) LocalHistory.Add(h);
        }
        finally { _applyingSettings = false; }

        RefreshBrowsers(preferredPath: settings.BrowserPreferredPath, initial: true);
        AdBlockStatusText = AdBlockEnabled
            ? $"Ad & tracker blocker is ON — {BrowserGuardService.CountBlockedInHosts(BrowserGuardService.HostsPath)} domain(s) currently blocked in the hosts file."
            : "Ad & tracker blocker is OFF — your hosts file is untouched.";
    }

    private void Save()
    {
        if (_applyingSettings) return;
        _persist?.Invoke(new BrowserSettingsSnapshot(
            CurrentBrowser?.Browser.ExePath ?? "",
            HomeUrl,
            CookieGuardEnabled,
            AdBlockEnabled,
            BlockedDomains.ToList(),
            QuickLinks.ToList(),
            LocalHistory.ToList()));
    }

    partial void OnHomeUrlChanged(string value) => Save();
    partial void OnCookieGuardEnabledChanged(bool value) => Save();

    partial void OnSelectedBrowserIndexChanged(int value)
    {
        RefreshProfilesForSelectedBrowser();
        Save();
    }

    partial void OnSelectedProfileIndexChanged(int value) => RefreshProfileDetails();

    // ── Detection & audit ─────────────────────────────────────────────────────

    /// <summary>Re-detects installed browsers and selects the saved/preferred one (else the Windows default).</summary>
    public void RefreshBrowsers(string? preferredPath, bool initial = false)
    {
        var installed = BrowserGuardService.GetInstalledBrowsers();
        Browsers.Clear();
        foreach (var b in installed) Browsers.Add(new BrowserChoice(b));
        DefaultBrowserLabel = BrowserGuardService.GetDefaultBrowserLabel();

        int pick = -1;
        if (!string.IsNullOrWhiteSpace(preferredPath))
            pick = Browsers.ToList().FindIndex(b => string.Equals(b.Browser.ExePath, preferredPath, StringComparison.OrdinalIgnoreCase));
        if (pick < 0 && Browsers.Count > 0)
            pick = Browsers.ToList().FindIndex(b => b.Browser.IsDefault);
        if (pick < 0 && Browsers.Count > 0) pick = 0;

        _applyingSettings = true;
        try { SelectedBrowserIndex = pick; }
        finally { _applyingSettings = false; }
        RefreshProfilesForSelectedBrowser();

        int withProfiles = Browsers.Count(b => BrowserGuardService.GetProfiles(b.Browser).Count > 0);
        BrowserInventoryText = Browsers.Count == 0
            ? "No Chromium / Firefox-based browsers were found on this PC."
            : $"{Browsers.Count} browser(s) detected · Windows default: {DefaultBrowserLabel} · {withProfiles} with local profiles found.";
    }

    private void RefreshProfilesForSelectedBrowser()
    {
        var previous = CurrentProfile?.Profile.Key;
        Profiles.Clear();
        Extensions.Clear();
        var browser = CurrentBrowser?.Browser;
        if (browser is not null)
        {
            foreach (var p in BrowserGuardService.GetProfiles(browser)) Profiles.Add(new BrowserProfileChoice(p));
        }
        int pick = Profiles.Count > 0 ? 0 : -1;
        if (previous is not null)
        {
            int same = Profiles.ToList().FindIndex(p => p.Profile.Key == previous);
            if (same >= 0) pick = same;
        }
        SelectedProfileIndex = pick;
        RefreshProfileDetails();
    }

    /// <summary>Re-reads sizes, extensions and Cookie Guard state for the selected profile.</summary>
    public void RefreshProfileDetails()
    {
        var choice = CurrentProfile;
        Extensions.Clear();
        if (choice is null)
        {
            var b = CurrentBrowser?.Browser;
            ProfileInfoText = b is null
                ? "No browser selected."
                : b.UserDataRoot is null || !Directory.Exists(b.UserDataRoot)
                    ? $"{b.Name}: no local profile folder was found (open {b.Name} once, or it may be a portable install)."
                    : $"{b.Name}: no profiles found under {b.UserDataRoot}.";
            CookiesSizeText = "Cookies: —";
            HistorySizeText = "History: —";
            CacheSizeText = "Caches: —";
            SiteDataSizeText = "Site data: —";
            ExtensionsSummary = "No profile selected.";
            GuardStatusText = "";
            LastActionPath = "";
            return;
        }

        var p = choice.Profile;
        ProfileInfoText = $"{p.BrowserName} · {p.ProfileName}   —   {p.ProfilePath}";
        long cookies = BrowserGuardService.FileSizeOrZero(p.CookiesPath);
        long history = BrowserGuardService.FileSizeOrZero(p.HistoryPath);
        CookiesSizeText = File.Exists(p.CookiesPath) ? $"Cookies file: {FormatBytes(cookies)}" : "Cookies file: not found yet";
        HistorySizeText = File.Exists(p.HistoryPath) ? $"History file: {FormatBytes(history)}" : "History file: not found yet";
        // Cache / site-data sizes walk potentially huge folders: measure them off the UI thread so startup stays instant.
        CacheSizeText = "Browser caches: measuring…";
        SiteDataSizeText = "Site data: measuring…";
        _ = MeasureBigFoldersAsync(p);

        foreach (var e in BrowserGuardService.GetExtensions(p)) Extensions.Add(e);
        ExtensionsSummary = Extensions.Count == 0
            ? "No extensions installed in this profile."
            : $"{Extensions.Count} extension(s) installed in this profile — review them below; one broken extension can cause slow loads or weird pages.";

        string? latest = BrowserGuardService.FindLatestBackup(p);
        CookieDiffText = BrowserGuardService.CookieDiff(p);
        GuardStatusText = CookieGuardEnabled
            ? (latest is null
                ? $"Cookie Guard armed: cookies are backed up automatically before every wipe."
                : $"Cookie Guard armed · latest backup: {Path.GetFileName(latest)}")
            : "Cookie Guard is OFF: clearing cookies will not create a backup.";
    }

    private static string FormatBytes(long bytes) => bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:F1} MB" : $"{bytes / 1024.0:F1} KB";

    /// <summary>Measures cache and site-data folder sizes on a worker thread and publishes them if the same profile is still selected.</summary>
    private async Task MeasureBigFoldersAsync(BrowserProfileInfo profile)
    {
        try
        {
            var (cache, site) = await Task.Run(() => (BrowserGuardService.GetCacheBytes(profile), BrowserGuardService.GetSiteDataBytes(profile)));
            void Publish()
            {
                if (CurrentProfile?.Profile.Key != profile.Key) return;
                CacheSizeText = $"Browser caches: {FormatBytes(cache)}";
                SiteDataSizeText = $"Site data: {FormatBytes(site)}";
            }
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Publish();
            else Avalonia.Threading.Dispatcher.UIThread.Post(Publish);
        }
        catch { }
    }

    // ── Launcher commands ─────────────────────────────────────────────────────

    [RelayCommand]
    public void RefreshBrowserData() => RefreshBrowsers(CurrentBrowser?.Browser.ExePath);

    [RelayCommand]
    private void OpenUrl()
    {
        string? url = BrowserGuardService.NormalizeUrl(UrlInput);
        if (url is null)
        {
            StatusMessage = "Type an address (for example example.com) or search words first.";
            return;
        }
        Launch(url);
    }

    [RelayCommand]
    private void OpenHome() => Launch(BrowserGuardService.NormalizeUrl(HomeUrl) ?? HomeUrl);

    [RelayCommand]
    private void OpenInDefaultBrowser()
    {
        string? url = BrowserGuardService.NormalizeUrl(string.IsNullOrWhiteSpace(UrlInput) ? HomeUrl : UrlInput);
        if (url is null) { StatusMessage = "Nothing to open — type an address first."; return; }
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            RecordHistory(url);
            StatusMessage = $"Opened {url} in the Windows default browser.";
        }
        catch (Exception ex) { StatusMessage = "Could not open the default browser: " + ex.Message; }
    }

    [RelayCommand]
    private void OpenDefaultAppsSettings()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true }); }
        catch (Exception ex) { StatusMessage = "Could not open Windows default apps: " + ex.Message; }
    }

    private void Launch(string url)
    {
        var browser = CurrentBrowser?.Browser;
        try
        {
            if (browser is not null && File.Exists(browser.ExePath))
                BrowserGuardService.OpenWith(browser.ExePath, url);
            else
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            RecordHistory(url);
            StatusMessage = $"Opened {url} in {(browser?.Name ?? "the default browser")}.";
        }
        catch (Exception ex) { StatusMessage = $"Could not launch {(browser?.Name ?? "browser")}: {ex.Message}"; }
    }

    private void RecordHistory(string url)
    {
        if (LocalHistory.Count > 0 && LocalHistory[0] == url) return;
        LocalHistory.Insert(0, url);
        while (LocalHistory.Count > 30) LocalHistory.RemoveAt(LocalHistory.Count - 1);
        Save();
    }

    [RelayCommand]
    private void AddQuickLink()
    {
        string? url = BrowserGuardService.NormalizeUrl(string.IsNullOrWhiteSpace(UrlInput) ? HomeUrl : UrlInput);
        if (url is null) { StatusMessage = "Type an address in the URL bar, then press + Quick link."; return; }
        if (!QuickLinks.Contains(url, StringComparer.OrdinalIgnoreCase))
        {
            QuickLinks.Add(url);
            Save();
            StatusMessage = $"Saved quick link: {url}";
        }
        else StatusMessage = "That quick link is already pinned.";
    }

    [RelayCommand]
    private void RemoveQuickLink(string? url)
    {
        if (url is null) return;
        if (QuickLinks.Remove(url)) { Save(); StatusMessage = $"Removed quick link: {url}"; }
    }

    [RelayCommand]
    private void OpenQuickLink(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        UrlInput = url;
        Launch(url);
    }

    [RelayCommand]
    private async Task CopyLocalHistory()
    {
        if (LocalHistory.Count == 0) { StatusMessage = "No FANZi browser history to copy yet."; return; }
        if (CopyToClipboard is null) { StatusMessage = "Clipboard is not available right now."; return; }
        await CopyToClipboard(string.Join(Environment.NewLine, LocalHistory));
        StatusMessage = $"Copied {LocalHistory.Count} FANZi-opened URL(s) to the clipboard.";
    }


    /// <summary>v15: refreshes the cookie diff (live cookie store vs latest Cookie Guard backup).</summary>
    [RelayCommand]
    private void RefreshCookieDiff()
    {
        if (CurrentProfile is null) { StatusMessage = "Select a browser profile first."; return; }
        CookieDiffText = BrowserGuardService.CookieDiff(CurrentProfile.Profile);
        StatusMessage = CookieDiffText;
    }

    /// <summary>v15: restores the last FANZi browser session — reopens the most recent pages opened from this tab.</summary>
    [RelayCommand]
    private void RestoreSession()
    {
        if (LocalHistory.Count == 0) { StatusMessage = "No previous session to restore — open a page first."; return; }
        int opened = 0;
        foreach (var url in LocalHistory.Take(5).Reverse())
        {
            var browser = CurrentBrowser?.Browser;
            if (browser is not null && File.Exists(browser.ExePath)) BrowserGuardService.OpenWith(browser.ExePath, url);
            else try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
            opened++;
        }
        StatusMessage = $"Restored session: reopened {opened} page(s).";
    }
    [RelayCommand]
    private void ClearLocalHistory()
    {
        LocalHistory.Clear();
        Save();
        StatusMessage = "Cleared FANZi's local browser history (the browser's own history is unaffected).";
    }

    // ── Profile folder commands ───────────────────────────────────────────────

    [RelayCommand]
    private void OpenProfileFolder()
    {
        if (CurrentProfile is null) { StatusMessage = "Select a profile first."; return; }
        BrowserGuardService.OpenFolder(CurrentProfile.Profile.ProfilePath);
    }

    [RelayCommand]
    private void OpenExtensionsFolder()
    {
        if (CurrentProfile is null) { StatusMessage = "Select a profile first."; return; }
        string dir = CurrentProfile.Profile.IsFirefox
            ? Path.Combine(CurrentProfile.Profile.ProfilePath, "extensions")
            : Path.Combine(CurrentProfile.Profile.ProfilePath, "Extensions");
        BrowserGuardService.OpenFolder(dir);
    }

    // ── Cookies / history / caches / site data ────────────────────────────────

    [RelayCommand]
    private void ExportCookies()
    {
        if (CurrentProfile is null) { StatusMessage = "Select a browser profile first."; return; }
        var r = BrowserGuardService.ExportCookies(CurrentProfile.Profile);
        if (r.Ok) LastActionPath = r.BackupPath ?? "";
        StatusMessage = r.Message;
        RefreshProfileDetails();
    }

    [RelayCommand]
    private async Task CopyCookiesExport()
    {
        if (CurrentProfile is null) { StatusMessage = "Select a browser profile first."; return; }
        var r = BrowserGuardService.ExportCookies(CurrentProfile.Profile);
        StatusMessage = r.Message;
        if (r.Ok && r.BackupPath is not null)
        {
            LastActionPath = r.BackupPath;
            if (CopyToClipboard is not null)
            {
                await CopyToClipboard(r.BackupPath);
                StatusMessage = "Cookies exported and the export folder path is on your clipboard: " + r.BackupPath;
            }
        }
        RefreshProfileDetails();
    }

    [RelayCommand]
    private void ClearCookies()
    {
        if (CurrentProfile is null) { StatusMessage = "Select a browser profile first."; return; }
        var r = BrowserGuardService.ClearCookies(CurrentProfile.Profile, CookieGuardEnabled);
        if (r.BackupPath is not null) LastActionPath = r.BackupPath;
        StatusMessage = r.Message;
        RefreshProfileDetails();
    }

    [RelayCommand]
    private void RestoreCookies()
    {
        if (CurrentProfile is null) { StatusMessage = "Select a browser profile first."; return; }
        var r = BrowserGuardService.RestoreLatestCookies(CurrentProfile.Profile);
        StatusMessage = r.Message;
        RefreshProfileDetails();
    }

    [RelayCommand]
    private void ClearHistory()
    {
        if (CurrentProfile is null) { StatusMessage = "Select a browser profile first."; return; }
        StatusMessage = BrowserGuardService.ClearHistory(CurrentProfile.Profile).Message;
        RefreshProfileDetails();
    }

    [RelayCommand]
    private void ClearCaches()
    {
        if (CurrentProfile is null) { StatusMessage = "Select a browser profile first."; return; }
        StatusMessage = BrowserGuardService.ClearCaches(CurrentProfile.Profile).Message;
        RefreshProfileDetails();
    }

    [RelayCommand]
    private void WipeSiteData()
    {
        if (CurrentProfile is null) { StatusMessage = "Select a browser profile first."; return; }
        StatusMessage = BrowserGuardService.WipeSiteData(CurrentProfile.Profile).Message;
        RefreshProfileDetails();
    }

    [RelayCommand]
    private void WipeEverything()
    {
        if (CurrentProfile is null) { StatusMessage = "Select a browser profile first."; return; }
        var r = BrowserGuardService.WipeEverything(CurrentProfile.Profile, CookieGuardEnabled);
        if (r.BackupPath is not null) LastActionPath = r.BackupPath;
        StatusMessage = r.Message + (r.Ok ? " Sign in again where needed." : "");
        RefreshProfileDetails();
    }

    [RelayCommand]
    private async Task CopyLastPath()
    {
        if (string.IsNullOrWhiteSpace(LastActionPath)) { StatusMessage = "No export or Cookie Guard backup path yet."; return; }
        if (CopyToClipboard is null) { StatusMessage = "Clipboard is not available right now."; return; }
        await CopyToClipboard(LastActionPath);
        StatusMessage = "Copied path to clipboard: " + LastActionPath;
    }

    [RelayCommand]
    private void OpenLastPath()
    {
        if (string.IsNullOrWhiteSpace(LastActionPath)) { StatusMessage = "No export or Cookie Guard backup yet."; return; }
        BrowserGuardService.OpenFolder(LastActionPath);
    }

    // ── Ad blocker & filters ──────────────────────────────────────────────────

    partial void OnAdBlockEnabledChanged(bool value)
    {
        if (_applyingSettings) return;
        Save();
        ApplyAdBlockCore();
    }

    [RelayCommand]
    private void ApplyAdBlock() => ApplyAdBlockCore();

    private void ApplyAdBlockCore()
    {
        var r = BrowserGuardService.ApplyHostsBlock(AdBlockEnabled, BlockedDomains);
        AdBlockStatusText = r.Message;
        StatusMessage = r.Message;
    }

    [RelayCommand]
    private void AddBlockedDomain()
    {
        string? domain = BrowserGuardService.NormalizeDomain(NewBlockedDomain);
        if (domain is null)
        {
            StatusMessage = "Enter a valid domain to block, for example ads.example.com.";
            return;
        }
        if (BlockedDomains.Contains(domain, StringComparer.OrdinalIgnoreCase))
        {
            StatusMessage = $"{domain} is already in the block list.";
            return;
        }
        BlockedDomains.Add(domain);
        NewBlockedDomain = "";
        Save();
        StatusMessage = $"Added {domain} to the block list.{(AdBlockEnabled ? " Re-applying hosts filter…" : " Turn the ad blocker on to apply it.")}";
        if (AdBlockEnabled) ApplyAdBlockCore();
    }

    [RelayCommand]
    private void RemoveBlockedDomain(string? domain)
    {
        if (domain is null) return;
        if (BlockedDomains.Remove(domain))
        {
            Save();
            StatusMessage = $"Removed {domain} from the block list.";
            if (AdBlockEnabled) ApplyAdBlockCore();
        }
    }

    [RelayCommand]
    private void ResetDefaultFilters()
    {
        BlockedDomains.Clear();
        Save();
        StatusMessage = "Custom filter domains cleared — the built-in ad & tracker list stays active.";
        if (AdBlockEnabled) ApplyAdBlockCore();
    }

    // ── DNS / network repair ──────────────────────────────────────────────────

    [RelayCommand]
    private void ApplyDns()
    {
        int idx = Math.Clamp(SelectedDnsIndex, 0, BrowserGuardService.DnsPresets.Length - 1);
        var preset = BrowserGuardService.DnsPresets[idx];
        var r = BrowserGuardService.SetDns(preset.Label, preset.Primary, preset.Secondary);
        NetworkStatusText = r.Message;
        StatusMessage = r.Message;
    }

    [RelayCommand]
    private void FlushDns()
    {
        var r = BrowserGuardService.FlushDns();
        NetworkStatusText = r.Message;
        StatusMessage = r.Message;
    }

    [RelayCommand]
    private void RenewIp()
    {
        var r = BrowserGuardService.RenewIp();
        NetworkStatusText = r.Message;
        StatusMessage = r.Message;
    }

    [RelayCommand]
    private void ResetNetworkStack()
    {
        var r = BrowserGuardService.ResetNetworkStack();
        NetworkStatusText = r.Message;
        StatusMessage = r.Message;
    }
}

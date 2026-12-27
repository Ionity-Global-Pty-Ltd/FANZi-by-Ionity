using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;

namespace Fanzi.FanControl.ViewModels;

public sealed partial class PowerMonitorViewModel : ViewModelBase, IDisposable
{
    private readonly PowerMonitorService _service = new();
    private readonly SystemControlHubService _sysHub = new();
    private readonly System.Timers.Timer _timer;
    private readonly CancellationTokenSource _cts = new();

    public ObservableCollection<ComponentPower> Components { get; } = new();
    public ObservableCollection<DriveInfoStats> Drives { get; } = new();
    public ObservableCollection<StayAwakeBlockerEntry> StayAwakeBlockers { get; } = new();

    [ObservableProperty] private string _totalSystemWatts = "—";
    [ObservableProperty] private string _totalComponentWatts = "—";
    [ObservableProperty] private string _lastUpdated = "";

    // v15.0.2: numeric power + energy accumulated today, for the dashboard Power / Daily bars.
    [ObservableProperty] private double _estimatedSystemWattsValue;
    [ObservableProperty] private double _todayEnergyKwh;
    [ObservableProperty] private string _todayEnergyText = "0.000 kWh";
    [ObservableProperty] private string _todayEnergyDetail = "Waiting for the first power sample…";
    [ObservableProperty] private double _todayEnergyBarPercent;
    private DateTime _energyDay = DateTime.MinValue;
    private DateTime _lastPowerSampleAt = DateTime.MinValue;
    private double _todayWattSeconds;
    private DateTime _sessionPowerStart = DateTime.MinValue;

    /// <summary>Bar scale for the dashboard "energy today" gauge (kWh).</summary>
    public const double DailyEnergyBarTargetKwh = 3.0;

    // ── 4.8 Power Saving, Hibernation & Eco Controls ──────────────────────────
    [ObservableProperty] private string _hibernationStatus = "Checking hiberfil.sys...";
    [ObservableProperty] private bool _isHibernationEnabled;
    [ObservableProperty] private int _cpuMaxPowerPercent = 100;
    [ObservableProperty] private int _displayTimeoutMin = 10;
    [ObservableProperty] private int _sleepTimeoutMin = 30;
    [ObservableProperty] private int _hibernateTimeoutMin = 0;
    [ObservableProperty] private int _displayDcTimeoutMin = 5;
    [ObservableProperty] private int _sleepDcTimeoutMin = 15;
    [ObservableProperty] private int _hibernateDcTimeoutMin = 30;
    [ObservableProperty] private bool _fanziStayAwakeActive;
    [ObservableProperty] private int _scheduledSleepMinutes = 30;
    [ObservableProperty] private string _overrideProcessName = "";
    [ObservableProperty] private string _stayAwakeStatus = "Click 'Detect Stay-Awake Processes' to find apps or drivers preventing Sleep/Hibernate.";
    [ObservableProperty] private string _ecoStatus = "Pick a Power Saving mode, manage Hibernation, or tune sleep timers.";

    // Sleek Obsidian Studio Glass feedback popup
    [ObservableProperty] private bool _showPowerPopup;
    [ObservableProperty] private string _powerPopupTitle = "";
    [ObservableProperty] private string _powerPopupBadge = "";
    [ObservableProperty] private string _powerPopupDetail = "";
    private CancellationTokenSource? _popupCts;

    public IRelayCommand RefreshNowCommand { get; }
    public IRelayCommand OpenDeviceManagerCommand { get; }
    public IRelayCommand OpenDiskManagementCommand { get; }
    public IRelayCommand OpenPowerOptionsCommand { get; }
    public IRelayCommand<string> ApplyPowerPresetCommand { get; }
    public IRelayCommand ApplyCpuCapCommand { get; }
    public IRelayCommand EnableHibernationCommand { get; }
    public IRelayCommand EnableReducedHibernationCommand { get; }
    public IRelayCommand DisableHibernationCommand { get; }
    public IRelayCommand ApplyTimersCommand { get; }
    public IRelayCommand KeepAwakeTimersCommand { get; }
    public IRelayCommand DisableWakeTimersCommand { get; }
    public IRelayCommand EnableWakeTimersCommand { get; }
    public IRelayCommand SleepNowCommand { get; }
    public IRelayCommand HibernateNowCommand { get; }
    public IRelayCommand DisplayOffNowCommand { get; }
    public IRelayCommand LockPcNowCommand { get; }
    public IRelayCommand DismissPowerPopupCommand { get; }

    public PowerMonitorViewModel()
    {
        RefreshNowCommand = new RelayCommand(() => { _ = RefreshAsync(); RefreshHibernationState(); });
        OpenDeviceManagerCommand = new RelayCommand(PowerMonitorService.OpenDeviceManager);
        OpenDiskManagementCommand = new RelayCommand(PowerMonitorService.OpenDiskManagement);
        OpenPowerOptionsCommand = new RelayCommand(PowerMonitorService.OpenPowerOptions);

        ApplyPowerPresetCommand = new RelayCommand<string>(ApplyPowerPreset);
        ApplyCpuCapCommand = new RelayCommand(ApplyCpuCap);
        EnableHibernationCommand = new RelayCommand(() => ToggleHibernation(true, false));
        EnableReducedHibernationCommand = new RelayCommand(() => ToggleHibernation(true, true));
        DisableHibernationCommand = new RelayCommand(() => ToggleHibernation(false, false));
        ApplyTimersCommand = new RelayCommand(ApplyTimers);
        KeepAwakeTimersCommand = new RelayCommand(KeepAwakeTimers);
        DisableWakeTimersCommand = new RelayCommand(() => SetWakeTimers(false));
        EnableWakeTimersCommand = new RelayCommand(() => SetWakeTimers(true));
        SleepNowCommand = new RelayCommand(() => { ShowPopup("Entering Sleep", "S3 / Modern", "Putting PC to sleep..."); PowerMonitorService.SleepNow(); });
        HibernateNowCommand = new RelayCommand(() => { ShowPopup("Hibernating PC", "S4 Disk", "Saving RAM to disk and powering down..."); PowerMonitorService.HibernateNow(); });
        DisplayOffNowCommand = new RelayCommand(() => PowerMonitorService.TurnOffDisplayNow());
        LockPcNowCommand = new RelayCommand(() => PowerMonitorService.LockPcNow());
        DismissPowerPopupCommand = new RelayCommand(() => { _popupCts?.Cancel(); ShowPowerPopup = false; });

        RefreshHibernationState();

        // v4: one heartbeat with the dashboard (LiveSyncHub); the timer is only a fallback.
        _liveSync = LiveSyncHub.Shared.Register("Power", CollectAsync, LiveSyncHub.PanelInterval);
        _timer = new System.Timers.Timer(5000) { AutoReset = true };
        _timer.Elapsed += (_, _) => { if (!LiveSyncHub.Shared.IsDriven) _ = RefreshAsync(); };
        _timer.Start();
        _ = RefreshAsync();
    }

    private readonly IDisposable _liveSync;

    private void RefreshHibernationState()
    {
        var (enabled, gb) = PowerMonitorService.GetHibernationState();
        IsHibernationEnabled = enabled;
        HibernationStatus = enabled
            ? $"Hibernation ON · hiberfil.sys uses {gb:F1} GB on C:"
            : "Hibernation OFF · 0 GB used on C:";
    }

    /// <summary>
    /// v15.4.3: the free 50-100 % "CPU Max Power Cap" slider was removed (it could raise the CPU to 100 % = overclocking
    /// territory). A cap preset dropdown replaces it: index 0 = no cap (Windows stock default), then 50-90 % caps only.
    /// </summary>
    public IReadOnlyList<string> CpuCapPresetLabels { get; } = new[]
    {
        "No cap - Windows default (stock)",
        "Max cool - cap CPU at 50%",
        "Eco - cap CPU at 60%",
        "Quiet - cap CPU at 70%",
        "Balanced - cap CPU at 80%",
        "Performance - cap CPU at 90%",
    };
    public IReadOnlyList<int> CpuCapPresetPercents { get; } = new[] { 0, 50, 60, 70, 80, 90 };

    [ObservableProperty] private int _selectedCpuCapPresetIndex;

    partial void OnSelectedCpuCapPresetIndexChanged(int value)
    {
        if (_suppressCapPreset) return;
        if (value < 0 || value >= CpuCapPresetPercents.Count) return;
        int pct = CpuCapPresetPercents[value];
        if (pct == 0)
        {
            // "No cap" = Windows stock default (100 % maximum processor state). Never above stock.
            bool ok = PowerMonitorService.ClearCpuCap();
            CpuMaxPowerPercent = 100;
            EcoStatus = ok ? "CPU cap removed - back to the Windows stock maximum." : "Could not remove the CPU cap (Administrator required).";
        }
        else
        {
            int safe = PowerMonitorService.ClampCpuCap(pct);
            bool ok = PowerMonitorService.SetCpuMaxPercent(safe);
            CpuMaxPowerPercent = safe;
            EcoStatus = ok
                ? $"CPU capped at {safe}% (PROCTHROTTLEMAX) - lowers heat and watts immediately."
                : "Could not apply the CPU cap (Administrator required).";
        }
        ShowPopup("CPU Cap", pct == 0 ? "No cap" : $"{pct}% max", EcoStatus);
    }

    private void ApplyCpuCap() => OnSelectedCpuCapPresetIndexChanged(SelectedCpuCapPresetIndex);

    private void ApplyPowerPreset(string? preset)
    {
        if (string.IsNullOrWhiteSpace(preset)) return;
        bool ok = PowerMonitorService.ApplyPowerPreset(preset);
        if (preset == "UltraEco")
        {
            DisplayTimeoutMin = 5; SleepTimeoutMin = 15; HibernateTimeoutMin = 45;
            SetCapPresetSilently(70);
        }
        else if (preset is "Balanced" or "HighPerf" or "Ultimate")
        {
            // Presets clear FANZi's cap back to the stock default - never an overclock.
            SetCapPresetSilently(0);
        }

        string label = preset switch
        {
            "UltraEco" => "Ultra Eco Saver (70% CPU cap)",
            "Balanced" => "Balanced Eco (stock CPU)",
            "HighPerf" => "High Performance",
            "Ultimate" => "Ultimate Performance",
            _ => preset,
        };
        EcoStatus = ok ? $"Power profile active: {label}" : $"Could not switch to {label} (some OEM systems lock schemes).";
        ShowPopup("Power Mode", ok ? label : "Locked", EcoStatus);
    }

    private bool _suppressCapPreset;
    private void SetCapPresetSilently(int percent)
    {
        int idx = 0;
        for (int i = 0; i < CpuCapPresetPercents.Count; i++) if (CpuCapPresetPercents[i] == percent) { idx = i; break; }
        _suppressCapPreset = true;
        try { CpuMaxPowerPercent = percent == 0 ? 100 : percent; SelectedCpuCapPresetIndex = idx; }
        finally { _suppressCapPreset = false; }
    }

    private void ToggleHibernation(bool enable, bool reduced)
    {
        var (ok, reclaimed, msg) = PowerMonitorService.SetHibernation(enable, reduced);
        EcoStatus = msg;
        RefreshHibernationState();
        string badge = !ok ? "Admin Needed"
            : enable ? (reduced ? "Reduced ON" : "Full ON")
            : reclaimed > 0 ? $"+{reclaimed:F1} GB freed" : "OFF";
        ShowPopup("Hibernation", badge, msg);
    }

    private void ApplyTimers()
    {
        bool okAc = PowerMonitorService.SetSleepTimersAc(DisplayTimeoutMin, SleepTimeoutMin, HibernateTimeoutMin);
        var hubRes = _sysHub.SetPowerTimers(
            DisplayTimeoutMin, SleepTimeoutMin, HibernateTimeoutMin,
            DisplayDcTimeoutMin, SleepDcTimeoutMin, HibernateDcTimeoutMin);
        bool ok = okAc || hubRes.Ok;
        EcoStatus = ok
            ? $"Timers updated — AC: {DisplayTimeoutMin}/{SleepTimeoutMin}/{HibernateTimeoutMin}m · Battery (DC): {DisplayDcTimeoutMin}/{SleepDcTimeoutMin}/{HibernateDcTimeoutMin}m (0 = Never)."
            : "Could not update sleep timers.";
        ShowPopup("AC + DC Timers", ok ? "Applied" : "Error", EcoStatus);
    }

    private void KeepAwakeTimers()
    {
        DisplayTimeoutMin = 0;
        SleepTimeoutMin = 0;
        HibernateTimeoutMin = 0;
        DisplayDcTimeoutMin = 0;
        SleepDcTimeoutMin = 0;
        HibernateDcTimeoutMin = 0;
        _ = _sysHub.DisableAllSleepAndHibernateTimers();
        ApplyTimers();
    }

    private void SetWakeTimers(bool enable)
    {
        bool ok = PowerMonitorService.SetWakeTimers(enable);
        EcoStatus = ok
            ? (enable ? "Wake timers ENABLED." : "Wake timers DISABLED (stops Windows Update from waking PC overnight).")
            : "Could not change wake timer setting.";
        ShowPopup("Wake Timers", enable ? "Enabled" : "Blocked", EcoStatus);
    }

    private void ShowPopup(string title, string badge, string detail)
    {
        _popupCts?.Cancel();
        _popupCts?.Dispose();
        var cts = new CancellationTokenSource();
        _popupCts = cts;

        PowerPopupTitle = title;
        PowerPopupBadge = badge;
        PowerPopupDetail = detail;
        ShowPowerPopup = true;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(4.5), cts.Token);
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (!cts.IsCancellationRequested) ShowPowerPopup = false;
                });
            }
            catch (OperationCanceledException) { }
        });
    }

    private async Task<Action?> CollectAsync(CancellationToken token)
    {
        var snap = await _service.GetSnapshotAsync(token).ConfigureAwait(false);
        return () => Apply(snap);
    }

    private async Task RefreshAsync()
    {
        try
        {
            var snap = await _service.GetSnapshotAsync(_cts.Token);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => Apply(snap));
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { AppLog.Warn("Power refresh failed", ex); }
    }

    /// <summary>Applies one sample in place (UI thread) - rows are diffed, never cleared.</summary>
    private void Apply(PowerSnapshot snap)
    {
        CollectionSync.Sync(Components, snap.Components, c => c.Category + "|" + c.Name);
        CollectionSync.Sync(Drives, snap.Drives, d => d.Letter);

        TotalComponentWatts = $"{snap.TotalComponentWatts:F1} W";
        TotalSystemWatts = $"{snap.EstimatedSystemWatts:F1} W (estimated)";
        LastUpdated = $"Live · {DateTime.Now:HH:mm:ss}";

        EstimatedSystemWattsValue = Math.Max(0, snap.EstimatedSystemWatts);
        var now = DateTime.Now;
        if (_energyDay != now.Date)
        {
            _energyDay = now.Date;
            _todayWattSeconds = 0;
            _lastPowerSampleAt = DateTime.MinValue;
            _sessionPowerStart = now;
        }
        if (_lastPowerSampleAt != DateTime.MinValue)
        {
            // Integrate only plausible poll gaps (ignore sleep / hibernate jumps).
            double hours = (now - _lastPowerSampleAt).TotalHours;
            if (hours > 0 && hours <= 0.02) _todayWattSeconds += EstimatedSystemWattsValue * hours;
        }
        if (_sessionPowerStart == DateTime.MinValue) _sessionPowerStart = now;
        _lastPowerSampleAt = now;
        TodayEnergyKwh = _todayWattSeconds / 3600.0;
        TodayEnergyText = $"{TodayEnergyKwh:F3} kWh";
        TodayEnergyBarPercent = Math.Clamp(TodayEnergyKwh / DailyEnergyBarTargetKwh * 100.0, 0, 100);
        // v15.4.1: average watts = watt-seconds / elapsed seconds (was Wh/hours, which read 0 W for tiny sessions).
        double elapsedSeconds = Math.Max(1.0, (now - _sessionPowerStart).TotalSeconds);
        double avgWatts = _todayWattSeconds > 0 ? _todayWattSeconds / elapsedSeconds : EstimatedSystemWattsValue;
        TodayEnergyDetail = $"Tracked since {_sessionPowerStart:HH:mm} · avg {avgWatts:F0} W";
    }

    /// <summary>
    /// v15.4.1: integrates today's energy from the dashboard poll too (not only while the Power tab is open) so the
    /// ENERGY TODAY tile never shows "avg 0 W" after a restart. Uses the same day-reset + plausible-gap rules as Apply().
    /// </summary>
    public void AccumulateEnergy(double watts, DateTime now)
    {
        if (double.IsNaN(watts) || watts <= 0) return;
        if (_energyDay != now.Date)
        {
            _energyDay = now.Date;
            _todayWattSeconds = 0;
            _lastPowerSampleAt = DateTime.MinValue;
            _sessionPowerStart = now;
        }
        if (_sessionPowerStart == DateTime.MinValue) _sessionPowerStart = now;
        if (_lastPowerSampleAt == DateTime.MinValue)
        {
            _lastPowerSampleAt = now;
        }
        else
        {
            double seconds = (now - _lastPowerSampleAt).TotalSeconds;
            if (seconds > 0 && seconds <= 120) _todayWattSeconds += watts * seconds; // ignore sleep/hibernate jumps
            _lastPowerSampleAt = now;
        }
        TodayEnergyKwh = _todayWattSeconds / 3600.0;
        TodayEnergyText = $"{TodayEnergyKwh:F3} kWh";
        TodayEnergyBarPercent = Math.Clamp(TodayEnergyKwh / DailyEnergyBarTargetKwh * 100.0, 0, 100);
        double elapsedSeconds = Math.Max(1.0, (now - _sessionPowerStart).TotalSeconds);
        double avgWatts = _todayWattSeconds / elapsedSeconds; // W (watt-seconds / seconds)
        TodayEnergyDetail = $"Tracked since {_sessionPowerStart:HH:mm} · avg {avgWatts:F0} W";
    }

    [RelayCommand]
    private void ToggleFanziStayAwake()
    {
        FanziStayAwakeActive = !FanziStayAwakeActive;
        var r = _sysHub.SetFanziStayAwake(FanziStayAwakeActive, FanziStayAwakeActive);
        StayAwakeStatus = r.Message;
        ShowPopup("Stay-Awake Lock", FanziStayAwakeActive ? "ACTIVE" : "OFF", r.Message);
    }

    [RelayCommand]
    private void ScheduleSleepCountdown(string? mode)
    {
        var r = _sysHub.SchedulePowerAction(mode ?? "Sleep", ScheduledSleepMinutes);
        StayAwakeStatus = r.Message;
        ShowPopup("Countdown Timer", $"{ScheduledSleepMinutes}m", r.Message);
    }

    [RelayCommand]
    private void CancelSleepCountdown()
    {
        StayAwakeStatus = _sysHub.CancelScheduledPowerAction().Message;
    }

    [RelayCommand]
    private async Task DetectStayAwakeProcessesAsync()
    {
        StayAwakeStatus = "Scanning powercfg /requests & active stay-awake processes...";
        var found = await _sysHub.DetectStayAwakeProcessesAsync();
        StayAwakeBlockers.Clear();
        foreach (var b in found) StayAwakeBlockers.Add(b);
        StayAwakeStatus = $"Detected {found.Count} stay-awake entry(s) at {DateTime.Now:HH:mm:ss}.";
    }

    [RelayCommand]
    private void AddStayAwakeOverride()
    {
        var r = _sysHub.AddPowerRequestOverride(OverrideProcessName);
        StayAwakeStatus = r.Message;
        ShowPopup("Power Override", r.Ok ? "Applied" : "Info", r.Message);
    }

    public void Dispose()
    {
        _popupCts?.Cancel();
        _popupCts?.Dispose();
        _liveSync.Dispose();
        _timer.Stop();
        _timer.Dispose();
        _cts.Cancel();
        _cts.Dispose();
        _sysHub.Dispose();
        _service.Dispose();
    }
}

using Fanzi.FanControl.Models;
using LibreHardwareMonitor.Hardware;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace Fanzi.FanControl.Services;

/// <summary>The parts of a sensor used to pair fan readings with their control channel.</summary>
internal readonly record struct SensorMatchKey(string HardwareId, int Index, string Name);

public sealed class HardwareMonitorService : IHardwareMonitorService
{
    private readonly object _syncRoot = new();
    private Computer? _computer;
    private readonly Dictionary<string, IControl> _controlMap = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;
    private volatile bool _biosFanControl;
    private volatile bool _pumpProtection = true;
    private double _pumpMaxPercent = PumpProtection.DefaultMaxPercent;
    private readonly PumpSignatureTracker _pumpSignature = new();
    private IReadOnlyDictionary<string, CoolingRole> _channelRoles = new Dictionary<string, CoolingRole>(StringComparer.OrdinalIgnoreCase);
    /// <summary>Channel ids currently classified as pumps (rebuilt every snapshot); duty writes are clamped or refused.</summary>
    private readonly HashSet<string> _pumpChannels = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pumpLogged = new(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public bool PumpProtectionEnabled
    {
        get => _pumpProtection;
        set
        {
            if (_pumpProtection == value) return;
            _pumpProtection = value;
            AppLog.Info(value
                ? "Fans: pump protection on — pumps stay on their BIOS / firmware speed."
                : $"Fans: pump protection off by the user — fixed pump duty allowed between {PumpProtection.MinPercent:F0}% and {_pumpMaxPercent:F0}%.");
        }
    }

    /// <inheritdoc />
    public double PumpMaxPercent
    {
        get => _pumpMaxPercent;
        set => _pumpMaxPercent = Math.Clamp(value, PumpProtection.MinPercent, 100);
    }

    /// <inheritdoc />
    public void SetChannelRoles(IReadOnlyDictionary<string, CoolingRole> roles)
    {
        _channelRoles = new Dictionary<string, CoolingRole>(roles, StringComparer.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Hand-back uses LibreHardwareMonitor's <see cref="IControl.SetDefault"/>, which restores the header registers the
    /// Super IO chip held when FANZi started — i.e. the mode and curve the BIOS programmed. It is applied on the next
    /// snapshot (≤ 1 poll) and re-applied every poll, so nothing in FANZi (AI Auto-Fan, profiles, curves) can pin a
    /// motherboard header while the option is on.
    /// </remarks>
    public bool BiosFanControl
    {
        get => _biosFanControl;
        set
        {
            if (_biosFanControl == value) return;
            _biosFanControl = value;
            AppLog.Info(value
                ? "Fans: BIOS fan control on — motherboard headers follow the BIOS Smart Fan settings."
                : "Fans: BIOS fan control off — FANZi may drive motherboard headers.");
        }
    }

    // v15.0.1 fan safety: LibreHardwareMonitor's SetDefault restores the PWM command captured at the first software
    // write. On some Nuvoton boards (NCT6799D) that captured value is 0, so handing a header back to "automatic"
    // stopped the fan (seen live: FANZi closing/restarting parked the CPU + VRM fans). FANZi never leaves a fan at
    // 0%: hand-backs are verified and rescued, and process exit keeps a safe software duty instead of SetDefault.
    internal const float SafeFanHoldPercent = 75f;
    internal const float SafePumpHoldPercent = 100f;
    private const float SpinningRpmThreshold = 200f;

    private readonly HashSet<string> _unsafeDefaultChannels = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _unsafeDefaultSync = new();
    private readonly Dictionary<string, ISensor> _rpmSensors = new(StringComparer.OrdinalIgnoreCase);
    // v15.0.4: every controllable fan control (including BIOS-owned headers), for the cooling-cycle burst.
    private readonly Dictionary<string, IControl> _allControls = new(StringComparer.OrdinalIgnoreCase);
    private bool _startupFanSafetyDone;
    private bool _startupSoftwareCleanupDone;

    /// <summary>Motherboard fan headers: Super IO chip, embedded controller, or anything hanging off the board.</summary>
    internal static bool IsBoardHeader(HardwareType type, HardwareType? parentType) =>
        type is HardwareType.SuperIO or HardwareType.Motherboard or HardwareType.EmbeddedController
        || parentType is HardwareType.Motherboard;

    private static bool IsBoardHeader(IHardware? hardware) =>
        hardware is not null && IsBoardHeader(hardware.HardwareType, hardware.Parent?.HardwareType);

    private bool _opened;
    private readonly object _openLock = new();

    /// <summary>
    /// v15.4.2 HARD TERMS GATE: the sensor driver is NOT opened in the constructor any more - FANZi must not touch
    /// hardware before the Terms are accepted. <see cref="EnsureOpen"/> runs on the first snapshot (after the gate).
    /// </summary>
    public HardwareMonitorService()
    {
    }

    /// <summary>Opens the LibreHardwareMonitor driver once (idempotent, thread-safe). Called after the Terms gate.</summary>
    public void EnsureOpen()
    {
        if (_opened || !OperatingSystem.IsWindows()) return;
        lock (_openLock)
        {
            if (_opened) return;
            var computer = new Computer
            {
                IsCpuEnabled = true,
                IsMotherboardEnabled = true,
                IsControllerEnabled = true,
                IsGpuEnabled = true,
                IsMemoryEnabled = false,
                // 4.7: drive temperatures (NVMe / SSD / HDD) for the System monitor. Memory (SPD) stays off: reading DIMM
                // sensors goes over the same SMBus the RAM lighting uses.
                IsStorageEnabled = true,
                IsBatteryEnabled = true,
                IsNetworkEnabled = true,
                IsPsuEnabled = true,
                IsPowerMonitorEnabled = true,
            };

            try
            {
                computer.Open();
                _computer = computer;
                _opened = true;
                AppLog.Info("Hardware monitor opened (LibreHardwareMonitor).");
            }
            catch (Exception ex)
            {
                // A broken/blocked ring-0 driver must not take the whole app down.
                InitializationError = $"Hardware monitor failed to start ({ex.GetType().Name}: {ex.Message}). " +
                                      "Run FANZi as Administrator and check that no other tool is blocking the sensor driver.";
                AppLog.Error("Hardware monitor failed to open", ex);
                try { computer.Close(); } catch { }
            }
        }
    }

    /// <summary>Set when LibreHardwareMonitor could not be opened; null when sensors are available.</summary>
    public string? InitializationError { get; private set; }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        lock (_syncRoot)
        {
            _controlMap.Clear();
            _computer?.Close();
        }
    }

    public Task<HardwareSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Sensor polling (hardware.Update) can take hundreds of ms — keep it off the UI thread.
        return Task.Run(() => GetSnapshotCore(cancellationToken), cancellationToken);
    }

    private HardwareSnapshot GetSnapshotCore(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureOpen(); // v15.4.2: lazy driver open after the Terms gate

        if (!OperatingSystem.IsWindows() || _computer is null)
        {
            return new HardwareSnapshot(
                DateTimeOffset.UtcNow,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                Array.Empty<CpuReadingSnapshot>(),
                Array.Empty<GpuReadingSnapshot>(),
                Array.Empty<FanChannelSnapshot>(),
                InitializationError
                    ?? "Hardware access is only enabled on Windows. The UI still runs cross-platform, but fan telemetry requires Windows sensor support.",
                null,
                null,
                null,
                null);
        }

        lock (_syncRoot)
        {
            ThrowIfDisposed();

            List<ISensor> sensors = new();
            string? cpuName = null;
            string? gpuName = null;
            // v15 perf: a full storage Update costs ~0.8 s CPU on this PC (7 drives, 80-200 ms each), which
            // made a 1 s hardware poll eat a whole core and every hidden poll ~1 s. Drives only need fresh
            // temperatures every 15 s; CPU / GPU / board sensors still update on every poll.
            DateTime nowUtc = DateTime.UtcNow;
            bool refreshStorage = nowUtc - _lastStoragePollUtc >= StoragePollInterval;
            bool anyStorage = false;
            foreach (IHardware hardware in _computer.Hardware)
            {
                if (hardware.HardwareType == HardwareType.Storage)
                {
                    anyStorage = true;
                    CollectSensors(hardware, sensors, updateHardware: refreshStorage);
                }
                else
                {
                    CollectSensors(hardware, sensors, updateHardware: true);
                }
                if (hardware.HardwareType == HardwareType.Cpu && cpuName is null)
                {
                    cpuName = hardware.Name;
                }
                else if (hardware.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel && gpuName is null)
                {
                    gpuName = hardware.Name;
                }
            }
            if (anyStorage && refreshStorage) _lastStoragePollUtc = nowUtc;

            List<double> cpuTemperatures = sensors
                .Where(sensor => sensor.SensorType == SensorType.Temperature && IsCpuTemperature(sensor))
                .Select(sensor => (double?)sensor.Value)
                .Where(value => value.HasValue)
                .Select(value => value!.Value)
                .ToList();

            double? cpuPackageTemperature = sensors
                .Where(sensor => sensor.SensorType == SensorType.Temperature && IsCpuTemperature(sensor) && sensor.Name.Contains("package", StringComparison.OrdinalIgnoreCase))
                .Select(sensor => (double?)sensor.Value)
                .FirstOrDefault(value => value.HasValue);

            if (!cpuPackageTemperature.HasValue && cpuTemperatures.Count > 0)
            {
                cpuPackageTemperature = cpuTemperatures.Max();
            }

            double? cpuTotalLoadPercent = SelectCpuMetric(
                sensors,
                SensorType.Load,
                name => name.Contains("total", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("package", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("cpu total", StringComparison.OrdinalIgnoreCase));

            double? cpuAverageClockMhz = AverageCpuMetric(
                sensors,
                SensorType.Clock,
                name => name.Contains("core", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("effective", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("clock", StringComparison.OrdinalIgnoreCase));

            double? cpuPackagePowerWatts = SelectCpuMetric(
                sensors,
                SensorType.Power,
                name => name.Contains("package", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("cpu", StringComparison.OrdinalIgnoreCase));

            double? cpuCoreVoltage = SelectCpuMetric(
                sensors,
                SensorType.Voltage,
                name => name.Contains("vcore", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("core", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("cpu", StringComparison.OrdinalIgnoreCase));

            List<double> gpuTemperatures = sensors
                .Where(sensor => IsGpuMetricSensor(sensor, SensorType.Temperature))
                .Select(sensor => (double?)sensor.Value)
                .Where(value => value.HasValue)
                .Select(value => value!.Value)
                .ToList();

            double? gpuCoreTemperature = SelectGpuMetric(
                sensors,
                SensorType.Temperature,
                name => name.Contains("core", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("gpu", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("edge", StringComparison.OrdinalIgnoreCase));

            if (!gpuCoreTemperature.HasValue && gpuTemperatures.Count > 0)
            {
                gpuCoreTemperature = gpuTemperatures.FirstOrDefault();
            }

            double? gpuHotspotTemperature = SelectGpuMetric(
                sensors,
                SensorType.Temperature,
                name => name.Contains("hotspot", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("junction", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("memory", StringComparison.OrdinalIgnoreCase));

            if (!gpuHotspotTemperature.HasValue && gpuTemperatures.Count > 0)
            {
                gpuHotspotTemperature = gpuTemperatures.Max();
            }

            double? gpuLoadPercent = SelectGpuMetric(
                sensors,
                SensorType.Load,
                name => name.Contains("core", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("gpu", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("total", StringComparison.OrdinalIgnoreCase));

            double? gpuCoreClockMhz = SelectGpuMetric(
                sensors,
                SensorType.Clock,
                name => name.Contains("core", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("graphics", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("gpu", StringComparison.OrdinalIgnoreCase));

            double? gpuPowerWatts = SelectGpuMetric(
                sensors,
                SensorType.Power,
                name => name.Contains("package", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("gpu", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("board", StringComparison.OrdinalIgnoreCase));

            double? gpuMemoryUsedMb = SelectGpuMetric(
                sensors,
                SensorType.SmallData,
                name => (name.Contains("memory", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("vram", StringComparison.OrdinalIgnoreCase))
                    && name.Contains("used", StringComparison.OrdinalIgnoreCase));

            double? gpuMemoryTotalMb = SelectGpuMetric(
                sensors,
                SensorType.SmallData,
                name => (name.Contains("memory", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("vram", StringComparison.OrdinalIgnoreCase))
                    && (name.Contains("total", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("free", StringComparison.OrdinalIgnoreCase) == false));

            if (!_startupFanSafetyDone)
            {
                _startupFanSafetyDone = true;
                GuardStoppedSoftwareChannels(sensors);
            }
            List<FanChannelSnapshot> fanSnapshots = BuildFanSnapshots(sensors);
            if (!_startupSoftwareCleanupDone)
            {
                _startupSoftwareCleanupDone = true;
                HandBackStartupLeftoverSoftwareControls();
            }
            // 4.5: the "CPU cooling" channel shown on the dashboard. A real CPU fan header wins; a pump is shown
            // (read-only) only when there is no CPU fan. The old "fastest-spinning channel" fallback is gone — on
            // liquid-cooled PCs the fastest channel is the pump, and AI Auto-Fan then drove the pump with the fan curve.
            FanChannelSnapshot? cpuFan = SelectCpuCooling(fanSnapshots);

            var coolerNames = _computer.Hardware.Where(h => h.HardwareType == HardwareType.Cooler).Select(h => h.Name)
                .Concat(_computer.Hardware.SelectMany(h => h.SubHardware).Where(h => h.HardwareType == HardwareType.Cooler).Select(h => h.Name))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            CoolingLoopSnapshot? loop = BuildCoolingLoop(sensors, fanSnapshots);
            List<SystemReadingSnapshot> systemReadings = BuildSystemReadings(sensors);

            List<CpuReadingSnapshot> cpuReadings = BuildCpuReadings(sensors);
            List<GpuReadingSnapshot> gpuReadings = BuildGpuReadings(sensors);

            if (cpuFan is not null)
            {
                fanSnapshots = fanSnapshots
                    .OrderByDescending(fan => fan.Id == cpuFan.Id)
                    .ThenBy(fan => fan.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            string statusMessage = fanSnapshots.Count switch
            {
                0 when cpuTemperatures.Count == 0 && !IsRunningAsAdministrator() =>
                    "No sensors detected. The application must run as Administrator so LibreHardwareMonitor can access the ring-0 kernel driver.",
                0 when cpuTemperatures.Count == 0 =>
                    "No CPU temperature or fan sensors were exposed. Try running elevated or confirm that your motherboard is supported by LibreHardwareMonitor.",
                0 => "CPU temperatures are available, but no fan channels were exposed by the motherboard or attached controller.",
                _ when cpuFan is null => "Fan telemetry is live, but a dedicated CPU fan header was not clearly identified. Generic fan channels are still shown below.",
                _ when fanSnapshots.All(fan => !fan.CanControl) => "Fan telemetry is active. Manual fan control is disabled because this hardware did not expose software-controllable channels.",
                _ => "Telemetry is live. Apply sends a manual duty target; Auto restores the device default or BIOS-controlled mode for supported channels."
            };

            return new HardwareSnapshot(
                DateTimeOffset.UtcNow,
                cpuPackageTemperature,
                cpuTemperatures.Count == 0 ? null : cpuTemperatures.Average(),
                cpuTemperatures.Count == 0 ? null : cpuTemperatures.Max(),
                cpuTotalLoadPercent,
                cpuAverageClockMhz,
                cpuPackagePowerWatts,
                cpuCoreVoltage,
                gpuCoreTemperature,
                gpuHotspotTemperature,
                gpuLoadPercent,
                gpuCoreClockMhz,
                gpuPowerWatts,
                cpuFan,
                cpuReadings,
                gpuReadings,
                fanSnapshots,
                statusMessage,
                cpuName,
                gpuName,
                gpuMemoryUsedMb,
                gpuMemoryTotalMb)
            {
                CoolingLoop = loop,
                CoolerNames = coolerNames,
                SystemReadings = systemReadings,
            };
        }
    }

    /// <summary>4.7: coolant temperature, flow and pump speed from a liquid cooler / fan controller (LibreHardwareMonitor "Cooler").</summary>
    private static CoolingLoopSnapshot? BuildCoolingLoop(List<ISensor> sensors, List<FanChannelSnapshot> fans)
    {
        static bool IsCooler(ISensor s) => s.Hardware.HardwareType == HardwareType.Cooler
            || s.Hardware.Parent?.HardwareType == HardwareType.Cooler;

        var coolant = sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature && s.Value.HasValue
            && (IsCooler(s) || s.Hardware.HardwareType is HardwareType.SuperIO or HardwareType.EmbeddedController)
            && CoolingLoopNames.IsCoolantSensor(s.Name));
        var flow = sensors.FirstOrDefault(s => s.SensorType == SensorType.Flow && s.Value.HasValue);
        var pump = fans.FirstOrDefault(f => f.IsPump && f.SpeedRpm.HasValue);

        if (coolant is null && flow is null && pump is null) return null;
        string name = (coolant ?? flow)?.Hardware.Name ?? pump?.Name ?? "";
        return new CoolingLoopSnapshot(name, coolant?.Value, pump?.SpeedRpm, flow?.Value, pump?.CurrentControlPercent);
    }

    /// <summary>4.8: drive, motherboard, cooling, battery and smart PSU sensors (not CPU / GPU, which have their own panels).</summary>
    private static List<SystemReadingSnapshot> BuildSystemReadings(List<ISensor> sensors)
    {
        var list = new List<SystemReadingSnapshot>();
        foreach (var s in sensors)
        {
            if (s.Value is not float v || float.IsNaN(v)) continue;
            var t = s.Hardware.HardwareType;

            if (s.SensorType == SensorType.Temperature && v > 0 && v <= 150)
            {
                string? group = t == HardwareType.Storage ? "Storage"
                    : t is HardwareType.SuperIO or HardwareType.EmbeddedController or HardwareType.Motherboard ? "Motherboard"
                    : t == HardwareType.Cooler ? "Cooling"
                    : t == HardwareType.Psu ? "PSU"
                    : t == HardwareType.Battery ? "Battery"
                    : null;
                if (group is null) continue;
                if (group == "Motherboard" && s.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase)) continue;
                // Disconnected Super I/O thermistors report <= 2 °C or >= 118 °C (e.g. 127 °C open-circuit).
                // Real Gigabyte / ITE / Nuvoton VRM, Socket, System & PCH sensors are named "Temperature #1..#6" (10–115 °C).
                string sensorLabel = s.Name;
                if (group == "Motherboard" && s.Name.StartsWith("Temperature #", StringComparison.OrdinalIgnoreCase))
                {
                    if (v < 8 || v > 115) continue;
                    sensorLabel = CpuMotherboardCoolingService.FormatSuperIoBoardZoneLabel(s.Name);
                }
                list.Add(new SystemReadingSnapshot(group, s.Hardware.Name, sensorLabel, Math.Round(v, 1), "°C"));
            }
            else if (t == HardwareType.Battery && s.SensorType is SensorType.Level or SensorType.Voltage && v >= 0)
            {
                string unit = s.SensorType == SensorType.Level ? "%" : "V";
                list.Add(new SystemReadingSnapshot("Battery", s.Hardware.Name, s.Name, Math.Round(v, 1), unit));
            }
            else if (t == HardwareType.Psu && s.SensorType is SensorType.Power or SensorType.Level && v >= 0)
            {
                string unit = s.SensorType == SensorType.Power ? "W" : "%";
                list.Add(new SystemReadingSnapshot("PSU", s.Hardware.Name, s.Name, Math.Round(v, 1), unit));
            }
        }
        return list.OrderBy(r => r.Group).ThenBy(r => r.Source).ThenBy(r => r.Name).Take(64).ToList();
    }

    public Task<SetFanControlResult> SetFanControlAsync(string channelId, double percent, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureOpen();

        return Task.Run(() =>
        {
            lock (_syncRoot)
            {
                ThrowIfDisposed();

                if (!_controlMap.TryGetValue(channelId, out IControl? control))
                {
                    return new SetFanControlResult(false, _pumpChannels.Contains(channelId)
                        ? PumpProtection.ProtectedMessage
                        : "That fan channel is not currently controllable.");
                }

                // 4.5: a pump is never driven below its safe floor or above the user's cap, whoever asks
                // (manual Apply, AI Auto-Fan, a profile, the bench). Protected pumps are not in the control map at all.
                bool isPump = _pumpChannels.Contains(channelId);
                double requested = isPump ? PumpProtection.Clamp(percent, _pumpMaxPercent) : percent;

                float clamped = (float)Math.Clamp(requested, control.MinSoftwareValue, control.MaxSoftwareValue);
                control.SetSoftware(clamped);
                control.Sensor?.Hardware.Update();

                return new SetFanControlResult(true, isPump
                    ? $"Pump set to {clamped.ToString("F0", CultureInfo.InvariantCulture)}% (kept between {PumpProtection.MinPercent:F0}% and {_pumpMaxPercent:F0}%)."
                    : $"Manual control applied at {clamped.ToString("F0", CultureInfo.InvariantCulture)}%.");
            }
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> TryRecoverAsync()
    {
        return Task.Run(() =>
        {
            lock (_syncRoot)
            {
                if (_disposed || _computer is null) return false;
                // v15.0.2 fan safety: never SetDefault and never lower a fan. Only raise a software-controlled
                // channel that is below the safe floor; BIOS/auto channels are left alone.
                foreach (var (id, control) in _controlMap)
                {
                    try
                    {
                        if (control.ControlMode != ControlMode.Software) continue;
                        float min = SafeHoldDuty(id, control);
                        if (control.SoftwareValue < min - 0.5f) control.SetSoftware(min);
                    }
                    catch { }
                }
                _controlMap.Clear();
                try
                {
                    _computer.Close();
                    _computer.Open();
                    AppLog.Info("Hardware monitor reopened by Self-Doctor.");
                    return true;
                }
                catch (Exception ex)
                {
                    AppLog.Error("Hardware monitor could not be reopened", ex);
                    return false;
                }
            }
        });
    }

    public Task<SetFanControlResult> RestoreAutomaticControlAsync(string channelId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureOpen();

        return Task.Run(() =>
        {
            lock (_syncRoot)
            {
                ThrowIfDisposed();

                if (!_controlMap.TryGetValue(channelId, out IControl? control))
                {
                    return new SetFanControlResult(false, "That fan channel does not expose a default control mode.");
                }

                return HandBackToDefaultSafely(channelId, control, "automatic control");
            }
        }, cancellationToken);
    }

    /// <summary>
    /// v15.0.1: hands one channel to "automatic", but never trusts LibreHardwareMonitor's SetDefault blindly - it
    /// verifies the fan is still spinning ~1.3 s later and immediately re-applies a safe software duty if the
    /// hand-back parked it (Nuvoton NCT6799D). Failed channels stay in safe software hold for the rest of the session.
    /// Caller holds <see cref="_syncRoot"/>.
    /// </summary>
    private SetFanControlResult HandBackToDefaultSafely(string channelId, IControl control, string reason, float? rescueDutyOverride = null)
    {
        if (control.ControlMode != ControlMode.Software)
            return new SetFanControlResult(true, "Automatic or BIOS control restored for this channel.");

        bool knownUnsafe;
        lock (_unsafeDefaultSync) knownUnsafe = _unsafeDefaultChannels.Contains(channelId);
        _rpmSensors.TryGetValue(channelId, out ISensor? rpmSensor);
        float before = rpmSensor?.Value ?? -1f;
        if (knownUnsafe || rpmSensor is null || before < SpinningRpmThreshold)
        {
            // Cooling-cycle restore (and similar) may ask for an exact safe fallback instead of keeping the burst's 100 %.
            if (rescueDutyOverride is float forced)
            {
                float max = Math.Max(control.MinSoftwareValue, control.MaxSoftwareValue);
                float target = (float)Math.Clamp(forced, control.MinSoftwareValue, max);
                if (control.SoftwareValue != target) control.SetSoftware(target);
                try { control.Sensor?.Hardware?.Update(); } catch { }
                return new SetFanControlResult(true, $"Safe hold at {target:F0}% ({reason}).");
            }
            return HoldSafeDuty(channelId, control, reason);
        }

        string name = control.Sensor?.Name ?? channelId;
        try
        {
            control.SetDefault();
            try { control.Sensor?.Hardware?.Update(); } catch { }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Fan safety: handing '{name}' back to {reason} failed - keeping safe duty", ex);
            return HoldSafeDuty(channelId, control, reason);
        }

        // v15.0.2: remember the software duty so a rescue never lowers a fan that was running faster.
        // A cooling-cycle restore passes its own fallback (the duty before the burst, not the 100 % burst duty).
        float previousSoftware = control.SoftwareValue;
        float safeDuty = rescueDutyOverride ?? Math.Max(SafeHoldDuty(channelId, control), previousSoftware);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(600).ConfigureAwait(false);
                lock (_syncRoot)
                {
                    if (_disposed) return;
                    try { rpmSensor.Hardware.Update(); } catch { }
                    float now = rpmSensor.Value ?? 0f;
                    if (now >= SpinningRpmThreshold) return;

                    lock (_unsafeDefaultSync) _unsafeDefaultChannels.Add(channelId);
                    float duty = (float)Math.Clamp(safeDuty, control.MinSoftwareValue, Math.Max(control.MinSoftwareValue, control.MaxSoftwareValue));
                    try
                    {
                        control.SetSoftware(duty);
                        control.Sensor?.Hardware?.Update();
                        AppLog.Warn($"Fan safety: '{name}' stopped after handing back to {reason} ({now:F0} RPM) - re-applied {duty:F0}% duty; this channel stays under safe hold.");
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn($"Fan safety: could not recover '{name}' after hand-back", ex);
                    }
                }
            }
            catch { /* best effort */ }
        });

        return new SetFanControlResult(true, "Automatic or BIOS control restored for this channel.");
    }

    /// <summary>Keeps a channel spinning in software mode at a safe duty (fans 75 %, pumps 100 %, never below what it already runs).</summary>
    private SetFanControlResult HoldSafeDuty(string channelId, IControl control, string reason)
    {
        float target = SafeHoldDuty(channelId, control);
        bool wasSoftware = control.ControlMode == ControlMode.Software;
        if (wasSoftware) target = Math.Max(target, control.SoftwareValue);
        float max = Math.Max(control.MinSoftwareValue, control.MaxSoftwareValue);
        float duty = (float)Math.Clamp(target, control.MinSoftwareValue, max);
        if (wasSoftware && control.SoftwareValue >= duty - 0.5f)
            return new SetFanControlResult(true, $"Safe hold already active at {control.SoftwareValue:F0}% ({reason}).");

        control.SetSoftware(duty);
        try { control.Sensor?.Hardware?.Update(); } catch { }
        return new SetFanControlResult(true, $"Automatic hand-back is not safe on this board - safe hold at {duty:F0}% ({reason}).");
    }

    private float SafeHoldDuty(string channelId, IControl control)
    {
        float wanted = _pumpChannels.Contains(channelId) ? SafePumpHoldPercent : SafeFanHoldPercent;
        float min = Math.Max(control.MinSoftwareValue, 0f);
        float max = Math.Max(control.MaxSoftwareValue, min);
        return Math.Clamp(wanted, min, max);
    }

    /// <summary>v15.4.8: GPU fans are owned by the card's own firmware (0 % fan-stop at idle is normal on e.g. MSi
    /// RTX 3070). The motherboard "stopped channel" safety guards must never raise or hand-back a GPU fan.</summary>
    private static bool IsGpuControl(ISensor? sensor) =>
        sensor?.Hardware?.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;

    /// <summary>First snapshot after start-up: a channel left in software control at ~0 % (crashed session / bad hand-back) is raised to a safe duty.
    /// v15.4.8: GPU fan channels are skipped - their firmware manages fan-stop, FANZi must not bounce them to 75 %.</summary>
    private static void GuardStoppedSoftwareChannels(List<ISensor> sensors)
    {
        foreach (ISensor sensor in sensors)
        {
            IControl? control = sensor.Control;
            if (control is null) continue;
            if (IsGpuControl(sensor)) continue; // v15.4.8: never touch a GPU fan at start-up
            try
            {
                if (control.ControlMode != ControlMode.Software || control.SoftwareValue >= 20f) continue;
                float low = control.SoftwareValue;
                float max = Math.Max(control.MinSoftwareValue, control.MaxSoftwareValue);
                float duty = (float)Math.Clamp(SafeFanHoldPercent, control.MinSoftwareValue, max);
                control.SetSoftware(duty);
                try { control.Sensor?.Hardware?.Update(); } catch { }
                AppLog.Warn($"Fan safety: '{sensor.Name}' was left in software control at {low:F0}% - raised to {duty:F0}% at start-up.");
            }
            catch { /* never let one channel break the snapshot */ }
        }
    }

    /// <summary>
    /// v15.0.2: process exit / crash hand-back. It NEVER calls SetDefault (that parked Nuvoton fans at 0 %), and it
    /// NEVER lowers a fan: BIOS/auto-controlled channels are left completely untouched, and software-controlled
    /// channels are only raised to the safe floor (fans 75 %, pumps 100 %) when they are below it - anything already
    /// faster (e.g. 100 %) stays exactly where it is. Returns how many channels are safe (or were raised).
    /// </summary>
    public Task<int> ApplySafeExitHoldAsync(IEnumerable<string> channelIds, CancellationToken cancellationToken = default)
    {
        var ids = channelIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return Task.Run(() =>
        {
            int safe = 0;
            lock (_syncRoot)
            {
                if (_disposed) return 0;
                foreach (string id in ids)
                {
                    if (!_controlMap.TryGetValue(id, out IControl? control)) continue;
                    try
                    {
                        // Not under software control (BIOS / auto): do not touch it on exit.
                        if (control.ControlMode != ControlMode.Software) continue;
                        // v15.4.8: a GPU fan is the card's own firmware's business - never raise it to the 75 % floor on exit.
                        if (IsGpuControl(control.Sensor)) continue;
                        float floor = SafeHoldDuty(id, control);
                        if (control.SoftwareValue >= floor - 0.5f)
                        {
                            safe++; // already at or above the floor - leave the fan exactly as it is
                            continue;
                        }
                        float old = control.SoftwareValue;
                        control.SetSoftware(floor);
                        try { control.Sensor?.Hardware?.Update(); } catch { }
                        safe++;
                        AppLog.Info($"Fan safety: raised a software-controlled channel from {old:F0}% to the safe {floor:F0}% floor on exit (faster fans are never lowered).");
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn($"Fan safety: safe exit check failed on {id}", ex);
                    }
                }
            }
            return safe;
        }, cancellationToken);
    }

    /// <summary>
    /// v15.0.3: on the first snapshot, any channel still in software control was left there by a previous session
    /// (FANZi does not apply fan duties at startup). Hand it back to automatic / BIOS with RPM verification so the
    /// motherboard's own fan curve takes over again - never leaving fans pinned at a fixed software duty.
    /// </summary>
    private void HandBackStartupLeftoverSoftwareControls()
    {
        int count = 0;
        foreach (var (id, control) in _controlMap.ToList())
        {
            if (control.ControlMode != ControlMode.Software) continue;
            // v15.4.8: GPU fans are managed by the card's own firmware (fan-stop at idle); never hand them back here.
            if (IsGpuControl(control.Sensor)) continue;
            // Only clean up channels sitting at/below the safe-hold floor (the old exit bug pinned them at 75 %);
            // anything faster was chosen on purpose - never lower it.
            if (control.SoftwareValue > SafeHoldDuty(id, control) + 0.5f) continue;
            try
            {
                HandBackToDefaultSafely(id, control, "startup cleanup");
                count++;
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Fan safety: startup hand-back failed on {id}", ex);
            }
        }
        if (count > 0)
            AppLog.Info($"Fan safety: {count} channel(s) were left in software control by a previous session - handed back to automatic/BIOS with RPM verification.");
    }

    /// <summary>
    /// v15.0.4: 20-second whole-system cooling cycle. Ramps EVERY controllable fan - including motherboard headers
    /// that are currently following the BIOS Smart Fan curve, so BIOS fan speeds are accurately taken over - to
    /// 100 %, keeps protected pumps on their BIOS/firmware speed, then restores each channel to the exact software
    /// duty it had before the burst or hands BIOS-owned headers back with the RPM-verified path (rescue floor 75 %,
    /// never 0 %). Cancellation restores immediately.
    /// </summary>
    public async Task<CoolingCycleResult> RunCoolingCycleAsync(TimeSpan duration, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        var saved = new List<(string Id, IControl Control, bool WasSoftware, float Previous, string Name)>();
        lock (_syncRoot)
        {
            if (_disposed) return new CoolingCycleResult(false, 0, "Hardware monitor is closed.");
            foreach (var (id, control) in _allControls)
            {
                if (_pumpChannels.Contains(id)) continue; // protected pumps are never driven by FANZi
                try
                {
                    bool wasSoftware = control.ControlMode == ControlMode.Software;
                    float previous = wasSoftware ? control.SoftwareValue : 0f;
                    float max = Math.Max(control.MinSoftwareValue, control.MaxSoftwareValue);
                    float burst = (float)Math.Clamp(100f, control.MinSoftwareValue, max);
                    control.SetSoftware(burst);
                    try { control.Sensor?.Hardware?.Update(); } catch { }
                    saved.Add((id, control, wasSoftware, previous, control.Sensor?.Name ?? id));
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"Cooling cycle: could not ramp '{control.Sensor?.Name ?? id}' to 100%", ex);
                }
            }
        }

        if (saved.Count == 0)
            return new CoolingCycleResult(false, 0, "Cooling cycle: no controllable fan channel was found (pump protection leaves pumps untouched).");

        AppLog.Info($"Cooling cycle: {saved.Count} fan(s) at 100% for {duration.TotalSeconds:F0} s (protected pumps stay on BIOS/firmware).");
        bool cancelled = false;
        try { await Task.Delay(duration, cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { cancelled = true; }
        finally
        {
            lock (_syncRoot)
            {
                if (!_disposed)
                {
                    foreach (var t in saved)
                    {
                        try
                        {
                            if (t.WasSoftware)
                            {
                                float max = Math.Max(t.Control.MinSoftwareValue, t.Control.MaxSoftwareValue);
                                t.Control.SetSoftware((float)Math.Clamp(t.Previous, t.Control.MinSoftwareValue, max));
                            }
                            else if (IsGpuControl(t.Control.Sensor))
                            {
                                // v15.4.8: GPU fan - hand it straight back to the card's own firmware (fan-stop / curve),
                                // never leave it parked at the 75 % motherboard rescue floor.
                                try { t.Control.SetDefault(); } catch { }
                            }
                            else
                            {
                                // Header was on BIOS / auto before the burst: hand it back with RPM verification; if
                                // the board's default is unsafe the rescue parks at the safe floor (75 %), never 0 %.
                                HandBackToDefaultSafely(t.Id, t.Control, "cooling cycle restore", SafeHoldDuty(t.Id, t.Control));
                            }
                            try { t.Control.Sensor?.Hardware?.Update(); } catch { }
                        }
                        catch (Exception ex)
                        {
                            AppLog.Warn($"Cooling cycle: restore failed on '{t.Name}'", ex);
                        }
                    }
                }
            }
        }

        return new CoolingCycleResult(true, saved.Count, cancelled
            ? $"Cooling cycle stopped — {saved.Count} fan(s) restored to their previous speed / BIOS control."
            : $"Cooling cycle done — {saved.Count} fan(s) at 100% for {duration.TotalSeconds:F0} s, then restored to their previous speed / BIOS control.");
    }

    internal static string DescribeSafeExitHold(int channels) =>
        channels > 0
            ? $"Fan speeds left untouched on exit ({channels} software-controlled channel(s) are at or above the safe floor; fans are never parked at 0% and never lowered)."
            : "No software-controlled fan channel was below the safe floor on exit - nothing was changed.";

    private List<FanChannelSnapshot> BuildFanSnapshots(List<ISensor> sensors)
    {
        _controlMap.Clear();
        _rpmSensors.Clear();
        _allControls.Clear();

        List<ISensor> fanSensors = sensors.Where(sensor => sensor.SensorType == SensorType.Fan).ToList();
        List<ISensor> controlSensors = sensors.Where(sensor => sensor.Control is not null).ToList();
        List<SensorMatchKey> controlKeys = controlSensors.Select(ToMatchKey).ToList();
        List<FanChannelSnapshot> fanSnapshots = new();
        HashSet<int> claimedControls = new();
        HashSet<string> usedIds = new(StringComparer.OrdinalIgnoreCase);
        _pumpChannels.Clear();

        // 4.5: RPM signature — a channel that runs fast and steady next to slower neighbours is a pump even when
        // the board only calls it "Fan #2". Keyed by the fan sensor id; grouped per hardware.
        _pumpSignature.Record(fanSensors.Select(f => (
            Id: f.Identifier.ToString(),
            Group: f.Hardware.Identifier.ToString(),
            Rpm: (double?)f.Value)));

        foreach (ISensor fanSensor in fanSensors)
        {
            ISensor? controlSensor = null;
            if (fanSensor.Control is not null)
            {
                // The fan sensor carries its own control — claim it so no other fan grabs it.
                controlSensor = fanSensor;
                int own = controlSensors.FindIndex(sensor => ReferenceEquals(sensor, fanSensor));
                if (own >= 0)
                {
                    claimedControls.Add(own);
                }
            }
            else
            {
                int match = FindBestControlIndex(ToMatchKey(fanSensor), controlKeys, claimedControls);
                if (match >= 0)
                {
                    claimedControls.Add(match);
                    controlSensor = controlSensors[match];
                }
            }

            fanSnapshots.Add(CreateFanSnapshot(fanSensor, controlSensor, usedIds));
        }

        for (int i = 0; i < controlSensors.Count; i++)
        {
            if (claimedControls.Contains(i))
            {
                continue;
            }

            fanSnapshots.Add(CreateFanSnapshot(null, controlSensors[i], usedIds));
        }

        return fanSnapshots
            .OrderBy(snapshot => snapshot.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static SensorMatchKey ToMatchKey(ISensor sensor) =>
        new(sensor.Hardware.Identifier.ToString(), sensor.Index, sensor.Name);

    private FanChannelSnapshot CreateFanSnapshot(ISensor? fanSensor, ISensor? controlSensor, ISet<string> usedIds)
    {
        IControl? control = controlSensor?.Control;
        string id = PickUniqueChannelId(
            control?.Identifier.ToString(),
            fanSensor?.Identifier.ToString(),
            usedIds);
        if (fanSensor is not null) _rpmSensors[id] = fanSensor;
        if (control is not null) _allControls[id] = control;

        IHardware? owner = fanSensor?.Hardware ?? controlSensor?.Hardware;
        string rawName = fanSensor?.Name
            ?? controlSensor?.Name.Replace("Control", string.Empty, StringComparison.OrdinalIgnoreCase).Trim()
            ?? "Unnamed channel";
        _channelRoles.TryGetValue(id, out CoolingRole userRole);
        var classification = CoolingChannelClassifier.Classify(
            rawName, owner?.HardwareType.ToString(), owner?.Name, userRole,
            rpmSaysPump: fanSensor is not null && _pumpSignature.IsLikelyPump(fanSensor.Identifier.ToString()));

        // 4.5 pump protection: a pump is handed back to its BIOS / firmware setting and is not offered for duty.
        bool pumpProtected = classification.IsPump && _pumpProtection;
        if (classification.IsPump)
        {
            _pumpChannels.Add(id);
            if (_pumpLogged.Add(id))
                AppLog.Info($"Fans: '{rawName}' on {owner?.Name ?? "unknown hardware"} is a pump ({classification.Evidence}) — " +
                            (pumpProtected ? "protected, left on its BIOS / firmware speed." : "unlocked by the user."));
        }
        if (pumpProtected && control is not null && control.ControlMode == ControlMode.Software)
        {
            try
            {
                // v15.0.1: verified hand-back (a blind SetDefault can stop a Nuvoton channel; a pump must never stop).
                var handBack = HandBackToDefaultSafely(id, control, "BIOS / firmware speed");
                AppLog.Info($"Fans: pump '{rawName}' was under software control — {handBack.Message}");
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Fans: could not hand pump '{rawName}' back", ex);
            }
        }

        // 4.4: BIOS fan control — board headers go back to the BIOS and are not offered for manual duty.
        bool biosOwned = control is not null && _biosFanControl
            && IsBoardHeader(controlSensor?.Hardware ?? fanSensor?.Hardware);
        if (biosOwned && control!.ControlMode == ControlMode.Software)
        {
            bool alreadySafeHold;
            lock (_unsafeDefaultSync) alreadySafeHold = _unsafeDefaultChannels.Contains(id);
            if (!alreadySafeHold)
            {
                try
                {
                    // v15.0.1: verified hand-back - if the BIOS hand-back stops the fan it is rescued to a safe duty.
                    // v15.0.8: a BIOS-owned header that is still in software mode is a leftover (cooling cycle / old
                    // session), so a failed hand-back parks at the safe floor - never at the burst's 100 %. Once a
                    // channel failed the verified hand-back it is in _unsafeDefaultChannels and already under safe
                    // hold: skip it on later snapshots (no repeated SetDefault / log line every second).
                    var handBack = HandBackToDefaultSafely(id, control, "BIOS control", SafeHoldDuty(id, control));
                    AppLog.Info($"Fans: '{controlSensor?.Name ?? fanSensor?.Name}' handed back to BIOS control ({handBack.Message}).");
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"Fans: could not hand '{controlSensor?.Name ?? fanSensor?.Name}' back to the BIOS", ex);
                }
            }
        }

        if (control is not null && !biosOwned && !pumpProtected)
        {
            _controlMap[id] = control;
        }

        string name = fanSensor?.Name
            ?? controlSensor?.Name.Replace("Control", string.Empty, StringComparison.OrdinalIgnoreCase).Trim()
            ?? "Unnamed channel";

        if (controlSensor is not null && controlSensor.SensorType == SensorType.Control && !name.Contains("fan", StringComparison.OrdinalIgnoreCase) && fanSensor is null)
        {
            name = $"{name} fan";
        }

        double? currentControlPercent = null;
        if (biosOwned)
        {
            // BIOS-driven: the control register value is the BIOS's own duty; show it only as telemetry.
            currentControlPercent = controlSensor?.Value is float biosValue ? biosValue : null;
        }
        else if (controlSensor?.Value is float controlValue)
        {
            currentControlPercent = controlValue;
        }
        else if (control is not null && control.ControlMode == ControlMode.Software)
        {
            currentControlPercent = control.SoftwareValue;
        }

        FanDeviceKind deviceKind = classification.Kind;

        string capabilityMessage = pumpProtected
            ? PumpProtection.ProtectedMessage // v15.4.8: short - the long explanation is in the tooltip
            : classification.IsPump && control is not null && !biosOwned
            ? PumpProtection.UnlockedMessage(_pumpMaxPercent)
            : biosOwned
            ? "BIOS fan control — this header follows your BIOS Smart Fan settings (FANZi only reads it). Turn off 'Use BIOS fan settings' to drive it from FANZi."
            : control switch
        {
            null => deviceKind == FanDeviceKind.Fan
                ? "Read-only sensor channel. The device did not expose a writable software control endpoint."
                : $"Read-only {deviceKind.ToString().ToLowerInvariant()} channel. Pump and AIO headers are typically BIOS-managed.",
            _ when control.ControlMode == ControlMode.Software => $"Manual software control available between {control.MinSoftwareValue:F0}% and {control.MaxSoftwareValue:F0}%.",
            _ => "Software control available. Auto/BIOS mode is currently active until you apply a manual value."
        };

        string hardwareSource = fanSensor?.Hardware.Name
            ?? controlSensor?.Hardware.Name
            ?? "Unknown";

        int sensorIndex = fanSensor?.Index
            ?? controlSensor?.Index
            ?? -1;

        return new FanChannelSnapshot(
            id,
            name,
            fanSensor?.Value,
            currentControlPercent,
            control is not null && !biosOwned && !pumpProtected,
            deviceKind,
            capabilityMessage,
            hardwareSource,
            sensorIndex)
        {
            Role = classification.Role,
            Evidence = classification.Evidence,
            LockReason = pumpProtected ? FanLockReason.PumpProtected
                : biosOwned ? FanLockReason.BiosControl
                : control is null ? FanLockReason.ReadOnlyHardware
                : FanLockReason.None,
        };
    }

    /// <summary>
    /// Picks the control channel that belongs to a fan sensor. A control matches only when it is on the
    /// same hardware AND either its normalized name is exactly equal (non-empty names only) or it has the
    /// same sensor index. Exact name matches win over index matches. Already-claimed controls are skipped,
    /// so two fans never share one control. Returns the index into <paramref name="controls"/>, or -1.
    /// </summary>
    internal static int FindBestControlIndex(
        SensorMatchKey fan,
        IReadOnlyList<SensorMatchKey> controls,
        IReadOnlySet<int>? claimed = null)
    {
        string fanName = NormalizeSensorName(fan.Name);
        int indexMatch = -1;

        for (int i = 0; i < controls.Count; i++)
        {
            if (claimed?.Contains(i) == true)
            {
                continue;
            }

            SensorMatchKey control = controls[i];
            if (!string.Equals(control.HardwareId, fan.HardwareId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (fanName.Length > 0 && string.Equals(NormalizeSensorName(control.Name), fanName, StringComparison.Ordinal))
            {
                return i;
            }

            if (indexMatch < 0 && control.Index == fan.Index)
            {
                indexMatch = i;
            }
        }

        return indexMatch;
    }

    /// <summary>"Fan Control #1" → "1", "CPU Fan" → "cpu", "Fan" → "" (empty never matches by name).</summary>
    internal static string NormalizeSensorName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        string stripped = name
            .Replace("control", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("fan", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("#", string.Empty, StringComparison.Ordinal);

        return new string(stripped.Where(c => !char.IsWhiteSpace(c)).ToArray()).ToLowerInvariant();
    }

    /// <summary>
    /// Returns a channel ID that is unique within one snapshot: the control identifier, else the fan
    /// sensor identifier, else a deterministic "#n" suffix (stable across polls, unlike a GUID).
    /// </summary>
    internal static string PickUniqueChannelId(string? preferredId, string? fallbackId, ISet<string> usedIds)
    {
        if (!string.IsNullOrEmpty(preferredId) && usedIds.Add(preferredId))
        {
            return preferredId;
        }

        if (!string.IsNullOrEmpty(fallbackId) && usedIds.Add(fallbackId))
        {
            return fallbackId;
        }

        string baseId = !string.IsNullOrEmpty(preferredId) ? preferredId
            : !string.IsNullOrEmpty(fallbackId) ? fallbackId
            : "channel";

        if (usedIds.Add(baseId))
        {
            return baseId;
        }

        for (int n = 2; ; n++)
        {
            string candidate = $"{baseId}#{n.ToString(CultureInfo.InvariantCulture)}";
            if (usedIds.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private static bool IsCpuTemperature(ISensor sensor)
    {
        return sensor.Hardware.HardwareType == HardwareType.Cpu
            || sensor.Name.Contains("cpu", StringComparison.OrdinalIgnoreCase)
            || sensor.Name.Contains("tdie", StringComparison.OrdinalIgnoreCase)
            || sensor.Name.Contains("tctl", StringComparison.OrdinalIgnoreCase)
            || sensor.Name.Contains("package", StringComparison.OrdinalIgnoreCase)
            || sensor.Name.Contains("core", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// CPU cooling channel for the dashboard: a CPU-fan header first, else a pump (display only), else the only channel.
    /// </summary>
    internal static FanChannelSnapshot? SelectCpuCooling(IReadOnlyList<FanChannelSnapshot> fans)
    {
        return fans.FirstOrDefault(f => f.Role == CoolingRole.CpuFan && f.SpeedRpm is > 0)
            ?? fans.FirstOrDefault(f => f.Role == CoolingRole.CpuFan)
            ?? fans.FirstOrDefault(f => f.IsPump && f.SpeedRpm is > 0)
            ?? fans.FirstOrDefault(f => f.IsPump)
            // Anonymous headers ("Fan #1…#7"): the lowest-numbered spinning board fan is the usual CPU_FAN header.
            ?? fans.Where(f => !f.IsPump && f.Role is CoolingRole.Auto or CoolingRole.SystemFan && f.SpeedRpm is > 0)
                   .OrderBy(f => f.Role == CoolingRole.SystemFan ? 1 : 0).ThenBy(f => f.SensorIndex < 0 ? int.MaxValue : f.SensorIndex)
                   .FirstOrDefault(f => !f.IsPump && f.SpeedRpm is > 0)
            ?? (fans.Count == 1 ? fans[0] : null);
    }

    private static bool IsCpuMetricSensor(ISensor sensor, SensorType sensorType)
    {
        return sensor.SensorType == sensorType
            && (sensor.Hardware.HardwareType == HardwareType.Cpu
                || sensor.Name.Contains("cpu", StringComparison.OrdinalIgnoreCase)
                || sensor.Name.Contains("package", StringComparison.OrdinalIgnoreCase)
                || sensor.Name.Contains("core", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsGpuMetricSensor(ISensor sensor, SensorType sensorType)
    {
        return sensor.SensorType == sensorType
            && (sensor.Hardware.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel
                || sensor.Name.Contains("gpu", StringComparison.OrdinalIgnoreCase)
                || sensor.Name.Contains("graphics", StringComparison.OrdinalIgnoreCase)
                || sensor.Name.Contains("hotspot", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Cap on CPU/GPU readings per poll (a 24-thread CPU exposes ~110 temperature/load/clock/power sensors).</summary>
    internal const int MaxSensorReadings = 160;

    private static List<CpuReadingSnapshot> BuildCpuReadings(List<ISensor> sensors)
    {
        IEnumerable<CpuReadingSnapshot> readings = sensors
            .Where(sensor => sensor.Value.HasValue)
            .Where(sensor =>
                IsCpuMetricSensor(sensor, SensorType.Temperature)
                || IsCpuMetricSensor(sensor, SensorType.Load)
                || IsCpuMetricSensor(sensor, SensorType.Clock)
                || IsCpuMetricSensor(sensor, SensorType.Power)
                || IsCpuMetricSensor(sensor, SensorType.Voltage))
            .Select(sensor => new CpuReadingSnapshot(sensor.Name, FormatSensorValue(sensor), sensor.SensorType.ToString()))
            .OrderBy(reading => reading.Kind, StringComparer.OrdinalIgnoreCase)
            .ThenBy(reading => reading.Name, StringComparer.OrdinalIgnoreCase)
            // Room for every per-core temperature/load on many-core CPUs (the Sensors heatmap reads these);
            // 24 cut the temperatures off because Clock and Load sort first.
            .Take(MaxSensorReadings);

        return readings.ToList();
    }

    private static List<GpuReadingSnapshot> BuildGpuReadings(List<ISensor> sensors)
    {
        IEnumerable<GpuReadingSnapshot> readings = sensors
            .Where(sensor => sensor.Value.HasValue)
            .Where(sensor =>
                IsGpuMetricSensor(sensor, SensorType.Temperature)
                || IsGpuMetricSensor(sensor, SensorType.Load)
                || IsGpuMetricSensor(sensor, SensorType.Clock)
                || IsGpuMetricSensor(sensor, SensorType.Power)
                || IsGpuMetricSensor(sensor, SensorType.Voltage))
            .Select(sensor => new GpuReadingSnapshot(sensor.Name, FormatSensorValue(sensor), sensor.SensorType.ToString()))
            .OrderBy(reading => reading.Kind, StringComparer.OrdinalIgnoreCase)
            .ThenBy(reading => reading.Name, StringComparer.OrdinalIgnoreCase)
            .Take(MaxSensorReadings);

        return readings.ToList();
    }

    private static string FormatSensorValue(ISensor sensor)
    {
        float value = sensor.Value ?? 0;

        return sensor.SensorType switch
        {
            SensorType.Temperature => $"{value:F1} C",
            SensorType.Load => $"{value:F0}%",
            SensorType.Clock => $"{value:F0} MHz",
            SensorType.Power => $"{value:F1} W",
            SensorType.Voltage => $"{value:F3} V",
            _ => value.ToString("F2", CultureInfo.InvariantCulture)
        };
    }

    private static double? SelectCpuMetric(List<ISensor> sensors, SensorType sensorType, Func<string, bool> preferredName)
    {
        double? preferred = sensors
            .Where(sensor => IsCpuMetricSensor(sensor, sensorType) && preferredName(sensor.Name))
            .Select(sensor => (double?)sensor.Value)
            .FirstOrDefault(value => value.HasValue);

        if (preferred.HasValue)
        {
            return preferred;
        }

        return sensors
            .Where(sensor => IsCpuMetricSensor(sensor, sensorType))
            .Select(sensor => (double?)sensor.Value)
            .FirstOrDefault(value => value.HasValue);
    }

    private static double? AverageCpuMetric(List<ISensor> sensors, SensorType sensorType, Func<string, bool> includedName)
    {
        List<double> values = sensors
            .Where(sensor => IsCpuMetricSensor(sensor, sensorType) && includedName(sensor.Name))
            .Select(sensor => (double?)sensor.Value)
            .Where(value => value.HasValue)
            .Select(value => value!.Value)
            .ToList();

        if (values.Count > 0)
        {
            return values.Average();
        }

        return sensors
            .Where(sensor => IsCpuMetricSensor(sensor, sensorType))
            .Select(sensor => (double?)sensor.Value)
            .FirstOrDefault(value => value.HasValue);
    }

    private static double? SelectGpuMetric(List<ISensor> sensors, SensorType sensorType, Func<string, bool> preferredName)
    {
        double? preferred = sensors
            .Where(sensor => IsGpuMetricSensor(sensor, sensorType) && preferredName(sensor.Name))
            .Select(sensor => (double?)sensor.Value)
            .FirstOrDefault(value => value.HasValue);

        if (preferred.HasValue)
        {
            return preferred;
        }

        return sensors
            .Where(sensor => IsGpuMetricSensor(sensor, sensorType))
            .Select(sensor => (double?)sensor.Value)
            .FirstOrDefault(value => value.HasValue);
    }

    // v15 perf: slow storage controllers are refreshed every 15 s instead of on every poll.
    private static readonly TimeSpan StoragePollInterval = TimeSpan.FromSeconds(15);
    private DateTime _lastStoragePollUtc = DateTime.MinValue;

    private static void CollectSensors(IHardware hardware, List<ISensor> sensors, bool updateHardware = true)
    {
        if (updateHardware) hardware.Update();
        sensors.AddRange(hardware.Sensors);

        foreach (IHardware child in hardware.SubHardware)
        {
            CollectSensors(child, sensors, updateHardware);
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private static bool IsRunningAsAdministrator()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
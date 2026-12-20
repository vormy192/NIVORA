using LibreHardwareMonitor.Hardware;
using Nivora.Core.Enums;
using Nivora.Core.Interfaces;
using Nivora.Core.Models;
using Nivora.Infrastructure.Windows;

namespace Nivora.Infrastructure.Hardware;

/// <summary>
/// Hardware sensors through LibreHardwareMonitorLib. Never installs drivers: low-level
/// sensors (CPU temperature, Super I/O, SMBus) appear only when the user runs NIVORA as
/// administrator and has the PawnIO driver installed. Missing values are reported honestly.
/// </summary>
public sealed class LibreHardwareMonitorProvider : IHardwareMonitorProvider
{
    private readonly Computer _computer;
    private readonly object _sync = new();
    private readonly SensorAccessInfo _access;
    private bool _isOpen;
    private bool _openFailed;
    private string? _openError;

    public string ProviderName => "LibreHardwareMonitor";
    public SensorAccessInfo Access => _access;

    public LibreHardwareMonitorProvider()
    {
        _access = Elevation.GetAccessInfo();
        _computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMemoryEnabled = true,
            IsMotherboardEnabled = true,
            IsControllerEnabled = true,
            IsNetworkEnabled = false, // network adapters are covered by NetworkMonitoringService
            IsStorageEnabled = true,
            IsPsuEnabled = true,
            IsBatteryEnabled = true,
        };
    }

    /// <summary>Enables or disables whole sensor categories (Settings → sensor categories).</summary>
    public void Configure(Func<string, bool> categoryEnabled)
    {
        lock (_sync)
        {
            _computer.IsCpuEnabled = categoryEnabled("Cpu");
            _computer.IsGpuEnabled = categoryEnabled("Gpu");
            _computer.IsMemoryEnabled = categoryEnabled("Ram");
            _computer.IsMotherboardEnabled = categoryEnabled("Motherboard") || categoryEnabled("Cooling");
            _computer.IsControllerEnabled = categoryEnabled("Cooling") || categoryEnabled("Controller");
            _computer.IsStorageEnabled = categoryEnabled("Storage");
            _computer.IsPsuEnabled = categoryEnabled("Psu");
            _computer.IsBatteryEnabled = categoryEnabled("Battery");
        }
    }

    private bool EnsureOpen()
    {
        if (_isOpen) return true;
        if (_openFailed) return false;
        try
        {
            _computer.Open();
            _isOpen = true;
        }
        catch (Exception ex)
        {
            _openFailed = true;
            _openError = ex.Message;
        }
        return _isOpen;
    }

    public IReadOnlyList<HardwareComponent> DiscoverHardware()
    {
        lock (_sync)
        {
            var result = new List<HardwareComponent>();
            if (!EnsureOpen())
            {
                result.Add(new HardwareComponent("lhm-error", "System", "Ошибка инициализации датчиков", "NIVORA",
                    new Dictionary<string, string> { ["Сообщение"] = _openError ?? "" }, false, SensorStatus.Error));
                return result;
            }
            foreach (var hw in _computer.Hardware)
            {
                try
                {
                    hw.Update();
                    AddHardware(hw, result);
                }
                catch { /* one device must not break discovery */ }
            }
            return result;
        }
    }

    private static void AddHardware(IHardware hw, List<HardwareComponent> result)
    {
        var details = new Dictionary<string, string>
        {
            ["Идентификатор"] = hw.Identifier.ToString(),
            ["Тип"] = hw.HardwareType.ToString(),
            ["Датчиков"] = hw.Sensors.Length.ToString(),
        };
        result.Add(new HardwareComponent(hw.Identifier.ToString(), hw.HardwareType.ToString(), hw.Name, DetectVendor(hw.Name),
            details, hw.Sensors.Length > 0, SensorStatus.Available));
        foreach (var sub in hw.SubHardware) AddHardware(sub, result);
    }

    public IReadOnlyList<SensorReading> PollSensors()
    {
        lock (_sync)
        {
            var readings = new List<SensorReading>(256);
            var now = DateTimeOffset.UtcNow;
            if (!EnsureOpen())
            {
                readings.Add(new SensorReading("lhm-open-error", "Аппаратные датчики", SensorCategory.Other, "LibreHardwareMonitor",
                    null, "", ProviderName, null, null, now, SensorStatus.Error, _openError));
                return readings;
            }
            foreach (var hw in _computer.Hardware) CollectRecursive(hw, now, readings);
            return readings;
        }
    }

    private void CollectRecursive(IHardware hw, DateTimeOffset now, List<SensorReading> target)
    {
        try
        {
            hw.Update();
            var category = MapCategory(hw.HardwareType);
            foreach (var s in hw.Sensors)
            {
                var kind = MapKind(s.SensorType);
                double? value = s.Value is float f && !float.IsNaN(f) && !float.IsInfinity(f) ? Math.Round(f, 3) : null;
                var status = SensorStatus.Available;
                string? note = null;

                // Without ring-0 access CPU temperature/clock/power read as empty or exactly zero.
                bool lowLevel = hw.HardwareType is HardwareType.Cpu or HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.EmbeddedController or HardwareType.Memory
                                && kind is SensorKind.Temperature or SensorKind.Clock or SensorKind.Power or SensorKind.Voltage or SensorKind.Fan or SensorKind.Current;
                if (lowLevel && hw.HardwareType == HardwareType.Cpu && kind == SensorKind.Power && value == 0 && !_access.FullAccess)
                    value = null;

                if (value is null)
                {
                    if (lowLevel && !_access.IsElevated)
                    {
                        status = SensorStatus.AccessDenied;
                        note = "Нужен запуск NIVORA от имени администратора и драйвер PawnIO.";
                    }
                    else if (lowLevel && !_access.LowLevelDriverPresent)
                    {
                        status = SensorStatus.Unsupported;
                        note = "Драйвер PawnIO не установлен — низкоуровневые датчики недоступны.";
                    }
                    else
                    {
                        status = SensorStatus.TemporarilyUnavailable;
                        note = "Устройство не вернуло значение.";
                    }
                }

                target.Add(new SensorReading(
                    s.Identifier.ToString(), s.Name, KindCategory(category, kind), hw.Name, value, MapUnit(s.SensorType),
                    ProviderName, null, null, now, status, note, kind, hw.Identifier.ToString()));
            }
            foreach (var sub in hw.SubHardware) CollectRecursive(sub, now, target);
        }
        catch
        {
            // One faulty device must never stop the polling pipeline.
        }
    }

    private static SensorCategory KindCategory(SensorCategory hwCategory, SensorKind kind) =>
        kind is SensorKind.Fan or SensorKind.Flow && hwCategory is SensorCategory.Motherboard or SensorCategory.Controller
            ? SensorCategory.Cooling
            : hwCategory;

    private static SensorCategory MapCategory(HardwareType type) => type switch
    {
        HardwareType.Cpu => SensorCategory.Cpu,
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => SensorCategory.Gpu,
        HardwareType.Memory => SensorCategory.Ram,
        HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.EmbeddedController => SensorCategory.Motherboard,
        HardwareType.Storage => SensorCategory.Storage,
        HardwareType.Cooler => SensorCategory.Cooling,
        HardwareType.Psu => SensorCategory.Psu,
        HardwareType.Network => SensorCategory.Network,
        HardwareType.Battery => SensorCategory.Battery,
        _ => SensorCategory.Controller,
    };

    public static SensorKind MapKind(SensorType type) => type switch
    {
        SensorType.Temperature => SensorKind.Temperature,
        SensorType.Load => SensorKind.Load,
        SensorType.Clock => SensorKind.Clock,
        SensorType.Voltage => SensorKind.Voltage,
        SensorType.Current => SensorKind.Current,
        SensorType.Power => SensorKind.Power,
        SensorType.Fan => SensorKind.Fan,
        SensorType.Flow => SensorKind.Flow,
        SensorType.Control => SensorKind.Control,
        SensorType.Data => SensorKind.Data,
        SensorType.SmallData => SensorKind.SmallData,
        SensorType.Throughput => SensorKind.Throughput,
        SensorType.Level => SensorKind.Level,
        SensorType.Factor => SensorKind.Factor,
        SensorType.Energy => SensorKind.Energy,
        SensorType.TimeSpan => SensorKind.Time,
        _ => SensorKind.Other,
    };

    private static string MapUnit(SensorType type) => type switch
    {
        SensorType.Temperature => "°C",
        SensorType.Load or SensorType.Control or SensorType.Level => "%",
        SensorType.Clock => "MHz",
        SensorType.Voltage => "V",
        SensorType.Current => "A",
        SensorType.Power => "W",
        SensorType.Fan => "RPM",
        SensorType.Flow => "L/h",
        SensorType.SmallData => "MB",
        SensorType.Data => "GB",
        SensorType.Throughput => "B/s",
        SensorType.Energy => "mWh",
        SensorType.Noise => "dBA",
        SensorType.TimeSpan => "s",
        SensorType.Frequency => "Hz",
        _ => string.Empty,
    };

    private static string DetectVendor(string name)
    {
        foreach (var v in new[] { "Intel", "NVIDIA", "AMD", "ASUS", "MSI", "Gigabyte", "ASRock", "Samsung", "Kingston", "Corsair", "Western Digital", "Crucial", "Seagate", "NZXT" })
            if (name.Contains(v, StringComparison.OrdinalIgnoreCase)) return v;
        return "";
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_isOpen)
            {
                try { _computer.Close(); } catch { }
                _isOpen = false;
            }
        }
    }
}

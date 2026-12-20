using System.Management;
using Microsoft.Win32;
using Nivora.Core.Models;

namespace Nivora.Infrastructure.Hardware;

/// <summary>
/// Hardware inventory through WMI/registry: CPU, board, BIOS, DIMMs, GPUs and every PnP device
/// (audio, monitors, USB, PCIe, Bluetooth, batteries, NPUs …). Runs once in the background.
/// </summary>
public sealed class SystemInventoryService
{
    public SystemInfo Collect()
    {
        string cpuName = "", cpuVendor = "", arch = "x64";
        int cores = 0, threads = Environment.ProcessorCount;
        double maxClock = 0;
        foreach (var o in Query("SELECT Name, Manufacturer, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, Architecture FROM Win32_Processor"))
        {
            cpuName = Str(o, "Name").Trim();
            cpuVendor = Str(o, "Manufacturer");
            cores += Int(o, "NumberOfCores");
            threads = Math.Max(threads, Int(o, "NumberOfLogicalProcessors"));
            maxClock = Math.Max(maxClock, Int(o, "MaxClockSpeed"));
            arch = Int(o, "Architecture") switch { 0 => "x86", 5 => "ARM", 9 => "x64", 12 => "ARM64", _ => "x64" };
        }
        cpuVendor = cpuVendor switch { "GenuineIntel" => "Intel", "AuthenticAMD" => "AMD", _ => cpuVendor };

        string boardVendor = "", boardModel = "";
        foreach (var o in Query("SELECT Manufacturer, Product FROM Win32_BaseBoard"))
        {
            boardVendor = Str(o, "Manufacturer");
            boardModel = Str(o, "Product");
        }

        string biosVendor = "", biosVersion = "", biosDate = "";
        foreach (var o in Query("SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS"))
        {
            biosVendor = Str(o, "Manufacturer");
            biosVersion = Str(o, "SMBIOSBIOSVersion");
            biosDate = CimDate(Str(o, "ReleaseDate"));
        }

        string osName = "Windows", osBuild = Environment.OSVersion.Version.ToString();
        foreach (var o in Query("SELECT Caption, Version, BuildNumber FROM Win32_OperatingSystem"))
        {
            osName = Str(o, "Caption").Replace("Microsoft ", "");
            osBuild = $"{Str(o, "Version")} (сборка {Str(o, "BuildNumber")}.{UbrRevision()})";
        }

        var modules = new List<MemoryModule>();
        foreach (var o in Query("SELECT BankLabel, DeviceLocator, Manufacturer, PartNumber, Capacity, Speed, ConfiguredClockSpeed, SMBIOSMemoryType, FormFactor FROM Win32_PhysicalMemory"))
        {
            modules.Add(new MemoryModule(
                Join(Str(o, "DeviceLocator"), Str(o, "BankLabel")),
                MemoryVendor(Str(o, "Manufacturer")),
                Str(o, "PartNumber").Trim(),
                Long(o, "Capacity"),
                Int(o, "Speed"),
                Int(o, "ConfiguredClockSpeed"),
                Int(o, "SMBIOSMemoryType") switch { 20 => "DDR", 21 => "DDR2", 24 => "DDR3", 26 => "DDR4", 29 => "LPDDR3", 30 => "LPDDR4", 34 => "DDR5", 35 => "LPDDR5", _ => "—" },
                Int(o, "FormFactor") switch { 8 => "DIMM", 12 => "SO-DIMM", _ => "—" }));
        }

        var gpus = new List<GpuAdapterInfo>();
        var vram = ReadRegistryVram();
        foreach (var o in Query("SELECT Name, AdapterCompatibility, DriverVersion, DriverDate, VideoProcessor, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate, PNPDeviceID, AdapterRAM FROM Win32_VideoController"))
        {
            var name = Str(o, "Name");
            long? mem = vram.TryGetValue(name, out var v) ? v : null;
            if (mem is null && Long(o, "AdapterRAM") is long ram and > 0) mem = ram; // capped at 4 GB by WMI, used only as a fallback
            int w = Int(o, "CurrentHorizontalResolution"), h = Int(o, "CurrentVerticalResolution"), hz = Int(o, "CurrentRefreshRate");
            gpus.Add(new GpuAdapterInfo(name, Str(o, "AdapterCompatibility"), Str(o, "DriverVersion"), CimDate(Str(o, "DriverDate")), mem,
                Str(o, "VideoProcessor"), w > 0 ? $"{w}×{h} @ {hz} Гц" : "—", Str(o, "PNPDeviceID")));
        }

        var devices = CollectDevices(out string chipset);

        return new SystemInfo(
            Environment.MachineName, osName, osBuild, TimeSpan.FromMilliseconds(Environment.TickCount64),
            cpuName, cpuVendor, arch, cores, threads, BaseClockMhz(maxClock), maxClock,
            boardVendor, boardModel, biosVendor, biosVersion, biosDate, chipset,
            modules, gpus, devices);
    }

    /// <summary>Nominal clock from the registry (~MHz), WMI MaxClockSpeed as fallback.</summary>
    public static double BaseClockMhz(double fallback = 0)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (key?.GetValue("~MHz") is int mhz && mhz > 0) return mhz;
        }
        catch { }
        return fallback;
    }

    private static IReadOnlyList<InventoryDevice> CollectDevices(out string chipset)
    {
        chipset = "";
        var list = new List<InventoryDevice>();
        foreach (var o in Query("SELECT Name, Manufacturer, PNPClass, Status, DeviceID, Present FROM Win32_PnPEntity"))
        {
            var name = Str(o, "Name");
            var cls = Str(o, "PNPClass");
            var id = Str(o, "DeviceID");
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (o["Present"] is bool present && !present) continue;
            if (chipset == "" && cls == "System" && (name.Contains("LPC", StringComparison.OrdinalIgnoreCase) || name.Contains("eSPI", StringComparison.OrdinalIgnoreCase) || name.Contains("Chipset", StringComparison.OrdinalIgnoreCase)))
                chipset = name;
            var group = GroupFor(cls, id, name);
            if (group is null) continue;
            var details = new Dictionary<string, string> { ["Класс"] = cls, ["Шина"] = BusFromId(id) };
            list.Add(new InventoryDevice(group, name, Str(o, "Manufacturer"), StatusRu(Str(o, "Status")), id, details));
        }
        foreach (var o in Query("SELECT Name, EstimatedChargeRemaining, BatteryStatus FROM Win32_Battery"))
        {
            list.Add(new InventoryDevice("Батарея", Str(o, "Name"), "", $"{Int(o, "EstimatedChargeRemaining")}%", "battery",
                new Dictionary<string, string> { ["Состояние"] = Int(o, "BatteryStatus") == 2 ? "Подключено к сети" : "Работа от батареи" }));
        }
        return list.OrderBy(d => d.Group).ThenBy(d => d.Name).ToList();
    }

    private static string? GroupFor(string cls, string id, string name) => cls switch
    {
        "AudioEndpoint" or "MEDIA" => "Аудио",
        "Monitor" => "Мониторы",
        "Display" => "Видеоадаптеры",
        "USB" or "USBDevice" => "USB",
        "Bluetooth" => "Bluetooth",
        "Net" => "Сетевые адаптеры",
        "Battery" => "Батарея",
        "ComputeAccelerator" => "NPU и ускорители",
        "DiskDrive" or "SCSIAdapter" or "hdc" or "Volume" => cls == "Volume" ? null : "Хранение данных",
        "Keyboard" or "Mouse" or "HIDClass" => "Устройства ввода",
        "Camera" or "Image" => "Камеры",
        "Processor" => null,
        "SoftwareDevice" or "SoftwareComponent" or "Extension" or "PrintQueue" or "LegacyDriver" or "Volume" or "VolumeSnapshot" => null,
        "System" => id.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase) ? "PCIe и чипсет" : "Системные устройства",
        "Firmware" => "Прошивки",
        "SecurityDevices" => "Безопасность (TPM)",
        _ => id.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase) ? "PCIe и чипсет" : "Прочее",
    };

    private static string BusFromId(string id)
    {
        int slash = id.IndexOf('\\');
        var bus = slash > 0 ? id[..slash] : id;
        return bus switch { "PCI" => "PCI Express", "USB" => "USB", "HID" => "HID", "BTHENUM" or "BTH" => "Bluetooth", "ACPI" => "ACPI", "SWD" => "Программное", "DISPLAY" => "Дисплей", "SCSI" => "SCSI/NVMe", _ => bus };
    }

    private static string StatusRu(string s) => s switch { "OK" => "Работает", "Error" => "Ошибка", "Degraded" => "Снижена работоспособность", "Unknown" => "Неизвестно", "" => "—", _ => s };

    /// <summary>
    /// Win32_VideoController.AdapterRAM is a 32-bit value (max 4 GB). The real dedicated memory
    /// (e.g. 12 GB on an RTX 3060) is stored in the display class registry key.
    /// </summary>
    private static Dictionary<string, long> ReadRegistryVram()
    {
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls is null) return map;
            foreach (var sub in cls.GetSubKeyNames())
            {
                if (!int.TryParse(sub, out _)) continue;
                try
                {
                    using var k = cls.OpenSubKey(sub);
                    var desc = k?.GetValue("DriverDesc") as string;
                    var raw = k?.GetValue("HardwareInformation.qwMemorySize");
                    long size = raw switch { long l => l, byte[] b when b.Length >= 8 => BitConverter.ToInt64(b, 0), int i => (uint)i, _ => 0 };
                    if (size == 0 && k?.GetValue("HardwareInformation.MemorySize") is object m)
                        size = m switch { int i => (uint)i, byte[] b when b.Length >= 4 => BitConverter.ToUInt32(b, 0), _ => 0 };
                    if (!string.IsNullOrEmpty(desc) && size > 0) map[desc] = size;
                }
                catch { }
            }
        }
        catch { }
        return map;
    }

    private static string UbrRevision()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            return k?.GetValue("UBR")?.ToString() ?? "0";
        }
        catch { return "0"; }
    }

    private static string MemoryVendor(string raw) => raw.Trim() switch
    {
        "80CE" or "CE00000000000000" => "Samsung",
        "80AD" or "AD00000000000000" => "SK hynix",
        "802C" or "2C00000000000000" => "Micron",
        "859B" => "Crucial",
        "0198" or "9801" => "Kingston",
        "029E" or "9E02" => "Corsair",
        "04CD" or "CD04" => "G.Skill",
        var s => s,
    };

    private static string Join(string a, string b) => string.IsNullOrWhiteSpace(b) || a.Contains(b) ? a : $"{a} · {b}";

    internal static List<ManagementBaseObject> Query(string wql, string scope = @"root\cimv2")
    {
        var list = new List<ManagementBaseObject>();
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, wql);
            searcher.Options.Timeout = TimeSpan.FromSeconds(15);
            foreach (var o in searcher.Get()) list.Add(o);
        }
        catch { /* WMI class missing or access denied: the inventory just has fewer items */ }
        return list;
    }

    internal static string Str(ManagementBaseObject o, string p)
    {
        try { return o[p]?.ToString()?.Trim() ?? ""; } catch { return ""; }
    }

    internal static int Int(ManagementBaseObject o, string p)
    {
        try { return o[p] is null ? 0 : Convert.ToInt32(o[p]); } catch { return 0; }
    }

    internal static long Long(ManagementBaseObject o, string p)
    {
        try { return o[p] is null ? 0 : Convert.ToInt64(o[p]); } catch { return 0; }
    }

    private static string CimDate(string cim)
    {
        if (cim.Length >= 8 && DateTime.TryParseExact(cim[..8], "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var d))
            return d.ToString("dd.MM.yyyy");
        return cim;
    }
}

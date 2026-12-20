using Nivora.Core.Enums;
using Nivora.Core.Interfaces;
using Nivora.Core.Models;
using Nivora.Infrastructure.Hardware;
using Nivora.Infrastructure.Windows;

namespace Nivora.Infrastructure.Storage;

/// <summary>
/// Physical disks (Storage Management API), live throughput/IOPS/active time (PDH PhysicalDisk),
/// NVMe health log and volumes. SATA SMART attributes come from LibreHardwareMonitor when
/// NIVORA runs as administrator.
/// </summary>
public sealed class StorageMonitoringService : IStorageMonitor, IDisposable
{
    private const string Read = @"\PhysicalDisk(*)\Disk Read Bytes/sec";
    private const string Write = @"\PhysicalDisk(*)\Disk Write Bytes/sec";
    private const string Transfers = @"\PhysicalDisk(*)\Disk Transfers/sec";
    private const string Idle = @"\PhysicalDisk(*)\% Idle Time";
    private readonly PdhQuery _pdh = new();
    private List<DiskStatic>? _static;
    private readonly Dictionary<int, (NvmeHealth? Health, DateTime At)> _nvmeCache = new();
    private DateTime _staticAt;

    private sealed record DiskStatic(int Index, string Model, string Manufacturer, string Bus, string Media, long Size, string Firmware, string Health, string Serial);

    public StorageMonitoringService()
    {
        _pdh.Add(Read);
        _pdh.Add(Write);
        _pdh.Add(Transfers);
        _pdh.Add(Idle);
        _pdh.Collect();
    }

    public IReadOnlyList<SensorReading> LhmStorageSensors { get; set; } = [];

    public IReadOnlyList<PhysicalDiskSnapshot> PollDisks()
    {
        if (_static is null || DateTime.UtcNow - _staticAt > TimeSpan.FromMinutes(2))
        {
            _static = LoadStatic();
            _staticAt = DateTime.UtcNow;
        }
        _pdh.Collect();
        var r = _pdh.GetArray(Read);
        var w = _pdh.GetArray(Write);
        var t = _pdh.GetArray(Transfers);
        var idle = _pdh.GetArray(Idle);

        // PDH instance names look like "0 C:" or "1 D: E:"
        var instByIndex = new Dictionary<int, string>();
        foreach (var name in r.Keys)
        {
            var sp = name.Split(' ', 2);
            if (int.TryParse(sp[0], out var idx)) instByIndex[idx] = name;
        }

        var drives = DriveInfo.GetDrives().Where(d => d.IsReady).ToDictionary(d => d.Name[..2].ToUpperInvariant(), d => d);
        var result = new List<PhysicalDiskSnapshot>();
        var indexes = _static.Select(s => s.Index).Union(instByIndex.Keys).OrderBy(i => i);
        foreach (var idx in indexes)
        {
            var st = _static.FirstOrDefault(s => s.Index == idx) ?? new DiskStatic(idx, $"Диск {idx}", "", "—", "—", 0, "", "Неизвестно", "");
            instByIndex.TryGetValue(idx, out var inst);
            var volumes = new List<VolumeSnapshot>();
            if (inst is not null)
            {
                foreach (var part in inst.Split(' ').Skip(1))
                {
                    var key = part.Trim().ToUpperInvariant();
                    if (key.Length == 2 && drives.TryGetValue(key, out var di))
                    {
                        try { volumes.Add(new VolumeSnapshot(di.Name, di.VolumeLabel, di.DriveFormat, di.TotalSize, di.AvailableFreeSpace, di.DriveType.ToString())); }
                        catch { }
                    }
                }
            }

            NvmeHealth? nvme = null;
            if (st.Bus == "NVMe")
            {
                if (!_nvmeCache.TryGetValue(idx, out var c) || DateTime.UtcNow - c.At > TimeSpan.FromSeconds(5))
                {
                    c = (NvmeHealthReader.Read(idx), DateTime.UtcNow);
                    _nvmeCache[idx] = c;
                }
                nvme = c.Health;
            }

            // LibreHardwareMonitor storage sensors (admin) matched by model name
            var lhm = LhmStorageSensors.Where(s => s.DeviceName.Contains(st.Model, StringComparison.OrdinalIgnoreCase) || st.Model.Contains(s.DeviceName, StringComparison.OrdinalIgnoreCase)).ToList();
            double? lhmTemp = lhm.FirstOrDefault(s => s.Kind == SensorKind.Temperature && s.Value.HasValue)?.Value;
            double? temp = nvme is not null && !double.IsNaN(nvme.TemperatureC) ? Math.Round(nvme.TemperatureC, 0) : lhmTemp;

            string source = nvme is not null ? "NVMe Health Log (Windows stornvme)" : lhm.Count > 0 ? "S.M.A.R.T. через LibreHardwareMonitor" : Elevation.IsElevated ? "Недоступно для этого устройства" : "S.M.A.R.T. для SATA доступен при запуске от имени администратора";
            string health = nvme is not null
                ? (nvme.CriticalWarning != 0 ? "Внимание" : nvme.AvailableSparePercent < nvme.AvailableSpareThreshold ? "Внимание" : "Исправен")
                : st.Health;

            result.Add(new PhysicalDiskSnapshot(
                idx, st.Model, st.Manufacturer, st.Bus, st.Media, st.Size, st.Firmware, health,
                temp,
                nvme?.PowerOnHours,
                inst is not null && r.TryGetValue(inst, out var rv) ? rv : 0,
                inst is not null && w.TryGetValue(inst, out var wv) ? wv : 0,
                inst is not null && t.TryGetValue(inst, out var tv) ? tv : 0,
                inst is not null && idle.TryGetValue(inst, out var iv) ? Math.Clamp(100 - iv, 0, 100) : 0,
                nvme?.MediaErrors,
                null,
                nvme,
                volumes,
                source));
        }
        return result;
    }

    private static List<DiskStatic> LoadStatic()
    {
        var list = new List<DiskStatic>();
        foreach (var o in SystemInventoryService.Query("SELECT DeviceId, FriendlyName, Model, Manufacturer, BusType, MediaType, Size, FirmwareVersion, HealthStatus, SerialNumber FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage"))
        {
            if (!int.TryParse(SystemInventoryService.Str(o, "DeviceId"), out var idx)) continue;
            var model = SystemInventoryService.Str(o, "FriendlyName");
            if (model == "") model = SystemInventoryService.Str(o, "Model");
            list.Add(new DiskStatic(
                idx, model, Vendor(model, SystemInventoryService.Str(o, "Manufacturer")),
                SystemInventoryService.Int(o, "BusType") switch { 1 => "SCSI", 3 => "ATA", 7 => "USB", 8 => "RAID", 10 => "SAS", 11 => "SATA", 12 => "SD", 14 => "Virtual", 15 => "File-backed", 16 => "Storage Spaces", 17 => "NVMe", _ => "—" },
                SystemInventoryService.Int(o, "MediaType") switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "—" },
                SystemInventoryService.Long(o, "Size"),
                SystemInventoryService.Str(o, "FirmwareVersion"),
                SystemInventoryService.Int(o, "HealthStatus") switch { 0 => "Исправен", 1 => "Внимание", 2 => "Неисправен", _ => "Неизвестно" },
                SystemInventoryService.Str(o, "SerialNumber").TrimEnd('.')));
        }
        return list;
    }

    private static string Vendor(string model, string manufacturer)
    {
        if (!string.IsNullOrWhiteSpace(manufacturer) && manufacturer != "(Standard disk drives)") return manufacturer;
        foreach (var v in new[] { "Samsung", "Kingston", "WD", "Western Digital", "Crucial", "Seagate", "Toshiba", "SK hynix", "Intel", "ADATA", "Corsair", "Micron", "Sabrent", "Lexar", "Transcend", "Netac", "Patriot", "Gigabyte" })
            if (model.Contains(v, StringComparison.OrdinalIgnoreCase)) return v;
        return "";
    }

    public void Dispose() => _pdh.Dispose();
}

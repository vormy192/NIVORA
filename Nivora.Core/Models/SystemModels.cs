namespace Nivora.Core.Models;

public sealed record CpuCoreSample(int Index, string Label, double LoadPercent, double? ClockMhz);

public sealed record CpuSnapshot(
    string Name,
    double TotalLoad,
    double? AverageClockMhz,
    double? MaxClockMhz,
    double? PackageTemperatureC,
    double? PackagePowerW,
    double? CoreVoltageV,
    bool? ThermalThrottling,
    double? PerformanceLimitPercent,
    IReadOnlyList<CpuCoreSample> Threads,
    IReadOnlyList<double?> CoreTemperaturesC,
    IReadOnlyList<double?> CoreClocksMhz);

public sealed record GpuEngineSample(string Name, double LoadPercent);

public sealed record GpuSnapshot(
    string Id,
    string Name,
    string Vendor,
    double? LoadPercent,
    double? TemperatureC,
    double? HotSpotC,
    double? CoreClockMhz,
    double? MemoryClockMhz,
    double? PowerW,
    double? FanRpm,
    double? FanPercent,
    double? VoltageV,
    long? VramTotalBytes,
    long? VramUsedBytes,
    double? MemoryControllerLoad,
    double? EncoderLoad,
    double? DecoderLoad,
    double? PcieRxBytesPerSec,
    double? PcieTxBytesPerSec,
    IReadOnlyList<GpuEngineSample> Engines,
    string Source)
{
    public long? VramFreeBytes => VramTotalBytes is long t && VramUsedBytes is long u ? Math.Max(0, t - u) : null;
    public double? VramPercent => VramTotalBytes is > 0 && VramUsedBytes is long u ? 100.0 * u / VramTotalBytes.Value : null;
}

public sealed record MemorySnapshot(
    long TotalBytes,
    long AvailableBytes,
    long CachedBytes,
    long CommittedBytes,
    long CommitLimitBytes,
    long PagedPoolBytes,
    long NonPagedPoolBytes,
    long? CompressedBytes,
    double? TemperatureC)
{
    public long UsedBytes => Math.Max(0, TotalBytes - AvailableBytes);
    public long FreeBytes => AvailableBytes; // free + standby, as Windows reports "available"
    public double UsedPercent => TotalBytes > 0 ? 100.0 * UsedBytes / TotalBytes : 0;
}

public sealed record MemoryModule(
    string Slot,
    string Manufacturer,
    string PartNumber,
    long CapacityBytes,
    int SpeedMts,
    int ConfiguredSpeedMts,
    string MemoryType,
    string FormFactor);

public sealed record VolumeSnapshot(string Root, string Label, string FileSystem, long TotalBytes, long FreeBytes, string DriveType)
{
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
    public double UsedPercent => TotalBytes > 0 ? 100.0 * UsedBytes / TotalBytes : 0;
}

public sealed record NvmeHealth(
    int CriticalWarning,
    double TemperatureC,
    int AvailableSparePercent,
    int AvailableSpareThreshold,
    int PercentageUsed,
    double DataReadBytes,
    double DataWrittenBytes,
    long PowerOnHours,
    long PowerCycles,
    long UnsafeShutdowns,
    long MediaErrors,
    long ErrorLogEntries);

public sealed record PhysicalDiskSnapshot(
    int Index,
    string Model,
    string Manufacturer,
    string BusType,
    string MediaType,
    long SizeBytes,
    string Firmware,
    string Health,
    double? TemperatureC,
    long? PowerOnHours,
    double ReadBytesPerSec,
    double WriteBytesPerSec,
    double Iops,
    double ActiveTimePercent,
    long? ReadErrors,
    long? WriteErrors,
    NvmeHealth? Nvme,
    IReadOnlyList<VolumeSnapshot> Volumes,
    string HealthSource);

public sealed record NetworkInterfaceSnapshot(
    string Id,
    string Name,
    string Description,
    string Manufacturer,
    string AdapterType,
    string Status,
    long LinkSpeedMbps,
    long BytesReceivedTotal,
    long BytesSentTotal,
    double DownloadBytesPerSec,
    double UploadBytesPerSec,
    long PacketsDiscarded,
    long PacketErrors,
    string Ipv4,
    string MacAddress);

public sealed record InventoryDevice(string Group, string Name, string Manufacturer, string Status, string DeviceId, IReadOnlyDictionary<string, string> Details);

public sealed record SystemInfo(
    string ComputerName,
    string OsName,
    string OsBuild,
    TimeSpan Uptime,
    string CpuName,
    string CpuManufacturer,
    string CpuArchitecture,
    int PhysicalCores,
    int LogicalProcessors,
    double BaseClockMhz,
    double MaxClockMhz,
    string BoardManufacturer,
    string BoardModel,
    string BiosVendor,
    string BiosVersion,
    string BiosDate,
    string Chipset,
    IReadOnlyList<MemoryModule> MemoryModules,
    IReadOnlyList<GpuAdapterInfo> GpuAdapters,
    IReadOnlyList<InventoryDevice> Devices);

public sealed record GpuAdapterInfo(string Name, string Vendor, string DriverVersion, string DriverDate, long? DedicatedMemoryBytes, string VideoProcessor, string Resolution, string PnpDeviceId);

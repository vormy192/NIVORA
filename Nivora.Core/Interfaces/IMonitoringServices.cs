using Nivora.Core.Models;

namespace Nivora.Core.Interfaces;

public interface IHardwareMonitorProvider : IDisposable
{
    IReadOnlyList<HardwareComponent> DiscoverHardware();
    IReadOnlyList<SensorReading> PollSensors();
    string ProviderName { get; }
}

public interface IProcessMonitorProvider
{
    IReadOnlyList<ProcessInfo> GetProcesses();
    OperationResult TryTerminateProcess(int pid, bool userConfirmed);
}

public interface INetworkMonitor
{
    IReadOnlyList<NetworkInterfaceSnapshot> PollInterfaces();
}

public interface IStorageMonitor
{
    IReadOnlyList<PhysicalDiskSnapshot> PollDisks();
}

public interface IWindowsServicesProvider
{
    IReadOnlyList<ServiceInfo> GetServices();
}

public interface IStartupMonitor
{
    IReadOnlyList<StartupEntry> GetEntries();
    OperationResult SetEntryEnabled(StartupEntry entry, bool enabled, bool userConfirmed);
}

public interface IReportExporter
{
    string SerializeSensorsCsv(IEnumerable<SensorReading> sensors);
    string SerializeProcessesCsv(IEnumerable<ProcessInfo> processes);
    Task ExportSensorsCsvAsync(string filePath, IEnumerable<SensorReading> sensors, CancellationToken ct = default);
}

public interface ISettingsService
{
    NivoraSettings Load();
    void Save(NivoraSettings settings);
    NivoraSettings Reset();
}

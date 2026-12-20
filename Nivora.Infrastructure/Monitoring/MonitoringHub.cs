using System.Diagnostics;
using Nivora.Core.Enums;
using Nivora.Core.Models;
using Nivora.Core.Monitoring;
using Nivora.Infrastructure.Cpu;
using Nivora.Infrastructure.Gpu;
using Nivora.Infrastructure.Hardware;
using Nivora.Infrastructure.Memory;
using Nivora.Infrastructure.Network;
using Nivora.Infrastructure.Processes;
using Nivora.Infrastructure.Storage;
using Nivora.Infrastructure.Windows;

namespace Nivora.Infrastructure.Monitoring;

public sealed record SensorFrame(
    DateTime Time,
    CpuSnapshot? Cpu,
    IReadOnlyList<GpuSnapshot> Gpus,
    MemorySnapshot? Memory,
    IReadOnlyList<SensorReading> Sensors,
    TimeSpan PollDuration);

public sealed record IoFrame(DateTime Time, IReadOnlyList<NetworkInterfaceSnapshot> Network, IReadOnlyList<PhysicalDiskSnapshot> Disks);

public sealed record ProcessFrame(DateTime Time, IReadOnlyList<ProcessInfo> Processes);

/// <summary>
/// Owns every data source and runs three independent polling loops on background threads:
/// sensors (CPU/GPU/RAM/hardware), I/O (network + disks) and processes. Every loop is guarded:
/// a failing source produces an error status but never stops the others.
/// </summary>
public sealed class MonitoringHub : IDisposable
{
    private readonly LibreHardwareMonitorProvider _lhm = new();
    private readonly SensorRegistry _registry = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _loops = [];
    private CpuMonitor? _cpu;
    private GpuMonitor? _gpu;
    private MemoryMonitor? _memory;
    private StorageMonitoringService? _storage;
    private readonly NetworkMonitoringService _network = new();
    private readonly ProcessMonitoringService _processes = new();
    private SensorPollingService? _polling;
    private volatile bool _started;

    public MonitoringHub(MetricHistory history)
    {
        History = history;
        Access = _lhm.Access;
    }

    public MetricHistory History { get; }
    public SensorAccessInfo Access { get; }
    public SystemInfo? System { get; private set; }
    public IReadOnlyList<HardwareComponent> Hardware { get; private set; } = [];
    public SensorFrame? LastSensors { get; private set; }
    public IoFrame? LastIo { get; private set; }
    public ProcessFrame? LastProcesses { get; private set; }
    public ProcessMonitoringService Processes => _processes;
    public string? LastError { get; private set; }

    public int SensorIntervalMs { get; set; } = 1000;
    public int IoIntervalMs { get; set; } = 1000;
    public int ProcessIntervalMs { get; set; } = 2000;
    /// <summary>When nobody looks at process data, the loop slows down to save CPU.</summary>
    public bool ProcessesVisible { get; set; } = true;
    public Func<string, bool> CategoryEnabled { get; set; } = _ => true;

    public event Action<SystemInfo>? InventoryReady;
    public event Action<SensorFrame>? SensorsUpdated;
    public event Action<IoFrame>? IoUpdated;
    public event Action<ProcessFrame>? ProcessesUpdated;

    public void Start()
    {
        if (_started) return;
        _started = true;
        var ct = _cts.Token;

        // Inventory (WMI) runs once; the GPU adapter list feeds VRAM totals.
        _loops.Add(Task.Factory.StartNew(() =>
        {
            try
            {
                var info = new SystemInventoryService().Collect();
                System = info;
                InventoryReady?.Invoke(info);
            }
            catch (Exception ex) { LastError = ex.Message; }
        }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default));

        _loops.Add(Task.Factory.StartNew(() => SensorLoop(ct), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default));
        _loops.Add(Task.Factory.StartNew(() => IoLoop(ct), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default));
        _loops.Add(Task.Factory.StartNew(() => ProcessLoop(ct), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default));
    }

    private void SensorLoop(CancellationToken ct)
    {
        try
        {
            _cpu = new CpuMonitor();
            _gpu = new GpuMonitor();
            _memory = new MemoryMonitor();
            _processes.GpuUsageProvider = () => _gpu?.PerProcess ?? new Dictionary<int, (double, long)>();
            _lhm.Configure(CategoryEnabled);
            Hardware = new HardwareDiscoveryService(_lhm).DiscoverAll();
            _polling = new SensorPollingService(_lhm);
        }
        catch (Exception ex) { LastError = ex.Message; }

        while (!ct.IsCancellationRequested)
        {
            var sw = Stopwatch.StartNew();
            try { PollSensorsOnce(); }
            catch (Exception ex) { LastError = ex.Message; }
            Sleep(SensorIntervalMs - (int)sw.ElapsedMilliseconds, ct);
        }
    }

    private void PollSensorsOnce()
    {
        var sw = Stopwatch.StartNew();
        var now = DateTime.Now;
        var nowUtc = DateTimeOffset.UtcNow;
        IReadOnlyList<SensorReading> lhm = [];
        try { lhm = _polling?.PollOnce() ?? []; } catch (Exception ex) { LastError = ex.Message; }

        CpuSnapshot? cpu = null;
        var derived = new List<SensorReading>();
        try
        {
            if (_cpu is not null)
            {
                var (snap, d) = _cpu.Sample(lhm, System?.CpuName ?? lhm.FirstOrDefault(s => s.Category == SensorCategory.Cpu)?.DeviceName ?? "CPU", nowUtc);
                cpu = snap;
                derived.AddRange(d);
            }
        }
        catch (Exception ex) { LastError = ex.Message; }

        IReadOnlyList<GpuSnapshot> gpus = [];
        try { gpus = _gpu?.Sample(lhm, System?.GpuAdapters ?? []) ?? []; } catch (Exception ex) { LastError = ex.Message; }
        foreach (var g in gpus)
        {
            foreach (var e in g.Engines)
                derived.Add(new SensorReading($"pdh/gpu/{g.Id}/engine/{e.Name}", $"Движок: {e.Name}", SensorCategory.Gpu, g.Name, e.LoadPercent, "%", "Windows PDH", null, null, nowUtc, SensorStatus.Available, null, SensorKind.Load, g.Id));
        }

        MemorySnapshot? mem = null;
        try { mem = _memory?.Sample(lhm, _processes.CompressedMemoryBytes); } catch (Exception ex) { LastError = ex.Message; }
        if (mem is not null)
        {
            derived.Add(new SensorReading("win/ram/used", "Используется", SensorCategory.Ram, "Оперативная память", Math.Round(mem.UsedBytes / 1073741824.0, 2), "GB", "Windows API", null, null, nowUtc, SensorStatus.Available, null, SensorKind.Data, "win/ram"));
            derived.Add(new SensorReading("win/ram/load", "Загрузка памяти", SensorCategory.Ram, "Оперативная память", Math.Round(mem.UsedPercent, 1), "%", "Windows API", null, null, nowUtc, SensorStatus.Available, null, SensorKind.Load, "win/ram"));
            derived.Add(new SensorReading("win/ram/commit", "Выделено (commit)", SensorCategory.Ram, "Оперативная память", Math.Round(mem.CommittedBytes / 1073741824.0, 2), "GB", "Windows API", null, null, nowUtc, SensorStatus.Available, null, SensorKind.Data, "win/ram"));
        }

        _registry.Apply(lhm.Where(s => !(s.Category == SensorCategory.Ram && s.Kind is SensorKind.Data or SensorKind.Load && s.Source == "LibreHardwareMonitor" && s.DeviceName.Contains("Virtual", StringComparison.OrdinalIgnoreCase))));
        _registry.Apply(derived);
        var sensors = _registry.Snapshot(nowUtc, TimeSpan.FromMilliseconds(Math.Max(5000, SensorIntervalMs * 5)));

        // History
        if (cpu is not null)
        {
            History.Record("cpu.load", "Загрузка CPU", "%", now, cpu.TotalLoad);
            History.Record("cpu.clock", "Частота CPU", "MHz", now, cpu.AverageClockMhz);
            History.Record("cpu.temp", "Температура CPU", "°C", now, cpu.PackageTemperatureC);
            History.Record("cpu.power", "Мощность CPU", "W", now, cpu.PackagePowerW);
        }
        for (int i = 0; i < gpus.Count; i++)
        {
            var g = gpus[i];
            string p = i == 0 ? "gpu" : $"gpu{i}";
            string suffix = gpus.Count > 1 ? $" ({g.Name})" : "";
            History.Record($"{p}.load", "Загрузка GPU" + suffix, "%", now, g.LoadPercent);
            History.Record($"{p}.temp", "Температура GPU" + suffix, "°C", now, g.TemperatureC);
            History.Record($"{p}.clock", "Частота GPU" + suffix, "MHz", now, g.CoreClockMhz);
            History.Record($"{p}.vram", "Видеопамять" + suffix, "%", now, g.VramPercent);
            History.Record($"{p}.vramUsed", "Видеопамять, занято" + suffix, "GB", now, g.VramUsedBytes / 1073741824.0);
            History.Record($"{p}.power", "Мощность GPU" + suffix, "W", now, g.PowerW);
            History.Record($"{p}.fan", "Вентилятор GPU" + suffix, "RPM", now, g.FanRpm);
        }
        if (mem is not null)
        {
            History.Record("ram.load", "Загрузка RAM", "%", now, mem.UsedPercent);
            History.Record("ram.used", "RAM, занято", "GB", now, mem.UsedBytes / 1073741824.0);
        }
        foreach (var s in sensors)
        {
            if (s.Status != SensorStatus.Available || s.Value is not double v) continue;
            if (s.Kind is SensorKind.Fan) History.Record("fan:" + s.Id, $"{s.Name} · {s.DeviceName}", "RPM", now, v);
            else if (s.Kind is SensorKind.Temperature && s.Category is SensorCategory.Motherboard or SensorCategory.Storage or SensorCategory.Cooling)
                History.Record("temp:" + s.Id, $"{s.Name} · {s.DeviceName}", "°C", now, v);
        }

        var frame = new SensorFrame(now, cpu, gpus, mem, sensors, sw.Elapsed);
        LastSensors = frame;
        SensorsUpdated?.Invoke(frame);
    }

    private void IoLoop(CancellationToken ct)
    {
        try { _storage = new StorageMonitoringService(); } catch (Exception ex) { LastError = ex.Message; }
        while (!ct.IsCancellationRequested)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var now = DateTime.Now;
                IReadOnlyList<NetworkInterfaceSnapshot> net = [];
                IReadOnlyList<PhysicalDiskSnapshot> disks = [];
                try { net = _network.PollInterfaces(); } catch (Exception ex) { LastError = ex.Message; }
                try
                {
                    if (_storage is not null)
                    {
                        _storage.LhmStorageSensors = LastSensors?.Sensors.Where(s => s.Category == SensorCategory.Storage).ToList() ?? [];
                        disks = _storage.PollDisks();
                    }
                }
                catch (Exception ex) { LastError = ex.Message; }

                History.Record("net.down", "Сеть: приём", "B/s", now, net.Sum(n => n.DownloadBytesPerSec));
                History.Record("net.up", "Сеть: отдача", "B/s", now, net.Sum(n => n.UploadBytesPerSec));
                foreach (var n in net)
                {
                    History.Record($"net:{n.Id}:down", $"{n.Name}: приём", "B/s", now, n.DownloadBytesPerSec);
                    History.Record($"net:{n.Id}:up", $"{n.Name}: отдача", "B/s", now, n.UploadBytesPerSec);
                }
                History.Record("disk.read", "Диски: чтение", "B/s", now, disks.Sum(d => d.ReadBytesPerSec));
                History.Record("disk.write", "Диски: запись", "B/s", now, disks.Sum(d => d.WriteBytesPerSec));
                History.Record("disk.active", "Диски: активность", "%", now, disks.Count > 0 ? disks.Max(d => d.ActiveTimePercent) : null);
                foreach (var d in disks)
                {
                    History.Record($"disk{d.Index}.read", $"{d.Model}: чтение", "B/s", now, d.ReadBytesPerSec);
                    History.Record($"disk{d.Index}.write", $"{d.Model}: запись", "B/s", now, d.WriteBytesPerSec);
                    History.Record($"disk{d.Index}.temp", $"{d.Model}: температура", "°C", now, d.TemperatureC);
                }

                var frame = new IoFrame(now, net, disks);
                LastIo = frame;
                IoUpdated?.Invoke(frame);
            }
            catch (Exception ex) { LastError = ex.Message; }
            Sleep(IoIntervalMs - (int)sw.ElapsedMilliseconds, ct);
        }
    }

    private void ProcessLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var list = _processes.GetProcesses();
                var frame = new ProcessFrame(DateTime.Now, list);
                LastProcesses = frame;
                ProcessesUpdated?.Invoke(frame);
            }
            catch (Exception ex) { LastError = ex.Message; }
            int interval = ProcessesVisible ? ProcessIntervalMs : Math.Max(ProcessIntervalMs, 5000);
            Sleep(interval - (int)sw.ElapsedMilliseconds, ct);
        }
    }

    /// <summary>Forces an immediate process refresh (Refresh button / after End Task).</summary>
    public void RefreshProcessesNow()
    {
        Task.Run(() =>
        {
            try
            {
                lock (_processes)
                {
                    var list = _processes.GetProcesses();
                    var frame = new ProcessFrame(DateTime.Now, list);
                    LastProcesses = frame;
                    ProcessesUpdated?.Invoke(frame);
                }
            }
            catch (Exception ex) { LastError = ex.Message; }
        });
    }

    private static void Sleep(int ms, CancellationToken ct)
    {
        if (ms < 50) ms = 50;
        ct.WaitHandle.WaitOne(ms);
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { Task.WaitAll(_loops.ToArray(), 3000); } catch { }
        _lhm.Dispose();
        _cpu?.Dispose();
        _gpu?.Dispose();
        _memory?.Dispose();
        _storage?.Dispose();
        _cts.Dispose();
    }
}

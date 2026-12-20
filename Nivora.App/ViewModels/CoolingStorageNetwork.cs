using System.Collections.ObjectModel;
using System.Windows.Media;
using Nivora.App.Controls;
using Nivora.App.Services;
using Nivora.Core.Enums;
using Nivora.Core.Models;
using Nivora.Infrastructure.Monitoring;

namespace Nivora.App.ViewModels;

// ═══════════════════════════════ Cooling ═══════════════════════════════

public sealed class FanItem : ObservableObject
{
    private string _rpm = "—", _control = "", _status = "";
    private double _percent;
    public FanItem(string id, string name, string device, string kind) { Id = id; Name = name; Device = device; Kind = kind; }
    public string Id { get; }
    public string Name { get; }
    public string Device { get; }
    public string Kind { get; }
    public string Rpm { get => _rpm; set => Set(ref _rpm, value); }
    public string Control { get => _control; set => Set(ref _control, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public double Percent { get => _percent; set => Set(ref _percent, value); }
}

/// <summary>Read-only cooling overview. NIVORA never controls fans or pumps.</summary>
public sealed class CoolingViewModel : PageViewModel, ISensorConsumer
{
    private readonly AppServices _svc;
    private bool _hasBoardFans;
    private int _fanCount;

    public CoolingViewModel(AppServices svc)
        : base("cooling", "Охлаждение", "冷却", "冷却 · ОХЛАЖДЕНИЕ", "Вентиляторы, помпы СЖО и температуры — только чтение")
    {
        _svc = svc;
        FanChart = new ChartModel(ValueFormat.Rpm, HistoryRange.FiveMinutes);
        TempChart = new ChartModel(ValueFormat.Celsius, HistoryRange.FiveMinutes);
        TempChart.Add("cpu.temp", "CPU", "SeriesCpuBrush", svc.History);
        TempChart.Add("gpu.temp", "GPU", "SeriesGpuBrush", svc.History);
    }

    public ObservableCollection<FanItem> Fans { get; } = [];
    public ObservableCollection<TempItem> Temps { get; } = [];
    public ChartModel FanChart { get; }
    public ChartModel TempChart { get; }
    public bool HasBoardFans { get => _hasBoardFans; private set => Set(ref _hasBoardFans, value); }
    public int FanCount { get => _fanCount; private set => Set(ref _fanCount, value); }
    public string BoardFansHint => _svc.Hub.Access.FullAccess
        ? "Вентиляторы материнской платы не найдены: контроллер этой платы не поддерживается или вентиляторы подключены к хабу без телеметрии."
        : "Обороты вентиляторов корпуса, процессорного кулера и помпы СЖО читаются через контроллер Super I/O материнской платы. Для этого нужны права администратора и установленный пользователем драйвер PawnIO. Видеокарта сообщает свои обороты сама — они показаны ниже.";
    public string SafetyNote => "NIVORA не управляет вентиляторами и помпами: изменение оборотов без отдельной безопасной реализации может привести к перегреву.";

    public void OnSensors(SensorFrame f)
    {
        var s = _svc.Settings;
        var fans = f.Sensors.Where(x => x.Kind is SensorKind.Fan or SensorKind.Flow && x.Status is SensorStatus.Available or SensorStatus.StaleData).ToList();
        var controls = f.Sensors.Where(x => x.Kind == SensorKind.Control && x.Value.HasValue).ToList();
        HasBoardFans = fans.Any(x => x.Category is SensorCategory.Cooling or SensorCategory.Motherboard);
        FanCount = fans.Count;
        CollectionSync.Sync(Fans, fans, x => x.Id, i => i.Id, x =>
        {
            bool pump = x.Name.Contains("Pump", StringComparison.OrdinalIgnoreCase) || x.Name.Contains("AIO", StringComparison.OrdinalIgnoreCase);
            string kind = x.Kind == SensorKind.Flow ? "Поток СЖО" : pump ? "Помпа" : x.Category == SensorCategory.Gpu ? "Вентилятор GPU" : "Вентилятор";
            return new FanItem(x.Id, x.Name, x.DeviceName, kind);
        }, (i, x) =>
        {
            i.Rpm = x.Kind == SensorKind.Flow ? $"{x.Value:0.0} л/ч" : Fmt.Rpm(x.Value);
            var ctl = controls.FirstOrDefault(c => c.HardwareId == x.HardwareId && c.Name.Replace("Control", "").Trim() == x.Name.Trim()) ??
                      controls.FirstOrDefault(c => c.HardwareId == x.HardwareId);
            i.Control = ctl?.Value is double pct ? $"Управляющий сигнал {pct:0}%" : "";
            i.Percent = ctl?.Value ?? Math.Clamp((x.Value ?? 0) / 30.0, 0, 100);
            i.Status = x.Status == SensorStatus.StaleData ? "Устаревшие данные" : x.Value == 0 ? "Остановлен (режим тишины или не подключён)" : "Вращается";
        });
        foreach (var fan in fans)
        {
            string key = "fan:" + fan.Id;
            if (FanChart.Series.All(c => c.Key != key))
                FanChart.Add(key, $"{fan.Name} · {fan.DeviceName}", SeriesPalette.At(FanChart.Series.Count), _svc.History);
        }

        var temps = new List<(string Id, string Name, double? V, double W, double C)>();
        if (f.Cpu is { } cpu) temps.Add(("cpu", "Процессор (пакет)", cpu.PackageTemperatureC, s.CpuTempWarningC, s.CpuTempCriticalC));
        foreach (var g in f.Gpus)
        {
            temps.Add(("gpu" + g.Id, g.Name, g.TemperatureC, s.GpuTempWarningC, s.GpuTempCriticalC));
            if (g.HotSpotC.HasValue) temps.Add(("gpuhs" + g.Id, g.Name + " · горячая точка", g.HotSpotC, s.GpuTempWarningC + 10, s.GpuTempCriticalC + 10));
        }
        foreach (var t in f.Sensors.Where(x => x.Kind == SensorKind.Temperature && x.Status == SensorStatus.Available && x.Category is SensorCategory.Motherboard or SensorCategory.Cooling or SensorCategory.Storage or SensorCategory.Ram))
            temps.Add((t.Id, $"{t.Name} · {t.DeviceName}", t.Value, t.Category == SensorCategory.Storage ? s.DiskTempWarningC : 70, t.Category == SensorCategory.Storage ? s.DiskTempCriticalC : 85));
        if (_svc.Hub.LastIo is { } io)
            foreach (var d in io.Disks.Where(d => d.TemperatureC.HasValue && d.Nvme is not null))
                temps.Add(("nvme" + d.Index, d.Model, d.TemperatureC, s.DiskTempWarningC, s.DiskTempCriticalC));

        CollectionSync.Sync(Temps, temps, t => t.Id, t => t.Id, t => new TempItem(t.Id, t.Name), (item, t) =>
        {
            item.Value = t.V is null ? (t.Id == "cpu" ? "— · " + MissingReason.For(_svc.Hub.Access) : "—") : Fmt.Temp(t.V);
            item.Level = Levels.Temp(t.V, t.W, t.C);
            item.Bar = t.V is double v ? Math.Clamp(v / t.C * 100, 0, 100) : 0;
        });
    }
}

// ═══════════════════════════════ Storage ═══════════════════════════════

public sealed class VolumeItem
{
    public VolumeItem(VolumeSnapshot v)
    {
        Root = v.Root.TrimEnd('\\');
        Label = string.IsNullOrWhiteSpace(v.Label) ? "Локальный диск" : v.Label;
        FileSystem = v.FileSystem;
        UsedPercent = v.UsedPercent;
        Text = $"{Fmt.Gb(v.FreeBytes)} свободно из {Fmt.Gb(v.TotalBytes)}";
    }
    public string Root { get; }
    public string Label { get; }
    public string FileSystem { get; }
    public double UsedPercent { get; }
    public string Text { get; }
    public int Level => UsedPercent >= 95 ? 2 : UsedPercent >= 85 ? 1 : 0;
}

public sealed class DiskCard : ObservableObject
{
    private string _health = "", _temp = "—", _read = "—", _write = "—", _iops = "—", _active = "—", _source = "";
    private int _healthLevel, _tempLevel = -1;
    private double _activeValue;
    private IReadOnlyList<VolumeItem> _volumes = [];

    public DiskCard(PhysicalDiskSnapshot d, Core.Monitoring.MetricHistory history)
    {
        Index = d.Index;
        Model = d.Model;
        Subtitle = $"{d.Manufacturer} · {d.BusType} {d.MediaType} · {Fmt.Gb(d.SizeBytes)}".Trim(' ', '·');
        Chart = new ChartModel(ValueFormat.BytesPerSec, Core.Enums.HistoryRange.FiveMinutes);
        Chart.Add($"disk{d.Index}.read", "Чтение", "SeriesNetDownBrush", history);
        Chart.Add($"disk{d.Index}.write", "Запись", "SeriesDiskBrush", history);
    }

    public int Index { get; }
    public string Model { get; }
    public string Subtitle { get; }
    public ChartModel Chart { get; }
    public ObservableCollection<KeyValue> Details { get; } = [];
    public string Health { get => _health; set => Set(ref _health, value); }
    public int HealthLevel { get => _healthLevel; set => Set(ref _healthLevel, value); }
    public string Temp { get => _temp; set => Set(ref _temp, value); }
    public int TempLevel { get => _tempLevel; set => Set(ref _tempLevel, value); }
    public string Read { get => _read; set => Set(ref _read, value); }
    public string Write { get => _write; set => Set(ref _write, value); }
    public string Iops { get => _iops; set => Set(ref _iops, value); }
    public string Active { get => _active; set => Set(ref _active, value); }
    public double ActiveValue { get => _activeValue; set => Set(ref _activeValue, value); }
    public string Source { get => _source; set => Set(ref _source, value); }
    public IReadOnlyList<VolumeItem> Volumes { get => _volumes; set => Set(ref _volumes, value); }

    public void SetDetail(string key, string value)
    {
        var kv = Details.FirstOrDefault(k => k.Key == key);
        if (kv is null) Details.Add(new KeyValue(key, value)); else kv.Value = value;
    }
}

public sealed class StorageViewModel : PageViewModel, IIoConsumer
{
    private readonly AppServices _svc;
    public StorageViewModel(AppServices svc)
        : base("storage", "Накопители", "記憶", "記憶 · НАКОПИТЕЛИ", "Здоровье, SMART / NVMe, температура и активность дисков")
    {
        _svc = svc;
        TotalChart = new ChartModel(ValueFormat.BytesPerSec, HistoryRange.FiveMinutes);
        TotalChart.Add("disk.read", "Чтение", "SeriesNetDownBrush", svc.History);
        TotalChart.Add("disk.write", "Запись", "SeriesDiskBrush", svc.History);
    }

    public ObservableCollection<DiskCard> Disks { get; } = [];
    public ChartModel TotalChart { get; }
    public string SmartNote => _svc.Hub.Access.IsElevated
        ? "NVMe-диски читаются через журнал здоровья NVMe, SATA-диски — через S.M.A.R.T. (LibreHardwareMonitor)."
        : "NVMe-диски: журнал здоровья читается без прав администратора. Атрибуты S.M.A.R.T. SATA-дисков доступны только при запуске от имени администратора.";

    public void OnIo(IoFrame f)
    {
        var s = _svc.Settings;
        CollectionSync.Sync(Disks, f.Disks, d => d.Index.ToString(), c => c.Index.ToString(), d => new DiskCard(d, _svc.History), (c, d) =>
        {
            c.Health = d.Health;
            c.HealthLevel = d.Health switch { "Исправен" => 0, "Внимание" => 1, "Неисправен" => 2, _ => -1 };
            c.Temp = Fmt.Temp(d.TemperatureC);
            c.TempLevel = Levels.Temp(d.TemperatureC, s.DiskTempWarningC, s.DiskTempCriticalC);
            c.Read = Fmt.Rate(d.ReadBytesPerSec);
            c.Write = Fmt.Rate(d.WriteBytesPerSec);
            c.Iops = d.Iops.ToString("0", Fmt.Ru);
            c.Active = Fmt.Percent(d.ActiveTimePercent);
            c.ActiveValue = d.ActiveTimePercent;
            c.Source = d.HealthSource;
            if (c.Volumes.Count != d.Volumes.Count || c.Volumes.Zip(d.Volumes).Any(p => Math.Abs(p.First.UsedPercent - p.Second.UsedPercent) > 0.05))
                c.Volumes = d.Volumes.Select(v => new VolumeItem(v)).ToList();

            c.SetDetail("Прошивка", string.IsNullOrEmpty(d.Firmware) ? "—" : d.Firmware);
            c.SetDetail("Время работы", d.PowerOnHours is long h ? $"{h:N0} ч ({h / 24.0:N0} дн.)" : "—");
            if (d.Nvme is { } n)
            {
                c.SetDetail("Ресурс израсходован", $"{n.PercentageUsed}%");
                c.SetDetail("Резервные блоки", $"{n.AvailableSparePercent}% (порог {n.AvailableSpareThreshold}%)");
                c.SetDetail("Прочитано всего", Fmt.Bytes(n.DataReadBytes, 2));
                c.SetDetail("Записано всего", Fmt.Bytes(n.DataWrittenBytes, 2));
                c.SetDetail("Включений", n.PowerCycles.ToString("N0", Fmt.Ru));
                c.SetDetail("Небезопасных отключений", n.UnsafeShutdowns.ToString("N0", Fmt.Ru));
                c.SetDetail("Ошибки носителя", n.MediaErrors.ToString("N0", Fmt.Ru));
                c.SetDetail("Записей в журнале ошибок", n.ErrorLogEntries.ToString("N0", Fmt.Ru));
                c.SetDetail("Критические предупреждения", n.CriticalWarning == 0 ? "Нет" : $"Да (код 0x{n.CriticalWarning:X2})");
            }
            else
            {
                var smart = f.Disks.Count > 0 ? _svc.Hub.LastSensors?.Sensors.Where(x => x.Category == SensorCategory.Storage && x.DeviceName.Contains(d.Model, StringComparison.OrdinalIgnoreCase) && x.Value.HasValue).ToList() : null;
                if (smart is { Count: > 0 })
                    foreach (var x in smart.Take(10)) c.SetDetail(x.Name, SensorRow.Format(x.Value!.Value, x.Unit));
                else
                    c.SetDetail("S.M.A.R.T.", _svc.Hub.Access.IsElevated ? "Недоступен для этого устройства" : "Нужны права администратора");
            }
        });
    }
}

// ═══════════════════════════════ Network ═══════════════════════════════

public sealed class AdapterCard : ObservableObject
{
    private string _down = "—", _up = "—", _received = "—", _sent = "—", _errors = "—", _status = "";
    public AdapterCard(NetworkInterfaceSnapshot n, Core.Monitoring.MetricHistory history, int index)
    {
        Id = n.Id;
        Name = n.Name;
        Description = n.Description;
        Type = n.AdapterType;
        Info = $"{n.AdapterType} · {(n.LinkSpeedMbps >= 1000 ? (n.LinkSpeedMbps / 1000.0).ToString("0.#", Fmt.Ru) + " Гбит/с" : n.LinkSpeedMbps + " Мбит/с")}";
        Ip = string.IsNullOrEmpty(n.Ipv4) ? "—" : n.Ipv4;
        Mac = string.IsNullOrEmpty(n.MacAddress) ? "—" : n.MacAddress;
        Vendor = string.IsNullOrEmpty(n.Manufacturer) ? "—" : n.Manufacturer;
        Chart = new ChartModel(ValueFormat.BytesPerSec, HistoryRange.FiveMinutes);
        Chart.Add($"net:{n.Id}:down", "Приём", "SeriesNetDownBrush", history);
        Chart.Add($"net:{n.Id}:up", "Отдача", "SeriesNetUpBrush", history);
    }
    public string Id { get; }
    public string Name { get; }
    public string Description { get; }
    public string Type { get; }
    public string Info { get; }
    public string Ip { get; }
    public string Mac { get; }
    public string Vendor { get; }
    public ChartModel Chart { get; }
    public string Down { get => _down; set => Set(ref _down, value); }
    public string Up { get => _up; set => Set(ref _up, value); }
    public string Received { get => _received; set => Set(ref _received, value); }
    public string Sent { get => _sent; set => Set(ref _sent, value); }
    public string Errors { get => _errors; set => Set(ref _errors, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
}

public sealed class NetProcess : ObservableObject
{
    private int _connections;
    public NetProcess(string key, string name, int pid, ImageSource? icon) { Key = key; Name = name; Pid = pid; Icon = icon; }
    public string Key { get; }
    public string Name { get; }
    public int Pid { get; }
    public ImageSource? Icon { get; }
    public int Connections { get => _connections; set => Set(ref _connections, value); }
}

public sealed class NetworkViewModel : PageViewModel, IIoConsumer, IProcessConsumer
{
    private readonly AppServices _svc;
    private string _down = "—", _up = "—";

    public NetworkViewModel(AppServices svc)
        : base("network", "Сеть", "通信", "通信 · СЕТЬ", "Трафик по каждому адаптеру и сетевые подключения процессов")
    {
        _svc = svc;
        TotalChart = new ChartModel(ValueFormat.BytesPerSec, HistoryRange.FiveMinutes);
        TotalChart.Add("net.down", "Приём", "SeriesNetDownBrush", svc.History);
        TotalChart.Add("net.up", "Отдача", "SeriesNetUpBrush", svc.History);
        OpenProcessCommand = new RelayCommand(p => { if (p is NetProcess np) Ui.Navigate("processes", np.Pid); });
    }

    public ObservableCollection<AdapterCard> Adapters { get; } = [];
    public ObservableCollection<NetProcess> Processes { get; } = [];
    public ChartModel TotalChart { get; }
    public RelayCommand OpenProcessCommand { get; }
    public string Down { get => _down; private set => Set(ref _down, value); }
    public string Up { get => _up; private set => Set(ref _up, value); }
    public string AttributionNote => "Скорость по процессам Windows отдаёт только через трассировку ETW с правами администратора, поэтому здесь показано число открытых TCP/UDP-подключений каждого процесса — это точные данные, а не оценка трафика.";

    public void OnIo(IoFrame f)
    {
        Down = Fmt.Rate(f.Network.Sum(n => n.DownloadBytesPerSec));
        Up = Fmt.Rate(f.Network.Sum(n => n.UploadBytesPerSec));
        int i = 0;
        CollectionSync.Sync(Adapters, f.Network, n => n.Id, a => a.Id, n => new AdapterCard(n, _svc.History, i++), (a, n) =>
        {
            a.Down = Fmt.Rate(n.DownloadBytesPerSec);
            a.Up = Fmt.Rate(n.UploadBytesPerSec);
            a.Received = Fmt.Bytes(n.BytesReceivedTotal);
            a.Sent = Fmt.Bytes(n.BytesSentTotal);
            a.Errors = $"{n.PacketErrors:N0} ошибок · {n.PacketsDiscarded:N0} отброшено";
            a.Status = n.Status;
        });
    }

    public void OnProcesses(ProcessFrame f)
    {
        var top = f.Processes.Where(p => (p.NetworkConnections ?? 0) > 0 && p.Pid > 4).OrderByDescending(p => p.NetworkConnections).Take(14).ToList();
        CollectionSync.Sync(Processes, top, p => p.Key, n => n.Key, p => new NetProcess(p.Key, p.Name, p.Pid, IconCache.Get(p.ExecutablePath)), (n, p) => n.Connections = p.NetworkConnections ?? 0);
    }
}

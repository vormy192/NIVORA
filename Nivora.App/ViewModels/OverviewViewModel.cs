using System.Collections.ObjectModel;
using System.Windows.Media;
using Nivora.App.Services;
using Nivora.Core.Enums;
using Nivora.Core.Models;
using Nivora.Infrastructure.Monitoring;

namespace Nivora.App.ViewModels;

public sealed class TileOption : ObservableObject
{
    private readonly NivoraSettings _settings;
    private readonly Action _save;
    public TileOption(string key, string title, NivoraSettings settings, Action save)
    {
        Key = key;
        Title = title;
        _settings = settings;
        _save = save;
    }
    public string Key { get; }
    public string Title { get; }
    public bool IsVisible
    {
        get => _settings.IsTileVisible(Key);
        set
        {
            _settings.DashboardTiles[Key] = value;
            OnPropertyChanged();
            _save();
        }
    }
}

public sealed class TempItem : ObservableObject
{
    private string _value = "—";
    private int _level = -1;
    private double _bar;
    public TempItem(string id, string name) { Id = id; Name = name; }
    public string Id { get; }
    public string Name { get; }
    public string Value { get => _value; set => Set(ref _value, value); }
    public int Level { get => _level; set => Set(ref _level, value); }
    public double Bar { get => _bar; set => Set(ref _bar, value); }
}

public sealed class DiskMini : ObservableObject
{
    private string _temp = "—", _active = "—", _volumes = "", _io = "";
    private double _used;
    public DiskMini(int index, string name) { Index = index; Name = name; }
    public int Index { get; }
    public string Name { get; }
    public string Temp { get => _temp; set => Set(ref _temp, value); }
    public string Active { get => _active; set => Set(ref _active, value); }
    public string Volumes { get => _volumes; set => Set(ref _volumes, value); }
    public string Io { get => _io; set => Set(ref _io, value); }
    public double UsedPercent { get => _used; set => Set(ref _used, value); }
}

public sealed class TopProcess : ObservableObject
{
    private string _cpu = "", _mem = "";
    private double _cpuValue;
    public TopProcess(string key, string name, ImageSource? icon) { Key = key; Name = name; Icon = icon; }
    public string Key { get; }
    public string Name { get; }
    public ImageSource? Icon { get; }
    public string Cpu { get => _cpu; set => Set(ref _cpu, value); }
    public double CpuValue { get => _cpuValue; set => Set(ref _cpuValue, value); }
    public string Memory { get => _mem; set => Set(ref _mem, value); }
}

public sealed class OverviewViewModel : PageViewModel, ISensorConsumer, IIoConsumer, IProcessConsumer, IInventoryConsumer
{
    private readonly AppServices _svc;
    private string _greeting = "", _systemLine = "Сбор сведений о системе…";
    private string _cpuName = "Процессор", _cpuLoadText = "—", _cpuClock = "—", _cpuTemp = "—", _cpuPower = "—", _cpuTempHint = "";
    private double? _cpuLoad;
    private string _gpuName = "Видеокарта", _gpuLoadText = "—", _gpuTemp = "—", _gpuClock = "—", _gpuPower = "—", _vramText = "—", _vramDetail = "";
    private double? _gpuLoad, _vramPercent;
    private string _ramUsed = "—", _ramTotal = "—", _ramCached = "—", _ramCommit = "—", _ramLoadText = "—";
    private double? _ramLoad;
    private string _down = "—", _up = "—", _adapter = "Сеть";
    private string _powerCpu = "—", _powerGpu = "—", _powerTotal = "—", _powerNote = "";
    private bool _customizeOpen;
    private int _cpuTempLevel = -1, _gpuTempLevel = -1;

    public OverviewViewModel(AppServices svc)
        : base("overview", "Обзор", "概要", "概要 · ОБЗОР", "Состояние системы в реальном времени")
    {
        _svc = svc;
        var h = svc.History;
        MainChart = new ChartModel(ValueFormat.Percent, HistoryRange.FiveMinutes, 100);
        MainChart.Add("cpu.load", "CPU", "SeriesCpuBrush", h);
        MainChart.Add("gpu.load", "GPU", "SeriesGpuBrush", h);
        MainChart.Add("ram.load", "RAM", "SeriesRamBrush", h);
        MainChart.Add("gpu.vram", "VRAM", "SeriesVramBrush", h).IsVisible = false;

        CpuSpark = Spark("cpu.load", "CPU", "SeriesCpuBrush");
        GpuSpark = Spark("gpu.load", "GPU", "SeriesGpuBrush");
        RamSpark = Spark("ram.load", "RAM", "SeriesRamBrush");
        VramSpark = Spark("gpu.vram", "VRAM", "SeriesVramBrush");
        NetSpark = new ChartModel(ValueFormat.BytesPerSec, HistoryRange.OneMinute);
        NetSpark.Add("net.down", "Приём", "SeriesNetDownBrush", h);
        NetSpark.Add("net.up", "Отдача", "SeriesNetUpBrush", h);

        void Save() => svc.SaveSettings();
        Tiles = new Dictionary<string, TileOption>
        {
            ["cpu"] = new("cpu", "Процессор", svc.Settings, Save),
            ["gpu"] = new("gpu", "Видеокарта", svc.Settings, Save),
            ["ram"] = new("ram", "Оперативная память", svc.Settings, Save),
            ["vram"] = new("vram", "Видеопамять", svc.Settings, Save),
            ["storage"] = new("storage", "Накопители", svc.Settings, Save),
            ["network"] = new("network", "Сеть", svc.Settings, Save),
            ["temperatures"] = new("temperatures", "Температуры", svc.Settings, Save),
            ["power"] = new("power", "Энергопотребление", svc.Settings, Save),
            ["processes"] = new("processes", "Активные процессы", svc.Settings, Save),
        };
        TileList = Tiles.Values.ToList();
        ToggleCustomizeCommand = new RelayCommand(() => CustomizeOpen = !CustomizeOpen);
        OpenPageCommand = new RelayCommand(p => { if (p is string key) Ui.Navigate(key, null); });
        UpdateGreeting();
    }

    private ChartModel Spark(string key, string name, string brush)
    {
        var c = new ChartModel(ValueFormat.Percent, HistoryRange.OneMinute, 100);
        c.Add(key, name, brush, _svc.History);
        return c;
    }

    public ChartModel MainChart { get; }
    public ChartModel CpuSpark { get; }
    public ChartModel GpuSpark { get; }
    public ChartModel RamSpark { get; }
    public ChartModel VramSpark { get; }
    public ChartModel NetSpark { get; }
    public Dictionary<string, TileOption> Tiles { get; }
    public IReadOnlyList<TileOption> TileList { get; }
    public RelayCommand ToggleCustomizeCommand { get; }
    public RelayCommand OpenPageCommand { get; }
    public ObservableCollection<TempItem> Temperatures { get; } = [];
    public ObservableCollection<DiskMini> Disks { get; } = [];
    public ObservableCollection<TopProcess> TopProcesses { get; } = [];

    public bool CustomizeOpen { get => _customizeOpen; set => Set(ref _customizeOpen, value); }
    public string Greeting { get => _greeting; private set => Set(ref _greeting, value); }
    public string SystemLine { get => _systemLine; private set => Set(ref _systemLine, value); }

    public string CpuName { get => _cpuName; private set => Set(ref _cpuName, value); }
    public double? CpuLoad { get => _cpuLoad; private set => Set(ref _cpuLoad, value); }
    public string CpuLoadText { get => _cpuLoadText; private set => Set(ref _cpuLoadText, value); }
    public string CpuClock { get => _cpuClock; private set => Set(ref _cpuClock, value); }
    public string CpuTemp { get => _cpuTemp; private set => Set(ref _cpuTemp, value); }
    public string CpuTempHint { get => _cpuTempHint; private set => Set(ref _cpuTempHint, value); }
    public int CpuTempLevel { get => _cpuTempLevel; private set => Set(ref _cpuTempLevel, value); }
    public string CpuPower { get => _cpuPower; private set => Set(ref _cpuPower, value); }

    public string GpuName { get => _gpuName; private set => Set(ref _gpuName, value); }
    public double? GpuLoad { get => _gpuLoad; private set => Set(ref _gpuLoad, value); }
    public string GpuLoadText { get => _gpuLoadText; private set => Set(ref _gpuLoadText, value); }
    public string GpuTemp { get => _gpuTemp; private set => Set(ref _gpuTemp, value); }
    public int GpuTempLevel { get => _gpuTempLevel; private set => Set(ref _gpuTempLevel, value); }
    public string GpuClock { get => _gpuClock; private set => Set(ref _gpuClock, value); }
    public string GpuPower { get => _gpuPower; private set => Set(ref _gpuPower, value); }
    public double? VramPercent { get => _vramPercent; private set => Set(ref _vramPercent, value); }
    public string VramText { get => _vramText; private set => Set(ref _vramText, value); }
    public string VramDetail { get => _vramDetail; private set => Set(ref _vramDetail, value); }

    public double? RamLoad { get => _ramLoad; private set => Set(ref _ramLoad, value); }
    public string RamLoadText { get => _ramLoadText; private set => Set(ref _ramLoadText, value); }
    public string RamUsed { get => _ramUsed; private set => Set(ref _ramUsed, value); }
    public string RamTotal { get => _ramTotal; private set => Set(ref _ramTotal, value); }
    public string RamCached { get => _ramCached; private set => Set(ref _ramCached, value); }
    public string RamCommit { get => _ramCommit; private set => Set(ref _ramCommit, value); }

    public string Down { get => _down; private set => Set(ref _down, value); }
    public string Up { get => _up; private set => Set(ref _up, value); }
    public string Adapter { get => _adapter; private set => Set(ref _adapter, value); }

    public string PowerCpu { get => _powerCpu; private set => Set(ref _powerCpu, value); }
    public string PowerGpu { get => _powerGpu; private set => Set(ref _powerGpu, value); }
    public string PowerTotal { get => _powerTotal; private set => Set(ref _powerTotal, value); }
    public string PowerNote { get => _powerNote; private set => Set(ref _powerNote, value); }

    protected override void OnActivated() => UpdateGreeting();

    private void UpdateGreeting()
    {
        int h = DateTime.Now.Hour;
        Greeting = h switch { >= 5 and < 12 => "Доброе утро", >= 12 and < 18 => "Добрый день", >= 18 and < 23 => "Добрый вечер", _ => "Доброй ночи" };
    }

    public void OnInventory(SystemInfo info)
    {
        SystemLine = $"{info.ComputerName} · {info.OsName} · работает {Fmt.Duration(TimeSpan.FromMilliseconds(Environment.TickCount64))}";
        CpuName = info.CpuName;
    }

    public void OnSensors(SensorFrame f)
    {
        var s = _svc.Settings;
        var access = _svc.Hub.Access;
        if (_svc.Hub.System is { } sys)
            SystemLine = $"{sys.ComputerName} · {sys.OsName} · работает {Fmt.Duration(TimeSpan.FromMilliseconds(Environment.TickCount64))}";

        if (f.Cpu is { } cpu)
        {
            if (!string.IsNullOrWhiteSpace(cpu.Name)) CpuName = cpu.Name;
            CpuLoad = cpu.TotalLoad;
            CpuLoadText = Fmt.Percent(cpu.TotalLoad);
            CpuClock = Fmt.Mhz(cpu.AverageClockMhz);
            CpuTemp = Fmt.Temp(cpu.PackageTemperatureC);
            CpuTempLevel = Levels.Temp(cpu.PackageTemperatureC, s.CpuTempWarningC, s.CpuTempCriticalC);
            CpuTempHint = cpu.PackageTemperatureC is null ? MissingReason.For(access) : "";
            CpuPower = Fmt.Watts(cpu.PackagePowerW);
        }

        var gpu = f.Gpus.FirstOrDefault();
        if (gpu is not null)
        {
            GpuName = gpu.Name;
            GpuLoad = gpu.LoadPercent;
            GpuLoadText = Fmt.Percent(gpu.LoadPercent);
            GpuTemp = Fmt.Temp(gpu.TemperatureC);
            GpuTempLevel = Levels.Temp(gpu.TemperatureC, s.GpuTempWarningC, s.GpuTempCriticalC);
            GpuClock = Fmt.Mhz(gpu.CoreClockMhz);
            GpuPower = Fmt.Watts(gpu.PowerW);
            VramPercent = gpu.VramPercent;
            VramText = gpu.VramTotalBytes is long t ? $"{Fmt.Gb(gpu.VramUsedBytes)} из {Fmt.Gb(t)}" : "—";
            VramDetail = gpu.VramFreeBytes is long free ? $"Свободно {Fmt.Gb(free)}" : "Объём использования недоступен";
        }
        else
        {
            GpuName = "Видеокарта не обнаружена";
        }

        if (f.Memory is { } m)
        {
            RamLoad = m.UsedPercent;
            RamLoadText = Fmt.Percent(m.UsedPercent);
            RamUsed = Fmt.Gb(m.UsedBytes);
            RamTotal = Fmt.Gb(m.TotalBytes);
            RamCached = Fmt.Gb(m.CachedBytes);
            RamCommit = $"{Fmt.Gb(m.CommittedBytes)} / {Fmt.Gb(m.CommitLimitBytes)}";
        }

        PowerCpu = Fmt.Watts(f.Cpu?.PackagePowerW);
        PowerGpu = Fmt.Watts(gpu?.PowerW);
        double? total = (f.Cpu?.PackagePowerW, gpu?.PowerW) switch
        {
            (double a, double b) => a + b,
            (null, double b) => null,
            (double a, null) => null,
            _ => null,
        };
        PowerTotal = total is double tt ? Fmt.Watts(tt) : "—";
        PowerNote = f.Cpu?.PackagePowerW is null
            ? $"Мощность CPU: {MissingReason.For(access)}. Сумма не показывается, чтобы не вводить в заблуждение."
            : "Сумма CPU + GPU. Это не потребление всего ПК от розетки.";

        UpdateTemperatures(f);
    }

    private void UpdateTemperatures(SensorFrame f)
    {
        var s = _svc.Settings;
        var items = new List<(string Id, string Name, double? Value, double Warn, double Crit)>();
        if (f.Cpu is { } cpu) items.Add(("cpu", "Процессор", cpu.PackageTemperatureC, s.CpuTempWarningC, s.CpuTempCriticalC));
        foreach (var g in f.Gpus)
        {
            items.Add(("gpu:" + g.Id, f.Gpus.Count > 1 ? g.Name : "Видеокарта", g.TemperatureC, s.GpuTempWarningC, s.GpuTempCriticalC));
            if (g.HotSpotC is double hs) items.Add(("gpuhs:" + g.Id, "GPU · горячая точка", hs, s.GpuTempWarningC + 10, s.GpuTempCriticalC + 10));
        }
        if (_svc.Hub.LastIo is { } io)
            foreach (var d in io.Disks.Where(d => d.TemperatureC.HasValue))
                items.Add(("disk:" + d.Index, d.Model, d.TemperatureC, s.DiskTempWarningC, s.DiskTempCriticalC));
        foreach (var sensor in f.Sensors.Where(x => x.Kind == SensorKind.Temperature && x.Category == SensorCategory.Motherboard && x.Status == SensorStatus.Available).Take(3))
            items.Add(("mb:" + sensor.Id, sensor.Name, sensor.Value, 70, 85));

        CollectionSync.Sync(Temperatures, items, i => i.Id, t => t.Id, i => new TempItem(i.Id, i.Name), (t, i) =>
        {
            t.Value = i.Value is null ? (i.Id == "cpu" ? MissingReason.For(_svc.Hub.Access) : "—") : Fmt.Temp(i.Value);
            t.Level = Levels.Temp(i.Value, i.Warn, i.Crit);
            t.Bar = i.Value is double v ? Math.Clamp(v / Math.Max(1, i.Crit) * 100, 0, 100) : 0;
        });
    }

    public void OnIo(IoFrame f)
    {
        double down = f.Network.Sum(n => n.DownloadBytesPerSec), up = f.Network.Sum(n => n.UploadBytesPerSec);
        Down = Fmt.Rate(down);
        Up = Fmt.Rate(up);
        var main = f.Network.OrderByDescending(n => n.BytesReceivedTotal).FirstOrDefault();
        Adapter = main is null ? "Нет активных подключений" : $"{main.Name} · {main.AdapterType}";

        CollectionSync.Sync(Disks, f.Disks, d => d.Index.ToString(), d => d.Index.ToString(), d => new DiskMini(d.Index, d.Model), (m, d) =>
        {
            m.Temp = Fmt.Temp(d.TemperatureC);
            m.Active = Fmt.Percent(d.ActiveTimePercent);
            m.Io = $"↓ {Fmt.Rate(d.ReadBytesPerSec)}   ↑ {Fmt.Rate(d.WriteBytesPerSec)}";
            m.Volumes = d.Volumes.Count == 0 ? "Нет томов" : string.Join("   ", d.Volumes.Select(v => $"{v.Root.TrimEnd('\\')} {Fmt.Gb(v.FreeBytes)} свободно"));
            long total = d.Volumes.Sum(v => v.TotalBytes), free = d.Volumes.Sum(v => v.FreeBytes);
            m.UsedPercent = total > 0 ? 100.0 * (total - free) / total : 0;
        });
    }

    public void OnProcesses(ProcessFrame f)
    {
        var top = f.Processes.Where(p => p.Pid > 4).OrderByDescending(p => p.CpuPercent).ThenByDescending(p => p.PrivateWorkingSetBytes).Take(6).ToList();
        CollectionSync.Sync(TopProcesses, top, p => p.Key, t => t.Key, p => new TopProcess(p.Key, p.Name, IconCache.Get(p.ExecutablePath)), (t, p) =>
        {
            t.Cpu = Fmt.Percent(p.CpuPercent, 1);
            t.CpuValue = p.CpuPercent;
            t.Memory = Fmt.Bytes(p.PrivateWorkingSetBytes > 0 ? p.PrivateWorkingSetBytes : p.WorkingSetBytes);
        });
    }
}

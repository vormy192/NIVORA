using System.Collections.ObjectModel;
using Nivora.App.Services;
using Nivora.Core.Enums;
using Nivora.Core.Models;
using Nivora.Infrastructure.Monitoring;

namespace Nivora.App.ViewModels;

public enum HardwareSection { Cpu, Gpu, Memory, Board, Devices }

public sealed class ThreadTile : ObservableObject
{
    private double _load;
    private string _clock = "—";
    public ThreadTile(int index) { Index = index; Label = $"#{index}"; }
    public int Index { get; }
    public string Label { get; }
    public double Load { get => _load; set => Set(ref _load, value); }
    public string Clock { get => _clock; set => Set(ref _clock, value); }
}

public sealed class EngineBar : ObservableObject
{
    private double _load;
    public EngineBar(string name) => Name = name;
    public string Name { get; }
    public double Load { get => _load; set { if (Set(ref _load, value)) OnPropertyChanged(nameof(LoadText)); } }
    public string LoadText => Fmt.Percent(Load, 1);
}

public sealed class GpuCard : ObservableObject
{
    private double? _vramPercent, _load;
    private string _vram = "—", _loadText = "—";
    public GpuCard(string id, string name) { Id = id; Name = name; }
    public string Id { get; }
    public string Name { get; }
    public ObservableCollection<KeyValue> Info { get; } = [];
    public ObservableCollection<KeyValue> Live { get; } = [];
    public ObservableCollection<EngineBar> Engines { get; } = [];
    public double? VramPercent { get => _vramPercent; set => Set(ref _vramPercent, value); }
    public string Vram { get => _vram; set => Set(ref _vram, value); }
    public double? Load { get => _load; set => Set(ref _load, value); }
    public string LoadText { get => _loadText; set => Set(ref _loadText, value); }

    public void SetLive(string key, string value)
    {
        var kv = Live.FirstOrDefault(k => k.Key == key);
        if (kv is null) Live.Add(new KeyValue(key, value)); else kv.Value = value;
    }
}

public sealed class DeviceGroup
{
    public DeviceGroup(string name, IReadOnlyList<InventoryDevice> devices) { Name = name; Devices = devices; }
    public string Name { get; }
    public IReadOnlyList<InventoryDevice> Devices { get; }
    public string Header => $"{Name}  ·  {Devices.Count}";
}

public sealed class HardwareViewModel : PageViewModel, ISensorConsumer, IInventoryConsumer
{
    private readonly AppServices _svc;
    private HardwareSection _section = HardwareSection.Cpu;
    private string _throttle = "—";
    private int _throttleLevel = -1;
    private bool _hasBoardSensors;

    public HardwareViewModel(AppServices svc)
        : base("hardware", "Оборудование", "機器", "機器 · ОБОРУДОВАНИЕ", "Процессор, видеокарта, память, плата и все устройства")
    {
        _svc = svc;
        var h = svc.History;
        CpuLoadChart = new ChartModel(ValueFormat.Percent, HistoryRange.FiveMinutes, 100);
        CpuLoadChart.Add("cpu.load", "Загрузка", "SeriesCpuBrush", h);
        CpuClockChart = new ChartModel(ValueFormat.Mhz, HistoryRange.FiveMinutes);
        CpuClockChart.Add("cpu.clock", "Частота", "SeriesGpuBrush", h);
        CpuTempChart = new ChartModel(ValueFormat.Celsius, HistoryRange.FiveMinutes);
        CpuTempChart.Add("cpu.temp", "Температура", "SeriesCpuBrush", h);
        GpuChart = new ChartModel(ValueFormat.Percent, HistoryRange.FiveMinutes, 100);
        GpuChart.Add("gpu.load", "Загрузка GPU", "SeriesGpuBrush", h);
        GpuChart.Add("gpu.vram", "Видеопамять", "SeriesVramBrush", h);
        GpuTempChart = new ChartModel(ValueFormat.Celsius, HistoryRange.FiveMinutes);
        GpuTempChart.Add("gpu.temp", "Температура GPU", "SeriesGpuBrush", h);
        GpuClockChart = new ChartModel(ValueFormat.Mhz, HistoryRange.FiveMinutes);
        GpuClockChart.Add("gpu.clock", "Частота GPU", "SeriesGpuBrush", h);
        RamChart = new ChartModel(ValueFormat.Percent, HistoryRange.FiveMinutes, 100);
        RamChart.Add("ram.load", "Загрузка RAM", "SeriesRamBrush", h);
    }

    public HardwareSection Section { get => _section; set => Set(ref _section, value); }
    public ChartModel CpuLoadChart { get; }
    public ChartModel CpuClockChart { get; }
    public ChartModel CpuTempChart { get; }
    public ChartModel GpuChart { get; }
    public ChartModel GpuTempChart { get; }
    public ChartModel GpuClockChart { get; }
    public ChartModel RamChart { get; }

    public ObservableCollection<KeyValue> SystemInfo { get; } = [];
    public ObservableCollection<KeyValue> CpuInfo { get; } = [];
    public ObservableCollection<KeyValue> CpuLive { get; } = [];
    public ObservableCollection<ThreadTile> Threads { get; } = [];
    public ObservableCollection<GpuCard> Gpus { get; } = [];
    public ObservableCollection<KeyValue> MemoryLive { get; } = [];
    public ObservableCollection<MemoryModule> Modules { get; } = [];
    public ObservableCollection<KeyValue> BoardInfo { get; } = [];
    public ObservableCollection<SensorReading> BoardSensors { get; } = [];
    public ObservableCollection<DeviceGroup> DeviceGroups { get; } = [];

    public string Throttle { get => _throttle; private set => Set(ref _throttle, value); }
    public int ThrottleLevel { get => _throttleLevel; private set => Set(ref _throttleLevel, value); }
    public bool HasBoardSensors { get => _hasBoardSensors; private set => Set(ref _hasBoardSensors, value); }
    public string BoardSensorsHint => _svc.Hub.Access.FullAccess
        ? "Датчики материнской платы не обнаружены: контроллер Super I/O этой платы не поддерживается LibreHardwareMonitor."
        : "Датчики VRM, напряжений и вентиляторов платы читаются через контроллер Super I/O. Для этого нужны права администратора и драйвер PawnIO, который пользователь устанавливает сам. NIVORA драйверы не устанавливает.";

    public void OnInventory(SystemInfo info)
    {
        SystemInfo.Clear();
        SystemInfo.Add(new KeyValue("Имя компьютера", info.ComputerName));
        SystemInfo.Add(new KeyValue("Операционная система", info.OsName));
        SystemInfo.Add(new KeyValue("Версия", info.OsBuild));
        SystemInfo.Add(new KeyValue("Время работы", Fmt.Duration(TimeSpan.FromMilliseconds(Environment.TickCount64))));

        CpuInfo.Clear();
        CpuInfo.Add(new KeyValue("Модель", info.CpuName));
        CpuInfo.Add(new KeyValue("Производитель", info.CpuManufacturer));
        CpuInfo.Add(new KeyValue("Архитектура", info.CpuArchitecture));
        CpuInfo.Add(new KeyValue("Ядра / потоки", $"{info.PhysicalCores} / {info.LogicalProcessors}"));
        CpuInfo.Add(new KeyValue("Базовая частота", Fmt.Mhz(info.BaseClockMhz > 0 ? info.BaseClockMhz : null)));

        Modules.Clear();
        foreach (var m in info.MemoryModules) Modules.Add(m);

        BoardInfo.Clear();
        BoardInfo.Add(new KeyValue("Производитель", info.BoardManufacturer));
        BoardInfo.Add(new KeyValue("Модель", info.BoardModel));
        BoardInfo.Add(new KeyValue("Чипсет (контроллер)", string.IsNullOrEmpty(info.Chipset) ? "—" : info.Chipset));
        BoardInfo.Add(new KeyValue("BIOS", $"{info.BiosVendor} {info.BiosVersion}".Trim()));
        BoardInfo.Add(new KeyValue("Дата BIOS", info.BiosDate));

        DeviceGroups.Clear();
        foreach (var g in info.Devices.GroupBy(d => d.Group).OrderBy(g => g.Key))
            DeviceGroups.Add(new DeviceGroup(g.Key, g.ToList()));

        foreach (var a in info.GpuAdapters)
        {
            var card = Gpus.FirstOrDefault(c => c.Name.Equals(a.Name, StringComparison.OrdinalIgnoreCase));
            if (card is null) continue;
            FillGpuInfo(card, a);
        }
    }

    private static void FillGpuInfo(GpuCard card, GpuAdapterInfo a)
    {
        card.Info.Clear();
        card.Info.Add(new KeyValue("Производитель", a.Vendor));
        card.Info.Add(new KeyValue("Драйвер", $"{a.DriverVersion} · {a.DriverDate}"));
        card.Info.Add(new KeyValue("Видеопроцессор", a.VideoProcessor));
        card.Info.Add(new KeyValue("Режим экрана", a.Resolution));
        card.Info.Add(new KeyValue("Выделенная память", Fmt.Gb(a.DedicatedMemoryBytes)));
    }

    public void OnSensors(SensorFrame f)
    {
        var access = _svc.Hub.Access;
        if (f.Cpu is { } cpu)
        {
            void Live(string k, string v)
            {
                var kv = CpuLive.FirstOrDefault(x => x.Key == k);
                if (kv is null) CpuLive.Add(new KeyValue(k, v)); else kv.Value = v;
            }
            string missing = MissingReason.For(access);
            Live("Загрузка", Fmt.Percent(cpu.TotalLoad, 1));
            Live("Эффективная частота", Fmt.Mhz(cpu.AverageClockMhz));
            Live("Максимум за сессию", Fmt.Mhz(cpu.MaxClockMhz));
            Live("Температура пакета", cpu.PackageTemperatureC is null ? $"— ({missing})" : Fmt.Temp(cpu.PackageTemperatureC));
            Live("Мощность пакета", cpu.PackagePowerW is null ? $"— ({missing})" : Fmt.Watts(cpu.PackagePowerW));
            Live("Напряжение ядра", cpu.CoreVoltageV is null ? $"— ({missing})" : Fmt.Volts(cpu.CoreVoltageV));
            if (cpu.CoreTemperaturesC.Any(t => t.HasValue))
                Live("Температуры ядер", string.Join("  ", cpu.CoreTemperaturesC.Select((t, i) => $"#{i}: {Fmt.Temp(t)}")));

            if (cpu.PerformanceLimitPercent is double lim)
            {
                Throttle = lim >= 99.5 ? "Ограничений нет" : $"Производительность ограничена до {lim:0}% (питание или температура)";
                ThrottleLevel = lim >= 99.5 ? 0 : lim >= 80 ? 1 : 2;
            }
            else
            {
                Throttle = "Счётчик ограничений недоступен";
                ThrottleLevel = -1;
            }

            if (Threads.Count != cpu.Threads.Count)
            {
                Threads.Clear();
                foreach (var t in cpu.Threads) Threads.Add(new ThreadTile(t.Index));
            }
            for (int i = 0; i < cpu.Threads.Count; i++)
            {
                Threads[i].Load = cpu.Threads[i].LoadPercent;
                Threads[i].Clock = Fmt.Mhz(cpu.Threads[i].ClockMhz);
            }
        }

        // GPUs
        var adapters = _svc.Hub.System?.GpuAdapters ?? [];
        CollectionSync.Sync(Gpus, f.Gpus, g => g.Id, c => c.Id, g =>
        {
            var card = new GpuCard(g.Id, g.Name);
            var a = adapters.FirstOrDefault(x => x.Name.Equals(g.Name, StringComparison.OrdinalIgnoreCase));
            if (a is not null) FillGpuInfo(card, a);
            return card;
        }, (card, g) =>
        {
            card.Load = g.LoadPercent;
            card.LoadText = Fmt.Percent(g.LoadPercent);
            card.VramPercent = g.VramPercent;
            card.Vram = g.VramTotalBytes is long t ? $"{Fmt.Gb(g.VramUsedBytes)} из {Fmt.Gb(t)} · свободно {Fmt.Gb(g.VramFreeBytes)}" : "—";
            card.SetLive("Температура ядра", Fmt.Temp(g.TemperatureC));
            card.SetLive("Горячая точка", Fmt.Temp(g.HotSpotC));
            card.SetLive("Частота ядра", Fmt.Mhz(g.CoreClockMhz));
            card.SetLive("Частота памяти", Fmt.Mhz(g.MemoryClockMhz));
            card.SetLive("Мощность", Fmt.Watts(g.PowerW));
            card.SetLive("Напряжение ядра", Fmt.Volts(g.VoltageV));
            card.SetLive("Вентилятор", g.FanRpm is double rpm ? $"{Fmt.Rpm(rpm)}{(g.FanPercent is double fp ? $" · {fp:0}%" : "")}{(rpm == 0 ? " (остановлен в простое)" : "")}" : "—");
            card.SetLive("Контроллер памяти", Fmt.Percent(g.MemoryControllerLoad));
            card.SetLive("Кодировщик / декодер", $"{Fmt.Percent(g.EncoderLoad)} / {Fmt.Percent(g.DecoderLoad)}");
            card.SetLive("PCIe приём / передача", $"{Fmt.Rate(g.PcieRxBytesPerSec)} / {Fmt.Rate(g.PcieTxBytesPerSec)}");
            card.SetLive("Источник", g.Source);
            CollectionSync.Sync(card.Engines, g.Engines, e => e.Name, b => b.Name, e => new EngineBar(e.Name), (b, e) => b.Load = e.LoadPercent);
        });

        if (f.Memory is { } m)
        {
            void Mem(string k, string v)
            {
                var kv = MemoryLive.FirstOrDefault(x => x.Key == k);
                if (kv is null) MemoryLive.Add(new KeyValue(k, v)); else kv.Value = v;
            }
            var mods = _svc.Hub.System?.MemoryModules ?? [];
            Mem("Всего", Fmt.Gb(m.TotalBytes));
            Mem("Используется", $"{Fmt.Gb(m.UsedBytes)} ({m.UsedPercent:0}%)");
            Mem("Доступно", Fmt.Gb(m.AvailableBytes));
            Mem("Кэшировано", Fmt.Gb(m.CachedBytes));
            Mem("Выделено (commit)", $"{Fmt.Gb(m.CommittedBytes)} из {Fmt.Gb(m.CommitLimitBytes)}");
            Mem("Выгружаемый пул", Fmt.Bytes(m.PagedPoolBytes));
            Mem("Невыгружаемый пул", Fmt.Bytes(m.NonPagedPoolBytes));
            Mem("Сжато", m.CompressedBytes is long c ? Fmt.Bytes(c) : "—");
            if (mods.Count > 0)
            {
                Mem("Тип", mods[0].MemoryType);
                Mem("Скорость", $"{mods[0].SpeedMts} МТ/с (настроено {mods[0].ConfiguredSpeedMts} МТ/с)");
                Mem("Модули", $"{mods.Count} шт.");
            }
            Mem("Температура", m.TemperatureC is double t ? Fmt.Temp(t) : "— (датчик SPD недоступен)");
        }

        var board = f.Sensors.Where(s => s.Category == SensorCategory.Motherboard && s.Status is SensorStatus.Available or SensorStatus.StaleData).ToList();
        HasBoardSensors = board.Count > 0;
        CollectionSync.Sync(BoardSensors, board, s => s.Id, s => s.Id, s => s, (_, _) => { });
        for (int i = 0; i < BoardSensors.Count; i++)
        {
            var fresh = board.FirstOrDefault(b => b.Id == BoardSensors[i].Id);
            if (fresh is not null && !ReferenceEquals(fresh, BoardSensors[i])) BoardSensors[i] = fresh;
        }
    }
}

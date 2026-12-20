using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Nivora.App.Controls;
using Nivora.App.Services;
using Nivora.Core.Enums;
using Nivora.Core.Models;
using Nivora.Core.Monitoring;

namespace Nivora.App.ViewModels;

// ═══════════════════════════════ History ═══════════════════════════════

public sealed class MetricOption : ObservableObject
{
    private bool _isChecked;
    private string _min = "—", _avg = "—", _max = "—";
    private readonly Action<MetricOption> _changed;
    public MetricOption(TimeSeries series, Brush brush, Action<MetricOption> changed)
    {
        Series = series;
        Brush = brush;
        _changed = changed;
    }
    public TimeSeries Series { get; }
    public string Key => Series.Key;
    public string Name => Series.Name;
    public string Unit => Series.Unit;
    public Brush Brush { get; }
    public string Min { get => _min; set => Set(ref _min, value); }
    public string Avg { get => _avg; set => Set(ref _avg, value); }
    public string Max { get => _max; set => Set(ref _max, value); }
    public bool IsChecked { get => _isChecked; set { if (Set(ref _isChecked, value)) _changed(this); } }
}

public sealed class MetricGroup
{
    public MetricGroup(string unit, string title) { Unit = unit; Title = title; }
    public string Unit { get; }
    public string Title { get; }
    public ObservableCollection<MetricOption> Metrics { get; } = [];
}

public sealed class HistoryViewModel : PageViewModel
{
    private readonly AppServices _svc;
    private HistoryRange _range;
    private string _activeUnit = "%";
    private ChartModel _chart;
    private readonly System.Windows.Threading.DispatcherTimer _timer;

    public HistoryViewModel(AppServices svc)
        : base("history", "История", "履歴", "履歴 · ИСТОРИЯ", "Графики всех показателей за минуту, час или всю сессию")
    {
        _svc = svc;
        _range = Enum.TryParse<HistoryRange>(svc.Settings.DefaultHistoryRange, out var r) ? r : HistoryRange.FiveMinutes;
        _chart = new ChartModel(ValueFormat.Percent, _range);
        ExportCommand = new RelayCommand(Export);
        _timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => { SyncMetrics(); UpdateStats(); };
    }

    public ObservableCollection<MetricGroup> Groups { get; } = [];
    public RelayCommand ExportCommand { get; }
    public ChartModel Chart { get => _chart; private set => Set(ref _chart, value); }
    public string SessionText => $"Сессия начата в {_svc.History.SessionStart:HH:mm} · хранится до {_svc.Settings.SessionHistoryHours} ч (точки по 10 с), последний час — каждую секунду";

    public HistoryRange Range
    {
        get => _range;
        set
        {
            if (!Set(ref _range, value)) return;
            Chart.Range = value;
            UpdateStats();
        }
    }

    protected override void OnActivated()
    {
        SyncMetrics();
        if (Chart.Series.Count == 0)
        {
            foreach (var key in new[] { "cpu.load", "gpu.load", "ram.load" })
                if (Groups.SelectMany(g => g.Metrics).FirstOrDefault(m => m.Key == key) is { } m) m.IsChecked = true;
        }
        UpdateStats();
        _timer.Start();
    }

    protected override void OnDeactivated() => _timer.Stop();

    private static string UnitTitle(string unit) => unit switch
    {
        "%" => "Загрузка, %",
        "MHz" => "Частоты",
        "°C" => "Температуры",
        "B/s" => "Скорость передачи",
        "GB" => "Объём памяти",
        "W" => "Мощность",
        "RPM" => "Вентиляторы",
        _ => unit,
    };

    private void SyncMetrics()
    {
        int i = Groups.Sum(g => g.Metrics.Count);
        foreach (var s in _svc.History.All.OrderBy(s => s.Unit).ThenBy(s => s.Name))
        {
            if (s.Key.StartsWith("net:") || (s.Key.StartsWith("disk") && s.Key.Contains('.') && char.IsDigit(s.Key[4]))) { }
            var group = Groups.FirstOrDefault(g => g.Unit == s.Unit);
            if (group is null)
            {
                group = new MetricGroup(s.Unit, UnitTitle(s.Unit));
                Groups.Add(group);
            }
            if (group.Metrics.Any(m => m.Key == s.Key)) continue;
            group.Metrics.Add(new MetricOption(s, SeriesPalette.At(i++), OnMetricToggled));
        }
    }

    private void OnMetricToggled(MetricOption m)
    {
        if (m.IsChecked)
        {
            if (m.Unit != _activeUnit)
            {
                // one chart shows one unit; switching unit clears other selections
                _activeUnit = m.Unit;
                foreach (var other in Groups.SelectMany(g => g.Metrics).Where(o => o != m && o.IsChecked)) other.IsChecked = false;
                Chart = new ChartModel(Fmt.FromUnit(m.Unit), _range, m.Unit == "%" ? 100 : double.NaN);
            }
            if (Chart.Series.All(s => s.Key != m.Key))
                Chart.Series.Add(new ChartSeries(m.Key, m.Name, m.Brush, _svc.History));
        }
        else
        {
            var s = Chart.Series.FirstOrDefault(x => x.Key == m.Key);
            if (s != null) Chart.Series.Remove(s);
        }
        UpdateStats();
    }

    private void UpdateStats()
    {
        var span = TimeSeries.RangeToSpan(_range);
        var from = span == TimeSpan.MaxValue ? DateTime.MinValue : DateTime.Now - span;
        foreach (var m in Groups.SelectMany(g => g.Metrics).Where(m => m.IsChecked))
        {
            var pts = m.Series.Since(from);
            if (pts.Count == 0) { m.Min = m.Avg = m.Max = "—"; continue; }
            var f = Fmt.FromUnit(m.Unit);
            m.Min = Fmt.Format(pts.Min(p => p.Value), f);
            m.Avg = Fmt.Format(pts.Average(p => p.Value), f);
            m.Max = Fmt.Format(pts.Max(p => p.Value), f);
        }
    }

    private async void Export()
    {
        var dlg = new SaveFileDialog { Title = "Экспорт истории", Filter = "CSV (*.csv)|*.csv", FileName = $"nivora-history-{DateTime.Now:yyyyMMdd-HHmmss}.csv" };
        if (dlg.ShowDialog() != true) return;
        var span = TimeSeries.RangeToSpan(_range);
        var from = span == TimeSpan.MaxValue ? DateTime.MinValue : DateTime.Now - span;
        var selected = Groups.SelectMany(g => g.Metrics).Where(m => m.IsChecked).Select(m => m.Series).ToList();
        if (selected.Count == 0) selected = _svc.History.All.ToList();
        try
        {
            await _svc.Exporter.WriteTextAsync(dlg.FileName, _svc.Exporter.SerializeHistoryCsv(selected, from));
            Ui.Toast($"Сохранено: {dlg.FileName}", false);
        }
        catch (Exception ex) { Ui.Toast("Не удалось сохранить: " + ex.Message, true); }
    }
}

// ═══════════════════════════════ Reports ═══════════════════════════════

public sealed class ExportedFile
{
    public ExportedFile(string path, string kind) { Path = path; Kind = kind; Time = DateTime.Now.ToString("HH:mm:ss"); }
    public string Path { get; }
    public string Name => System.IO.Path.GetFileName(Path);
    public string Kind { get; }
    public string Time { get; }
}

public sealed class ReportsViewModel : PageViewModel
{
    private readonly AppServices _svc;
    private readonly ProcessesViewModel _processes;
    private bool _busy;

    public ReportsViewModel(AppServices svc, ProcessesViewModel processes)
        : base("reports", "Отчёты", "報告", "報告 · ОТЧЁТЫ", "Локальный экспорт: HTML, JSON и CSV. Ничего не отправляется в сеть")
    {
        _svc = svc;
        _processes = processes;
        HtmlCommand = new RelayCommand(() => _ = ExportAsync("html"), () => !_busy);
        JsonCommand = new RelayCommand(() => _ = ExportAsync("json"), () => !_busy);
        SensorsCommand = new RelayCommand(() => _ = ExportAsync("sensors"), () => !_busy);
        ProcessesCommand = new RelayCommand(() => _ = ExportAsync("processes"), () => !_busy);
        HistoryCommand = new RelayCommand(() => _ = ExportAsync("history"), () => !_busy);
        OpenCommand = new RelayCommand(p => { if (p is ExportedFile f) ShellActions.OpenFile(f.Path); });
        RevealCommand = new RelayCommand(p => { if (p is ExportedFile f) ShellActions.OpenLocation(f.Path); });
    }

    public RelayCommand HtmlCommand { get; }
    public RelayCommand JsonCommand { get; }
    public RelayCommand SensorsCommand { get; }
    public RelayCommand ProcessesCommand { get; }
    public RelayCommand HistoryCommand { get; }
    public RelayCommand OpenCommand { get; }
    public RelayCommand RevealCommand { get; }
    public ObservableCollection<ExportedFile> Recent { get; } = [];

    private async Task ExportAsync(string kind)
    {
        var (filter, ext, title) = kind switch
        {
            "html" => ("HTML (*.html)|*.html", "html", "Отчёт о системе"),
            "json" => ("JSON (*.json)|*.json", "json", "Снимок системы (JSON)"),
            "sensors" => ("CSV (*.csv)|*.csv", "csv", "Датчики (CSV)"),
            "processes" => ("CSV (*.csv)|*.csv", "csv", "Процессы (CSV)"),
            _ => ("CSV (*.csv)|*.csv", "csv", "История (CSV)"),
        };
        string folder = Directory.Exists(_svc.Settings.ReportsFolder) ? _svc.Settings.ReportsFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var dlg = new SaveFileDialog { Title = title, Filter = filter, InitialDirectory = folder, FileName = $"nivora-{kind}-{DateTime.Now:yyyyMMdd-HHmmss}.{ext}" };
        if (dlg.ShowDialog() != true) return;
        _busy = true;
        try
        {
            var hub = _svc.Hub;
            var sensors = hub.LastSensors;
            var io = hub.LastIo;
            var procs = hub.LastProcesses?.Processes ?? [];
            var sys = hub.System;
            string content = kind switch
            {
                "html" => BuildHtml(sys, sensors, io, procs),
                "json" => _svc.Exporter.SerializeJson(new
                {
                    generated = DateTimeOffset.Now,
                    app = "NIVORA 1.0.0",
                    access = hub.Access,
                    system = sys,
                    cpu = sensors?.Cpu,
                    gpus = sensors?.Gpus,
                    memory = sensors?.Memory,
                    disks = io?.Disks,
                    network = io?.Network,
                    sensors = sensors?.Sensors,
                }),
                "sensors" => _svc.Exporter.SerializeSensorsCsv(sensors?.Sensors ?? []),
                "processes" => _svc.Exporter.SerializeProcessesCsv(procs),
                _ => _svc.Exporter.SerializeHistoryCsv(_svc.History.All, DateTime.MinValue),
            };
            await _svc.Exporter.WriteTextAsync(dlg.FileName, content);
            _svc.Settings.ReportsFolder = Path.GetDirectoryName(dlg.FileName) ?? "";
            _svc.SaveSettings();
            Recent.Insert(0, new ExportedFile(dlg.FileName, title));
            Ui.Toast($"Сохранено: {dlg.FileName}", false);
        }
        catch (Exception ex)
        {
            Ui.Toast("Не удалось сохранить отчёт: " + ex.Message, true);
        }
        finally
        {
            _busy = false;
        }
    }

    private string BuildHtml(SystemInfo? sys, Infrastructure.Monitoring.SensorFrame? s, Infrastructure.Monitoring.IoFrame? io, IReadOnlyList<ProcessInfo> procs)
    {
        var sections = new List<(string, IEnumerable<(string, string)>)>();
        if (sys is not null)
        {
            sections.Add(("Система", [("Компьютер", sys.ComputerName), ("ОС", sys.OsName), ("Версия", sys.OsBuild), ("Время работы", Fmt.Duration(TimeSpan.FromMilliseconds(Environment.TickCount64)))]));
            sections.Add(("Процессор", [("Модель", sys.CpuName), ("Ядра / потоки", $"{sys.PhysicalCores} / {sys.LogicalProcessors}"), ("Базовая частота", Fmt.Mhz(sys.BaseClockMhz)),
                ("Загрузка", Fmt.Percent(s?.Cpu?.TotalLoad)), ("Эффективная частота", Fmt.Mhz(s?.Cpu?.AverageClockMhz)), ("Температура", Fmt.Temp(s?.Cpu?.PackageTemperatureC)), ("Мощность", Fmt.Watts(s?.Cpu?.PackagePowerW))]));
            sections.Add(("Материнская плата", [("Модель", $"{sys.BoardManufacturer} {sys.BoardModel}"), ("BIOS", $"{sys.BiosVendor} {sys.BiosVersion} ({sys.BiosDate})"), ("Чипсет", sys.Chipset)]));
            sections.Add(("Память", sys.MemoryModules.Select(m => (m.Slot, $"{m.Manufacturer} {m.PartNumber} · {Fmt.Gb(m.CapacityBytes)} · {m.MemoryType} {m.SpeedMts} МТ/с"))
                .Prepend(("Всего / используется", s?.Memory is { } mem ? $"{Fmt.Gb(mem.TotalBytes)} / {Fmt.Gb(mem.UsedBytes)}" : "—")).ToList()));
        }
        foreach (var g in s?.Gpus ?? [])
            sections.Add(($"Видеокарта · {g.Name}", [("Загрузка", Fmt.Percent(g.LoadPercent)), ("Температура", Fmt.Temp(g.TemperatureC)), ("Видеопамять", $"{Fmt.Gb(g.VramUsedBytes)} из {Fmt.Gb(g.VramTotalBytes)}"),
                ("Частота ядра", Fmt.Mhz(g.CoreClockMhz)), ("Мощность", Fmt.Watts(g.PowerW)), ("Вентилятор", Fmt.Rpm(g.FanRpm))]));
        foreach (var d in io?.Disks ?? [])
            sections.Add(($"Накопитель · {d.Model}", new List<(string, string)> { ("Тип", $"{d.BusType} {d.MediaType}"), ("Объём", Fmt.Gb(d.SizeBytes)), ("Состояние", d.Health), ("Температура", Fmt.Temp(d.TemperatureC)),
                ("Время работы", d.PowerOnHours is long h ? $"{h:N0} ч" : "—"), ("Ресурс израсходован", d.Nvme is { } n ? $"{n.PercentageUsed}%" : "—") }
                .Concat(d.Volumes.Select(v => (v.Root, $"{Fmt.Gb(v.FreeBytes)} свободно из {Fmt.Gb(v.TotalBytes)}")))));
        foreach (var n in io?.Network ?? [])
            sections.Add(($"Сеть · {n.Name}", [("Адаптер", n.Description), ("Скорость канала", $"{n.LinkSpeedMbps} Мбит/с"), ("IPv4", n.Ipv4), ("Принято / отправлено", $"{Fmt.Bytes(n.BytesReceivedTotal)} / {Fmt.Bytes(n.BytesSentTotal)}")]));
        sections.Add(("Процессы · топ-15 по памяти", procs.OrderByDescending(p => p.PrivateWorkingSetBytes).Take(15).Select(p => ($"{p.Name} (PID {p.Pid})", $"{Fmt.Bytes(p.PrivateWorkingSetBytes)} · CPU {p.CpuPercent:0.0}%")).ToList()));
        var access = _svc.Hub.Access;
        sections.Add(("Ограничения мониторинга", [("Права администратора", access.IsElevated ? "Да" : "Нет"), ("Драйвер PawnIO", access.LowLevelDriverPresent ? "Установлен" : "Не найден"),
            ("Недоступных датчиков", (s?.Sensors.Count(x => x.Status != SensorStatus.Available) ?? 0).ToString())]));
        return _svc.Exporter.BuildHtmlReport("Отчёт о системе", sections);
    }
}

// ═══════════════════════════════ Settings ═══════════════════════════════

public sealed class BackgroundOption
{
    public BackgroundOption(string id, string title, string? uri) { Id = id; Title = title; Uri = uri; }
    public string Id { get; }
    public string Title { get; }
    public string? Uri { get; }
    public ImageSource? Preview => Uri is null ? null : new System.Windows.Media.Imaging.BitmapImage(new Uri(Uri)) { DecodePixelWidth = 220 };
}

public sealed class CategoryToggle : ObservableObject
{
    private readonly NivoraSettings _settings;
    private readonly Action _changed;
    public CategoryToggle(string key, string title, NivoraSettings settings, Action changed) { Key = key; Title = title; _settings = settings; _changed = changed; }
    public string Key { get; }
    public string Title { get; }
    public bool IsEnabled
    {
        get => _settings.IsCategoryEnabled(Key);
        set { _settings.SensorCategories[Key] = value; OnPropertyChanged(); _changed(); }
    }
}

public sealed class SettingsViewModel : PageViewModel
{
    private readonly AppServices _svc;
    public event Action? AppearanceChanged;

    public SettingsViewModel(AppServices svc)
        : base("settings", "Настройки", "設定", "設定 · НАСТРОЙКИ", "Частота опроса, внешний вид, пороги, история и уведомления")
    {
        _svc = svc;
        Backgrounds =
        [
            new BackgroundOption("sakura_kyoto_river", "Сакура у реки", "pack://application:,,,/Assets/Backgrounds/sakura_kyoto_river.jpg"),
            new BackgroundOption("kyoto_zen_mist", "Туман над храмом", "pack://application:,,,/Assets/Backgrounds/kyoto_zen_mist.jpg"),
            new BackgroundOption("none", "Только бумага", null),
        ];
        Categories =
        [
            new("Cpu", "Процессор", svc.Settings, OnCategoriesChanged),
            new("Gpu", "Видеокарта", svc.Settings, OnCategoriesChanged),
            new("Ram", "Память", svc.Settings, OnCategoriesChanged),
            new("Motherboard", "Материнская плата", svc.Settings, OnCategoriesChanged),
            new("Storage", "Накопители", svc.Settings, OnCategoriesChanged),
            new("Cooling", "Охлаждение и контроллеры", svc.Settings, OnCategoriesChanged),
            new("Psu", "Блок питания", svc.Settings, OnCategoriesChanged),
            new("Battery", "Батарея", svc.Settings, OnCategoriesChanged),
        ];
        ResetCommand = new RelayCommand(Reset);
        OpenSettingsFolderCommand = new RelayCommand(() => ShellActions.OpenLocation(svc.SettingsStore.FilePath));
        ExportSettingsCommand = new RelayCommand(ExportSettings);
    }

    private NivoraSettings S => _svc.Settings;
    public IReadOnlyList<BackgroundOption> Backgrounds { get; }
    public IReadOnlyList<CategoryToggle> Categories { get; private set; }
    public IReadOnlyList<TileOption> Tiles { get; init; } = [];
    public RelayCommand ResetCommand { get; }
    public RelayCommand OpenSettingsFolderCommand { get; }
    public RelayCommand ExportSettingsCommand { get; }
    public string SettingsPath => _svc.SettingsStore.FilePath;
    public bool SystemReducedMotion => !Motion.SystemAllowsAnimation;

    private void Save([System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        _svc.SaveSettings();
        OnPropertyChanged(name);
    }

    public double PollingSeconds { get => S.PollingIntervalMs / 1000.0; set { S.PollingIntervalMs = (int)(Math.Round(value * 2) / 2 * 1000); Save(); OnPropertyChanged(nameof(PollingText)); } }
    public string PollingText => $"{S.PollingIntervalMs / 1000.0:0.#} с";
    public double ProcessSeconds { get => S.ProcessRefreshMs / 1000.0; set { S.ProcessRefreshMs = (int)(Math.Round(value) * 1000); Save(); OnPropertyChanged(nameof(ProcessText)); } }
    public string ProcessText => $"{S.ProcessRefreshMs / 1000} с";
    public double NetworkSeconds { get => S.NetworkRefreshMs / 1000.0; set { S.NetworkRefreshMs = (int)(Math.Round(value * 2) / 2 * 1000); Save(); OnPropertyChanged(nameof(NetworkText)); } }
    public string NetworkText => $"{S.NetworkRefreshMs / 1000.0:0.#} с";

    public BackgroundOption? Background
    {
        get => Backgrounds.FirstOrDefault(b => b.Id == S.BackgroundId) ?? Backgrounds[0];
        set { if (value is null) return; S.BackgroundId = value.Id; Save(); AppearanceChanged?.Invoke(); }
    }
    public double BackgroundOpacity { get => S.BackgroundOpacity; set { S.BackgroundOpacity = value; Save(); AppearanceChanged?.Invoke(); } }
    public bool AnimationsEnabled { get => S.AnimationsEnabled; set { S.AnimationsEnabled = value; Motion.SetUserEnabled(value); Save(); } }
    public bool PetalsEnabled { get => S.PetalsEnabled; set { S.PetalsEnabled = value; Save(); AppearanceChanged?.Invoke(); } }
    public string Accent
    {
        get => S.AccentTheme;
        set { S.AccentTheme = value; Save(); App.ApplyAccent(value); }
    }

    public double CpuWarn { get => S.CpuTempWarningC; set { S.CpuTempWarningC = Math.Round(value); Save(); } }
    public double CpuCrit { get => S.CpuTempCriticalC; set { S.CpuTempCriticalC = Math.Round(value); Save(); } }
    public double GpuWarn { get => S.GpuTempWarningC; set { S.GpuTempWarningC = Math.Round(value); Save(); } }
    public double GpuCrit { get => S.GpuTempCriticalC; set { S.GpuTempCriticalC = Math.Round(value); Save(); } }
    public double DiskWarn { get => S.DiskTempWarningC; set { S.DiskTempWarningC = Math.Round(value); Save(); } }
    public double DiskCrit { get => S.DiskTempCriticalC; set { S.DiskTempCriticalC = Math.Round(value); Save(); } }

    public double SessionHours { get => S.SessionHistoryHours; set { S.SessionHistoryHours = (int)Math.Round(value); Save(); OnPropertyChanged(nameof(SessionText)); } }
    public string SessionText => $"{S.SessionHistoryHours} ч · применяется после перезапуска";
    public string DefaultRange
    {
        get => S.DefaultHistoryRange;
        set { S.DefaultHistoryRange = value; Save(); }
    }

    public bool ShowSystemProcesses { get => S.ShowSystemProcesses; set { S.ShowSystemProcesses = value; Save(); } }
    public bool GroupByApp { get => S.GroupProcessesByApp; set { S.GroupProcessesByApp = value; Save(); } }
    public string ProcessSort { get => S.ProcessSort; set { S.ProcessSort = value; Save(); } }

    public bool TrayMode { get => S.TrayModeEnabled; set { S.TrayModeEnabled = value; Save(); AppearanceChanged?.Invoke(); } }
    public bool Notifications { get => S.NotificationsEnabled; set { S.NotificationsEnabled = value; Save(); } }

    private void OnCategoriesChanged()
    {
        _svc.SaveSettings();
        Ui.Toast("Категории датчиков применятся после перезапуска NIVORA.", false);
    }

    private async void Reset()
    {
        bool ok = await Ui.Confirm("Сбросить настройки?", "Все параметры NIVORA вернутся к значениям по умолчанию. История и отчёты не затрагиваются.", "Сбросить", true);
        if (!ok) return;
        _svc.ResetSettings();
        Categories = Categories.Select(c => new CategoryToggle(c.Key, c.Title, _svc.Settings, OnCategoriesChanged)).ToList();
        Motion.SetUserEnabled(_svc.Settings.AnimationsEnabled);
        App.ApplyAccent(_svc.Settings.AccentTheme);
        OnPropertyChanged(string.Empty);
        AppearanceChanged?.Invoke();
        Ui.Toast("Настройки сброшены.", false);
    }

    private void ExportSettings()
    {
        var dlg = new SaveFileDialog { Title = "Экспорт настроек", Filter = "JSON (*.json)|*.json", FileName = "nivora-settings.json" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            File.Copy(_svc.SettingsStore.FilePath, dlg.FileName, true);
            Ui.Toast($"Сохранено: {dlg.FileName}", false);
        }
        catch (Exception ex) { Ui.Toast("Не удалось сохранить: " + ex.Message, true); }
    }
}

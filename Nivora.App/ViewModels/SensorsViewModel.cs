using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using Microsoft.Win32;
using Nivora.App.Services;
using Nivora.Core.Enums;
using Nivora.Core.Models;
using Nivora.Infrastructure.Monitoring;

namespace Nivora.App.ViewModels;

public sealed class SensorRow : ObservableObject
{
    private string _value = "—", _min = "—", _max = "—", _updated = "", _note = "";
    private SensorStatus _status;
    private double? _raw;

    public SensorRow(SensorReading r)
    {
        Id = r.Id;
        Name = r.Name;
        Device = r.DeviceName;
        Category = r.Category;
        Unit = r.Unit;
        Source = r.Source;
        CategoryText = CategoryName(r.Category);
        Update(r);
    }

    public string Id { get; }
    public string Name { get; }
    public string Device { get; }
    public SensorCategory Category { get; }
    public string CategoryText { get; }
    public string Unit { get; }
    public string Source { get; }
    public string Value { get => _value; private set => Set(ref _value, value); }
    public double? Raw { get => _raw; private set => Set(ref _raw, value); }
    public string Min { get => _min; private set => Set(ref _min, value); }
    public string Max { get => _max; private set => Set(ref _max, value); }
    public string Updated { get => _updated; private set => Set(ref _updated, value); }
    public string Note { get => _note; private set => Set(ref _note, value); }
    public SensorStatus Status { get => _status; private set => Set(ref _status, value); }
    public DateTimeOffset LastUpdated { get; private set; }
    public SensorReading Reading { get; private set; } = null!;

    public void Update(SensorReading r)
    {
        Reading = r;
        Status = r.Status;
        Raw = r.Value;
        Value = r.Value is double v ? Format(v, r.Unit) : "—";
        Min = r.Min is double mn ? Format(mn, r.Unit) : "—";
        Max = r.Max is double mx ? Format(mx, r.Unit) : "—";
        LastUpdated = r.LastUpdated;
        Updated = r.Status == SensorStatus.Available || r.Status == SensorStatus.StaleData ? Fmt.Ago(r.LastUpdated) : "—";
        Note = r.Status == SensorStatus.StaleData ? "Значение не обновлялось — показано последнее известное" : r.Note ?? "";
    }

    public static string Format(double v, string unit) => unit switch
    {
        "B/s" => Fmt.Rate(v),
        "MHz" => v.ToString("0", Fmt.Ru) + " МГц",
        "°C" => v.ToString("0.0", Fmt.Ru) + " °C",
        "%" => v.ToString("0.0", Fmt.Ru) + "%",
        "W" => v.ToString("0.0", Fmt.Ru) + " Вт",
        "V" => v.ToString("0.000", Fmt.Ru) + " В",
        "A" => v.ToString("0.00", Fmt.Ru) + " А",
        "RPM" => v.ToString("0", Fmt.Ru) + " об/мин",
        "MB" => v.ToString("0", Fmt.Ru) + " МБ",
        "GB" => v.ToString("0.00", Fmt.Ru) + " ГБ",
        "L/h" => v.ToString("0.0", Fmt.Ru) + " л/ч",
        "" => v.ToString("0.###", Fmt.Ru),
        _ => v.ToString("0.###", Fmt.Ru) + " " + unit,
    };

    public static string CategoryName(SensorCategory c) => c switch
    {
        SensorCategory.Cpu => "Процессор",
        SensorCategory.Gpu => "Видеокарта",
        SensorCategory.Ram => "Память",
        SensorCategory.Motherboard => "Материнская плата",
        SensorCategory.Storage => "Накопители",
        SensorCategory.Cooling => "Охлаждение",
        SensorCategory.Psu => "Блок питания",
        SensorCategory.Network => "Сеть",
        SensorCategory.Battery => "Батарея",
        SensorCategory.Controller => "Контроллеры",
        _ => "Прочее",
    };
}

public sealed class CategoryFilter : ObservableObject
{
    private bool _isChecked;
    private int _count;
    private readonly Action _changed;
    public CategoryFilter(SensorCategory? category, string title, Action changed) { Category = category; Title = title; _changed = changed; }
    public SensorCategory? Category { get; }
    public string Title { get; }
    public int Count { get => _count; set { if (Set(ref _count, value)) OnPropertyChanged(nameof(Label)); } }
    public string Label => Category is null ? Title : $"{Title} · {Count}";
    public bool IsChecked { get => _isChecked; set { if (Set(ref _isChecked, value)) _changed(); } }
}

public sealed class SensorsViewModel : PageViewModel, ISensorConsumer
{
    private readonly AppServices _svc;
    private string _search = "";
    private bool _onlyAvailable;
    private string _summary = "Поиск датчиков…";
    private int _available, _denied, _unsupported, _stale, _errors;
    private CategoryFilter? _selectedCategory;

    public SensorsViewModel(AppServices svc)
        : base("sensors", "Датчики", "計測", "計測 · ДАТЧИКИ", "Все обнаруженные датчики, их источник и честный статус")
    {
        _svc = svc;
        View = CollectionViewSource.GetDefaultView(Rows);
        View.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SensorRow.Device)));
        View.SortDescriptions.Add(new SortDescription(nameof(SensorRow.CategoryText), ListSortDirection.Ascending));
        View.SortDescriptions.Add(new SortDescription(nameof(SensorRow.Device), ListSortDirection.Ascending));
        View.Filter = Filter;
        Categories.Add(new CategoryFilter(null, "Все", () => OnCategoryChanged(null)) { IsChecked = true });
        _selectedCategory = Categories[0];
        ExportCommand = new RelayCommand(Export);
    }

    public ObservableCollection<SensorRow> Rows { get; } = [];
    public ICollectionView View { get; }
    public ObservableCollection<CategoryFilter> Categories { get; } = [];
    public RelayCommand ExportCommand { get; }

    public string Search { get => _search; set { if (Set(ref _search, value)) View.Refresh(); } }
    public bool OnlyAvailable { get => _onlyAvailable; set { if (Set(ref _onlyAvailable, value)) View.Refresh(); } }
    public string Summary { get => _summary; private set => Set(ref _summary, value); }
    public int AvailableCount { get => _available; private set => Set(ref _available, value); }
    public int DeniedCount { get => _denied; private set => Set(ref _denied, value); }
    public int UnsupportedCount { get => _unsupported; private set => Set(ref _unsupported, value); }
    public int StaleCount { get => _stale; private set => Set(ref _stale, value); }
    public int ErrorCount { get => _errors; private set => Set(ref _errors, value); }
    public bool ShowAccessBanner => !_svc.Hub.Access.FullAccess;
    public string AccessBanner => _svc.Hub.Access.IsElevated
        ? "NIVORA запущена от имени администратора, но драйвер PawnIO не найден. Датчики процессора, материнской платы и памяти, которым нужен низкоуровневый доступ, помечены как «Не поддерживается». PawnIO — подписанный драйвер, который пользователь устанавливает сам с pawnio.eu; NIVORA драйверы не устанавливает."
        : "Часть датчиков помечена «Нет доступа»: температура, частота и мощность процессора, вентиляторы и напряжения платы читаются только с правами администратора (и драйвером PawnIO). Это ограничение Windows, а не ошибка — значения не подменяются нулями.";

    private void OnCategoryChanged(SensorCategory? category)
    {
        var target = Categories.FirstOrDefault(c => c.Category == category);
        if (target is null) return;
        if (!target.IsChecked)
        {
            if (_selectedCategory == target) target.IsChecked = true; // keep one selected
            return;
        }
        _selectedCategory = target;
        foreach (var c in Categories) if (c != target && c.IsChecked) c.IsChecked = false;
        View.Refresh();
    }

    private bool Filter(object o)
    {
        if (o is not SensorRow r) return false;
        if (_onlyAvailable && r.Status != SensorStatus.Available) return false;
        if (_selectedCategory?.Category is SensorCategory c && r.Category != c) return false;
        if (string.IsNullOrWhiteSpace(_search)) return true;
        return r.Name.Contains(_search, StringComparison.OrdinalIgnoreCase)
               || r.Device.Contains(_search, StringComparison.OrdinalIgnoreCase)
               || r.Source.Contains(_search, StringComparison.OrdinalIgnoreCase);
    }

    public void OnSensors(SensorFrame f)
    {
        var enabled = f.Sensors.Where(s => _svc.Settings.IsCategoryEnabled(s.Category.ToString())).ToList();
        var map = Rows.ToDictionary(r => r.Id);
        bool structural = false;
        foreach (var s in enabled)
        {
            if (map.TryGetValue(s.Id, out var row)) row.Update(s);
            else { Rows.Add(new SensorRow(s)); structural = true; }
        }
        var ids = enabled.Select(s => s.Id).ToHashSet();
        for (int i = Rows.Count - 1; i >= 0; i--)
            if (!ids.Contains(Rows[i].Id)) { Rows.RemoveAt(i); structural = true; }

        foreach (var cat in enabled.Select(s => s.Category).Distinct().OrderBy(c => c))
            if (Categories.All(c => c.Category != cat))
            {
                var captured = cat;
                Categories.Add(new CategoryFilter(cat, SensorRow.CategoryName(cat), () => OnCategoryChanged(captured)));
            }
        foreach (var c in Categories.Where(c => c.Category.HasValue)) c.Count = enabled.Count(s => s.Category == c.Category);

        AvailableCount = enabled.Count(s => s.Status == SensorStatus.Available);
        DeniedCount = enabled.Count(s => s.Status == SensorStatus.AccessDenied);
        UnsupportedCount = enabled.Count(s => s.Status == SensorStatus.Unsupported);
        StaleCount = enabled.Count(s => s.Status == SensorStatus.StaleData);
        ErrorCount = enabled.Count(s => s.Status is SensorStatus.Error or SensorStatus.TemporarilyUnavailable);
        Summary = $"{enabled.Count} датчиков на {enabled.Select(s => s.DeviceName).Distinct().Count()} устройствах · опрос {f.PollDuration.TotalMilliseconds:0} мс";
        if (structural || _onlyAvailable) View.Refresh();
    }

    private async void Export()
    {
        var dlg = new SaveFileDialog
        {
            Title = "Экспорт датчиков",
            Filter = "CSV (*.csv)|*.csv",
            FileName = $"nivora-sensors-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            await _svc.Exporter.ExportSensorsCsvAsync(dlg.FileName, Rows.Select(r => r.Reading));
            Ui.Toast($"Сохранено: {dlg.FileName}", false);
        }
        catch (Exception ex)
        {
            Ui.Toast("Не удалось сохранить файл: " + ex.Message, true);
        }
    }
}

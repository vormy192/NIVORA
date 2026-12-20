using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Media;
using Nivora.App.Services;
using Nivora.Core.Models;

namespace Nivora.App.ViewModels;

public enum ServiceFilter { All, Running, Stopped, Automatic, Disabled }

/// <summary>Read-only Windows services list with search, filters and details.</summary>
public sealed class ServicesViewModel : PageViewModel
{
    private readonly AppServices _svc;
    private string _search = "";
    private ServiceFilter _filter = ServiceFilter.All;
    private ServiceInfo? _selected;
    private bool _isLoading;
    private string _summary = "";

    public ServicesViewModel(AppServices svc)
        : base("services", "Службы", "役務", "役務 · СЛУЖБЫ", "Службы Windows: состояние, тип запуска, процесс — только просмотр")
    {
        _svc = svc;
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = Filter;
        RefreshCommand = new RelayCommand(() => _ = LoadAsync());
        OpenProcessCommand = new RelayCommand(() => { if (Selected?.Pid is int pid) Ui.Navigate("processes", pid); }, () => Selected?.Pid is > 0);
        OpenLocationCommand = new RelayCommand(() =>
        {
            var exe = Infrastructure.Services.StartupMonitoringService.ExtractExecutable(Selected?.ExecutablePath ?? "");
            if (!ShellActions.OpenLocation(exe)) Ui.Toast("Файл службы недоступен.", true);
        }, () => !string.IsNullOrEmpty(Selected?.ExecutablePath));
        CopyNameCommand = new RelayCommand(() => { ShellActions.Copy(Selected?.ServiceName); Ui.Toast("Имя службы скопировано", false); }, () => Selected is not null);
    }

    public ObservableCollection<ServiceInfo> Items { get; } = [];
    public ICollectionView View { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand OpenProcessCommand { get; }
    public RelayCommand OpenLocationCommand { get; }
    public RelayCommand CopyNameCommand { get; }
    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }
    public string Summary { get => _summary; private set => Set(ref _summary, value); }
    public string Search { get => _search; set { if (Set(ref _search, value)) View.Refresh(); } }
    public ServiceFilter FilterMode { get => _filter; set { if (Set(ref _filter, value)) View.Refresh(); } }
    public ServiceInfo? Selected { get => _selected; set { if (Set(ref _selected, value)) OnPropertyChanged(nameof(HasSelection)); } }
    public bool HasSelection => _selected is not null;

    protected override void OnActivated()
    {
        if (Items.Count == 0) _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        try
        {
            var list = await Task.Run(_svc.Services.GetServices);
            var selectedName = Selected?.ServiceName;
            Items.Clear();
            foreach (var s in list) Items.Add(s);
            Selected = Items.FirstOrDefault(s => s.ServiceName == selectedName);
            Summary = $"{list.Count} служб · выполняется {list.Count(s => s.Status == "Выполняется")} · отключено {list.Count(s => s.StartupType == "Отключена")}";
        }
        catch (Exception ex)
        {
            Ui.Toast("Не удалось получить список служб: " + ex.Message, true);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private bool Filter(object o)
    {
        if (o is not ServiceInfo s) return false;
        bool pass = _filter switch
        {
            ServiceFilter.Running => s.Status == "Выполняется",
            ServiceFilter.Stopped => s.Status == "Остановлена",
            ServiceFilter.Automatic => s.StartupType.StartsWith("Автоматически"),
            ServiceFilter.Disabled => s.StartupType == "Отключена",
            _ => true,
        };
        if (!pass) return false;
        if (string.IsNullOrWhiteSpace(_search)) return true;
        return s.DisplayName.Contains(_search, StringComparison.OrdinalIgnoreCase)
               || s.ServiceName.Contains(_search, StringComparison.OrdinalIgnoreCase)
               || s.Description.Contains(_search, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class StartupItem : ObservableObject
{
    private readonly StartupViewModel _owner;
    private StartupEntry _entry;
    private bool _isBusy;

    public StartupItem(StartupEntry entry, StartupViewModel owner)
    {
        _entry = entry;
        _owner = owner;
        Icon = IconCache.Get(entry.Path);
    }

    public StartupEntry Entry => _entry;
    public ImageSource? Icon { get; }
    public string Name => _entry.Name;
    public string Path => _entry.Path;
    public string Command => _entry.Command;
    public string Source => _entry.Source;
    public string Publisher => string.IsNullOrWhiteSpace(_entry.Publisher) ? "Издатель не указан" : _entry.Publisher;
    public string Signature => _entry.SignatureStatus;
    public int SignatureLevel => _entry.SignatureStatus.StartsWith("Подписан") ? 0 : _entry.SignatureStatus == "Файл не найден" ? 1 : 2;
    public bool CanModify => _entry.CanModify;
    public string AccessHint => _entry.CanModify ? "" : "Запись для всех пользователей — изменение требует прав администратора";
    public bool IsBusy { get => _isBusy; set => Set(ref _isBusy, value); }

    /// <summary>Bound to the toggle; asks for confirmation before writing anything.</summary>
    public bool IsEnabled
    {
        get => _entry.IsEnabled;
        set
        {
            if (value == _entry.IsEnabled) return;
            _ = _owner.ToggleAsync(this, value);
        }
    }

    public void Apply(StartupEntry entry)
    {
        _entry = entry;
        OnPropertyChanged(string.Empty);
    }

    public void Refresh() => OnPropertyChanged(nameof(IsEnabled));
}

/// <summary>Startup manager: safe enable/disable via StartupApproved, entries are never deleted.</summary>
public sealed class StartupViewModel : PageViewModel
{
    private readonly AppServices _svc;
    private bool _isLoading;
    private string _summary = "";
    private string _search = "";

    public StartupViewModel(AppServices svc)
        : base("startup", "Автозагрузка", "起動", "起動 · АВТОЗАГРУЗКА", "Программы, которые запускаются вместе с Windows")
    {
        _svc = svc;
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = o => o is StartupItem i && (string.IsNullOrWhiteSpace(_search) || i.Name.Contains(_search, StringComparison.OrdinalIgnoreCase) || i.Publisher.Contains(_search, StringComparison.OrdinalIgnoreCase) || i.Path.Contains(_search, StringComparison.OrdinalIgnoreCase));
        RefreshCommand = new RelayCommand(() => _ = LoadAsync());
        OpenLocationCommand = new RelayCommand(p => { if (p is StartupItem i && !ShellActions.OpenLocation(i.Path)) Ui.Toast("Файл не найден.", true); });
        PropertiesCommand = new RelayCommand(p => { if (p is StartupItem i && !ShellActions.ShowProperties(i.Path)) Ui.Toast("Свойства файла недоступны.", true); });
    }

    public ObservableCollection<StartupItem> Items { get; } = [];
    public ICollectionView View { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand OpenLocationCommand { get; }
    public RelayCommand PropertiesCommand { get; }
    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }
    public string Summary { get => _summary; private set => Set(ref _summary, value); }
    public string Search { get => _search; set { if (Set(ref _search, value)) View.Refresh(); } }
    public string SafetyNote => "Отключение работает так же, как в Диспетчере задач: NIVORA ставит отметку «отключено» в StartupApproved и никогда не удаляет саму запись. Включить программу обратно можно в любой момент.";

    protected override void OnActivated()
    {
        if (Items.Count == 0) _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        try
        {
            var entries = await Task.Run(_svc.Startup.GetEntries);
            CollectionSync.Sync(Items, entries, e => e.Id, i => i.Entry.Id, e => new StartupItem(e, this), (i, e) => i.Apply(e));
            UpdateSummary();
        }
        catch (Exception ex)
        {
            Ui.Toast("Не удалось прочитать автозагрузку: " + ex.Message, true);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void UpdateSummary() =>
        Summary = $"{Items.Count} записей · включено {Items.Count(i => i.Entry.IsEnabled)} · отключено {Items.Count(i => !i.Entry.IsEnabled)}";

    public async Task ToggleAsync(StartupItem item, bool enable)
    {
        if (!item.CanModify)
        {
            item.Refresh();
            Ui.Toast("Эта запись относится ко всем пользователям (HKLM или общая папка). Для её изменения перезапустите NIVORA от имени администратора — кнопка внизу боковой панели.", true);
            return;
        }
        bool ok = await Ui.Confirm(
            enable ? $"Включить «{item.Name}»?" : $"Отключить «{item.Name}»?",
            enable
                ? $"Программа будет запускаться вместе с Windows.\n\n{item.Path}"
                : $"Программа перестанет запускаться вместе с Windows. Запись не удаляется — её можно включить обратно.\n\n{item.Path}",
            enable ? "Включить" : "Отключить", false);
        if (!ok) { item.Refresh(); return; }
        item.IsBusy = true;
        var result = await Task.Run(() => _svc.Startup.SetEntryEnabled(item.Entry, enable, true));
        item.IsBusy = false;
        Ui.Toast(result.Message, !result.Success);
        if (result.Success) item.Apply(item.Entry with { IsEnabled = enable }); else item.Refresh();
        UpdateSummary();
    }
}

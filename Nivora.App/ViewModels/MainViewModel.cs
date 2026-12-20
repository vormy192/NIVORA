using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using Nivora.App.Services;
using Nivora.Core.Enums;
using Nivora.Core.Models;
using Nivora.Infrastructure.Monitoring;
using Nivora.Infrastructure.Windows;

namespace Nivora.App.ViewModels;

public interface ISensorConsumer { void OnSensors(SensorFrame frame); }
public interface IIoConsumer { void OnIo(IoFrame frame); }
public interface IProcessConsumer { void OnProcesses(ProcessFrame frame); }
public interface IInventoryConsumer { void OnInventory(SystemInfo info); }

public sealed class NavItem : ObservableObject
{
    private bool _isSelected;
    public NavItem(PageViewModel page, string icon, bool groupStart = false)
    {
        Page = page;
        IconKey = icon;
        GroupStart = groupStart;
    }
    public PageViewModel Page { get; }
    public string IconKey { get; }
    public bool GroupStart { get; }
    public object? Icon => Application.Current.TryFindResource(IconKey);
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
}

public sealed class DialogViewModel : ObservableObject
{
    private readonly TaskCompletionSource<bool> _tcs = new();
    public DialogViewModel(string title, string message, string confirm, bool danger)
    {
        Title = title;
        Message = message;
        ConfirmText = confirm;
        IsDanger = danger;
        ConfirmCommand = new RelayCommand(() => _tcs.TrySetResult(true));
        CancelCommand = new RelayCommand(() => _tcs.TrySetResult(false));
    }
    public string Title { get; }
    public string Message { get; }
    public string ConfirmText { get; }
    public bool IsDanger { get; }
    public RelayCommand ConfirmCommand { get; }
    public RelayCommand CancelCommand { get; }
    public Task<bool> Result => _tcs.Task;
}

/// <summary>Shell view model: navigation, global status, dialogs, toasts and frame dispatching.</summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly AppServices _svc;
    private readonly Dispatcher _dispatcher;
    private PageViewModel _current;
    private DialogViewModel? _dialog;
    private string? _toast;
    private bool _toastIsError;
    private readonly DispatcherTimer _toastTimer;
    private SensorFrame? _pendingSensors;
    private IoFrame? _pendingIo;
    private ProcessFrame? _pendingProcesses;
    private int _sensorsQueued, _ioQueued, _procQueued;
    private string _cpuMini = "—", _gpuMini = "—", _ramMini = "—", _liveText = "Запуск датчиков…";
    private double _cpuMiniValue, _gpuMiniValue, _ramMiniValue;

    public MainViewModel(AppServices services)
    {
        _svc = services;
        _dispatcher = Application.Current.Dispatcher;
        Access = services.Hub.Access;

        Overview = new OverviewViewModel(services);
        Hardware = new HardwareViewModel(services);
        Sensors = new SensorsViewModel(services);
        Processes = new ProcessesViewModel(services);
        ProcessTree = new ProcessTreeViewModel(services, Processes);
        Cooling = new CoolingViewModel(services);
        Storage = new StorageViewModel(services);
        Network = new NetworkViewModel(services);
        Services = new ServicesViewModel(services);
        Startup = new StartupViewModel(services);
        History = new HistoryViewModel(services);
        Reports = new ReportsViewModel(services, Processes);
        Settings = new SettingsViewModel(services) { Tiles = Overview.TileList };

        NavItems =
        [
            new NavItem(Overview, "IconOverview"),
            new NavItem(Hardware, "IconHardware"),
            new NavItem(Sensors, "IconSensors"),
            new NavItem(Processes, "IconProcesses", true),
            new NavItem(ProcessTree, "IconTree"),
            new NavItem(Cooling, "IconCooling", true),
            new NavItem(Storage, "IconStorage"),
            new NavItem(Network, "IconNetwork"),
            new NavItem(Services, "IconServices", true),
            new NavItem(Startup, "IconStartup"),
            new NavItem(History, "IconHistory", true),
            new NavItem(Reports, "IconReports"),
            new NavItem(Settings, "IconSettings"),
        ];
        _current = Overview;
        NavItems[0].IsSelected = true;
        Overview.IsActive = true;

        NavigateCommand = new RelayCommand(p => { if (p is NavItem n) NavigateTo(n.Page); });
        RestartElevatedCommand = new RelayCommand(RestartElevated);
        DismissToastCommand = new RelayCommand(() => Toast = null);

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); Toast = null; };

        Ui.Confirm = ConfirmAsync;
        Ui.Toast = ShowToast;
        Ui.Navigate = (key, arg) =>
        {
            var page = NavItems.FirstOrDefault(n => n.Page.Key == key)?.Page;
            if (page is null) return;
            NavigateTo(page);
            if (arg is int pid && page is ProcessesViewModel pvm) pvm.SelectPid(pid);
        };

        var hub = services.Hub;
        hub.SensorsUpdated += f => { _pendingSensors = f; if (Interlocked.Exchange(ref _sensorsQueued, 1) == 0) _dispatcher.BeginInvoke(DispatcherPriority.Background, FlushSensors); };
        hub.IoUpdated += f => { _pendingIo = f; if (Interlocked.Exchange(ref _ioQueued, 1) == 0) _dispatcher.BeginInvoke(DispatcherPriority.Background, FlushIo); };
        hub.ProcessesUpdated += f => { _pendingProcesses = f; if (Interlocked.Exchange(ref _procQueued, 1) == 0) _dispatcher.BeginInvoke(DispatcherPriority.Background, FlushProcesses); };
        hub.InventoryReady += info => _dispatcher.BeginInvoke(() => DispatchInventory(info));
    }

    public OverviewViewModel Overview { get; }
    public HardwareViewModel Hardware { get; }
    public SensorsViewModel Sensors { get; }
    public ProcessesViewModel Processes { get; }
    public ProcessTreeViewModel ProcessTree { get; }
    public CoolingViewModel Cooling { get; }
    public StorageViewModel Storage { get; }
    public NetworkViewModel Network { get; }
    public ServicesViewModel Services { get; }
    public StartupViewModel Startup { get; }
    public HistoryViewModel History { get; }
    public ReportsViewModel Reports { get; }
    public SettingsViewModel Settings { get; }

    public IReadOnlyList<NavItem> NavItems { get; }
    public RelayCommand NavigateCommand { get; }
    public RelayCommand RestartElevatedCommand { get; }
    public RelayCommand DismissToastCommand { get; }
    public SensorAccessInfo Access { get; }

    public bool IsElevated => Access.IsElevated;
    public string AccessTitle => Access.FullAccess ? "Полный доступ к датчикам" : Access.IsElevated ? "Администратор · без PawnIO" : "Стандартный режим";
    public string AccessText => Access.FullAccess
        ? "NIVORA читает все доступные датчики материнской платы и процессора."
        : Access.IsElevated
            ? "Температуры CPU и датчики платы требуют драйвер PawnIO (устанавливается отдельно, NIVORA его не ставит)."
            : "Температуры и частоты CPU, вентиляторы платы и SMART SATA доступны только с правами администратора.";

    public PageViewModel CurrentPage
    {
        get => _current;
        private set => Set(ref _current, value);
    }

    public DialogViewModel? Dialog { get => _dialog; private set => Set(ref _dialog, value); }
    public string? Toast { get => _toast; private set => Set(ref _toast, value); }
    public bool ToastIsError { get => _toastIsError; private set => Set(ref _toastIsError, value); }

    public string CpuMini { get => _cpuMini; private set => Set(ref _cpuMini, value); }
    public string GpuMini { get => _gpuMini; private set => Set(ref _gpuMini, value); }
    public string RamMini { get => _ramMini; private set => Set(ref _ramMini, value); }
    public double CpuMiniValue { get => _cpuMiniValue; private set => Set(ref _cpuMiniValue, value); }
    public double GpuMiniValue { get => _gpuMiniValue; private set => Set(ref _gpuMiniValue, value); }
    public double RamMiniValue { get => _ramMiniValue; private set => Set(ref _ramMiniValue, value); }
    public string LiveText { get => _liveText; private set => Set(ref _liveText, value); }

    /// <summary>Raised on the UI thread after each sensor frame (tray tooltip, alerts).</summary>
    public event Action<SensorFrame>? SensorsDispatched;

    public void NavigateTo(PageViewModel page)
    {
        if (page == _current) return;
        _current.IsActive = false;
        foreach (var n in NavItems) n.IsSelected = n.Page == page;
        CurrentPage = page;
        _svc.Hub.ProcessesVisible = page is ProcessesViewModel or ProcessTreeViewModel or OverviewViewModel;
        page.IsActive = true;
        // feed the freshly activated page with the latest data immediately
        var hub = _svc.Hub;
        if (hub.System is { } sys && page is IInventoryConsumer ic) ic.OnInventory(sys);
        if (hub.LastSensors is { } s && page is ISensorConsumer sc) sc.OnSensors(s);
        if (hub.LastIo is { } io && page is IIoConsumer ioc) ioc.OnIo(io);
        if (hub.LastProcesses is { } pf && page is IProcessConsumer pc && page is not ProcessesViewModel) pc.OnProcesses(pf);
    }

    private void FlushSensors()
    {
        Interlocked.Exchange(ref _sensorsQueued, 0);
        var f = _pendingSensors;
        if (f is null) return;
        try
        {
            if (f.Cpu is { } cpu) { CpuMini = Fmt.Percent(cpu.TotalLoad); CpuMiniValue = cpu.TotalLoad; }
            var gpu = f.Gpus.FirstOrDefault();
            GpuMini = Fmt.Percent(gpu?.LoadPercent);
            GpuMiniValue = gpu?.LoadPercent ?? 0;
            if (f.Memory is { } m) { RamMini = Fmt.Percent(m.UsedPercent); RamMiniValue = m.UsedPercent; }
            int available = f.Sensors.Count(s => s.Status == SensorStatus.Available);
            LiveText = $"{_svc.Settings.PollingIntervalMs / 1000.0:0.#} с · {available} датчиков";

            foreach (var p in ActivePages()) if (p is ISensorConsumer c) c.OnSensors(f);
            SensorsDispatched?.Invoke(f);
        }
        catch (Exception ex) { ShowToast("Ошибка обновления интерфейса: " + ex.Message, true); }
    }

    private void FlushIo()
    {
        Interlocked.Exchange(ref _ioQueued, 0);
        var f = _pendingIo;
        if (f is null) return;
        foreach (var p in ActivePages()) if (p is IIoConsumer c) c.OnIo(f);
    }

    private void FlushProcesses()
    {
        Interlocked.Exchange(ref _procQueued, 0);
        var f = _pendingProcesses;
        if (f is null) return;
        Processes.OnProcesses(f); // the process model is always kept current (histories, details)
        foreach (var p in ActivePages()) if (p is IProcessConsumer c && p != Processes) c.OnProcesses(f);
    }

    private void DispatchInventory(SystemInfo info)
    {
        foreach (var n in NavItems) if (n.Page is IInventoryConsumer c) c.OnInventory(info);
    }

    private IEnumerable<PageViewModel> ActivePages()
    {
        yield return _current;
    }

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText, bool danger)
    {
        var d = new DialogViewModel(title, message, confirmText, danger);
        Dialog = d;
        var result = await d.Result;
        Dialog = null;
        return result;
    }

    public void ShowToast(string message, bool isError)
    {
        ToastIsError = isError;
        Toast = message;
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(isError ? 8 : 5);
        _toastTimer.Start();
    }

    private async void RestartElevated()
    {
        bool ok = await ConfirmAsync(
            "Перезапуск с правами администратора",
            "Права администратора нужны, чтобы читать низкоуровневые датчики: температуру, частоты и мощность процессора, вентиляторы и напряжения материнской платы, SMART SATA-дисков, а также изменять автозагрузку для всех пользователей и завершать системные процессы.\n\nДля датчиков процессора и платы дополнительно нужен драйвер PawnIO — NIVORA не устанавливает драйверы автоматически.\n\nWindows покажет запрос контроля учётных записей.",
            "Перезапустить", false);
        if (!ok) return;
        if (Elevation.RestartElevated("--elevated-restart"))
            ((App)Application.Current).ExitApplication();
        else
            ShowToast("Запуск с правами администратора отменён.", false);
    }
}

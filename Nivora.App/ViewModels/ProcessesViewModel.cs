using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Media;
using Nivora.App.Controls;
using Nivora.App.Services;
using Nivora.Core.Enums;
using Nivora.Core.Models;
using Nivora.Core.Monitoring;
using Nivora.Infrastructure.Monitoring;

namespace Nivora.App.ViewModels;

public sealed class ProcessRow : ObservableObject
{
    private ProcessInfo _info;
    private ImageSource? _icon;

    public ProcessRow(ProcessInfo info)
    {
        _info = info;
        Key = info.Key;
        CpuHistory = new TimeSeries($"p{Key}.cpu", "CPU", "%", 900, 10);
        MemHistory = new TimeSeries($"p{Key}.mem", "Память", "B", 900, 10);
        IoHistory = new TimeSeries($"p{Key}.io", "Ввод-вывод", "B/s", 900, 10);
        GpuHistory = new TimeSeries($"p{Key}.gpu", "GPU", "%", 900, 10);
        Record(info);
    }

    public string Key { get; }
    public ProcessInfo Info => _info;
    public ImageSource? Icon => _icon ??= IconCache.Get(_info.ExecutablePath);
    public TimeSeries CpuHistory { get; }
    public TimeSeries MemHistory { get; }
    public TimeSeries IoHistory { get; }
    public TimeSeries GpuHistory { get; }

    public int Pid => _info.Pid;
    public int ParentPid => _info.ParentPid;
    public string Name => _info.Name;
    public string User => _info.Username;
    public string Status => _info.Status;
    public bool IsHung => _info.Status == "Не отвечает";
    public bool IsSuspended => _info.Status == "Приостановлен";
    public double Cpu => _info.CpuPercent;
    public string CpuText => _info.CpuPercent > 0 ? _info.CpuPercent.ToString("0.0", Fmt.Ru) + "%" : "0%";
    public TimeSpan CpuTime => _info.CpuTime;
    public string CpuTimeText => Fmt.CpuTime(_info.CpuTime);
    public long Memory => _info.PrivateWorkingSetBytes > 0 ? _info.PrivateWorkingSetBytes : _info.WorkingSetBytes;
    public string MemoryText => Fmt.Bytes(Memory);
    public long WorkingSet => _info.WorkingSetBytes;
    public string WorkingSetText => Fmt.Bytes(_info.WorkingSetBytes);
    public long Commit => _info.CommitSizeBytes;
    public string CommitText => Fmt.Bytes(_info.CommitSizeBytes);
    public double Gpu => _info.GpuPercent ?? 0;
    public string GpuText => _info.GpuPercent is double g ? (g > 0 ? g.ToString("0.0", Fmt.Ru) + "%" : "0%") : "—";
    public long GpuMemory => _info.GpuMemoryBytes ?? 0;
    public string GpuMemoryText => _info.GpuMemoryBytes is long gm && gm > 0 ? Fmt.Bytes(gm) : "—";
    public double DiskRead => _info.DiskReadBytesPerSec;
    public string DiskReadText => _info.DiskReadBytesPerSec > 0 ? Fmt.Rate(_info.DiskReadBytesPerSec) : "0";
    public double DiskWrite => _info.DiskWriteBytesPerSec;
    public string DiskWriteText => _info.DiskWriteBytesPerSec > 0 ? Fmt.Rate(_info.DiskWriteBytesPerSec) : "0";
    public int Connections => _info.NetworkConnections ?? 0;
    public int Threads => _info.ThreadCount;
    public int Handles => _info.HandleCount;
    public DateTimeOffset? StartTime => _info.StartTime;
    public string StartText => _info.StartTime?.ToString("dd.MM HH:mm:ss") ?? "—";
    public string Arch => string.IsNullOrEmpty(_info.Architecture) ? "—" : _info.Architecture;
    public string Path => string.IsNullOrEmpty(_info.ExecutablePath) ? (_info.Username is "Нет доступа" ? "Нет доступа" : "—") : _info.ExecutablePath;
    public string CommandLine => string.IsNullOrEmpty(_info.CommandLine) ? "—" : _info.CommandLine;
    public bool IsSystem => _info.IsSystem;
    public bool IsProtected => _info.IsProtected;
    public bool AccessDenied => _info.Username == "Нет доступа";
    public int Session => _info.SessionId;

    public void Update(ProcessInfo info)
    {
        _info = info;
        Record(info);
        OnPropertyChanged(string.Empty); // refresh all bindings of this row in one notification
    }

    private void Record(ProcessInfo info)
    {
        var now = DateTime.Now;
        CpuHistory.Add(now, info.CpuPercent);
        MemHistory.Add(now, info.PrivateWorkingSetBytes > 0 ? info.PrivateWorkingSetBytes : info.WorkingSetBytes);
        IoHistory.Add(now, info.IoBytesPerSec);
        if (info.GpuPercent is double g) GpuHistory.Add(now, g);
    }
}

public sealed class ProcessGroupRow : ObservableObject
{
    private ProcessGroup _group;
    public ProcessGroupRow(ProcessGroup g, string? path) { _group = g; Icon = IconCache.Get(path); }
    public ImageSource? Icon { get; }
    public string Name => _group.Name;
    public int Count => _group.Count;
    public double Cpu => _group.CpuPercent;
    public string CpuText => _group.CpuPercent.ToString("0.0", Fmt.Ru) + "%";
    public long Memory => _group.MemoryBytes;
    public string MemoryText => Fmt.Bytes(_group.MemoryBytes);
    public double Gpu => _group.GpuPercent ?? 0;
    public string GpuText => _group.GpuPercent is double g ? g.ToString("0.0", Fmt.Ru) + "%" : "—";
    public double Io => _group.IoBytesPerSec;
    public string IoText => Fmt.Rate(_group.IoBytesPerSec);
    public string Pids => string.Join(", ", _group.Pids.Take(12)) + (_group.Pids.Count > 12 ? "…" : "");
    public void Update(ProcessGroup g) { _group = g; OnPropertyChanged(string.Empty); }
}

public sealed class ProcessesViewModel : PageViewModel, IProcessConsumer
{
    private readonly AppServices _svc;
    private readonly Dictionary<string, ProcessRow> _byKey = new();
    private string _search = "";
    private ProcessFilter _filter = ProcessFilter.All;
    private bool _groupByApp;
    private ProcessRow? _selected;
    private string _summary = "Загрузка списка процессов…";
    private ChartModel? _detailCpu, _detailMem, _detailIo;
    private int _pendingSelectPid = -1;

    public ProcessesViewModel(AppServices svc)
        : base("processes", "Процессы", "工程", "工程 · ПРОЦЕССЫ", "Полный диспетчер процессов: ресурсы, сведения и безопасные действия")
    {
        _svc = svc;
        _groupByApp = svc.Settings.GroupProcessesByApp;
        _filter = svc.Settings.ShowSystemProcesses ? ProcessFilter.All : ProcessFilter.User;
        var view = (ListCollectionView)CollectionViewSource.GetDefaultView(Rows);
        view.IsLiveSorting = true;
        foreach (var p in new[] { nameof(ProcessRow.Cpu), nameof(ProcessRow.Memory), nameof(ProcessRow.WorkingSet), nameof(ProcessRow.Commit), nameof(ProcessRow.Gpu),
                     nameof(ProcessRow.GpuMemory), nameof(ProcessRow.DiskRead), nameof(ProcessRow.DiskWrite), nameof(ProcessRow.Threads), nameof(ProcessRow.Handles),
                     nameof(ProcessRow.CpuTime), nameof(ProcessRow.Connections), nameof(ProcessRow.Status) })
            view.LiveSortingProperties.Add(p);
        view.SortDescriptions.Add(new SortDescription(svc.Settings.ProcessSort switch
        {
            "Memory" => nameof(ProcessRow.Memory),
            "Name" => nameof(ProcessRow.Name),
            _ => nameof(ProcessRow.Cpu),
        }, svc.Settings.ProcessSort == "Name" ? ListSortDirection.Ascending : ListSortDirection.Descending));
        view.Filter = Filter;
        View = view;

        var gview = (ListCollectionView)CollectionViewSource.GetDefaultView(Groups);
        gview.IsLiveSorting = true;
        gview.LiveSortingProperties.Add(nameof(ProcessGroupRow.Cpu));
        gview.LiveSortingProperties.Add(nameof(ProcessGroupRow.Memory));
        gview.SortDescriptions.Add(new SortDescription(nameof(ProcessGroupRow.Cpu), ListSortDirection.Descending));
        GroupView = gview;

        EndTaskCommand = new RelayCommand(p => EndTask(p as ProcessRow ?? Selected), p => (p as ProcessRow ?? Selected) is { IsProtected: false });
        OpenLocationCommand = new RelayCommand(p => OpenLocation(p as ProcessRow ?? Selected), p => (p as ProcessRow ?? Selected) is { } r && System.IO.File.Exists(r.Info.ExecutablePath));
        PropertiesCommand = new RelayCommand(p => ShowProperties(p as ProcessRow ?? Selected), p => (p as ProcessRow ?? Selected) is { } r && System.IO.File.Exists(r.Info.ExecutablePath));
        CopyCommand = new RelayCommand(Copy);
        RefreshCommand = new RelayCommand(() => svc.Hub.RefreshProcessesNow());
        SelectParentCommand = new RelayCommand(() => { if (Selected is { } s) SelectPid(s.ParentPid); }, () => Selected is { } s && Rows.Any(r => r.Pid == s.ParentPid));
        ShowInTreeCommand = new RelayCommand(() => { if (Selected is { } s) Ui.Navigate("tree", s.Pid); }, () => Selected is not null);
        CloseDetailsCommand = new RelayCommand(() => Selected = null);
    }

    public ObservableCollection<ProcessRow> Rows { get; } = [];
    public ObservableCollection<ProcessGroupRow> Groups { get; } = [];
    public ICollectionView View { get; }
    public ICollectionView GroupView { get; }
    public RelayCommand EndTaskCommand { get; }
    public RelayCommand OpenLocationCommand { get; }
    public RelayCommand PropertiesCommand { get; }
    public RelayCommand CopyCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand SelectParentCommand { get; }
    public RelayCommand ShowInTreeCommand { get; }
    public RelayCommand CloseDetailsCommand { get; }

    public IReadOnlyCollection<ProcessRow> AllRows => _byKey.Values;

    public string Search { get => _search; set { if (Set(ref _search, value)) View.Refresh(); } }
    public ProcessFilter FilterMode
    {
        get => _filter;
        set
        {
            if (!Set(ref _filter, value)) return;
            _svc.Settings.ShowSystemProcesses = value != ProcessFilter.User;
            _svc.SaveSettings();
            View.Refresh();
        }
    }
    public bool GroupByApp
    {
        get => _groupByApp;
        set
        {
            if (!Set(ref _groupByApp, value)) return;
            _svc.Settings.GroupProcessesByApp = value;
            _svc.SaveSettings();
            if (_svc.Hub.LastProcesses is { } f) UpdateGroups(f.Processes);
        }
    }
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    public ProcessRow? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            OnPropertyChanged(nameof(HasSelection));
            BuildDetailCharts();
        }
    }
    public bool HasSelection => _selected is not null;
    public ChartModel? DetailCpu { get => _detailCpu; private set => Set(ref _detailCpu, value); }
    public ChartModel? DetailMem { get => _detailMem; private set => Set(ref _detailMem, value); }
    public ChartModel? DetailIo { get => _detailIo; private set => Set(ref _detailIo, value); }

    private void BuildDetailCharts()
    {
        if (_selected is null) { DetailCpu = DetailMem = DetailIo = null; return; }
        var cpu = new ChartModel(ValueFormat.Percent, HistoryRange.FiveMinutes);
        cpu.Series.Add(new ChartSeries("cpu", "CPU", Ui.Res("SeriesCpuBrush"), source: _selected.CpuHistory));
        if (_selected.Info.GpuPercent.HasValue)
            cpu.Series.Add(new ChartSeries("gpu", "GPU", Ui.Res("SeriesGpuBrush"), source: _selected.GpuHistory));
        var mem = new ChartModel(ValueFormat.Bytes, HistoryRange.FiveMinutes);
        mem.Series.Add(new ChartSeries("mem", "Память", Ui.Res("SeriesRamBrush"), source: _selected.MemHistory));
        var io = new ChartModel(ValueFormat.BytesPerSec, HistoryRange.FiveMinutes);
        io.Series.Add(new ChartSeries("io", "Ввод-вывод", Ui.Res("SeriesDiskBrush"), source: _selected.IoHistory));
        DetailCpu = cpu;
        DetailMem = mem;
        DetailIo = io;
    }

    private bool Filter(object o)
    {
        if (o is not ProcessRow r) return false;
        if (_filter == ProcessFilter.User && r.IsSystem) return false;
        if (_filter == ProcessFilter.System && !r.IsSystem) return false;
        if (string.IsNullOrWhiteSpace(_search)) return true;
        var s = _search.Trim();
        return r.Name.Contains(s, StringComparison.OrdinalIgnoreCase)
               || r.Pid.ToString() == s
               || r.User.Contains(s, StringComparison.OrdinalIgnoreCase)
               || r.Info.ExecutablePath.Contains(s, StringComparison.OrdinalIgnoreCase)
               || r.Info.CommandLine.Contains(s, StringComparison.OrdinalIgnoreCase);
    }

    public void SelectPid(int pid)
    {
        var row = Rows.FirstOrDefault(r => r.Pid == pid);
        if (row is null) { _pendingSelectPid = pid; return; }
        if (!Filter(row)) { Search = ""; FilterMode = ProcessFilter.All; }
        GroupByApp = false;
        Selected = row;
        _pendingSelectPid = -1;
    }

    public void OnProcesses(ProcessFrame f)
    {
        var seen = new HashSet<string>();
        foreach (var p in f.Processes)
        {
            seen.Add(p.Key);
            if (_byKey.TryGetValue(p.Key, out var row)) row.Update(p);
            else
            {
                row = new ProcessRow(p);
                _byKey[p.Key] = row;
                Rows.Add(row);
            }
        }
        foreach (var gone in _byKey.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            var row = _byKey[gone];
            _byKey.Remove(gone);
            Rows.Remove(row);
            if (Selected == row) Selected = null;
        }
        if (_pendingSelectPid > 0) SelectPid(_pendingSelectPid);
        if (_groupByApp) UpdateGroups(f.Processes);

        double cpu = f.Processes.Where(p => p.Pid != 0).Sum(p => p.CpuPercent);
        Summary = $"{f.Processes.Count} процессов · {f.Processes.Sum(p => p.ThreadCount):N0} потоков · {f.Processes.Sum(p => (long)p.HandleCount):N0} дескрипторов · CPU {Math.Min(100, cpu):0}%";
    }

    private void UpdateGroups(IReadOnlyList<ProcessInfo> processes)
    {
        var filtered = processes.Where(p => p.Pid != 0 && (_filter != ProcessFilter.User || !p.IsSystem) && (_filter != ProcessFilter.System || p.IsSystem));
        var groups = TelemetryCalculators.GroupByApplication(filtered);
        var paths = processes.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.FirstOrDefault(p => p.ExecutablePath != "")?.ExecutablePath, StringComparer.OrdinalIgnoreCase);
        CollectionSync.Sync(Groups, groups, g => g.Name, r => r.Name, g => new ProcessGroupRow(g, paths.GetValueOrDefault(g.Name)), (r, g) => r.Update(g));
    }

    private async void EndTask(ProcessRow? row)
    {
        if (row is null) return;
        if (row.IsProtected)
        {
            Ui.Toast($"{row.Name} — критический системный процесс. NIVORA не завершает его.", true);
            return;
        }
        string extra = row.IsSystem ? "\n\nЭто системный процесс: его завершение может нарушить работу Windows или служб." : "";
        bool ok = await Ui.Confirm(
            $"Завершить «{row.Name}»?",
            $"PID {row.Pid} · {row.User}\n{row.Path}\n\nНесохранённые данные этого приложения будут потеряны.{extra}",
            "Завершить процесс", true);
        if (!ok) return;
        var result = await Task.Run(() => _svc.Hub.Processes.TryTerminateProcess(row.Pid, true));
        Ui.Toast(result.Message, !result.Success);
        _svc.Hub.RefreshProcessesNow();
    }

    private static void OpenLocation(ProcessRow? row)
    {
        if (row is null) return;
        if (!ShellActions.OpenLocation(row.Info.ExecutablePath)) Ui.Toast("Расположение файла недоступно (нет доступа к процессу).", true);
    }

    private static void ShowProperties(ProcessRow? row)
    {
        if (row is null) return;
        if (!ShellActions.ShowProperties(row.Info.ExecutablePath)) Ui.Toast("Свойства файла недоступны.", true);
    }

    private void Copy(object? param)
    {
        var row = Selected;
        if (row is null) return;
        string text = (param as string) switch
        {
            "pid" => row.Pid.ToString(),
            "path" => row.Info.ExecutablePath,
            "cmd" => row.Info.CommandLine,
            "all" => $"{row.Name}\tPID {row.Pid}\tPPID {row.ParentPid}\t{row.User}\t{row.Status}\tCPU {row.CpuText}\tRAM {row.MemoryText}\t{row.Info.ExecutablePath}\t{row.Info.CommandLine}",
            _ => row.Name,
        };
        ShellActions.Copy(text);
        Ui.Toast("Скопировано в буфер обмена", false);
    }
}

using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using Nivora.App.Services;
using Nivora.Core.Models;
using Nivora.Core.Monitoring;
using Nivora.Infrastructure.Monitoring;

namespace Nivora.App.ViewModels;

public sealed class TreeNodeViewModel : ObservableObject
{
    private ProcessInfo _info;
    private bool _isExpanded, _isSelected, _isMatch;
    private Visibility _visibility = Visibility.Visible;
    private int _descendants;
    private double _subtreeCpu;
    private long _subtreeMemory;

    public TreeNodeViewModel(ProcessInfo info, TreeNodeViewModel? parent)
    {
        _info = info;
        Parent = parent;
        Key = info.Key;
        Icon = IconCache.Get(info.ExecutablePath);
    }

    public string Key { get; }
    public TreeNodeViewModel? Parent { get; set; }
    public ImageSource? Icon { get; }
    public ObservableCollection<TreeNodeViewModel> Children { get; } = [];
    public ProcessInfo Info => _info;
    public int Pid => _info.Pid;
    public string Name => _info.Name;
    public string User => _info.Username;
    public string CpuText => _info.CpuPercent.ToString("0.0", Fmt.Ru) + "%";
    public double Cpu => _info.CpuPercent;
    public string MemoryText => Fmt.Bytes(_info.PrivateWorkingSetBytes > 0 ? _info.PrivateWorkingSetBytes : _info.WorkingSetBytes);
    public int Descendants { get => _descendants; set { if (Set(ref _descendants, value)) OnPropertyChanged(nameof(DescendantsText)); } }
    public string DescendantsText => _descendants > 0 ? $"+{_descendants}" : "";
    public double SubtreeCpu { get => _subtreeCpu; set { if (Set(ref _subtreeCpu, value)) OnPropertyChanged(nameof(SubtreeText)); } }
    public long SubtreeMemory { get => _subtreeMemory; set { if (Set(ref _subtreeMemory, value)) OnPropertyChanged(nameof(SubtreeText)); } }
    public string SubtreeText => _descendants > 0 ? $"ветка: {_subtreeCpu.ToString("0.0", Fmt.Ru)}% · {Fmt.Bytes(_subtreeMemory)}" : "";
    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    public bool IsMatch { get => _isMatch; set => Set(ref _isMatch, value); }
    public Visibility Visibility { get => _visibility; set => Set(ref _visibility, value); }

    public void Update(ProcessInfo info)
    {
        _info = info;
        OnPropertyChanged(nameof(Info));
        OnPropertyChanged(nameof(CpuText));
        OnPropertyChanged(nameof(Cpu));
        OnPropertyChanged(nameof(MemoryText));
    }
}

/// <summary>Interactive parent/child process tree that keeps expansion and selection between refreshes.</summary>
public sealed class ProcessTreeViewModel : PageViewModel, IProcessConsumer
{
    private readonly AppServices _svc;
    private readonly ProcessesViewModel _processes;
    private readonly Dictionary<string, TreeNodeViewModel> _nodes = new();
    private string _search = "";
    private TreeNodeViewModel? _selected;
    private string _summary = "";
    private int _pendingPid = -1;
    private bool _firstBuild = true;

    public ProcessTreeViewModel(AppServices svc, ProcessesViewModel processes)
        : base("tree", "Дерево процессов", "系譜", "系譜 · ДЕРЕВО", "Кто кого запустил: родительские и дочерние процессы")
    {
        _svc = svc;
        _processes = processes;
        ExpandAllCommand = new RelayCommand(() => SetExpanded(true));
        CollapseAllCommand = new RelayCommand(() => SetExpanded(false));
        EndTaskCommand = new RelayCommand(EndTask, () => Selected is { } s && !s.Info.IsProtected);
        OpenInProcessesCommand = new RelayCommand(() => { if (Selected is { } s) Ui.Navigate("processes", s.Pid); }, () => Selected is not null);
        OpenLocationCommand = new RelayCommand(() => { if (Selected is { } s && !ShellActions.OpenLocation(s.Info.ExecutablePath)) Ui.Toast("Расположение файла недоступно.", true); }, () => Selected is not null);
    }

    public ObservableCollection<TreeNodeViewModel> Roots { get; } = [];
    public RelayCommand ExpandAllCommand { get; }
    public RelayCommand CollapseAllCommand { get; }
    public RelayCommand EndTaskCommand { get; }
    public RelayCommand OpenInProcessesCommand { get; }
    public RelayCommand OpenLocationCommand { get; }
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    public string Search
    {
        get => _search;
        set { if (Set(ref _search, value)) ApplySearch(); }
    }

    public TreeNodeViewModel? Selected
    {
        get => _selected;
        set { if (Set(ref _selected, value)) OnPropertyChanged(nameof(HasSelection)); }
    }
    public bool HasSelection => _selected is not null;

    public void SelectPid(int pid)
    {
        var node = _nodes.Values.FirstOrDefault(n => n.Pid == pid);
        if (node is null) { _pendingPid = pid; return; }
        for (var p = node.Parent; p != null; p = p.Parent) p.IsExpanded = true;
        node.IsSelected = true;
        Selected = node;
        _pendingPid = -1;
    }

    protected override void OnActivated()
    {
        if (_svc.Hub.LastProcesses is { } f) OnProcesses(f);
    }

    public void OnProcesses(ProcessFrame f)
    {
        var tree = TelemetryCalculators.BuildProcessTree(f.Processes);
        var seen = new HashSet<string>();

        void SyncLevel(ObservableCollection<TreeNodeViewModel> target, IReadOnlyList<ProcessTreeNode> source, TreeNodeViewModel? parent, int depth)
        {
            CollectionSync.Sync(target, source, s => s.Process.Key, n => n.Key, s =>
            {
                var node = new TreeNodeViewModel(s.Process, parent) { IsExpanded = _firstBuild && depth < 2 };
                _nodes[node.Key] = node;
                return node;
            }, (n, s) => { n.Update(s.Process); n.Parent = parent; });

            foreach (var s in source)
            {
                seen.Add(s.Process.Key);
                var node = _nodes[s.Process.Key];
                node.Descendants = s.DescendantCount;
                SyncLevel(node.Children, s.Children, node, depth + 1);
                node.SubtreeCpu = s.Process.CpuPercent + node.Children.Sum(c => c.SubtreeCpu);
                node.SubtreeMemory = (s.Process.PrivateWorkingSetBytes > 0 ? s.Process.PrivateWorkingSetBytes : s.Process.WorkingSetBytes) + node.Children.Sum(c => c.SubtreeMemory);
            }
        }

        SyncLevel(Roots, tree, null, 0);
        _firstBuild = false;
        foreach (var gone in _nodes.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            if (_nodes[gone] == Selected) Selected = null;
            _nodes.Remove(gone);
        }
        if (!string.IsNullOrWhiteSpace(_search)) ApplySearch();
        if (_pendingPid > 0) SelectPid(_pendingPid);
        Summary = $"{f.Processes.Count} процессов · {Roots.Count} корневых";
    }

    private void SetExpanded(bool expanded)
    {
        foreach (var n in _nodes.Values) n.IsExpanded = expanded;
    }

    private void ApplySearch()
    {
        var q = _search.Trim();
        if (q.Length == 0)
        {
            foreach (var n in _nodes.Values) { n.Visibility = Visibility.Visible; n.IsMatch = false; }
            return;
        }
        foreach (var n in _nodes.Values) { n.Visibility = Visibility.Collapsed; n.IsMatch = false; }
        foreach (var n in _nodes.Values)
        {
            if (!(n.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || n.Pid.ToString() == q)) continue;
            n.IsMatch = true;
            n.Visibility = Visibility.Visible;
            for (var p = n.Parent; p != null; p = p.Parent) { p.Visibility = Visibility.Visible; p.IsExpanded = true; }
        }
    }

    private async void EndTask()
    {
        if (Selected is not { } node) return;
        var row = _processes.AllRows.FirstOrDefault(r => r.Key == node.Key);
        string children = node.Descendants > 0 ? $"\n\nДочерние процессы ({node.Descendants}) продолжат работу — NIVORA завершает только выбранный процесс." : "";
        bool ok = await Ui.Confirm($"Завершить «{node.Name}»?", $"PID {node.Pid} · {node.User}{children}\n\nНесохранённые данные этого приложения будут потеряны.", "Завершить процесс", true);
        if (!ok) return;
        var result = await Task.Run(() => _svc.Hub.Processes.TryTerminateProcess(node.Pid, true));
        Ui.Toast(result.Message, !result.Success);
        _svc.Hub.RefreshProcessesNow();
        _ = row;
    }
}

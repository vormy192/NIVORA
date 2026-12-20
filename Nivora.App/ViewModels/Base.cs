using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace Nivora.App.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute is null ? null : _ => canExecute()) { }

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => _execute(parameter);
}

/// <summary>Base for a navigable page. Pages receive data only while they are visible.</summary>
public abstract class PageViewModel : ObservableObject
{
    private bool _isActive;

    protected PageViewModel(string key, string title, string japanese, string eyebrow, string subtitle)
    {
        Key = key;
        Title = title;
        Japanese = japanese;
        Eyebrow = eyebrow;
        Subtitle = subtitle;
    }

    public string Key { get; }
    public string Title { get; }
    public string Japanese { get; }
    public string Eyebrow { get; }
    public string Subtitle { get; }

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (Set(ref _isActive, value))
            {
                if (value) OnActivated(); else OnDeactivated();
            }
        }
    }

    protected virtual void OnActivated() { }
    protected virtual void OnDeactivated() { }
}

/// <summary>Updates an ObservableCollection in place from a keyed source, preserving item identity.</summary>
public static class CollectionSync
{
    public static void Sync<TItem, TSource>(ObservableCollection<TItem> target, IEnumerable<TSource> source,
        Func<TSource, string> sourceKey, Func<TItem, string> itemKey, Func<TSource, TItem> create, Action<TItem, TSource> update)
    {
        var map = new Dictionary<string, TItem>();
        foreach (var item in target) map[itemKey(item)] = item;
        var seen = new HashSet<string>();
        int index = 0;
        foreach (var s in source)
        {
            var key = sourceKey(s);
            if (!seen.Add(key)) continue;
            if (map.TryGetValue(key, out var existing))
            {
                update(existing, s);
                int cur = target.IndexOf(existing);
                if (cur != index && cur >= 0) target.Move(cur, index);
            }
            else
            {
                var item = create(s);
                update(item, s);
                target.Insert(index, item);
            }
            index++;
        }
        for (int i = target.Count - 1; i >= 0; i--)
            if (!seen.Contains(itemKey(target[i]))) target.RemoveAt(i);
    }
}

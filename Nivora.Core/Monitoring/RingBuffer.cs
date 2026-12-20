namespace Nivora.Core.Monitoring;

/// <summary>Fixed-capacity FIFO buffer; the oldest item is overwritten when full.</summary>
public sealed class RingBuffer<T>
{
    private readonly T[] _items;
    private int _start;
    private int _count;

    public RingBuffer(int capacity)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be positive.");
        _items = new T[capacity];
    }

    public int Capacity => _items.Length;
    public int Count => _count;

    public T this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
            return _items[(_start + index) % _items.Length];
        }
    }

    public T? Last => _count == 0 ? default : this[_count - 1];

    public void Add(T item)
    {
        if (_count < _items.Length)
        {
            _items[(_start + _count) % _items.Length] = item;
            _count++;
        }
        else
        {
            _items[_start] = item;
            _start = (_start + 1) % _items.Length;
        }
    }

    public IReadOnlyList<T> ToList()
    {
        var result = new List<T>(_count);
        for (int i = 0; i < _count; i++) result.Add(_items[(_start + i) % _items.Length]);
        return result;
    }

    public void Clear()
    {
        Array.Clear(_items);
        _start = 0;
        _count = 0;
    }
}

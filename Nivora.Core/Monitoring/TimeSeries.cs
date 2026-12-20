namespace Nivora.Core.Monitoring;

public readonly record struct TimePoint(DateTime Time, double Value);

/// <summary>
/// Bounded history of one metric: a fine buffer (every sample, ~1 h) and a coarse
/// buffer (10-second averages) that covers the whole session.
/// </summary>
public sealed class TimeSeries
{
    private readonly RingBuffer<TimePoint> _fine;
    private readonly RingBuffer<TimePoint> _coarse;
    private readonly object _sync = new();
    private double _bucketSum;
    private int _bucketCount;
    private DateTime _bucketStart;
    public static readonly TimeSpan CoarseStep = TimeSpan.FromSeconds(10);

    public TimeSeries(string key, string name, string unit, int finePoints = 3600, int coarsePoints = 8640)
    {
        Key = key;
        Name = name;
        Unit = unit;
        _fine = new RingBuffer<TimePoint>(Math.Max(10, finePoints));
        _coarse = new RingBuffer<TimePoint>(Math.Max(10, coarsePoints));
    }

    public string Key { get; }
    public string Name { get; set; }
    public string Unit { get; }
    public int FineCapacity => _fine.Capacity;
    public int Count { get { lock (_sync) return _fine.Count; } }
    public TimePoint? Last { get { lock (_sync) return _fine.Count == 0 ? null : _fine.Last; } }

    public void Add(DateTime time, double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return;
        lock (_sync)
        {
            _fine.Add(new TimePoint(time, value));
            if (_bucketCount == 0) _bucketStart = time;
            _bucketSum += value;
            _bucketCount++;
            if (time - _bucketStart >= CoarseStep)
            {
                _coarse.Add(new TimePoint(_bucketStart + (time - _bucketStart) / 2, _bucketSum / _bucketCount));
                _bucketSum = 0;
                _bucketCount = 0;
            }
        }
    }

    /// <summary>Points newer than <paramref name="from"/>; uses coarse data when the fine buffer does not reach back far enough.</summary>
    public IReadOnlyList<TimePoint> Since(DateTime from)
    {
        lock (_sync)
        {
            bool fineCovers = _fine.Count > 0 && _fine[0].Time <= from;
            var src = fineCovers || _coarse.Count == 0 ? _fine : _coarse;
            var list = new List<TimePoint>();
            for (int i = 0; i < src.Count; i++)
            {
                var p = src[i];
                if (p.Time >= from) list.Add(p);
            }
            if (!fineCovers && src == _coarse)
            {
                // append the fresh fine points after the last coarse point
                var lastCoarse = list.Count > 0 ? list[^1].Time : from;
                for (int i = 0; i < _fine.Count; i++)
                    if (_fine[i].Time > lastCoarse) list.Add(_fine[i]);
            }
            return list;
        }
    }

    public DateTime? FirstTime
    {
        get
        {
            lock (_sync)
            {
                if (_coarse.Count > 0) return _coarse[0].Time;
                return _fine.Count > 0 ? _fine[0].Time : null;
            }
        }
    }

    public void Clear()
    {
        lock (_sync) { _fine.Clear(); _coarse.Clear(); _bucketCount = 0; _bucketSum = 0; }
    }

    public static TimeSpan RangeToSpan(Enums.HistoryRange range) => range switch
    {
        Enums.HistoryRange.OneMinute => TimeSpan.FromMinutes(1),
        Enums.HistoryRange.FiveMinutes => TimeSpan.FromMinutes(5),
        Enums.HistoryRange.FifteenMinutes => TimeSpan.FromMinutes(15),
        Enums.HistoryRange.OneHour => TimeSpan.FromHours(1),
        _ => TimeSpan.MaxValue,
    };
}

/// <summary>Registry of all metric histories, keyed by metric id.</summary>
public sealed class MetricHistory
{
    private readonly Dictionary<string, TimeSeries> _series = new(StringComparer.Ordinal);
    private readonly object _sync = new();
    private readonly int _fine;
    private readonly int _coarse;

    public MetricHistory(int finePoints = 3600, int sessionHours = 24)
    {
        _fine = finePoints;
        _coarse = Math.Max(60, (int)(TimeSpan.FromHours(Math.Max(1, sessionHours)).TotalSeconds / TimeSeries.CoarseStep.TotalSeconds));
    }

    public DateTime SessionStart { get; } = DateTime.Now;

    public TimeSeries GetOrAdd(string key, string name, string unit)
    {
        lock (_sync)
        {
            if (!_series.TryGetValue(key, out var s))
            {
                s = new TimeSeries(key, name, unit, _fine, _coarse);
                _series[key] = s;
            }
            return s;
        }
    }

    public TimeSeries? Get(string key)
    {
        lock (_sync) return _series.TryGetValue(key, out var s) ? s : null;
    }

    public void Record(string key, string name, string unit, DateTime time, double? value)
    {
        if (value is double v) GetOrAdd(key, name, unit).Add(time, v);
    }

    public IReadOnlyList<TimeSeries> All
    {
        get { lock (_sync) return _series.Values.ToList(); }
    }
}

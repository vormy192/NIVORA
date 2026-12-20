using Nivora.Core.Enums;
using Nivora.Core.Models;

namespace Nivora.Core.Monitoring;

/// <summary>
/// Sensor Discovery Engine state: remembers every sensor ever seen, its metadata,
/// session min/max and when it was last refreshed. Sensors that stop updating are
/// reported as <see cref="SensorStatus.StaleData"/> and never shown as current.
/// </summary>
public sealed class SensorRegistry
{
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly object _sync = new();

    private sealed class Entry
    {
        public required SensorReading Last;
        public double? Min, Max;
        public DateTimeOffset FirstSeen;
        public DateTimeOffset LastFresh;
    }

    public int Count { get { lock (_sync) return _entries.Count; } }

    /// <summary>Merges one poll result. Sensors absent from this poll keep their last value but age.</summary>
    public void Apply(IEnumerable<SensorReading> readings)
    {
        lock (_sync)
        {
            foreach (var r in readings)
            {
                if (!_entries.TryGetValue(r.Id, out var e))
                {
                    e = new Entry { Last = r, FirstSeen = r.LastUpdated };
                    _entries[r.Id] = e;
                }
                e.Last = r;
                if (r.Status == SensorStatus.Available && r.Value is double v)
                {
                    e.LastFresh = r.LastUpdated;
                    e.Min = e.Min is null ? v : Math.Min(e.Min.Value, v);
                    e.Max = e.Max is null ? v : Math.Max(e.Max.Value, v);
                }
            }
        }
    }

    /// <summary>Current view of all sensors with staleness applied.</summary>
    public IReadOnlyList<SensorReading> Snapshot(DateTimeOffset now, TimeSpan staleAfter)
    {
        lock (_sync)
        {
            var list = new List<SensorReading>(_entries.Count);
            foreach (var e in _entries.Values)
            {
                var r = e.Last;
                var status = r.Status;
                var lastUpdated = r.Status == SensorStatus.Available ? e.LastFresh : r.LastUpdated;
                if (status == SensorStatus.Available && now - e.LastFresh > staleAfter) status = SensorStatus.StaleData;
                list.Add(r with
                {
                    Status = status,
                    Min = r.Min ?? e.Min,
                    Max = r.Max ?? e.Max,
                    LastUpdated = lastUpdated,
                    Value = status is SensorStatus.Available or SensorStatus.StaleData ? r.Value : null,
                });
            }
            return list;
        }
    }

    public void Clear()
    {
        lock (_sync) _entries.Clear();
    }
}

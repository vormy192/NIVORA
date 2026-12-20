using Nivora.Core.Interfaces;
using Nivora.Core.Models;
using Nivora.Core.Monitoring;

namespace Nivora.Infrastructure.Hardware;

/// <summary>Step 1–3 of the Sensor Discovery Engine: find devices and their sensors.</summary>
public sealed class HardwareDiscoveryService(IHardwareMonitorProvider provider)
{
    public IReadOnlyList<HardwareComponent> DiscoverAll() => provider.DiscoverHardware();
}

/// <summary>Polls sensors without overlapping runs and keeps a bounded history of snapshots.</summary>
public sealed class SensorPollingService(IHardwareMonitorProvider provider, int capacity = 120)
{
    private readonly RingBuffer<IReadOnlyList<SensorReading>> _history = new(capacity);
    private readonly SemaphoreSlim _pollGate = new(1, 1);

    public IReadOnlyList<SensorReading> LastSnapshot { get; private set; } = [];
    public int HistoryCount => _history.Count;

    public async Task<IReadOnlyList<SensorReading>> PollOnceAsync(CancellationToken ct = default)
    {
        if (!await _pollGate.WaitAsync(0, ct))
            return LastSnapshot; // never run two polls in parallel

        try
        {
            var data = await Task.Run(provider.PollSensors, ct);
            LastSnapshot = data;
            _history.Add(data);
            return data;
        }
        finally
        {
            _pollGate.Release();
        }
    }

    /// <summary>Synchronous variant for the dedicated sensor thread.</summary>
    public IReadOnlyList<SensorReading> PollOnce()
    {
        if (!_pollGate.Wait(0)) return LastSnapshot;
        try
        {
            var data = provider.PollSensors();
            LastSnapshot = data;
            _history.Add(data);
            return data;
        }
        finally
        {
            _pollGate.Release();
        }
    }
}

public sealed class HardwareMonitoringService(HardwareDiscoveryService discovery, SensorPollingService polling)
{
    public IReadOnlyList<HardwareComponent> Hardware { get; private set; } = [];

    public void Initialize() => Hardware = discovery.DiscoverAll();

    public Task<IReadOnlyList<SensorReading>> RefreshAsync(CancellationToken ct = default) => polling.PollOnceAsync(ct);

    public IReadOnlyList<SensorReading> Refresh() => polling.PollOnce();
}

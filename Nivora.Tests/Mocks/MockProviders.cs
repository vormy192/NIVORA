using Nivora.Core.Enums;
using Nivora.Core.Interfaces;
using Nivora.Core.Models;

namespace Nivora.Tests.Mocks;

/// <summary>Test-only provider. The real application never uses mock data.</summary>
public sealed class MockHardwareProvider : IHardwareMonitorProvider
{
    private int _polls;
    public int PollDelayMs { get; init; }
    public int PollCount => _polls;
    public string ProviderName => "Mock";

    public IReadOnlyList<HardwareComponent> DiscoverHardware() => [];

    public IReadOnlyList<SensorReading> PollSensors()
    {
        Interlocked.Increment(ref _polls);
        if (PollDelayMs > 0) Thread.Sleep(PollDelayMs);
        var now = DateTimeOffset.Now;
        return
        [
            Reading("cpu/load", "CPU Total", SensorCategory.Cpu, 12.5, "%", now),
            Reading("cpu/temp", "CPU Package", SensorCategory.Cpu, null, "°C", now, SensorStatus.AccessDenied),
        ];
    }

    public static SensorReading Reading(string id, string name, SensorCategory cat, double? value, string unit, DateTimeOffset time,
        SensorStatus status = SensorStatus.Available) =>
        new(id, name, cat, "Mock device", value, unit, "Mock", null, null, time, status);

    public void Dispose() { }
}

public static class ProcessFactory
{
    public static ProcessInfo Create(int pid, int ppid, string name, double cpu = 0, long mem = 0, long created = 0) =>
        new(pid, ppid, name, "user", "Работает", cpu, TimeSpan.Zero, mem, mem, mem, null, null, 0, 0, 1, 1, null, "", "", "x64", false, false,
            PrivateWorkingSetBytes: mem, CreateTimeTicks: created);
}

using System.Runtime.InteropServices;
using Nivora.Core.Enums;
using Nivora.Core.Models;
using Nivora.Infrastructure.Windows;

namespace Nivora.Infrastructure.Memory;

/// <summary>System memory from GlobalMemoryStatusEx, GetPerformanceInfo and PDH (works without admin).</summary>
public sealed class MemoryMonitor : IDisposable
{
    private const string CachePath = @"\Memory\Cache Bytes";
    private const string StandbyCore = @"\Memory\Standby Cache Core Bytes";
    private const string StandbyNormal = @"\Memory\Standby Cache Normal Priority Bytes";
    private const string StandbyReserve = @"\Memory\Standby Cache Reserve Bytes";
    private const string Modified = @"\Memory\Modified Page List Bytes";
    private readonly PdhQuery _pdh = new();

    public MemoryMonitor()
    {
        _pdh.Add(CachePath);
        _pdh.Add(StandbyCore);
        _pdh.Add(StandbyNormal);
        _pdh.Add(StandbyReserve);
        _pdh.Add(Modified);
        _pdh.Collect();
    }

    public MemorySnapshot Sample(IReadOnlyList<SensorReading> lhm, long? compressedBytes)
    {
        var status = new NativeMethods.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>() };
        NativeMethods.GlobalMemoryStatusEx(ref status);
        NativeMethods.GetPerformanceInfo(out var perf, Marshal.SizeOf<NativeMethods.PERFORMANCE_INFORMATION>());
        long page = perf.PageSize.ToInt64();
        _pdh.Collect();

        // "Cached" in Task Manager = standby lists + modified pages
        double standby = (_pdh.GetValue(StandbyCore) ?? 0) + (_pdh.GetValue(StandbyNormal) ?? 0) + (_pdh.GetValue(StandbyReserve) ?? 0);
        double cached = standby + (_pdh.GetValue(Modified) ?? 0);
        if (cached <= 0) cached = perf.SystemCache.ToInt64() * page;

        double? temp = lhm.Where(s => s.Category == SensorCategory.Ram && s.Kind == SensorKind.Temperature && s.Value.HasValue)
            .Select(s => s.Value).DefaultIfEmpty(null).Max();

        return new MemorySnapshot(
            (long)status.ullTotalPhys,
            (long)status.ullAvailPhys,
            (long)cached,
            perf.CommitTotal.ToInt64() * page,
            perf.CommitLimit.ToInt64() * page,
            perf.KernelPaged.ToInt64() * page,
            perf.KernelNonpaged.ToInt64() * page,
            compressedBytes,
            temp);
    }

    public void Dispose() => _pdh.Dispose();
}

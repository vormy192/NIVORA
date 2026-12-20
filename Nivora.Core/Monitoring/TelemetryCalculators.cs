using Nivora.Core.Enums;
using Nivora.Core.Models;

namespace Nivora.Core.Monitoring;

public static class TelemetryCalculators
{
    public static double CalculateCpuPercent(TimeSpan previousCpuTime, TimeSpan currentCpuTime, double elapsedMs, int logicalProcessorCount)
    {
        if (elapsedMs <= 0 || logicalProcessorCount <= 0) return 0;
        var cpuDeltaMs = (currentCpuTime - previousCpuTime).TotalMilliseconds;
        if (cpuDeltaMs <= 0) return 0;
        var usage = cpuDeltaMs / (elapsedMs * logicalProcessorCount) * 100.0;
        return Math.Round(Math.Clamp(usage, 0, 100), 1);
    }

    /// <summary>Rate from two monotonically increasing counters; a counter reset yields 0, never a negative spike.</summary>
    public static double CalculateBytesPerSecond(long previousBytes, long currentBytes, double elapsedMs)
    {
        if (elapsedMs <= 0) return 0;
        var delta = currentBytes - previousBytes;
        if (delta <= 0) return 0;
        return Math.Round(delta * 1000.0 / elapsedMs, 1);
    }

    /// <summary>Effective clock from the "% Processor Performance" counter (100% = base frequency).</summary>
    public static double EffectiveClockMhz(double baseClockMhz, double processorPerformancePercent) =>
        baseClockMhz <= 0 ? 0 : Math.Round(baseClockMhz * processorPerformancePercent / 100.0, 0);

    public static SensorStatus EvaluateStaleness(SensorStatus currentStatus, DateTimeOffset lastUpdated, DateTimeOffset now, TimeSpan threshold)
    {
        if (currentStatus != SensorStatus.Available) return currentStatus;
        return now - lastUpdated > threshold ? SensorStatus.StaleData : SensorStatus.Available;
    }

    public static IReadOnlyList<ProcessTreeNode> BuildProcessTree(IEnumerable<ProcessInfo> processes)
    {
        var map = new Dictionary<int, ProcessTreeNode>();
        foreach (var p in processes) map[p.Pid] = new ProcessTreeNode { Process = p };

        var roots = new List<ProcessTreeNode>();
        foreach (var node in map.Values)
        {
            var p = node.Process;
            // A parent must exist and be older than the child (Windows reuses PIDs).
            if (p.ParentPid != p.Pid && map.TryGetValue(p.ParentPid, out var parent) &&
                (parent.Process.CreateTimeTicks == 0 || p.CreateTimeTicks == 0 || parent.Process.CreateTimeTicks <= p.CreateTimeTicks))
                parent.Children.Add(node);
            else
                roots.Add(node);
        }

        int CountDescendants(ProcessTreeNode n)
        {
            n.Children.Sort((a, b) => string.Compare(a.Process.Name, b.Process.Name, StringComparison.OrdinalIgnoreCase));
            int total = 0;
            foreach (var child in n.Children) total += 1 + CountDescendants(child);
            n.DescendantCount = total;
            return total;
        }

        roots.Sort((a, b) => a.Process.Pid.CompareTo(b.Process.Pid));
        foreach (var r in roots) CountDescendants(r);
        return roots;
    }

    /// <summary>Groups processes by executable name (e.g. all "chrome" processes) and sums their resources.</summary>
    public static IReadOnlyList<ProcessGroup> GroupByApplication(IEnumerable<ProcessInfo> processes) =>
        processes.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProcessGroup(
                g.Key,
                g.Count(),
                Math.Round(g.Sum(p => p.CpuPercent), 1),
                g.Sum(p => p.PrivateWorkingSetBytes > 0 ? p.PrivateWorkingSetBytes : p.WorkingSetBytes),
                g.Any(p => p.GpuPercent.HasValue) ? g.Sum(p => p.GpuPercent ?? 0) : null,
                g.Sum(p => p.IoBytesPerSec),
                g.Select(p => p.Pid).ToList()))
            .ToList();

    public static string FormatBytes(double bytes, int decimals = 1)
    {
        string[] units = ["Б", "КБ", "МБ", "ГБ", "ТБ", "ПБ"];
        double v = Math.Abs(bytes);
        int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        var fmt = u == 0 ? "0" : "0." + new string('#', decimals);
        return (bytes < 0 ? "-" : "") + v.ToString(fmt, System.Globalization.CultureInfo.GetCultureInfo("ru-RU")) + " " + units[u];
    }

    public static string FormatRate(double bytesPerSec) => FormatBytes(bytesPerSec) + "/с";
}

public sealed record ProcessGroup(string Name, int Count, double CpuPercent, long MemoryBytes, double? GpuPercent, double IoBytesPerSec, IReadOnlyList<int> Pids);

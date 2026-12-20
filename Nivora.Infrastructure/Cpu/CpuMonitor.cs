using Nivora.Core.Enums;
using Nivora.Core.Models;
using Nivora.Core.Monitoring;
using Nivora.Infrastructure.Hardware;
using Nivora.Infrastructure.Windows;

namespace Nivora.Infrastructure.Cpu;

/// <summary>
/// CPU load and effective clock per logical processor from Windows performance counters
/// (works without administrator rights), merged with LibreHardwareMonitor temperatures,
/// power and voltage when those are accessible.
/// </summary>
public sealed class CpuMonitor : IDisposable
{
    private const string UtilityPath = @"\Processor Information(*)\% Processor Utility";
    private const string TimePath = @"\Processor Information(*)\% Processor Time";
    private const string PerfPath = @"\Processor Information(*)\% Processor Performance";
    private const string LimitPath = @"\Processor Information(_Total)\% Performance Limit";
    private readonly PdhQuery _pdh = new();
    private readonly string _loadPath;
    private readonly double _baseMhz;
    private double _sessionMaxClock;

    public CpuMonitor()
    {
        _loadPath = _pdh.Add(UtilityPath) ? UtilityPath : (_pdh.Add(TimePath) ? TimePath : "");
        _pdh.Add(PerfPath);
        _pdh.Add(LimitPath);
        _pdh.Collect();
        _baseMhz = SystemInventoryService.BaseClockMhz();
    }

    public double BaseClockMhz => _baseMhz;

    public (CpuSnapshot Snapshot, List<SensorReading> Derived) Sample(IReadOnlyList<SensorReading> lhm, string cpuName, DateTimeOffset now)
    {
        _pdh.Collect();
        var load = _pdh.GetArray(_loadPath);
        var perf = _pdh.GetArray(PerfPath);
        var limit = _pdh.GetValue(LimitPath);

        var threads = new List<CpuCoreSample>();
        double total = 0;
        double? avgClock = null;
        foreach (var (inst, value) in load)
        {
            if (inst.EndsWith("_Total", StringComparison.OrdinalIgnoreCase))
            {
                if (inst == "_Total") total = Math.Clamp(value, 0, 100);
                continue;
            }
            var parts = inst.Split(',');
            if (parts.Length != 2 || !int.TryParse(parts[0], out var g) || !int.TryParse(parts[1], out var n)) continue;
            double? clock = perf.TryGetValue(inst, out var p) && _baseMhz > 0 ? TelemetryCalculators.EffectiveClockMhz(_baseMhz, p) : null;
            threads.Add(new CpuCoreSample(g * 64 + n, $"Поток {g * 64 + n}", Math.Round(Math.Clamp(value, 0, 100), 1), clock));
        }
        threads.Sort((a, b) => a.Index.CompareTo(b.Index));
        if (perf.TryGetValue("_Total", out var totalPerf) && _baseMhz > 0) avgClock = TelemetryCalculators.EffectiveClockMhz(_baseMhz, totalPerf);
        if (avgClock is double ac) _sessionMaxClock = Math.Max(_sessionMaxClock, threads.Count > 0 ? threads.Max(t => t.ClockMhz ?? 0) : ac);

        // LibreHardwareMonitor values (available with administrator rights + PawnIO)
        var cpuSensors = lhm.Where(s => s.Category == SensorCategory.Cpu).ToList();
        double? Find(SensorKind kind, params string[] names)
        {
            foreach (var n in names)
            {
                var s = cpuSensors.FirstOrDefault(x => x.Kind == kind && x.Value.HasValue && x.Name.Equals(n, StringComparison.OrdinalIgnoreCase));
                if (s?.Value is double v) return v;
            }
            return null;
        }
        var pkgTemp = Find(SensorKind.Temperature, "CPU Package", "Core (Tctl/Tdie)", "Core Max", "Core Average", "CPU Cores");
        var pkgPower = Find(SensorKind.Power, "CPU Package", "Package");
        var vcore = Find(SensorKind.Voltage, "CPU Core", "Core (SVI2 TFN)", "Vcore");
        var coreTemps = cpuSensors.Where(s => s.Kind == SensorKind.Temperature && s.Name.StartsWith("CPU Core #") && !s.Name.Contains("Distance"))
            .OrderBy(s => s.Name, StringComparer.Ordinal).Select(s => s.Value).ToList();
        var coreClocks = cpuSensors.Where(s => s.Kind == SensorKind.Clock && s.Name.StartsWith("CPU Core #"))
            .OrderBy(s => s.Name, StringComparer.Ordinal).Select(s => s.Value).ToList();
        if (coreClocks.Any(c => c.HasValue))
        {
            var known = coreClocks.Where(c => c.HasValue).Select(c => c!.Value).ToList();
            _sessionMaxClock = Math.Max(_sessionMaxClock, known.Max());
        }

        var derived = new List<SensorReading>(threads.Count * 2 + 4)
        {
            Reading("pdh/cpu/load", "Загрузка CPU (всего)", cpuName, total, "%", SensorKind.Load, now),
        };
        if (avgClock is double avg) derived.Add(Reading("pdh/cpu/clock", "Средняя эффективная частота", cpuName, avg, "MHz", SensorKind.Clock, now));
        if (limit is double lim) derived.Add(Reading("pdh/cpu/limit", "Доступная производительность (лимит)", cpuName, Math.Round(lim, 1), "%", SensorKind.Load, now));
        foreach (var t in threads)
        {
            derived.Add(Reading($"pdh/cpu/load/{t.Index}", $"Загрузка потока #{t.Index}", cpuName, t.LoadPercent, "%", SensorKind.Load, now));
            if (t.ClockMhz is double c) derived.Add(Reading($"pdh/cpu/clock/{t.Index}", $"Эффективная частота потока #{t.Index}", cpuName, c, "MHz", SensorKind.Clock, now));
        }

        var snapshot = new CpuSnapshot(
            cpuName,
            Math.Round(total, 1),
            avgClock,
            _sessionMaxClock > 0 ? _sessionMaxClock : null,
            pkgTemp,
            pkgPower,
            vcore,
            null,
            limit is double l ? Math.Round(l, 1) : null,
            threads,
            coreTemps,
            coreClocks);
        return (snapshot, derived);
    }

    private static SensorReading Reading(string id, string name, string device, double value, string unit, SensorKind kind, DateTimeOffset now) =>
        new(id, name, SensorCategory.Cpu, device, value, unit, "Windows PDH", null, null, now, SensorStatus.Available, null, kind, "pdh/cpu");

    public void Dispose() => _pdh.Dispose();
}

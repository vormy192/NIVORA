using System.Text.RegularExpressions;
using Nivora.Core.Enums;
using Nivora.Core.Models;
using Nivora.Infrastructure.Windows;

namespace Nivora.Infrastructure.Gpu;

/// <summary>
/// GPU telemetry: vendor sensors from LibreHardwareMonitor (NVAPI / ADL / IGCL) plus the
/// Windows GPU performance counters, which also give per-engine and per-process usage.
/// </summary>
public sealed partial class GpuMonitor : IDisposable
{
    private const string EnginePath = @"\GPU Engine(*)\Utilization Percentage";
    private const string ProcMemPath = @"\GPU Process Memory(*)\Dedicated Usage";
    private const string AdapterDedicatedPath = @"\GPU Adapter Memory(*)\Dedicated Usage";
    private readonly PdhQuery _pdh = new();
    private readonly bool _enginesAvailable;

    public GpuMonitor()
    {
        _enginesAvailable = _pdh.Add(EnginePath);
        _pdh.Add(ProcMemPath);
        _pdh.Add(AdapterDedicatedPath);
        _pdh.Collect();
    }

    /// <summary>Per-process GPU usage (max over engines, like Task Manager) and dedicated memory.</summary>
    public IReadOnlyDictionary<int, (double Percent, long Memory)> PerProcess { get; private set; } = new Dictionary<int, (double, long)>();

    public IReadOnlyList<GpuSnapshot> Sample(IReadOnlyList<SensorReading> lhm, IReadOnlyList<GpuAdapterInfo> adapters)
    {
        _pdh.Collect();
        var engines = _enginesAvailable ? _pdh.GetArray(EnginePath) : new Dictionary<string, double>();
        var procMem = _pdh.GetArray(ProcMemPath);

        // ── engine type totals and per-process usage ──
        var engineTypeTotals = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var perProcEngine = new Dictionary<(int Pid, string Engine), double>();
        foreach (var (inst, value) in engines)
        {
            var m = EngineRegex().Match(inst);
            if (!m.Success) continue;
            int pid = int.Parse(m.Groups["pid"].Value);
            string type = m.Groups["type"].Value;
            string key = $"{m.Groups["luid"].Value}|{m.Groups["phys"].Value}|{m.Groups["eng"].Value}|{type}";
            engineTypeTotals[key] = engineTypeTotals.GetValueOrDefault(key) + value;
            if (pid > 0)
            {
                var k = (pid, key);
                perProcEngine[k] = perProcEngine.GetValueOrDefault(k) + value;
            }
        }
        var perProc = new Dictionary<int, (double, long)>();
        foreach (var ((pid, _), value) in perProcEngine)
        {
            var cur = perProc.GetValueOrDefault(pid);
            perProc[pid] = (Math.Max(cur.Item1, Math.Min(100, value)), cur.Item2);
        }
        foreach (var (inst, value) in procMem)
        {
            var m = PidRegex().Match(inst);
            if (!m.Success) continue;
            int pid = int.Parse(m.Groups[1].Value);
            var cur = perProc.GetValueOrDefault(pid);
            perProc[pid] = (cur.Item1, cur.Item2 + (long)value);
        }
        PerProcess = perProc;

        // Engine type → max utilization over individual engines of that type
        var byType = engineTypeTotals
            .GroupBy(kv => kv.Key.Split('|')[3], StringComparer.OrdinalIgnoreCase)
            .Select(g => new GpuEngineSample(PrettyEngine(g.Key), Math.Round(Math.Min(100, g.Max(kv => kv.Value)), 1)))
            .OrderByDescending(e => e.LoadPercent)
            .ToList();

        // ── vendor sensors grouped per GPU ──
        var result = new List<GpuSnapshot>();
        var gpuGroups = lhm.Where(s => s.Category == SensorCategory.Gpu).GroupBy(s => s.HardwareId).ToList();
        foreach (var g in gpuGroups)
        {
            var list = g.ToList();
            string name = list[0].DeviceName;
            double? V(SensorKind kind, params string[] names)
            {
                foreach (var n in names)
                {
                    var s = list.FirstOrDefault(x => x.Kind == kind && x.Value.HasValue && x.Name.Equals(n, StringComparison.OrdinalIgnoreCase));
                    if (s?.Value is double v) return v;
                }
                return null;
            }
            var adapter = adapters.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                          ?? adapters.FirstOrDefault(a => name.Contains(a.Name, StringComparison.OrdinalIgnoreCase) || a.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
            double? totalMb = V(SensorKind.SmallData, "GPU Memory Total");
            double? usedMb = V(SensorKind.SmallData, "GPU Memory Used", "D3D Dedicated Memory Used");
            long? total = totalMb is double t ? (long)(t * 1024 * 1024) : adapter?.DedicatedMemoryBytes;
            long? used = usedMb is double u ? (long)(u * 1024 * 1024) : null;
            double? load = V(SensorKind.Load, "GPU Core", "D3D 3D");
            string vendor = name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ? "NVIDIA" :
                            name.Contains("AMD", StringComparison.OrdinalIgnoreCase) || name.Contains("Radeon", StringComparison.OrdinalIgnoreCase) ? "AMD" :
                            name.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? "Intel" : adapter?.Vendor ?? "";

            result.Add(new GpuSnapshot(
                g.Key, name, vendor,
                load ?? (byType.Count > 0 && gpuGroups.Count == 1 ? byType[0].LoadPercent : null),
                V(SensorKind.Temperature, "GPU Core"),
                V(SensorKind.Temperature, "GPU Hot Spot"),
                V(SensorKind.Clock, "GPU Core"),
                V(SensorKind.Clock, "GPU Memory"),
                V(SensorKind.Power, "GPU Package", "GPU Power", "GPU Core"),
                V(SensorKind.Fan, "GPU Fan", "GPU Fan 1"),
                V(SensorKind.Control, "GPU Fan", "GPU Fan 1"),
                V(SensorKind.Voltage, "GPU Core", "GPU Core Voltage"),
                total,
                used,
                V(SensorKind.Load, "GPU Memory Controller"),
                V(SensorKind.Load, "D3D VideoEncode", "GPU Video Engine"),
                V(SensorKind.Load, "D3D VideoDecode", "D3D Video Decode"),
                V(SensorKind.Throughput, "GPU PCIe Rx"),
                V(SensorKind.Throughput, "GPU PCIe Tx"),
                gpuGroups.Count == 1 ? byType : [],
                "LibreHardwareMonitor + Windows PDH"));
        }

        // GPUs that only Windows knows about (no vendor sensors)
        foreach (var a in adapters)
        {
            if (result.Any(r => r.Name.Equals(a.Name, StringComparison.OrdinalIgnoreCase))) continue;
            if (a.Name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Remote", StringComparison.OrdinalIgnoreCase)) continue;
            result.Add(new GpuSnapshot(a.PnpDeviceId, a.Name, a.Vendor,
                result.Count == 0 && byType.Count > 0 ? byType[0].LoadPercent : null,
                null, null, null, null, null, null, null, null, a.DedicatedMemoryBytes, null, null, null, null, null, null,
                result.Count == 0 ? byType : [], "Windows PDH / WMI"));
        }
        return result;
    }

    private static string PrettyEngine(string t) => t switch
    {
        "3D" => "3D",
        "Copy" => "Копирование",
        "VideoDecode" => "Видео: декодирование",
        "VideoEncode" => "Видео: кодирование",
        "VideoProcessing" => "Видео: обработка",
        "Compute" or "Compute_0" or "Compute_1" => "Вычисления",
        "Cuda" => "CUDA",
        "Graphics_1" => "Графика",
        "Security" => "Безопасность",
        _ => t.Replace('_', ' '),
    };

    [GeneratedRegex(@"pid_(?<pid>\d+)_luid_(?<luid>0x[0-9A-Fa-f]+_0x[0-9A-Fa-f]+)_phys_(?<phys>\d+)_eng_(?<eng>\d+)_engtype_(?<type>.+)$")]
    private static partial Regex EngineRegex();

    [GeneratedRegex(@"pid_(\d+)_")]
    private static partial Regex PidRegex();

    public void Dispose() => _pdh.Dispose();
}

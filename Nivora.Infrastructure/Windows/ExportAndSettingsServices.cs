using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Nivora.Core.Interfaces;
using Nivora.Core.Models;
using Nivora.Core.Monitoring;

namespace Nivora.Infrastructure.Windows;

/// <summary>Local report export (CSV / JSON / HTML). Files are only written where the user chooses.</summary>
public sealed class ReportExportService : IReportExporter
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string SerializeSensorsCsv(IEnumerable<SensorReading> sensors)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Id,Name,Category,Device,Value,Unit,Min,Max,Source,Status,LastUpdated,Note");
        foreach (var s in sensors)
        {
            sb.AppendLine(string.Join(",",
                Csv(s.Id), Csv(s.Name), s.Category, Csv(s.DeviceName),
                s.Value?.ToString(CultureInfo.InvariantCulture) ?? "",
                Csv(s.Unit),
                s.Min?.ToString(CultureInfo.InvariantCulture) ?? "",
                s.Max?.ToString(CultureInfo.InvariantCulture) ?? "",
                Csv(s.Source), s.Status, s.LastUpdated.ToString("O"), Csv(s.Note ?? "")));
        }
        return sb.ToString();
    }

    public string SerializeProcessesCsv(IEnumerable<ProcessInfo> processes)
    {
        var sb = new StringBuilder();
        sb.AppendLine("PID,PPID,Name,User,Status,CPU%,CPUTime,WorkingSet,PrivateBytes,GPU%,GPUMemory,ReadBps,WriteBps,Threads,Handles,Start,Arch,Path,CommandLine");
        foreach (var p in processes)
        {
            sb.AppendLine(string.Join(",",
                p.Pid, p.ParentPid, Csv(p.Name), Csv(p.Username), Csv(p.Status),
                p.CpuPercent.ToString(CultureInfo.InvariantCulture), p.CpuTime.ToString(@"d\.hh\:mm\:ss"),
                p.WorkingSetBytes, p.PrivateMemoryBytes,
                p.GpuPercent?.ToString(CultureInfo.InvariantCulture) ?? "", p.GpuMemoryBytes?.ToString() ?? "",
                p.DiskReadBytesPerSec.ToString(CultureInfo.InvariantCulture), p.DiskWriteBytesPerSec.ToString(CultureInfo.InvariantCulture),
                p.ThreadCount, p.HandleCount, p.StartTime?.ToString("O") ?? "", p.Architecture, Csv(p.ExecutablePath), Csv(p.CommandLine)));
        }
        return sb.ToString();
    }

    public string SerializeHistoryCsv(IEnumerable<TimeSeries> series, DateTime from)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Metric,Unit,Time,Value");
        foreach (var s in series)
            foreach (var p in s.Since(from))
                sb.AppendLine($"{Csv(s.Name)},{Csv(s.Unit)},{p.Time:O},{p.Value.ToString(CultureInfo.InvariantCulture)}");
        return sb.ToString();
    }

    public async Task ExportSensorsCsvAsync(string filePath, IEnumerable<SensorReading> sensors, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        await File.WriteAllTextAsync(filePath, SerializeSensorsCsv(sensors), new UTF8Encoding(true), ct);
    }

    public Task WriteTextAsync(string filePath, string content, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        return File.WriteAllTextAsync(filePath, content, new UTF8Encoding(true), ct);
    }

    public string SerializeJson(object report) => JsonSerializer.Serialize(report, Json);

    /// <summary>Self-contained HTML system report in the NIVORA paper style.</summary>
    public string BuildHtmlReport(string title, IEnumerable<(string Section, IEnumerable<(string Key, string Value)> Rows)> sections)
    {
        var sb = new StringBuilder();
        sb.Append("""
<!DOCTYPE html><html lang="ru"><head><meta charset="utf-8"><title>
""").Append(WebUtility.HtmlEncode(title)).Append("""
</title><style>
body{font-family:'Segoe UI Variable','Segoe UI',sans-serif;background:#F8F6F1;color:#242326;margin:0;padding:48px}
h1{font-weight:300;letter-spacing:.08em;margin:0 0 4px}.sub{color:#88858A;margin-bottom:32px}
section{background:#fff;border:1px solid #ECE6DD;border-radius:14px;padding:20px 24px;margin-bottom:18px}
h2{font-size:13px;letter-spacing:.18em;text-transform:uppercase;color:#A63B42;margin:0 0 12px}
table{border-collapse:collapse;width:100%}td{padding:6px 8px;border-bottom:1px solid #F1ECE4;font-size:13px;vertical-align:top}
td:first-child{color:#88858A;width:34%}tr:last-child td{border-bottom:none}
</style></head><body>
""");
        sb.Append("<h1>NIVORA</h1><div class=\"sub\">").Append(WebUtility.HtmlEncode(title)).Append(" · ")
          .Append(DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss")).Append("</div>");
        foreach (var (section, rows) in sections)
        {
            sb.Append("<section><h2>").Append(WebUtility.HtmlEncode(section)).Append("</h2><table>");
            foreach (var (k, v) in rows)
                sb.Append("<tr><td>").Append(WebUtility.HtmlEncode(k)).Append("</td><td>").Append(WebUtility.HtmlEncode(v)).Append("</td></tr>");
            sb.Append("</table></section>");
        }
        sb.Append("<div class=\"sub\">Отчёт создан локально. NIVORA не отправляет данные в сеть.</div></body></html>");
        return sb.ToString();
    }

    private static string Csv(string value)
    {
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            return '"' + value.Replace("\"", "\"\"") + '"';
        return value;
    }
}

public sealed class SettingsService : ISettingsService
{
    private readonly string _path;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public SettingsService(string? customPath = null)
    {
        _path = customPath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NIVORA", "settings.json");
    }

    public string FilePath => _path;

    public NivoraSettings Load()
    {
        try
        {
            if (!File.Exists(_path)) return new NivoraSettings();
            var s = JsonSerializer.Deserialize<NivoraSettings>(File.ReadAllText(_path)) ?? new NivoraSettings();
            return Sanitize(s);
        }
        catch
        {
            return new NivoraSettings();
        }
    }

    public void Save(NivoraSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Sanitize(settings), Options));
        File.Move(tmp, _path, true);
    }

    public NivoraSettings Reset()
    {
        var s = new NivoraSettings();
        Save(s);
        return s;
    }

    private static NivoraSettings Sanitize(NivoraSettings s)
    {
        s.PollingIntervalMs = Math.Clamp(s.PollingIntervalMs, 500, 10000);
        s.ProcessRefreshMs = Math.Clamp(s.ProcessRefreshMs, 1000, 15000);
        s.NetworkRefreshMs = Math.Clamp(s.NetworkRefreshMs, 500, 10000);
        s.BackgroundOpacity = Math.Clamp(s.BackgroundOpacity, 0, 1);
        s.HistoryMaxPoints = Math.Clamp(s.HistoryMaxPoints, 300, 7200);
        s.SessionHistoryHours = Math.Clamp(s.SessionHistoryHours, 1, 72);
        s.DashboardTiles ??= new();
        s.SensorCategories ??= new();
        return s;
    }
}

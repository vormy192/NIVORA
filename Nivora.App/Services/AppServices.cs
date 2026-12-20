using System.Windows;
using System.Windows.Media;
using Nivora.Core.Models;
using Nivora.Core.Monitoring;
using Nivora.Infrastructure.Monitoring;
using Nivora.Infrastructure.Services;
using Nivora.Infrastructure.Windows;

namespace Nivora.App.Services;

/// <summary>Composition root: the single instance of every service, created in App.OnStartup.</summary>
public sealed class AppServices : IDisposable
{
    public AppServices()
    {
        SettingsStore = new SettingsService();
        Settings = SettingsStore.Load();
        History = new MetricHistory(Settings.HistoryMaxPoints, Settings.SessionHistoryHours);
        Hub = new MonitoringHub(History)
        {
            SensorIntervalMs = Settings.PollingIntervalMs,
            ProcessIntervalMs = Settings.ProcessRefreshMs,
            IoIntervalMs = Settings.NetworkRefreshMs,
            CategoryEnabled = key => Settings.IsCategoryEnabled(key),
        };
    }

    public SettingsService SettingsStore { get; }
    public NivoraSettings Settings { get; private set; }
    public MetricHistory History { get; }
    public MonitoringHub Hub { get; }
    public ReportExportService Exporter { get; } = new();
    public StartupMonitoringService Startup { get; } = new();
    public WindowsServicesService Services { get; } = new();

    public void SaveSettings()
    {
        try { SettingsStore.Save(Settings); } catch { /* settings folder not writable: keep running with in-memory settings */ }
        Hub.SensorIntervalMs = Settings.PollingIntervalMs;
        Hub.ProcessIntervalMs = Settings.ProcessRefreshMs;
        Hub.IoIntervalMs = Settings.NetworkRefreshMs;
    }

    public NivoraSettings ResetSettings()
    {
        try { Settings = SettingsStore.Reset(); } catch { Settings = new NivoraSettings(); }
        SaveSettings();
        return Settings;
    }

    public void Dispose() => Hub.Dispose();
}

/// <summary>UI helpers reachable from page view models (set up by MainViewModel).</summary>
public static class Ui
{
    public static Func<string, string, string, bool, Task<bool>> Confirm { get; set; } = (_, _, _, _) => Task.FromResult(false);
    public static Action<string, bool> Toast { get; set; } = (_, _) => { };
    public static Action<string, object?> Navigate { get; set; } = (_, _) => { };

    public static Brush Res(string key) => Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;
}

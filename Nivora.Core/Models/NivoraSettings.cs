namespace Nivora.Core.Models;

/// <summary>User preferences persisted to %LocalAppData%\NIVORA\settings.json.</summary>
public sealed class NivoraSettings
{
    public const int CurrentVersion = 2;
    public int Version { get; set; } = CurrentVersion;

    // Refresh rates (separate loops for sensors, processes and network/disk counters)
    public int PollingIntervalMs { get; set; } = 1000;
    public int ProcessRefreshMs { get; set; } = 2000;
    public int NetworkRefreshMs { get; set; } = 1000;

    // Look & feel
    public string BackgroundId { get; set; } = "sakura_kyoto_river";
    public double BackgroundOpacity { get; set; } = 0.7;
    public bool AnimationsEnabled { get; set; } = true;
    public bool PetalsEnabled { get; set; } = true;
    public string AccentTheme { get; set; } = "Sakura";

    // Thresholds
    public double CpuTempWarningC { get; set; } = 75;
    public double CpuTempCriticalC { get; set; } = 90;
    public double GpuTempWarningC { get; set; } = 75;
    public double GpuTempCriticalC { get; set; } = 85;
    public double DiskTempWarningC { get; set; } = 60;
    public double DiskTempCriticalC { get; set; } = 70;

    // Dashboard tiles and sensor categories
    public Dictionary<string, bool> DashboardTiles { get; set; } = new()
    {
        ["cpu"] = true, ["gpu"] = true, ["ram"] = true, ["vram"] = true, ["storage"] = true,
        ["network"] = true, ["temperatures"] = true, ["power"] = true, ["processes"] = true,
    };
    public Dictionary<string, bool> SensorCategories { get; set; } = new();

    // History
    public int HistoryMaxPoints { get; set; } = 3600;
    public int SessionHistoryHours { get; set; } = 24;
    public string DefaultHistoryRange { get; set; } = "FiveMinutes";

    // Process manager
    public bool ShowSystemProcesses { get; set; } = true;
    public bool GroupProcessesByApp { get; set; }
    public string ProcessSort { get; set; } = "Cpu";

    // Tray & notifications
    public bool TrayModeEnabled { get; set; }
    public bool NotificationsEnabled { get; set; } = true;
    public int NotificationCooldownMinutes { get; set; } = 10;

    public string ReportsFolder { get; set; } = "";
    public string Language { get; set; } = "ru";

    public bool IsTileVisible(string key) => !DashboardTiles.TryGetValue(key, out var v) || v;
    public bool IsCategoryEnabled(string key) => !SensorCategories.TryGetValue(key, out var v) || v;
}

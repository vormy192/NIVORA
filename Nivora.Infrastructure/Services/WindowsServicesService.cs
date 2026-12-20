using System.ServiceProcess;
using Nivora.Core.Interfaces;
using Nivora.Core.Models;
using Nivora.Infrastructure.Hardware;

namespace Nivora.Infrastructure.Services;

/// <summary>Read-only list of Windows services (Service Control Manager + Win32_Service).</summary>
public sealed class WindowsServicesService : IWindowsServicesProvider
{
    public IReadOnlyList<ServiceInfo> GetServices()
    {
        var wmi = new Dictionary<string, (int Pid, string Desc, string Path, string Account, string Mode, bool Delayed)>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in SystemInventoryService.Query("SELECT Name, ProcessId, Description, PathName, StartName, StartMode, DelayedAutoStart FROM Win32_Service"))
        {
            bool delayed = false;
            try { delayed = o["DelayedAutoStart"] is bool b && b; } catch { }
            wmi[SystemInventoryService.Str(o, "Name")] = (
                SystemInventoryService.Int(o, "ProcessId"),
                SystemInventoryService.Str(o, "Description"),
                SystemInventoryService.Str(o, "PathName"),
                SystemInventoryService.Str(o, "StartName"),
                SystemInventoryService.Str(o, "StartMode"),
                delayed);
        }

        var result = new List<ServiceInfo>();
        ServiceController[] services;
        try { services = ServiceController.GetServices(); }
        catch { return result; }

        foreach (var s in services)
        {
            using (s)
            {
                try
                {
                    wmi.TryGetValue(s.ServiceName, out var extra);
                    string startup;
                    try
                    {
                        startup = s.StartType switch
                        {
                            ServiceStartMode.Automatic => extra.Delayed ? "Автоматически (отложенный запуск)" : "Автоматически",
                            ServiceStartMode.Manual => "Вручную",
                            ServiceStartMode.Disabled => "Отключена",
                            ServiceStartMode.Boot => "При загрузке",
                            ServiceStartMode.System => "Системная",
                            _ => s.StartType.ToString(),
                        };
                    }
                    catch { startup = extra.Mode; }

                    result.Add(new ServiceInfo(
                        s.ServiceName,
                        s.DisplayName,
                        s.Status switch
                        {
                            ServiceControllerStatus.Running => "Выполняется",
                            ServiceControllerStatus.Stopped => "Остановлена",
                            ServiceControllerStatus.Paused => "Приостановлена",
                            ServiceControllerStatus.StartPending => "Запускается",
                            ServiceControllerStatus.StopPending => "Останавливается",
                            ServiceControllerStatus.ContinuePending => "Возобновляется",
                            ServiceControllerStatus.PausePending => "Приостанавливается",
                            _ => s.Status.ToString(),
                        },
                        startup,
                        extra.Pid > 0 ? extra.Pid : null,
                        extra.Desc,
                        extra.Path,
                        extra.Account));
                }
                catch
                {
                    // service removed during enumeration
                }
            }
        }
        return result.OrderBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}

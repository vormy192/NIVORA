using System.Diagnostics;
using System.Security.Principal;
using Microsoft.Win32;
using Nivora.Core.Models;

namespace Nivora.Infrastructure.Windows;

/// <summary>Privilege state and the explicit, user-initiated restart with administrator rights.</summary>
public static class Elevation
{
    public static bool IsElevated
    {
        get
        {
            try
            {
                using var id = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }
    }

    /// <summary>PawnIO is the signed low-level driver LibreHardwareMonitor uses for MSR / Super I/O / SMBus access.</summary>
    public static bool IsPawnIoInstalled
    {
        get
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
                return key != null;
            }
            catch { return false; }
        }
    }

    public static SensorAccessInfo GetAccessInfo() => new(IsElevated, IsPawnIoInstalled, "PawnIO");

    /// <summary>Starts a new elevated instance; returns false if the user declined the UAC prompt.</summary>
    public static bool RestartElevated(string? arguments = null)
    {
        try
        {
            var exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule!.FileName;
            Process.Start(new ProcessStartInfo(exe, arguments ?? "") { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}

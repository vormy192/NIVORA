using System.Net.NetworkInformation;
using System.Net.Sockets;
using Nivora.Core.Interfaces;
using Nivora.Core.Models;
using Nivora.Core.Monitoring;

namespace Nivora.Infrastructure.Network;

/// <summary>Per-adapter traffic from the IP Helper statistics (no admin needed).</summary>
public sealed class NetworkMonitoringService : INetworkMonitor
{
    private readonly Dictionary<string, (long Rx, long Tx, DateTime At)> _previous = new();
    private readonly bool _includeInactive;

    public NetworkMonitoringService(bool includeInactive = false) => _includeInactive = includeInactive;

    public IReadOnlyList<NetworkInterfaceSnapshot> PollInterfaces()
    {
        var result = new List<NetworkInterfaceSnapshot>();
        var now = DateTime.UtcNow;
        NetworkInterface[] nics;
        try { nics = NetworkInterface.GetAllNetworkInterfaces(); }
        catch { return result; }

        foreach (var nic in nics)
        {
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            if (!_includeInactive && nic.OperationalStatus != OperationalStatus.Up) continue;
            if (IsFilterOrVirtualDuplicate(nic.Description)) continue;
            try
            {
                var stats = nic.GetIPStatistics();
                long rx = stats.BytesReceived, tx = stats.BytesSent;
                double down = 0, up = 0;
                if (_previous.TryGetValue(nic.Id, out var prev))
                {
                    var ms = (now - prev.At).TotalMilliseconds;
                    down = TelemetryCalculators.CalculateBytesPerSecond(prev.Rx, rx, ms);
                    up = TelemetryCalculators.CalculateBytesPerSecond(prev.Tx, tx, ms);
                }
                _previous[nic.Id] = (rx, tx, now);

                string ipv4 = "";
                try
                {
                    ipv4 = nic.GetIPProperties().UnicastAddresses
                        .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString() ?? "";
                }
                catch { }

                var mac = nic.GetPhysicalAddress().GetAddressBytes();
                result.Add(new NetworkInterfaceSnapshot(
                    nic.Id, nic.Name, nic.Description, GuessVendor(nic.Description),
                    nic.NetworkInterfaceType switch
                    {
                        NetworkInterfaceType.Wireless80211 => "Wi-Fi",
                        NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT => "Ethernet",
                        NetworkInterfaceType.Ppp => "PPP / VPN",
                        _ => nic.NetworkInterfaceType.ToString(),
                    },
                    nic.OperationalStatus == OperationalStatus.Up ? "Подключено" : "Отключено",
                    nic.Speed > 0 ? nic.Speed / 1_000_000 : 0,
                    rx, tx, down, up,
                    stats.IncomingPacketsDiscarded + stats.OutgoingPacketsDiscarded,
                    stats.IncomingPacketsWithErrors + stats.OutgoingPacketsWithErrors,
                    ipv4,
                    mac.Length == 0 ? "" : string.Join(":", mac.Select(b => b.ToString("X2")))));
            }
            catch
            {
                // adapter disappeared during the poll
            }
        }
        return result;
    }

    private static bool IsFilterOrVirtualDuplicate(string d) =>
        d.Contains("Filter", StringComparison.OrdinalIgnoreCase) ||
        d.Contains("Scheduler", StringComparison.OrdinalIgnoreCase) ||
        d.Contains("WFP", StringComparison.OrdinalIgnoreCase) ||
        d.Contains("Kernel Debug", StringComparison.OrdinalIgnoreCase) ||
        d.Contains("WAN Miniport", StringComparison.OrdinalIgnoreCase) ||
        d.Contains("Teredo", StringComparison.OrdinalIgnoreCase) ||
        d.Contains("6to4", StringComparison.OrdinalIgnoreCase);

    private static string GuessVendor(string d)
    {
        foreach (var v in new[] { "Intel", "Realtek", "Killer", "MediaTek", "Qualcomm", "Broadcom", "Marvell", "Aquantia", "TP-Link", "Hyper-V", "VMware", "VirtualBox" })
            if (d.Contains(v, StringComparison.OrdinalIgnoreCase)) return v;
        return "";
    }
}

using System.Runtime.InteropServices;
using Nivora.Core.Models;
using Nivora.Infrastructure.Windows;

namespace Nivora.Infrastructure.Storage;

/// <summary>
/// Reads the NVMe SMART / Health Information log (log page 02h) through the in-box Windows
/// storage driver (IOCTL_STORAGE_QUERY_PROPERTY, StorageDeviceProtocolSpecificProperty).
/// Opening the device with zero access rights works for standard users.
/// </summary>
public static class NvmeHealthReader
{
    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x2D1400;
    private const int StorageDeviceProtocolSpecificProperty = 50;
    private const int ProtocolTypeNvme = 3;
    private const int NVMeDataTypeLogPage = 2;
    private const int NvmeLogPageHealthInfo = 2;
    private const int HeaderSize = 8 + 40;
    private const int LogSize = 512;

    public static NvmeHealth? Read(int diskIndex)
    {
        using var h = NativeMethods.CreateFile($@"\\.\PhysicalDrive{diskIndex}", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;
        int len = HeaderSize + LogSize;
        var buf = Marshal.AllocHGlobal(len);
        try
        {
            unsafe { new Span<byte>((void*)buf, len).Clear(); }
            Marshal.WriteInt32(buf, 0, StorageDeviceProtocolSpecificProperty);
            Marshal.WriteInt32(buf, 4, 0); // PropertyStandardQuery
            Marshal.WriteInt32(buf, 8, ProtocolTypeNvme);
            Marshal.WriteInt32(buf, 12, NVMeDataTypeLogPage);
            Marshal.WriteInt32(buf, 16, NvmeLogPageHealthInfo);
            Marshal.WriteInt32(buf, 20, 0);
            Marshal.WriteInt32(buf, 24, 40);      // ProtocolDataOffset (from start of protocol data)
            Marshal.WriteInt32(buf, 28, LogSize); // ProtocolDataLength
            if (!NativeMethods.DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, buf, len, buf, len, out _, IntPtr.Zero))
                return null;
            var data = new byte[LogSize];
            Marshal.Copy(buf + HeaderSize, data, 0, LogSize);
            return Parse(data);
        }
        catch
        {
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    /// <summary>Decodes the 512-byte NVMe health log (NVM Express base spec, figure "SMART / Health Information").</summary>
    public static NvmeHealth Parse(ReadOnlySpan<byte> d)
    {
        static double U128(ReadOnlySpan<byte> s) => BitConverter.ToUInt64(s[..8]) + BitConverter.ToUInt64(s.Slice(8, 8)) * 18446744073709551616.0;
        int tempK = d[1] | (d[2] << 8);
        return new NvmeHealth(
            CriticalWarning: d[0],
            TemperatureC: tempK > 0 ? tempK - 273.15 : double.NaN,
            AvailableSparePercent: d[3],
            AvailableSpareThreshold: d[4],
            PercentageUsed: d[5],
            DataReadBytes: U128(d.Slice(32, 16)) * 512_000,
            DataWrittenBytes: U128(d.Slice(48, 16)) * 512_000,
            PowerOnHours: (long)U128(d.Slice(128, 16)),
            PowerCycles: (long)U128(d.Slice(112, 16)),
            UnsafeShutdowns: (long)U128(d.Slice(144, 16)),
            MediaErrors: (long)U128(d.Slice(160, 16)),
            ErrorLogEntries: (long)U128(d.Slice(176, 16)));
    }
}

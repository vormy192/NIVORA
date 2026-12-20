using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Nivora.Core.Interfaces;
using Nivora.Core.Models;
using Nivora.Core.Monitoring;
using Nivora.Infrastructure.Windows;

namespace Nivora.Infrastructure.Processes;

/// <summary>Processes that must never be terminated from NIVORA.</summary>
public static class ProtectedProcessGuard
{
    private static readonly HashSet<string> Critical = new(StringComparer.OrdinalIgnoreCase)
    {
        "Idle", "System", "Secure System", "Registry", "Memory Compression", "smss", "csrss", "wininit", "winlogon",
        "services", "lsass", "lsaiso", "fontdrvhost", "dwm", "LsaIso", "MsMpEng", "NisSrv", "SecurityHealthService", "sihost",
    };

    public static bool IsProtected(string processName, int pid) =>
        pid is 0 or 4 || pid == Environment.ProcessId || Critical.Contains(Path.GetFileNameWithoutExtension(processName));

    /// <summary>System-owned processes (session 0 or well-known system images).</summary>
    public static bool IsSystem(string name, int pid, int sessionId) =>
        pid is 0 or 4 || sessionId == 0 || Critical.Contains(Path.GetFileNameWithoutExtension(name));
}

/// <summary>
/// Process enumeration through NtQuerySystemInformation(SystemProcessInformation): one syscall
/// returns CPU times, memory, I/O, thread and handle counts for every process, including
/// protected ones. Paths, owner and command line are read once per process instance (cached).
/// GPU usage per process comes from <see cref="Gpu.GpuMonitor"/>.
/// </summary>
public sealed class ProcessMonitoringService : IProcessMonitorProvider
{
    private readonly Dictionary<string, Sample> _previous = new();
    private readonly Dictionary<string, Details> _details = new();
    private readonly Dictionary<string, string> _sidNames = new();
    private readonly int _cpuCount = Environment.ProcessorCount;
    private DateTime _lastSampleAt = DateTime.MinValue;
    private IntPtr _buffer = IntPtr.Zero;
    private int _bufferSize = 1 << 20;

    private sealed record Sample(long CpuTicks, long ReadBytes, long WriteBytes);

    private sealed class Details
    {
        public string Path = "";
        public string User = "";
        public string Arch = "";
        public string CommandLine = "";
        public bool AccessDenied;
    }

    /// <summary>Optional per-process GPU data (percent, dedicated bytes), keyed by PID.</summary>
    public Func<IReadOnlyDictionary<int, (double Percent, long Memory)>>? GpuUsageProvider { get; set; }

    /// <summary>Working set of the "Memory Compression" process ≈ compressed RAM.</summary>
    public long? CompressedMemoryBytes { get; private set; }

    public IReadOnlyList<ProcessInfo> GetProcesses()
    {
        var now = DateTime.UtcNow;
        double elapsedMs = _lastSampleAt == DateTime.MinValue ? 0 : (now - _lastSampleAt).TotalMilliseconds;
        _lastSampleAt = now;

        var raw = QueryRaw();
        var hung = HungWindowPids();
        var tcp = ConnectionCounts();
        var gpu = GpuUsageProvider?.Invoke() ?? new Dictionary<int, (double, long)>();
        var result = new List<ProcessInfo>(raw.Count);
        var seen = new HashSet<string>();

        foreach (var p in raw)
        {
            string key = $"{p.Pid}:{p.CreateTime}";
            seen.Add(key);
            long cpuTicks = p.UserTime + p.KernelTime;
            double cpu = 0, readRate = 0, writeRate = 0;
            if (elapsedMs > 0 && _previous.TryGetValue(key, out var prev))
            {
                cpu = TelemetryCalculators.CalculateCpuPercent(TimeSpan.FromTicks(prev.CpuTicks), TimeSpan.FromTicks(cpuTicks), elapsedMs, _cpuCount);
                readRate = TelemetryCalculators.CalculateBytesPerSecond(prev.ReadBytes, p.ReadBytes, elapsedMs);
                writeRate = TelemetryCalculators.CalculateBytesPerSecond(prev.WriteBytes, p.WriteBytes, elapsedMs);
            }
            _previous[key] = new Sample(cpuTicks, p.ReadBytes, p.WriteBytes);

            if (!_details.TryGetValue(key, out var det))
            {
                det = LoadDetails(p.Pid, p.Name);
                _details[key] = det;
            }

            string name = p.Pid == 0 ? "Бездействие системы" : p.Name;
            bool isSystem = ProtectedProcessGuard.IsSystem(p.Name, p.Pid, p.SessionId);
            string status = p.Pid == 0 ? "Простой" :
                            p.AllThreadsSuspended ? "Приостановлен" :
                            hung.Contains(p.Pid) ? "Не отвечает" : "Работает";
            (double gpuPct, long gpuMem) = gpu.TryGetValue(p.Pid, out var g) ? g : (0, 0);
            bool gpuKnown = GpuUsageProvider is not null;

            if (p.Name.Equals("Memory Compression", StringComparison.OrdinalIgnoreCase)) CompressedMemoryBytes = p.WorkingSet;

            result.Add(new ProcessInfo(
                p.Pid,
                p.Pid == 0 ? 0 : p.ParentPid,
                name,
                det.User,
                status,
                cpu,
                TimeSpan.FromTicks(cpuTicks),
                p.WorkingSet,
                p.PrivateBytes,
                p.PrivateBytes,
                gpuKnown ? Math.Round(gpuPct, 1) : null,
                gpuKnown ? gpuMem : null,
                readRate,
                writeRate,
                p.Threads,
                p.Handles,
                p.CreateTime > 0 ? new DateTimeOffset(DateTime.FromFileTimeUtc(p.CreateTime)).ToLocalTime() : null,
                det.Path,
                det.CommandLine,
                det.Arch,
                isSystem,
                ProtectedProcessGuard.IsProtected(p.Name, p.Pid),
                p.PrivateWorkingSet,
                p.SessionId,
                tcp.TryGetValue(p.Pid, out var c) ? c : 0,
                p.CreateTime));
        }

        foreach (var gone in _previous.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            _previous.Remove(gone);
            _details.Remove(gone);
        }
        return result;
    }

    public OperationResult TryTerminateProcess(int pid, bool userConfirmed)
    {
        if (!userConfirmed)
            return new OperationResult(false, "Завершение отменено: требуется подтверждение пользователя.");
        try
        {
            using var process = Process.GetProcessById(pid);
            if (ProtectedProcessGuard.IsProtected(process.ProcessName, pid))
                return new OperationResult(false, "Это критический системный процесс — NIVORA не завершает его, чтобы не нарушить работу Windows.");
            process.Kill();
            process.WaitForExit(3000);
            return new OperationResult(true, $"Процесс {process.ProcessName} (PID {pid}) завершён.");
        }
        catch (ArgumentException)
        {
            return new OperationResult(true, "Процесс уже завершился.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 5)
        {
            return new OperationResult(false, "Отказано в доступе. Процесс принадлежит другому пользователю или системе — для завершения нужен запуск NIVORA от имени администратора.", true);
        }
        catch (Exception ex)
        {
            return new OperationResult(false, $"Не удалось завершить процесс: {ex.Message}");
        }
    }

    /// <summary>Command line is read lazily (it may change when the process modifies its PEB).</summary>
    public string GetCommandLine(int pid) => ReadCommandLine(pid) ?? "";

    // ───────────────────────── native enumeration ─────────────────────────

    private readonly record struct RawProcess(
        int Pid, int ParentPid, string Name, int Threads, int Handles, int SessionId, long CreateTime,
        long UserTime, long KernelTime, long WorkingSet, long PrivateWorkingSet, long PrivateBytes,
        long ReadBytes, long WriteBytes, bool AllThreadsSuspended);

    private List<RawProcess> QueryRaw()
    {
        const int SystemProcessInformation = 5;
        const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);
        var list = new List<RawProcess>(400);
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (_buffer == IntPtr.Zero) _buffer = Marshal.AllocHGlobal(_bufferSize);
            int status = NativeMethods.NtQuerySystemInformation(SystemProcessInformation, _buffer, _bufferSize, out int needed);
            if (status == STATUS_INFO_LENGTH_MISMATCH)
            {
                Marshal.FreeHGlobal(_buffer);
                _buffer = IntPtr.Zero;
                _bufferSize = Math.Max(needed + (1 << 16), _bufferSize * 2);
                continue;
            }
            if (status != 0) return list;
            break;
        }
        if (_buffer == IntPtr.Zero) return list;

        // x64 / ARM64 layout of SYSTEM_PROCESS_INFORMATION and SYSTEM_THREAD_INFORMATION
        int offset = 0;
        while (true)
        {
            IntPtr e = _buffer + offset;
            int next = Marshal.ReadInt32(e, 0);
            int threads = Marshal.ReadInt32(e, 4);
            long privateWs = Marshal.ReadInt64(e, 8);
            long create = Marshal.ReadInt64(e, 32);
            long user = Marshal.ReadInt64(e, 40);
            long kernel = Marshal.ReadInt64(e, 48);
            ushort nameLen = (ushort)Marshal.ReadInt16(e, 56);
            IntPtr namePtr = Marshal.ReadIntPtr(e, 64);
            int pid = (int)Marshal.ReadIntPtr(e, 80);
            int ppid = (int)Marshal.ReadIntPtr(e, 88);
            int handles = Marshal.ReadInt32(e, 96);
            int session = Marshal.ReadInt32(e, 100);
            long ws = Marshal.ReadInt64(e, 144);
            long pagefile = Marshal.ReadInt64(e, 184);
            long readBytes = Marshal.ReadInt64(e, 232);
            long writeBytes = Marshal.ReadInt64(e, 240);
            string name = pid == 0 ? "Idle" : namePtr != IntPtr.Zero && nameLen > 0 ? Marshal.PtrToStringUni(namePtr, nameLen / 2) : pid == 4 ? "System" : "";
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];

            bool suspended = threads > 0 && pid > 4;
            for (int t = 0; t < threads && suspended; t++)
            {
                IntPtr th = e + 256 + t * 80;
                int state = Marshal.ReadInt32(th, 68);
                int wait = Marshal.ReadInt32(th, 72);
                if (!(state == 5 && wait == 5)) suspended = false;
            }

            list.Add(new RawProcess(pid, ppid, name, threads, handles, session, create, user, kernel, ws, privateWs, pagefile, readBytes, writeBytes, suspended));
            if (next == 0) break;
            offset += next;
        }
        return list;
    }

    private Details LoadDetails(int pid, string name)
    {
        var d = new Details();
        if (pid is 0 or 4)
        {
            d.User = "SYSTEM";
            d.Path = pid == 4 ? "ntoskrnl.exe" : "";
            d.Arch = "x64";
            return d;
        }
        using var h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h.IsInvalid)
        {
            d.AccessDenied = true;
            d.User = "Нет доступа";
            d.Path = "";
            return d;
        }
        var chars = new char[1024];
        int size = chars.Length;
        if (NativeMethods.QueryFullProcessImageName(h, 0, chars, ref size)) d.Path = new string(chars, 0, size);
        d.User = ReadUser(h);
        d.Arch = ReadArch(h);
        d.CommandLine = ReadCommandLine(h) ?? "";
        return d;
    }

    private string ReadUser(SafeProcessHandle h)
    {
        if (!NativeMethods.OpenProcessToken(h, NativeMethods.TOKEN_QUERY, out var token)) return "Нет доступа";
        using (token)
        {
            NativeMethods.GetTokenInformation(token, 1, IntPtr.Zero, 0, out int len);
            if (len <= 0) return "Нет доступа";
            var buf = Marshal.AllocHGlobal(len);
            try
            {
                if (!NativeMethods.GetTokenInformation(token, 1, buf, len, out _)) return "Нет доступа";
                var sidPtr = Marshal.ReadIntPtr(buf);
                var sid = new SecurityIdentifier(sidPtr);
                var key = sid.Value;
                if (_sidNames.TryGetValue(key, out var cached)) return cached;
                string name;
                try
                {
                    name = sid.Translate(typeof(NTAccount)).Value;
                    int slash = name.IndexOf('\\');
                    if (slash >= 0) name = name[(slash + 1)..];
                }
                catch { name = key; }
                _sidNames[key] = name;
                return name;
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
    }

    private static string ReadArch(SafeProcessHandle h)
    {
        try
        {
            if (NativeMethods.IsWow64Process2(h, out ushort proc, out ushort native))
            {
                ushort m = proc == 0 ? native : proc;
                return m switch { 0x8664 => "x64", 0x14c => "x86", 0xAA64 => "ARM64", 0x1c4 => "ARM", _ => $"0x{m:X}" };
            }
        }
        catch (EntryPointNotFoundException) { }
        return "";
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(SafeProcessHandle process, int infoClass, IntPtr info, int length, out int returnLength);

    private static string? ReadCommandLine(int pid)
    {
        using var h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        return h.IsInvalid ? null : ReadCommandLine(h);
    }

    private static string? ReadCommandLine(SafeProcessHandle h)
    {
        const int ProcessCommandLineInformation = 60;
        NtQueryInformationProcess(h, ProcessCommandLineInformation, IntPtr.Zero, 0, out int len);
        if (len <= 0 || len > 1 << 20) return null;
        var buf = Marshal.AllocHGlobal(len);
        try
        {
            if (NtQueryInformationProcess(h, ProcessCommandLineInformation, buf, len, out _) != 0) return null;
            ushort l = (ushort)Marshal.ReadInt16(buf, 0);
            IntPtr p = Marshal.ReadIntPtr(buf, 8);
            return p == IntPtr.Zero ? null : Marshal.PtrToStringUni(p, l / 2);
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static HashSet<int> HungWindowPids()
    {
        var set = new HashSet<int>();
        try
        {
            NativeMethods.EnumWindows((hwnd, _) =>
            {
                if (NativeMethods.IsWindowVisible(hwnd) && NativeMethods.GetWindow(hwnd, 4) == IntPtr.Zero && NativeMethods.IsHungAppWindow(hwnd))
                {
                    NativeMethods.GetWindowThreadProcessId(hwnd, out int pid);
                    set.Add(pid);
                }
                return true;
            }, IntPtr.Zero);
        }
        catch { }
        return set;
    }

    /// <summary>Number of TCP connections and UDP listeners per process (IP Helper, no admin needed).</summary>
    private static Dictionary<int, int> ConnectionCounts()
    {
        var map = new Dictionary<int, int>();
        void Read(bool tcp, int af)
        {
            int size = 0;
            const int TCP_TABLE_OWNER_PID_ALL = 5, UDP_TABLE_OWNER_PID = 1;
            int cls = tcp ? TCP_TABLE_OWNER_PID_ALL : UDP_TABLE_OWNER_PID;
            if (tcp) NativeMethods.GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, cls, 0);
            else NativeMethods.GetExtendedUdpTable(IntPtr.Zero, ref size, false, af, cls, 0);
            if (size <= 0) return;
            var buf = Marshal.AllocHGlobal(size);
            try
            {
                uint r = tcp ? NativeMethods.GetExtendedTcpTable(buf, ref size, false, af, cls, 0)
                             : NativeMethods.GetExtendedUdpTable(buf, ref size, false, af, cls, 0);
                if (r != 0) return;
                int count = Marshal.ReadInt32(buf);
                // row sizes: TCP v4 24, TCP v6 56, UDP v4 12, UDP v6 28; owning PID is the last DWORD
                int rowSize = (tcp, af) switch { (true, 2) => 24, (true, _) => 56, (false, 2) => 12, _ => 28 };
                for (int i = 0; i < count; i++)
                {
                    int pid = Marshal.ReadInt32(buf, 4 + i * rowSize + rowSize - 4);
                    map[pid] = map.GetValueOrDefault(pid) + 1;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
        try
        {
            Read(true, 2); Read(true, 23); Read(false, 2); Read(false, 23);
        }
        catch { }
        return map;
    }
}

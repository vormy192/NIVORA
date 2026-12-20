namespace Nivora.Core.Models;

public sealed record ProcessInfo(
    int Pid,
    int ParentPid,
    string Name,
    string Username,
    string Status,
    double CpuPercent,
    TimeSpan CpuTime,
    long WorkingSetBytes,
    long PrivateMemoryBytes,
    long CommitSizeBytes,
    double? GpuPercent,
    long? GpuMemoryBytes,
    double DiskReadBytesPerSec,
    double DiskWriteBytesPerSec,
    int ThreadCount,
    int HandleCount,
    DateTimeOffset? StartTime,
    string ExecutablePath,
    string CommandLine,
    string Architecture,
    bool IsSystem,
    bool IsProtected,
    long PrivateWorkingSetBytes = 0,
    int SessionId = 0,
    int? NetworkConnections = null,
    long CreateTimeTicks = 0)
{
    /// <summary>Stable identity: PIDs are reused by Windows, the creation time is not.</summary>
    public string Key => $"{Pid}:{CreateTimeTicks}";
    public double IoBytesPerSec => DiskReadBytesPerSec + DiskWriteBytesPerSec;
}

public sealed class ProcessTreeNode
{
    public required ProcessInfo Process { get; init; }
    public List<ProcessTreeNode> Children { get; } = [];
    public int DescendantCount { get; set; }
}

public sealed record ServiceInfo(
    string ServiceName,
    string DisplayName,
    string Status,
    string StartupType,
    int? Pid,
    string Description,
    string ExecutablePath,
    string Account = "");

public sealed record StartupEntry(
    string Id,
    string Name,
    string Path,
    string Source,
    bool IsEnabled,
    string Publisher,
    string SignatureStatus,
    bool CanModify,
    string ApprovedKeyPath = "",
    string ApprovedValueName = "",
    string Command = "");

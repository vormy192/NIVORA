using Nivora.Core.Enums;

namespace Nivora.Core.Models;

/// <summary>One reading of one sensor, as produced by a data source.</summary>
public sealed record SensorReading(
    string Id,
    string Name,
    SensorCategory Category,
    string DeviceName,
    double? Value,
    string Unit,
    string Source,
    double? Min,
    double? Max,
    DateTimeOffset LastUpdated,
    SensorStatus Status,
    string? Note = null,
    SensorKind Kind = SensorKind.Other,
    string HardwareId = "");

/// <summary>An item of the hardware inventory. Devices without sensors are listed too.</summary>
public sealed record HardwareComponent(
    string Id,
    string Category,
    string Name,
    string Manufacturer,
    IReadOnlyDictionary<string, string> Details,
    bool HasSensors,
    SensorStatus Status);

public sealed record OperationResult(bool Success, string Message, bool AccessDenied = false);

/// <summary>Why hardware sensors may be limited on this machine.</summary>
public sealed record SensorAccessInfo(bool IsElevated, bool LowLevelDriverPresent, string DriverName)
{
    public bool FullAccess => IsElevated && LowLevelDriverPresent;
}

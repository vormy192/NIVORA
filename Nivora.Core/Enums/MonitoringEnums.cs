namespace Nivora.Core.Enums;

/// <summary>Honest state of a sensor. A value is only "Available" when it is fresh and real.</summary>
public enum SensorStatus
{
    Available,
    Unsupported,
    AccessDenied,
    TemporarilyUnavailable,
    Error,
    StaleData
}

public enum SensorCategory
{
    Cpu,
    Gpu,
    Ram,
    Motherboard,
    Storage,
    Cooling,
    Psu,
    Network,
    Battery,
    Controller,
    Other
}

public enum SensorKind
{
    Temperature,
    Load,
    Clock,
    Voltage,
    Current,
    Power,
    Fan,
    Flow,
    Control,
    Data,
    SmallData,
    Throughput,
    Level,
    Factor,
    Energy,
    Time,
    Count,
    Other
}

public enum HistoryRange
{
    OneMinute,
    FiveMinutes,
    FifteenMinutes,
    OneHour,
    Session
}

public enum ProcessFilter
{
    All,
    User,
    System
}

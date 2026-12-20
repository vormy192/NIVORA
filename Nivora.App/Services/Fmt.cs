using System.Globalization;
using Nivora.Core.Monitoring;

namespace Nivora.App.Services;

public enum ValueFormat
{
    Number,
    Percent,
    Mhz,
    Celsius,
    Bytes,
    BytesPerSec,
    GigaBytes,
    Watts,
    Rpm,
}

/// <summary>Russian number formatting used across the UI. Missing values are shown as "—", never as 0.</summary>
public static class Fmt
{
    public static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    public const string Dash = "—";

    public static string Percent(double? v, int decimals = 0) => v is double d ? d.ToString(decimals == 0 ? "0" : "0.0", Ru) + "%" : Dash;
    public static string Temp(double? v) => v is double d ? d.ToString("0", Ru) + " °C" : Dash;
    public static string Mhz(double? v) => v is double d ? (d >= 1000 ? (d / 1000).ToString("0.00", Ru) + " ГГц" : d.ToString("0", Ru) + " МГц") : Dash;
    public static string Watts(double? v) => v is double d ? d.ToString(d < 10 ? "0.0" : "0", Ru) + " Вт" : Dash;
    public static string Rpm(double? v) => v is double d ? d.ToString("0", Ru) + " об/мин" : Dash;
    public static string Volts(double? v) => v is double d ? d.ToString("0.000", Ru) + " В" : Dash;
    public static string Bytes(double? v, int decimals = 1) => v is double d ? TelemetryCalculators.FormatBytes(d, decimals) : Dash;
    public static string Rate(double? v) => v is double d ? TelemetryCalculators.FormatRate(d) : Dash;
    public static string Gb(double? bytes) => bytes is double b ? (b / 1073741824.0).ToString("0.0", Ru) + " ГБ" : Dash;
    public static string Number(double? v, string format = "0") => v is double d ? d.ToString(format, Ru) : Dash;

    public static string Format(double v, ValueFormat f) => f switch
    {
        ValueFormat.Percent => v.ToString(v < 10 ? "0.0" : "0", Ru) + "%",
        ValueFormat.Mhz => Mhz(v),
        ValueFormat.Celsius => v.ToString("0", Ru) + " °C",
        ValueFormat.Bytes => Bytes(v),
        ValueFormat.BytesPerSec => Rate(v),
        ValueFormat.GigaBytes => v.ToString("0.0", Ru) + " ГБ",
        ValueFormat.Watts => Watts(v),
        ValueFormat.Rpm => v.ToString("0", Ru) + " об/мин",
        _ => v.ToString(Math.Abs(v) < 10 ? "0.##" : "0.#", Ru),
    };

    /// <summary>Compact axis label (no long units).</summary>
    public static string Axis(double v, ValueFormat f) => f switch
    {
        ValueFormat.Percent => v.ToString("0", Ru) + "%",
        ValueFormat.Mhz => v >= 1000 ? (v / 1000).ToString("0.#", Ru) + " ГГц" : v.ToString("0", Ru),
        ValueFormat.Celsius => v.ToString("0", Ru) + "°",
        ValueFormat.Bytes or ValueFormat.BytesPerSec => TelemetryCalculators.FormatBytes(v, 0),
        ValueFormat.GigaBytes => v.ToString("0.#", Ru),
        ValueFormat.Watts => v.ToString("0", Ru) + " Вт",
        ValueFormat.Rpm => v.ToString("0", Ru),
        _ => v.ToString("0.#", Ru),
    };

    public static ValueFormat FromUnit(string unit) => unit switch
    {
        "%" => ValueFormat.Percent,
        "MHz" => ValueFormat.Mhz,
        "°C" => ValueFormat.Celsius,
        "B/s" => ValueFormat.BytesPerSec,
        "GB" => ValueFormat.GigaBytes,
        "W" => ValueFormat.Watts,
        "RPM" => ValueFormat.Rpm,
        _ => ValueFormat.Number,
    };

    public static string Duration(TimeSpan t)
    {
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays} д {t.Hours} ч {t.Minutes} мин";
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours} ч {t.Minutes} мин";
        if (t.TotalMinutes >= 1) return $"{t.Minutes} мин {t.Seconds} с";
        return $"{t.Seconds} с";
    }

    public static string CpuTime(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}.{t.Milliseconds / 100}";

    public static string Ago(DateTimeOffset when)
    {
        var s = (DateTimeOffset.UtcNow - when).TotalSeconds;
        if (s < 2) return "сейчас";
        if (s < 60) return $"{s:0} с назад";
        if (s < 3600) return $"{s / 60:0} мин назад";
        return when.ToLocalTime().ToString("HH:mm:ss");
    }
}

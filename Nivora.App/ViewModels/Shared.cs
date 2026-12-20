using System.Collections.ObjectModel;
using System.Windows.Media;
using Nivora.App.Controls;
using Nivora.App.Services;
using Nivora.Core.Enums;
using Nivora.Core.Models;

namespace Nivora.App.ViewModels;

/// <summary>A labelled value row ("Ключ — значение").</summary>
public sealed class KeyValue : ObservableObject
{
    private string _value;
    public KeyValue(string key, string value, string? hint = null)
    {
        Key = key;
        _value = value;
        Hint = hint;
    }
    public string Key { get; }
    public string Value { get => _value; set => Set(ref _value, value); }
    public string? Hint { get; }
}

/// <summary>Chart wrapper: series + range + format, shared by all pages with charts.</summary>
public sealed class ChartModel : ObservableObject
{
    private HistoryRange _range;
    public ChartModel(ValueFormat format, HistoryRange range = HistoryRange.FiveMinutes, double fixedMax = double.NaN)
    {
        Format = format;
        _range = range;
        FixedMax = fixedMax;
    }
    public ObservableCollection<ChartSeries> Series { get; } = [];
    public ValueFormat Format { get; }
    public double FixedMax { get; }
    public HistoryRange Range { get => _range; set => Set(ref _range, value); }

    public ChartSeries Add(string key, string name, string brushKey, Core.Monitoring.MetricHistory history)
    {
        var s = new ChartSeries(key, name, Ui.Res(brushKey), history);
        Series.Add(s);
        return s;
    }

    public ChartSeries Add(string key, string name, Brush brush, Core.Monitoring.MetricHistory history)
    {
        var s = new ChartSeries(key, name, brush, history);
        Series.Add(s);
        return s;
    }
}

public static class Levels
{
    /// <summary>0 = normal, 1 = warning, 2 = critical, -1 = unknown.</summary>
    public static int Temp(double? value, double warn, double crit) =>
        value is not double v ? -1 : v >= crit ? 2 : v >= warn ? 1 : 0;

    public static int Load(double? value) => value is not double v ? -1 : v >= 95 ? 2 : v >= 80 ? 1 : 0;
}

/// <summary>Distinct palette for per-item series (fans, adapters, disks).</summary>
public static class SeriesPalette
{
    private static readonly string[] Colors = ["#C2667D", "#333B54", "#4E8A70", "#C4944A", "#3F7FA6", "#7B6AA6", "#A63B42", "#6B8E9E", "#B07A5A", "#5E7F4A"];
    public static Brush At(int i)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Colors[i % Colors.Length]));
        b.Freeze();
        return b;
    }
}

/// <summary>Helper text that explains why a value is missing instead of showing a fake number.</summary>
public static class MissingReason
{
    public static string For(SensorAccessInfo access) =>
        access.FullAccess ? "датчик не найден" : access.IsElevated ? "нужен драйвер PawnIO" : "нужны права администратора";
}

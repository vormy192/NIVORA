using System.Windows;
using System.Windows.Controls;

namespace Nivora.App.Views;

/// <summary>Chart with legend toggles and range selector. DataContext = ChartModel.</summary>
public partial class ChartPanel : UserControl
{
    public static readonly DependencyProperty ShowRangeProperty = DependencyProperty.Register(nameof(ShowRange), typeof(bool), typeof(ChartPanel), new PropertyMetadata(true));
    public static readonly DependencyProperty ShowLegendProperty = DependencyProperty.Register(nameof(ShowLegend), typeof(bool), typeof(ChartPanel), new PropertyMetadata(true));
    public static readonly DependencyProperty ChartHeightProperty = DependencyProperty.Register(nameof(ChartHeight), typeof(double), typeof(ChartPanel), new PropertyMetadata(180.0));
    public static readonly DependencyProperty EmptyTextProperty = DependencyProperty.Register(nameof(EmptyText), typeof(string), typeof(ChartPanel), new PropertyMetadata("Накопление данных…"));

    public ChartPanel() => InitializeComponent();

    public bool ShowRange { get => (bool)GetValue(ShowRangeProperty); set => SetValue(ShowRangeProperty, value); }
    public bool ShowLegend { get => (bool)GetValue(ShowLegendProperty); set => SetValue(ShowLegendProperty, value); }
    public double ChartHeight { get => (double)GetValue(ChartHeightProperty); set => SetValue(ChartHeightProperty, value); }
    public string EmptyText { get => (string)GetValue(EmptyTextProperty); set => SetValue(EmptyTextProperty, value); }
}

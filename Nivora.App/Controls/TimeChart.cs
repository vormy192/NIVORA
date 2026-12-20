using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Nivora.App.Services;
using Nivora.Core.Enums;
using Nivora.Core.Monitoring;

namespace Nivora.App.Controls;

/// <summary>One line of a <see cref="TimeChart"/>, bound to a metric of <see cref="MetricHistory"/>.</summary>
public sealed class ChartSeries : INotifyPropertyChanged
{
    private bool _isVisible = true;
    private string _name;

    public ChartSeries(string key, string name, Brush brush, MetricHistory? history = null, TimeSeries? source = null)
    {
        Key = key;
        _name = name;
        Brush = brush;
        History = history;
        DirectSource = source;
    }

    public string Key { get; }
    public string Name { get => _name; set { _name = value; OnChanged(); } }
    public Brush Brush { get; }
    public MetricHistory? History { get; }
    public TimeSeries? DirectSource { get; set; }
    public TimeSeries? Source => DirectSource ?? History?.Get(Key);

    public bool IsVisible
    {
        get => _isVisible;
        set { if (_isVisible != value) { _isVisible = value; OnChanged(); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? p = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
}

/// <summary>
/// Lightweight interactive time chart drawn in OnRender: multiple series, soft area fill,
/// hover crosshair with exact values and time, ranges 1m/5m/15m/1h/session.
/// Data is read from bounded <see cref="TimeSeries"/> buffers and downsampled to the pixel width.
/// </summary>
public sealed class TimeChart : FrameworkElement
{
    public static readonly DependencyProperty SeriesProperty = DependencyProperty.Register(nameof(Series), typeof(IList), typeof(TimeChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnSeriesChanged));
    public static readonly DependencyProperty RangeProperty = DependencyProperty.Register(nameof(Range), typeof(HistoryRange), typeof(TimeChart),
        new FrameworkPropertyMetadata(HistoryRange.FiveMinutes, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FormatProperty = DependencyProperty.Register(nameof(Format), typeof(ValueFormat), typeof(TimeChart),
        new FrameworkPropertyMetadata(ValueFormat.Percent, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FixedMaxProperty = DependencyProperty.Register(nameof(FixedMax), typeof(double), typeof(TimeChart),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty CompactProperty = DependencyProperty.Register(nameof(Compact), typeof(bool), typeof(TimeChart),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty EmptyTextProperty = DependencyProperty.Register(nameof(EmptyText), typeof(string), typeof(TimeChart),
        new FrameworkPropertyMetadata("Накопление данных…", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FillAreaProperty = DependencyProperty.Register(nameof(FillArea), typeof(bool), typeof(TimeChart),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public IList? Series { get => (IList?)GetValue(SeriesProperty); set => SetValue(SeriesProperty, value); }
    public HistoryRange Range { get => (HistoryRange)GetValue(RangeProperty); set => SetValue(RangeProperty, value); }
    public ValueFormat Format { get => (ValueFormat)GetValue(FormatProperty); set => SetValue(FormatProperty, value); }
    public double FixedMax { get => (double)GetValue(FixedMaxProperty); set => SetValue(FixedMaxProperty, value); }
    public bool Compact { get => (bool)GetValue(CompactProperty); set => SetValue(CompactProperty, value); }
    public string EmptyText { get => (string)GetValue(EmptyTextProperty); set => SetValue(EmptyTextProperty, value); }
    public bool FillArea { get => (bool)GetValue(FillAreaProperty); set => SetValue(FillAreaProperty, value); }

    private static readonly Typeface LabelFace = new(new FontFamily("Segoe UI Variable Small, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface BoldFace = new(new FontFamily("Segoe UI Variable Small, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Brush LabelBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x88, 0x85, 0x8A)));
    private static readonly Brush InkBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x24, 0x23, 0x26)));
    private static readonly Pen GridPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0x16, 0x24, 0x23, 0x26))), 1) { DashStyle = new DashStyle([3, 4], 0) });
    private static readonly Pen BasePen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0x24, 0x24, 0x23, 0x26))), 1));
    private static readonly Pen CrossPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0x55, 0x24, 0x23, 0x26))), 1));
    private static readonly Brush TipBg = Freeze(new SolidColorBrush(Color.FromArgb(0xF7, 0xFF, 0xFF, 0xFF)));
    private static readonly Pen TipBorder = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0x22, 0x24, 0x23, 0x26))), 1));

    private readonly DispatcherTimer _timer;
    private Point? _mouse;

    public TimeChart()
    {
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => InvalidateVisual();
        Loaded += (_, _) => UpdateTimer();
        Unloaded += (_, _) => _timer.Stop();
        IsVisibleChanged += (_, _) => UpdateTimer();
        MouseMove += (_, e) => { if (!Compact) { _mouse = e.GetPosition(this); InvalidateVisual(); } };
        MouseLeave += (_, _) => { _mouse = null; InvalidateVisual(); };
    }

    private void UpdateTimer()
    {
        if (IsLoaded && IsVisible) { _timer.Start(); InvalidateVisual(); }
        else _timer.Stop();
    }

    private static void OnSeriesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var chart = (TimeChart)d;
        if (e.OldValue is INotifyCollectionChanged oldC) oldC.CollectionChanged -= chart.OnCollectionChanged;
        if (e.NewValue is INotifyCollectionChanged newC) newC.CollectionChanged += chart.OnCollectionChanged;
        if (e.OldValue is IList oldL) foreach (var s in oldL.OfType<ChartSeries>()) s.PropertyChanged -= chart.OnSeriesPropertyChanged;
        if (e.NewValue is IList newL) foreach (var s in newL.OfType<ChartSeries>()) s.PropertyChanged += chart.OnSeriesPropertyChanged;
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null) foreach (var s in e.OldItems.OfType<ChartSeries>()) s.PropertyChanged -= OnSeriesPropertyChanged;
        if (e.NewItems != null) foreach (var s in e.NewItems.OfType<ChartSeries>()) s.PropertyChanged += OnSeriesPropertyChanged;
        InvalidateVisual();
    }

    private void OnSeriesPropertyChanged(object? sender, PropertyChangedEventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 20 || h < 20) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // hit-testable surface

        bool compact = Compact;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double left = compact ? 0 : 6, right = compact ? 0 : 52, top = compact ? 2 : 10, bottom = compact ? 2 : 22;
        var plot = new Rect(left, top, Math.Max(1, w - left - right), Math.Max(1, h - top - bottom));

        var now = DateTime.Now;
        var series = (Series?.OfType<ChartSeries>() ?? []).Where(s => s.IsVisible).ToList();
        DateTime from;
        var span = TimeSeries.RangeToSpan(Range);
        if (span == TimeSpan.MaxValue)
        {
            var first = series.Select(s => s.Source?.FirstTime).Where(t => t.HasValue).Select(t => t!.Value).DefaultIfEmpty(now.AddMinutes(-1)).Min();
            from = first < now.AddMinutes(-1) ? first : now.AddMinutes(-1);
        }
        else from = now - span;
        double totalSec = Math.Max(1, (now - from).TotalSeconds);

        // Collect + downsample
        var data = new List<(ChartSeries S, List<TimePoint> P)>();
        double max = double.MinValue, min = double.MaxValue;
        foreach (var s in series)
        {
            var src = s.Source;
            if (src is null) continue;
            var pts = src.Since(from.AddSeconds(-2));
            if (pts.Count == 0) continue;
            var ds = Downsample(pts, from, totalSec, (int)Math.Max(2, plot.Width));
            data.Add((s, ds));
            foreach (var p in ds) { if (p.Value > max) max = p.Value; if (p.Value < min) min = p.Value; }
        }

        double yMax, yMin = 0;
        if (!double.IsNaN(FixedMax)) yMax = FixedMax;
        else if (data.Count == 0) yMax = 1;
        else yMax = NiceCeiling(Math.Max(max * 1.12, Format switch { ValueFormat.Celsius => 40, ValueFormat.Percent => 10, ValueFormat.Rpm => 1000, ValueFormat.Mhz => 1000, ValueFormat.Watts => 10, ValueFormat.BytesPerSec or ValueFormat.Bytes => 1024, _ => 1 }));
        if (Format == ValueFormat.Celsius && data.Count > 0) yMin = Math.Max(0, Math.Floor((min - 8) / 10) * 10);
        if (yMax <= yMin) yMax = yMin + 1;

        double X(DateTime t) => plot.Left + (t - from).TotalSeconds / totalSec * plot.Width;
        double Y(double v) => plot.Bottom - (Math.Clamp(v, yMin, yMax) - yMin) / (yMax - yMin) * plot.Height;

        // Grid + axes
        if (!compact)
        {
            for (int i = 0; i <= 4; i++)
            {
                double v = yMin + (yMax - yMin) * i / 4;
                double y = Math.Round(Y(v)) + 0.5;
                dc.DrawLine(i == 0 ? BasePen : GridPen, new Point(plot.Left, y), new Point(plot.Right, y));
                if (data.Count == 0) continue;
                var ft = Text(Fmt.Axis(v, Format), 10.5, LabelBrush, dpi);
                dc.DrawText(ft, new Point(plot.Right + 8, y - ft.Height / 2));
            }
            DrawTimeLabels(dc, plot, from, now, dpi);
        }

        if (data.Count == 0)
        {
            if (!compact)
            {
                var ft = Text(EmptyText, 12, LabelBrush, dpi);
                ft.MaxTextWidth = Math.Max(40, plot.Width - 16);
                ft.TextAlignment = TextAlignment.Center;
                dc.DrawText(ft, new Point(plot.Left + 8, plot.Top + (plot.Height - ft.Height) / 2));
            }
            return;
        }

        // Series (area fill only under the first one, to keep it calm)
        for (int si = 0; si < data.Count; si++)
        {
            var (s, pts) = data[si];
            var color = (s.Brush as SolidColorBrush)?.Color ?? Colors.Gray;
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(new Point(X(pts[0].Time), Y(pts[0].Value)), false, false);
                for (int i = 1; i < pts.Count; i++) ctx.LineTo(new Point(X(pts[i].Time), Y(pts[i].Value)), true, true);
            }
            geo.Freeze();
            if (FillArea && si == 0)
            {
                var area = new StreamGeometry();
                using (var ctx = area.Open())
                {
                    ctx.BeginFigure(new Point(X(pts[0].Time), plot.Bottom), true, true);
                    foreach (var p in pts) ctx.LineTo(new Point(X(p.Time), Y(p.Value)), true, true);
                    ctx.LineTo(new Point(X(pts[^1].Time), plot.Bottom), true, true);
                }
                area.Freeze();
                var fill = new LinearGradientBrush(Color.FromArgb(compact ? (byte)0x40 : (byte)0x38, color.R, color.G, color.B), Color.FromArgb(0, color.R, color.G, color.B), 90);
                fill.Freeze();
                dc.DrawGeometry(fill, null, area);
            }
            var pen = new Pen(s.Brush, compact ? 1.5 : 1.8) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            dc.DrawGeometry(null, pen, geo);
            if (!compact)
            {
                var last = pts[^1];
                dc.DrawEllipse(Brushes.White, pen, new Point(X(last.Time), Y(last.Value)), 3, 3);
            }
        }

        // Hover crosshair + tooltip
        if (_mouse is Point m && plot.Contains(m))
        {
            var t = from.AddSeconds((m.X - plot.Left) / plot.Width * totalSec);
            double cx = Math.Round(m.X) + 0.5;
            dc.DrawLine(CrossPen, new Point(cx, plot.Top), new Point(cx, plot.Bottom));
            var rows = new List<(Brush B, string Name, string Val)>();
            DateTime? shownTime = null;
            foreach (var (s, pts) in data)
            {
                var p = Nearest(pts, t);
                if (p is null || Math.Abs((p.Value.Time - t).TotalSeconds) > Math.Max(3, totalSec / plot.Width * 4)) continue;
                shownTime ??= p.Value.Time;
                dc.DrawEllipse(s.Brush, new Pen(Brushes.White, 1.5), new Point(X(p.Value.Time), Y(p.Value.Value)), 4, 4);
                rows.Add((s.Brush, s.Name, Fmt.Format(p.Value.Value, Format)));
            }
            if (rows.Count > 0)
            {
                var title = Text((shownTime ?? t).ToString("HH:mm:ss"), 11, LabelBrush, dpi);
                var lines = rows.Select(r => (r.B, Name: Text(r.Name, 11.5, InkBrush, dpi), Val: Text(r.Val, 11.5, InkBrush, dpi, true))).ToList();
                double tw = Math.Max(title.Width, lines.Max(l => 14 + l.Name.Width + 16 + l.Val.Width)) + 22;
                double th = 12 + title.Height + 4 + lines.Count * 19 + 8;
                double tx = m.X + 14 + tw > w ? m.X - 14 - tw : m.X + 14;
                double ty = Math.Clamp(m.Y - th / 2, 0, Math.Max(0, h - th));
                dc.DrawRoundedRectangle(TipBg, TipBorder, new Rect(tx, ty, tw, th), 9, 9);
                dc.DrawText(title, new Point(tx + 11, ty + 8));
                double ly = ty + 10 + title.Height + 4;
                foreach (var (b, name, val) in lines)
                {
                    dc.DrawEllipse(b, null, new Point(tx + 15, ly + 8), 3.5, 3.5);
                    dc.DrawText(name, new Point(tx + 25, ly));
                    dc.DrawText(val, new Point(tx + tw - 11 - val.Width, ly));
                    ly += 19;
                }
            }
        }
    }

    private void DrawTimeLabels(DrawingContext dc, Rect plot, DateTime from, DateTime now, double dpi)
    {
        var total = now - from;
        string fmt = total.TotalHours >= 2 ? "HH:mm" : total.TotalMinutes >= 2 ? "HH:mm" : "HH:mm:ss";
        for (int i = 0; i <= 4; i++)
        {
            var t = from + TimeSpan.FromTicks(total.Ticks * i / 4);
            string label = i == 4 ? "сейчас" : t.ToString(fmt);
            var ft = Text(label, 10.5, LabelBrush, dpi);
            double x = plot.Left + plot.Width * i / 4 - (i == 0 ? 0 : i == 4 ? ft.Width : ft.Width / 2);
            dc.DrawText(ft, new Point(x, plot.Bottom + 5));
        }
    }

    private static List<TimePoint> Downsample(IReadOnlyList<TimePoint> pts, DateTime from, double totalSec, int buckets)
    {
        if (pts.Count <= buckets * 2) return pts.ToList();
        var result = new List<TimePoint>(buckets + 2);
        int current = -1;
        double sum = 0, peak = double.MinValue;
        int n = 0;
        DateTime tSum = default;
        foreach (var p in pts)
        {
            int b = (int)Math.Clamp((p.Time - from).TotalSeconds / totalSec * buckets, 0, buckets - 1);
            if (b != current && n > 0)
            {
                // keep peaks visible: bias the bucket value toward its maximum
                result.Add(new TimePoint(tSum, sum / n * 0.5 + peak * 0.5));
                sum = 0; n = 0; peak = double.MinValue;
            }
            if (n == 0) tSum = p.Time;
            current = b;
            sum += p.Value; n++;
            if (p.Value > peak) peak = p.Value;
        }
        if (n > 0) result.Add(new TimePoint(tSum, sum / n * 0.5 + peak * 0.5));
        return result;
    }

    private static TimePoint? Nearest(List<TimePoint> pts, DateTime t)
    {
        if (pts.Count == 0) return null;
        int lo = 0, hi = pts.Count - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (pts[mid].Time < t) lo = mid; else hi = mid;
        }
        return Math.Abs((pts[lo].Time - t).Ticks) <= Math.Abs((pts[hi].Time - t).Ticks) ? pts[lo] : pts[hi];
    }

    private static double NiceCeiling(double v)
    {
        if (v <= 0) return 1;
        double exp = Math.Pow(10, Math.Floor(Math.Log10(v)));
        double f = v / exp;
        double nice = f <= 1 ? 1 : f <= 2 ? 2 : f <= 2.5 ? 2.5 : f <= 5 ? 5 : 10;
        return nice * exp;
    }

    private static FormattedText Text(string s, double size, Brush brush, double dpi, bool bold = false) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? BoldFace : LabelFace, size, brush, dpi);

    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }
}

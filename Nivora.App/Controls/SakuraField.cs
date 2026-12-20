using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Nivora.App.Services;

namespace Nivora.App.Controls;

/// <summary>
/// Quiet sakura petal layer (same petal and motion as the installer, far fewer petals).
/// Pauses when the window is minimized, inactive, hidden, or when motion is reduced.
/// </summary>
public sealed class SakuraField : Canvas
{
    public static readonly DependencyProperty PetalCountProperty =
        DependencyProperty.Register(nameof(PetalCount), typeof(int), typeof(SakuraField), new PropertyMetadata(14, (d, _) => ((SakuraField)d).Rebuild()));
    public static readonly DependencyProperty IsActiveProperty =
        DependencyProperty.Register(nameof(IsActive), typeof(bool), typeof(SakuraField), new PropertyMetadata(true, (d, _) => ((SakuraField)d).UpdateRunning()));

    public int PetalCount { get => (int)GetValue(PetalCountProperty); set => SetValue(PetalCountProperty, value); }
    /// <summary>Bound to the "petals" setting and the window activation state.</summary>
    public bool IsActive { get => (bool)GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }

    private static readonly Geometry PetalGeometry = CreatePetal();
    private static readonly Brush[] PetalBrushes = CreateBrushes();
    private readonly List<Petal> _petals = [];
    private readonly Random _rnd = new();
    private TimeSpan _last = TimeSpan.Zero;
    private double _time;
    private bool _running;

    private sealed class Petal
    {
        public required Path Shape;
        public required ScaleTransform Scale;
        public required RotateTransform Rotate;
        public required TranslateTransform Translate;
        public double X, Y, Size, Fall, SwayAmp, SwayFreq, Phase, Spin, Angle, FlipFreq, FlipPhase, Depth;
    }

    public SakuraField()
    {
        IsHitTestVisible = false;
        Loaded += (_, _) => { Rebuild(); UpdateRunning(); };
        Unloaded += (_, _) => Stop();
        IsVisibleChanged += (_, _) => UpdateRunning();
        Motion.Changed += () => Dispatcher.BeginInvoke(UpdateRunning);
    }

    private static Geometry CreatePetal()
    {
        var g = Geometry.Parse("M0,10 C -3.2,7.2 -6.2,1.2 -5.7,-4.4 C -5.3,-8.3 -2.8,-10.5 -1.2,-9.9 L 0,-8.7 L 1.2,-9.9 C 2.8,-10.5 5.3,-8.3 5.7,-4.4 C 6.2,1.2 3.2,7.2 0,10 Z");
        g.Freeze();
        return g;
    }

    private static Brush[] CreateBrushes()
    {
        string[][] palettes =
        [
            ["#F2A7BA", "#FBD9E1", "#FFF6F8"],
            ["#EE9DB2", "#F8CFDA", "#FFF0F4"],
            ["#F7BFCC", "#FDE6EC", "#FFFFFF"],
        ];
        return palettes.Select(p =>
        {
            var b = new LinearGradientBrush { StartPoint = new Point(0.5, 1), EndPoint = new Point(0.5, 0) };
            b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(p[0]), 0));
            b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(p[1]), 0.5));
            b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(p[2]), 1));
            b.Freeze();
            return (Brush)b;
        }).ToArray();
    }

    private void Rebuild()
    {
        if (!IsLoaded) return;
        Children.Clear();
        _petals.Clear();
        for (int i = 0; i < PetalCount; i++)
        {
            var scale = new ScaleTransform();
            var rotate = new RotateTransform();
            var translate = new TranslateTransform();
            var tg = new TransformGroup();
            tg.Children.Add(scale);
            tg.Children.Add(rotate);
            tg.Children.Add(translate);
            var shape = new Path { Data = PetalGeometry, Fill = PetalBrushes[_rnd.Next(PetalBrushes.Length)], RenderTransform = tg, IsHitTestVisible = false };
            var p = new Petal { Shape = shape, Scale = scale, Rotate = rotate, Translate = translate };
            Spawn(p, true);
            shape.Opacity = 0.45 + 0.4 * p.Depth;
            Children.Add(shape);
            _petals.Add(p);
        }
    }

    private void Spawn(Petal p, bool initial)
    {
        double w = Math.Max(ActualWidth, 200), h = Math.Max(ActualHeight, 200);
        p.Depth = _rnd.NextDouble();
        p.Size = 6 + 7 * p.Depth;
        if (initial) { p.X = _rnd.NextDouble() * w; p.Y = _rnd.NextDouble() * h; }
        else { p.X = _rnd.NextDouble() * w * 1.1 - w * 0.25; p.Y = -20 - _rnd.NextDouble() * 60; }
        p.Fall = 14 + 22 * p.Depth + _rnd.NextDouble() * 8;
        p.SwayAmp = 10 + _rnd.NextDouble() * 18;
        p.SwayFreq = 0.3 + _rnd.NextDouble() * 0.6;
        p.Phase = _rnd.NextDouble() * Math.PI * 2;
        p.Spin = (_rnd.NextDouble() - 0.5) * 80;
        p.Angle = _rnd.NextDouble() * 360;
        p.FlipFreq = 0.5 + _rnd.NextDouble() * 1.2;
        p.FlipPhase = _rnd.NextDouble() * Math.PI * 2;
    }

    private void UpdateRunning()
    {
        bool shouldRun = IsLoaded && IsVisible && IsActive && Motion.Enabled;
        Visibility = IsActive && Motion.Enabled ? Visibility.Visible : Visibility.Collapsed;
        if (shouldRun) Start(); else Stop();
    }

    private void Start()
    {
        if (_running) return;
        _running = true;
        _last = TimeSpan.Zero;
        CompositionTarget.Rendering += OnFrame;
    }

    private void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var args = (RenderingEventArgs)e;
        if (args.RenderingTime == _last) return;
        double dt = _last == TimeSpan.Zero ? 0.016 : (args.RenderingTime - _last).TotalSeconds;
        _last = args.RenderingTime;
        if (dt > 0.1) dt = 0.1;
        _time += dt;
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        double wind = 12 + 8 * Math.Sin(_time * 0.21) + 14 * Math.Pow(Math.Max(0, Math.Sin(_time * 0.1 + 1.3)), 6);
        foreach (var p in _petals)
        {
            double depthK = 0.55 + 0.45 * p.Depth;
            double sway = Math.Sin(_time * p.SwayFreq + p.Phase) * p.SwayAmp;
            p.X += (wind * depthK + sway) * dt;
            p.Y += p.Fall * dt;
            p.Angle += p.Spin * dt;
            if (p.Y > h + 30 || p.X > w + 40) Spawn(p, false);
            double flip = Math.Cos(_time * p.FlipFreq * 2 + p.FlipPhase);
            double s = p.Size / 10.0;
            p.Scale.ScaleX = s * (0.18 + 0.82 * Math.Abs(flip));
            p.Scale.ScaleY = s * (0.85 + 0.15 * Math.Sin(_time * p.FlipFreq + p.FlipPhase));
            p.Rotate.Angle = p.Angle;
            p.Translate.X = p.X;
            p.Translate.Y = p.Y;
        }
    }
}

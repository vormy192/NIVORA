using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace NivoraSetup.Controls
{
    /// <summary>
    /// Real-time sakura petal particle field: petals tumble in 3D (flip via ScaleX),
    /// sway in a gusty breeze and drift away from the mouse cursor.
    /// </summary>
    public class SakuraField : Canvas
    {
        public static readonly DependencyProperty PetalCountProperty =
            DependencyProperty.Register(nameof(PetalCount), typeof(int), typeof(SakuraField), new PropertyMetadata(40, (d, e) => ((SakuraField)d).Rebuild()));
        public static readonly DependencyProperty MinSizeProperty =
            DependencyProperty.Register(nameof(MinSize), typeof(double), typeof(SakuraField), new PropertyMetadata(7.0));
        public static readonly DependencyProperty MaxSizeProperty =
            DependencyProperty.Register(nameof(MaxSize), typeof(double), typeof(SakuraField), new PropertyMetadata(16.0));
        public static readonly DependencyProperty SpeedProperty =
            DependencyProperty.Register(nameof(Speed), typeof(double), typeof(SakuraField), new PropertyMetadata(1.0));
        public static readonly DependencyProperty DepthBlurProperty =
            DependencyProperty.Register(nameof(DepthBlur), typeof(double), typeof(SakuraField), new PropertyMetadata(0.0));
        public static readonly DependencyProperty MaxOpacityProperty =
            DependencyProperty.Register(nameof(MaxOpacity), typeof(double), typeof(SakuraField), new PropertyMetadata(0.95));

        public int PetalCount { get => (int)GetValue(PetalCountProperty); set => SetValue(PetalCountProperty, value); }
        public double MinSize { get => (double)GetValue(MinSizeProperty); set => SetValue(MinSizeProperty, value); }
        public double MaxSize { get => (double)GetValue(MaxSizeProperty); set => SetValue(MaxSizeProperty, value); }
        /// <summary>Global speed multiplier, animatable (e.g. faster while installing).</summary>
        public double Speed { get => (double)GetValue(SpeedProperty); set => SetValue(SpeedProperty, value); }
        public double DepthBlur { get => (double)GetValue(DepthBlurProperty); set => SetValue(DepthBlurProperty, value); }
        public double MaxOpacity { get => (double)GetValue(MaxOpacityProperty); set => SetValue(MaxOpacityProperty, value); }

        /// <summary>Element whose mouse position repels petals (usually the window root).</summary>
        public IInputElement MouseSource { get; set; }

        private static readonly Geometry PetalGeometry = CreatePetal();
        private static readonly Brush[] PetalBrushes = CreateBrushes();
        private readonly List<Petal> _petals = new List<Petal>();
        private readonly Random _rnd = new Random();
        private TimeSpan _last = TimeSpan.Zero;
        private double _time;
        private bool _running;

        private sealed class Petal
        {
            public Path Shape;
            public ScaleTransform Scale;
            public RotateTransform Rotate;
            public TranslateTransform Translate;
            public double X, Y, Vx, Vy, Size, Fall, SwayAmp, SwayFreq, Phase, Spin, Angle, FlipFreq, FlipPhase, Depth;
        }

        public SakuraField()
        {
            IsHitTestVisible = false;
            ClipToBounds = false;
            Loaded += (s, e) => { Rebuild(); Start(); };
            Unloaded += (s, e) => Stop();
            IsVisibleChanged += (s, e) => { if (IsVisible) Start(); else Stop(); };
        }

        private static Geometry CreatePetal()
        {
            // Unit petal pointing up, notched tip — the classic sakura silhouette.
            var g = Geometry.Parse("M0,10 C -3.2,7.2 -6.2,1.2 -5.7,-4.4 C -5.3,-8.3 -2.8,-10.5 -1.2,-9.9 L 0,-8.7 L 1.2,-9.9 C 2.8,-10.5 5.3,-8.3 5.7,-4.4 C 6.2,1.2 3.2,7.2 0,10 Z");
            g.Freeze();
            return g;
        }

        private static Brush[] CreateBrushes()
        {
            string[][] palettes =
            {
                new[] { "#F2A7BA", "#FBD9E1", "#FFF6F8" },
                new[] { "#EE9DB2", "#F8CFDA", "#FFF0F4" },
                new[] { "#F7BFCC", "#FDE6EC", "#FFFFFF" },
                new[] { "#E58FA6", "#F5C2CF", "#FFE9EF" },
            };
            var list = new List<Brush>();
            foreach (var p in palettes)
            {
                var b = new LinearGradientBrush { StartPoint = new Point(0.5, 1), EndPoint = new Point(0.5, 0) };
                b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(p[0]), 0));
                b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(p[1]), 0.5));
                b.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(p[2]), 1));
                b.Freeze();
                list.Add(b);
            }
            return list.ToArray();
        }

        private void Rebuild()
        {
            if (!IsLoaded) return;
            Children.Clear();
            _petals.Clear();
            for (int i = 0; i < PetalCount; i++)
            {
                var p = new Petal();
                Spawn(p, initial: true);
                p.Scale = new ScaleTransform();
                p.Rotate = new RotateTransform();
                p.Translate = new TranslateTransform();
                var tg = new TransformGroup();
                tg.Children.Add(p.Scale);
                tg.Children.Add(p.Rotate);
                tg.Children.Add(p.Translate);
                p.Shape = new Path
                {
                    Data = PetalGeometry,
                    Fill = PetalBrushes[_rnd.Next(PetalBrushes.Length)],
                    RenderTransform = tg,
                    Opacity = (0.55 + 0.45 * p.Depth) * MaxOpacity,
                    IsHitTestVisible = false,
                };
                if (DepthBlur > 0 && p.Depth > 0.8)
                    p.Shape.Effect = new BlurEffect { Radius = DepthBlur * (p.Depth - 0.6) * 2.5, RenderingBias = RenderingBias.Performance };
                Children.Add(p.Shape);
                _petals.Add(p);
            }
        }

        private void Spawn(Petal p, bool initial)
        {
            double w = Math.Max(ActualWidth, 200), h = Math.Max(ActualHeight, 200);
            p.Depth = _rnd.NextDouble();
            p.Size = MinSize + (MaxSize - MinSize) * p.Depth;
            if (initial)
            {
                p.X = _rnd.NextDouble() * w;
                p.Y = _rnd.NextDouble() * h;
            }
            else if (_rnd.NextDouble() < 0.7)
            {
                p.X = _rnd.NextDouble() * w * 1.1 - w * 0.2;
                p.Y = -20 - _rnd.NextDouble() * 60;
            }
            else
            {
                p.X = -20 - _rnd.NextDouble() * 40;
                p.Y = _rnd.NextDouble() * h * 0.7;
            }
            p.Vx = p.Vy = 0;
            p.Fall = 22 + 38 * p.Depth + _rnd.NextDouble() * 14;
            p.SwayAmp = 14 + _rnd.NextDouble() * 26;
            p.SwayFreq = 0.4 + _rnd.NextDouble() * 0.9;
            p.Phase = _rnd.NextDouble() * Math.PI * 2;
            p.Spin = (_rnd.NextDouble() - 0.5) * 120;
            p.Angle = _rnd.NextDouble() * 360;
            p.FlipFreq = 0.6 + _rnd.NextDouble() * 1.6;
            p.FlipPhase = _rnd.NextDouble() * Math.PI * 2;
        }

        public void Start()
        {
            if (_running) return;
            _running = true;
            _last = TimeSpan.Zero;
            CompositionTarget.Rendering += OnFrame;
        }

        public void Stop()
        {
            if (!_running) return;
            _running = false;
            CompositionTarget.Rendering -= OnFrame;
        }

        /// <summary>Throws an extra flurry of petals from a point (celebration).</summary>
        public void Burst(Point origin, int count)
        {
            int n = 0;
            foreach (var p in _petals)
            {
                if (n++ >= count) break;
                double a = _rnd.NextDouble() * Math.PI * 2;
                double v = 140 + _rnd.NextDouble() * 260;
                p.X = origin.X; p.Y = origin.Y;
                p.Vx = Math.Cos(a) * v; p.Vy = Math.Sin(a) * v - 120;
            }
        }

        private void OnFrame(object sender, EventArgs e)
        {
            var args = (RenderingEventArgs)e;
            if (args.RenderingTime == _last) return;
            double dt = _last == TimeSpan.Zero ? 0.016 : (args.RenderingTime - _last).TotalSeconds;
            _last = args.RenderingTime;
            if (dt > 0.1) dt = 0.1;
            _time += dt;

            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 0) return;
            double speed = Speed;
            // Gusty breeze: slow base wind plus occasional gusts.
            double wind = 18 + 14 * Math.Sin(_time * 0.23) + 22 * Math.Pow(Math.Max(0, Math.Sin(_time * 0.11 + 1.3)), 6);

            Point mouse = new Point(double.NaN, double.NaN);
            if (MouseSource != null && Mouse.LeftButton != MouseButtonState.Pressed)
            {
                try { mouse = Mouse.GetPosition(this); } catch { }
            }

            foreach (var p in _petals)
            {
                double depthK = 0.55 + 0.45 * p.Depth;
                // Mouse repulsion
                if (!double.IsNaN(mouse.X))
                {
                    double dx = p.X - mouse.X, dy = p.Y - mouse.Y;
                    double d2 = dx * dx + dy * dy;
                    const double r = 110;
                    if (d2 < r * r && d2 > 1)
                    {
                        double d = Math.Sqrt(d2);
                        double force = (1 - d / r) * 900 * dt;
                        p.Vx += dx / d * force;
                        p.Vy += dy / d * force;
                    }
                }
                double damp = Math.Pow(0.12, dt);
                p.Vx *= damp; p.Vy *= damp;

                double sway = Math.Sin(_time * p.SwayFreq + p.Phase) * p.SwayAmp;
                p.X += ((wind * depthK + sway) * speed + p.Vx) * dt;
                p.Y += (p.Fall * speed + p.Vy) * dt;
                p.Angle += p.Spin * dt * (0.5 + 0.5 * speed);

                if (p.Y > h + 30 || p.X > w + 40 || p.X < -120 || p.Y < -200)
                    Spawn(p, initial: false);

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
}

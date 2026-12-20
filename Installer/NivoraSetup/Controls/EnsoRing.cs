using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace NivoraSetup.Controls
{
    /// <summary>
    /// Ensō (円相) — a zen brush circle that is painted as progress grows.
    /// Brush thickness, wobble and dry-brush streaks are procedural.
    /// </summary>
    public class EnsoRing : FrameworkElement
    {
        public static readonly DependencyProperty ProgressProperty =
            DependencyProperty.Register(nameof(Progress), typeof(double), typeof(EnsoRing),
                new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty InkProperty =
            DependencyProperty.Register(nameof(Ink), typeof(Brush), typeof(EnsoRing),
                new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0x2A, 0x26, 0x2E)), FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty AccentProperty =
            DependencyProperty.Register(nameof(Accent), typeof(Brush), typeof(EnsoRing),
                new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0xA6, 0x3B, 0x42)), FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty ThicknessProperty =
            DependencyProperty.Register(nameof(Thickness), typeof(double), typeof(EnsoRing),
                new FrameworkPropertyMetadata(14.0, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>0..1 — fraction of the circle painted.</summary>
        public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
        public Brush Ink { get => (Brush)GetValue(InkProperty); set => SetValue(InkProperty, value); }
        public Brush Accent { get => (Brush)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
        public double Thickness { get => (double)GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }

        private const double StartDeg = -118;   // brush lands upper-left
        private const double FullSweep = 338;   // an ensō never quite closes

        protected override void OnRender(DrawingContext dc)
        {
            double size = Math.Min(ActualWidth, ActualHeight);
            if (size <= 0) return;
            var c = new Point(ActualWidth / 2, ActualHeight / 2);
            double t = Thickness;
            double r = size / 2 - t * 1.25;

            // Faint guide circle, like a pencil sketch on washi.
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(0x18, 0x24, 0x23, 0x26)), 1), c, r, r);

            double p = Math.Max(0, Math.Min(1, Progress));
            if (p <= 0.002) return;
            double sweep = FullSweep * p;
            int n = Math.Max(6, (int)(sweep / 0.8));

            var outer = new List<Point>(n + 1);
            var inner = new List<Point>(n + 1);
            for (int i = 0; i <= n; i++)
            {
                double f = (double)i / n * p;
                double a = (StartDeg + FullSweep * f) * Math.PI / 180;
                double rr = Radius(r, a);
                double w = BrushWidth(f, p) * t;
                // Bristle roughness: high-frequency jitter on each edge independently.
                double jo = 1 + 0.035 * Math.Sin(f * 71) + 0.02 * Math.Sin(f * 157 + 1.3);
                double ji = 1 + 0.03 * Math.Sin(f * 89 + 0.4) + 0.02 * Math.Sin(f * 181 + 2.1);
                double ca = Math.Cos(a), sa = Math.Sin(a);
                outer.Add(new Point(c.X + ca * (rr + w * 0.55 * jo), c.Y + sa * (rr + w * 0.55 * jo)));
                inner.Add(new Point(c.X + ca * (rr - w * 0.45 * ji), c.Y + sa * (rr - w * 0.45 * ji)));
            }

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(outer[0], true, true);
                ctx.PolyLineTo(outer.GetRange(1, outer.Count - 1), true, true);
                inner.Reverse();
                ctx.PolyLineTo(inner, true, true);
            }
            geo.Freeze();

            // Ink: deep sumi with a faint indigo cast, lighter where the brush runs dry.
            var ink = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            ink.GradientStops.Add(new GradientStop(Color.FromArgb(0xF2, 0x1F, 0x1C, 0x24), 0));
            ink.GradientStops.Add(new GradientStop(Color.FromArgb(0xEA, 0x2E, 0x2A, 0x38), 0.6));
            ink.GradientStops.Add(new GradientStop(Color.FromArgb(0xD8, 0x3C, 0x37, 0x44), 1));
            ink.Freeze();
            dc.DrawGeometry(ink, null, geo);

            // Kasure: paper-coloured dry streaks running inside the stroke toward its tail.
            double[] lanes = { -0.30, -0.12, 0.05, 0.22, 0.36 };
            double[] starts = { 0.62, 0.48, 0.70, 0.55, 0.80 };
            for (int k = 0; k < lanes.Length; k++)
            {
                double from = starts[k];
                if (p <= from + 0.01) continue;
                var sg = new StreamGeometry();
                using (var ctx = sg.Open())
                {
                    bool first = true;
                    for (double f = from; f <= p; f += 0.003)
                    {
                        double a = (StartDeg + FullSweep * f) * Math.PI / 180;
                        double off = lanes[k] * BrushWidth(f, p) * t;
                        double rr = Radius(r, a) + off;
                        var pt = new Point(c.X + Math.Cos(a) * rr, c.Y + Math.Sin(a) * rr);
                        if (first) { ctx.BeginFigure(pt, false, false); first = false; }
                        else ctx.LineTo(pt, true, true);
                    }
                }
                sg.Freeze();
                double strength = 0.35 + 0.1 * k;
                var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(255 * strength), 0xF4, 0xF0, 0xEA)), 0.9 + (k % 2) * 0.6)
                { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                pen.Freeze();
                dc.DrawGeometry(null, pen, sg);
            }

            // Ink pooling where the brush first lands.
            double a0 = StartDeg * Math.PI / 180;
            var land = new Point(c.X + Math.Cos(a0) * Radius(r, a0), c.Y + Math.Sin(a0) * Radius(r, a0));
            dc.DrawEllipse(ink, null, new Point(land.X + 1.5, land.Y + 1), t * 0.72, t * 0.66);

            // Wet bead of ink with a touch of shu-red at the leading tip while painting.
            if (p < 0.999)
            {
                double a = (StartDeg + sweep) * Math.PI / 180;
                double rr = Radius(r, a);
                var tip = new Point(c.X + Math.Cos(a) * rr, c.Y + Math.Sin(a) * rr);
                double w = BrushWidth(p, p) * t;
                dc.DrawEllipse(ink, null, tip, w * 0.55, w * 0.55);
                dc.PushOpacity(0.9);
                dc.DrawEllipse(Accent, null, tip, w * 0.2, w * 0.2);
                dc.Pop();
            }
        }

        private static double Radius(double r, double a) =>
            r * (1 + 0.016 * Math.Sin(3 * a + 0.7) + 0.008 * Math.Sin(7 * a + 1.9));

        // Thickness profile: heavy press at the start, breathing mid-stroke, dry taper at the end.
        private static double BrushWidth(double f, double p)
        {
            double press = 1.45 - 0.75 * f + 0.16 * Math.Sin(f * Math.PI * 4 + 0.6);
            double start = Math.Min(1, 0.6 + f * 12);
            double tail = 1;
            if (p > 0.9) tail = 1 - Math.Max(0, (f - 0.86) / 0.14) * 0.9;
            return Math.Max(0.08, press * start * tail);
        }
    }
}

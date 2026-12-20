// Renders the NIVORA sakura icon at all standard sizes and packs them into one .ico (PNG entries).
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        string outIco = args.Length > 0 ? args[0] : "nivora.ico";
        string? outPng = args.Length > 1 ? args[1] : null;
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
        var pngs = new List<byte[]>();
        foreach (var s in sizes) pngs.Add(Render(s));
        if (outPng != null) File.WriteAllBytes(outPng, Render(512));

        using var fs = File.Create(outIco);
        using var w = new BinaryWriter(fs);
        w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            int s = sizes[i];
            w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)(s >= 256 ? 0 : s));
            w.Write((byte)0); w.Write((byte)0);
            w.Write((short)1); w.Write((short)32);
            w.Write(pngs[i].Length); w.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
        Console.WriteLine($"Icon written: {outIco}");
        return 0;
    }

    static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    static byte[] Render(int size)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            double k = size / 256.0;
            dc.PushTransform(new ScaleTransform(k, k));

            // Tile: deep indigo ink with soft dawn glow
            var tile = new RectangleGeometry(new Rect(8, 8, 240, 240), 58, 58);
            var bg = new LinearGradientBrush(C("#3A3F5E"), C("#1E1B26"), new Point(0, 0), new Point(1, 1));
            dc.DrawGeometry(bg, null, tile);
            var glow = new RadialGradientBrush(C("#66E9A9B8"), C("#00E9A9B8")) { Center = new Point(0.5, 0.52), GradientOrigin = new Point(0.5, 0.52), RadiusX = 0.55, RadiusY = 0.55 };
            dc.DrawGeometry(glow, null, tile);
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(C("#30FFFFFF")), 2), new RectangleGeometry(new Rect(9, 9, 238, 238), 57, 57));

            // Sakura flower
            var petal = Geometry.Parse("M0,0 C -24,-12 -42,-48 -36,-74 C -32,-93 -15,-104 -6,-97 L 0,-85 L 6,-97 C 15,-104 32,-93 36,-74 C 42,-48 24,-12 0,0 Z");
            var petalBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 1), EndPoint = new Point(0.5, 0),
                GradientStops = { new GradientStop(C("#E58FA6"), 0), new GradientStop(C("#F7CBD6"), 0.45), new GradientStop(C("#FFF6F8"), 1) }
            };
            var edge = new Pen(new SolidColorBrush(C("#40A63B42")), 1.2);
            double scale = size <= 24 ? 1.06 : 0.98;
            for (int i = 0; i < 5; i++)
            {
                dc.PushTransform(new TranslateTransform(128, 131));
                dc.PushTransform(new RotateTransform(i * 72));
                dc.PushTransform(new ScaleTransform(scale, scale));
                dc.DrawGeometry(petalBrush, size >= 48 ? edge : null, petal);
                dc.Pop(); dc.Pop(); dc.Pop();
            }
            // Stamens
            if (size >= 32)
            {
                var stamenPen = new Pen(new SolidColorBrush(C("#C24F63")), 2.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                for (int i = 0; i < 10; i++)
                {
                    double a = (i * 36 + 18) * Math.PI / 180;
                    double len = i % 2 == 0 ? 30 : 23;
                    var p2 = new Point(128 + Math.Sin(a) * len, 131 - Math.Cos(a) * len);
                    dc.DrawLine(stamenPen, new Point(128, 131), p2);
                    dc.DrawEllipse(new SolidColorBrush(C("#F2C14E")), null, p2, 3.6, 3.6);
                }
            }
            dc.DrawEllipse(new SolidColorBrush(C("#A63B42")), null, new Point(128, 131), size <= 24 ? 15 : 11, size <= 24 ? 15 : 11);
            dc.Pop();
        }
        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }
}

using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Headroom.UI
{
    /// <summary>Base for controls that animate every frame while visible.</summary>
    public abstract class Animated : FrameworkElement
    {
        protected double T;
        readonly DateTime t0 = DateTime.Now;
        protected Animated()
        {
            IsVisibleChanged += (_, _) => { if (IsVisible) CompositionTarget.Rendering += Tick; else CompositionTarget.Rendering -= Tick; };
        }
        void Tick(object s, EventArgs e) { T = (DateTime.Now - t0).TotalSeconds; InvalidateVisual(); }
        protected static Brush B(string hex) { var b = (SolidColorBrush)new BrushConverter().ConvertFrom(hex)!; b.Freeze(); return b; }
        protected static Pen P(Color c, double w) { var p = new Pen(new SolidColorBrush(c), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }; p.Freeze(); return p; }
        protected static FormattedText Txt(string s, double size, Brush b, bool mono = true, FontWeight? w = null) =>
            new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily(mono ? "Cascadia Mono, Consolas" : "Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, w ?? FontWeights.SemiBold, FontStretches.Normal),
                size, b, 1.25);
    }

    /// <summary>The Headroom mark: an ear drawn only with wave lines (same geometry as assets/logo.svg).</summary>
    public class LogoMark : Animated
    {
        const string Ear = "M214 168 C236 92 362 66 404 150 C440 222 404 282 364 322 C334 352 340 404 304 434 C272 460 230 446 226 412";
        static readonly Geometry EarGeo = Geometry.Parse(Ear);
        static readonly Point Focus = new(300, 262);
        static readonly double[] Scales = { 1.0, 0.75, 0.51, 0.28 };
        public bool Tile { get; set; } = true;
        public bool Pulse { get; set; } = true;
        public double Level { get; set; }       // 0..1, makes the waves react to sound
        protected override void OnRender(DrawingContext dc)
        {
            double size = Math.Min(ActualWidth, ActualHeight), k = size / 512, ox = (ActualWidth - size) / 2, oy = (ActualHeight - size) / 2;
            if (size <= 0) return;
            if (Tile)
            {
                dc.DrawRoundedRectangle(Brushes.Black, new Pen(B("#1D2127"), Math.Max(1, 6 * k)), new Rect(ox + 3 * k, oy + 3 * k, size - 6 * k, size - 6 * k), 109 * k, 109 * k);
            }
            for (int i = 0; i < Scales.Length; i++)
            {
                double s = Scales[i];
                var tg = new TransformGroup();
                tg.Children.Add(new TranslateTransform(-Focus.X, -Focus.Y));
                tg.Children.Add(new ScaleTransform(s, s));
                tg.Children.Add(new TranslateTransform(Focus.X - 70, Focus.Y - 6));
                tg.Children.Add(new ScaleTransform(k, k));
                tg.Children.Add(new TranslateTransform(ox, oy));
                var g = EarGeo.Clone(); g.Transform = tg;
                double baseA = 1 - i * 0.2;
                double wave = Pulse ? 0.5 + 0.5 * Math.Sin(T * 2.2 - i * 1.1) : 1;
                double a = baseA * (Pulse ? 0.45 + 0.55 * wave : 1) * (0.75 + 0.25 * Math.Min(1, Level * 3 + (Pulse ? 0 : 1)));
                byte A = (byte)(255 * Math.Clamp(a, 0, 1));
                dc.DrawGeometry(null, P(Color.FromArgb(A, 255, 255, 255), 13 * k * (1 + Level * 0.4 * (Scales.Length - i) / Scales.Length)), g);
            }
            dc.DrawEllipse(Brushes.White, null, new Point(ox + (Focus.X - 70) * k, oy + (Focus.Y - 6) * k), 10 * k, 10 * k);
        }
    }

    /// <summary>Background of thin travelling wave lines; they swell around the mouse.</summary>
    public class WaveField : Animated
    {
        Point mouse = new(-1000, -1000);
        public int Lines { get; set; } = 16;
        public double Intensity { get; set; } = 1;
        public WaveField()
        {
            IsHitTestVisible = false;
            Loaded += (_, _) => { var w = Window.GetWindow(this); if (w != null) w.MouseMove += (s, e) => mouse = e.GetPosition(this); };
        }
        protected override void OnRender(DrawingContext dc)
        {
            double W = ActualWidth, H = ActualHeight;
            if (W <= 0) return;
            for (int l = 0; l < Lines; l++)
            {
                double y0 = H * (l + 1) / (Lines + 1), ph = l * 0.7;
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    for (int i = 0; i <= 90; i++)
                    {
                        double x = W * i / 90.0;
                        double near = Math.Exp(-((x - mouse.X) * (x - mouse.X) + (y0 - mouse.Y) * (y0 - mouse.Y)) / (2 * 140 * 140));
                        double amp = (6 + 26 * near) * Intensity * (0.6 + 0.4 * Math.Sin(T * 0.6 + l));
                        double y = y0 + amp * Math.Sin(x / W * 9 + T * 1.4 + ph) * Math.Sin(x / W * Math.PI);
                        if (i == 0) ctx.BeginFigure(new Point(x, y), false, false); else ctx.LineTo(new Point(x, y), true, false);
                    }
                }
                byte a = (byte)(10 + 22 * (0.5 + 0.5 * Math.Sin(T * 0.8 + l * 0.5)));
                dc.DrawGeometry(null, P(Color.FromArgb(a, 255, 255, 255), 1.2), geo);
            }
        }
    }

    /// <summary>7.1 sound radar. Speakers glow with their level; click one to test it.</summary>
    public class Radar : Animated
    {
        static readonly (string n, double? az)[] Spk = { ("FL", -30), ("FR", 30), ("FC", 0), ("LFE", null), ("BL", -145), ("BR", 145), ("SL", -100), ("SR", 100) };
        public float[] Levels = new float[8];
        public bool Active;
        public event Action<int> SpeakerClicked;
        int hover = -1;
        Point Pos(int i, double R) { var az = Spk[i].az; if (az == null) return new Point(R * 0.3, R * 0.3); double r = az.Value * Math.PI / 180; return new Point(Math.Sin(r) * R, -Math.Cos(r) * R); }
        int Hit(Point p)
        {
            double c = Math.Min(ActualWidth, ActualHeight) / 2, R = c * 0.76;
            var q = new Point(p.X - ActualWidth / 2, p.Y - ActualHeight / 2);
            int best = -1; double bd = 1e9;
            for (int i = 0; i < 8; i++) { var s = Pos(i, R); double d = Math.Sqrt((s.X - q.X) * (s.X - q.X) + (s.Y - q.Y) * (s.Y - q.Y)); if (d < bd) { bd = d; best = i; } }
            return bd < 34 ? best : -1;
        }
        protected override void OnMouseMove(MouseEventArgs e) { hover = Hit(e.GetPosition(this)); Cursor = hover >= 0 ? Cursors.Hand : null; }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { var i = Hit(e.GetPosition(this)); if (i >= 0) SpeakerClicked?.Invoke(i); }
        protected override void OnRender(DrawingContext dc)
        {
            double c = Math.Min(ActualWidth, ActualHeight) / 2, R = c * 0.76;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
            dc.PushTransform(new TranslateTransform(ActualWidth / 2, ActualHeight / 2));
            for (int k = 1; k <= 4; k++) dc.DrawEllipse(null, P(Color.FromArgb((byte)(k == 4 ? 60 : 28), 255, 255, 255), 1), new Point(), R * k / 4, R * k / 4);
            if (Active)
            {   // rotating sweep
                double a = T * 1.6;
                for (int j = 0; j < 14; j++)
                {
                    double aa = a - j * 0.035;
                    dc.DrawLine(P(Color.FromArgb((byte)(50 - j * 3.4), 198, 255, 61), 2), new Point(), new Point(Math.Sin(aa) * R, -Math.Cos(aa) * R));
                }
            }
            double sx = 0, sy = 0, tot = 0;
            for (int i = 0; i < 8; i++) { if (Spk[i].az == null) continue; var p = Pos(i, R); sx += p.X * Levels[i]; sy += p.Y * Levels[i]; tot += Levels[i]; }
            if (tot > 0.002)
            {
                var bp = new Point(sx / tot, sy / tot); double rad = 40 + Math.Min(70, tot * 320);
                var rg = new RadialGradientBrush(Color.FromArgb(150, 198, 255, 61), Color.FromArgb(0, 198, 255, 61));
                dc.DrawEllipse(rg, null, bp, rad, rad);
            }
            // listener
            dc.DrawEllipse(B("#0A0B0D"), P(Colors.White, 2), new Point(), 24, 28);
            var nose = new StreamGeometry(); using (var g = nose.Open()) { g.BeginFigure(new Point(-6, -27), true, true); g.LineTo(new Point(0, -38), true, false); g.LineTo(new Point(6, -27), true, false); }
            dc.DrawGeometry(Brushes.White, null, nose);
            for (int i = 0; i < 8; i++)
            {
                var p = Pos(i, R); double l = Math.Min(1, Math.Sqrt(Levels[i]) * 4), r = Spk[i].az == null ? 17 : 21;
                if (l > 0.02) dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(70 * l), 198, 255, 61)), null, p, r + 22 * l, r + 22 * l);
                dc.DrawEllipse(i == hover ? B("#1A1E24") : B("#0C0E11"), P(l > 0.05 ? Color.FromArgb((byte)(130 + 125 * l), 198, 255, 61) : Color.FromRgb(58, 63, 72), 2), p, r, r);
                var t = Txt(Spk[i].n, 11, l > 0.05 ? Brushes.White : B("#8A919C"));
                dc.DrawText(t, new Point(p.X - t.Width / 2, p.Y - t.Height / 2));
            }
            dc.Pop();
        }
    }

    /// <summary>Frequency response graph (20 Hz - 20 kHz, ±12 dB).</summary>
    public class EqGraph : FrameworkElement
    {
        (double f, double db)[] curve = Array.Empty<(double, double)>();
        public void SetCurve((double f, double db)[] c) { curve = c; InvalidateVisual(); }
        protected override void OnRender(DrawingContext dc)
        {
            double W = ActualWidth, H = ActualHeight;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, W, H));
            double X(double f) => Math.Log10(f / 20) / 3 * W; double Y(double d) => H / 2 - Math.Clamp(d, -12, 12) / 24 * H;
            var grid = new Pen(new SolidColorBrush(Color.FromRgb(26, 29, 34)), 1);
            var lbl = new SolidColorBrush(Color.FromRgb(93, 100, 112));
            foreach (var f in new[] { 50, 100, 200, 500, 1000, 2000, 5000, 10000 })
            {
                dc.DrawLine(grid, new Point(X(f), 0), new Point(X(f), H));
                var t = new FormattedText(f >= 1000 ? f / 1000 + "k" : f.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Cascadia Mono, Consolas"), 10, lbl, 1.25);
                dc.DrawText(t, new Point(X(f) + 4, H - 16));
            }
            foreach (var d in new[] { -9, -6, -3, 3, 6, 9 }) dc.DrawLine(grid, new Point(0, Y(d)), new Point(W, Y(d)));
            dc.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(58, 63, 72)), 1) { DashStyle = DashStyles.Dash }, new Point(0, Y(0)), new Point(W, Y(0)));
            if (curve.Length < 2) return;
            var line = new StreamGeometry(); var fill = new StreamGeometry();
            using (var g = line.Open()) { g.BeginFigure(new Point(X(curve[0].f), Y(curve[0].db)), false, false); foreach (var p in curve.Skip(1)) g.LineTo(new Point(X(p.f), Y(p.db)), true, true); }
            using (var g = fill.Open()) { g.BeginFigure(new Point(0, Y(0)), true, true); foreach (var p in curve) g.LineTo(new Point(X(p.f), Y(p.db)), true, true); g.LineTo(new Point(W, Y(0)), true, true); }
            dc.DrawGeometry(new LinearGradientBrush(Color.FromArgb(70, 198, 255, 61), Color.FromArgb(0, 198, 255, 61), 90), null, fill);
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromRgb(198, 255, 61)), 2.5), line);
        }
    }

    /// <summary>Installer progress: a live waveform that lights up as installation advances.</summary>
    public class WaveProgress : Animated
    {
        public double Value { get; set; }       // 0..1
        public bool Busy { get; set; } = true;
        protected override void OnRender(DrawingContext dc)
        {
            double W = ActualWidth, H = ActualHeight, mid = H / 2;
            if (W <= 0) return;
            double cut = W * Math.Clamp(Value, 0, 1);
            int bars = (int)(W / 6);
            for (int i = 0; i < bars; i++)
            {
                double x = i * 6 + 3;
                double env = 0.25 + 0.75 * Math.Abs(Math.Sin(i * 0.37 + T * (Busy ? 3 : 0.5)) * Math.Sin(i * 0.11 + T * 1.3));
                double h = Math.Max(2, env * (H * 0.9));
                bool lit = x <= cut;
                var col = lit ? Color.FromArgb(255, 198, 255, 61) : Color.FromArgb(46, 255, 255, 255);
                dc.DrawRoundedRectangle(new SolidColorBrush(col), null, new Rect(x - 1.5, mid - h / 2, 3, h), 1.5, 1.5);
            }
        }
    }

    /// <summary>Thin level meter.</summary>
    public class Meter : FrameworkElement
    {
        double v;
        public double Value { get => v; set { v = value; InvalidateVisual(); } }
        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(27, 30, 35)), null, new Rect(0, 0, ActualWidth, ActualHeight), 2, 2);
            double w = ActualWidth * Math.Clamp(v, 0, 1);
            if (w > 0) dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(255, 255, 255), Color.FromRgb(198, 255, 61), 0), null, new Rect(0, 0, w, ActualHeight), 2, 2);
        }
    }
}

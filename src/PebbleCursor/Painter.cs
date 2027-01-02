using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PebbleCursor.Core;

namespace PebbleCursor;

/// <summary>Draws a <see cref="Pet"/> with its feet and antennae where its pose says. Same drawing order as the playground.</summary>
sealed class Painter
{
    readonly Dictionary<string, BitmapSource> full = new();
    Dictionary<string, BitmapSource> art = new();
    int artFor;
    readonly Geometry hole;

    static readonly Color[] Glows = [default, Color.FromRgb(90, 169, 255), Color.FromRgb(255, 170, 50), Color.FromRgb(60, 215, 130), Color.FromRgb(255, 85, 85)];
    static readonly Typeface Letters = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    public Painter()
    {
        foreach (var name in Rig.Parts.Keys)
        {
            var b = new BitmapImage(new Uri($"pack://application:,,,/PebbleCursor;component/art/{name}.png"));
            b.Freeze(); full[name] = b;
        }
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(P(Rig.Hole[0]), true, true);
            c.PolyLineTo(Rig.Hole.Skip(1).Select(P).ToList(), false, false);
        }
        g.Freeze(); hole = g;
    }

    static Point P(Pt p) => new(p.X, p.Y);

    /// <summary>Shrinks the 512 px pictures once for the size on screen, which looks smoother and draws faster than shrinking every frame.</summary>
    void Fit(double pixels)
    {
        var want = (int)Math.Min(512, Math.Ceiling(pixels * 1.5 / 32) * 32);
        if (want == artFor) return;
        artFor = want;
        art = full.ToDictionary(kv => kv.Key, kv =>
        {
            if (want == 512) return kv.Value;
            var k = want / 512.0; int w = Math.Max(1, (int)Math.Round(kv.Value.PixelWidth * k)), h = Math.Max(1, (int)Math.Round(kv.Value.PixelHeight * k));
            var v = new DrawingVisual(); RenderOptions.SetBitmapScalingMode(v, BitmapScalingMode.HighQuality);
            using (var c = v.RenderOpen()) c.DrawImage(kv.Value, new Rect(0, 0, w, h));
            var t = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32); t.Render(v); t.Freeze();
            return (BitmapSource)t;
        });
    }

    /// <summary>Draws the pet with its middle at <paramref name="at"/>, <paramref name="size"/> units tall; a unit is <paramref name="dpi"/> pixels.</summary>
    public void Draw(DrawingContext c, Pet p, Point at, double size, double dpi)
    {
        Fit(size * dpi);
        double u = size / 1024, f = Math.Abs(p.Face) < .12 ? (p.Face < 0 ? -.12 : .12) : p.Face, up = p.Z;
        var held = p.State == Doing.Drag; var mid = Rig.Centre;
        var breathe = p.Calm ? 0 : Math.Sin(p.T * (p.Nap > .5 ? 1.8 : 3)) * .012 * (1 + p.Nap);
        var bob = Math.Abs(Math.Sin(p.Phase)) * -20 * p.Walk;

        var whole = Matrix.Identity; whole.Translate(-mid.X, -mid.Y); whole.Scale(u, u); whole.Translate(at.X, at.Y);
        c.PushTransform(new MatrixTransform(whole));
        if (!held)
        {
            var k = 1 / (1 + up / 260);
            c.DrawEllipse(Fill(Color.FromArgb((byte)(51 * k), 0, 0, 0)), null, new Point(mid.X, Rig.Ground - 4 - p.Tuck * 62), 270 * k + p.Sit * 50, 26 * k);
        }
        c.PushTransform(new TranslateTransform(0, -up));
        c.PushTransform(new ScaleTransform(f, 1, mid.X, mid.Y));
        if (p.Mood != Mood.Idle)
        {
            var a = .5 + .14 * Math.Sin(p.T * 4); var g = Glows[(int)p.Mood];
            Color With(Color x, double o) => Color.FromArgb((byte)(255 * Math.Min(1, o)), x.R, x.G, x.B);
            // Canvas starts this fade 230 out from the middle and ends it at 640.
            var brush = new RadialGradientBrush(new GradientStopCollection
            {
                new(With(Colors.White, a + .2), 230 / 640.0), new(With(g, a + .15), (230 + .32 * 410) / 640), new(With(g, 0), 1),
            });
            brush.Freeze(); c.DrawEllipse(brush, null, P(mid), 640, 640);
        }
        // Squash from the ground up.
        c.PushTransform(new ScaleTransform(1 + p.Squash * .55, 1 - p.Squash, mid.X, Rig.Ground));
        double turn = p.Rot * (f < 0 ? -1 : 1), dy = p.Sit * 70 + bob + p.Nap * 22;

        var legs = 1 - Math.Max(p.Tuck, p.Nap);
        if (legs > .03) for (var i = 0; i < 2; i++) Leg(c, p, Rig.Legs[i], p.Phase + i * Math.PI, dy, legs, held, turn);

        var body = Matrix.Identity; body.Translate(-mid.X, -mid.Y); body.Scale(1 - breathe, 1 + breathe); body.Rotate(Deg(turn)); body.Translate(mid.X, mid.Y + dy);
        c.PushTransform(new MatrixTransform(body));
        for (var i = 0; i < 4; i++)
        {
            var a = Rig.Antennae[i];
            c.PushTransform(new RotateTransform(Deg(p.AntennaAngle[i]), a.Base.X, a.Base.Y)); Part(c, a.Img); c.Pop();
        }
        Part(c, "body");
        c.PushClip(hole);
        var eye = Matrix.Identity; eye.Translate(-Rig.Eye.X, -Rig.Eye.Y); eye.Scale(p.Pupil, p.Pupil); eye.Translate(Rig.Eye.X + p.GazeX, Rig.Eye.Y + p.GazeY);
        c.PushTransform(new MatrixTransform(eye)); Part(c, "pupil"); c.Pop();
        if (p.Lid > .02)
        {
            var k = p.Lid * 1.56;
            c.DrawEllipse(Fill(Color.FromArgb(71, 0, 0, 0)), null, new Point(556, 380), 290, 246 * k);
            c.PushTransform(new ScaleTransform(1, k, 0, 366)); Part(c, "lid"); c.Pop();
        }
        c.Pop(); c.Pop();
        if (p.Nap > .03) { c.PushOpacity(Math.Min(1, p.Nap * 1.4)); Part(c, "tuck"); c.Pop(); }
        c.Pop(); c.Pop(); c.Pop(); c.Pop();

        if (p.Nap > .6) for (var i = 0; i < 3; i++)
        {
            var q = (p.T * .4 + i / 3.0) % 1; var o = Math.Sin(q * Math.PI) * .85;
            var text = new FormattedText("z", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Letters, size * (.13 + q * .1), Brushes.White, dpi);
            var shape = text.BuildGeometry(new Point(at.X + size * (.3 + q * .22), at.Y - size * (.3 + q * .45) - text.Baseline));
            // White with a dark edge, to show on any wallpaper.
            c.PushOpacity(o); c.DrawGeometry(null, new Pen(Fill(Color.FromRgb(34, 34, 38)), size * .035) { LineJoin = PenLineJoin.Round }, shape); c.DrawGeometry(Brushes.White, null, shape); c.Pop();
        }
    }

    void Leg(DrawingContext c, Pet p, Leg l, double phase, double dy, double legs, bool held, double turn)
    {
        double w = p.Walk, hx = l.Hip.X, hy = l.Hip.Y + dy;
        double ax = l.Ankle.X - Math.Cos(phase) * 46 * w + l.Out * p.Sit * 62, ay = l.Ankle.Y - Math.Max(0, Math.Sin(phase)) * 52 * w;
        if (p.Z > 0) ay += 10;
        if (held) { ay += 34; ax -= l.Out * 18 + Math.Sin(p.Rot * 2) * 30; }
        ax = hx + (ax - hx) * legs; ay = hy + (ay - hy) * legs;
        if (held) c.PushTransform(new RotateTransform(Deg(turn), Rig.Centre.X, Rig.Centre.Y));

        double ox = l.Ankle.X - l.Hip.X, oy = l.Ankle.Y - l.Hip.Y, nx = ax - hx, ny = ay - hy, k = Math.Sqrt((nx * nx + ny * ny) / (ox * ox + oy * oy));
        var shin = Matrix.Identity; shin.Translate(-l.Hip.X, -l.Hip.Y); shin.Scale(Math.Clamp(k, .75, 1.15), k); shin.Rotate(Deg(Math.Atan2(ny, nx) - Math.Atan2(oy, ox))); shin.Translate(hx, hy);
        c.PushTransform(new MatrixTransform(shin)); Part(c, l.Shin); c.Pop();
        var foot = Matrix.Identity; foot.Translate(-l.Ankle.X, -l.Ankle.Y); foot.Scale(legs, legs);
        foot.Rotate(Deg(-Math.Max(0, Math.Sin(phase)) * .35 * w + (held || p.Z > 0 ? l.Out * .35 : 0))); foot.Translate(ax, ay);
        c.PushTransform(new MatrixTransform(foot)); Part(c, l.Foot); c.Pop();
        if (held) c.Pop();
    }

    void Part(DrawingContext c, string name) { var b = Rig.Parts[name]; c.DrawImage(art[name], new Rect(b[0], b[1], b[2] - b[0], b[3] - b[1])); }
    static double Deg(double r) => r * 180 / Math.PI;
    static Brush Fill(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}

using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PebbleCursor.Core;

namespace PebbleCursor;

/// <summary>PebbleCursor.exe --sheet file.png draws every action in one picture, to check the drawing without a mouse.</summary>
static class Sheet
{
    public static int Save(string file)
    {
        const int cell = 300;
        var painter = new Painter(); var visual = new DrawingVisual(); var n = 0;
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var c = visual.RenderOpen())
        {
            c.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xEF, 0xB9, 0x3F)), null, new Rect(0, 0, cell * 6, cell * 3));
            void Snap(Pet p)
            {
                double x = n % 6 * cell, y = n / 6 * cell; n++;
                c.PushClip(new RectangleGeometry(new Rect(x, y, cell, cell)));
                painter.Draw(c, p, new Point(x + cell / 2, y + cell / 2 + 10), p.Size, 1); c.Pop();
            }
            Pet New(Mood m = Mood.Idle) { var p = new Pet { Size = 200, Random = () => .99 }; p.Place(400, 400, 560, 330); p.SetMood(m); return p; }
            void Run(Pet p, double secs, Action<double>? f = null) { for (var i = 0; i < secs * 120; i++) { f?.Invoke(i / 120.0); p.Step(1 / 120.0); } }
            var p = New(); Run(p, 1); Snap(p);
            p = New(); Run(p, 1.03, t => p.Move(560 + t * 450, 330)); Snap(p); Run(p, .1, t => p.Move(1023 + t * 450, 330)); Snap(p);
            p = New(); Run(p, .7, t => p.Move(560 - t * 600, 330)); Snap(p);
            p = New(); Run(p, .3); Run(p, .35, t => p.Move(560 + t * 9000, 330)); Snap(p); Run(p, 1.6); Snap(p);
            p = New(); Run(p, 1); p.Press(560, 330); Run(p, .05); Snap(p);
            p = New(); Run(p, .3, _ => p.Wheel(12)); Snap(p);
            p = New(); p.Press(560, 330); Run(p, .8, t => p.Move(560 + t * 700, 330)); Snap(p); Run(p, 1); Snap(p); p.Release(); Run(p, 1.2); Snap(p);
            p = New(); Run(p, .7, t => p.Move(560 + Math.Sin(t * 40) * 90, 330)); Run(p, 1.1); Snap(p);
            p = New(); Run(p, 8); Snap(p); Run(p, 7); Snap(p);
            p = New(Mood.Asking); Run(p, 1.6); Snap(p); p = New(Mood.Finished); Run(p, .15); Snap(p); p = New(Mood.Failed); Run(p, 1.5); Snap(p); p = New(Mood.Working); Run(p, 1.5); Snap(p);
        }
        var image = new RenderTargetBitmap(cell * 6, cell * 3, 96, 96, PixelFormats.Pbgra32); image.Render(visual);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(image));
        using var s = File.Create(file); png.Save(s);
        return 0;
    }
}

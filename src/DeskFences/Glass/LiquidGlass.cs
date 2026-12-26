using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DeskFences.Glass;

// The Liquid theme's glass. Windows' acrylic can only blur; this draws the piece of wallpaper behind
// a fence as a thick pane would show it: blurred and tinted in the middle, bent and split into
// colours along the rounded edge, with a rim that catches light at the top left and bottom right.
//
// The middle comes ready-made from a per-monitor picture, so only a thin band along the edge is
// computed per fence, and only when it moves, resizes or the wallpaper changes. Outside the rounded
// shape it draws the plain wallpaper, which makes the window's square corners disappear.
public static class LiquidGlass
{
    // How much of the wallpaper shows, like the slider in iOS 27.
    // Contrast: white text keeps at least this much, whatever the wallpaper (4.5 is the WCAG minimum).
    public static readonly (string Name, double Tint, double Contrast)[] Levels =
    {
        ("Clearer", 0.30, 4.8),
        ("Balanced", 0.52, 6.5),
        ("Darker", 0.74, 9.0),
    };

    private const double Bevel = 20;      // DIP, how far from the edge the light still bends
    private const double Bend = 34;       // DIP, how far the edge looks sideways
    private const int BlurRadius = 20;    // pixels
    private const int Base = 0x16;        // the dark tint, a little above black so it shows on black

    private sealed record Pane(Int32Rect Bounds, int[] Plain, int[] Soft, int[] Middle);

    private static readonly DispatcherTimer Check = new() { Interval = TimeSpan.FromSeconds(10) };
    private static List<Pane> _panes = new();
    private static string _signature = "";
    private static int[] _buffer = Array.Empty<int>();
    private static (string Name, double Tint, double Contrast) _level = Levels[1];

    // The theme is chosen. IsActive is false when there is no picture to bend.
    public static bool IsChosen { get; private set; }
    public static bool IsActive => IsChosen && _panes.Count > 0;

    // The wallpaper's strongest colour, for bars and graphs.
    private static readonly Color DefaultAccent = Color.FromRgb(0x8F, 0xD3, 0xFF);
    public static Color Accent { get; private set; } = DefaultAccent;

    public static event Action? Changed;

    static LiquidGlass()
    {
        Check.Tick += (_, _) => Refresh();
    }

    public static void Choose(bool chosen, string? level)
    {
        IsChosen = chosen;
        _level = Levels.FirstOrDefault(l => l.Name == level, Levels[1]);
        _signature = "";
        if (chosen)
        {
            Check.Start();
            Refresh();
        }
        else
        {
            Check.Stop();
            _panes = new();
            Changed?.Invoke();
        }
    }

    // Looks whether the wallpaper, the monitors or the way it is shown changed.
    public static void Refresh()
    {
        if (!IsChosen)
            return;
        var monitors = Wallpaper.IsAnimated() ? new() : Wallpaper.Monitors();
        // A wallpaper stretched over several monitors or repeated as tiles is left to Windows' blur.
        monitors.RemoveAll(m => m.Fit is Wallpaper.Fit.Span or Wallpaper.Fit.Tile);
        var signature = string.Join("|", monitors.Select(m =>
            $"{m}{(m.File == null ? "" : System.IO.File.GetLastWriteTimeUtc(m.File).Ticks)}")) + _level.Name;
        if (signature == _signature)
            return;
        _signature = signature;

        _panes = monitors.Select(Prepare).ToList();
        Accent = _panes.Count > 0 ? WallpaperColor.Strongest(_panes[0].Plain) ?? DefaultAccent : DefaultAccent;
        Changed?.Invoke();

        // Blurring leaves some 100 MB of used-up buffers behind, and this app then sits idle for
        // hours without a reason to clean up. Wallpapers rarely change, so do it here.
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
            System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect();
    }

    private static Pane Prepare(Wallpaper.Monitor monitor)
    {
        int w = monitor.Bounds.Width, h = monitor.Bounds.Height;
        var plain = Wallpaper.Paint(monitor);
        var soft = Blur.Apply(plain, w, h, 1, 2);
        var middle = Blur.Apply(plain, w, h, 4, BlurRadius / 4);
        var brightest = 1.05 / _level.Contrast - 0.05;
        Parallel.For(0, h, y =>
        {
            for (var i = y * w; i < (y + 1) * w; i++)
                middle[i] = Shade(middle[i], _level.Tint, brightest);
        });
        return new Pane(monitor.Bounds, plain, soft, middle);
    }

    // window: physical pixels on the desktop. scale: pixels per DIP. radius: DIP.
    public static BitmapSource? Render(Int32Rect window, double scale, double radius)
    {
        if (window.Width <= 0 || window.Height <= 0 || _panes.Count == 0)
            return null;
        var pane = _panes.MaxBy(p => Overlap(p.Bounds, window))!;
        int w = window.Width, h = window.Height;
        int left = window.X - pane.Bounds.X, top = window.Y - pane.Bounds.Y;
        int pw = pane.Bounds.Width, ph = pane.Bounds.Height;
        // Only the UI thread draws panes, and the bitmap copies the pixels: one buffer does for all.
        if (_buffer.Length < w * h)
            _buffer = new int[w * h];
        var pixels = _buffer;
        var r = Math.Min(radius * scale, Math.Min(w, h) / 2.0);
        var bevel = Math.Min(Bevel * scale, Math.Min(w, h) / 2.0);
        var bend = Bend * scale * bevel / (Bevel * scale);
        var band = (int)Math.Ceiling(Math.Max(bevel, r)) + 1;

        Parallel.For(0, h, y =>
        {
            var sy = Math.Clamp(top + y, 0, ph - 1);
            var row = y * w;
            var wholeRow = y < band || y >= h - band;
            for (var x = 0; x < w; x++)
            {
                if (!wholeRow && x == band && w > 2 * band)
                {
                    // The middle of the pane: straight from the ready-made picture.
                    for (; x < w - band; x++)
                        pixels[row + x] = pane.Middle[sy * pw + Math.Clamp(left + x, 0, pw - 1)];
                }
                pixels[row + x] = Edge(pane, x, y, w, h, left, top, r, bevel, bend, scale);
            }
        });

        var image = BitmapSource.Create(w, h, 96 * scale, 96 * scale, PixelFormats.Bgr32, null, pixels, w * 4);
        image.Freeze();
        return image;
    }

    private static int Edge(Pane pane, int x, int y, int w, int h, int left, int top,
        double r, double bevel, double bend, double scale)
    {
        int pw = pane.Bounds.Width, ph = pane.Bounds.Height;
        // Signed distance to a rounded rectangle, measured from its centre; positive = inside here.
        double px = x + 0.5 - w / 2.0, py = y + 0.5 - h / 2.0;
        double qx = Math.Abs(px) - (w / 2.0 - r), qy = Math.Abs(py) - (h / 2.0 - r);
        double ox = Math.Max(qx, 0), oy = Math.Max(qy, 0);
        var corner = Math.Sqrt(ox * ox + oy * oy);
        var inside = r - corner - Math.Min(Math.Max(qx, qy), 0);

        var plain = pane.Plain[Math.Clamp(top + y, 0, ph - 1) * pw + Math.Clamp(left + x, 0, pw - 1)];
        if (inside <= -0.5)
            return plain;

        var middle = pane.Middle[Math.Clamp(top + y, 0, ph - 1) * pw + Math.Clamp(left + x, 0, pw - 1)];
        if (inside >= bevel)
            return middle;

        // Which way the surface leans: straight out from the nearest edge.
        double nx, ny;
        if (corner > 0) { nx = ox / corner; ny = oy / corner; }
        else if (qx > qy) { nx = 1; ny = 0; }
        else { nx = 0; ny = 1; }
        nx *= Math.Sign(px);
        ny *= Math.Sign(py);

        // A quarter-circle bevel: flat where it meets the middle, steep at the rim.
        var t = 1 - Math.Max(inside, 0) / bevel;
        var lean = 1 - Math.Sqrt(Math.Max(0, 1 - t * t));
        var shift = bend * lean;
        double cx = left + x, cy = top + y;
        // Red bends less than blue, which gives the thin rainbow at the edge of thick glass.
        double red = Sample(pane.Soft, pw, ph, cx - nx * shift * 0.90, cy - ny * shift * 0.90, 16);
        double green = Sample(pane.Soft, pw, ph, cx - nx * shift, cy - ny * shift, 8);
        double blue = Sample(pane.Soft, pw, ph, cx - nx * shift * 1.10, cy - ny * shift * 1.10, 0);

        // The bevel is clearer than the middle.
        var clear = t * t * 0.75;
        red = Mix((middle >> 16) & 255, red, clear);
        green = Mix((middle >> 8) & 255, green, clear);
        blue = Mix(middle & 255, blue, clear);

        // Light from the top left; it leaves again at the bottom right.
        var facing = (-nx - ny) * 0.7071;
        var shine = Math.Pow(Math.Abs(facing), 3) * (facing > 0 ? 1 : 0.65);
        var line = Math.Clamp(1.4 - Math.Abs(inside - 1.3 * scale) / (0.6 * scale), 0, 1);
        var light = line * (0.09 + 0.75 * shine) + t * t * t * (0.02 + 0.12 * shine);

        // A thin dark outline first, so the pane also stands out on a light wallpaper.
        var dark = 1 - 0.45 * Math.Clamp(1.5 - inside / (0.8 * scale), 0, 1);
        red *= dark;
        green *= dark;
        blue *= dark;
        red = Mix(red, 255, light);
        green = Mix(green, 255, light);
        blue = Mix(blue, 255, light);

        // Half-covered pixels on the outline.
        var cover = Math.Clamp(inside + 0.5, 0, 1);
        return Pack(Mix((plain >> 16) & 255, red, cover), Mix((plain >> 8) & 255, green, cover),
            Mix(plain & 255, blue, cover));
    }

    // Stronger colours, then the dark tint, then darker still where white text would get lost.
    private static int Shade(int pixel, double tint, double brightest)
    {
        const double saturation = 1.7;
        double r = (pixel >> 16) & 255, g = (pixel >> 8) & 255, b = pixel & 255;
        var grey = 0.299 * r + 0.587 * g + 0.114 * b;
        r = Mix(Math.Clamp(grey + (r - grey) * saturation, 0, 255), Base, tint);
        g = Mix(Math.Clamp(grey + (g - grey) * saturation, 0, 255), Base, tint);
        b = Mix(Math.Clamp(grey + (b - grey) * saturation, 0, 255), Base + 3, tint);

        // Screens square-ish the values (gamma 2.2), so scale by the matching root.
        var light = 0.2126 * Math.Pow(r / 255, 2.2) + 0.7152 * Math.Pow(g / 255, 2.2) + 0.0722 * Math.Pow(b / 255, 2.2);
        if (light > brightest)
        {
            var scale = Math.Pow(brightest / light, 1 / 2.2);
            r *= scale;
            g *= scale;
            b *= scale;
        }
        return Pack(r, g, b);
    }

    private static double Sample(int[] image, int w, int h, double x, double y, int shift)
    {
        x = Math.Clamp(x, 0, w - 1.001);
        y = Math.Clamp(y, 0, h - 1.001);
        int x0 = (int)x, y0 = (int)y;
        double fx = x - x0, fy = y - y0;
        var i = y0 * w + x0;
        double At(int index) => (image[index] >> shift) & 255;
        return Mix(Mix(At(i), At(i + 1), fx), Mix(At(i + w), At(i + w + 1), fx), fy);
    }

    private static double Mix(double a, double b, double t) => a + (b - a) * t;

    private static int Pack(double r, double g, double b) =>
        unchecked((int)0xFF000000) | (Byte(r) << 16) | (Byte(g) << 8) | Byte(b);

    private static int Byte(double value) => (int)Math.Clamp(value + 0.5, 0, 255);

    private static long Overlap(Int32Rect a, Int32Rect b)
    {
        long w = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
        long h = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
        return w > 0 && h > 0 ? w * h : 0;
    }
}

using System.Windows.Media;

namespace DeskFences.Glass;

// Picks one colour from a wallpaper for bars and graphs, the way Material You does: a colour counts
// for how much of the picture it covers and how strong it is, and greys don't count at all.
public static class WallpaperColor
{
    private const int Buckets = 24;   // 15 degrees of hue each

    public static Color? Strongest(int[] pixels)
    {
        var weight = new double[Buckets];
        var hues = new double[Buckets];
        var seen = 0;
        for (var i = 0; i < pixels.Length; i += 37, seen++)
        {
            var (hue, saturation, value) = ToHsv(pixels[i]);
            var strength = saturation * value;
            if (strength < 0.18)
                continue;
            var bucket = Math.Min((int)(hue / 360 * Buckets), Buckets - 1);
            weight[bucket] += strength;
            hues[bucket] += hue * strength;
        }

        // Red, orange and yellow bars read as a warning: only when the picture is mostly that.
        var best = Enumerable.Range(0, Buckets).MaxBy(b => weight[b] * (b < 5 || b == Buckets - 1 ? 0.4 : 1));
        if (weight[best] < seen * 0.004)
            return null;
        return FromHsv(hues[best] / weight[best], 0.62, 1.0);   // bright enough on dark glass
    }

    private static (double Hue, double Saturation, double Value) ToHsv(int pixel)
    {
        double r = ((pixel >> 16) & 255) / 255.0, g = ((pixel >> 8) & 255) / 255.0, b = (pixel & 255) / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), range = max - Math.Min(r, Math.Min(g, b));
        if (range == 0)
            return (0, 0, max);
        var hue = max == r ? (g - b) / range : max == g ? 2 + (b - r) / range : 4 + (r - g) / range;
        return ((hue * 60 + 360) % 360, range / max, max);
    }

    private static Color FromHsv(double hue, double saturation, double value)
    {
        byte Channel(double n)
        {
            var k = (n + hue / 60) % 6;
            return (byte)Math.Round(255 * (value - value * saturation * Math.Max(0, Math.Min(Math.Min(k, 4 - k), 1))));
        }
        return Color.FromRgb(Channel(5), Channel(3), Channel(1));
    }
}

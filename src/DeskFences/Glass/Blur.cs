namespace DeskFences.Glass;

// A soft blur: three box blurs, which together look like a Gaussian one. A big blur works on a
// smaller copy, since the detail is gone anyway.
public static class Blur
{
    // shrink: work on 1/shrink of the size. radius: pixels in that smaller copy.
    public static int[] Apply(int[] source, int width, int height, int shrink, int radius)
    {
        int w = (width + shrink - 1) / shrink, h = (height + shrink - 1) / shrink;
        var channels = new float[3][];
        Parallel.For(0, 3, c =>
        {
            var plane = Shrink(source, width, height, shrink, w, h, 16 - 8 * c);
            var spare = new float[plane.Length];
            for (var pass = 0; pass < 3; pass++)
            {
                Box(plane, spare, w, h, radius);      // rows, written out turned on its side
                Box(spare, plane, h, w, radius);      // columns, turned back
            }
            channels[c] = plane;
        });

        var result = new int[width * height];
        Parallel.For(0, height, y =>
        {
            var sy = Math.Clamp((y + 0.5f) / shrink - 0.5f, 0, h - 1);
            var y0 = (int)sy;
            var y1 = Math.Min(y0 + 1, h - 1);
            var fy = sy - y0;
            for (var x = 0; x < width; x++)
            {
                var sx = Math.Clamp((x + 0.5f) / shrink - 0.5f, 0, w - 1);
                var x0 = (int)sx;
                var x1 = Math.Min(x0 + 1, w - 1);
                var fx = sx - x0;
                var pixel = unchecked((int)0xFF000000);
                for (var c = 0; c < 3; c++)
                {
                    var p = channels[c];
                    var upper = p[y0 * w + x0] + (p[y0 * w + x1] - p[y0 * w + x0]) * fx;
                    var lower = p[y1 * w + x0] + (p[y1 * w + x1] - p[y1 * w + x0]) * fx;
                    pixel |= (int)(upper + (lower - upper) * fy + 0.5f) << (16 - 8 * c);
                }
                result[y * width + x] = pixel;
            }
        });
        return result;
    }

    private static float[] Shrink(int[] source, int width, int height, int shrink, int w, int h, int shift)
    {
        var plane = new float[w * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                float sum = 0;
                var count = 0;
                for (var yy = y * shrink; yy < Math.Min((y + 1) * shrink, height); yy++)
                {
                    for (var xx = x * shrink; xx < Math.Min((x + 1) * shrink, width); xx++, count++)
                        sum += (source[yy * width + xx] >> shift) & 255;
                }
                plane[y * w + x] = sum / count;
            }
        }
        return plane;
    }

    private static void Box(float[] from, float[] to, int w, int h, int radius)
    {
        var size = 2 * radius + 1;
        for (var y = 0; y < h; y++)
        {
            var row = y * w;
            float sum = 0;
            for (var i = -radius; i <= radius; i++)
                sum += from[row + Math.Clamp(i, 0, w - 1)];
            for (var x = 0; x < w; x++)
            {
                to[x * h + y] = sum / size;
                sum += from[row + Math.Min(x + radius + 1, w - 1)] - from[row + Math.Max(x - radius, 0)];
            }
        }
    }
}

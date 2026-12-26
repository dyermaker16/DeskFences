using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskFences.Native;

namespace DeskFences.Services;

// Image: as Windows gives it. Cropped: without its empty border.
// FillsSquare: a picture that covers its square (a game cover), not a loose shape.
public sealed record IconArt(ImageSource Image, ImageSource Cropped, bool FillsSquare);

// Gets the Windows icon for a file, folder or shortcut. Call on the UI thread.
public static class IconService
{
    private const int Size = 128;        // kept size: sharp up to 200 % scaling
    private const int SmallIcon = 60;    // in the 256 px list, an icon this small has no big version

    private static readonly Dictionary<string, IconArt?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static IconArt? GetIcon(string path)
    {
        if (Cache.TryGetValue(path, out var cached))
            return cached;

        var icon = LoadIcon(path);
        Cache[path] = icon;
        return icon;
    }

    // Next time, ask Windows again (the file came back or was replaced).
    public static void Forget(string path) => Cache.Remove(path);

    private static IconArt? LoadIcon(string path)
    {
        var info = new Win32.SHFILEINFO();
        if (Win32.SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf(info), Win32.SHGFI_SYSICONINDEX) == IntPtr.Zero)
            return null;

        // Icons without a 256 px version come back tiny in the corner of the big one: use 48 px then.
        var image = FromList(Win32.SHIL_JUMBO, info.iIcon);
        var content = image == null ? Int32Rect.Empty : Content(image, out _);
        if (image == null || content.X + content.Width <= SmallIcon && content.Y + content.Height <= SmallIcon)
        {
            image = FromList(Win32.SHIL_EXTRALARGE, info.iIcon);
            if (image == null)
                return null;
        }
        else
        {
            image = Shrink(image, Size);
        }

        content = Content(image, out var covered);
        if (content.IsEmpty)
            return new IconArt(image, image, false);
        var cropped = new CroppedBitmap(image, content);
        cropped.Freeze();
        var square = Math.Abs(content.Width - content.Height) <= image.PixelWidth * 0.06;
        return new IconArt(image, cropped, square && covered > 0.93);
    }

    private static BitmapSource? FromList(int list, int index)
    {
        var iid = Win32.IID_IImageList;
        if (Win32.SHGetImageList(list, ref iid, out var imageList) != 0)
            return null;
        var hIcon = Win32.ImageList_GetIcon(imageList, index, Win32.ILD_TRANSPARENT);
        if (hIcon == IntPtr.Zero)
            return null;
        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            Win32.DestroyIcon(hIcon);
        }
    }

    // The part that isn't empty, and how much of that part is solid.
    private static Int32Rect Content(BitmapSource image, out double covered)
    {
        int w = image.PixelWidth, h = image.PixelHeight;
        var pixels = new uint[w * h];
        new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, w * 4, 0);
        int left = w, top = h, right = -1, bottom = -1, solid = 0;
        for (var i = 0; i < pixels.Length; i++)
        {
            var alpha = pixels[i] >> 24;
            if (alpha < 24)
                continue;
            int x = i % w, y = i / w;
            left = Math.Min(left, x);
            right = Math.Max(right, x);
            top = Math.Min(top, y);
            bottom = y;
            if (alpha > 200)
                solid++;
        }
        covered = 0;
        if (right < 0)
            return Int32Rect.Empty;
        var content = new Int32Rect(left, top, right - left + 1, bottom - top + 1);
        covered = (double)solid / (content.Width * content.Height);
        return content;
    }

    private static BitmapSource Shrink(BitmapSource image, int size)
    {
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
            dc.DrawImage(image, new Rect(0, 0, size, size));
        var target = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();
        return target;
    }
}

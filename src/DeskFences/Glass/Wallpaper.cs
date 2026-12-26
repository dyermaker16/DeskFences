using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskFences.Native;
using DeskFences.Services;

namespace DeskFences.Glass;

// Reads what Windows shows behind the fences: each monitor's wallpaper, scaled and placed the way
// Windows does it. The Liquid theme bends this picture; it never captures the screen.
public static class Wallpaper
{
    public sealed record Monitor(string? File, Int32Rect Bounds, Fit Fit, Color Background);

    public enum Fit { Center, Tile, Stretch, Fit, Fill, Span }

    public static List<Monitor> Monitors()
    {
        var monitors = new List<Monitor>();
        try
        {
            var wallpaper = (IDesktopWallpaper)new DesktopWallpaperClass();
            wallpaper.GetPosition(out var fit);
            wallpaper.GetBackgroundColor(out var rgb);
            var background = Color.FromRgb((byte)rgb, (byte)(rgb >> 8), (byte)(rgb >> 16));
            wallpaper.GetMonitorDevicePathCount(out var count);
            for (uint i = 0; i < count; i++)
            {
                wallpaper.GetMonitorDevicePathAt(i, out var id);
                // Fails for a monitor that was unplugged but is still remembered.
                if (wallpaper.GetMonitorRECT(id, out var r) != 0 || r.Right <= r.Left || r.Bottom <= r.Top)
                    continue;
                wallpaper.GetWallpaper(id, out var file);
                monitors.Add(new Monitor(TestMode.WallpaperFile ?? (File.Exists(file) ? file : null),
                    new Int32Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), fit, background));
            }
        }
        catch (COMException ex)
        {
            CrashLog.Write(ex, "could not read the wallpaper");
        }
        return monitors;
    }

    // An animated wallpaper app (Lively, Wallpaper Engine) puts its own window behind the desktop
    // icons. Its picture can't be read from a file, so the glass falls back to Windows' own blur.
    public static bool IsAnimated()
    {
        var found = false;
        void Look(IntPtr parent)
        {
            if (parent == IntPtr.Zero)   // would mean every window there is
                return;
            for (var child = Win32.FindWindowEx(parent, IntPtr.Zero, null, null); child != IntPtr.Zero;
                 child = Win32.FindWindowEx(parent, child, null, null))
            {
                var name = Win32.ClassName(child);
                if (name == "WorkerW")
                    Look(child);
                else if (name != "SHELLDLL_DefView" && Win32.IsWindowVisible(child)
                         && Win32.GetWindowRect(child, out var r) && r.Right - r.Left > 400 && r.Bottom - r.Top > 300)
                    found = true;
            }
        }

        Look(Win32.FindWindow("Progman", null));
        for (var worker = Win32.FindWindowEx(IntPtr.Zero, IntPtr.Zero, "WorkerW", null); worker != IntPtr.Zero;
             worker = Win32.FindWindowEx(IntPtr.Zero, worker, "WorkerW", null))
            Look(worker);
        return found;
    }

    // The monitor's wallpaper at the monitor's own size, one BGRA int per pixel.
    public static int[] Paint(Monitor monitor)
    {
        int width = monitor.Bounds.Width, height = monitor.Bounds.Height;
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(monitor.Background), null, new Rect(0, 0, width, height));
            if (monitor.File != null && Load(monitor.File) is { } image)
                dc.DrawImage(image, Place(monitor.Fit, image.PixelWidth, image.PixelHeight, width, height));
        }
        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        var pixels = new int[width * height];
        target.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }

    private static Rect Place(Fit fit, double w, double h, double width, double height)
    {
        var scale = fit switch
        {
            Fit.Fit => Math.Min(width / w, height / h),
            Fit.Fill => Math.Max(width / w, height / h),
            _ => 1.0,
        };
        return fit == Fit.Stretch
            ? new Rect(0, 0, width, height)
            : new Rect((width - w * scale) / 2, (height - h * scale) / 2, w * scale, h * scale);
    }

    private static BitmapSource? Load(string file)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;   // don't keep the file locked
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.UriSource = new Uri(file);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException
                                       or FileFormatException or COMException or ArgumentException)
        {
            CrashLog.Write(ex, "could not open the wallpaper");
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [ComImport, Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")]
    private class DesktopWallpaperClass { }

    // Only the calls used here have real signatures; the others just hold their place in the table.
    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper();
        [PreserveSig] int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId,
            [MarshalAs(UnmanagedType.LPWStr)] out string file);
        void GetMonitorDevicePathAt(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string monitorId);
        void GetMonitorDevicePathCount(out uint count);
        [PreserveSig] int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out RECT rect);
        void SetBackgroundColor(uint color);
        void GetBackgroundColor(out uint color);
        void SetPosition(Fit fit);
        void GetPosition(out Fit fit);
    }
}

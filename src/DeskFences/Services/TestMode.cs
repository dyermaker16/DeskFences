namespace DeskFences.Services;

// Debug builds can run next to the real app on a made-up desktop, so tests never touch the user's
// layout: set DESKFENCES_TEST_DATA (settings folder) and DESKFENCES_TEST_DESKTOP (desktop folder).
// DESKFENCES_TEST_WALLPAPER (picture) makes the Liquid theme bend that picture instead of the real one.
public static class TestMode
{
#if DEBUG
    public static readonly string? DataFolder = Environment.GetEnvironmentVariable("DESKFENCES_TEST_DATA");
    public static readonly string? DesktopFolder = Environment.GetEnvironmentVariable("DESKFENCES_TEST_DESKTOP");
    public static string? WallpaperFile => Environment.GetEnvironmentVariable("DESKFENCES_TEST_WALLPAPER");
#else
    public static readonly string? DataFolder = null;
    public static readonly string? DesktopFolder = null;
    public static string? WallpaperFile => null;
#endif

    // Lets the test copy run beside the real one.
    public static string InstanceSuffix => DataFolder == null ? "" : ".Test";
}

namespace DeskFences.Services;

// Debug builds can run next to the real app on a made-up desktop, so tests never touch the user's
// layout: set DESKFENCES_TEST_DATA (settings folder) and DESKFENCES_TEST_DESKTOP (desktop folder).
public static class TestMode
{
#if DEBUG
    public static readonly string? DataFolder = Environment.GetEnvironmentVariable("DESKFENCES_TEST_DATA");
    public static readonly string? DesktopFolder = Environment.GetEnvironmentVariable("DESKFENCES_TEST_DESKTOP");
#else
    public static readonly string? DataFolder = null;
    public static readonly string? DesktopFolder = null;
#endif

    // Lets the test copy run beside the real one.
    public static string InstanceSuffix => DataFolder == null ? "" : ".Test";
}

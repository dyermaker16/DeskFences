using System.IO;

namespace DeskFences.Services;

// Appends errors to %AppData%\DeskFences\crash.log. Safe from any thread; never throws.
public static class CrashLog
{
    private static readonly object Gate = new();

    public static void Write(object error, string context = "")
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(SettingsStore.Folder);
                var heading = context.Length > 0 ? $"{context}: " : "";
                File.AppendAllText(Path.Combine(SettingsStore.Folder, "crash.log"),
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {heading}{error}{Environment.NewLine}{Environment.NewLine}");
            }
        }
        catch (Exception)
        {
            // Nowhere left to report it.
        }
    }
}

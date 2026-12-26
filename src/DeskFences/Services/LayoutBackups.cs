using System.Globalization;
using System.IO;
using System.Text.Json;
using DeskFences.Models;

namespace DeskFences.Services;

// Copies of fences.json in %AppData%\DeskFences\backups: one per day, plus one before anything that
// changes a lot at once. The newest ten of each reason are kept, so a busy day of new icons can't
// push out last week's layout. A backup that fails is logged and never stops the app.
public static class LayoutBackups
{
    public const string Daily = "daily";
    public const string BeforeNewIcons = "newicons";
    public const string BeforeDelete = "delete";
    public const string BeforeRestore = "restore";
    public const string BeforeAutoGrid = "autogrid";

    private const int KeepPerReason = 10;
    private const string Stamp = "yyyyMMdd-HHmmss";
    private static readonly string Folder = Path.Combine(SettingsStore.Folder, "backups");

    private static DateTime _lastDaily;

    // Call before fences.json is overwritten: keeps the layout as it was when the day started.
    public static void KeepDaily(string file)
    {
        if (_lastDaily == DateTime.Today)
            return;
        _lastDaily = DateTime.Today;

        var today = DateTime.Today.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        if (!Files(Daily).Any(f => Path.GetFileName(f).StartsWith($"fences-{today}", StringComparison.Ordinal)))
            Keep(file, Daily);
    }

    public static void Keep(string file, string reason)
    {
        try
        {
            if (!File.Exists(file))
                return;
            Directory.CreateDirectory(Folder);
            var stamp = DateTime.Now.ToString(Stamp, CultureInfo.InvariantCulture);
            File.Copy(file, Path.Combine(Folder, $"fences-{stamp}-{reason}.json"), overwrite: true);
            foreach (var old in Files(reason).Skip(KeepPerReason))
                File.Delete(old);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CrashLog.Write(ex, "could not back up the layout");
        }
    }

    // Every backup that can still be read, newest first.
    public static List<LayoutBackup> List()
    {
        var backups = new List<LayoutBackup>();
        foreach (var file in Files("*"))
        {
            var parts = Path.GetFileNameWithoutExtension(file).Split('-');   // fences, date, time, reason
            if (parts.Length != 4 || !DateTime.TryParseExact($"{parts[1]}-{parts[2]}", Stamp,
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var taken))
                continue;
            try
            {
                if (JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file)) is { } settings)
                    backups.Add(new LayoutBackup(taken, parts[3], settings));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // Not usable: leave it out of the list.
            }
        }
        return backups;
    }

    // The names start with the time, so the newest sorts last.
    private static IEnumerable<string> Files(string reason) => Directory.Exists(Folder)
        ? Directory.GetFiles(Folder, $"fences-*-{reason}.json").OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
        : Array.Empty<string>();
}

public sealed record LayoutBackup(DateTime Taken, string Reason, AppSettings Settings)
{
    // The line in the tray menu, e.g. "26 Dec 14:05, before deleting a fence (3 fences, 56 icons)".
    public string Describe()
    {
        var why = Reason switch
        {
            LayoutBackups.Daily => "start of the day",
            LayoutBackups.BeforeNewIcons => "before new icons",
            LayoutBackups.BeforeDelete => "before deleting a fence",
            LayoutBackups.BeforeRestore => "before a restore",
            LayoutBackups.BeforeAutoGrid => "before auto grid",
            _ => Reason,
        };
        var fences = Settings.Fences.Where(f => f.Kind == FenceKinds.Icons && !f.IsInbox).ToList();
        return $"{Taken.ToString("d MMM HH:mm", CultureInfo.InvariantCulture)}, {why}"
               + $" ({fences.Count} fences, {fences.Sum(f => f.Items.Count)} icons)";
    }
}

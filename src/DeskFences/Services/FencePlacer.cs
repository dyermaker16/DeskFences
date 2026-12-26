using System.IO;
using System.Text.RegularExpressions;

namespace DeskFences.Services;

// Guesses which fence a new desktop icon belongs to by looking at what the user already put in the
// fences. No answer is better than a wrong one: those icons go to the "New" fence instead.
public static class FencePlacer
{
    // target: what the item opens (ShortcutResolver.Resolve).
    public sealed record Placed(string Path, string? Target, Guid Fence);

    private const int MinimumVotes = 2;
    private const double Agreement = 0.75;

    // Emulators live in all sorts of folders, so their names say more than where they are.
    private static readonly Regex Emulator = new(
        @"^(ares|azahar|cemu|citra|citron|desmume|dolphin|duckstation|eden|flycast|lime3ds|mame|melonds|mgba|pcsx2|ppsspp|project64|retroarch|rpcs3|ryujinx|shadps4|snes9x|suyu|vita3k|xemu|xenia|yuzu)(?![a-z])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Everything gets installed in these, so sharing one says nothing about two programs.
    private static readonly HashSet<string> CatchAllFolders = BuildCatchAll();

    public static Guid? Guess(string path, string? target, IReadOnlyCollection<Placed> placed)
    {
        if (IsEmulator(path) && Vote(placed.Where(p => IsEmulator(p.Path))) is { } emulators)
            return emulators;

        // steam://, com.epicgames.launcher:// and so on.
        if (Scheme(target) is { } scheme)
            return Vote(placed.Where(p => Scheme(p.Target) == scheme));

        // The closest folder this item shares with others decides, whether they agree or not.
        foreach (var folder in Folders(target))
        {
            var neighbours = placed.Where(p => !IsEmulator(p.Path)
                && Folders(p.Target).Contains(folder, StringComparer.OrdinalIgnoreCase)).ToList();
            if (neighbours.Count >= MinimumVotes)
                return Vote(neighbours);
        }
        return null;
    }

    private static Guid? Vote(IEnumerable<Placed> items)
    {
        var votes = items.ToList();
        if (votes.Count < MinimumVotes)
            return null;
        var top = votes.GroupBy(v => v.Fence).MaxBy(g => g.Count())!;
        return (double)top.Count() / votes.Count >= Agreement ? top.Key : null;
    }

    private static bool IsEmulator(string path) => Emulator.IsMatch(Path.GetFileName(path));

    // Two letters or more, so "C:" isn't one.
    private static string? Scheme(string? target)
    {
        var colon = target?.IndexOf(':') ?? -1;
        return colon >= 2 ? target![..colon].ToLowerInvariant() : null;
    }

    // The folders around a program, closest first, up to a catch-all folder or the drive.
    private static IEnumerable<string> Folders(string? target)
    {
        if (string.IsNullOrEmpty(target) || Scheme(target) != null)
            yield break;
        for (var dir = Path.GetDirectoryName(target); dir != null; dir = Path.GetDirectoryName(dir))
        {
            if (Path.GetDirectoryName(dir) == null || CatchAllFolders.Contains(dir))
                yield break;
            yield return dir;
        }
    }

    private static HashSet<string> BuildCatchAll()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var folders = new List<string>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            local,
            Path.Combine(local, "Programs"),
            profile,
            Path.Combine(profile, "Downloads"),
        };
        folders.AddRange(DesktopWatcher.Folders);
        return new HashSet<string>(folders, StringComparer.OrdinalIgnoreCase);
    }
}

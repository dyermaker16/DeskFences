using System.IO;

namespace DeskFences.Services;

public static class ShortcutResolver
{
    // What an item really opens: a program or folder, a link like steam://rungameid/400,
    // or null when that can't be told.
    public static string? Resolve(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".lnk" => GetTarget(path),
        ".url" => GetUrl(path),
        _ => path,
    };

    // A .url file is a small ini file with a URL= line.
    private static string? GetUrl(string urlPath)
    {
        try
        {
            var line = File.ReadLines(urlPath).FirstOrDefault(l => l.StartsWith("URL=", StringComparison.OrdinalIgnoreCase));
            return string.IsNullOrWhiteSpace(line) ? null : line[4..].Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Returns the target of a .lnk shortcut, or null if it has none (some store apps have no target).
    public static string? GetTarget(string lnkPath)
    {
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null)
                return null;

            dynamic shell = Activator.CreateInstance(type)!;
            dynamic link = shell.CreateShortcut(lnkPath);
            string target = link.TargetPath;
            return string.IsNullOrWhiteSpace(target) ? null : target;
        }
        catch (Exception)
        {
            return null;
        }
    }
}

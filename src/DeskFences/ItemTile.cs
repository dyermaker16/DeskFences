using System.IO;
using System.Text.RegularExpressions;
using DeskFences.Models;
using DeskFences.Services;

namespace DeskFences;

// One item shown in a fence: its name, icon and whether the file still exists.
public partial class ItemTile
{
    public ItemTile(FenceItem item)
    {
        Item = item;
        _path = item.Path;
        IsMissing = !File.Exists(item.Path) && !Directory.Exists(item.Path);
        Name = Directory.Exists(item.Path)
            ? Path.GetFileName(item.Path.TrimEnd('\\'))
            : ShortcutEnding().Replace(Path.GetFileNameWithoutExtension(item.Path), "");
        Icon = IconService.GetIcon(item.Path);
    }

    // Windows names shortcuts "Game - Shortcut" (in Spanish "Game - Acceso directo"). Only hidden
    // here; the file keeps its name.
    [GeneratedRegex(@" - (Shortcut|Acceso directo)( \(\d+\))?$", RegexOptions.IgnoreCase)]
    private static partial Regex ShortcutEnding();

    public FenceItem Item { get; }
    public string Name { get; }
    public bool IsMissing { get; }
    public IconArt? Icon { get; }

    // False when the file appeared, went away or was repointed since this tile was made.
    public bool IsUpToDate =>
        _path == Item.Path && IsMissing == (!File.Exists(_path) && !Directory.Exists(_path));

    private readonly string _path;

    // Screen readers name each tile with this (otherwise they read the class name).
    public override string ToString() => Name;
}

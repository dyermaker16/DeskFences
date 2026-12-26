using System.IO;
using System.Windows.Media;
using DeskFences.Models;
using DeskFences.Services;

namespace DeskFences;

// One item shown in a fence: its name, icon and whether the file still exists.
public class ItemTile
{
    public ItemTile(FenceItem item)
    {
        Item = item;
        _path = item.Path;
        IsMissing = !File.Exists(item.Path) && !Directory.Exists(item.Path);
        Name = Directory.Exists(item.Path)
            ? Path.GetFileName(item.Path.TrimEnd('\\'))
            : Path.GetFileNameWithoutExtension(item.Path);
        Icon = IconService.GetIcon(item.Path);
    }

    public FenceItem Item { get; }
    public string Name { get; }
    public bool IsMissing { get; }
    public ImageSource? Icon { get; }

    // False when the file appeared, went away or was repointed since this tile was made.
    public bool IsUpToDate =>
        _path == Item.Path && IsMissing == (!File.Exists(_path) && !Directory.Exists(_path));

    private readonly string _path;

    // Screen readers name each tile with this (otherwise they read the class name).
    public override string ToString() => Name;
}

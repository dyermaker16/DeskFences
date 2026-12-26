using System.IO;
using System.Windows.Threading;

namespace DeskFences.Services;

// Watches the user's Desktop folder and the one shared by all users, and reports once things are
// quiet for a moment (an installer creates a shortcut and then renames it). The events only mean
// "look again": Windows can repeat or drop them, so App always compares the full list.
public sealed class DesktopWatcher : IDisposable
{
    public static readonly string[] Folders = TestMode.DesktopFolder is { } test
        ? new[] { test }
        : new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
        }.Where(f => f.Length > 0).ToArray();

    // Half-finished downloads and Office lock files.
    private static readonly string[] TemporaryExtensions = { ".tmp", ".crdownload", ".part", ".partial", ".download" };

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly List<FileSystemWatcher> _watchers = new();
    private List<(string From, string To)> _renames = new();

    // The renames since the last time, in order.
    public event Action<IReadOnlyList<(string From, string To)>>? Changed;

    public DesktopWatcher()
    {
        _settle.Tick += (_, _) =>
        {
            _settle.Stop();
            var renames = _renames;
            _renames = new();
            Changed?.Invoke(renames);
        };
    }

    public void Start()
    {
        Stop();
        foreach (var folder in Folders)
        {
            try
            {
                var watcher = new FileSystemWatcher(folder)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName
                };
                watcher.Created += (_, _) => OnUi(LookAgainSoon);
                watcher.Deleted += (_, _) => OnUi(LookAgainSoon);
                watcher.Renamed += (_, e) => OnUi(() =>
                {
                    _renames.Add((e.OldFullPath, e.FullPath));
                    LookAgainSoon();
                });
                watcher.Error += (_, e) => OnUi(() =>
                {
                    // Events were lost or the folder went away: start over and compare everything.
                    CrashLog.Write(e.GetException(), "desktop watcher restarted");
                    Start();
                    LookAgainSoon();
                });
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException)
            {
                CrashLog.Write(ex, "could not watch a desktop folder");
            }
        }
    }

    public void Stop()
    {
        _settle.Stop();
        foreach (var watcher in _watchers)
            watcher.Dispose();
        _watchers.Clear();
    }

    public void LookAgainSoon()
    {
        _settle.Stop();
        _settle.Start();
    }

    public void Dispose() => Stop();

    // Everything Explorer would show, oldest first.
    public static List<string> Items()
    {
        var items = new List<FileSystemInfo>();
        foreach (var folder in Folders)
        {
            try
            {
                items.AddRange(new DirectoryInfo(folder).EnumerateFileSystemInfos().Where(IsShown));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Not reachable right now; the next look gets it.
            }
        }
        return items.OrderBy(i => i.CreationTimeUtc).Select(i => i.FullName).ToList();
    }

    public static bool IsDesktopItem(string path) =>
        Folders.Contains(Path.GetDirectoryName(path) ?? "", StringComparer.OrdinalIgnoreCase);

    // Deleted from the desktop, as opposed to the whole folder being unreachable.
    public static bool IsGone(string path) =>
        IsDesktopItem(path) && Directory.Exists(Path.GetDirectoryName(path)) && !File.Exists(path) && !Directory.Exists(path);

    private static bool IsShown(FileSystemInfo item) =>
        (item.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0
        && !item.Name.StartsWith("~$", StringComparison.Ordinal)
        && !TemporaryExtensions.Contains(item.Extension, StringComparer.OrdinalIgnoreCase);

    private void OnUi(Action action) => _dispatcher.BeginInvoke(action);
}

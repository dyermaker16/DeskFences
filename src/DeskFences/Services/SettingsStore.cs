using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using DeskFences.Models;

namespace DeskFences.Services;

// Loads and saves %AppData%\DeskFences\fences.json. Call from the UI thread.
public sealed class SettingsStore
{
    public static readonly string Folder = TestMode.DataFolder ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeskFences");
    private static readonly string FilePath = Path.Combine(Folder, "fences.json");
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    // OneDrive or an antivirus can hold the file for a moment: try a few times before giving up.
    private const int Attempts = 5;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(100);

    private readonly DispatcherTimer _saveTimer;

    // True when the file exists but couldn't be read. Saving then would replace the real layout
    // with an empty one, so nothing is written until the app is restarted.
    private bool _readOnly;

    public SettingsStore()
    {
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _saveTimer.Tick += (_, _) => SaveNow();
    }

    public AppSettings Settings { get; private set; } = new();

    public void Load()
    {
        if (!File.Exists(FilePath))
            return;

        string json;
        try
        {
            json = Retry(() => File.ReadAllText(FilePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _readOnly = true;
            CrashLog.Write(ex, "could not read fences.json, not saving this session");
            return;
        }

        try
        {
            Settings = JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
        }
        catch (JsonException)
        {
            // Never silently throw away a layout: keep the broken file next to the new one.
            var backup = Path.Combine(Folder, $"fences.json.broken-{DateTime.Now:yyyyMMdd-HHmmss}");
            try
            {
                Retry(() => File.Move(FilePath, backup));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _readOnly = true;   // couldn't keep a copy, so don't overwrite it either
                CrashLog.Write(ex, "could not back up a broken fences.json, not saving this session");
            }
            Settings = new AppSettings();
        }
    }

    // Saves a moment later, so dragging a fence doesn't write on every pixel.
    public void RequestSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void SaveNow()
    {
        _saveTimer.Stop();
        if (_readOnly)
            return;

        try
        {
            Directory.CreateDirectory(Folder);
            var json = JsonSerializer.Serialize(Settings, Options);

            // Write to a temp file first, so a crash mid-write can't corrupt fences.json.
            var tmp = FilePath + ".tmp";
            Retry(() => File.WriteAllText(tmp, json));
            LayoutBackups.KeepDaily(FilePath);
            Retry(() => File.Move(tmp, FilePath, overwrite: true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next change saves again; never crash the app over it.
            CrashLog.Write(ex, "could not save fences.json");
        }
    }

    // Keeps a copy of the current layout before something changes a lot of it.
    public void Backup(string reason)
    {
        SaveNow();
        if (!_readOnly)
            LayoutBackups.Keep(FilePath, reason);
    }

    private static void Retry(Action action) => Retry(() => { action(); return true; });

    private static T Retry<T>(Func<T> action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return action();
            }
            catch (Exception ex) when (attempt < Attempts && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(RetryDelay);
            }
        }
    }
}

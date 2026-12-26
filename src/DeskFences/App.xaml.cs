using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using DeskFences.Glass;
using DeskFences.Layout;
using DeskFences.Models;
using DeskFences.Services;

namespace DeskFences;

public partial class App : Application
{
    // Kept as a field so the mutex lives as long as the app does.
    private Mutex? _mutex;

    // Only the instance that owns the mutex creates these. A second launch must never save over the file.
    private SettingsStore? _store;
    private TrayIcon? _tray;
    private DesktopDoubleClick? _desktopClick;
    private DesktopWatcher? _desktop;
    private ResourceDictionary? _theme;

    // Files in Themes/. The first one is the default.
    public static readonly string[] ThemeNames = { "Clean", "Glass", "Liquid", "Terminal" };
    private readonly List<FenceWindow> _fences = new();
    private readonly SystemMonitor _monitor = new();   // shared by all widgets; idle without them
    private bool _fencesVisible = true;

    protected override void OnStartup(StartupEventArgs e)
    {
        _mutex = new Mutex(true, "DeskFences.SingleInstance" + TestMode.InstanceSuffix, out var isNew);
        if (!isNew)
        {
            // Already running: ask that copy to show its fences, then quit.
            try
            {
                using var show = EventWaitHandle.OpenExisting(ShowEventName);
                show.Set();
            }
            catch (WaitHandleCannotBeOpenedException) { }
            Shutdown();
            return;
        }

        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;
        // Errors on other threads can't be survived, but at least leave a trace in crash.log.
        AppDomain.CurrentDomain.UnhandledException += (_, args) => CrashLog.Write(args.ExceptionObject, "fatal");
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            CrashLog.Write(args.Exception, "background task");
            args.SetObserved();
        };

        _store = new SettingsStore();
        _store.Load();
        LiquidGlass.Changed += UseWallpaperAccent;
        _store.Settings.Theme = ApplyTheme(_store.Settings.Theme);
        if (_store.Settings.StartWithWindows)
            StartupRegistration.KeepUpToDate();
        if (_store.Settings.Fences.Count == 0)
        {
            // First run: two starter fences.
            _store.Settings.Fences.Add(new FenceModel { Title = "Games" });
            _store.Settings.Fences.Add(new FenceModel { Title = "Dev", Left = 520, Top = 120 });
            _store.SaveNow();
        }

        foreach (var model in _store.Settings.Fences)
            OpenFence(model);

        _tray = new TrayIcon(_store.Settings);
        _tray.AddNewIconsChanged += SetAddNewIcons;
        _tray.BringBackRemovedClicked += BringBackRemoved;
        _tray.RestoreClicked += RestoreLayout;
        _tray.OneFenceOpenChanged += SetOneFenceOpen;
        _tray.ThemeChanged += SetTheme;
        _tray.GlassLevelChanged += SetGlassLevel;
        _tray.ShowGridChanged += SetShowGrid;
        _tray.AutoGridChanged += SetAutoGrid;
        _tray.NewFenceClicked += NewFence;
        _tray.NewWidgetClicked += NewWidget;
        _tray.ToggleFencesClicked += ToggleFences;
        _tray.StartWithWindowsChanged += SetStartWithWindows;
        _tray.DoubleClickDesktopChanged += SetDoubleClickDesktop;
        _tray.QuitClicked += Shutdown;

        _desktopClick = new DesktopDoubleClick(ToggleFences);
        if (_store.Settings.DoubleClickDesktopToggles)
            _desktopClick.Start();

        _desktop = new DesktopWatcher();
        _desktop.Changed += SyncDesktop;
        _desktop.Start();
        _desktop.LookAgainSoon();   // whatever changed while the app was closed

        // A second launch sets this event (see the top of OnStartup).
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent,
            (_, _) => Dispatcher.BeginInvoke(ShowFromSecondLaunch), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    private static readonly string ShowEventName = "DeskFences.ShowFences" + TestMode.InstanceSuffix;
    private EventWaitHandle? _showEvent;
    private RegisteredWaitHandle? _showWait;

    // Starting the exe again means "where are my fences?": bring them back, or show they're here.
    private void ShowFromSecondLaunch()
    {
        if (!_fencesVisible)
        {
            ToggleFences();
            return;
        }
        foreach (var fence in _fences)
            fence.FadeIn();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showWait?.Unregister(null);
        _showEvent?.Dispose();
        _desktop?.Dispose();
        _store?.SaveNow();
        _desktopClick?.Dispose();
        _tray?.Dispose();
        base.OnExit(e);
    }

    private void OpenFence(FenceModel model)
    {
        var window = new FenceWindow(model, _store!, _monitor);
        window.NewFenceRequested += NewFence;
        window.DeleteRequested += DeleteFence;
        window.RolledByUser += OnFenceRolled;
        window.HeightLimit = OpenHeightLimit;
        window.ItemsChanged += UpdateInbox;
        window.ItemRemoved += Ignore;
        window.PlacedByUser += (fence, from) => LineUp(fence, from);
        window.HeightChanged += LineUpSoon;
        window.IsVisibleChanged += (_, _) => LineUpSoon();
        window.ItemsDropped += paths => OnItemsDropped(window, paths);
        _fences.Add(window);
        if (_fencesVisible && window.HasSomethingToShow)
            window.Show();
    }

    private FenceWindow? Inbox => _fences.FirstOrDefault(f => f.Model.IsInbox);

    // Compares the desktop with the fences. A new icon goes to the fence it clearly belongs to,
    // the rest to the "New" fence. Only paths are stored: files are never moved.
    private void SyncDesktop(IReadOnlyList<(string From, string To)> renames)
    {
        var settings = _store!.Settings;
        var items = settings.Fences.SelectMany(f => f.Items).ToList();

        // Renamed on the desktop: the icon keeps its place.
        foreach (var (from, to) in renames)
        {
            foreach (var item in items.Where(i => SamePath(i.Path, from) && !Exists(from)))
                item.Path = to;
            if (settings.IgnoredPaths.RemoveAll(p => SamePath(p, from)) > 0)
                settings.IgnoredPaths.Add(to);
        }

        if (settings.AddNewIcons)
        {
            var known = new HashSet<string>(items.Select(i => i.Path).Concat(settings.IgnoredPaths),
                StringComparer.OrdinalIgnoreCase);
            var fresh = DesktopWatcher.Items().Where(p => !known.Contains(p)).ToList();
            if (fresh.Count > 0)
            {
                _store.Backup(LayoutBackups.BeforeNewIcons);
                Place(fresh, items);
            }
        }

        foreach (var fence in _fences.Where(f => f.IsIconFence))
            fence.RefreshTiles();
        UpdateInbox();
        _store.RequestSave();
    }

    private void Place(List<string> fresh, List<FenceItem> items)
    {
        // Same file name as an icon that went missing: it moved (e.g. OneDrive moved the Desktop folder).
        foreach (var path in fresh.ToList())
        {
            var moved = items.FirstOrDefault(i => SameName(i.Path, path) && !Exists(i.Path));
            if (moved == null)
                continue;
            moved.Path = path;
            fresh.Remove(path);
        }

        var placed = _store!.Settings.Fences
            .Where(f => f.Kind == FenceKinds.Icons && !f.IsInbox)
            .SelectMany(f => f.Items.Select(i => new FencePlacer.Placed(i.Path, ShortcutResolver.Resolve(i.Path), f.Id)))
            .ToList();
        foreach (var path in fresh)
        {
            var guess = FencePlacer.Guess(path, ShortcutResolver.Resolve(path), placed);
            var fence = _fences.FirstOrDefault(f => f.Model.Id == guess) ?? Inbox ?? CreateInbox();
            fence.AddItem(new FenceItem { Path = path });
        }
    }

    private FenceWindow CreateInbox()
    {
        var model = new FenceModel { Title = "New", IsInbox = true, IsCollapsed = true };
        // Under the other fences: the leftmost column is where they are stacked.
        var column = Column(_fences.Where(f => f.IsIconFence).MinBy(f => f.Left));
        if (column.Count > 0)
        {
            model.Left = column[0].Left;
            model.Width = column[0].Model.Width;
            model.Top = column[^1].Top + column[^1].StackHeight + StackGap;
        }
        _store!.Settings.Fences.Add(model);
        OpenFence(model);   // empty for now, so it isn't shown yet
        return Inbox!;
    }

    // Shows the "New" fence when it has icons, hides it when it's empty, and closes the gap.
    private void UpdateInbox()
    {
        if (Inbox is not { } inbox)
            return;
        var show = _fencesVisible && inbox.HasSomethingToShow;
        if (show == inbox.IsVisible)
            return;

        if (show)
        {
            inbox.Show();
        }
        else
        {
            inbox.Hide();
            if (!inbox.HasSomethingToShow)
                inbox.RollUpAtOnce();
        }
        if (_store!.Settings.OneFenceOpen
            && _fences.Where(f => f != inbox && f.IsIconFence && SameColumn(f, inbox)).MinBy(f => f.Top) is { } top)
        {
            foreach (var fence in Column(top))
                fence.Refit();
            Restack(top);
        }
    }

    private void OnItemsDropped(FenceWindow window, IReadOnlyList<string> paths)
    {
        _store!.Settings.IgnoredPaths.RemoveAll(p => paths.Contains(p, StringComparer.OrdinalIgnoreCase));
        if (!window.Model.IsInbox)
        {
            foreach (var path in paths)
                Inbox?.RemoveItem(path);
        }
        UpdateInbox();
        _store.RequestSave();
    }

    // Taken out by the user: still on the desktop, but not to be added again. Unless another fence has it.
    private void Ignore(string path)
    {
        var settings = _store!.Settings;
        if (DesktopWatcher.IsDesktopItem(path)
            && !settings.Fences.Any(f => f.Items.Any(i => SamePath(i.Path, path)))
            && !settings.IgnoredPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
            settings.IgnoredPaths.Add(path);
    }

    private void SetAddNewIcons(bool enabled)
    {
        _store!.Settings.AddNewIcons = enabled;
        _store.RequestSave();
        _desktop!.LookAgainSoon();
    }

    private void BringBackRemoved()
    {
        _store!.Settings.IgnoredPaths.Clear();
        _store.RequestSave();
        _desktop!.LookAgainSoon();
    }

    private void RestoreLayout(LayoutBackup backup)
    {
        var answer = System.Windows.MessageBox.Show(
            $"Go back to this layout?\n\n{backup.Describe()}\n\nThe current one is backed up first.",
            "Desk Fences", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
            return;

        _store!.Backup(LayoutBackups.BeforeRestore);
        foreach (var fence in _fences.ToList())
            fence.Close();
        _fences.Clear();
        // Only the layout comes back; the theme and the tray options stay as they are. Except that
        // auto grid would move a layout made without it straight away again.
        if (_store.Settings.AutoGrid && !backup.Settings.AutoGrid)
            _tray!.TurnOffAutoGrid();
        _store.Settings.Fences = backup.Settings.Fences;
        _store.Settings.IgnoredPaths = backup.Settings.IgnoredPaths;
        _store.SaveNow();
        if (!_fencesVisible)
        {
            _fencesVisible = true;
            _tray!.SetFencesVisible(true);
        }
        foreach (var model in _store.Settings.Fences)
            OpenFence(model);
        _desktop!.LookAgainSoon();
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
    private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static bool SameName(string a, string b) => SamePath(Path.GetFileName(a), Path.GetFileName(b));

    private const double StackGap = DragGuide.Gap;   // space between stacked fences
    private const double ColumnTolerance = 12;   // fences whose left edges are this close share a column

    // Accordion: opening one icon fence rolls up the others, and the fences in its column slide so
    // the open one gets its full height and the pills below sit right under it. Widgets stay put.
    private void OnFenceRolled(FenceWindow rolled)
    {
        if (!_store!.Settings.OneFenceOpen || !rolled.IsIconFence)
        {
            LineUp();
            return;
        }

        if (!rolled.Model.IsCollapsed)
        {
            foreach (var other in _fences)
            {
                if (other != rolled && other.IsIconFence)
                    other.RollUp();
            }
        }
        if (_store.Settings.AutoGrid)
            LineUp();
        else
            Restack(rolled);
    }

    private bool _lineUpWaiting;

    // Several fences often change together: line up once, when they are done.
    private void LineUpSoon()
    {
        if (_lineUpWaiting || !_store!.Settings.AutoGrid)
            return;
        _lineUpWaiting = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _lineUpWaiting = false;
            LineUp();
        });
    }

    // Auto grid: puts every fence on the grid, in columns with even gaps (Layout/AutoGrid.cs).
    // moved is the fence the user just moved (from is where it was) or resized (from is null).
    private void LineUp(FenceWindow? moved = null, Point? from = null)
    {
        if (!_store!.Settings.AutoGrid)
            return;
        foreach (var screen in _fences.Where(f => f.IsVisible).GroupBy(f => f.WorkArea))
        {
            var grid = new DeskGrid(screen.Key, DeskGrid.Unit);
            var blocks = screen.Select(f => new AutoGrid.Block<FenceWindow>
            {
                Fence = f, Left = f.Goal.X, Top = f.Goal.Y, Width = f.Model.Width,
                Span = f.StackWidth, Home = f.Model.ColumnTop
            }).ToList();
            var dropped = blocks.FirstOrDefault(b => b.Fence == moved);
            AutoGrid.Columns(blocks, grid, dropped);
            foreach (var block in blocks)
                block.Fence.SetOpenWidth(block.Width);
            foreach (var block in blocks)
            {
                block.Height = block.Fence.StackHeight;
                block.Span = block.Fence.StackWidth;
            }
            AutoGrid.Stack(blocks, grid, StackGap, dropped, from);
            foreach (var block in blocks)
            {
                block.Fence.Model.ColumnTop = block.Home;
                block.Fence.MoveTo(block.Left, block.Top);
            }
        }
        // An open fence may have less or more room now.
        foreach (var fence in _fences.Where(f => f.IsVisible && f.IsIconFence))
            fence.Refit();
        _store.RequestSave();
    }

    private void SetShowGrid(bool enabled)
    {
        _store!.Settings.ShowGrid = enabled;
        _store.RequestSave();
    }

    private void SetAutoGrid(bool enabled)
    {
        if (enabled)
        {
            _store!.Backup(LayoutBackups.BeforeAutoGrid);
            foreach (var fence in _store.Settings.Fences)
                fence.ColumnTop = null;   // start from where they are now
        }
        _store!.Settings.AutoGrid = enabled;
        _store.RequestSave();
        LineUp();
    }

    private void Restack(FenceWindow member)
    {
        var column = Column(member);
        if (column.Count == 0)
            return;
        var y = column[0].Top;
        foreach (var fence in column)
        {
            fence.MoveTo(y);
            y += fence.StackHeight + StackGap;
        }
    }

    // The icon fences stacked with this one, top to bottom.
    private List<FenceWindow> Column(FenceWindow? member) => member == null
        ? new()
        : _fences.Where(f => (f.IsIconFence || _store!.Settings.AutoGrid) && f.IsVisible && SameColumn(f, member))
            .OrderBy(f => f.Goal.Y).ToList();

    private static bool SameColumn(FenceWindow a, FenceWindow b) => Math.Abs(a.Goal.X - b.Goal.X) <= ColumnTolerance;

    // With one fence open at a time, the open one leaves room for the pills in its column, so the
    // last one doesn't end up under the taskbar.
    private double OpenHeightLimit(FenceWindow fence)
    {
        var area = SystemParameters.WorkArea;
        if (!_store!.Settings.OneFenceOpen || !fence.IsIconFence
            || fence.Left < area.Left || fence.Left > area.Right || fence.Top < area.Top || fence.Top > area.Bottom)
            return double.PositiveInfinity;

        var column = Column(fence);
        if (column.Count == 0)
            return double.PositiveInfinity;
        var others = column.Where(f => f != fence).Sum(f => (f.IsIconFence ? f.PillHeight : f.StackHeight) + StackGap);
        return area.Bottom - StackGap - column[0].Goal.Y - others;
    }

    private void SetOneFenceOpen(bool enabled)
    {
        _store!.Settings.OneFenceOpen = enabled;
        _store.RequestSave();
    }

    private void DeleteFence(FenceWindow window)
    {
        _store!.Backup(LayoutBackups.BeforeDelete);
        _fences.Remove(window);
        _store.Settings.Fences.Remove(window.Model);
        if (window.Model.IsInbox)
        {
            foreach (var item in window.Model.Items)
                Ignore(item.Path);
        }
        _store.SaveNow();
        window.Close();
        _desktop!.LookAgainSoon();
    }

    private void NewFence() => AddFence(new FenceModel { Title = "New fence" });

    private void NewWidget(string kind)
    {
        var (_, title, width, height) = FenceKinds.Widgets.First(w => w.Kind == kind);
        AddFence(new FenceModel { Title = title, Kind = kind, Width = width, Height = height });
    }

    private void AddFence(FenceModel model)
    {
        // A new fence while the others are hidden would look lonely: show them all first.
        if (!_fencesVisible)
            ToggleFences();

        // Starts in the middle of the work area, so it isn't hidden behind the taskbar.
        var area = SystemParameters.WorkArea;
        model.Left = area.Left + (area.Width - model.Width) / 2;
        model.Top = area.Top + (area.Height - model.Height) / 2;

        _store!.Settings.Fences.Add(model);
        _store.SaveNow();
        OpenFence(model);
    }

    private void ToggleFences()
    {
        _fencesVisible = !_fencesVisible;
        foreach (var window in _fences)
        {
            if (_fencesVisible && window.HasSomethingToShow)
                window.Show();
            else
                window.Hide();
        }
        _tray?.SetFencesVisible(_fencesVisible);
        if (_fencesVisible)
            _desktop?.LookAgainSoon();
    }

    // A desktop widget should not vanish over one bad message: write the error to
    // %AppData%\DeskFences\crash.log and keep running.
    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        CrashLog.Write(e.Exception);
        e.Handled = true;
    }

    // Fences use the theme's keys as DynamicResource, so swapping the dictionary restyles them live.
    // Returns the theme actually used (an unknown name falls back to the default).
    private string ApplyTheme(string name)
    {
        if (!ThemeNames.Contains(name))
            name = ThemeNames[0];

        var theme = new ResourceDictionary { Source = new Uri($"pack://application:,,,/Themes/{name}.xaml") };
        if (_theme != null)
            Resources.MergedDictionaries.Remove(_theme);
        Resources.MergedDictionaries.Add(theme);
        _theme = theme;
        LiquidGlass.Choose(name == "Liquid", _store!.Settings.GlassLevel);
        return name;
    }

    // Bars and graphs in the Liquid theme take their colour from the wallpaper.
    private void UseWallpaperAccent()
    {
        if (LiquidGlass.IsActive && _theme != null)
            _theme["FenceAccent"] = new System.Windows.Media.SolidColorBrush(LiquidGlass.Accent);
    }

    private void SetGlassLevel(string level)
    {
        _store!.Settings.GlassLevel = level;
        _store.RequestSave();
        LiquidGlass.Choose(_store.Settings.Theme == "Liquid", level);
    }

    private void SetTheme(string name)
    {
        _store!.Settings.Theme = ApplyTheme(name);
        _store.RequestSave();
    }

    private void SetDoubleClickDesktop(bool enabled)
    {
        _store!.Settings.DoubleClickDesktopToggles = enabled;
        _store.RequestSave();
        if (enabled)
            _desktopClick!.Start();
        else
            _desktopClick!.Stop();
    }

    private void SetStartWithWindows(bool enabled)
    {
        _store!.Settings.StartWithWindows = enabled;
        _store.RequestSave();
        StartupRegistration.Set(enabled);
    }
}

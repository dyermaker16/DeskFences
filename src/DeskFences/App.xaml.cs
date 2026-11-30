using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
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
    private ResourceDictionary? _theme;

    // Files in Themes/. The first one is the default.
    public static readonly string[] ThemeNames = { "Clean", "Glass", "Terminal" };
    private readonly List<FenceWindow> _fences = new();
    private readonly SystemMonitor _monitor = new();   // shared by all widgets; idle without them
    private bool _fencesVisible = true;

    protected override void OnStartup(StartupEventArgs e)
    {
        _mutex = new Mutex(true, "DeskFences.SingleInstance", out var isNew);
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

        _tray = new TrayIcon(_store.Settings.StartWithWindows, _store.Settings.DoubleClickDesktopToggles,
            _store.Settings.Theme, _store.Settings.OneFenceOpen);
        _tray.OneFenceOpenChanged += SetOneFenceOpen;
        _tray.ThemeChanged += SetTheme;
        _tray.NewFenceClicked += NewFence;
        _tray.NewWidgetClicked += NewWidget;
        _tray.ToggleFencesClicked += ToggleFences;
        _tray.StartWithWindowsChanged += SetStartWithWindows;
        _tray.DoubleClickDesktopChanged += SetDoubleClickDesktop;
        _tray.QuitClicked += Shutdown;

        _desktopClick = new DesktopDoubleClick(ToggleFences);
        if (_store.Settings.DoubleClickDesktopToggles)
            _desktopClick.Start();

        // A second launch sets this event (see the top of OnStartup).
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent,
            (_, _) => Dispatcher.BeginInvoke(ShowFromSecondLaunch), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    private const string ShowEventName = "DeskFences.ShowFences";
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
        _fences.Add(window);
        window.Show();
    }

    private const double StackGap = 12;          // space between stacked fences
    private const double ColumnTolerance = 12;   // fences whose left edges are this close share a column

    // Accordion: opening one icon fence rolls up the others, and the fences in its column slide so
    // the open one gets its full height and the pills below sit right under it. Widgets stay put.
    private void OnFenceRolled(FenceWindow rolled)
    {
        if (!_store!.Settings.OneFenceOpen || !rolled.IsIconFence)
            return;

        if (!rolled.Model.IsCollapsed)
        {
            foreach (var other in _fences)
            {
                if (other != rolled && other.IsIconFence)
                    other.RollUp();
            }
        }
        Restack(rolled);
    }

    private void Restack(FenceWindow member)
    {
        var column = _fences
            .Where(f => f.IsIconFence && f.IsVisible && Math.Abs(f.Left - member.Left) <= ColumnTolerance)
            .OrderBy(f => f.Top)
            .ToList();
        var y = column[0].Top;
        foreach (var fence in column)
        {
            fence.MoveTo(y);
            y += fence.StackHeight + StackGap;
        }
    }

    private void SetOneFenceOpen(bool enabled)
    {
        _store!.Settings.OneFenceOpen = enabled;
        _store.RequestSave();
    }

    private void DeleteFence(FenceWindow window)
    {
        _fences.Remove(window);
        _store!.Settings.Fences.Remove(window.Model);
        _store.SaveNow();
        window.Close();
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
            if (_fencesVisible)
                window.Show();
            else
                window.Hide();
        }
        _tray?.SetFencesVisible(_fencesVisible);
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
        return name;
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

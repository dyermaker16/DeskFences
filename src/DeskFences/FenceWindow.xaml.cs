using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DeskFences.Glass;
using DeskFences.Layout;
using DeskFences.Models;
using DeskFences.Native;
using DeskFences.Services;
using DeskFences.Widgets;
using Wpf.Ui.Controls;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using RoutedEventHandler = System.Windows.RoutedEventHandler;

namespace DeskFences;

public partial class FenceWindow : FluentWindow
{
    private const char Quote = '"';

    // Same six presets as the plan. Null = no colour.
    private static readonly (string Name, string? Tint)[] ColourPresets =
    {
        ("Default", null),
        ("Blue", "#3060A0FF"),
        ("Green", "#3040C070"),
        ("Purple", "#30A060FF"),
        ("Red", "#30FF5050"),
        ("Orange", "#30FFA040"),
    };

    private readonly SettingsStore _store;
    private bool _renaming;
    private readonly ContextMenu _titleMenu;

    public FenceModel Model { get; }
    public ObservableCollection<ItemTile> Tiles { get; } = new();

    // App owns the fence list, so these ask it to act.
    public event Action? NewFenceRequested;
    public event Action<FenceWindow, Point?>? PlacedByUser;   // moved (from that point) or resized (null)
    public event Action? HeightChanged;               // icons came or went, or the screen changed
    public event Action<FenceWindow>? DeleteRequested;
    public event Action<FenceWindow>? RolledByUser;   // the roll-up arrow was clicked
    public event Action? ItemsChanged;                // an icon was added, moved or removed
    public event Action<IReadOnlyList<string>>? ItemsDropped;   // paths the user dropped here
    public event Action<string>? ItemRemoved;         // path the user took out of this fence

    // The tallest this fence may open right now, so the stack under it stays on screen (set by App).
    public Func<FenceWindow, double>? HeightLimit { get; set; }

    public bool IsIconFence => Model.Kind == FenceKinds.Icons;

    public FenceWindow(FenceModel model, SettingsStore store, SystemMonitor monitor)
    {
        Model = model;
        _store = store;
        InitializeComponent();
        if (IsWidget)
            ShowWidget(monitor);

        Title = model.Title;
        RefreshTiles();
        TileList.ItemsSource = Tiles;
        ShowTitle();
        Left = model.Left;
        Top = model.Top;
        Width = model.Width;
        Height = model.Height;

        _titleMenu = BuildTitleMenu();
        ApplyTint();
        if (model.IsCollapsed)
            ApplyCollapsed(animate: false);

        SourceInitialized += (_, _) =>
        {
            HideFromAltTab();
            DesktopAttach.Attach(this);
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(MoveHook);
            KeepBlurWhenInactive();
            LiquidGlass.Changed += OnGlassChanged;
            OnGlassChanged();
        };
        Closed += (_, _) => LiquidGlass.Changed -= OnGlassChanged;
        LocationChanged += (_, _) => DrawGlassSoon();
        SizeChanged += (_, _) => DrawGlass();   // at once, so the pane never lags behind the window

        // WPF-UI's TitleBar adds its own hook when it loads, and shows the system menu on a
        // right-click. Hooks run newest first, so add ours after it to get those clicks first.
        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(TitleBarHook));

        // Only a normal (not maximized/minimized) position is worth saving.
        LocationChanged += (_, _) =>
        {
            if (!HasNormalPlacement)
                return;
            Model.Left = Left;
            Model.Top = Top;
            _store.RequestSave();
        };
        // While rolled up (or rolling), Height is not the real height: keep the saved one.
        SizeChanged += (_, _) =>
        {
            if (!HasNormalPlacement)
                return;
            // Rolled up (or rolling), the window is smaller than the fence: keep the saved size.
            if (Model.IsCollapsed || _rolling || _settling)
                return;
            Model.Width = Width;
            FitTiles();
            // Opened shorter than usual to fit the screen: that isn't the height the user chose.
            if (_shortened == null || Math.Abs(Height - _shortened.Value) > 1)
            {
                _shortened = null;
                Model.Height = Height;
            }
            _store.RequestSave();
        };

        Loaded += (_, _) => EnsureOnScreen();
        IsVisibleChanged += (_, e) =>
        {
            if ((bool)e.NewValue)
                FadeIn();
        };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        Closed += (_, _) => Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
    }

    // Windows moves a window to its minimized spot before WPF's WindowState says Minimized, so
    // that move used to be saved as the fence's position. IsIconic is already true by then.
    private bool HasNormalPlacement =>
        WindowState == WindowState.Normal && !Win32.IsIconic(new WindowInteropHelper(this).Handle);

    // A fence belongs on the desktop: if anything minimizes it (Win+M, another tool), put it back.
    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState == WindowState.Minimized)
            Dispatcher.BeginInvoke(() => WindowState = WindowState.Normal);
    }

    private bool IsWidget => Model.Kind != FenceKinds.Icons;

    // The "New" fence stays out of sight while it has nothing to show.
    public bool HasSomethingToShow => !Model.IsInbox || Tiles.Count > 0;

    private void ShowTitle()
    {
        TitleText.Inlines.Clear();
        TitleText.Inlines.Add(Model.Title);
        if (IsWidget)
            return;
        var count = new System.Windows.Documents.Run($"  {Tiles.Count}") { FontWeight = FontWeights.Normal };
        count.Foreground = new SolidColorBrush(Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF));
        TitleText.Inlines.Add(count);
    }

    // Matches the tiles to the model and to what is on disk now. An icon deleted from the desktop is
    // not shown, but it keeps its place in the model: updates often delete and recreate a shortcut.
    public void RefreshTiles()
    {
        var old = Tiles.ToDictionary(t => t.Item);
        var wanted = new List<ItemTile>();
        foreach (var item in Model.Items)
        {
            if (DesktopWatcher.IsGone(item.Path))
            {
                IconService.Forget(item.Path);
                continue;
            }
            if (old.TryGetValue(item, out var tile) && tile.IsUpToDate)
            {
                wanted.Add(tile);
                continue;
            }
            IconService.Forget(item.Path);
            wanted.Add(new ItemTile(item));
        }

        if (wanted.SequenceEqual(Tiles))
            return;
        Tiles.Clear();
        foreach (var tile in wanted)
            Tiles.Add(tile);
        AfterItemsChanged();
    }

    public void AddItem(FenceItem item)
    {
        if (Model.Items.Any(i => string.Equals(i.Path, item.Path, StringComparison.OrdinalIgnoreCase)))
            return;
        Model.Items.Add(item);
        Tiles.Add(new ItemTile(item));
        AfterItemsChanged();
    }

    // Takes an icon out of this fence only. The file itself is never touched.
    public void RemoveItem(string path)
    {
        Model.Items.RemoveAll(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
        foreach (var tile in Tiles.Where(t => string.Equals(t.Item.Path, path, StringComparison.OrdinalIgnoreCase)).ToList())
            Tiles.Remove(tile);
        AfterItemsChanged();
    }

    private void AfterItemsChanged()
    {
        _store.RequestSave();
        ShowTitle();
        if (!IsLoaded)
            return;
        if (Model.IsCollapsed)
            ApplyCollapsed(animate: false);   // the pill fits the count
        else
            Refit();                          // a row more or less
        HeightChanged?.Invoke();
    }

    // Icons sit in equal cells: as many columns as fit, spread over the whole width.
    private const double TileMinWidth = 84;
    private const double TileHeight = 100;    // 52 px icon and two lines of text
    private const double TilesMargin = 12;    // around the grid, same as in the XAML

    private System.Windows.Controls.WrapPanel? _tilePanel;

    private double TilesWidth => Math.Max(TileMinWidth, Model.Width - 2 * TilesMargin);
    private int Columns => Math.Max(1, (int)(TilesWidth / TileMinWidth));

    // The height that shows every row and nothing more.
    private double FullHeight => !IsIconFence || Tiles.Count == 0
        ? Model.Height
        : TitleBarHeight + (Tiles.Count + Columns - 1) / Columns * TileHeight + TilesMargin;

    private void TilePanel_Loaded(object sender, RoutedEventArgs e)
    {
        _tilePanel = (System.Windows.Controls.WrapPanel)sender;
        FitTiles();
    }

    // Uses the open width even while rolling, so the icons don't jump around.
    private void FitTiles()
    {
        TileList.Width = TilesWidth;
        if (_tilePanel == null)
            return;
        _tilePanel.ItemWidth = Math.Floor(TilesWidth / Columns);
        _tilePanel.ItemHeight = TileHeight;
    }

    private const double GlassCorner = 22;
    private bool _glassWaiting;

    // The theme, the glass level or the wallpaper changed.
    private void OnGlassChanged()
    {
        var glass = LiquidGlass.IsActive;
        GlassImage.Visibility = glass ? Visibility.Visible : Visibility.Collapsed;
        ThemeLayer.Visibility = glass ? Visibility.Collapsed : Visibility.Visible;
        TintLayer.CornerRadius = new CornerRadius(glass ? GlassCorner : 0);
        ShowWindowsFrame(!glass);
        if (glass)
            DrawGlass();
        else
            GlassImage.Source = null;
    }

    // Around a normal window Windows draws a shadow, small round corners and an outline (blue on the
    // selected window). The pane has its own shape, so in the Liquid theme the window has no frame
    // at all. Don't use DWMWA_NCRENDERING_POLICY for this: Windows then paints a Windows 7 title bar
    // over the fence every time it changes size.
    private bool _frameless;

    private void ShowWindowsFrame(bool show)
    {
        _frameless = !show;
        var hwnd = new WindowInteropHelper(this).Handle;
        const int frame = Win32.WS_CAPTION | Win32.WS_THICKFRAME;
        var style = Win32.GetWindowLong(hwnd, Win32.GWL_STYLE);
        // Not WS_POPUP as well: WPF then crashes on a title change (the style no longer fits its int).
        var wanted = show ? style | frame : style & ~frame;
        if (wanted == style)
            return;
        WindowCornerPreference = show ? WindowCornerPreference.Round : WindowCornerPreference.DoNotRound;
        Win32.SetWindowLong(hwnd, Win32.GWL_STYLE, wanted);
        Win32.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, Win32.SWP_FRAMECHANGED
            | Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
    }

    // Left and Top change in turn, so draw once, just before the frame is shown.
    private void DrawGlassSoon()
    {
        if (!LiquidGlass.IsActive || _glassWaiting)
            return;
        _glassWaiting = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            _glassWaiting = false;
            DrawGlass();
        });
    }

    private void DrawGlass()
    {
        if (!LiquidGlass.IsActive || !Win32.GetWindowRect(new WindowInteropHelper(this).Handle, out var r))
            return;
        GlassImage.Source = LiquidGlass.Render(new Int32Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top),
            VisualTreeHelper.GetDpi(this).DpiScaleX, GlassCorner);
    }

    // What rolls up: the icon grid, or the widget.
    private FrameworkElement Body => IsWidget ? WidgetHost : ItemsArea;

    // A widget fence keeps everything a fence has (glass, desktop layer, snap, roll-up, rename,
    // colour, saving) and just shows the widget instead of icons.
    private void ShowWidget(SystemMonitor monitor)
    {
        ItemsArea.Visibility = Visibility.Collapsed;
        AllowDrop = false;
        FrameworkElement widget = Model.Kind switch
        {
            FenceKinds.Drives => new DrivesWidget(monitor),
            FenceKinds.Notes => new NotesWidget(Model, _store),
            _ => new GraphWidget(Model.Kind, monitor),
        };
        WidgetHost.Child = widget;
        WidgetHost.Visibility = Visibility.Visible;
        if (widget is IDisposable disposable)
            Closed += (_, _) => disposable.Dispose();
    }

    // A tool window never shows in Alt+Tab or the taskbar.
    // No maximize box either, so Windows never maximizes a fence (e.g. on a title double-click).
    private void HideFromAltTab()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        Win32.SetWindowLong(hwnd, Win32.GWL_EXSTYLE,
            Win32.GetWindowLong(hwnd, Win32.GWL_EXSTYLE) | Win32.WS_EX_TOOLWINDOW);
        Win32.SetWindowLong(hwnd, Win32.GWL_STYLE,
            Win32.GetWindowLong(hwnd, Win32.GWL_STYLE) & ~Win32.WS_MAXIMIZEBOX);
    }

    // Windows drops the blur as soon as a window is inactive, and a fence almost always is.
    // Answering every WM_NCACTIVATE as "active" keeps the blur on.
    private void KeepBlurWhenInactive()
    {
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(ActiveLookHook);

        // No blue Windows accent border on the clicked fence: the themes draw their own edge.
        // Something resets it when the window activates, so set it again each time.
        HideAccentBorder();
        Activated += (_, _) => HideAccentBorder();
    }

    private void HideAccentBorder()
    {
        var none = Win32.DWMWA_COLOR_NONE;
        Win32.DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, Win32.DWMWA_BORDER_COLOR, ref none, sizeof(uint));
    }

    private IntPtr ActiveLookHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Without a frame there is no blur to keep on, and Windows would answer any of these by
        // painting its classic title bar over the pane.
        if (_frameless && (msg is Win32.WM_NCACTIVATE or Win32.WM_NCPAINT
                or Win32.WM_NCUAHDRAWCAPTION or Win32.WM_NCUAHDRAWFRAME))
        {
            handled = true;
            return msg == Win32.WM_NCACTIVATE ? 1 : 0;
        }
        if (msg != Win32.WM_NCACTIVATE)
            return IntPtr.Zero;

        // The return value still lets Windows move the focus away normally.
        handled = true;
        return Win32.DefWindowProc(hwnd, msg, (IntPtr)1, lParam);
    }

    // WPF never sees mouse clicks on the title bar (they are non-client), so handle them here:
    // double-click = rename, right-click = fence menu.
    private IntPtr TitleBarHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // The roll-up button sits inside the title bar: report it as normal content so it gets clicks.
        if (msg == Win32.WM_NCHITTEST)
        {
            if (!IsOverRollButton(lParam))
                return IntPtr.Zero;
            handled = true;
            return Win32.HTCLIENT;
        }

        // This sees every message. Check the message first, and never convert wParam to int:
        // for some messages (e.g. mouse wheel down) it doesn't fit in 32 bits.
        if ((msg != Win32.WM_NCLBUTTONDBLCLK && msg != Win32.WM_NCRBUTTONUP)
            || wParam != Win32.HTCAPTION || _renaming)
            return IntPtr.Zero;

        if (msg == Win32.WM_NCLBUTTONDBLCLK)
        {
            BeginRename();
            handled = true;
        }
        else if (msg == Win32.WM_NCRBUTTONUP)
        {
            _titleMenu.PlacementTarget = this;
            _titleMenu.IsOpen = true;
            handled = true;
        }
        return IntPtr.Zero;
    }

    // lParam holds the screen point as two signed 16-bit values (physical pixels).
    private bool IsOverRollButton(IntPtr lParam)
    {
        if (!RollButton.IsVisible)
            return false;

        var value = lParam.ToInt64();
        var screen = new Point((short)(value & 0xFFFF), (short)((value >> 16) & 0xFFFF));
        var p = RollButton.PointFromScreen(screen);
        return p.X >= 0 && p.Y >= 0 && p.X < RollButton.ActualWidth && p.Y < RollButton.ActualHeight;
    }

    private const double SnapGrid = 10;
    private const double SnapDistance = 12;
    private Rect _moveStart;
    private double _heightBefore;

    private DragGuide? _guide;   // while dragging or resizing with the grid on

    // With the grid off: snaps after a move, not after a resize (snapping the position then would shift the far edge).
    private IntPtr MoveHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WM_ENTERSIZEMOVE)
        {
            _moveStart = new Rect(Left, Top, ActualWidth, ActualHeight);
            _heightBefore = Model.Height;
            if (_store.Settings.ShowGrid)
                _guide = new DragGuide(this, Application.Current.Windows.OfType<FenceWindow>()
                    .Where(f => f != this && f.IsVisible), _store.Settings.AutoGrid);
        }
        else if (msg == Win32.WM_MOVING && _guide != null)
        {
            _guide.Moving(lParam);
            handled = true;
            return 1;
        }
        else if (msg == Win32.WM_WINDOWPOSCHANGED)
        {
            _guide?.KeepLinesUnder();
        }
        else if (msg == Win32.WM_SIZING && _guide != null)
        {
            _guide.Sizing((int)wParam, lParam);
            handled = true;
            return 1;
        }
        else if (msg == Win32.WM_EXITSIZEMOVE)
        {
            var moved = Left != _moveStart.X || Top != _moveStart.Y;
            var resized = ActualWidth != _moveStart.Width || ActualHeight != _moveStart.Height;
            if (moved && !resized && _guide == null)
                Snap();
            if (resized && IsIconFence && !Model.IsCollapsed)
            {
                // Tall enough for every icon: keep the height chosen earlier, as room for new rows.
                if (ActualHeight >= FullHeight - 1)
                    Model.Height = Math.Max(Model.Height, _heightBefore);
                Refit();
            }
            _guide?.End();
            _guide = null;
            if (moved || resized)
                PlacedByUser?.Invoke(this, resized ? null : _moveStart.TopLeft);
        }
        return IntPtr.Zero;
    }

    // Line up with another fence's edge within SnapDistance, otherwise round to the grid.
    private void Snap()
    {
        var others = Application.Current.Windows.OfType<FenceWindow>()
            .Where(f => f != this && f.IsVisible)
            .ToList();
        Left = SnapAxis(Left, ActualWidth, others.SelectMany(f => new[] { f.Left, f.Left + f.ActualWidth }));
        Top = SnapAxis(Top, ActualHeight, others.SelectMany(f => new[] { f.Top, f.Top + f.ActualHeight }));
    }

    // edges: the other fences' edges on this axis. Our start or our end may land on any of them.
    private static double SnapAxis(double start, double size, IEnumerable<double> edges)
    {
        double? best = null;
        foreach (var edge in edges)
        {
            foreach (var candidate in new[] { edge, edge - size })
            {
                var distance = Math.Abs(candidate - start);
                if (distance <= SnapDistance && (best == null || distance < Math.Abs(best.Value - start)))
                    best = candidate;
            }
        }
        return best ?? Math.Round(start / SnapGrid) * SnapGrid;
    }

    // On start and on "Show all fences". Only the contents fade: the acrylic backdrop needs a
    // normal (non-layered) window, and a normal window can't fade as a whole.
    // App also calls it to say "I'm already running" when the exe is started a second time.
    public void FadeIn()
    {
        ContentRoot.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = new QuadraticEase() });
    }

    private const double TitleBarHeight = 32;
    private const double ExpandedMinWidth = 160;    // same as MinWidth in the XAML
    private const double ExpandedMinHeight = 100;   // same as MinHeight in the XAML
    private static readonly Duration RollDuration = TimeSpan.FromMilliseconds(150);

    // Window size can't be animated smoothly, so the animation drives this from 0 to 1 and it sets
    // Width and Height between _rollFrom and _rollTo. Only while rolling: clearing the animation
    // drops it back to 0, which must not resize the window.
    private static readonly DependencyProperty RollProgressProperty = DependencyProperty.Register(
        "RollProgress", typeof(double), typeof(FenceWindow),
        new PropertyMetadata(0.0, (d, e) =>
        {
            var window = (FenceWindow)d;
            if (!window._rolling)
                return;
            var t = (double)e.NewValue;
            window.Resize(window._rollFrom.Width + (window._rollTo.Width - window._rollFrom.Width) * t,
                window._rollFrom.Height + (window._rollTo.Height - window._rollFrom.Height) * t);
        }));

    // Both at once: WPF's Width and Height resize the window one after the other, which shows.
    private void Resize(double width, double height)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        Win32.SetWindowPos(new WindowInteropHelper(this).Handle, IntPtr.Zero, 0, 0,
            (int)Math.Round(width * dpi.DpiScaleX), (int)Math.Round(height * dpi.DpiScaleY),
            Win32.SWP_NOMOVE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
    }

    private bool _rolling;
    private bool _settling;
    private Size _rollFrom;
    private Size _rollTo;

    // Rolled up = just wide enough for the title and the roll button, so it takes little space.
    // The title's desired size includes its margins (text on the left, button space on the right).
    private double CollapsedWidth
    {
        get
        {
            TitleText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var dpi = VisualTreeHelper.GetDpi(this);
            var floor = Win32.GetSystemMetricsForDpi(Win32.SM_CXMINTRACK, (uint)dpi.PixelsPerInchX) / dpi.DpiScaleX;
            var fit = Math.Ceiling(TitleText.DesiredSize.Width) + 8;
            return Math.Min(Model.Width, Math.Max(fit, floor));
        }
    }

    // Windows won't make this window shorter than its minimum tracking height (~38 DIP), whatever
    // MinHeight or WM_GETMINMAXINFO say (tested). Rolled up = the title bar, or that if it's taller.
    private double CollapsedHeight
    {
        get
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var floor = Win32.GetSystemMetricsForDpi(Win32.SM_CYMINTRACK, (uint)dpi.PixelsPerInchY) / dpi.DpiScaleY;
            return Math.Max(TitleBarHeight, floor);
        }
    }

    private void RollButton_Click(object sender, RoutedEventArgs e)
    {
        Model.IsCollapsed = !Model.IsCollapsed;
        _store.RequestSave();
        ApplyCollapsed(animate: true);
        RolledByUser?.Invoke(this);
    }

    // The height this fence will have once any roll animation ends; App stacks fences with it.
    public double StackHeight => Model.IsCollapsed ? CollapsedHeight : OpenHeight;
    public double PillHeight => CollapsedHeight;
    public double StackWidth => Model.IsCollapsed ? CollapsedWidth : Model.Width;

    // Set while the fence is open but shorter than Model.Height, to keep its stack on screen.
    private double? _shortened;

    private double OpenHeight =>
        Math.Max(ExpandedMinHeight, Math.Min(Math.Min(Model.Height, FullHeight), HeightLimit?.Invoke(this) ?? double.PositiveInfinity));

    // The stack around an open fence changed: take the height that fits now.
    public void Refit()
    {
        if (!Model.IsCollapsed && !_rolling && Math.Abs(OpenHeight - Height) > 1)
            ApplyCollapsed(animate: true);
    }

    // The "New" fence comes back as a pill, not open, the next time something lands in it.
    public void RollUpAtOnce()
    {
        Model.IsCollapsed = true;
        ApplyCollapsed(animate: false);
    }

    // Moving can't be animated smoothly either, so the same trick as the roll animation.
    private static readonly DependencyProperty MoveProgressProperty = DependencyProperty.Register(
        "MoveProgress", typeof(double), typeof(FenceWindow),
        new PropertyMetadata(0.0, (d, e) =>
        {
            var window = (FenceWindow)d;
            if (!window._moving)
                return;
            var t = (double)e.NewValue;
            var dpi = VisualTreeHelper.GetDpi(window);
            var at = window._moveFrom + (window._moveTo - window._moveFrom) * t;
            Win32.SetWindowPos(new WindowInteropHelper(window).Handle, IntPtr.Zero,
                (int)Math.Round(at.X * dpi.DpiScaleX), (int)Math.Round(at.Y * dpi.DpiScaleY), 0, 0,
                Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
        }));

    private bool _moving;
    private Point _moveFrom;
    private Point _moveTo;

    // The monitor it is on, without the taskbar, in the same units as Left and Top.
    public Rect WorkArea
    {
        get
        {
            Win32.GetWindowRect(new WindowInteropHelper(this).Handle, out var r);
            var area = Win32.WorkArea(Win32.MonitorFromRect(ref r, Win32.MONITOR_DEFAULTTONEAREST));
            var dpi = VisualTreeHelper.GetDpi(this);
            return new Rect(area.X / dpi.DpiScaleX, area.Y / dpi.DpiScaleY,
                area.Width / dpi.DpiScaleX, area.Height / dpi.DpiScaleY);
        }
    }

    // Where it is, or will be once it stops sliding.
    public Point Goal => _moving ? _moveTo : new Point(Left, Top);

    // Slides the fence to a new place (used when App lines fences up).
    public void MoveTo(double top) => MoveTo(Goal.X, top);

    public void MoveTo(double left, double top)
    {
        if (Math.Abs(top - Goal.Y) < 0.5 && Math.Abs(left - Goal.X) < 0.5)
            return;

        BeginAnimation(MoveProgressProperty, null);
        _moveFrom = new Point(Left, Top);
        _moveTo = new Point(left, top);
        _moving = true;
        var slide = new DoubleAnimation(0, 1, RollDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        };
        slide.Completed += (_, _) =>
        {
            // A newer slide may have replaced this one.
            if (_moveTo != new Point(left, top))
                return;
            _moving = false;
            BeginAnimation(MoveProgressProperty, null);
            Left = left;
            Top = top;
        };
        BeginAnimation(MoveProgressProperty, slide);
    }

    // The width it has when open.
    public void SetOpenWidth(double width)
    {
        if (Math.Abs(width - Model.Width) < 0.5)
            return;
        Model.Width = width;
        FitTiles();
        _store.RequestSave();
        ApplyCollapsed(animate: false);
    }

    // Used by App to keep one fence open at a time.
    public void RollUp()
    {
        if (Model.IsCollapsed)
            return;
        Model.IsCollapsed = true;
        _store.RequestSave();
        ApplyCollapsed(animate: true);
    }

    // Collapsed = a small pill with just the title bar, anchored at the left edge.
    // Model.Width and Model.Height always keep the expanded size.
    private void ApplyCollapsed(bool animate)
    {
        var collapsed = Model.IsCollapsed;
        var small = new Size(CollapsedWidth, CollapsedHeight);
        var target = collapsed ? small : new Size(Model.Width, OpenHeight);
        _shortened = !collapsed && target.Height < Model.Height ? target.Height : null;
        RollButton.ToolTip = collapsed ? "Expand" : "Roll up";

        // Let the size pass the limits while it moves; the final limits are set when it arrives.
        MinWidth = Math.Min(small.Width, ExpandedMinWidth);
        MinHeight = small.Height;
        MaxWidth = double.PositiveInfinity;
        MaxHeight = double.PositiveInfinity;
        if (!collapsed)
            Body.Visibility = Visibility.Visible;

        void Finish()
        {
            if (animate)
                Resize(target.Width, target.Height);
            // Setting Width resizes the window at once, while Height is still a frame behind.
            _settling = true;
            _rolling = false;
            BeginAnimation(RollProgressProperty, null);
            Width = target.Width;
            Height = target.Height;
            _settling = false;
            ItemsArea.VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto;
            // Rolled up it has a fixed size; expand it to resize.
            MinWidth = collapsed ? small.Width : ExpandedMinWidth;
            MaxWidth = collapsed ? small.Width : double.PositiveInfinity;
            MinHeight = collapsed ? small.Height : ExpandedMinHeight;
            MaxHeight = collapsed ? small.Height : double.PositiveInfinity;
            Body.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        }

        var angle = collapsed ? 180.0 : 0.0;
        if (!animate)
        {
            RollRotation.Angle = angle;
            Finish();
            return;
        }

        _rolling = true;
        // Half open, the icons don't fit yet: no scrollbar for that moment.
        ItemsArea.VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Hidden;
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        RollRotation.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(angle, RollDuration) { EasingFunction = ease });

        _rollFrom = new Size(Width, Height);
        _rollTo = target;
        var progress = new DoubleAnimation(0, 1, RollDuration) { EasingFunction = ease };
        progress.Completed += (_, _) => Finish();
        BeginAnimation(RollProgressProperty, progress);
    }

    // Keeps the fence on the visible desktop: shrinks it if it's bigger than the screen,
    // and moves it so at least its title bar is visible.
    private void EnsureOnScreen()
    {
        if (!HasNormalPlacement)
            return;

        var screenLeft = SystemParameters.VirtualScreenLeft;
        var screenTop = SystemParameters.VirtualScreenTop;
        var screenWidth = SystemParameters.VirtualScreenWidth;
        var screenHeight = SystemParameters.VirtualScreenHeight;

        Width = Math.Min(Width, screenWidth);
        Height = Math.Min(Height, screenHeight);
        Left = Math.Clamp(Left, screenLeft, screenLeft + screenWidth - Width);
        Top = Math.Clamp(Top, screenTop, screenTop + screenHeight - TitleBarHeight);
    }

    // Monitor added, removed or moved: the fence may now be off-screen.
    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            EnsureOnScreen();
            HeightChanged?.Invoke();
        });
    }

    // Only accept files. Always "Link", never "Move": the original file stays where it is.
    protected override void OnDragOver(DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    protected override void OnDrop(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return;

        var paths = (string[])e.Data.GetData(DataFormats.FileDrop);
        foreach (var path in paths)
            AddItem(new FenceItem { Path = path });
        ItemsDropped?.Invoke(paths);

        e.Effects = DragDropEffects.Link;
        e.Handled = true;
    }

    private void Tile_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2)
            return;

        if (TileOf(sender) is { } tile)
            OpenItem(tile);
        e.Handled = true;
    }

    private void Tile_Open_Click(object sender, RoutedEventArgs e)
    {
        if (TileOf(sender) is { } tile)
            OpenItem(tile);
    }

    private void Tile_OpenLocation_Click(object sender, RoutedEventArgs e)
    {
        if (TileOf(sender) is not { } tile)
            return;

        // For a shortcut, select the real target; fall back to the shortcut itself.
        var path = tile.Item.Path;
        if (Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            path = ShortcutResolver.GetTarget(path) ?? path;

        var target = File.Exists(path) || Directory.Exists(path) ? path : tile.Item.Path;
        Process.Start(new ProcessStartInfo("explorer.exe")
        {
            Arguments = $"/select,{Quote}{target}{Quote}",
            UseShellExecute = false
        });
    }

    private void Tile_Remove_Click(object sender, RoutedEventArgs e)
    {
        if (TileOf(sender) is not { } tile)
            return;

        RemoveItem(tile.Item.Path);
        ItemRemoved?.Invoke(tile.Item.Path);
        ItemsChanged?.Invoke();
    }

    // "Move to" lists the other fences, top to bottom.
    private void TileMenu_Opened(object sender, RoutedEventArgs e)
    {
        var moveTo = ((ContextMenu)sender).Items.OfType<MenuItem>().First(i => (string?)i.Tag == "MoveTo");
        moveTo.Items.Clear();
        if (TileOf(sender) is { } tile)
        {
            var others = Application.Current.Windows.OfType<FenceWindow>()
                .Where(f => f != this && f.IsIconFence && !f.Model.IsInbox)
                .OrderBy(f => f.Top);
            foreach (var other in others)
            {
                // A TextBlock, because a plain string header would eat underscores as shortcut keys.
                var item = new MenuItem { Header = new System.Windows.Controls.TextBlock { Text = other.Model.Title } };
                item.Click += (_, _) => MoveTile(tile, other);
                moveTo.Items.Add(item);
            }
        }
        moveTo.Visibility = moveTo.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MoveTile(ItemTile tile, FenceWindow target)
    {
        RemoveItem(tile.Item.Path);
        target.AddItem(tile.Item);
        ItemsChanged?.Invoke();
    }

    // The menu is built in code and opened from TitleBarHook.
    private ContextMenu BuildTitleMenu()
    {
        var colour = new MenuItem { Header = "Colour" };
        colour.SubmenuOpened += ColourMenu_SubmenuOpened;
        foreach (var (name, tint) in ColourPresets)
        {
            var item = new MenuItem { Header = name, IsCheckable = true, Tag = tint };
            item.Click += (_, _) => SetTint(tint);
            colour.Items.Add(item);
        }

        var menu = new ContextMenu();
        menu.Items.Add(Item("Rename", Rename_Click));
        menu.Items.Add(colour);
        menu.Items.Add(new System.Windows.Controls.Separator());
        menu.Items.Add(Item("New fence", NewFence_Click));
        menu.Items.Add(Item(IsWidget ? "Delete widget" : Model.IsInbox ? "Clear all" : "Delete fence", Delete_Click));
        return menu;
    }

    private static MenuItem Item(string header, RoutedEventHandler onClick)
    {
        var item = new MenuItem { Header = header };
        item.Click += onClick;
        return item;
    }

    private void Rename_Click(object sender, RoutedEventArgs e) => BeginRename();

    private void BeginRename()
    {
        _renaming = true;
        RenameBox.Text = Model.Title;
        RenameBox.Visibility = Visibility.Visible;
        Activate();
        // Focus fails until the box has been laid out, so wait for that first.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            RenameBox.Focus();
            RenameBox.SelectAll();
        });
    }

    // The flag stops LostFocus (fired when the box is hidden) from saving a cancelled rename.
    private void CommitRename()
    {
        if (!_renaming)
            return;

        _renaming = false;
        RenameBox.Visibility = Visibility.Collapsed;

        var title = RenameBox.Text.Trim();
        if (title.Length == 0)
            return;

        Model.Title = title;
        Title = title;
        ShowTitle();
        _store.RequestSave();
        if (Model.IsCollapsed)
            ApplyCollapsed(animate: false);   // the pill fits the new title
    }

    private void CancelRename()
    {
        if (!_renaming)
            return;

        _renaming = false;
        RenameBox.Visibility = Visibility.Collapsed;
    }

    private void RenameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            CommitRename();
        else if (e.Key == Key.Escape)
            CancelRename();
        else
            return;

        e.Handled = true;
    }

    private void RenameBox_LostFocus(object sender, RoutedEventArgs e) => CommitRename();

    private void ColourMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        foreach (MenuItem item in ((MenuItem)sender).Items)
            item.IsChecked = string.Equals((string?)item.Tag, Model.Tint, StringComparison.OrdinalIgnoreCase);
    }

    private void SetTint(string? tint)
    {
        Model.Tint = tint;
        ApplyTint();
        _store.RequestSave();
    }

    // A hand-edited fences.json can hold a bad colour: fall back to no colour instead of crashing.
    private void ApplyTint()
    {
        Brush brush = Brushes.Transparent;
        if (!string.IsNullOrEmpty(Model.Tint))
        {
            try { brush = (Brush)new BrushConverter().ConvertFromString(Model.Tint)!; }
            catch (FormatException) { }
        }
        TintLayer.Background = brush;
    }

    private void NewFence_Click(object sender, RoutedEventArgs e) => NewFenceRequested?.Invoke();

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        // Only the fence goes. Shortcuts and files on the desktop are never touched.
        var question = IsWidget
            ? $"Delete widget '{Model.Title}'?"
            : Model.IsInbox
                ? $"Clear '{Model.Title}'?\n\nIts icons stay on your desktop, but won't be added to a fence again."
                : $"Delete fence '{Model.Title}'?\n\nThe shortcuts stay on your desktop; only the fence is removed."
                  + (_store.Settings.AddNewIcons ? "\nThe ones on your desktop go to the New fence." : "");
        var answer = System.Windows.MessageBox.Show(question,
            "Desk Fences", System.Windows.MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == System.Windows.MessageBoxResult.Yes)
            DeleteRequested?.Invoke(this);
    }

    private void OpenItem(ItemTile tile)
    {
        try
        {
            Process.Start(new ProcessStartInfo(tile.Item.Path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"Could not open {tile.Name}.\n\n{ex.Message}", "Desk Fences");
        }
    }

    // The tile is the DataContext of the element that was clicked, or of the menu item's owner.
    private static ItemTile? TileOf(object sender)
    {
        return (sender as FrameworkElement)?.DataContext as ItemTile;
    }
}

using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DeskFences.Native;
using DeskFences.Services;

namespace DeskFences.Layout;

// The blue lines on the desktop while a fence is dragged or resized: the grid, and a bright line
// wherever the fence lines up with another one. It lies under the fences and never takes a click.
public sealed class GridOverlay : Window
{
    private readonly Lines _lines = new();

    public GridOverlay()
    {
        Style = new Style(typeof(Window));   // WPF UI's own window style can't be transparent
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        IsHitTestVisible = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Title = "Desk Fences grid";
        Content = _lines;
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Win32.SetWindowLong(hwnd, Win32.GWL_EXSTYLE, Win32.GetWindowLong(hwnd, Win32.GWL_EXSTYLE)
                | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_TRANSPARENT | Win32.WS_EX_NOACTIVATE);
            DesktopAttach.Attach(this);
        };
    }

    // grid: in physical pixels on the desktop. scale: pixels per DIP.
    public void ShowGrid(DeskGrid grid, double scale)
    {
        _lines.SetGrid(grid, scale);
        _lines.BeginAnimation(OpacityProperty, null);
        _lines.Opacity = 1;
        if (!IsVisible)
            Show();
        var area = grid.Area;
        Win32.SetWindowPos(new WindowInteropHelper(this).Handle, Win32.HWND_BOTTOM, (int)area.Left, (int)area.Top,
            (int)area.Width, (int)area.Height, Win32.SWP_NOACTIVATE);
    }

    public void SendToBottom() => Win32.SetWindowPos(new WindowInteropHelper(this).Handle, Win32.HWND_BOTTOM, 0, 0, 0, 0,
        Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);

    public void SetGuides(IEnumerable<double> x, IEnumerable<double> y) => _lines.SetGuides(x.ToArray(), y.ToArray());

    public void FadeOut()
    {
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
        fade.Completed += (_, _) =>
        {
            // A new drag may have started meanwhile.
            if (_lines.Opacity == 0)
                Hide();
        };
        _lines.BeginAnimation(OpacityProperty, fade);
    }

    private sealed class Lines : FrameworkElement
    {
        private static readonly Color Blue = Color.FromRgb(0x2E, 0x8B, 0xFF);
        private const int Major = 4;   // every fourth line is a bit stronger

        private DeskGrid? _grid;
        private double _scale = 1;
        private double[] _x = Array.Empty<double>(), _y = Array.Empty<double>();

        public void SetGrid(DeskGrid grid, double scale)
        {
            _grid = grid;
            _scale = scale;
            _x = _y = Array.Empty<double>();
            InvalidateVisual();
        }

        public void SetGuides(double[] x, double[] y)
        {
            if (x.SequenceEqual(_x) && y.SequenceEqual(_y))
                return;
            _x = x;
            _y = y;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (_grid is not { } grid)
                return;
            // Draw in physical pixels, so every line is exactly one or two of them wide.
            dc.PushTransform(new ScaleTransform(1 / _scale, 1 / _scale));
            double width = grid.Area.Width, height = grid.Area.Height;
            var minor = Brush(0x34);
            var major = Brush(0x68);
            for (var i = 1; i < grid.Columns; i++)
                Vertical(dc, i % Major == 0 ? major : minor, i * grid.CellWidth, 1, height);
            for (var i = 1; i < grid.Rows; i++)
                Horizontal(dc, i % Major == 0 ? major : minor, i * grid.CellHeight, 1, width);

            var bright = Brush(0xFF);
            var glow = Brush(0x40);
            foreach (var x in _x)
            {
                Vertical(dc, glow, x - grid.Area.Left - 2, 6, height);
                Vertical(dc, bright, x - grid.Area.Left, 2, height);
            }
            foreach (var y in _y)
            {
                Horizontal(dc, glow, y - grid.Area.Top - 2, 6, width);
                Horizontal(dc, bright, y - grid.Area.Top, 2, width);
            }
            dc.Pop();
        }

        private static void Vertical(DrawingContext dc, Brush brush, double x, double thickness, double height) =>
            dc.DrawRectangle(brush, null, new Rect(Math.Round(x), 0, thickness, height));

        private static void Horizontal(DrawingContext dc, Brush brush, double y, double thickness, double width) =>
            dc.DrawRectangle(brush, null, new Rect(0, Math.Round(y), width, thickness));

        private static Brush Brush(byte alpha)
        {
            var brush = new SolidColorBrush(Color.FromArgb(alpha, Blue.R, Blue.G, Blue.B));
            brush.Freeze();
            return brush;
        }
    }
}

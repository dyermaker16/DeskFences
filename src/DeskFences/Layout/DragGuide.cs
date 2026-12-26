using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using DeskFences.Native;

namespace DeskFences.Layout;

// One drag or resize of a fence with the grid on: snaps it live and drives the blue lines.
// Everything here is in physical pixels, like the messages it answers.
public sealed class DragGuide
{
    public const double Gap = 12;           // DIP between fences, the same as in App
    private const double Reach = 9;         // DIP: how near another fence's edge pulls

    // WM_SIZING's wParam: which edge is held (1 left, 2 right, 3 top, 6 bottom, corners in between).
    private static readonly int[] LeftEdges = { 1, 4, 7 }, RightEdges = { 2, 5, 8 };
    private static readonly int[] TopEdges = { 3, 4, 5 }, BottomEdges = { 6, 7, 8 };

    private static GridOverlay? _overlay;

    // Both are replaced in tests, so they don't need the user's mouse and keyboard.
    // Shift places the fence freely, like in other desktop tools.
    private static Func<bool> _isFree = () => Win32.GetAsyncKeyState(Win32.VK_SHIFT) < 0;
    private static Func<(int X, int Y)> _cursor = () => Win32.GetCursorPos(out var p) ? (p.X, p.Y) : (0, 0);

    private readonly FenceWindow _fence;
    private readonly Win32.RECT _start;
    private readonly (int X, int Y) _grab;
    private readonly double _scale;
    private readonly List<Rect> _others;
    private readonly bool _autoGrid;
    private IntPtr _monitor;
    private DeskGrid _grid = null!;

    public DragGuide(FenceWindow fence, IEnumerable<FenceWindow> others, bool autoGrid)
    {
        _autoGrid = autoGrid;
        _fence = fence;
        _scale = VisualTreeHelper.GetDpi(fence).DpiScaleX;
        Win32.GetWindowRect(new WindowInteropHelper(fence).Handle, out _start);
        _grab = _cursor();
        _others = others.Select(Bounds).ToList();
        UseMonitorOf(_start);
    }

    // WM_MOVING: writes the snapped place back into lParam.
    public void Moving(IntPtr lParam)
    {
        var now = _cursor();
        int width = _start.Right - _start.Left, height = _start.Bottom - _start.Top;
        double left = _start.Left + now.X - _grab.X, top = _start.Top + now.Y - _grab.Y;
        var free = new Win32.RECT { Left = (int)left, Top = (int)top, Right = (int)left + width, Bottom = (int)top + height };
        UseMonitorOf(free);

        double? guideX = null, guideY = null;
        if (!_isFree())
        {
            var here = new Rect(left, top, width, height);
            (left, guideX) = Snapping.Move(left, width, Across(here), Gap * _scale, Reach * _scale, _grid.NearestX, _autoGrid);
            (top, guideY) = Snapping.Move(top, height, Down(here), Gap * _scale, Reach * _scale, _grid.NearestY, _autoGrid);
        }
        _overlay!.SetGuides(List(guideX), List(guideY));
        var x = (int)Math.Round(left);
        var y = (int)Math.Round(top);
        Marshal.StructureToPtr(new Win32.RECT { Left = x, Top = y, Right = x + width, Bottom = y + height }, lParam, false);
    }

    // WM_SIZING: only the edges the user holds move.
    public void Sizing(int edge, IntPtr lParam)
    {
        var now = _cursor();
        int dx = now.X - _grab.X, dy = now.Y - _grab.Y;
        var r = _start;
        double? guideX = null, guideY = null;
        var here = new Rect(new Point(_start.Left, _start.Top), new Point(_start.Right, _start.Bottom));
        int SnapX(int x) => Snap(x, Across(here), _grid.NearestX, ref guideX);
        int SnapY(int y) => Snap(y, Down(here), _grid.NearestY, ref guideY);

        int minWidth = (int)(_fence.MinWidth * _scale), minHeight = (int)(_fence.MinHeight * _scale);
        if (LeftEdges.Contains(edge))
            r.Left = Math.Min(SnapX(_start.Left + dx), r.Right - minWidth);
        if (RightEdges.Contains(edge))
            r.Right = Math.Max(SnapX(_start.Right + dx), r.Left + minWidth);
        if (TopEdges.Contains(edge))
            r.Top = Math.Min(SnapY(_start.Top + dy), r.Bottom - minHeight);
        if (BottomEdges.Contains(edge))
            r.Bottom = Math.Max(SnapY(_start.Bottom + dy), r.Top + minHeight);
        _overlay!.SetGuides(List(guideX), List(guideY));
        Marshal.StructureToPtr(r, lParam, false);
    }

    // The dragged fence may have been sent to the bottom, under the lines.
    public void KeepLinesUnder() => _overlay?.SendToBottom();

    public void End() => _overlay?.FadeOut();

    private int Snap(int value, IEnumerable<Snapping.Other> others, Func<double, double> line, ref double? guide)
    {
        if (_isFree())
            return value;
        var result = Snapping.Edge(value, others, Gap * _scale, Reach * _scale, line);
        guide = result.Guide;
        return (int)Math.Round(result.Value);
    }

    private IEnumerable<Snapping.Other> Across(Rect r) =>
        _others.Select(o => new Snapping.Other(o.Left, o.Right, o.Top < r.Bottom && r.Top < o.Bottom));

    private IEnumerable<Snapping.Other> Down(Rect r) =>
        _others.Select(o => new Snapping.Other(o.Top, o.Bottom, o.Left < r.Right && r.Left < o.Right));

    private static double[] List(double? value) => value == null ? Array.Empty<double>() : new[] { value.Value };

    private static Rect Bounds(FenceWindow fence)
    {
        Win32.GetWindowRect(new WindowInteropHelper(fence).Handle, out var r);
        return new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    private void UseMonitorOf(Win32.RECT r)
    {
        var monitor = Win32.MonitorFromRect(ref r, Win32.MONITOR_DEFAULTTONEAREST);
        if (monitor == _monitor)
            return;
        _monitor = monitor;
        _grid = new DeskGrid(Win32.WorkArea(monitor), DeskGrid.Unit * _scale);
        _overlay ??= new GridOverlay();
        _overlay.ShowGrid(_grid, _scale);
    }
}

using System.Windows;

namespace DeskFences.Layout;

// The grid fences are placed on: cells of about 24 DIP, stretched a little so a whole number of
// them fits the work area. That way the last line is the edge of the screen, on both sides.
// Works in any unit, as long as the area and the unit use the same one.
public sealed class DeskGrid
{
    public const double Unit = 24;   // DIP

    public DeskGrid(Rect area, double unit)
    {
        Area = area;
        Columns = Math.Max(1, (int)Math.Round(area.Width / unit));
        Rows = Math.Max(1, (int)Math.Round(area.Height / unit));
        CellWidth = area.Width / Columns;
        CellHeight = area.Height / Rows;
    }

    public Rect Area { get; }
    public int Columns { get; }
    public int Rows { get; }
    public double CellWidth { get; }
    public double CellHeight { get; }

    public double NearestX(double x) => Area.Left + Math.Clamp(Math.Round((x - Area.Left) / CellWidth), 0, Columns) * CellWidth;
    public double NearestY(double y) => Area.Top + Math.Clamp(Math.Round((y - Area.Top) / CellHeight), 0, Rows) * CellHeight;
}

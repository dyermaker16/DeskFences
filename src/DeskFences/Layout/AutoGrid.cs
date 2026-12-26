using System.Windows;

namespace DeskFences.Layout;

// Auto grid: every fence starts and ends on a grid line, fences that are nearly in line become a
// column of equal width, and fences below each other close up to an even gap.
public static class AutoGrid
{
    private const double MinWidth = 160;
    private const double SimilarWidth = 0.85;   // widths this close become equal

    public sealed class Block<T>
    {
        public required T Fence { get; init; }
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }     // when open
        public double Span { get; set; }      // as wide as it is on the screen now: less when rolled up
        public double Height { get; set; }
        public double? Home { get; set; }     // where its column starts, kept while an open fence pushes it down

        public double Right => Left + Width;
        public double Bottom => Top + Height;
        public double Middle => Top + Height / 2;
    }

    // First step: left edges and widths. (Heights can depend on the width, so they come later.)
    // moved is the fence the user just dropped: roughly over a column, it joins it.
    public static void Columns<T>(IReadOnlyList<Block<T>> blocks, DeskGrid grid, Block<T>? moved = null)
    {
        if (moved != null)
        {
            var near = blocks.Where(b => b != moved).MinBy(b => Math.Abs(b.Left - moved.Left));
            if (near != null && Math.Abs(near.Left - moved.Left) <= Math.Min(near.Span, moved.Span) / 2)
                moved.Left = near.Left;
        }

        var rest = blocks.OrderBy(b => b.Left).ToList();
        while (rest.Count > 0)
        {
            var column = rest.TakeWhile(b => b.Left - rest[0].Left <= grid.CellWidth * 0.8).ToList();
            rest.RemoveRange(0, column.Count);
            var left = grid.NearestX(column.Average(b => b.Left));
            foreach (var block in column)
                block.Left = left;

            // Widest first: the ones about as wide as it take its width.
            var open = column.OrderByDescending(b => b.Width).ToList();
            while (open.Count > 0)
            {
                var widest = open[0].Width;
                var same = open.TakeWhile(b => b.Width >= widest * SimilarWidth).ToList();
                open.RemoveRange(0, same.Count);
                var width = grid.NearestX(left + widest) - left;
                while (width < MinWidth)
                    width += grid.CellWidth;
                foreach (var block in same)
                {
                    block.Width = width;
                    // Off the right side: the whole block moves in, still on a line.
                    if (block.Right > grid.Area.Right + 1)
                        block.Left = Math.Max(grid.Area.Left, grid.NearestX(grid.Area.Right - width));
                }
            }
        }
    }

    // Second step: in each column the fences follow each other with an even gap, from where the
    // column starts. A column further right moves down while an open fence covers its place.
    // moved is the fence the user just dropped, from is where it was; null when it was resized.
    public static void Stack<T>(IReadOnlyList<Block<T>> blocks, DeskGrid grid, double gap, Block<T>? moved = null,
        Point? from = null)
    {
        var placed = new List<Block<T>>();
        foreach (var column in blocks.GroupBy(b => Math.Round(b.Left)).OrderBy(c => c.Key))
        {
            var order = column.Where(b => b != moved).OrderBy(b => b.Top).ToList();
            var home = order.Count > 0 ? order.Min(b => b.Home ?? b.Top) : 0;
            if (moved != null && column.Contains(moved))
            {
                var next = order.FindIndex(b => GoesBefore(moved, b, from, grid));
                // Alone, or dropped well above the rest: the column starts there from now on.
                if (order.Count == 0 || (next == 0 && (from == null || moved.Bottom + 2 * grid.CellHeight < home)))
                    home = moved.Top;
                order.Insert(next < 0 ? order.Count : next, moved);
            }

            home = Math.Min(grid.NearestY(home), grid.Area.Bottom - grid.CellHeight);
            var top = home;
            foreach (var block in order)
            {
                block.Home = home;
                block.Top = top;
                // Each step moves it below one more fence, so this ends.
                while (placed.FirstOrDefault(b => Covers(b, block, gap)) is { } other)
                    block.Top = other.Bottom + gap;
                top = block.Bottom + gap;
            }
            placed.AddRange(order);
        }
    }

    // Like any list you can drag: on the way up the top edge has to pass the middle of the other
    // one, on the way down the bottom edge. From another column, the middles are compared.
    private static bool GoesBefore<T>(Block<T> moved, Block<T> other, Point? from, DeskGrid grid)
    {
        if (from is not { } was)
            return moved.Top <= other.Top;
        if (Math.Abs(was.X - moved.Left) > grid.CellWidth)
            return moved.Middle <= other.Middle + 1;
        return moved.Top < was.Y ? moved.Top < other.Middle : moved.Bottom < other.Middle;
    }

    private static bool Covers<T>(Block<T> a, Block<T> b, double gap) =>
        a.Left < b.Left + b.Span - 1 && b.Left < a.Left + a.Span - 1
        && a.Top < b.Bottom + gap - 0.5 && b.Top < a.Bottom + gap - 0.5;
}

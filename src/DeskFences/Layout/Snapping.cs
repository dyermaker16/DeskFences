namespace DeskFences.Layout;

// Where an edge or a whole fence lands on one axis while it is dragged: on another fence's edge if
// one is close, otherwise on the nearest grid line.
public static class Snapping
{
    // Another fence on this axis. Beside: next to us on this axis (they overlap on the other one),
    // so leaving the usual gap between the two makes sense.
    public readonly record struct Other(double Start, double End, bool Beside);

    // Guide: the line to light up because it lines up with another fence. Null on a plain grid line.
    public readonly record struct Result(double Value, double? Guide);

    // Moves a fence that keeps its size. Returns its new start. byStartOnly: only its left or top
    // side counts, as in auto grid, so it doesn't jump again when it is dropped.
    public static Result Move(double start, double size, IEnumerable<Other> others, double gap, double reach,
        Func<double, double> nearestLine, bool byStartOnly)
    {
        Result? best = null;
        void Try(double value, double guide)
        {
            var distance = Math.Abs(value - start);
            if (distance <= reach && (best == null || distance < Math.Abs(best.Value.Value - start) - 0.01))
                best = new Result(value, guide);
        }

        foreach (var other in others)
        {
            Try(other.Start, other.Start);               // same start
            if (!byStartOnly)
                Try(other.End - size, other.End);        // same end
            if (!other.Beside)
                continue;
            Try(other.End + gap, other.End + gap);       // right after it
            if (!byStartOnly)
                Try(other.Start - gap - size, other.Start - gap);   // right before it
        }
        if (best != null)
            return best.Value;

        // Whichever of the two sides is nearer to a line.
        double byStart = nearestLine(start), byEnd = nearestLine(start + size) - size;
        return new Result(byStartOnly || Math.Abs(byStart - start) <= Math.Abs(byEnd - start) ? byStart : byEnd, null);
    }

    // Moves one edge of a fence that is being resized.
    public static Result Edge(double edge, IEnumerable<Other> others, double gap, double reach,
        Func<double, double> nearestLine)
    {
        Result? best = null;
        foreach (var other in others)
        {
            var candidates = other.Beside
                ? new[] { other.Start, other.End, other.Start - gap, other.End + gap }
                : new[] { other.Start, other.End };
            foreach (var value in candidates)
            {
                var distance = Math.Abs(value - edge);
                if (distance <= reach && (best == null || distance < Math.Abs(best.Value.Value - edge) - 0.01))
                    best = new Result(value, value);
            }
        }
        return best ?? new Result(nearestLine(edge), null);
    }
}

namespace dsstats.shared.Builder;

public readonly record struct BuildCell(int X, int Y)
{
    public bool IsOnBoard => (uint)X < BuildGrid.Width && (uint)Y < BuildGrid.Height;
}

public readonly record struct MapPoint(int X, int Y);

/// <summary>Both teams use the same build diamond translated in map space.</summary>
public static class BuildGrid
{
    public const int Width = 29;
    public const int Height = 29;
    // The four edges are lines of constant x+y or y-x through the vertices
    // (0,17), (11,28), (28,11), (17,0) in team-local cells.
    private const int LongSide = 17;
    private const int FarEdge = 2 * (Width - 1) - LongSide;

    private static MapPoint Origin(int team) => team switch
    {
        1 => new(154, 146),
        2 => new(73, 65),
        _ => throw new ArgumentOutOfRangeException(nameof(team))
    };

    public static bool IsValid(BuildCell cell) => cell.IsOnBoard
        && cell.X + cell.Y is >= LongSide and <= FarEdge
        && Math.Abs(cell.Y - cell.X) <= LongSide;

    public static bool TryGetCell(int team, MapPoint point, out BuildCell cell)
    {
        if (team is 1 or 2)
        {
            var origin = Origin(team);
            cell = new(point.X - origin.X, point.Y - origin.Y);
            if (IsValid(cell)) return true;
        }
        cell = default;
        return false;
    }

    public static bool TryGetMapPosition(int team, BuildCell cell, out MapPoint point)
    {
        if (team is 1 or 2 && IsValid(cell))
        {
            var origin = Origin(team);
            point = new(origin.X + cell.X, origin.Y + cell.Y);
            return true;
        }
        point = default;
        return false;
    }

    public static BuildCell Mirror(BuildCell cell) => new(Width - 1 - cell.Y, Height - 1 - cell.X);

    // Rotate clockwise 45 degrees. The chart compresses its horizontal axis
    // by half and pads the edges of its 8 by 25 plot.
    public static (double X, double Y) Project(BuildCell cell)
    {
        double diagonal = Math.Sqrt(2);
        return (Math.Round(7.9 - (cell.X + cell.Y - LongSide) / (2 * diagonal), 2),
                Math.Round(0.5 + (cell.Y - cell.X + LongSide) / diagonal, 2));
    }
}

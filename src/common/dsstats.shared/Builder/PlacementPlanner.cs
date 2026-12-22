using Cell = dsstats.shared.Builder.SpawnBuilderFen.Cell;

namespace dsstats.shared.Builder;

public readonly record struct GridPoint(int X, int Y);
public readonly record struct PlacedUnit(BuilderUnitDefinition Definition, GridPoint Position, Cell SourceCell)
{
    public BuildCell Origin => new(
        Position.X + 11 - (Definition.Footprint % 2 == 0 ? Definition.Footprint - 1 : Definition.Footprint / 2),
        Position.Y + SpawnBuilderFen.Height - 1 - (Definition.Footprint % 2 == 0 ? 0 : Definition.Footprint / 2));
}
public readonly record struct Observation(BuilderUnitDefinition Definition, Cell Cell);
public sealed record PlacementPlan(List<PlacedUnit> Units, int FallbackCount, int UnplacedCount);

public static class PlacementPlanner
{
    private const int Side = SpawnBuilderFen.Width;
    private const int Middle = Side / 2;
    private const int SearchBudget = 1024;
    private static readonly Cell[] Directions =
        [new(1, 1), new(1, -1), new(-1, 1), new(-1, -1), new(1, 0), new(-1, 0), new(0, 1), new(0, -1)];

    public static PlacementPlan Place(BuilderRequest request)
    {
        List<Observation> source = [];
        foreach (var unit in request.Spawn.Units)
        {
            if (!BuilderUnitCatalog.TryGetUnit(request.Commander, unit.Name, out var definition)
                || unit.Positions is not { Count: >= 2 } positions)
            {
                continue;
            }

            for (var i = 0; i + 1 < positions.Count; i += 2)
            {
                if (SpawnBuilderFen.TryGetCell(request.Team, positions[i], positions[i + 1], out var cell))
                    source.Add(new(definition, cell));
            }
        }

        return Resolve(source, request.Mirror);
    }

    public static PlacementPlan Resolve(IEnumerable<Observation> source, bool mirror = false)
    {
        List<PlacedUnit> placed = [];
        int fallbackCount = 0, unplacedCount = 0;
        var layers = source.OrderBy(o => o.Definition.Layer)
            .ThenBy(o => o.Definition.Footprint)
            .ThenBy(o => o.Cell.X).ThenBy(o => o.Cell.Y)
            .ThenBy(o => o.Definition.Symbol)
            .GroupBy(o => o.Definition.Layer);
        foreach (var layer in layers)
        {
            Board board = new();
            List<Observation> pending = [];
            List<Choice> choices = [];
            foreach (var unit in layer)
            {
                int size = unit.Definition.Footprint;
                if (size % 2 == 0)
                {
                    choices.Add(new(unit));
                    continue;
                }

                var origin = new Cell(unit.Cell.X - size / 2, unit.Cell.Y - size / 2);
                if (board.Fits(origin, size))
                    Commit(unit, origin);
                else
                    pending.Add(unit);
            }

            foreach (var group in ConnectedGroups(choices))
            {
                var origins = new Search(group, board).Solve();
                for (int i = 0; i < group.Count; i++)
                {
                    if (origins[i] is { } origin)
                        Commit(group[i].Unit, origin);
                    else
                        pending.Add(group[i].Unit);
                }
            }

            foreach (var unit in pending.OrderByDescending(o => o.Definition.Footprint))
            {
                if (board.FindNearest(unit) is { } origin)
                {
                    Commit(unit, origin);
                    fallbackCount++;
                }
                else
                    unplacedCount++;
            }

            void Commit(Observation unit, Cell origin)
            {
                int size = unit.Definition.Footprint;
                board.Mark(origin, size, true);
                // Reflect the resolved square across x + y = 28, before converting
                // to the screen transform's coordinates relative to the top vertex.
                if (mirror)
                    origin = new(Side - size - origin.Y, Side - size - origin.X);

                int x = origin.X + (size % 2 == 0 ? size - 1 : size / 2);
                int y = origin.Y + (size % 2 == 0 ? 0 : size / 2);
                placed.Add(new(unit.Definition, new(x - 11, y - (Side - 1)), unit.Cell));
            }
        }

        return new(placed, fallbackCount, unplacedCount);
    }

    // All four squares contain the observation in their inner 2x2.
    public static Cell[] CandidateOrigins(Cell point, int size)
    {
        int x = point.X - size / 2, y = point.Y - size / 2;
        return [new(x, y), new(x, y + 1), new(x + 1, y), new(x + 1, y + 1)];
    }

    private sealed class Choice(Observation unit)
    {
        public Observation Unit => unit;
        public int Size => unit.Definition.Footprint;
        public Cell[] Origins { get; } = CandidateOrigins(unit.Cell, unit.Definition.Footprint);

        public bool HasRoom(Board board)
        {
            foreach (var origin in Origins)
                if (board.Fits(origin, Size)) return true;
            return false;
        }

        public int Cost(Cell origin)
        {
            // An even square is centered just below and left of this cell.
            int x = origin.X + Size / 2 - Middle;
            int y = origin.Y + Size / 2 - Middle;
            return AxisCost(x, y, unit.Cell.X - Middle) + AxisCost(y, x, unit.Cell.Y - Middle);
        }

        private static int AxisCost(int center, int other, int observed)
        {
            // Spawn coordinates usually round inward. These symmetric distance
            // pairs rounded outward in at least three staging/spawn matches in
            // the standard (non-TE) fixtures. This is a preference, never a veto.
            int distance = Math.Max(center, 1 - center);
            int cross = Math.Max(other, 1 - other);
            bool expectInward = (distance, cross) is not ((1, 4 or 5 or 11) or (2, 6 or 10 or 11 or 12) or (6, 7));
            bool roundedIn = observed == (center > 0 ? center - 1 : center);
            int mismatch = roundedIn == expectInward ? 0 : 4;
            // Where two centers predict the same observation, prefer the outer one.
            return mismatch + (center == observed + (observed >= 0 ? 1 : 0) ? 0 : 1);
        }
    }

    // Candidate envelopes extend size / 2 cells on either side of the observation.
    private static IEnumerable<List<Choice>> ConnectedGroups(List<Choice> choices)
    {
        var seen = new bool[choices.Count];
        for (int i = 0; i < choices.Count; i++)
        {
            if (seen[i]) continue;
            seen[i] = true;
            List<Choice> group = [choices[i]];
            for (int j = 0; j < group.Count; j++)
            {
                var current = group[j];
                var point = current.Unit.Cell;
                for (int k = i + 1; k < choices.Count; k++)
                {
                    if (seen[k]) continue;
                    var next = choices[k];
                    int reach = (current.Size + next.Size) / 2;
                    if (Math.Abs(point.X - next.Unit.Cell.X) > reach
                        || Math.Abs(point.Y - next.Unit.Cell.Y) > reach) continue;
                    seen[k] = true;
                    group.Add(next);
                }
            }
            yield return group;
        }
    }

    // Maximize placements within the observed cells first, then minimize rounding
    // cost. Each component has its own budget so one crowded area can't starve another.
    private sealed class Search(List<Choice> group, Board board)
    {
        private readonly Cell?[] current = new Cell?[group.Count];
        private readonly Cell?[] best = new Cell?[group.Count];
        private int bestCount;
        private int bestCost = int.MaxValue;
        private int budget = SearchBudget;

        public Cell?[] Solve()
        {
            Visit(0, 0);
            return best;
        }

        private void Visit(int count, int cost)
        {
            if (--budget < 0) return;
            if (count > bestCount || (count == bestCount && cost < bestCost))
            {
                current.CopyTo(best, 0);
                bestCount = count;
                bestCost = cost;
            }

            int selected = -1, fewest = int.MaxValue, possible = count, minimumCost = cost;
            for (int i = 0; i < group.Count; i++)
            {
                if (current[i].HasValue) continue;
                int available = 0, cheapest = int.MaxValue;
                foreach (var origin in group[i].Origins)
                {
                    if (!board.Fits(origin, group[i].Size)) continue;
                    available++;
                    cheapest = Math.Min(cheapest, group[i].Cost(origin));
                }
                if (available == 0) continue;
                possible++;
                minimumCost += cheapest;
                if (available < fewest)
                {
                    selected = i;
                    fewest = available;
                }
            }

            if (selected < 0 || possible < bestCount || (possible == bestCount && minimumCost >= bestCost)) return;
            var choice = group[selected];
            Span<(int Blocked, int Cost, int Index)> options = stackalloc (int, int, int)[4];
            int length = 0;
            for (int i = 0; i < choice.Origins.Length; i++)
            {
                var origin = choice.Origins[i];
                if (!board.Fits(origin, choice.Size)) continue;
                board.Mark(origin, choice.Size, true);
                int blocked = 0;
                for (int j = 0; j < group.Count; j++)
                {
                    if (j == selected || current[j].HasValue) continue;
                    if (!group[j].HasRoom(board)) blocked++;
                }
                board.Mark(origin, choice.Size, false);
                options[length++] = (blocked, choice.Cost(origin), i);
            }

            options[..length].Sort();
            foreach (var option in options[..length])
            {
                if (budget <= 0 || (bestCount == group.Count && bestCost == 0)) break;
                var origin = choice.Origins[option.Index];
                current[selected] = origin;
                board.Mark(origin, choice.Size, true);
                Visit(count + 1, cost + option.Cost);
                board.Mark(origin, choice.Size, false);
                current[selected] = null;
            }
        }
    }

    private sealed class Board
    {
        // Both teams have the same normalized diamond. Set bits are unavailable.
        private static readonly uint[] Boundary = CreateBoundary();
        private readonly uint[] rows = (uint[])Boundary.Clone();

        private static uint[] CreateBoundary()
        {
            var result = new uint[Side];
            for (int y = 0; y < Side; y++)
            for (int x = 0; x < Side; x++)
                if (!SpawnBuilderFen.IsValidCell(1, new(x, y))) result[y] |= 1u << x;
            return result;
        }

        public bool Fits(Cell origin, int size)
        {
            if (origin.X < 0 || origin.Y < 0 || origin.X + size > Side || origin.Y + size > Side) return false;
            uint mask = ((1u << size) - 1) << origin.X;
            for (int y = origin.Y; y < origin.Y + size; y++)
                if ((rows[y] & mask) != 0) return false;
            return true;
        }

        public void Mark(Cell origin, int size, bool occupied)
        {
            uint mask = ((1u << size) - 1) << origin.X;
            for (int y = origin.Y; y < origin.Y + size; y++)
                rows[y] = occupied ? rows[y] | mask : rows[y] & ~mask;
        }

        public Cell? FindNearest(Observation unit)
        {
            int size = unit.Definition.Footprint;
            var visited = new bool[Side * Side];
            Queue<Cell> queue = new();
            queue.Enqueue(unit.Cell);
            visited[unit.Cell.Y * Side + unit.Cell.X] = true;
            while (queue.TryDequeue(out var point))
            {
                var origin = new Cell(point.X - size / 2, point.Y - size / 2);
                if (Fits(origin, size)) return origin;
                foreach (var offset in Directions)
                {
                    var next = new Cell(point.X + offset.X, point.Y + offset.Y);
                    if ((uint)next.X >= Side || (uint)next.Y >= Side) continue;
                    int index = next.Y * Side + next.X;
                    if (visited[index]) continue;
                    visited[index] = true;
                    queue.Enqueue(next);
                }
            }
            return null;
        }
    }
}

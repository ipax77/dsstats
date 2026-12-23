using dsstats.shared.Units;

namespace dsstats.shared.Builder;

public readonly record struct ReportedPosition(MapPoint Map, BuildCell? Cell);

public sealed record FormationUnit(
    string RawName,
    int Count,
    ResolvedUnitRepresentation Unit,
    BuilderUnitDefinition? Placement,
    IReadOnlyList<ReportedPosition> Positions,
    bool IncompletePair)
{
    public bool HasPositionGaps => IncompletePair || Count != Positions.Count || Positions.Any(p => p.Cell is null);
}

/// <summary>Immutable observations. Planning and editing must never overwrite recorded positions.</summary>
public sealed class BuildFormation
{
    public Commander Commander { get; }
    public int Team { get; }
    public IReadOnlyList<FormationUnit> Units { get; }

    // A decoded DSF1 symbol selects a specific action even when its old label
    // (e.g. "Viking") would be ambiguous as a raw replay observation.
    public static BuildFormation FromBuilder(SpawnDto spawn, Commander commander, int team) =>
        new(spawn, commander, team, null, true);

    public BuildFormation(SpawnDto spawn, Commander commander, int team,
        IReadOnlyDictionary<string, ResolvedUnitRepresentation>? displayInfo = null)
        : this(spawn, commander, team, displayInfo, false) { }

    private BuildFormation(SpawnDto spawn, Commander commander, int team,
        IReadOnlyDictionary<string, ResolvedUnitRepresentation>? displayInfo, bool builder)
    {
        Commander = commander;
        Team = team;
        var units = new List<FormationUnit>(spawn.Units.Count);
        foreach (var group in spawn.Units)
        {
            BuilderUnitCatalog.TryGetUnit(commander, group.Name, out var placement);
            var name = builder && placement is not null ? placement.ReplayName ?? placement.Name : group.Name;
            var unit = displayInfo is not null && displayInfo.TryGetValue(name, out var resolved)
                ? resolved : UnitCatalog.Resolve(name, commander);
            if (unit.Ambiguous || !unit.IsKnown) placement = null;
            var positions = group.Positions;
            int length = positions?.Count ?? 0;
            var observations = new ReportedPosition[length / 2];
            for (int i = 0; i < observations.Length; i++)
            {
                MapPoint point = new(positions![2 * i], positions[2 * i + 1]);
                observations[i] = new(point, BuildGrid.TryGetCell(team, point, out var cell) ? cell : null);
            }
            units.Add(new(group.Name, group.Count, unit, placement, Array.AsReadOnly(observations), length % 2 != 0));
        }
        Units = units.AsReadOnly();
    }

    public IEnumerable<Observation> ForPlacement()
    {
        foreach (var unit in Units)
        {
            if (unit.Placement is not { } definition) continue;
            foreach (var position in unit.Positions)
                if (position.Cell is { } cell)
                    yield return new(definition, new(cell.X, cell.Y));
        }
    }
}

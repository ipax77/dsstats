using dsstats.builder;
using dsstats.shared;
using dsstats.shared.Builder;
using s2protocol.NET;
using Sc2DirectStrike.Parser;
using Commander = dsstats.shared.Commander;
using Cell = dsstats.shared.Builder.SpawnBuilderFen.Cell;

namespace dsstats.tests;

[TestClass]
public sealed class BuilderPlacementTests
{
    private static readonly BuilderUnitDefinition Marine = new("Marine", 'a', 'q', 1);
    private static readonly BuilderUnitDefinition Stalker = new("Stalker", 'b', 'w', 2);

    [TestMethod]
    public void ReconstructsSixAdjacentStalkersFromStagingPositions()
    {
        // Direct Strike (10060), player 3, wave 1. Staging centers were
        // (206,150), (206,152), (208,150), (210,150), (206,154), (206,156).
        var request = new BuilderRequest(Commander.Protoss, 1, new SpawnDto { Units = [
            new() { Name = "Stalker", Count = 6, Positions = [164,156, 164,158, 166,156, 167,156, 164,159, 164,161] }
        ] });

        var plan = PlacementPlanner.Place(request);
        Assert.AreEqual(0, plan.FallbackCount);
        Assert.AreEqual(0, plan.UnplacedCount);
        CollectionAssert.AreEquivalent(
            new GridPoint[] { new(-1,-19), new(-1,-17), new(1,-19), new(3,-19), new(-1,-15), new(-1,-13) },
            plan.Units.Select(u => u.Position).ToArray());
        AssertLegal(plan);
    }

    [TestMethod]
    [DataRow(2)]
    [DataRow(4)]
    public void EachInnerCellCanDescribeTheSameFullFootprint(int size)
    {
        // The surrounding Marines leave a single legal square. Each of the
        // four observations must reconstruct it, even when it straddles blocks.
        var definition = Stalker with { Footprint = (byte)size };
        List<Observation> ring = [];
        for (int i = 0; i < size; i++)
        {
            ring.Add(new(Marine, new(13 + i, 12)));
            ring.Add(new(Marine, new(13 + i, 13 + size)));
            ring.Add(new(Marine, new(12, 13 + i)));
            ring.Add(new(Marine, new(13 + size, 13 + i)));
        }

        for (int x = 12 + size / 2; x <= 13 + size / 2; x++)
        for (int y = 12 + size / 2; y <= 13 + size / 2; y++)
        {
            var plan = PlacementPlanner.Resolve([new(definition, new(x, y)), .. ring]);
            Assert.AreEqual(0, plan.FallbackCount);
            Assert.AreEqual(new GridPoint(1 + size, -15), plan.Units.Single(u => u.Definition == definition).Position);
            AssertLegal(plan);
        }
    }

    [TestMethod]
    public void SovereignBattlecruiserObservationAdmitsBothRecordedCenters()
    {
        // Direct Strike (11102), player 6. Spawn (87,79) maps to (14,14).
        // Build (94,38) and (93,37) imply lower-left cells (13,13) and (12,12).
        var origins = PlacementPlanner.CandidateOrigins(new(14, 14), 4);
        CollectionAssert.AreEquivalent(new Cell[] { new(12,12), new(13,12), new(12,13), new(13,13) }, origins);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(3)]
    [DataRow(5)]
    public void ReservesOddCenterBeforeEvenNeighbors(int size)
    {
        var fixedUnit = Marine with { Footprint = (byte)size };
        Observation[] observations = [
            new(Stalker, new(14 + size / 2 + 1, 14)),
            new(fixedUnit, new(14, 14)),
            new(Stalker with { IsAir = true }, new(14, 14))
        ];
        var plan = PlacementPlanner.Resolve(observations);
        Assert.AreEqual(new GridPoint(3, -14), plan.Units.Single(u => u.Definition == fixedUnit).Position);
        Assert.HasCount(3, plan.Units);
        Assert.AreEqual(0, plan.FallbackCount);
        AssertLegal(plan);
    }

    [TestMethod]
    public void EdgeObservationSurvivesAndInvalidObservationIsIgnored()
    {
        var request = new BuilderRequest(Commander.Protoss, 2, new SpawnDto { Units = [
            new() { Name = "Stalker", Count = 3, Positions = [84,93, 73,82, 73,93] }
        ] });
        var plan = PlacementPlanner.Place(request);
        Assert.HasCount(2, plan.Units);
        Assert.AreEqual(2, plan.FallbackCount);
        AssertLegal(plan);
    }

    [TestMethod]
    public void FullBoardTerminatesAndCountsUnplacedUnits()
    {
        List<Observation> full = [];
        for (int y = 0; y < SpawnBuilderFen.Height; y++)
        for (int x = 0; x < SpawnBuilderFen.Width; x++)
            if (SpawnBuilderFen.IsValidCell(1, new(x, y))) full.Add(new(Marine, new(x, y)));

        var plan = PlacementPlanner.Resolve([.. full, new(Stalker, new(14, 14))]);
        Assert.AreEqual(1, plan.UnplacedCount);
        Assert.HasCount(full.Count, plan.Units);
        AssertLegal(plan);
    }

    [TestMethod]
    public void ColossusUsesAirPlacementAndLegacyGroundFenStillDecodes()
    {
        var spawn = new SpawnDto { Units = [
            new() { Name = "Colossus", Count = 1, Positions = [85,72] },
            new() { Name = "Stalker", Count = 1, Positions = [85,72] }
        ] };
        var fen = SpawnBuilderFen.Encode(Commander.Protoss, 2, spawn);
        var decoded = SpawnBuilderFen.Decode(fen);
        var plan = PlacementPlanner.Place(new(Commander.Protoss, 2, decoded.Spawn));
        Assert.HasCount(2, plan.Units);
        Assert.IsTrue(plan.Units.Single(u => u.Definition.Name == "Colossus").Definition.IsAir);
        Assert.AreEqual(plan.Units[0].Position, plan.Units[1].Position);
        AssertLegal(plan);

        spawn.Units.RemoveAt(0);
        var legacy = SpawnBuilderFen.Encode(Commander.Protoss, 2, spawn).Replace('b', 'n');
        var restored = SpawnBuilderFen.Decode(legacy);
        Assert.IsTrue(restored.Spawn.Units.Any(u => u.Name == "Colossus"));
        Assert.AreEqual(legacy, SpawnBuilderFen.Encode(restored.Commander, restored.Team, restored.Spawn));
    }

    [TestMethod]
    public void EditorStillSerializesTheLowerLeftCell()
    {
        var editor = new SpawnBuildEditor(Commander.Protoss, 1);
        Assert.IsTrue(editor.Execute(new AddUnit(Stalker, new(13, 14)), out _));
        var spawn = editor.ToSpawn();
        CollectionAssert.AreEqual(new[] { 167, 160 }, spawn.Units.Single().Positions);
        var fen = SpawnBuilderFen.Encode(editor.Commander, editor.Team, spawn);
        var restored = SpawnBuildEditor.From(SpawnBuilderFen.Decode(fen));
        Assert.AreEqual(new BuildCell(13, 14), restored.Units.Single().Cell);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void MirrorReflectsResolvedSquaresAndProjectsTheirCentersOnce(int team)
    {
        int shift = team == 1 ? 81 : 0;
        var request = new BuilderRequest(Commander.Protoss, team, new SpawnDto { Units = [
            new() { Name = "Stalker", Count = 1, Positions = [87 + shift,79 + shift] }
        ] }, Preparation: new(ClearUnits: true));
        var direct = PlacementPlanner.Place(request).Units.Single();
        var mirrored = PlacementPlanner.Place(request with { Mirror = true }).Units.Single();
        Assert.AreEqual(new GridPoint(-11 - direct.Position.Y, -11 - direct.Position.X), mirrored.Position);
        var screen = new ScreenTransform(3 - team, 2560, 1440);
        var click = screen.Map(mirrored.Position, 2);
        Assert.AreEqual(click, screen.Map(new(mirrored.Position.X + 1, mirrored.Position.Y - 1), 4));
        var actions = BuildPlanner.CreateActions(request with { Mirror = true }, 2560, 1440);
        Assert.IsTrue(actions.Any(a => a.Kind == BuilderActionKind.Click && a.X == click.X && a.Y == click.Y));
    }

    [TestMethod]
    [DataRow("Direct Strike (711).SC2Replay")]
    [DataRow("Direct Strike TE (1914).SC2Replay")]
    public async Task ReplayWavesPreserveUnitsAcrossOrderFenAndMirror(string file)
    {
        var replay = await new ReplayDecoder().DecodeAsync(Path.Combine("testdata", file),
            DirectStrikeDecoderOptions.Create(), CancellationToken.None);
        Assert.IsNotNull(replay);
        var game = Sc2DirectStrikeParser.Parse(replay);
        int waves = 0;
        BuilderRequest? largest = null;
        int maxCount = 0;
        foreach (var player in game.Players)
        foreach (var wave in player.Spawns)
        {
            var commander = Enum.Parse<Commander>(player.Commander.ToString());
            var spawn = new SpawnDto();
            foreach (var group in wave.Units.GroupBy(u => u.Name))
            {
                if (!BuilderUnitCatalog.TryGetUnit(commander, group.Key, out _)) continue;
                spawn.Units.Add(new() { Name = group.Key, Count = group.Count(),
                    Positions = group.SelectMany(u => new[] { u.X, u.Y }).ToList() });
            }

            var request = new BuilderRequest(commander, player.TeamId, spawn);
            var plan = PlacementPlanner.Place(request);
            Assert.HasCount(spawn.Units.Sum(u => u.Count), plan.Units);
            if (plan.Units.Count > maxCount)
            {
                maxCount = plan.Units.Count;
                largest = request;
            }
            Assert.AreEqual(0, plan.FallbackCount);
            AssertLegal(plan);
            spawn.Units.Reverse();
            CollectionAssert.AreEqual(plan.Units, PlacementPlanner.Place(request).Units);
            var fen = SpawnBuilderFen.Decode(SpawnBuilderFen.Encode(commander, player.TeamId, spawn));
            CollectionAssert.AreEqual(plan.Units, PlacementPlanner.Place(request with { Spawn = fen.Spawn }).Units);
            var mirrored = PlacementPlanner.Place(request with { Mirror = true });
            AssertLegal(mirrored);
            CollectionAssert.AreEqual(plan.Units.Select(u => u with
            {
                Position = new(-11 - u.Position.Y, -11 - u.Position.X)
            }).ToArray(), mirrored.Units);
            waves++;
        }
        Assert.IsTrue(waves > 0);
        Assert.IsNotNull(largest);
        foreach (bool mirror in new[] { false, true })
        {
            var actions = BuildPlanner.CreateActions(largest with { Mirror = mirror }, 2560, 1440);
            int team = mirror ? 3 - largest.Team : largest.Team;
            int setupClicks = team == 1 ? 2 : 1;
            Assert.AreEqual(maxCount + setupClicks, actions.Count(a => a.Kind == BuilderActionKind.Click));
        }
    }

    private static void AssertLegal(PlacementPlan plan)
    {
        HashSet<(bool Air, int X, int Y)> occupied = [];
        foreach (var unit in plan.Units)
        {
            int size = unit.Definition.Footprint;
            int x = unit.Position.X + 11 - (size % 2 == 0 ? size - 1 : size / 2);
            int y = unit.Position.Y + 28 - (size % 2 == 0 ? 0 : size / 2);
            for (int i = x; i < x + size; i++)
            for (int j = y; j < y + size; j++)
            {
                Assert.IsTrue(SpawnBuilderFen.IsValidCell(1, new(i, j)));
                Assert.IsTrue(occupied.Add((unit.Definition.IsAir, i, j)));
            }
        }
    }
}

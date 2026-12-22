using dsstats.shared;
using dsstats.shared.Builder;
using dsstats.shared.Units;

namespace dsstats.tests;

[TestClass]
public sealed class UnitCatalogTests
{
    [TestMethod]
    [DataRow(Commander.Kerrigan, "HeroKerriganWaveUnit", "Kerrigan")]
    [DataRow(Commander.Nova, "HeroNovaWaveUnit", "Nova")]
    [DataRow(Commander.Zagara, "HeroZagaraWaveUnit", "Zagara")]
    [DataRow(Commander.Tychus, "TychusBlaze", "Blaze")]
    [DataRow(Commander.Tychus, "TychusNikara", "Nikara")]
    public void HeroAliasesShareVisualsAndStats(Commander commander, string current, string legacy)
    {
        var hero = UnitCatalog.Resolve(current, commander);
        Assert.AreEqual(hero, UnitCatalog.Resolve(legacy, commander));
        Assert.AreEqual(20, hero.Radius);
        Assert.AreEqual(ChartUnitSize.Hero, hero.ChartSize);
        Assert.IsTrue(UnitCatalog.TryGet(hero.Key, out var byKey));
        Assert.AreEqual(hero, byKey);
    }

    [TestMethod]
    public async Task OfflineProfilesAreScopedAndMissingValuesStayUnknown()
    {
        var service = new CatalogUnitLifeCostService();
        foreach (var unit in UnitCatalog.Units)
        {
            var profiles = await service.GetUnitLifeCosts(unit.Key.Commander);
            Assert.AreEqual(unit.Cost.HasValue, profiles.TryGetValue(unit.ProfileName, out var profile));
            Assert.AreEqual(unit.Life, profile?.Life);
            Assert.AreEqual(unit.Cost, profile?.Cost);
        }
        var nova = UnitCatalog.Resolve("HeroNovaWaveUnit", Commander.Nova);
        Assert.AreEqual(200, nova.Cost);
        Assert.AreEqual(250, nova.Life);
        Assert.AreEqual(80, UnitCatalog.Resolve("Stalker", Commander.Protoss).Shields);
        Assert.AreEqual(10, UnitCatalog.Resolve("HoloDecoy", Commander.Nova).Radius);
        Assert.IsNull(UnitCatalog.Resolve("HeroNovaWaveUnit", Commander.Horner).Cost);
        Assert.IsNull(UnitCatalog.Resolve("NovaDefensiveDroneUnit", Commander.Nova).Life);
        Assert.AreEqual("Shock Division", UnitCatalog.Resolve("SiegeTank", Commander.Mengsk).CanonicalName);
        Assert.AreEqual("Siege Tank", UnitCatalog.Resolve("SiegeTank", Commander.Terran).CanonicalName);
    }

    [TestMethod]
    [DataRow(1, 154, 146, 176.79037)]
    [DataRow(2, 73, 65, 62.23907)]
    public void GridMatchesOriginalChartAcrossBothDiamonds(int team, int x0, int y0, double offset)
    {
        int count = 0;
        for (int x = x0 - 1; x <= x0 + 29; x++)
        for (int y = y0 - 1; y <= y0 + 29; y++)
        {
            if (!BuildGrid.TryGetCell(team, new(x, y), out var cell)) continue;
            count++;
            Assert.IsTrue(BuildGrid.TryGetMapPosition(team, cell, out var roundTrip));
            Assert.AreEqual(new MapPoint(x, y), roundTrip);
            Assert.IsTrue(BuildGrid.IsValid(BuildGrid.Mirror(cell)));
            Assert.AreEqual(cell, BuildGrid.Mirror(BuildGrid.Mirror(cell)));
            // Original Razor component, retained as an independent reference.
            double angle = -Math.PI / 4;
            double rx = Math.Cos(angle) * (x - 128) - Math.Sin(angle) * (y - 120) + 128;
            double ry = Math.Sin(angle) * (x - 128) + Math.Cos(angle) * (y - 120) + 120;
            Assert.AreEqual((Math.Round(-(rx - offset) / 2 + 8 - .1, 2),
                Math.Round(ry - 107.97919 + .5, 2)), BuildGrid.Project(cell));
        }
        Assert.AreEqual(403, count);
        Assert.IsFalse(BuildGrid.TryGetCell(3, new(x0 + 14, y0 + 14), out _));
        Assert.IsFalse(BuildGrid.TryGetMapPosition(0, new(14, 14), out _));
        Assert.IsFalse(BuildGrid.TryGetCell(team, new(x0, y0), out _));
    }

    [TestMethod]
    [DataRow(Commander.Nova, 1, "HeroNovaWaveUnit", 175, 160, 21, 14)]
    [DataRow(Commander.Kerrigan, 2, "HeroKerriganWaveUnit", 90, 84, 17, 19)]
    public void HeroObservationsStayIndependentOfPlacement(Commander commander, int team, string name,
        int x, int y, int localX, int localY)
    {
        var spawn = new SpawnDto { Units = [new() { Name = name, Count = 1, Positions = [x, y] }] };
        var formation = new BuildFormation(spawn, commander, team);
        var hero = formation.Units.Single();
        Assert.AreEqual(2, hero.Placement!.Footprint);
        Assert.AreEqual(20, hero.Unit.Radius);
        PlacementPlanner.Resolve(formation.ForPlacement(), mirror: true);
        spawn.Units[0].Positions!.Clear();
        Assert.AreEqual(new BuildCell(localX, localY), hero.Positions.Single().Cell);
        Assert.AreEqual(new MapPoint(x, y), hero.Positions.Single().Map);
    }

    [TestMethod]
    public void EveryBuilderActionResolvesToItsExplicitFormWithoutGuessingReplayForms()
    {
        foreach (var commander in Enum.GetValues<Commander>())
        foreach (var action in BuilderUnitCatalog.GetUnits(commander))
        {
            var spawn = new SpawnDto { Units = [new() { Name = action.Name, Count = 1, Positions = [168, 160] }] };
            var decoded = BuildFormation.FromBuilder(spawn, commander, 1).Units.Single();
            Assert.AreEqual(action, decoded.Placement);
            Assert.IsTrue(decoded.Unit.IsKnown);
            Assert.IsFalse(decoded.Unit.Ambiguous);
            Assert.AreEqual(action.Name, decoded.RawName);
            var replay = new BuildFormation(spawn, commander, 1).Units.Single();
            if (replay.Unit.Ambiguous) Assert.IsNull(replay.Placement);
        }
    }

    [TestMethod]
    public void MissingUnknownAndAmbiguousObservationsSurviveWithoutFabricatedPlacements()
    {
        var spawn = new SpawnDto
        {
            Units =
            [
                new() { Name = "HornerDeimosVikingFighter", Count = 1, Positions = [168, 160] },
                new() { Name = "HornerDeimosVikingAssault", Count = 1, Positions = [168, 160] },
                new() { Name = "DeimosViking", Count = 1, Positions = [168, 160] },
                new() { Name = "FutureUnit", Count = 3, Positions = [168, 160, 0, 0, 7] },
                new() { Name = "HornerHellion", Count = 2 }
            ]
        };
        var formation = new BuildFormation(spawn, Commander.Horner, 1);
        Assert.AreEqual(8, formation.Units.Sum(group => group.Count));
        Assert.AreEqual(BuildLayer.Air, formation.Units[0].Placement!.Layer);
        Assert.AreEqual(BuildLayer.Ground, formation.Units[1].Placement!.Layer);
        Assert.IsTrue(formation.Units[2].Unit.Ambiguous);
        Assert.IsNull(formation.Units[2].Placement);
        Assert.AreEqual("FutureUnit", formation.Units[3].Unit.DisplayName);
        Assert.IsTrue(formation.Units[3].HasPositionGaps);
        Assert.IsNull(formation.Units[3].Positions[1].Cell);
        Assert.IsTrue(formation.Units[4].HasPositionGaps);
        Assert.AreEqual(2, formation.ForPlacement().Count());
    }
}

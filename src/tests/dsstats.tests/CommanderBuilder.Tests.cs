using dsstats.builder;
using dsstats.shared;
using dsstats.shared.Builder;

namespace dsstats.tests;

[TestClass]
public sealed class CommanderBuilderTests
{
    [TestMethod]
    [DataRow(Commander.Abathur, "VileRoach", 'q', 1, 2284, 1355)]
    [DataRow(Commander.Alarak, "SupplicantStarlight", 'q', 1, 2373, 1179)]
    [DataRow(Commander.Artanis, "DragoonStarlight", 'w', 2, 2106, 1179)]
    [DataRow(Commander.Dehaka, "DehakaHero", 'x', 2, 2462, 1355)]
    [DataRow(Commander.Fenix, "Kaldalis", 'q', 1, 2462, 1179)]
    [DataRow(Commander.Horner, "HornerAssaultGalleon", 'a', 4, 2373, 1267)]
    [DataRow(Commander.Karax, "SentinelStarlight", 'q', 1, 2284, 1179)]
    [DataRow(Commander.Kerrigan, "RaptorlingLightweight", 'q', 1, 2106, 1355)]
    [DataRow(Commander.Mengsk, "TrooperMengsk", 'q', 1, 2196, 1080)]
    [DataRow(Commander.Nova, "EliteMarine", 'q', 1, 2284, 1267)]
    [DataRow(Commander.Raynor, "RaynorHyperion", 'x', 5, 2106, 1267)]
    [DataRow(Commander.Stetmann, "GaryStetmann", 'a', 3, 2107, 1080)]
    [DataRow(Commander.Stukov, "StukovAleksander", 'c', 5, 2373, 1355)]
    [DataRow(Commander.Swann, "GoliathStarlight", 'w', 2, 2195, 1267)]
    [DataRow(Commander.Tychus, "TychusSam", 'w', 2, 2462, 1267)]
    [DataRow(Commander.Vorazun, "Centurion", 'q', 1, 2195, 1179)]
    [DataRow(Commander.Zagara, "SwarmlingLightweight", 'q', 1, 2195, 1355)]
    public void BothSidesUseExpectedPickerPlacementAndResearch(
        Commander commander, string raw, char key, int footprint, int x, int y)
    {
        var upgrade = BuilderUnitCatalog.GetUpgrades(commander).First(u => u.Card == BuilderCard.Main);
        foreach (int team in new[] { 1, 2 })
        {
            var spawn = new SpawnDto { Units = [Unit(raw, team)] };
            UpgradeDto[] upgrades = [new() { Name = upgrade.Name }];
            var fen = SpawnBuilderFen.Encode(commander, team, spawn, upgrades);
            var decoded = SpawnBuilderFen.Decode(fen);
            var editor = SpawnBuildEditor.From(decoded);
            Assert.AreEqual(fen, SpawnBuilderFen.Encode(commander, team, editor.ToSpawn(), decoded.Upgrades));
            Assert.AreEqual(footprint, (int)editor.Units.Single().Definition.Footprint);
            Assert.AreEqual(upgrade.Name, decoded.Upgrades.Single().Name);
            Assert.AreEqual(fen, SpawnBuilderFen.Mirror(SpawnBuilderFen.Mirror(fen)));
            foreach (bool mirror in new[] { false, true })
            {
                var request = new BuilderRequest(commander, team, spawn, upgrades, Mirror: mirror);
                var actions = Plan(request);
                CollectionAssert.AreEqual(actions, Plan(request with { Spawn = decoded.Spawn, Upgrades = decoded.Upgrades }));
                int target = mirror ? 3 - team : team;
                var clicks = actions.Where(a => a.Kind == BuilderActionKind.Click).ToArray();
                if (target == 1) Assert.AreEqual((x, y), (clicks[0].X, clicks[0].Y));
                else StringAssert.Contains(Keys(actions), $"ENEMY {commander.ToString().ToUpperInvariant()}");
                Assert.AreEqual(target == 1 ? 3 : 2, clicks.Length);
                int placement = actions.LastIndexOf(clicks[^1]);
                Assert.AreEqual((int)char.ToUpperInvariant(key), actions[placement - 1].KeyCode);
                Assert.AreEqual((int)char.ToUpperInvariant(upgrade.BuildKey), actions[^1].KeyCode);
                Assert.IsTrue(clicks.All(a => a.X is >= 0 and < 2560 && a.Y is >= 0 and < 1440));
            }
        }
    }

    [TestMethod]
    public void EveryCatalogSymbolRoundTrips()
    {
        var supported = Enum.GetValues<Commander>().Where(BuilderUnitCatalog.IsSupported).ToArray();
        Assert.HasCount(20, supported);
        foreach (var commander in supported)
        {
            var upgrades = BuilderUnitCatalog.GetUpgrades(commander);
            Assert.AreEqual(upgrades.Count, upgrades.DistinctBy(u => u.Symbol).Count());
            foreach (var definition in BuilderUnitCatalog.GetUnits(commander))
            {
                Assert.IsTrue(BuilderUnitCatalog.TryGetUnit(commander, definition.Symbol, out var found));
                Assert.AreEqual(definition, found);
                Assert.IsTrue(char.IsAsciiLetter(definition.Symbol));
            }
            var fen = SpawnBuilderFen.Encode(commander, 1, new SpawnDto(),
                upgrades.Select(u => new UpgradeDto { Name = u.Name }).ToArray());
            CollectionAssert.AreEqual(upgrades.Select(u => u.Name).ToArray(),
                SpawnBuilderFen.Decode(fen).Upgrades.Select(u => u.Name).ToArray());
        }
    }

    [TestMethod]
    [DataRow(Commander.Zeratul)]
    [DataRow(Commander.None)]
    [DataRow(Commander.Random)]
    public void RejectsExcludedCommanderOnOtherwiseValidBoard(Commander excluded)
    {
        var fen = SpawnBuilderFen.Encode(Commander.Abathur, 1, new() { Units = [Unit("VileRoach")] });
        Assert.IsFalse(SpawnBuilderFen.TryDecode(fen.Replace("DSF1 10 ", $"DSF1 {(int)excluded} "), out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpawnBuildEditor(excluded, 1));
        Assert.Throws<BuilderValidationException>(() => Plan(Request(excluded, "VileRoach")));
    }

    [TestMethod]
    public void VikingFormsShareAKeyButNotALayerAndResetTheToggle()
    {
        var request = Request(Commander.Horner, "HornerDeimosVikingFighter", "HornerDeimosVikingAssault");
        var fen = SpawnBuilderFen.Encode(request.Commander, 1, request.Spawn);
        Assert.HasCount(2, SpawnBuilderFen.Decode(fen).Spawn.Units);
        Assert.HasCount(2, Plan(request).Where(a => a.Kind == BuilderActionKind.RightClick).ToArray());
        Assert.Throws<BuilderValidationException>(() => Plan(Request(Commander.Horner, "Deimos Viking")));
    }

    [TestMethod]
    public void ColossusPlaneCanShareACellButThreeSymbolsCannotBeExported()
    {
        var request = Request(Commander.Zagara, "InfestedAbomination", "SwarmlingLightweight");
        var fen = SpawnBuilderFen.Encode(request.Commander, 1, request.Spawn);
        var editor = SpawnBuildEditor.From(SpawnBuilderFen.Decode(fen));
        Assert.HasCount(2, editor.Units.Select(u => u.Layer).Distinct().ToArray());
        request.Spawn.Units.Add(Unit("Scourge"));
        Assert.HasCount(3, PlacementPlanner.Place(request).Units);
        Assert.Throws<BuilderValidationException>(() => SpawnBuilderFen.Encode(request.Commander, 1, request.Spawn));
    }

    [TestMethod]
    public void CombinedResearchIsPurchasedOnceAndMissingLevelsFailBeforeInput()
    {
        var request = Request(Commander.Nova, "EliteMarine") with
        {
            Upgrades = [new() { Name = "TerranVehicleWeaponsLevel1" }, new() { Name = "TerranShipWeaponsLevel1" }]
        };
        var fen = SpawnBuilderFen.Encode(request.Commander, 1, request.Spawn, request.Upgrades);
        Assert.HasCount(1, SpawnBuilderFen.Decode(fen).Upgrades);
        StringAssert.EndsWith(Keys(Plan(request)), "Q1D");
        var invalid = request with { Mirror = true, Upgrades = [new() { Name = "TerranShipWeaponsLevel2" }] };
        var first = Request(Commander.Terran, "Marine") with { Preparation = new(ClearUnits: true) };
        Assert.Throws<BuilderValidationException>(() => BuildPlanner.CreateBatch([first, invalid], 2560, 1440));
        var batch = BuildPlanner.CreateBatch([first, invalid with { Upgrades = [] }], 2560, 1440);
        StringAssert.Contains(Keys(batch), "ENEMY NOVA");
        StringAssert.EndsWith(Keys(batch), "CLEAR BATTLE");
    }

    [TestMethod]
    public void SpecialCardsMorphsAndFiveLevelsUseTheirOwnKeys()
    {
        StringAssert.EndsWith(Keys(Plan(Request(Commander.Fenix, "Kaldalis"))), "Q1XQ1Q");
        StringAssert.EndsWith(Keys(Plan(Request(Commander.Mengsk, "TrooperMengskAA"))), "QQ1C1Q");
        var hero = Request(Commander.Dehaka, "DehakaHero") with { Upgrades = [new() { Name = "DehakaJumpLevel1" }] };
        StringAssert.EndsWith(Keys(Plan(hero)), "Q1X1Q1XQ");
        var outlaw = Request(Commander.Tychus, "TychusSam") with
        {
            Upgrades = Enumerable.Range(1, 5).Select(level => new UpgradeDto { Name = $"TychusAttacksLevel{level}" }).ToArray()
        };
        StringAssert.EndsWith(Keys(Plan(outlaw)), "QW1AAAAA");
    }

    [TestMethod]
    [DataRow("TychusTychus", "nopq", 'Q')]
    [DataRow("TychusSam", "rstu", 'W')]
    [DataRow("TychusSirius", "vwxy", 'E')]
    [DataRow("TychusCannonball", "DEFG", 'S')]
    [DataRow("TychusVega", "LMNO", 'Z')]
    [DataRow("TychusNux", "PQRS", 'X')]
    [DataRow("TychusNikara", "TUVW", 'C')]
    public void OutlawGearUsesThePlacedUnitThenReturnsToWorkerResearch(string name, string symbols, char placement)
    {
        var plain = Request(Commander.Tychus, name);
        plain.Spawn.Units.Single().Positions = [162, 160]; // Clear of the worker.
        var fen = SpawnBuilderFen.Encode(plain.Commander, 1, plain.Spawn) + "a" + symbols + "bk";
        var decoded = SpawnBuilderFen.Decode(fen);
        var editor = SpawnBuildEditor.From(decoded);
        Assert.AreEqual(fen, SpawnBuilderFen.Encode(plain.Commander, 1, editor.ToSpawn(), decoded.Upgrades));
        Assert.AreEqual(fen, SpawnBuilderFen.Mirror(SpawnBuilderFen.Mirror(fen)));
        foreach (bool mirror in new[] { false, true })
        {
            int worker = mirror ? 2 : 1;
            var request = plain with { Mirror = mirror, Upgrades = decoded.Upgrades };
            var actions = Plan(request);
            CollectionAssert.AreEqual(actions, Plan(request with { Spawn = decoded.Spawn }));
            StringAssert.EndsWith(Keys(actions), $"Q{placement}{worker}ASDV{worker}Q{worker}AAD");
            var clicks = actions.Where(a => a.Kind == BuilderActionKind.Click).ToArray();
            Assert.AreEqual((clicks[^2].X, clicks[^2].Y), (clicks[^1].X, clicks[^1].Y));
            int selection = actions.LastIndexOf(clicks[^1]);
            Assert.IsTrue(actions[selection].DelayMs >= 2500);
            Assert.IsTrue(actions.Skip(selection + 1).Take(4).All(a => a.DelayMs >= 300));
            Assert.AreEqual("ASDV", Keys(actions.Skip(selection + 1).Take(4)));
            var skipped = Plan(request with { Upgrades = [] });
            StringAssert.EndsWith(Keys(skipped), $"Q{placement}");
            Assert.IsFalse(skipped.Any(a => a.DelayMs >= 2500));
        }
    }

    [TestMethod]
    [DataRow(2560, 1440, false)]
    [DataRow(1920, 1080, false)]
    [DataRow(2560, 1440, true)]
    [DataRow(1920, 1080, true)]
    public void OutlawsLandTogetherAndReturnToTheirPlannedPositions(int width, int height, bool mirror)
    {
        var request = Request(Commander.Tychus, "TychusBlaze", "TychusCannonball", "TychusRattlesnake");
        request.Spawn.Units[0].Positions = [162, 160];
        request.Spawn.Units[2].Positions = [174, 160];
        request = request with { Mirror = mirror, Upgrades = [
            new() { Name = "TychusBlazeHighCapacityContainers" },
            new() { Name = "TychusCannonballCriticalResponseSystem" },
            new() { Name = "TychusRattlesnakeSecretStashStimpack" }] };
        var actions = BuildPlanner.CreateActions(request, width, height);
        var clicks = actions.Where(a => a.Kind == BuilderActionKind.Click).TakeLast(7).ToArray();
        Assert.HasCount(1, actions.Where(a => a.DelayMs >= 2500).ToArray());
        Assert.IsTrue(clicks[3].DelayMs >= 2500);
        Assert.AreEqual((clicks[0].X, clicks[0].Y), (clicks[3].X, clicks[3].Y));
        Assert.AreEqual((clicks[1].X, clicks[1].Y), (clicks[4].X, clicks[4].Y));
        Assert.AreEqual((clicks[2].X, clicks[2].Y), (clicks[6].X, clicks[6].Y));
        Assert.HasCount(3, clicks.Take(3).Select(c => (c.X, c.Y)).Distinct().ToArray());
        var screen = new ScreenTransform(mirror ? 2 : 1, width, height);
        Assert.IsFalse(screen.WorkerObscures(new(clicks[1].X, clicks[1].Y), 0));
        var center = PlacementPlanner.Place(request).Units.Single(u => u.Definition.BuildKey == 's');
        Assert.AreEqual(screen.Map(center.Position, 2), new PixelPoint(clicks[5].X, clicks[5].Y));
        StringAssert.EndsWith(Keys(actions), mirror ? "QASD2ASTD2Q" : "QASD1ASTD1Q");
    }

    [TestMethod]
    [DataRow(1, false)]
    [DataRow(1, true)]
    [DataRow(2, false)]
    [DataRow(2, true)]
    public void NuxGetsAllGearBeforeRepositioningUnderWorker(int team, bool mirror)
    {
        var spawn = new SpawnDto { Units = [Unit("TychusNux", team)] };
        var fen = SpawnBuilderFen.Encode(Commander.Tychus, team, spawn) + "PQRS";
        var decoded = SpawnBuilderFen.Decode(fen);
        var request = new BuilderRequest(Commander.Tychus, team, decoded.Spawn, decoded.Upgrades, Mirror: mirror);
        int worker = mirror ? 3 - team : team;
        var actions = Plan(request);
        StringAssert.EndsWith(Keys(actions), $"QX{worker}ASDVT{worker}Q");
        var clicks = actions.Where(a => a.Kind == BuilderActionKind.Click).TakeLast(3).ToArray();
        Assert.AreEqual((clicks[0].X, clicks[0].Y), (clicks[1].X, clicks[1].Y));
        Assert.IsTrue(clicks[1].DelayMs >= 2500);
        Assert.AreNotEqual((clicks[1].X, clicks[1].Y), (clicks[2].X, clicks[2].Y));
        var move = actions[^4];
        Assert.AreEqual(BuilderActionKind.Move, move.Kind);
        Assert.AreEqual((clicks[2].X, clicks[2].Y), (move.X, move.Y));
        var plain = Plan(request with { Upgrades = [] });
        StringAssert.EndsWith(Keys(plain), "QX");
        Assert.AreEqual((plain[^1].X, plain[^1].Y), (move.X, move.Y));
    }

    [TestMethod]
    [DataRow(false, 2560, 1440, 2373, 1179)]
    [DataRow(true, 1920, 1080, 1779, 884)]
    public void BlazeSkipsEmptySlotAndRattlesnakeClicksHammerMunitions(bool mirror, int width, int height, int x, int y)
    {
        int worker = mirror ? 2 : 1;
        var blaze = Request(Commander.Tychus, "TychusBlaze");
        blaze.Spawn.Units.Single().Positions = [162, 160];
        string fen = SpawnBuilderFen.Encode(blaze.Commander, 1, blaze.Spawn);
        Assert.IsFalse(SpawnBuilderFen.TryDecode(fen + "B", out _));
        var equipped = SpawnBuilderFen.Decode(fen + "zAC");
        StringAssert.EndsWith(Keys(Plan(blaze with { Upgrades = equipped.Upgrades, Mirror = mirror })),
            $"QA{worker}ASV{worker}Q");

        var snake = Request(Commander.Tychus, "TychusRattlesnake");
        snake.Spawn.Units.Single().Positions = [174, 160];
        var upgrades = SpawnBuilderFen.Decode(SpawnBuilderFen.Encode(snake.Commander, 1, snake.Spawn) + "HIJK").Upgrades;
        var actions = BuildPlanner.CreateActions(snake with { Upgrades = upgrades, Mirror = mirror }, width, height);
        StringAssert.EndsWith(Keys(actions), $"QD{worker}ASD{worker}Q");
        Assert.AreEqual(BuilderActionKind.Move, actions[^4].Kind);
        Assert.AreEqual(BuilderActionKind.Click, actions[^3].Kind);
        Assert.AreEqual((x, y), (actions[^3].X, actions[^3].Y));
    }

    [TestMethod]
    public void GearRequiresExactlyOneMatchingOutlawBeforeEitherSideStarts()
    {
        var first = Request(Commander.Terran, "Marine") with { Preparation = new(ClearUnits: true) };
        var sam = Request(Commander.Tychus, "TychusSam") with
        {
            Mirror = true, Upgrades = [new() { Name = "TychusSamProcyonShadeSuit" }]
        };
        StringAssert.EndsWith(Keys(Plan(sam)), "QW2DT2Q");
        foreach (var other in new[] { Request(Commander.Tychus, "TychusSirius"),
            Request(Commander.Tychus, "TychusSam", "Crooked Sam") })
        {
            var error = Assert.Throws<BuilderValidationException>(() =>
                BuildPlanner.CreateBatch([first, sam with { Spawn = other.Spawn }], 2560, 1440));
            StringAssert.Contains(error.Message, "exactly one Crooked Sam");
        }
    }

    [TestMethod]
    [DataRow("FenixFlyer", 'V', false)]
    [DataRow("FenixFlyer", 'V', true)]
    [DataRow("FenixWalker", 'C', false)]
    [DataRow("FenixWalker", 'C', true)]
    public void FenixSelectsPraetorThenTargetsTheRequestedSuit(string name, char key, bool mirror)
    {
        var request = Request(Commander.Fenix, name) with { Mirror = mirror };
        var actions = Plan(request);
        int team = mirror ? 2 : 1;
        StringAssert.EndsWith(Keys(actions), $"QR{team}{key}{team}Q");
        var clicks = actions.Where(a => a.Kind == BuilderActionKind.Click).ToArray();
        var placement = clicks[^3];
        var selection = clicks[^2];
        var target = clicks[^1];
        Assert.AreEqual((placement.X, placement.Y), (selection.X, selection.Y));
        Assert.AreEqual((int)key, actions[actions.LastIndexOf(selection) + 1].KeyCode);
        var unit = PlacementPlanner.Place(request).Units.Single();
        var destination = new ScreenTransform(team, 2560, 1440).Map(unit.Position, 2);
        Assert.AreEqual(destination, new PixelPoint(target.X, target.Y));
        Assert.AreEqual(key == 'V', (placement.X, placement.Y) == (target.X, target.Y));
        var decoded = SpawnBuilderFen.Decode(SpawnBuilderFen.Encode(request.Commander, 1, request.Spawn));
        CollectionAssert.AreEqual(actions, Plan(request with { Spawn = decoded.Spawn }));
    }

    [TestMethod]
    [DataRow(1, false)]
    [DataRow(1, true)]
    [DataRow(2, false)]
    [DataRow(2, true)]
    public void MengskStagesTroopersOutsideWarhoundTargets(int team, bool mirror)
    {
        int shift = team == 1 ? 81 : 0;
        var spawn = new SpawnDto { Units = [
            Unit("TrooperMengskFlamethrower", team),
            new() { Name = "WarHound", Count = 2,
                Positions = [84 + shift, 79 + shift, 81 + shift, 79 + shift] }
        ] };
        var request = new BuilderRequest(Commander.Mengsk, team, spawn, Mirror: mirror);
        var actions = Plan(request);
        int targetTeam = mirror ? 3 - team : team;
        var screen = new ScreenTransform(targetTeam, 2560, 1440);
        var pending = PlacementPlanner.Place(request).Units.Where(u => u.Definition.Name == "Warhound").ToList();
        HashSet<PixelPoint> occupied = [];
        for (int i = 0; i < actions.Count; i++)
        {
            if (actions[i].Kind != BuilderActionKind.Key || actions[i].KeyCode != 'V') continue;
            var source = actions[i - 3];
            var selection = actions[i - 1];
            var destination = actions[i + 2];
            Assert.AreEqual(BuilderActionKind.Click, source.Kind);
            Assert.AreEqual(BuilderActionKind.Click, selection.Kind);
            Assert.AreEqual((source.X, source.Y), (selection.X, selection.Y));
            Assert.AreEqual(BuilderActionKind.Move, actions[i + 1].Kind);
            Assert.AreEqual(BuilderActionKind.Click, destination.Kind);
            Assert.AreEqual((destination.X, destination.Y), (actions[i + 1].X, actions[i + 1].Y));
            var target = pending.Single(u => screen.Map(u.Position, 2) == new PixelPoint(destination.X, destination.Y));
            pending.Remove(target);
            for (int dx = -1; dx <= 0; dx++)
            for (int dy = 0; dy <= 1; dy++)
                occupied.Add(screen.Map(new(target.Position.X + dx, target.Position.Y + dy), 1));
            Assert.IsFalse(occupied.Contains(new(source.X, source.Y)));
            Assert.AreNotEqual((destination.X, destination.Y), (source.X, source.Y));
        }
        Assert.IsEmpty(pending);
        var fen = SpawnBuilderFen.Decode(SpawnBuilderFen.Encode(request.Commander, team, spawn));
        CollectionAssert.AreEqual(actions, Plan(request with { Spawn = fen.Spawn }));
    }

    [TestMethod]
    [DataRow(false, 2560, 1440, 90)]
    [DataRow(true, 1920, 1080, 67)]
    public void DroneHangarSelectsTheHullThenPressesD(bool mirror, int width, int height, int offset)
    {
        var request = Request(Commander.Horner, "HornerAssaultGalleonUpgraded") with { Mirror = mirror };
        var actions = BuildPlanner.CreateActions(request, width, height);
        StringAssert.EndsWith(Keys(actions), mirror ? "QA2D2Q" : "QA1D1Q");
        var clicks = actions.Where(a => a.Kind == BuilderActionKind.Click).ToArray();
        Assert.AreEqual(clicks[^2].X, clicks[^1].X);
        Assert.AreEqual(clicks[^2].Y - offset, clicks[^1].Y);
        var plain = Plan(Request(Commander.Horner, "HornerAssaultGalleon"));
        StringAssert.EndsWith(Keys(plain), "QA");
    }

    [TestMethod]
    public void InvalidSpawnsAndDataLossAreReported()
    {
        Assert.Throws<BuilderValidationException>(() => Plan(Request(Commander.Fenix, "FenixFlyer", "FenixWalker")));
        Assert.Throws<BuilderValidationException>(() => Plan(Request(Commander.Fenix, "Probius")));
        Assert.Throws<BuilderValidationException>(() => Plan(Request(Commander.Swann, "Unmapped")));
        var request = Request(Commander.Stetmann, "GaryStetmann", "InterceptorStetmann", "Mecha Broodling");
        BuilderValidation.ValidateSpawn(request.Commander, request.Team, request.Spawn);
        Assert.HasCount(1, PlacementPlanner.Place(request).Units);
        request.Spawn.Units[0].Positions = [1, 2];
        Assert.Throws<BuilderValidationException>(() => Plan(request));
        var duplicate = Request(Commander.Abathur, "VileRoach", "VileRoach");
        Assert.Throws<BuilderValidationException>(() => SpawnBuilderFen.Encode(duplicate.Commander, 1, duplicate.Spawn));
    }

    private static UnitDto Unit(string name, int team = 1) =>
        new() { Name = name, Count = 1, Positions = team == 1 ? [168, 160] : [87, 79] };

    private static BuilderRequest Request(Commander commander, params string[] units) =>
        new(commander, 1, new() { Units = units.Select(name => Unit(name)).ToList() });

    private static List<BuilderAction> Plan(BuilderRequest request) => BuildPlanner.CreateActions(request, 2560, 1440);

    private static string Keys(IEnumerable<BuilderAction> actions) =>
        new(actions.Where(a => a.Kind == BuilderActionKind.Key && a.KeyCode >= 32).Select(a => (char)a.KeyCode).ToArray());
}

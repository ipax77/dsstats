using dsstats.api.Controllers;
using dsstats.api.Services;
using dsstats.db;
using dsstats.db.UnitModels;
using dsstats.dbServices;
using dsstats.dbServices.Builds;
using dsstats.shared;
using dsstats.shared.Interfaces;
using dsstats.shared.UpgradeImpact;
using dsstats.weblib.Builds;
using dsstats.weblib.UpgradeImpact;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Frozen;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Moq;

namespace dsstats.tests;

public sealed partial class BuildsServiceTests
{
    private static readonly ImpactUnit Marine = new(1, Commander.Terran, "Marine", 45, 0, 0, 0,
        DsUnitType.Light, WeaponTarget.Ground,
        [new ImpactWeapon(1, "Rifle", 1, WeaponTarget.Ground, 6, 1, []) { IntervalSeconds = 0.61m }])
        { Cost = 50, UpgradeNames = ["Combat Shield", "Stimpack"] };
    private static readonly ImpactUnit Hydra = new(2, Commander.Zerg, "Hydralisk", 90, 0, 0, 0,
        DsUnitType.Light, WeaponTarget.Ground,
        [new ImpactWeapon(2, "Spines", 1, WeaponTarget.Ground, 12, 1, []) { IntervalSeconds = 0.59m }])
        { Cost = 100 };

    [TestMethod]
    public async Task PrioritiesGroupWeaponLevelsAndRankByPointsInsteadOfChangedCounts()
    {
        var a = new PriorityRoster([Hydra with { Name = "Zergling", Life = 35 },
            Hydra with { Id = 3, Name = "Roach", Life = 203 }]);
        var b = new PriorityRoster([Marine, Marine with { Id = 4, Name = "Hellion", UpgradeNames = [],
            Weapons = [Marine.Weapons[0] with { Damage = 11 }] }]);
        var model = new PriorityScoring(a, b);
        var totals = new PriorityScores();
        var left = a.Observe([new("ZergGroundArmorsLevel1", 350)], 300);
        var right = b.Observe([new("TerranInfantryWeaponsLevel1", 350)], 300);
        void Sample(int index, int weapon, int count, int armor = 0)
        {
            var units = new Dictionary<ArmyUnit, double> { [new(index, "")] = 4 };
            model.Score(totals, units, units, a.Apply(left, new() { ["Ground Armor"] = armor }),
                b.Apply(right, new() { ["Infantry Weapons"] = weapon }), count);
        }
        Sample(0, 0, 35); // 6 → 7
        Sample(0, 1, 35); // 5 → 6
        Sample(0, 2, 30); // 5 → 5
        Sample(1, 0, 85); // 19 → 21
        Sample(0, 1, 5, 1);
        var row = totals.Result(null, a, b).Rankings.Single(r => r.Name == "Ground Armor");
        var step = row.Levels[0];
        Assert.AreEqual(2, step.Contributions.Length);
        Assert.AreEqual("Marine", step.Contributions[0].Attacker);
        Assert.AreEqual(100 * (35d / 6 + 35d / 5) / 185, step.Contributions[0].Points, 1e-9);
        Assert.AreEqual(100 * 85d * 2 / 19 / 185, step.Contributions[1].Points, 1e-9);
        Assert.AreEqual(step.Percent, step.Contributions.Sum(c => c.Points), 1e-9);
        Assert.AreEqual(2, row.Contributions.Length);
        Assert.AreEqual(row.Percent, row.Contributions.Sum(c => c.Points), 1e-9);
        Assert.AreEqual(step.Contributions[1].Points * 185 / 190, row.Contributions[1].Points, 1e-9);
        var variants = step.Changes.Where(c => c.Attacker == "Marine").OrderBy(c => c.Before).ToArray();
        Assert.AreEqual(2, variants.Length);
        Assert.AreEqual(1, variants[0].Conditions.Single().Levels.Weapons);
        Assert.AreEqual(0, variants[1].Conditions.Single().Levels.Weapons);
        Assert.IsTrue(variants.All(c => c.Comparable == 100 && c.Changed == 35));

        var mock = new Mock<IBuildsService>();
        mock.Setup(x => x.GetUpgradePriorities(It.IsAny<UpgradePriorityRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UpgradePriorityResult { Rankings = [row] });
        var html = await RenderPriorities(mock.Object);
        Assert.AreEqual(1, html.Split("Marine → Zergling").Length - 1);
        Assert.IsTrue(html.IndexOf("Marine → Zergling", StringComparison.Ordinal) < html.IndexOf("Hellion → Roach", StringComparison.Ordinal));
        StringAssert.Contains(html, "Contribution to");
        StringAssert.Contains(html, " pp");
        Assert.IsFalse(html.Contains("5 → 6 volleys"));
    }

    [TestMethod]
    public void PrioritiesCountPairsAcrossDaysAndReproduceTheSelectedConditions()
    {
        var adept = Hydra with
        {
            Commander = Commander.Protoss, Name = "Adept", Id = 10,
            Weapons = [new ImpactWeapon(10, "Glaive Cannon", 1, WeaponTarget.Ground, 10, 1,
                [new(DsUnitType.Light, 22, 2)]) { IntervalSeconds = 1.61m }]
        };
        var stalker = adept with
        {
            Id = 11, Name = "Stalker",
            Weapons = [new ImpactWeapon(11, "Particle Disruptors", 1, WeaponTarget.Ground, 13, 1,
                [new(DsUnitType.Armored, 18, 2)]) { IntervalSeconds = 1.34m }]
        };
        var marauder = Marine with { Id = 12, Name = "Marauder", Life = 125, Armor = 1, Attributes = DsUnitType.Armored };
        var a = new PriorityRoster([adept, stalker]);
        var b = new PriorityRoster([Marine, marauder]);
        var scoring = new PriorityScoring(a, b);
        var left = a.Observe([new("ProtossGroundWeaponsLevel1", 350)], 300).ToCharArray();
        var right = b.Observe([new("ShieldWall", 375)], 300);
        ArmyUnit first = new(0, ""), second = new(1, "");
        var army = new Dictionary<ArmyUnit, double> { [first] = 4, [second] = 7 };
        var totals = new PriorityScores();
        scoring.Score(totals, army, army, left, right.ToCharArray(), 150);
        var next = new PriorityScores();
        scoring.Score(next, army, army, left, b.Apply(right, new() { ["Combat Shield"] = 1 }), 50);
        scoring.Score(next, new() { [second] = 3 }, new() { [second] = 5 }, left, right.ToCharArray(), 800);
        totals.Merge(JsonSerializer.Deserialize<PriorityScores>(JsonSerializer.Serialize(next))!);
        UpgradeGain Step(PriorityScores s) => s.Result(null, a, b).Rankings.Single(r => r.Name == "Ground Weapons").Levels[0];
        var step = Step(totals);
        Assert.AreEqual((1000, 1000), (step.Samples, step.Effective));
        Assert.AreEqual(step.Percent, step.Contributions.Sum(c => c.Points), 1e-9);
        var change = step.Changes.Single(c => c.Attacker == "Adept" && c.Target == "Marine");
        Assert.AreEqual((3L, 2L, 150, 200), (change.Before, change.After, change.Changed, change.Comparable));
        var other = step.Changes.Single(c => c.Attacker == "Stalker" && c.Target == "Marauder");
        Assert.AreEqual((8L, 7L, 1000), (other.Before, other.After, other.Changed));
        var condition = change.Conditions.Single();
        Assert.IsFalse(condition.TargetResearch.Single(r => r.Id == "combat-shield").Enabled);
        var url = ImpactSelection.Comparison(a.Commander, b.Commander, change, condition);
        StringAssert.StartsWith(url, "te/upgrade-impact?attacker=Protoss&defender=Terran&compare=");
        var query = Uri.UnescapeDataString(url.Split("&compare=")[1]);
        var selected = ImpactSelection.Open(query, [adept, stalker], [Marine, marauder], out _, out var defense);
        Assert.IsNotNull(selected);
        Assert.AreEqual(45m, defense!.Units[0].Life);
        Assert.AreEqual(55m, new ImpactArmy([Marine, marauder], []).Units[0].Life);
        Assert.IsNull(ImpactSelection.Open(query, [stalker], [Marine, marauder], out _, out _));
        Assert.IsNull(ImpactSelection.Open("bad", [adept], [Marine], out _, out _));

        // The average armies contain all four pairings. Only two were observed.
        var modeled = new PriorityScores();
        scoring.Score(modeled, army, army, left, right.ToCharArray(), 5,
            new Dictionary<(ArmyUnit, ArmyUnit), int>
            {
                [(first, second)] = 2, [(second, first)] = 3
            }.ToFrozenDictionary());
        Assert.IsFalse(Step(modeled).Changes.Any(c => c.Attacker == "Adept" && c.Target == "Marine"));
        Assert.IsFalse(Step(modeled).Contributions.Any(c => c.Attacker == "Adept" && c.Target == "Marine"));
        Assert.IsTrue(Step(modeled).Changes.All(c => c.Comparable is 2 or 3));
    }

    [TestMethod]
    public void PrioritiesWeightFractionalArmiesOnlyAcrossValidTargets()
    {
        var air = Hydra with { Id = 3, Name = "Mutalisk", Movement = WeaponTarget.Air };
        var other = Hydra with { Id = 4, Name = "Roach", Cost = 200 };
        var a = new PriorityRoster([Marine with { Weapons = [Marine.Weapons[0], Marine.Weapons[0]] }]);
        var b = new PriorityRoster([Hydra, air, other]);
        var model = new PriorityScoring(a, b);
        var ours = new PriorityScoring.Force(a, new() { [new(0, "")] = 2.5 }, new char[a.Options.Length]);
        var theirs = new PriorityScoring.Force(b, new()
        {
            [new(0, "")] = 0.5, [new(1, "")] = 100, [new(2, "")] = 1.5
        }, new char[b.Options.Length]);
        Array.Fill(ours.State, '0');
        Array.Fill(theirs.State, '0');
        var warnings = new HashSet<string>();
        double[] expected = [10.93, 9.11, 7.13, 5.46];
        for (int armor = 0; armor < 4; armor++)
        {
            theirs.State[b.Lines[0].Armor] = (char)('0' + armor);
            double rate = model.Rate(ours, theirs, warnings);
            Assert.AreEqual(expected[armor], rate / (2.5 * 1.75), 0.005);
        }
        Assert.IsNotEmpty(warnings);
        Assert.IsNull(ArmyEfficiency.Impact(1, 0, 1, 0));
        Assert.AreEqual(0d, ArmyEfficiency.Impact(1, 1, 1, 1));
    }

    [TestMethod]
    public void PrioritiesRespectRecordedLevelsAndAbilities()
    {
        var a = new PriorityRoster([Marine, Marine with { Id = 3, Name = "Marauder", Life = 125 }]);
        var b = new PriorityRoster([Hydra]);
        var model = new PriorityScoring(a, b);
        var scores = new PriorityScores();
        var counts = new Dictionary<ArmyUnit, double> { [new(0, "")] = 1 };
        var ours = a.Observe([new("TerranInfantryWeaponsLevel1", 350), new("ShieldWall", 375)], 300);
        var theirs = b.Observe([new("ZergGroundArmorsLevel1", 420)], 300);
        model.Score(scores, counts, counts, ours.ToCharArray(), theirs.ToCharArray(), 3);
        model.Score(scores, counts, counts, a.Apply(ours, new() { ["Infantry Weapons"] = 1 }), theirs.ToCharArray());
        model.Score(scores, counts, counts, a.Apply(ours, new() { ["Infantry Weapons"] = 3 }), theirs.ToCharArray());
        var result = scores.Result(null, a, b, composition: true);
        var weapons = result.Rankings.Single(r => r.Name == "Infantry Weapons");
        Assert.AreEqual(4, weapons.Samples);
        Assert.AreEqual(4, weapons.Relevant);
        Assert.AreEqual(4, weapons.Effective);
        Assert.AreEqual(100 * (3 * (15d / 13 - 1) + (13d / 12 - 1)) / 4, weapons.Percent, 1e-8);
        Assert.AreEqual(3, weapons.Levels[0].Samples);
        Assert.AreEqual(0, weapons.Levels[2].Samples);
        Assert.IsFalse(scores.Lines.ContainsKey("Combat Shield"));
        Assert.IsTrue(result.Rankings.All(r => r.Name is "Infantry Weapons" or "Infantry Armor"));
        Assert.IsTrue(result.Own.All(o => o.Name is "Infantry Weapons" or "Infantry Armor"));
        Assert.IsTrue(result.Enemy.All(o => o.Name is "Missile Weapons" or "Ground Armor"));
        var active = a.Profile(a.Apply(ours, new() { ["Stimpack"] = 1 }))[0];
        Assert.AreEqual(35m, active.Life);
        Assert.AreEqual(0.61m / 1.5m, active.Weapons.Single().IntervalSeconds);
        var reverse = new PriorityScores();
        new PriorityScoring(b, a).Score(reverse, counts, counts, theirs.ToCharArray(), ours.ToCharArray());
        var armor = reverse.Result(null, b, a).Rankings.Single(r => r.Name == "Ground Armor");
        Assert.AreEqual(20d, armor.Percent, 1e-8);
        Assert.AreEqual(1, armor.Effective);
        var incoming = armor.Levels[0].Changes.Single();
        Assert.IsTrue(incoming.Incoming);
        StringAssert.StartsWith(ImpactSelection.Comparison(b.Commander, a.Commander, incoming, incoming.Conditions[0]),
            "te/upgrade-impact?attacker=Terran&defender=Zerg&compare=");
        Assert.AreEqual(ImpactAxis.Armor, incoming.Axis);
        Assert.AreEqual(("Marine", "Hydralisk", 15L, 18L), (incoming.Attacker, incoming.Target, incoming.Before, incoming.After));
    }

    [TestMethod]
    public void PrioritiesCountEligibleRelevantAndEffectiveOncePerWeightedSnapshot()
    {
        var a = new PriorityRoster([Marine, Marine with { Id = 3, Name = "Siege Tank", UpgradeNames = [] }]);
        var b = new PriorityRoster([Hydra, Hydra with { Id = 4, Name = "Roach", Life = 6 }]);
        var scoring = new PriorityScoring(a, b);
        var scores = new PriorityScores();
        var left = a.Observe([new("ShieldWall", 400)], 300).ToCharArray();
        var right = b.Observe([new("ZergGroundArmorsLevel1", 401)], 300).ToCharArray();
        var marines = new Dictionary<ArmyUnit, double> { [new(0, "")] = 4 };
        var tanks = new Dictionary<ArmyUnit, double> { [new(1, "")] = 1 };
        var hydras = new Dictionary<ArmyUnit, double> { [new(0, "")] = 3 };
        var oneShot = new Dictionary<ArmyUnit, double> { [new(1, "")] = 2 };
        scoring.Score(scores, tanks, hydras, left, right, 7);
        scoring.Score(scores, marines, oneShot, left, right, 5);
        scoring.Score(scores, marines, hydras, left, right, 3);
        var line = scores.Result(null, a, b).Rankings.Single(x => x.Name == "Infantry Weapons");
        Assert.AreEqual((15, 8, 3), (line.Samples, line.Relevant, line.Effective));
        var step = line.Levels[0];
        Assert.AreEqual((15, 8, 3), (step.Samples, step.Relevant, step.Effective));
        Assert.AreEqual(100 * (15d / 13 - 1) * 3 / 15, line.Percent, 1e-8);
    }

    [TestMethod]
    public void PrioritiesKeepRecordedResearchInProfilesButOnlyRankWeaponArmorAndShieldLevels()
    {
        var a = new PriorityRoster([Marine with
        {
            Commander = Commander.Protoss, Name = "Adept", Shields = 70, UpgradeNames = ["Resonating Glaives"]
        }]);
        var b = new PriorityRoster([Hydra]);
        var scores = new PriorityScores();
        var counts = new Dictionary<ArmyUnit, double> { [new(0, "")] = 1 };
        new PriorityScoring(a, b).Score(scores, counts, counts,
            a.Observe([new("AdeptPiercingAttack", 400)], 300).ToCharArray(),
            b.Observe([new("ZergGroundArmorsLevel1", 401)], 300).ToCharArray(), 6);
        Assert.IsFalse(scores.Lines.ContainsKey("Resonating Glaives"));
        var recorded = a.Observe([new("AdeptPiercingAttack", 200)], 300);
        Assert.AreEqual(0.61m / 1.45m, a.Profile(recorded.ToCharArray())[0].Weapons.Single().IntervalSeconds);

        // A daily summary written before Builds hid research may still contain this line.
        scores.Add(a.Options.Single(o => o.Name == "Resonating Glaives"), 1, 45, 6, true);
        var result = scores.Result(null, a, b, composition: true);
        string[] expected = ["Ground Weapons", "Ground Armor", "Shields"];
        CollectionAssert.AreEquivalent(expected, result.Rankings.Select(r => r.Name).ToArray());
        CollectionAssert.AreEquivalent(expected, result.Own.Select(o => o.Name).ToArray());
    }

    [TestMethod]
    [DataRow("VikingMengskFighter", WeaponTarget.Air)]
    [DataRow("VikingMengskAssault", WeaponTarget.Ground)]
    public void SkyFuryTargetLinksReproduceRecordedMovement(string raw, WeaponTarget movement)
    {
        var attacker = Hydra with { Weapons = [Hydra.Weapons[0] with { Targets = movement }] };
        var target = Marine with
        {
            Commander = Commander.Mengsk, Name = "Sky Fury", Movement = WeaponTarget.Air | WeaponTarget.Ground,
            Life = 90, UpgradeNames = []
        };
        var own = new PriorityRoster([attacker]);
        var enemy = new PriorityRoster([target]);
        var scores = new PriorityScores();
        new PriorityScoring(own, enemy).Score(scores,
            new() { [new(0, "")] = 1 }, new() { [enemy.Resolve(raw)!.Value] = 1 },
            own.Observe([new("ZergMissileWeaponsLevel1", 350)], 300).ToCharArray(), []);
        var row = scores.Result(null, own, enemy).Rankings.Single(r => r.Name == "Missile Weapons")
            .Levels[0].Changes.Single();
        var url = ImpactSelection.Comparison(own.Commander, enemy.Commander, row, row.Conditions.Single());
        var query = Uri.UnescapeDataString(url.Split("&compare=")[1]);
        var selected = ImpactSelection.Open(query, [attacker], [target], out _, out var defense);
        Assert.IsNotNull(selected);
        Assert.AreEqual(movement, defense!.Units.Single().Movement);
        Assert.IsNull(ImpactSelection.Open(query, [attacker], [target with { Name = "Aegis Guard" }], out _, out _));
    }

    [TestMethod]
    public void PrioritiesKeepFormsDistinctAndWarnAboutUnmeasurableExchanges()
    {
        var a = new PriorityRoster([Marine]);
        var b = new PriorityRoster([Hydra with
        {
            Commander = Commander.Terran, Name = "Viking", Movement = WeaponTarget.Air
        }]);
        var model = new PriorityScoring(a, b);
        var ours = new Dictionary<ArmyUnit, double> { [new(0, "")] = 2 };
        var theirs = new Dictionary<ArmyUnit, double> { [b.Resolve("VikingFighter")!.Value] = 1 };
        var left = a.Observe([new("ShieldWall", 400)], 300).ToCharArray();
        var right = b.Observe([new("TerranShipWeaponsLevel1", 401)], 300).ToCharArray();
        var scores = new PriorityScores();
        model.Score(scores, ours, theirs, left, right);
        Assert.IsEmpty(scores.Lines);
        Assert.IsNotEmpty(scores.Warnings);
        theirs[b.Resolve("VikingAssault")!.Value] = 1;
        model.Score(scores, ours, theirs, left, right);
        Assert.AreEqual(1, scores.Lines["Infantry Weapons"][0].Count);
        Assert.AreEqual("Assault mode", scores.Result(null, a, b).Rankings.Single(r => r.Name == "Infantry Weapons")
            .Levels[0].Changes.Single().TargetForm);
        var missing = new PriorityScores();
        model.Score(missing, ours, theirs, left, b.Observe([], 300).ToCharArray());
        Assert.IsEmpty(missing.Lines);
        Assert.IsTrue(missing.Warnings.Any(w => w.Contains("Unknown historical")));
    }

    [TestMethod]
    public void PrioritiesIdentifyCommanderEventsAndDoNotInventArtifactLevels()
    {
        var nova = new PriorityRoster([Marine with { Name = "Strike Goliath", Commander = Commander.Nova }]);
        var levels = nova.Observe([new("TerranVehicleWeaponsLevel1", 225), new("TerranShipWeaponsLevel1", 225),
            new("TerranShipWeaponsLevel2", 430)], 300);
        Assert.AreEqual(1, nova.Options.Count(o => o.Name.Contains("Weapons")));
        Assert.AreEqual('1', levels[nova.Lines[0].Weapons]);
        var hero = new PriorityRoster([Marine with { Commander = Commander.Dehaka }]);
        levels = hero.Observe([new("DehakaHeroLevel3", 60), new("DehakaAttacksLevel1", 175)], 300);
        Assert.AreEqual('1', levels[hero.Lines[0].Weapons]);
        var zeratul = new PriorityRoster([Hydra with { Commander = Commander.Zeratul }]);
        levels = zeratul.Observe([new("ProtossGroundArmorsLevel1", 150)], 300);
        Assert.IsTrue(zeratul.Options.All(o => o.ManualOnly));
        Assert.AreEqual(PriorityRoster.Unknown, levels[zeratul.Lines[0].Armor]);
        Assert.AreEqual('2', zeratul.Apply(levels, new() { ["Ground Armor"] = 2 })[zeratul.Lines[0].Armor]);
    }

    private static async Task SeedPriorityMatch(TestFixture f, int id, DateTime date, LeaverType leaver = LeaverType.None)
    {
        if (id == 1)
        {
            foreach (var u in new[] { Marine, Hydra })
                f.Context.DsUnits.Add(new DsUnit
                {
                    Name = u.Name, Commander = u.Commander, MovementType = u.Movement, Life = (int)u.Life,
                    Cost = u.Cost, UnitType = u.Attributes,
                    Upgrades = u.UpgradeNames.Select(n => new DsUpgrade { Commander = u.Commander, Upgrade = n }).ToList(),
                    Weapons = u.Weapons.Select(w => new DsWeapon
                    {
                        Name = w.Name, Damage = w.Damage, DamagePerUpgrade = w.Scaling, Attacks = w.Hits,
                        AttackSpeed = (float)w.IntervalSeconds, CanTarget = w.Targets
                    }).ToList()
                });
        }
        await f.SeedReplayPlayerAsync(id, id * 1000 + 1, Commander.Terran, Commander.Zerg,
            gametime: date, leaverType: leaver, ratingBefore: id == 1 ? 1800 : 2100,
            min5Units: [("Marine", 4)], allUnits: [("Marine", 7)],
            upgrades: [("TerranInfantryWeaponsLevel1", id == 1 ? 350 : 150), ("ShieldWall", 375)]);
        var opponent = AddPosition(f, id, 4, Commander.Zerg, "Hydralisk", 1200);
        opponent.OppRace = Commander.Terran;
        await f.AddUpgradeAsync(opponent.ReplayPlayerId, "ZergGroundArmorsLevel1", 400);
    }

    private static BuildsRequest PriorityBuilds() => new()
    {
        Interest = Commander.Terran, Versus = Commander.Zerg, RatingType = RatingType.Commanders,
        Breakpoint = Breakpoint.Min5, FromRating = 1800, ToRating = 1800, WithLeavers = true
    };

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task BuildsAggregatesDoNotSelectAnUnorderedFirstRow(bool priorities)
    {
        await using var f = await TestFixture.CreateAsync();
        await SeedPriorityMatch(f, 1, DateTime.UtcNow.Date.AddDays(-1));
        var options = new DbContextOptionsBuilder<DsstatsContext>()
            .UseSqlite(f.Connection, o => o.MigrationsAssembly("dsstats.migrations.sqlite"))
            .ConfigureWarnings(w => w.Throw(CoreEventId.FirstWithoutOrderByAndFilterWarning)).Options;
        var service = new BuildsService(new TestDbContextFactory<DsstatsContext>(options),
            f.Caching.Cache, f.Caching.Balances, f.UnitLifeCostService);
        if (priorities)
        {
            Assert.AreEqual(2, (await service.GetUpgradePriorities(new(PriorityBuilds()))).Snapshots);
            await service.RefreshUpgradePriorities(default);
            Assert.AreEqual(2, (await service.GetUpgradePriorities(new(PriorityBuilds()))).Snapshots);
        }
        else
        {
            Assert.AreEqual(1, (await service.GetBuildResponse(PriorityBuilds())).Stats.Count);
        }
    }

    private sealed class ImpactClock : TimeProvider
    {
        public DateTime Now { get; set; } = new(2025, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        public override DateTimeOffset GetUtcNow() => Now;
        public DateTime Current => new(Now.Year, Now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
    }

    private static UpgradePriorityRequest GeneralRequest(TimePeriod period = TimePeriod.AllTime)
    {
        var request = PriorityBuilds();
        request.TimePeriod = period;
        return new(request);
    }

    private static TestDbContextFactory<DsstatsContext> PriorityFactory(TestFixture f) =>
        new(new DbContextOptionsBuilder<DsstatsContext>().UseSqlite(f.Connection,
            o => o.MigrationsAssembly("dsstats.migrations.sqlite")).Options);

    // Summing a month before merging can change the last bits of doubles.
    // Compare every other field exactly, including the order of conditions.
    private static void AssertSameScores(UpgradePriorityResult direct, UpgradePriorityResult result)
    {
        static string Scores(UpgradePriorityResult value)
        {
            static UpgradeContribution[] Round(UpgradeContribution[] items) =>
                items.Select(c => c with { Points = Math.Round(c.Points, 9) }).ToArray();
            return JsonSerializer.Serialize(value with
            {
                UpdatedUtc = null,
                Rankings = value.Rankings.Select(r => r with
                {
                    Percent = Math.Round(r.Percent, 9),
                    Contributions = Round(r.Contributions),
                    Levels = r.Levels.Select(l => l with
                    {
                        Percent = Math.Round(l.Percent, 9),
                        Contributions = Round(l.Contributions)
                    }).ToArray()
                }).ToArray()
            });
        }
        Assert.AreEqual(Scores(direct), Scores(result));
    }

    [TestMethod]
    public async Task GeneralPrioritiesIsolateColdAndWarmResultsUntilExpiry()
    {
        var clock = new ImpactClock();
        var start = clock.Now;
        await using var f = await TestFixture.CreateAsync(clock, maximumPayloadBytes: 128);
        await SeedPriorityMatch(f, 1, clock.Now.AddDays(-1));
        var request = GeneralRequest(TimePeriod.Last90Days);
        var result = await f.Service.GetUpgradePriorities(request);
        var expected = JsonSerializer.Serialize(result);
        Assert.AreEqual(2, result.Snapshots);

        // Corrupt the cold response and the first hit. The next hit must still
        // match every original field, including the time of the first calculation.
        foreach (var minute in new[] { 1, 14 })
        {
            var ranking = result.Rankings.Single(r => r.Name == "Infantry Weapons");
            var level = ranking.Levels[0];
            var change = level.Changes.First();
            Assert.IsNotEmpty(change.Conditions.First().AttackerResearch);
            foreach (var condition in change.Conditions)
            {
                Array.Clear(condition.AttackerResearch);
                Array.Clear(condition.TargetResearch);
            }
            Array.Clear(change.Conditions);
            Array.Clear(level.Changes);
            Array.Clear(level.Contributions);
            Array.Clear(ranking.Levels);
            Array.Clear(ranking.Contributions);
            Array.Clear(result.Rankings);
            Array.Clear(result.Warnings);

            clock.Now = start.AddMinutes(minute);
            result = await f.Service.GetUpgradePriorities(request);
            Assert.AreEqual(expected, JsonSerializer.Serialize(result));
        }

        clock.Now = start.AddMinutes(15);
        var refreshed = await f.Service.GetUpgradePriorities(request);
        Assert.AreEqual(clock.Now, refreshed.UpdatedUtc);
        AssertSameScores(result, refreshed);
        f.Caching.AssertNoCacheErrors();
    }

    [TestMethod]
    public async Task GeneralCombinesWeightedMonthsAndLiveGapsWithoutDoubleCounting()
    {
        var clock = new ImpactClock();
        await using var f = await TestFixture.CreateAsync(clock);
        var date = clock.Current.AddMonths(-3);
        await SeedPriorityMatch(f, 1, date);
        await SeedPriorityMatch(f, 2, date.AddDays(1));
        await SeedPriorityMatch(f, 3, date, LeaverType.OneLeaver);
        await SeedPriorityMatch(f, 4, clock.Current.AddSeconds(-1));
        await SeedPriorityMatch(f, 5, clock.Current);
        var request = GeneralRequest();
        var direct = await f.Service.GetUpgradePriorities(request);
        Assert.AreEqual(8, direct.Snapshots);
        Assert.AreEqual(1, direct.Rankings.Single(r => r.Name == "Infantry Weapons").Levels[0].Samples);

        Assert.AreEqual(3, await f.Service.RefreshUpgradePriorities(default));
        Assert.AreEqual(0, await f.Service.RefreshUpgradePriorities(default));
        Assert.IsFalse(await f.Context.UpgradeImpactMonthlyTotals.AnyAsync(t => t.Month == date.AddMonths(1)));
        Assert.IsFalse(await f.Context.UpgradeImpactMonths.AnyAsync(m => m.Month == clock.Current));
        clock.Now = clock.Now.AddSeconds(1);
        var stored = await f.Service.GetUpgradePriorities(request);
        Assert.AreNotEqual(direct.UpdatedUtc, stored.UpdatedUtc);
        clock.Now = clock.Now.AddSeconds(1);
        Assert.AreEqual(stored.UpdatedUtc, (await f.Service.GetUpgradePriorities(request)).UpdatedUtc);
        AssertSameScores(direct, stored);

        await f.Context.UpgradeImpactMonths.Where(m => m.Month != date.AddMonths(1))
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.Revision, "old"));
        var fallback = await f.Service.GetUpgradePriorities(request);
        Assert.AreNotEqual(stored.UpdatedUtc, fallback.UpdatedUtc);
        AssertSameScores(direct, fallback);
        Assert.AreEqual(2, await f.Service.RefreshUpgradePriorities(default));
        await SeedPriorityMatch(f, 6, date);
        Assert.AreEqual(1, await f.Service.RefreshUpgradePriorities(default));
        Assert.AreEqual(10, (await f.Service.GetUpgradePriorities(request)).Snapshots);
        var rifle = await f.Context.DsWeapons.FirstAsync(w => w.Name == "Rifle");
        rifle.DamagePerUpgrade = 0;
        await f.Context.SaveChangesAsync();
        Assert.AreEqual(3, await f.Service.RefreshUpgradePriorities(default));
        var changed = await f.Service.GetUpgradePriorities(request);
        Assert.AreEqual(0d, changed.Rankings.Single(r => r.Name == "Infantry Weapons").Percent, 1e-8);
    }

    [TestMethod]
    public async Task GeneralFallsBackForTwelveMissingMonthsAndWaitsForThirteen()
    {
        var clock = new ImpactClock();
        await using var f = await TestFixture.CreateAsync(clock);
        await SeedPriorityMatch(f, 1, clock.Current.AddMonths(-13));
        await SeedPriorityMatch(f, 2, clock.Current);
        var request = GeneralRequest();
        var result = await f.Service.GetUpgradePriorities(request);
        Assert.AreEqual(UpgradePriorityStatus.AwaitingActivation, result.Status);
        Assert.IsEmpty(result.Rankings);
        f.Context.UpgradeImpactActivations.Add(new() { StartedUtc = clock.Now });
        await f.Context.SaveChangesAsync();
        Assert.AreEqual(UpgradePriorityStatus.Refreshing, (await f.Service.GetUpgradePriorities(request)).Status);
        Assert.AreEqual(13, await f.Service.RefreshUpgradePriorities(default));
        await f.Context.UpgradeImpactMonths.Where(m => m.Month != clock.Current.AddMonths(-13)).ExecuteDeleteAsync();
        var live = await f.Service.GetUpgradePriorities(request);
        Assert.AreEqual(UpgradePriorityStatus.Ready, live.Status);
        Assert.AreEqual(4, live.Snapshots);
        clock.Now = clock.Current.AddMonths(1);
        Assert.AreEqual(UpgradePriorityStatus.Refreshing, (await f.Service.GetUpgradePriorities(request)).Status);
        Assert.AreEqual(13, await f.Service.RefreshUpgradePriorities(default));
        Assert.AreEqual(4, (await f.Service.GetUpgradePriorities(request)).Snapshots);
    }

    [TestMethod]
    public async Task MonthlyUpgradeRefreshRequiresManualActivationAndSuccessfulRatingPublication()
    {
        var clock = new ImpactClock();
        await using var f = await TestFixture.CreateAsync(clock);
        await SeedPriorityMatch(f, 1, clock.Current.AddMonths(-1));
        await using var services = new ServiceCollection().AddScoped(_ => f.Service).BuildServiceProvider();
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        var ratings = new Mock<IRatingService>();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["SC2Arcade:CrawlEnabled"] = "false" }).Build();
        var arcade = new ArcadeJobService(scopes, Mock.Of<IImportService>(), ratings.Object,
            NullLogger<ArcadeJobService>.Instance, config);
        using var job = new UpgradeImpactJob(scopes, PriorityFactory(f), NullLogger<UpgradeImpactJob>.Instance);
        var review = new Mock<IYearReviewRefresh>();
        var scheduler = new TimedHostedService(arcade, job, ratings.Object, null!, null!, null!, null!, review.Object,
            NullLogger<TimedHostedService>.Instance);
        await scheduler.RunDailyRatingsAsync(default);
        Assert.IsFalse(await f.Context.UpgradeImpactActivations.AnyAsync());
        Assert.IsFalse(await f.Context.UpgradeImpactMonths.AnyAsync());

        // Simulate a restart after activation but before the first successful month.
        f.Context.UpgradeImpactActivations.Add(new() { StartedUtc = clock.Now });
        await f.Context.SaveChangesAsync();
        ratings.Setup(r => r.CreateRatings()).ThrowsAsync(new InvalidOperationException("Publication failed"));
        await scheduler.RunDailyRatingsAsync(default);
        review.Verify(r => r.RefreshAsync(It.IsAny<DateTime>(), default), Times.Once);
        await job.Completion;
        Assert.IsFalse(await f.Context.UpgradeImpactMonths.AnyAsync());
        ratings.Setup(r => r.CreateRatings()).Returns(Task.CompletedTask);
        review.Setup(r => r.RefreshAsync(It.IsAny<DateTime>(), default)).ThrowsAsync(new IOException());
        await scheduler.RunDailyRatingsAsync(default);
        review.Verify(r => r.RefreshAsync(It.IsAny<DateTime>(), default), Times.Exactly(2));
        await job.Completion;
        Assert.AreEqual(1, await f.Context.UpgradeImpactMonths.CountAsync());
        ratings.Verify(r => r.CreateRatings(), Times.Exactly(3));
    }

    [TestMethod]
    public async Task PrioritiesPanelRendersARealRankingAndTheUnavailableLevelMarker()
    {
        await using var f = await TestFixture.CreateAsync();
        await SeedPriorityMatch(f, 1, DateTime.UtcNow.AddDays(-1));
        var html = await RenderPriorities(f.Service);
        foreach (var expected in new[] { "General", "Composition · 5 min", "2 paired snapshots",
            "Infantry Weapons", "0 → +1", "1 → +2", "2 → +3", "—",
            "Breakpoint frequency", "title=\"Eligible 2 · Relevant 2 · Effective 2", "Main beneficiaries",
            "title=\"Percentage of eligible snapshots where the next upgrade changes the volleys",
            "te/upgrade-impact?attacker=Terran&defender=Zerg", "Marine → Hydralisk", "Contribution to" })
            StringAssert.Contains(html, expected);
        Assert.IsFalse(html.Contains("Stimpack"));
        Assert.IsFalse(html.Contains("Combat Shield"));
        Assert.IsFalse(html.Contains("Effective when eligible"));
        Assert.IsFalse(html.Contains("Show all"));
    }

    [TestMethod]
    public async Task PrioritiesPanelSummarizesTheLongTailAndShowsBreakpointFrequency()
    {
        var mock = new Mock<IBuildsService>();
        var contributors = new[] { 3.2, 2.4, 1.8, 0.8, 0.7, 0.5 }
            .Select((points, index) => new UpgradeContribution(index, $"Attacker{index}", 9, "Target", true, points))
            .ToArray();
        mock.Setup(x => x.GetUpgradePriorities(It.IsAny<UpgradePriorityRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UpgradePriorityResult
            {
                Rankings = [new("Ground Armor", 9.4, 500, [new(1, 9.4, 500, 490, 483)], 490, 483)
                    { Contributions = contributors }, new("Chitinous Plating", 0.02, 500, [], 25, 12)]
            });
        var html = await RenderPriorities(mock.Object);
        StringAssert.Contains(html, $"{96.6:0.0}%");
        StringAssert.Contains(html, "Eligible 500 · Relevant 490 · Effective 483");
        StringAssert.Contains(html, "Attacker3 → Target");
        Assert.IsFalse(html.Contains("Attacker4"));
        StringAssert.Contains(html, "Other matchups");
        StringAssert.Contains(html, $"+{1.2:0.0} pp");
        Assert.IsFalse(html.Contains("Other modeled effects"));
        Assert.IsFalse(html.Contains("Chitinous Plating"));
    }

    [TestMethod]
    public async Task PrioritiesPanelDistinguishesTinyGainsFromZeroAndUnavailableLevels()
    {
        var mock = new Mock<IBuildsService>();
        mock.Setup(x => x.GetUpgradePriorities(It.IsAny<UpgradePriorityRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UpgradePriorityResult
            {
                Warnings = ["Example assumption"],
                Rankings = [new("Weapons", 0.001, 3,
                    [new(1, 0.09, 2, 1, 1), new(2, 0, 1, 1, 0), new(3, 0, 0, 0, 0)], 2, 1)]
            });
        var html = await RenderPriorities(mock.Object);
        Assert.AreEqual(2, html.Split("<0.1%").Length - 1);
        StringAssert.Contains(html, $">{0d:0.0}%</strong>");
        StringAssert.Contains(html, ">—</strong>");
        StringAssert.Contains(html, "Model notes");
        StringAssert.Contains(html, "Example assumption");
        Assert.IsFalse(html.Contains("exclamation-triangle"));
    }

    private static async Task<string> RenderPriorities(IBuildsService service, BuildsRequest? request = null)
    {
        await using var services = new ServiceCollection().AddLogging()
            .AddSingleton(service).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = await renderer.RenderComponentAsync<UpgradePriorities>(
                ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    [nameof(UpgradePriorities.Request)] = request ?? PriorityBuilds()
                }));
            return WebUtility.HtmlDecode(panel.ToHtmlString());
        });
    }

    [TestMethod]
    public async Task DistributionOverridesShareObservationsUntilThreeHourExpiry()
    {
        var clock = new ImpactClock { Now = DateTime.UtcNow.Date.AddHours(8) };
        await using var f = await TestFixture.CreateAsync(clock, maximumPayloadBytes: 128);
        await SeedPriorityMatch(f, 1, clock.Now.AddDays(-1));
        var builds = PriorityBuilds();
        builds.ToRating = Data.MaxBuildRating;
        var request = new UpgradePriorityRequest(builds, true);
        var original = await f.Service.GetUpgradePriorities(request);
        Assert.AreEqual(1, original.Snapshots);

        await SeedPriorityMatch(f, 2, clock.Now.AddDays(-1));
        clock.Now = clock.Now.AddHours(2);
        var changed = await f.Service.GetUpgradePriorities(request with { Enemy = new() { ["Ground Armor"] = 2 } });
        Assert.AreEqual(1, changed.Snapshots);
        Assert.AreEqual(original.UpdatedUtc, changed.UpdatedUtc);
        AssertSameScores(original, await f.Service.GetUpgradePriorities(request));

        clock.Now = clock.Now.AddHours(1);
        Assert.AreEqual(2, (await f.Service.GetUpgradePriorities(request)).Snapshots);
        f.Caching.AssertNoCacheErrors();
    }

    [TestMethod]
    public async Task PrioritiesDistributionOverridesReuseTheSamePairedSampleAndRoundTrip()
    {
        await using var f = await TestFixture.CreateAsync();
        await SeedPriorityMatch(f, 1, DateTime.UtcNow.AddDays(-1));
        await SeedPriorityMatch(f, 2, DateTime.UtcNow.AddDays(-1));
        var request = new UpgradePriorityRequest(PriorityBuilds(), true);
        var response = await f.Service.GetUpgradePriorities(request);
        Assert.AreEqual(1, response.Snapshots);
        var warm = await f.Service.GetUpgradePriorities(request);
        AssertSameScores(response, warm);
        Assert.AreEqual(response.UpdatedUtc, warm.UpdatedUtc);
        double Gain(UpgradePriorityResult r) => r.Rankings.Single(x => x.Name == "Infantry Weapons").Percent;
        Assert.AreEqual(100 * (15d / 13 - 1), Gain(response), 1e-8);
        var controller = new BuildsController(f.Service, f.UnitLifeCostService);
        using var client = new HttpClient(new PriorityHandler(controller)) { BaseAddress = new("http://localhost/") };
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(x => x.CreateClient("api")).Returns(client);
        var proxy = new apiServices.BuildsService(factory.Object);
        var changed = await proxy.GetUpgradePriorities(request with { Enemy = new() { ["Ground Armor"] = 2 } });
        var change = changed.Rankings.Single(x => x.Name == "Infantry Weapons").Levels[0].Changes.Single();
        Assert.AreEqual(Gain(changed), changed.Rankings.Single(x => x.Name == "Infantry Weapons")
            .Contributions.Single().Points, 1e-9);
        Assert.AreEqual((23L, 18L, 2), (change.Before, change.After, change.Conditions.Single().Levels.Armor));
        var general = await proxy.GetUpgradePriorities(new(request.Builds));
        Assert.IsNotEmpty(general.Rankings.Single(x => x.Name == "Infantry Weapons").Levels[0].Changes);
        Assert.AreEqual(100 * (23d / 18 - 1), Gain(changed), 1e-8);
        Assert.AreEqual(Gain(response), Gain(await f.Service.GetUpgradePriorities(request)));
        var wider = request.Builds.Snapshot();
        wider.ToRating = Data.MaxBuildRating;
        var mixed = await f.Service.GetUpgradePriorities(new(wider, true));
        Assert.AreEqual(2, mixed.Snapshots);
        Assert.AreEqual(50 * (15d / 13 + 13d / 12 - 2), Gain(mixed), 1e-8);
        wider.Breakpoint = Breakpoint.All;
        var final = await f.Service.GetUpgradePriorities(new(wider, true));
        Assert.AreEqual(100 * (15d / 13 - 1), Gain(final), 1e-8);
        Assert.IsFalse(final.Rankings.Any(r => r.Name == "Combat Shield"));
        Assert.IsInstanceOfType<BadRequestObjectResult>((await controller.GetUpgradePriorities(
            request with { Own = new() { ["Infantry Weapons"] = 4 } })).Result);
    }

    private sealed class PriorityHandler(BuildsController controller) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token)
        {
            Assert.AreEqual("/api10/Builds/upgrade-impact/priorities", message.RequestUri!.AbsolutePath);
            var request = await message.Content!.ReadFromJsonAsync<UpgradePriorityRequest>(token);
            var action = await controller.GetUpgradePriorities(request!, token);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(((OkObjectResult)action.Result!).Value) };
        }
    }
}

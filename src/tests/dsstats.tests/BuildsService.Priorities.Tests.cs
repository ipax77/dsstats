using dsstats.api.Controllers;
using dsstats.db.UnitModels;
using dsstats.dbServices.Builds;
using dsstats.shared;
using dsstats.shared.Interfaces;
using dsstats.shared.UpgradeImpact;
using dsstats.weblib.Builds;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
        var result = scores.Result(null);
        var weapons = result.Rankings.Single(r => r.Name == "Infantry Weapons");
        Assert.AreEqual(4, weapons.Samples);
        Assert.AreEqual(100 * (3 * (15d / 13 - 1) + (13d / 12 - 1)) / 4, weapons.Percent, 1e-8);
        Assert.AreEqual(3, weapons.Levels[0].Samples);
        Assert.AreEqual(0, weapons.Levels[2].Samples);
        Assert.AreEqual(25d, result.Rankings.Single(r => r.Name == "Combat Shield").Percent, 1e-8);
        Assert.IsFalse(result.Rankings.Any(r => r.Name == "Stimpack"));
        var active = a.Profile(a.Apply(ours, new() { ["Stimpack"] = 1 }))[0];
        Assert.AreEqual(35m, active.Life);
        Assert.AreEqual(0.61m / 1.5m, active.Weapons.Single().IntervalSeconds);
        var reverse = new PriorityScores();
        new PriorityScoring(b, a).Score(reverse, counts, counts, theirs.ToCharArray(), ours.ToCharArray());
        Assert.AreEqual(20d, reverse.Result(null).Rankings.Single(r => r.Name == "Ground Armor").Percent, 1e-8);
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
    public async Task PrioritiesDailyTotalsMatchDirectScoringAndHandleLateUploads()
    {
        await using var f = await TestFixture.CreateAsync();
        var date = DateTime.UtcNow.Date.AddDays(-3);
        await SeedPriorityMatch(f, 1, date);
        await SeedPriorityMatch(f, 2, date.AddDays(1));
        await SeedPriorityMatch(f, 3, date, LeaverType.OneLeaver);
        var request = new UpgradePriorityRequest(PriorityBuilds());
        var direct = await f.Service.GetUpgradePriorities(request);
        Assert.AreEqual(4, direct.Snapshots);
        Assert.AreEqual(1, direct.Rankings.Single(r => r.Name == "Infantry Weapons").Levels[0].Samples);
        Assert.AreEqual(2, await f.Service.RefreshUpgradePriorities(default));
        Assert.AreEqual(0, await f.Service.RefreshUpgradePriorities(default));
        var stored = await f.Service.GetUpgradePriorities(request);
        Assert.AreEqual(JsonSerializer.Serialize(direct.Rankings), JsonSerializer.Serialize(stored.Rankings));
        await SeedPriorityMatch(f, 4, date);
        Assert.AreEqual(1, await f.Service.RefreshUpgradePriorities(default));
        var late = await f.Service.GetUpgradePriorities(request);
        Assert.AreEqual(6, late.Snapshots);
        Assert.AreEqual(2, await f.Context.UpgradeImpactDays.CountAsync());
        var rifle = await f.Context.DsWeapons.FirstAsync(w => w.Name == "Rifle");
        rifle.DamagePerUpgrade = 0;
        await f.Context.SaveChangesAsync();
        Assert.AreEqual(2, await f.Service.RefreshUpgradePriorities(default));
        var changed = await f.Service.GetUpgradePriorities(request);
        Assert.AreEqual(0d, changed.Rankings.Single(r => r.Name == "Infantry Weapons").Percent, 1e-8);
    }

    [TestMethod]
    public async Task PrioritiesPanelRendersARealRankingAndTheUnavailableLevelMarker()
    {
        await using var f = await TestFixture.CreateAsync();
        await SeedPriorityMatch(f, 1, DateTime.UtcNow.AddDays(-1));
        await using var services = new ServiceCollection().AddLogging()
            .AddSingleton<IBuildsService>(f.Service).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = await renderer.RenderComponentAsync<UpgradePriorities>(
                ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    [nameof(UpgradePriorities.Request)] = PriorityBuilds()
                }));
            return WebUtility.HtmlDecode(panel.ToHtmlString());
        });
        foreach (var expected in new[] { "General", "Unit Distribution", "5 min", "2 paired snapshots",
            "Infantry Weapons", "Combat Shield", "0 → +1", "1 → +2", "2 → +3", "—" })
            StringAssert.Contains(html, expected);
        Assert.IsFalse(html.Contains("Stimpack"));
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
        double Gain(UpgradePriorityResult r) => r.Rankings.Single(x => x.Name == "Infantry Weapons").Percent;
        Assert.AreEqual(100 * (15d / 13 - 1), Gain(response), 1e-8);
        var controller = new BuildsController(f.Service, f.UnitLifeCostService);
        using var client = new HttpClient(new PriorityHandler(controller)) { BaseAddress = new("http://localhost/") };
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(x => x.CreateClient("api")).Returns(client);
        var proxy = new apiServices.BuildsService(factory.Object);
        var changed = await proxy.GetUpgradePriorities(request with { Enemy = new() { ["Ground Armor"] = 2 } });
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

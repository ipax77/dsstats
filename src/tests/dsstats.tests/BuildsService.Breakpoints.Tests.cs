using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using dsstats.api.Controllers;
using dsstats.db;
using dsstats.db.UnitModels;
using dsstats.dbServices;
using dsstats.dbServices.Builds;
using dsstats.shared;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace dsstats.tests;

public sealed partial class BuildsServiceTests
{
    private const string Sbc = "HornerSovereignBattlecruiser";
    private const string Reactor = "HornerSovereignBattlecruiserOverchargedReactor";
    private const string Goliath = "StrikeGoliath";

    private static BuildsRequest PilotRequest() => new()
    {
        Interest = Commander.Horner, Versus = Commander.Nova, Breakpoint = Breakpoint.All,
        RatingType = RatingType.Commanders, FromRating = 1800, ToRating = 1800, WithSpawnInfo = false
    };

    private static async Task<BuildsService> SeedProfiles(TestFixture fixture)
    {
        var db = fixture.Context;
        var source = PilotBalance.Current.Value;
        foreach (var u in source.Data.Units.Where(u => u.Name is "Strike Goliath" or "Sovereign Battlecruiser"
                     or "Deimos Viking" or "Elite Marine" or "Raid Liberator" or "Hellion"))
        {
            db.DsUnits.Add(new DsUnit
            {
                Commander = u.Commander, Name = u.Name, Life = u.Life, Armor = u.Armor,
                Cost = u.Cost, UnitType = u.Attributes, MovementType = u.Movement,
                Upgrades = u.Upgrades.Select(x => new DsUpgrade { Commander = u.Commander, Upgrade = x.Name, Cost = x.Cost }).ToList(),
                Weapons = u.Weapons.Select(w => new DsWeapon
                {
                    Name = w.Name, Damage = w.Damage, DamagePerUpgrade = w.Scaling, Attacks = w.Hits, CanTarget = w.Targets,
                    BonusDamages = w.Bonuses.Select(b => new BonusDamage
                    {
                        UnitType = b.Attribute, Damage = b.Damage, PerUpgrade = b.Scaling
                    }).ToList()
                }).ToList()
            });
        }
        await db.SaveChangesAsync();
        var factory = new TestDbContextFactory<DsstatsContext>(new DbContextOptionsBuilder<DsstatsContext>()
            .UseSqlite(fixture.Connection, o => o.MigrationsAssembly("dsstats.migrations.sqlite")).Options);
        return new(factory, fixture.Caching.Cache, fixture.Caching.Balances, fixture.UnitLifeCostService)
        {
            Publication = source with { Data = await PilotBalance.ReadAsync(db, default) }
        };
    }

    private static ReplayPlayer AddPosition(TestFixture fixture, int replay, int pos, Commander commander,
        string raw, int rating = 1800)
    {
        var id = replay * 1000 + pos;
        var player = new ReplayPlayer
        {
            ReplayPlayerId = id, GamePos = pos, ReplayId = replay, TeamId = pos <= 3 ? 1 : 2,
            Player = new Player { PlayerId = id, Name = $"P{id}", ToonId = new() { Region = 1, Realm = 1, Id = id } },
            Race = commander, OppRace = commander == Commander.Horner ? Commander.Nova : Commander.Horner,
            Spawns =
            [
                new() { Breakpoint = Breakpoint.All, Units = fixture.CreateSpawnUnits([(raw, 4)]) },
                new() { Breakpoint = Breakpoint.Min5, Units = fixture.CreateSpawnUnits([(raw, 2)]) }
            ],
            Ratings = [new() { PlayerId = id, ReplayRatingId = replay * 10, RatingBefore = rating, RatingType = RatingType.Commanders }]
        };
        fixture.Context.ReplayPlayers.Add(player);
        return player;
    }

    private static async Task SeedPair(TestFixture fixture, int replay, LeaverType leaver = LeaverType.None)
    {
        await fixture.SeedReplayPlayerAsync(replay, replay * 1000 + 1, Commander.Horner, Commander.Nova,
            gametime: DateTime.UtcNow.AddDays(-1), leaverType: leaver,
            min5Units: [("HornerHellion", 1)], allUnits: [(Sbc, 3), (Sbc, 1)],
            upgrades: [(Reactor, 380)]);
        AddPosition(fixture, replay, 4, Commander.Nova, Goliath);
        await fixture.Context.SaveChangesAsync();
    }

    [TestMethod]
    public async Task PairedSample_PreservesExposureAndUnitTotalsAcrossCacheReads()
    {
        using var caching = new TestCache(maximumPayloadBytes: 128);
        var sample = new PairedSampleBuilder { Count = 2 };
        sample.Replays.UnionWith([7, 9]);
        sample.Own[Sbc] = 8;
        sample.Enemy[Goliath] = 4;
        sample.Pairs[(Sbc, Goliath)] = new() { Count = 2, Reactor = 1, Replays = { 7, 9 } };
        var original = sample.Snapshot();
        await caching.Cache.SetAsync("paired:test", original, CachePolicies.LocalDaily);
        sample.Own.Clear();
        sample.Enemy.Clear();
        sample.Replays.Clear();
        sample.Pairs[(Sbc, Goliath)].Replays.Clear();
        sample.Pairs.Clear();
        var snapshot = await caching.Cache.GetOrCreateAsync<PairedSampleSnapshot>("paired:test",
            _ => throw new AssertFailedException("Expected a cached paired sample."), CachePolicies.LocalDaily);
        Assert.AreSame(original, snapshot);
        Assert.AreEqual(2, snapshot.Count);
        CollectionAssert.AreEquivalent(new[] { 7, 9 }, snapshot.Replays.ToArray());
        Assert.AreEqual(8L, snapshot.Own[Sbc]);
        Assert.AreEqual(4L, snapshot.Enemy[Goliath]);
        var exposure = snapshot.Pairs.Single();
        Assert.AreEqual((Sbc, Goliath), (exposure.Own, exposure.Enemy));
        Assert.AreEqual(2, exposure.Count);
        Assert.AreEqual(1, exposure.Reactor);
        CollectionAssert.AreEquivalent(new[] { 7, 9 }, exposure.Replays.ToArray());
        caching.AssertNoCacheErrors();
    }

    [TestMethod]
    public async Task BreakpointScenariosShareThePairedSampleUntilDailyExpiry()
    {
        var clock = new ImpactClock();
        await using var fixture = await TestFixture.CreateAsync(clock);
        var service = await SeedProfiles(fixture);
        await SeedPair(fixture, 1);
        var request = new UpgradeBreakpointRequest(PilotRequest(), UpgradeDirection.Weapons, 0);
        var original = await service.GetUpgradeBreakpoints(request);
        Assert.AreEqual(1, original.EligiblePairs);

        await SeedPair(fixture, 2);
        clock.Now = clock.Now.AddHours(23);
        var changed = await service.GetUpgradeBreakpoints(request with { EnemyLevel = 2 });
        Assert.AreEqual(1, changed.EligiblePairs);
        Assert.AreEqual(1, changed.Matchups.Single(m => m.Weapon == "Mini Yamato Gun").ResearchedPairs);
        var rebuilt = await service.GetUpgradeBreakpoints(request);
        Assert.AreEqual(JsonSerializer.Serialize(original), JsonSerializer.Serialize(rebuilt));

        clock.Now = clock.Now.AddHours(1);
        var refreshed = await service.GetUpgradeBreakpoints(request with { EnemyLevel = 3 });
        Assert.AreEqual(2, refreshed.EligiblePairs);
        Assert.AreEqual(2, refreshed.DistinctReplays);
    }

    [TestMethod]
    public async Task PairedSample_CountsOpposingSlotsOnceAndFiltersOnlySelectedSide()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var service = await SeedProfiles(fixture);
        await SeedPair(fixture, 1);
        AddPosition(fixture, 1, 2, Commander.Horner, Sbc);
        AddPosition(fixture, 1, 5, Commander.Nova, Goliath, 1200);
        AddPosition(fixture, 1, 3, Commander.Nova, "EliteMarine");
        AddPosition(fixture, 1, 6, Commander.Horner, "HornerDeimosVikingAssault");
        var db = fixture.Context;
        db.ReplayPlayerRatings.Add(new ReplayPlayerRating
        {
            ReplayRating = new ReplayRating { ReplayId = 1, RatingType = RatingType.All },
            ReplayPlayerId = 1001, PlayerId = 1001, RatingBefore = 1800, RatingType = RatingType.All
        });
        await db.SaveChangesAsync();

        var builds = PilotRequest();
        var scenario = new UpgradeBreakpointRequest(builds, UpgradeDirection.Weapons, 0);
        var result = await service.GetUpgradeBreakpoints(scenario);
        Assert.AreEqual(3, result.EligiblePairs);
        Assert.AreEqual(1, result.DistinctReplays);
        var match = result.Matchups.Single(p => p.Weapon == "Mini Yamato Gun");
        Assert.AreEqual(2, match.PairCount);
        Assert.AreEqual(1, match.ReplayCount);
        Assert.AreEqual(1, match.ResearchedPairs);
        Assert.AreEqual(2.0 / 3, match.Exposure, .00001);
        Assert.AreEqual(BreakpointEvidence.LimitedData, match.Evidence);
        Assert.AreEqual("EliteMarine", result.Matchups.Single(p => p.Weapon == "Gatling Cannon").EnemyRaw);
        var composition = await service.GetBuildResponse(builds);
        Assert.AreEqual(3, composition.Stats.CmdrCount);
        Assert.AreEqual(2.67, composition.Units.Single(u => u.RawName == Sbc).Count);
        var upgrade = (await service.GetUpgradeTimings(builds, true)).Single();
        Assert.AreEqual(33.33, upgrade.UsagePercent);

        builds.Players = [CreatePlayerDto(1002)];
        Assert.AreEqual(1, (await service.GetUpgradeBreakpoints(scenario)).EligiblePairs);
        builds.Players = [CreatePlayerDto(1001)];
        builds.Breakpoint = Breakpoint.Min5;
        var early = await service.GetUpgradeBreakpoints(scenario with { Direction = UpgradeDirection.Armor, EnemyLevel = 1 });
        Assert.AreEqual("HornerHellion", early.Matchups.Single().OwnRaw);
        builds.Interest = Commander.Nova;
        builds.Versus = Commander.Horner;
        builds.Players = [CreatePlayerDto(1004)];
        var reverse = await service.GetUpgradeBreakpoints(scenario);
        Assert.AreEqual("Vehicle/ship Weapons", reverse.Matchups.Single().UpgradeLine);
        Assert.AreEqual("HornerHellion", reverse.Matchups.Single().EnemyRaw);
    }

    [TestMethod]
    public async Task PairedSample_RejectsMissingEmptyAmbiguousWrongOpponentAndLeavers()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var service = await SeedProfiles(fixture);
        for (int i = 1; i <= 5; i++) await SeedPair(fixture, i);
        await SeedPair(fixture, 6, LeaverType.OneLeaver);
        var db = fixture.Context;
        ReplayPlayer Opp(int i) => db.ReplayPlayers.Local.Single(p => p.ReplayPlayerId == 1000 * i + 4);
        Opp(1).Spawns.Single(s => s.Breakpoint == Breakpoint.All).Units.Clear();
        Opp(2).Spawns.Add(new Spawn { Breakpoint = Breakpoint.All, Units = fixture.CreateSpawnUnits([(Goliath, 1)]) });
        Opp(3).Race = Commander.Terran;
        Opp(4).GamePos = 5;
        Opp(5).Spawns.Clear();
        await db.SaveChangesAsync();
        var builds = PilotRequest();
        var request = new UpgradeBreakpointRequest(builds, UpgradeDirection.Weapons, 0);
        Assert.AreEqual(0, (await service.GetUpgradeBreakpoints(request)).EligiblePairs);
        builds.WithLeavers = true;
        Assert.AreEqual(1, (await service.GetUpgradeBreakpoints(request)).EligiblePairs);
    }

    [TestMethod]
    public async Task CompositionPreservesGalleonFormsAndCombinesAliasesBeforeRounding()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await fixture.AddDsUnitAsync("Assault Galleon", Commander.Horner, 440, 500);
        await fixture.AddDsUnitAsync("Reaper", Commander.Horner, 55, 60);
        for (int i = 1; i <= 3; i++)
            await fixture.SeedReplayPlayerAsync(i, i, Commander.Horner, Commander.Nova,
                gametime: DateTime.UtcNow, allUnits: i switch
                {
                    1 => [("HornerReaper", 1), ("HornerAssaultGalleon", 3)],
                    2 => [("Reaper", 1), ("HornerAssaultGalleonUpgraded", 3)],
                    _ => [("FutureUnit", 1)]
                });
        var request = PilotRequest();
        var result = await fixture.Service.GetBuildResponse(request);
        var reaper = result.Units.Single(u => u.Name == "Reaper");
        Assert.AreEqual(.67, reaper.Count);
        Assert.IsFalse(result.Units.Single(u => u.Name == "FutureUnit").HasProfile);
        var hulls = result.Units.Where(u => u.Name == "Assault Galleon").ToList();
        CollectionAssert.AreEquivalent(new[] { "Assault Galleon Base", "Assault Galleon Upgraded" },
            hulls.Select(u => u.Label).ToArray());
        Assert.IsTrue(hulls.All(u => u.Cost == 440 && u.Life == 500));
        double total = result.Units.Sum(u => u.Cost);
        Assert.AreEqual(916.85, total, .001);
        Assert.AreEqual(47, (int)(hulls[0].Cost * 100 / total));

        fixture.Context.DsUnits.Single(u => u.Name == "Assault Galleon").Cost++;
        await fixture.Context.SaveChangesAsync();
        var updated = await fixture.Service.GetBuildResponse(request);
        Assert.AreEqual(918.85, updated.Units.Sum(u => u.Cost), .001);
    }

    [TestMethod]
    public async Task RawVariants_DoNotMergeAfterCompositionLookup()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var service = await SeedProfiles(fixture);
        await fixture.SeedReplayPlayerAsync(1, 1, Commander.Horner, Commander.Nova, gametime: DateTime.UtcNow,
            allUnits: [("HornerDeimosVikingFighter", 2), ("HornerDeimosVikingAssault", 1)]);
        var opponent = AddPosition(fixture, 1, 4, Commander.Nova, "RaidLiberator");
        opponent.Spawns.First().Units.Add(fixture.CreateSpawnUnits([("EliteMarine", 3)]).Single());
        await fixture.Context.SaveChangesAsync();
        var builds = PilotRequest();
        var result = await service.GetUpgradeBreakpoints(new(builds, UpgradeDirection.Weapons, 0));
        Assert.AreEqual(2, result.Matchups.Count);
        Assert.AreEqual("RaidLiberator", result.Matchups.Single(p => p.OwnRaw.EndsWith("Fighter")).EnemyRaw);
        Assert.AreEqual("EliteMarine", result.Matchups.Single(p => p.OwnRaw.EndsWith("Assault")).EnemyRaw);
        var units = (await service.GetBuildResponse(builds)).Units;
        Assert.AreEqual(1, units.Select(u => u.Name).Distinct().Count());
        Assert.AreEqual(2, units.Select(u => u.Form).Distinct().Count());
    }

    [TestMethod]
    public async Task BalanceAndReviewChanges_DisableWarmPriorityAndRefreshCost()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var service = await SeedProfiles(fixture);
        for (int i = 1; i <= 10; i++) await SeedPair(fixture, i);
        var builds = PilotRequest();
        var request = new UpgradeBreakpointRequest(builds, UpgradeDirection.Weapons, 0);
        async Task<UpgradeMatchup> Load() => (await service.GetUpgradeBreakpoints(request)).Matchups.Single(p => p.Weapon == "Mini Yamato Gun");
        Assert.AreEqual(UpgradePriority.High, (await Load()).Changes[1].Priority);
        var composition = await service.GetBuildResponse(builds);
        var db = fixture.Context;
        var factory = new TestDbContextFactory<DsstatsContext>(new DbContextOptionsBuilder<DsstatsContext>()
            .UseSqlite(fixture.Connection, o => o.MigrationsAssembly("dsstats.migrations.sqlite")).Options);
        var flagged = new BuildsService(factory, fixture.Caching.Cache, fixture.Caching.Balances, fixture.UnitLifeCostService)
        {
            Publication = service.Publication with
            {
                Revision = service.Publication.Revision with { Review = "hold", ReviewReason = "Pending in-game check." }
            }
        };
        var held = await flagged.GetUpgradeBreakpoints(request);
        Assert.IsTrue(held.Matchups.All(m => m.Evidence == BreakpointEvidence.NeedsReview
            && m.Changes.All(c => c.Priority == UpgradePriority.Unranked && c.IncrementalCost == null)));

        var strict = new BuildsService(factory, fixture.Caching.Cache, fixture.Caching.Balances, fixture.UnitLifeCostService,
            new BreakpointThresholds(MinimumReplays: 11)) { Publication = service.Publication };
        var limited = await strict.GetUpgradeBreakpoints(request);
        Assert.AreEqual(BreakpointEvidence.LimitedData, limited.Matchups.Single(p => p.Weapon == "Mini Yamato Gun").Evidence);
        Assert.AreEqual(UpgradePriority.High, (await Load()).Changes[1].Priority);
        var unit = db.DsUnits.Local.Single(u => u.Name == "Sovereign Battlecruiser");
        unit.Cost++;
        unit.Weapons.Single(w => w.Name == "Mini Yamato Gun").Damage++;
        await db.SaveChangesAsync();
        var changed = await Load();
        Assert.AreEqual(BreakpointEvidence.NeedsReview, changed.Evidence);
        Assert.AreEqual(UpgradePriority.Unranked, changed.Changes[1].Priority);
        Assert.AreEqual(composition.Units.Single().Cost + 4, (await service.GetBuildResponse(builds)).Units.Single().Cost);
        unit.Cost--;
        unit.Weapons.Single(w => w.Name == "Mini Yamato Gun").Damage--;
        await db.SaveChangesAsync();
        Assert.AreEqual(UpgradePriority.High, (await Load()).Changes[1].Priority);
        builds.TimePeriod = TimePeriod.AllTime;
        Assert.IsTrue((await service.GetUpgradeBreakpoints(request)).Historical);
        Assert.AreEqual(UpgradePriority.Unranked, (await Load()).Changes[1].Priority);
        builds.TimePeriod = TimePeriod.Last90Days;
        db.PatchNotes.Add(new PatchNote { SourceKey = "shared", Commander = Commander.None, Content = "Balance review" });
        await db.SaveChangesAsync();
        Assert.AreEqual(BreakpointEvidence.NeedsReview, (await Load()).Evidence);
        Assert.AreEqual(UpgradePriority.Unranked, (await Load()).Changes[1].Priority);
    }

    [TestMethod]
    public async Task HttpProxy_RoundTripsControllerResponse()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var service = await SeedProfiles(fixture);
        await SeedPair(fixture, 1);
        var controller = new BuildsController(service, fixture.UnitLifeCostService);
        using var client = new HttpClient(new ControllerHandler(controller)) { BaseAddress = new("http://localhost/") };
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient("api")).Returns(client);
        var proxy = new apiServices.BuildsService(factory.Object);
        var request = new UpgradeBreakpointRequest(PilotRequest(), UpgradeDirection.Weapons, 2);
        var direct = await service.GetUpgradeBreakpoints(request);
        var forwarded = await proxy.GetUpgradeBreakpoints(request);
        Assert.AreEqual(JsonSerializer.Serialize(direct), JsonSerializer.Serialize(forwarded));
        Assert.IsInstanceOfType<BadRequestObjectResult>((await controller.GetUpgradeBreakpoints(request with { EnemyLevel = 4 })).Result);
    }

    private sealed class ControllerHandler(BuildsController controller) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token)
        {
            Assert.AreEqual(HttpMethod.Post, message.Method);
            Assert.AreEqual("/api10/Builds/upgrade-breakpoints", message.RequestUri!.AbsolutePath);
            var request = await message.Content!.ReadFromJsonAsync<UpgradeBreakpointRequest>(token);
            var action = await controller.GetUpgradeBreakpoints(request!, token);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(((OkObjectResult)action.Result!).Value) };
        }
    }
}

using dsstats.db;
using dsstats.db.UnitModels;
using dsstats.dbServices;
using dsstats.dbServices.Builds;
using dsstats.shared;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace dsstats.tests;

[TestClass]
public sealed partial class BuildsServiceTests
{
    [TestMethod]
    public async Task GetBuildResponse_AndUpgradeTimings_ReturnUpgradeSpendAndAverageTiming()
    {
        await using var fixture = await TestFixture.CreateAsync();
        for (var i = 0; i < 10; i++)
        {
            await fixture.SeedReplayPlayerAsync(
                replayId: i + 1,
                playerId: 101 + i,
                commander: Commander.Abathur,
                oppCommander: Commander.Alarak,
                min5UpgradeSpent: i < 5 ? 100 : 300,
                allUpgradeSpent: i < 5 ? 400 : 500,
                min5GasCount: i < 5 ? 1 : 2,
                allGasCount: 3,
                refineries: i < 9
                    ? [i < 5 ? 100 : 200, i < 5 ? 200 : 280, 290]
                    : [200, 280, 400],
                upgrades:
                [
                    ("BlinkTech", i < 5 ? 100 : 200),
                    ("Charge", i < 5 ? 200 : 280),
                    ("VanadiumPlatingController", 150),
                    ("PlayerStateVictory", 250),
                    ("LateUpgrade", 400)
                ]);
        }

        for (var i = 0; i < 9; i++)
        {
            await fixture.AddUpgradeAsync(replayPlayerId: (i + 1) * 1000 + 1, upgradeName: "RareUpgrade", time: 120);
        }

        await fixture.SeedReplayPlayerAsync(
            replayId: 11,
            playerId: 111,
            commander: Commander.Fenix,
            oppCommander: Commander.Alarak,
            min5UpgradeSpent: 900,
            allUpgradeSpent: 900,
            upgrades: [("IgnoredCommanderUpgrade", 120)]);

        var request = CreateRequest(Breakpoint.Min5);
        var response = await fixture.Service.GetBuildResponse(request);
        var timings = await fixture.Service.GetUpgradeTimings(request);
        var anecdotalTimings = await fixture.Service.GetUpgradeTimings(request, includeAnecdotal: true);
        var gasTimings = await fixture.Service.GetGasTimings(request);
        var anecdotalGasTimings = await fixture.Service.GetGasTimings(request, includeAnecdotal: true);

        Assert.AreEqual(1.5, response.Stats.Gas, 0.0001);
        Assert.AreEqual(200.0, response.Stats.Upgrades, 0.0001);
        Assert.AreEqual(2, timings.Count);

        var blink = timings.Single(x => x.Upgrade == "BlinkTech");
        Assert.AreEqual(150.0, blink.AverageTimeSeconds, 0.0001);
        Assert.AreEqual(10, blink.Count);
        Assert.AreEqual(100.0, blink.UsagePercent, 0.0001);

        var charge = timings.Single(x => x.Upgrade == "Charge");
        Assert.AreEqual(240.0, charge.AverageTimeSeconds, 0.0001);
        Assert.AreEqual(10, charge.Count);
        Assert.IsFalse(timings.Any(x => x.Upgrade.StartsWith("PlayerState")));
        Assert.IsFalse(timings.Any(x => x.Upgrade == "VanadiumPlatingController"));
        Assert.IsFalse(timings.Any(x => x.Upgrade == "LateUpgrade"));
        Assert.IsFalse(timings.Any(x => x.Upgrade == "RareUpgrade"));
        Assert.AreEqual(3, anecdotalTimings.Count);
        Assert.AreEqual(9, anecdotalTimings.Single(x => x.Upgrade == "RareUpgrade").Count);
        Assert.IsFalse(anecdotalTimings.Any(x => x.Upgrade.StartsWith("PlayerState")));
        Assert.IsFalse(anecdotalTimings.Any(x => x.Upgrade == "VanadiumPlatingController"));
        Assert.IsFalse(anecdotalTimings.Any(x => x.Upgrade == "LateUpgrade"));

        var allTimings = await fixture.Service.GetUpgradeTimings(CreateRequest(Breakpoint.All));
        Assert.IsTrue(allTimings.Any(x => x.Upgrade == "LateUpgrade"));

        Assert.AreEqual(2, gasTimings.Count);
        Assert.AreEqual(150.0, gasTimings.Single(x => x.Gas == 1).AverageTimeSeconds, 0.0001);
        Assert.AreEqual(240.0, gasTimings.Single(x => x.Gas == 2).AverageTimeSeconds, 0.0001);
        Assert.AreEqual(10, gasTimings.Single(x => x.Gas == 1).Count);
        Assert.IsFalse(gasTimings.Any(x => x.Gas == 3));
        Assert.AreEqual(3, anecdotalGasTimings.Count);
        Assert.AreEqual(9, anecdotalGasTimings.Single(x => x.Gas == 3).Count);
        Assert.AreEqual(290.0, anecdotalGasTimings.Single(x => x.Gas == 3).AverageTimeSeconds, 0.0001);

        var allGasTimings = await fixture.Service.GetGasTimings(CreateRequest(Breakpoint.All));
        Assert.IsTrue(allGasTimings.Any(x => x.Gas == 3));
    }

    [TestMethod]
    public async Task GetBuildResponse_UsesCachedUnitLifeCostLookup()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await fixture.AddDsUnitAsync("Vile Roach", Commander.Abathur, cost: 125, life: 145);
        await fixture.AddDsUnitAsync("Vile Roach", Commander.Alarak, cost: 999, life: 999);

        await fixture.SeedReplayPlayerAsync(
            replayId: 50,
            playerId: 501,
            commander: Commander.Abathur,
            oppCommander: Commander.Alarak,
            min5Units: [("VileRoach", 2), ("UnknownUnit", 3)]);

        var response = await fixture.Service.GetBuildResponse(CreateRequest(Breakpoint.Min5));

        var vileRoach = response.Units.Single(unit => unit.Name == "Vile Roach");
        Assert.AreEqual(2, vileRoach.Count);
        Assert.AreEqual(250, vileRoach.Cost);
        Assert.AreEqual(290, vileRoach.Life);

        var unknown = response.Units.Single(unit => unit.Name == "UnknownUnit");
        Assert.AreEqual(3, unknown.Count);
        Assert.AreEqual(0, unknown.Cost);
        Assert.AreEqual(0, unknown.Life);
    }

    [TestMethod]
    public async Task GetBuildResponse_RestoredRawAliases_ResolveCanonicalLifeAndCost()
    {
        await using var fixture = await TestFixture.CreateAsync();
        (string RawName, string CanonicalName, Commander Commander, int Cost, int Life)[] aliases =
        [
            ("SiegeTank", "Siege Tank", Commander.Raynor, 150, 400),
            ("SiegeTank", "Siege Tank", Commander.Swann, 175, 500),
            ("BroodQueen", "Brood Queen", Commander.Stukov, 125, 300),
            ("ShadowGuard", "Shadow Guard", Commander.Vorazun, 200, 250)
        ];

        for (var i = 0; i < aliases.Length; i++)
        {
            var alias = aliases[i];
            await fixture.AddDsUnitAsync(alias.CanonicalName, alias.Commander, alias.Cost, alias.Life);
            await fixture.SeedReplayPlayerAsync(
                replayId: 60 + i,
                playerId: 601 + i,
                commander: alias.Commander,
                oppCommander: Commander.Alarak,
                min5Units: [(alias.RawName, 2)]);
        }

        foreach (var alias in aliases)
        {
            var request = CreateRequest(Breakpoint.Min5);
            request.Interest = alias.Commander;

            var response = await fixture.Service.GetBuildResponse(request);
            var unit = response.Units.Single();

            Assert.AreEqual(alias.CanonicalName, unit.Name);
            Assert.AreEqual(2, unit.Count);
            Assert.AreEqual(alias.Cost * 2, unit.Cost);
            Assert.AreEqual(alias.Life * 2, unit.Life);
        }
    }

    [TestMethod]
    public async Task UnitLifeCostService_DeduplicatesOrdinalNamesOnColdAndWarmReads()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await fixture.AddDsUnitAsync("Duplicate", Commander.Abathur, 100, 200);
        await fixture.AddDsUnitAsync("Duplicate", Commander.Abathur, 100, 200);
        await fixture.AddDsUnitAsync("duplicate", Commander.Abathur, 300, 400);
        for (int i = 0; i < 2; i++)
        {
            var units = await fixture.UnitLifeCostService.GetUnitLifeCosts(Commander.Abathur);
            Assert.AreEqual(2, units.Count);
            Assert.AreEqual(100, units["Duplicate"].Cost);
            Assert.AreEqual(300, units["duplicate"].Cost);
        }
    }

    [TestMethod]
    public async Task UnitLifeCostService_RefreshesDailyAndKeepsPilotProfilesLive()
    {
        var clock = new ImpactClock();
        await using var fixture = await TestFixture.CreateAsync(clock);
        var service = fixture.UnitLifeCostService;
        foreach (var commander in new[] { Commander.Abathur, Commander.Horner, Commander.Nova })
            await fixture.AddDsUnitAsync("Probe", commander, 100, 200);

        var original = await service.GetUnitLifeCosts(Commander.Abathur);
        foreach (var unit in fixture.Context.DsUnits.Where(u => u.Name == "Probe"))
            unit.Cost = 300;
        await fixture.Context.SaveChangesAsync();

        clock.Now = clock.Now.AddHours(23);
        Assert.AreSame(original, await service.GetUnitLifeCosts(Commander.Abathur));
        Assert.AreEqual(100, original["Probe"].Cost);
        foreach (var pilot in new[] { Commander.Horner, Commander.Nova })
            Assert.AreEqual(300, (await service.GetUnitLifeCosts(pilot))["Probe"].Cost);

        clock.Now = clock.Now.AddHours(1);
        Assert.AreEqual(300, (await service.GetUnitLifeCosts(Commander.Abathur))["Probe"].Cost);
    }

    [TestMethod]
    public async Task UnitLifeCostService_CachesProjectionAndSeparatesCommanders()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await fixture.AddDsUnitAsync("SharedName", Commander.Abathur, cost: 100, life: 200);
        await fixture.AddDsUnitAsync("SharedName", Commander.Alarak, cost: 300, life: 400);

        var abathurUnits = await fixture.UnitLifeCostService.GetUnitLifeCosts(Commander.Abathur);
        var alarakUnits = await fixture.UnitLifeCostService.GetUnitLifeCosts(Commander.Alarak);

        Assert.AreEqual(100, abathurUnits["SharedName"].Cost);
        Assert.AreEqual(200, abathurUnits["SharedName"].Life);
        Assert.AreEqual(300, alarakUnits["SharedName"].Cost);
        Assert.AreEqual(400, alarakUnits["SharedName"].Life);

        var dsUnit = fixture.Context.DsUnits.Single(unit => unit.Name == "SharedName" && unit.Commander == Commander.Abathur);
        dsUnit.Cost = 1;
        dsUnit.Life = 2;
        await fixture.Context.SaveChangesAsync();

        var cachedAbathurUnits = await fixture.UnitLifeCostService.GetUnitLifeCosts(Commander.Abathur);

        Assert.AreSame(abathurUnits, cachedAbathurUnits);
        var json = System.Text.Json.JsonSerializer.Serialize(cachedAbathurUnits);
        var copy = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, DsUnitLifeCostDto>>(json);
        Assert.AreEqual(abathurUnits["SharedName"], copy!["SharedName"]);
        Assert.IsFalse(cachedAbathurUnits.ContainsKey("sharedname"));
        Assert.AreEqual(100, cachedAbathurUnits["SharedName"].Cost);
        Assert.AreEqual(200, cachedAbathurUnits["SharedName"].Life);
    }

    [TestMethod]
    public async Task GetUpgradeTimings_AppliesCommanderVersusPlayerRatingAndLeaverFilters()
    {
        await using var fixture = await TestFixture.CreateAsync();
        for (var i = 0; i < 10; i++)
        {
            await fixture.SeedReplayPlayerAsync(
                replayId: 100 + i,
                playerId: 201,
                commander: Commander.Abathur,
                oppCommander: Commander.Alarak,
                ratingBefore: 1800,
                refineries: [120],
                upgrades: [("IncludedUpgrade", 120)]);
            await fixture.SeedReplayPlayerAsync(
                replayId: 200 + i,
                playerId: 202 + i,
                commander: Commander.Abathur,
                oppCommander: Commander.Alarak,
                ratingBefore: 900,
                refineries: [120],
                upgrades: [("LowRatingUpgrade", 120)]);
            await fixture.SeedReplayPlayerAsync(
                replayId: 300 + i,
                playerId: 302 + i,
                commander: Commander.Abathur,
                oppCommander: Commander.Dehaka,
                ratingBefore: 1800,
                refineries: [120],
                upgrades: [("WrongVersusUpgrade", 120)]);
            await fixture.SeedReplayPlayerAsync(
                replayId: 400 + i,
                playerId: 402 + i,
                commander: Commander.Abathur,
                oppCommander: Commander.Alarak,
                leaverType: LeaverType.OneLeaver,
                ratingBefore: 1800,
                refineries: [120],
                upgrades: [("LeaverUpgrade", 120)]);
            await fixture.SeedReplayPlayerAsync(
                replayId: 500 + i,
                playerId: 502 + i,
                commander: Commander.Fenix,
                oppCommander: Commander.Alarak,
                ratingBefore: 1800,
                refineries: [120],
                upgrades: [("WrongCommanderUpgrade", 120)]);
        }

        var request = CreateRequest(Breakpoint.Min5);
        request.Players = [CreatePlayerDto(201)];

        var timings = await fixture.Service.GetUpgradeTimings(request);
        var anecdotalTimings = await fixture.Service.GetUpgradeTimings(request, includeAnecdotal: true);
        var gasTimings = await fixture.Service.GetGasTimings(request);
        var anecdotalGasTimings = await fixture.Service.GetGasTimings(request, includeAnecdotal: true);

        Assert.AreEqual(1, timings.Count);
        Assert.AreEqual("IncludedUpgrade", timings[0].Upgrade);
        Assert.AreEqual(10, timings[0].Count);
        Assert.AreEqual(100.0, timings[0].UsagePercent, 0.0001);
        Assert.AreEqual(1, anecdotalTimings.Count);
        Assert.AreEqual("IncludedUpgrade", anecdotalTimings[0].Upgrade);
        Assert.AreEqual(1, gasTimings.Count);
        Assert.AreEqual(1, gasTimings[0].Gas);
        Assert.AreEqual(10, gasTimings[0].Count);
        Assert.AreEqual(1, anecdotalGasTimings.Count);
        Assert.AreEqual(1, anecdotalGasTimings[0].Gas);

        var ratingRequest = CreateRequest(Breakpoint.Min5);
        ratingRequest.FromRating = 1500;
        ratingRequest.ToRating = 2000;

        var ratingFilteredTimings = await fixture.Service.GetUpgradeTimings(ratingRequest);
        var anecdotalRatingFilteredTimings = await fixture.Service.GetUpgradeTimings(ratingRequest, includeAnecdotal: true);
        var ratingFilteredGasTimings = await fixture.Service.GetGasTimings(ratingRequest);
        var anecdotalRatingFilteredGasTimings = await fixture.Service.GetGasTimings(ratingRequest, includeAnecdotal: true);

        Assert.AreEqual(1, ratingFilteredTimings.Count);
        Assert.AreEqual("IncludedUpgrade", ratingFilteredTimings[0].Upgrade);
        Assert.AreEqual(1, anecdotalRatingFilteredTimings.Count);
        Assert.AreEqual("IncludedUpgrade", anecdotalRatingFilteredTimings[0].Upgrade);
        Assert.AreEqual(1, ratingFilteredGasTimings.Count);
        Assert.AreEqual(1, ratingFilteredGasTimings[0].Gas);
        Assert.AreEqual(1, anecdotalRatingFilteredGasTimings.Count);
        Assert.AreEqual(1, anecdotalRatingFilteredGasTimings[0].Gas);
    }

    [TestMethod]
    [DataRow(TimePeriod.None)]
    [DataRow(TimePeriod.Custom)]
    [DataRow((TimePeriod)999)]
    public async Task GetBuildResponse_UnsupportedTimePeriod_UsesLast90Days(TimePeriod timePeriod)
    {
        await using var fixture = await TestFixture.CreateAsync();
        await fixture.SeedReplayPlayerAsync(
            replayId: 600,
            playerId: 601,
            commander: Commander.Abathur,
            oppCommander: Commander.Alarak,
            gametime: DateTime.UtcNow.AddDays(-1));

        var request = CreateRequest(Breakpoint.Min5);
        request.TimePeriod = timePeriod;
        request.WithSpawnInfo = true;

        var response = await fixture.Service.GetBuildResponse(request);

        Assert.AreEqual(TimePeriod.Last90Days, request.TimePeriod);
        Assert.AreEqual(1, response.Stats.Count);
        Assert.AreEqual(1, response.Replays.Count);
        Assert.AreEqual("hash-600", response.Replays[0].ReplayHash);
    }

    [TestMethod]
    public async Task GetBuildResponse_NullPlayers_IsTreatedAsEmpty()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await fixture.SeedReplayPlayerAsync(
            replayId: 610,
            playerId: 611,
            commander: Commander.Abathur,
            oppCommander: Commander.Alarak,
            gametime: DateTime.UtcNow.AddDays(-1));

        var request = CreateRequest(Breakpoint.Min5);
        request.TimePeriod = TimePeriod.Last90Days;
        request.WithSpawnInfo = true;
        request.Players = null!;

        var response = await fixture.Service.GetBuildResponse(request);

        Assert.IsNotNull(request.Players);
        Assert.AreEqual(1, response.Replays.Count);
    }

    [TestMethod]
    public async Task GetBuildResponse_WithSpawnInfo_UsesDistinctCacheEntries()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await fixture.SeedReplayPlayerAsync(
            replayId: 620,
            playerId: 621,
            commander: Commander.Abathur,
            oppCommander: Commander.Alarak,
            gametime: DateTime.UtcNow.AddDays(-1));

        var withoutSpawnInfo = CreateRequest(Breakpoint.Min5);
        withoutSpawnInfo.TimePeriod = TimePeriod.Last90Days;
        var withoutReplays = await fixture.Service.GetBuildResponse(withoutSpawnInfo);

        var withSpawnInfo = CreateRequest(Breakpoint.Min5);
        withSpawnInfo.TimePeriod = TimePeriod.Last90Days;
        withSpawnInfo.WithSpawnInfo = true;
        var withReplays = await fixture.Service.GetBuildResponse(withSpawnInfo);

        Assert.AreEqual(0, withoutReplays.Replays.Count);
        Assert.AreEqual(1, withReplays.Replays.Count);
    }

    [TestMethod]
    public async Task ReplayPreviewRequiresTheSelectedPlayersSpawnAndKeepsTheirSlot()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await fixture.SeedReplayPlayerAsync(1, 1001, Commander.Abathur, Commander.Alarak,
            leaverType: LeaverType.OneLeaver);
        fixture.Context.ReplayPlayers.Local.Single().Duration = 350;
        var teammate = AddPosition(fixture, 1, 2, Commander.Abathur, "Roach");
        teammate.OppRace = Commander.Alarak;
        teammate.Spawns.Add(new() { Breakpoint = Breakpoint.Min10 });
        await fixture.Context.SaveChangesAsync();

        var request = CreateRequest(Breakpoint.Min10);
        request.WithSpawnInfo = true;
        request.WithLeavers = true;
        request.Players = [CreatePlayerDto(1001)];
        var missing = await fixture.Service.GetBuildResponse(request);
        Assert.AreEqual(0, missing.Stats.Count);
        Assert.IsEmpty(missing.Replays);

        request.Players.Clear();
        var present = await fixture.Service.GetBuildResponse(request);
        Assert.AreEqual(1, present.Stats.Count);
        Assert.AreEqual(2, present.Replays.Single().PlayerPos);
    }

    [TestMethod]
    public async Task GetBuildResponse_ReplayPreview_AppliesFiltersOrderAndLimit()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var now = DateTime.UtcNow;
        for (var i = 0; i < 12; i++)
        {
            await fixture.SeedReplayPlayerAsync(
                replayId: 700 + i,
                playerId: 701,
                commander: Commander.Abathur,
                oppCommander: Commander.Alarak,
                ratingBefore: 1800,
                gametime: now.AddMinutes(-i));
        }

        await fixture.SeedReplayPlayerAsync(
            replayId: 720,
            playerId: 701,
            commander: Commander.Abathur,
            oppCommander: Commander.Dehaka,
            ratingBefore: 1800,
            gametime: now.AddMinutes(1));
        await fixture.SeedReplayPlayerAsync(
            replayId: 721,
            playerId: 701,
            commander: Commander.Abathur,
            oppCommander: Commander.Alarak,
            ratingBefore: 1000,
            gametime: now.AddMinutes(2));
        await fixture.SeedReplayPlayerAsync(
            replayId: 722,
            playerId: 701,
            commander: Commander.Abathur,
            oppCommander: Commander.Alarak,
            ratingBefore: 1800,
            duration: 500,
            gametime: now.AddMinutes(3));

        foreach (var player in fixture.Context.ReplayPlayers.Local.Where(p => p.Duration >= 600))
            player.Spawns.Add(new() { Breakpoint = Breakpoint.Min10 });
        await fixture.Context.SaveChangesAsync();

        var request = CreateRequest(Breakpoint.Min10);
        request.TimePeriod = TimePeriod.Last90Days;
        request.WithSpawnInfo = true;
        request.FromRating = 1500;
        request.ToRating = 2000;
        request.Players = [CreatePlayerDto(701)];

        var response = await fixture.Service.GetBuildResponse(request);

        Assert.AreEqual(10, response.Replays.Count);
        CollectionAssert.AreEqual(
            Enumerable.Range(700, 10).Select(id => $"hash-{id}").ToList(),
            response.Replays.Select(replay => replay.ReplayHash).ToList());
    }

    [TestMethod]
    public async Task GetBuildResponse_CanceledRequest_ReturnsEmptyResponse()
    {
        await using var fixture = await TestFixture.CreateAsync();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var response = await fixture.Service.GetBuildResponse(
            CreateRequest(Breakpoint.Min5),
            cancellation.Token);

        Assert.AreEqual(0, response.Stats.Count);
        Assert.AreEqual(0, response.Replays.Count);
    }

    private static BuildsRequest CreateRequest(Breakpoint breakpoint)
    {
        return new()
        {
            RatingType = RatingType.Commanders,
            TimePeriod = TimePeriod.AllTime,
            Interest = Commander.Abathur,
            Versus = Commander.Alarak,
            FromRating = Data.MinBuildRating,
            ToRating = Data.MaxBuildRating,
            Breakpoint = breakpoint,
            WithSpawnInfo = false
        };
    }

    private static PlayerDto CreatePlayerDto(int playerId)
    {
        return new()
        {
            PlayerId = playerId,
            Name = $"Player{playerId}",
            ToonId = new() { Region = 1, Realm = 1, Id = playerId }
        };
    }

    private sealed class TestFixture : IAsyncDisposable
    {
        private readonly Dictionary<string, Upgrade> upgrades = [];
        private readonly Dictionary<string, Unit> units = [];

        private TestFixture(
            SqliteConnection connection,
            DsstatsContext context,
            BuildsService service,
            UnitLifeCostService unitLifeCostService,
            TestCache cache)
        {
            Connection = connection;
            Context = context;
            Service = service;
            UnitLifeCostService = unitLifeCostService;
            Caching = cache;
        }

        public SqliteConnection Connection { get; }
        public DsstatsContext Context { get; }
        public BuildsService Service { get; }
        public UnitLifeCostService UnitLifeCostService { get; }
        public TestCache Caching { get; }

        public static async Task<TestFixture> CreateAsync(TimeProvider? clock = null, int? maximumPayloadBytes = null)
        {
            var connection = new SqliteConnection("Filename=:memory:");
            await connection.OpenAsync();

            var options = new DbContextOptionsBuilder<DsstatsContext>()
                .UseSqlite(connection, o => o.MigrationsAssembly("dsstats.migrations.sqlite"))
                .Options;

            var context = new DsstatsContext(options);
            var contextFactory = new TestDbContextFactory<DsstatsContext>(options);
            await context.Database.EnsureDeletedAsync();
            await context.Database.MigrateAsync();

            var cache = new TestCache(clock, maximumPayloadBytes);
            var unitLifeCostService = new UnitLifeCostService(contextFactory, cache.Cache);
            var service = new BuildsService(contextFactory, cache.Cache, cache.Balances, unitLifeCostService, clock: clock);
            return new TestFixture(connection, context, service, unitLifeCostService, cache);
        }

        public async Task AddDsUnitAsync(string name, Commander commander, int cost, int life)
        {
            Context.DsUnits.Add(new DsUnit
            {
                Name = name,
                Commander = commander,
                Cost = cost,
                Life = life
            });

            await Context.SaveChangesAsync();
        }

        public async Task SeedReplayPlayerAsync(
            int replayId,
            int playerId,
            Commander commander,
            Commander oppCommander,
            int min5UpgradeSpent = 100,
            int allUpgradeSpent = 100,
            int min5GasCount = 0,
            int allGasCount = 0,
            double ratingBefore = 1800,
            LeaverType leaverType = LeaverType.None,
            RatingType ratingType = RatingType.Commanders,
            int duration = 900,
            DateTime? gametime = null,
            int[]? refineries = null,
            (string Upgrade, int Time)[]? upgrades = null,
            (string Unit, int Count)[]? min5Units = null,
            (string Unit, int Count)[]? allUnits = null)
        {
            upgrades ??= [];
            refineries ??= [];
            min5Units ??= [];
            allUnits ??= [];

            var replayPlayerId = replayId * 1000 + 1;
            var replayRatingId = replayId * 10;
            var player = Context.Players.Local.FirstOrDefault(x => x.PlayerId == playerId)
                ?? await Context.Players.FindAsync(playerId);
            var addPlayer = player is null;
            player ??= new Player
            {
                PlayerId = playerId,
                Name = $"Player{playerId}",
                ToonId = new ToonId { Region = 1, Realm = 1, Id = playerId }
            };
            var replay = new Replay
            {
                ReplayId = replayId,
                FileName = $"Replay-{replayId}.SC2Replay",
                Title = $"Replay {replayId}",
                Version = "1.0",
                GameMode = GameMode.Commanders,
                RegionId = 1,
                TE = false,
                PlayerCount = 6,
                Gametime = gametime ?? new DateTime(2026, 1, 1).AddDays(replayId),
                BaseBuild = 90000,
                Duration = duration,
                WinnerTeam = 1,
                ReplayHash = $"hash-{replayId}",
                CompatHash = $"compat-{replayId}",
                Imported = new DateTime(2026, 1, 1).AddDays(replayId).AddMinutes(1),
                Uploaded = true
            };
            var replayPlayer = new ReplayPlayer
            {
                ReplayPlayerId = replayPlayerId,
                Name = player.Name,
                Race = commander,
                SelectedRace = commander,
                OppRace = oppCommander,
                TeamId = 1,
                GamePos = 1,
                Duration = replay.Duration,
                Result = PlayerResult.Win,
                ReplayId = replayId,
                PlayerId = playerId,
                Refineries = refineries,
                Spawns =
                [
                    new()
                    {
                        Breakpoint = Breakpoint.Min5,
                        GasCount = min5GasCount,
                        UpgradeSpent = min5UpgradeSpent,
                        Units = CreateSpawnUnits(min5Units)
                    },
                    new()
                    {
                        Breakpoint = Breakpoint.All,
                        GasCount = allGasCount,
                        UpgradeSpent = allUpgradeSpent,
                        Units = CreateSpawnUnits(allUnits)
                    }
                ]
            };

            foreach (var upgrade in upgrades)
            {
                replayPlayer.Upgrades.Add(new PlayerUpgrade
                {
                    Gameloop = upgrade.Time,
                    Upgrade = GetUpgrade(upgrade.Upgrade)
                });
            }

            if (addPlayer)
            {
                Context.Players.Add(player);
            }
            Context.Replays.Add(replay);
            Context.ReplayPlayers.Add(replayPlayer);
            Context.ReplayRatings.Add(new ReplayRating
            {
                ReplayRatingId = replayRatingId,
                RatingType = ratingType,
                LeaverType = leaverType,
                ExpectedWinProbability = 0.5,
                AvgRating = 1800,
                ReplayId = replayId
            });
            Context.ReplayPlayerRatings.Add(new ReplayPlayerRating
            {
                ReplayPlayerRatingId = replayId * 10000 + 1,
                RatingType = ratingType,
                RatingBefore = ratingBefore,
                RatingDelta = 5,
                ExpectedDelta = 0,
                Games = 10,
                ReplayRatingId = replayRatingId,
                ReplayPlayerId = replayPlayerId,
                PlayerId = playerId
            });

            await Context.SaveChangesAsync();
        }

        public async Task AddUpgradeAsync(int replayPlayerId, string upgradeName, int time)
        {
            var replayPlayer = Context.ReplayPlayers.Local.First(x => x.ReplayPlayerId == replayPlayerId);
            replayPlayer.Upgrades.Add(new PlayerUpgrade
            {
                Gameloop = time,
                Upgrade = GetUpgrade(upgradeName)
            });

            await Context.SaveChangesAsync();
        }

        private Upgrade GetUpgrade(string name)
        {
            if (upgrades.TryGetValue(name, out var upgrade))
            {
                return upgrade;
            }

            upgrade = new Upgrade { Name = name };
            upgrades[name] = upgrade;
            return upgrade;
        }

        public List<SpawnUnit> CreateSpawnUnits((string Unit, int Count)[] spawnUnits)
        {
            return spawnUnits
                .Select(unit => new SpawnUnit
                {
                    Count = unit.Count,
                    Unit = GetUnit(unit.Unit)
                })
                .ToList();
        }

        private Unit GetUnit(string name)
        {
            if (units.TryGetValue(name, out var unit))
            {
                return unit;
            }

            unit = Context.Units.Local.FirstOrDefault(existing => existing.Name == name)
                ?? new Unit { Name = name };
            units[name] = unit;
            return unit;
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await Connection.DisposeAsync();
            Caching.Dispose();
        }
    }
}

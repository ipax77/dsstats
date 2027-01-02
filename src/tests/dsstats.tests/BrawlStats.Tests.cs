using dsstats.api.Controllers;
using dsstats.db;
using dsstats.dbServices.Stats;
using dsstats.shared;
using dsstats.shared.Interfaces;
using dsstats.weblib.Stats;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using static dsstats.tests.SynergyStatsProviderTests;

namespace dsstats.tests;

[TestClass]
public sealed class BrawlStatsTests
{
    private static readonly DateTime Date = new(2025, 1, 5, 12, 0, 0);
    private static StatsRequest Request(params string[] modifiers) => new()
    {
        Type = StatsType.Brawl, RatingType = RatingType.Brawl, TimePeriod = TimePeriod.AllTime,
        Brawl = new() { Modifiers = modifiers }
    };

    private static void Add(DsstatsContext db, int id, params BrawlModifier[] modifiers) =>
        db.ReplayBrawlModifiers.AddRange(modifiers.Select((m, i) => new ReplayBrawlModifier
        {
            ReplayId = id, Ordinal = i, ModifierId = m
        }));

    private sealed class QueryCount : DbCommandInterceptor
    {
        public int Reads { get; set; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Reads++;
            return ValueTask.FromResult(result);
        }
    }

    // Both concurrency tests block a thread-pool worker inside the calculation.
    // Run them in isolation so other tests cannot starve the cache or its waiters.
    [TestMethod]
    [DoNotParallelize]
    public async Task ConcurrentMatrixMissesShareWorkOnlyWithinTheSameSnapshotAndKey()
    {
        var matrices = new BrawlMatrixCache();
        var key = new string('a', 1500);
        using var caller = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        int calls = 0;
        BrawlStatsResponse Calculate(CancellationToken ct)
        {
            Interlocked.Increment(ref calls);
            started.TrySetResult();
            if (!resume.Wait(TimeSpan.FromSeconds(10), ct)) throw new TimeoutException();
            return new();
        }

        var first = matrices.GetAsync(key, Calculate, caller.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var second = matrices.GetAsync(key, Calculate, default);
            var third = matrices.GetAsync(key, Calculate, default);
            caller.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => first.WaitAsync(TimeSpan.FromSeconds(5)));

            var next = new BrawlMatrixCache();
            var refreshed = await next.GetAsync(key, _ => new(), default)
                .WaitAsync(TimeSpan.FromSeconds(5));
            var other = await matrices.GetAsync("other", _ => new(), default)
                .WaitAsync(TimeSpan.FromSeconds(5));
            resume.Set();
            var result = await second;
            Assert.AreSame(result, await third);
            Assert.AreSame(result, await matrices.GetAsync(key, Calculate, default));
            Assert.AreNotSame(other, result);
            Assert.AreNotSame(refreshed, result);
            Assert.AreSame(refreshed, await next.GetAsync(key, Calculate, default));
            Assert.AreEqual(1, calls);
        }
        finally
        {
            resume.Set();
        }
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task CancelledAndFailedMatrixCalculationsCanBeRetried()
    {
        var matrices = new BrawlMatrixCache();
        using var caller = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = matrices.GetAsync("matrix", ct =>
        {
            started.SetResult();
            try
            {
                if (!ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(10))) throw new TimeoutException();
                ct.ThrowIfCancellationRequested();
                return new();
            }
            finally { stopped.SetResult(); }
        }, caller.Token);
        using var last = new CancellationTokenSource();
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var joined = matrices.GetAsync("matrix", _ => throw new AssertFailedException(), last.Token);
            caller.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled);
            Assert.IsFalse(stopped.Task.IsCompleted);
            last.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => joined);
        }
        finally
        {
            caller.Cancel();
            last.Cancel();
        }
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await matrices.GetAsync("matrix", _ => throw new InvalidOperationException(), default));
        var retry = await matrices.GetAsync("matrix", _ => new(), default);
        Assert.AreSame(retry, await matrices.GetAsync("matrix", _ => throw new AssertFailedException(), default));
    }

    [TestMethod]
    public async Task MatrixCacheIsBoundedAndCancellationDoesNotReplaceTheSnapshot()
    {
        var counter = new QueryCount();
        await using var fixture = await TestFixture.CreateAsync(counter);
        await SeedReplayAsync(fixture.Context, 1, Date, GameMode.BrawlCommanders, ratingType: RatingType.Brawl);
        counter.Reads = 0;
        var provider = new BrawlStatsProvider(fixture.ContextFactory, fixture.Caching.Cache);
        var requests = Enumerable.Range(1, 33).Select(i => Request($"Modifier{i}")).ToArray();
        var responses = new List<BrawlStatsResponse>();
        foreach (var request in requests)
            responses.Add(await provider.GetStatsAsync(request));

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => provider.GetStatsAsync(requests[0], cancellation.Token));
        int reused = 0;
        for (int i = 0; i < requests.Length; i++)
        {
            var next = await provider.GetStatsAsync(requests[i]);
            if (ReferenceEquals(next, responses[i])) reused++;
            Assert.AreEqual(responses[i].AsOfUtc, next.AsOfUtc);
        }
        Assert.IsTrue(reused is > 0 and <= 32);
        Assert.AreEqual(2, counter.Reads);
    }

    [TestMethod]
    public async Task SnapshotUsesTwoQueriesPerPopulatedBatchAndPicksUpEnrichmentOnRefresh()
    {
        var counter = new QueryCount();
        await using var fixture = await TestFixture.CreateAsync(counter);
        using var caching = new TestCache(maximumPayloadBytes: 128);
        var db = fixture.Context;
        var provider = new BrawlStatsProvider(fixture.ContextFactory, caching.Cache);
        await SeedReplayAsync(db, 1, Date, GameMode.BrawlCommanders, ratingType: RatingType.Brawl);
        counter.Reads = 0;
        var first = await provider.GetStatsAsync(Request());
        Assert.AreEqual(1, first.Coverage.Scheduled);
        Assert.AreEqual(2, counter.Reads);
        Add(db, 1, BrawlModifier.Bastion);
        for (int id = 2; id <= 5; id++)
            await SeedReplayAsync(db, id, Date, GameMode.BrawlCommanders, ratingType: RatingType.Brawl);

        counter.Reads = 0;
        var request = Request();
        request.Brawl = new() { IncludeScheduled = false };
        Assert.AreEqual(0, (await provider.GetStatsAsync(request)).Coverage.Known);
        Assert.AreEqual(0, counter.Reads);
        await caching.Cache.RemoveAsync(BrawlStatsProvider.SnapshotKey);
        var refreshed = await provider.GetStatsAsync(Request());
        Assert.AreEqual(1, refreshed.Coverage.Decoded);
        Assert.AreEqual(4, refreshed.Coverage.Scheduled);
        Assert.AreEqual(1, refreshed.Columns.Single(c => c.Key == "Bastion").Games);
        Assert.AreEqual(2, counter.Reads);
        caching.AssertNoCacheErrors();
    }

    [TestMethod]
    public async Task ZeratulIsExcludedFromBrawlStatsWithoutDroppingOtherPlayers()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await SeedReplayAsync(fixture.Context, 1, Date, GameMode.BrawlCommanders, ratingType: RatingType.Brawl,
            team2: [Commander.Dehaka, Commander.Zagara, Commander.Zeratul]);
        var provider = new BrawlStatsProvider(fixture.ContextFactory, fixture.Caching.Cache);
        var request = Request("Aura");
        var result = await provider.GetStatsAsync(request);

        Assert.AreEqual(1, result.Coverage.ExcludedCommanders);
        Assert.AreEqual(5, result.Baselines.Values.Sum(sample => sample.Appearances));
        Assert.IsFalse(result.Baselines.ContainsKey(Commander.Zeratul));
        var aura = result.Columns.Single(column => column.Key == "Aura");
        Assert.IsFalse(aura.Cells.ContainsKey(Commander.Zeratul));
        Assert.AreEqual(1, aura.Cells[Commander.Zagara].With.Appearances);

        request.Interest = Commander.Zeratul;
        request.Brawl = request.Brawl! with { View = BrawlStatsView.Examples };
        Assert.IsNotNull(BrawlStatsOptions.Validate(request));
    }

    [TestMethod]
    public async Task RepeatsMirrorsAndUnknownGamesKeepSeparateDenominators()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var db = fixture.Context;
        await SeedReplayAsync(db, 1, Date, GameMode.BrawlCommanders, ratingType: RatingType.Brawl,
            team2: [Commander.Abathur, Commander.Random, Commander.Horner]);
        db.Replays.Local.Single().TE = true;
        db.ReplayRatings.Add(new ReplayRating
        {
            ReplayRatingId = 11, ReplayId = 1, RatingType = RatingType.All,
            ReplayPlayerRatings = db.ReplayPlayers.Local.Select(p => new ReplayPlayerRating
            {
                ReplayPlayerId = p.ReplayPlayerId, PlayerId = p.PlayerId, RatingType = RatingType.All, RatingDelta = 99
            }).ToList()
        });
        Add(db, 1, BrawlModifier.Synergy, BrawlModifier.Aura, BrawlModifier.Aura,
            BrawlModifier.Bastion, BrawlModifier.Aura, BrawlModifier.Aura);
        await SeedReplayAsync(db, 2, Date, GameMode.BrawlCommanders, ratingType: RatingType.Brawl); // scheduled Aura
        await SeedReplayAsync(db, 3, Date.AddYears(-1), GameMode.BrawlCommanders, ratingType: RatingType.Brawl);
        await SeedReplayAsync(db, 4, Date, GameMode.BrawlCommanders, ratingType: RatingType.Brawl);
        db.ReplayBrawlModifiers.Add(new() { ReplayId = 4, UnknownName = "FutureModifier" });
        await db.SaveChangesAsync();

        var provider = new BrawlStatsProvider(fixture.ContextFactory, fixture.Caching.Cache);
        var service = new StatsService([provider]);
        var result = await service.GetStatsAsync<BrawlStatsResponse>(StatsType.Brawl, Request());
        Assert.AreEqual(4, result.Coverage.Total);
        Assert.AreEqual(3, result.Coverage.Known);
        Assert.AreEqual(3, result.History.Sum(r => r.Games));
        Assert.AreEqual(1, result.History.Single(r => r.AuraSlots == 4).Games);
        Assert.AreEqual(1, result.Coverage.ExcludedCommanders);
        Assert.AreEqual(4, result.Baselines[Commander.Abathur].Appearances);
        BrawlCell Cell(BrawlStatsResponse r, string key) => r.Columns.Single(x => x.Key == key).Cells[Commander.Abathur];
        Assert.AreEqual(3, Cell(result, "Aura").With.Appearances);
        Assert.AreEqual(1, Cell(result, "FutureModifier").With.Appearances);
        var bastion = Cell(result, "Bastion");
        Assert.AreEqual(2, bastion.With.Appearances);
        Assert.AreEqual(1, bastion.With.Wins);
        Assert.AreEqual(2.5, bastion.With.AvgGain);
        Assert.AreEqual(1, bastion.With.Replays);
        Assert.AreEqual(1, bastion.Companions["Aura"]);
        Assert.AreEqual(2, bastion.Without.Replays);
        Assert.AreEqual(bastion.With, Cell(result, "Synergy").With);
        Assert.IsNull(bastion.AdjustedGain);
        var stack = Request("Aura", "Aura", "Aura", "Aura");
        var stacked = await provider.GetStatsAsync(stack);
        Assert.AreEqual(2, stacked.Columns[0].Cells[Commander.Abathur].With.Appearances);
        Assert.AreEqual(1, stacked.Columns[0].Cells[Commander.Abathur].Without.Replays);
        stack.Brawl = stack.Brawl! with { Exact = true };
        Assert.AreEqual(0, (await provider.GetStatsAsync(stack)).Columns[0].Games);

        var request = Request();
        request.Brawl = new() { IncludeScheduled = false };
        var decoded = await provider.GetStatsAsync(request);
        Assert.AreEqual(2, decoded.Coverage.Known);
        Assert.AreEqual(1, Cell(decoded, "Bastion").Without.Replays);
        Assert.AreEqual(2, Cell(decoded, "Aura").With.Appearances);
        Assert.AreSame(decoded, await provider.GetStatsAsync(request));
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            provider.GetStatsAsync(request, new CancellationToken(true)));
    }

    [TestMethod]
    public async Task RosterValidationFiltersAndExamplesUseTheSamePopulation()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var db = fixture.Context;
        for (int id = 1; id <= 14; id++)
        {
            await SeedReplayAsync(db, id, Date.AddDays(id == 1 ? -15 : id),
                id == 8 ? GameMode.BrawlStandard : GameMode.BrawlCommanders, id == 9 ? 4 : 6,
                id == 10 ? RatingType.All : RatingType.Brawl,
                id == 11 ? LeaverType.OneLeaver : LeaverType.None, ratingBefore: id == 2 ? 1400 : 2100);
            Add(db, id, BrawlModifier.Aura);
        }
        db.ReplayRatings.Local.Single(x => x.ReplayId == 12).IsPreRating = true;
        db.ReplayPlayerRatings.Remove(db.ReplayPlayerRatings.Local.Single(x => x.ReplayPlayerId == 13001));
        db.ReplayPlayerRatings.Local.Single(x => x.ReplayPlayerId == 14001).PlayerId = 1402;
        db.Replays.Local.Single(x => x.ReplayId == 3).RegionId = 2;
        await db.SaveChangesAsync();

        var provider = new BrawlStatsProvider(fixture.ContextFactory, fixture.Caching.Cache);
        var request = Request("Aura");
        var matrix = await provider.GetStatsAsync(request);
        Assert.AreEqual(12, matrix.Coverage.Total);
        Assert.AreEqual(1, matrix.Coverage.Unrated);
        Assert.AreEqual(1, matrix.Coverage.Leavers);
        Assert.AreEqual(1, matrix.Coverage.Preliminary);
        Assert.AreEqual(2, matrix.Coverage.InvalidRosters);
        Assert.AreEqual(7, matrix.Coverage.Eligible);
        Assert.AreEqual(2, matrix.History.Count);
        Assert.AreEqual(10, matrix.History.Sum(x => x.Rated));
        Assert.AreEqual(0, matrix.Examples.Count);

        request.Interest = Commander.Abathur;
        request.Brawl = request.Brawl! with { View = BrawlStatsView.Examples };
        var first = await provider.GetStatsAsync(request);
        Assert.AreEqual(7, first.ExampleCount);
        Assert.AreEqual("hash-7", first.Examples[0].ReplayHash);
        Assert.AreEqual(5, first.Examples.Count);
        request.Brawl = request.Brawl with { Page = 1 };
        var last = await provider.GetStatsAsync(request);
        Assert.AreEqual(2, last.Examples.Count);
        Assert.AreEqual("hash-1", last.Examples[^1].ReplayHash);

        request.WithLeavers = true;
        request.Filter = new()
        {
            DateRange = new() { From = Date.Date, To = Date.AddDays(12).Date },
            RatingRange = new() { From = 1800, To = Data.MaxBuildRating }
        };
        request.Brawl = request.Brawl with { RegionId = 1, Page = 0 };
        Assert.AreEqual(5, (await provider.GetStatsAsync(request)).ExampleCount);
        request.Filter.DateRange.To = Date.AddDays(7).Date;
        Assert.AreEqual(3, (await provider.GetStatsAsync(request)).ExampleCount);
        request.Interest = Commander.None;
        request.Brawl = request.Brawl with { View = BrawlStatsView.Matrix };
        Assert.AreEqual(3, (await provider.GetStatsAsync(request)).Columns.Single().Games);
    }

    [TestMethod]
    public void ScoresUseDistinctGameSupportAndShrinkToDifferentBaselines()
    {
        static BrawlSample Sample(int n, int players, double? gain) => new(n * 2, n, n, players, 1, 1200, gain);
        var target = Sample(50, 3, 8);
        var reference = Sample(150, 5, 1);
        var cell = BrawlAggregation.Score(target, reference, 2, 1, []);
        Assert.AreEqual(4, cell.AdjustedGain);
        Assert.AreEqual(7, cell.Difference);
        Assert.AreEqual(7d / 3, cell.AdjustedDifference!.Value, 1e-10);
        Assert.AreEqual(BrawlSupport.Preliminary, cell.StrengthSupport);
        var stronger = BrawlAggregation.Score(Sample(200, 30, 10), Sample(150, 30, 10), 10, 1, []);
        Assert.IsTrue(stronger.AdjustedGain > cell.AdjustedGain);
        Assert.AreEqual(0, stronger.AdjustedDifference);
        Assert.IsTrue(stronger.AdjustedDifference < cell.AdjustedDifference);
        Assert.AreEqual(BrawlSupport.Supported, stronger.StrengthSupport);
        Assert.AreEqual(BrawlSupport.VerySparse, BrawlAggregation.Score(Sample(10, 3, 0), reference, 0, 1, []).StrengthSupport);
        Assert.IsNull(BrawlAggregation.Score(Sample(9, 8, 2), reference, 0, 1, []).AdjustedGain);
        Assert.IsNull(BrawlAggregation.Score(target, Sample(150, 2, 1), 0, 1, []).AdjustedDifference);
        var empty = Sample(0, 0, null);
        Assert.AreEqual(BrawlSupport.NoAlternative, BrawlAggregation.Score(target, empty, 2, 1, []).DifferenceSupport);
        Assert.AreEqual(BrawlSupport.NoData, BrawlAggregation.Score(empty, target, 2, 0, []).StrengthSupport);
    }

    [TestMethod]
    public async Task ControllerRejectsInvalidAndPersonalRequestsBeforeDispatch()
    {
        var stats = new Mock<IStatsService>(MockBehavior.Strict);
        var controller = new StatsController(stats.Object, Mock.Of<IDashboardStatsService>());
        var request = Request();
        Assert.IsInstanceOfType<BadRequestObjectResult>(await controller.GetUserStats(new() { Request = request }));
        foreach (var options in new BrawlStatsOptions?[]
        {
            null, new() { View = (BrawlStatsView)42 }, new() { View = BrawlStatsView.Examples },
            new() { Exact = true }, new() { RegionId = 5 }, new() { Modifiers = ["Aura,Aura"] },
            new() { Page = 1 }, new() { Modifiers = Enumerable.Repeat("Aura", 33).ToArray() }
        })
        {
            request.Brawl = options;
            Assert.IsInstanceOfType<BadRequestObjectResult>(await controller.GetStats(request));
        }
        request = Request();
        request.RatingType = RatingType.All;
        Assert.IsInstanceOfType<BadRequestObjectResult>(await controller.GetStats(request));
        request = Request();
        request.Filter = new() { DateRange = new() { From = Date.Date, To = Date.Date } };
        Assert.IsInstanceOfType<BadRequestObjectResult>(await controller.GetStats(request));
        stats.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task ExactKeysCachePermutationsAndRoundTripThroughTheHttpProxy()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await SeedReplayAsync(fixture.Context, 1, Date, GameMode.BrawlCommanders, ratingType: RatingType.Brawl);
        Add(fixture.Context, 1, BrawlModifier.Aura, BrawlModifier.Bastion, BrawlModifier.Aura);
        await fixture.Context.SaveChangesAsync();
        var provider = new BrawlStatsProvider(fixture.ContextFactory, fixture.Caching.Cache);
        var controller = new StatsController(new StatsService([provider]), Mock.Of<IDashboardStatsService>());
        using var client = new HttpClient(new StatsHandler(controller)) { BaseAddress = new Uri("https://localhost/") };
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient("api")).Returns(client);
        IStatsService proxy = new apiServices.StatsService(factory.Object);
        var request = Request("Aura", "Bastion", "Aura");
        request.Brawl = request.Brawl! with { Exact = true };
        var matrix = await proxy.GetStatsAsync<BrawlStatsResponse>(StatsType.Brawl, request);
        Assert.AreEqual(10d, matrix.Columns[0].Cells[Commander.Abathur].With.AvgGain);
        Assert.AreEqual(2, matrix.History.Single().AuraSlots);
        var cached = await provider.GetStatsAsync(request);
        request.Brawl = request.Brawl with { Modifiers = ["Bastion", "Aura", "Aura"] };
        Assert.AreSame(cached, await provider.GetStatsAsync(request));
        request.Brawl = request.Brawl with { Modifiers = ["Bastion", "Aura"] };
        Assert.AreEqual(0, (await provider.GetStatsAsync(request)).Columns[0].Games);
        request.Brawl = request.Brawl with { Exact = false };
        Assert.AreEqual(1, (await provider.GetStatsAsync(request)).Columns[0].Games);
    }

    private sealed class StatsHandler(StatsController controller) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token)
        {
            Assert.AreEqual(HttpMethod.Post, message.Method);
            Assert.AreEqual("/api10/Stats", message.RequestUri!.AbsolutePath);
            var request = await message.Content!.ReadFromJsonAsync<StatsRequest>(token);
            var result = (OkObjectResult)await controller.GetStats(request!, token);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create((BrawlStatsResponse)result.Value!) };
        }
    }

    [TestMethod]
    public async Task DashboardRestoresDecodedHistoryFromLink()
    {
        var stats = new Mock<IStatsService>();
        stats.Setup(s => s.GetStatsAsync<BrawlStatsResponse>(StatsType.Brawl,
            It.Is<StatsRequest>(r => !r.Brawl!.IncludeScheduled && r.Brawl.RegionId == 2 &&
                r.Filter!.DateRange.From == Date.Date && r.Filter.DateRange.To == Date.Date.AddDays(1)),
            It.IsAny<CancellationToken>())).ReturnsAsync(new BrawlStatsResponse
            {
                AsOfUtc = DateTime.UtcNow, Coverage = new() { Decoded = 1, Total = 1 },
                History = [new("Aura,Aura", Date, Date, 1, 0, 0, 6, 2, 0)]
            });
        await using var services = new ServiceCollection().AddLogging().AddSingleton(stats.Object)
            .AddSingleton<NavigationManager>(new TestNavigation()).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            WebUtility.HtmlDecode((await renderer.RenderComponentAsync<BrawlDashboard>()).ToHtmlString()));
        StringAssert.Contains(html, "Modifier history");
        StringAssert.Contains(html, "Modifier effects");
        StringAssert.Contains(html, "Refineries grant double income.");
        StringAssert.Contains(html, "Now part of Insight.");
        StringAssert.Contains(html, "Aura ×2");
        StringAssert.Contains(html, "Decoded only");
        stats.VerifyAll();
    }

    [TestMethod]
    [DataRow("overall", "Raynor", "Alarak", "Abathur", "Nova")]
    [DataRow("strength", "Abathur", "Alarak", "Raynor", "Nova")]
    [DataRow("difference", "Alarak", "Raynor", "Abathur", "Nova")]
    public async Task DashboardRanksHeatmapAndTableByLinkedMetric(string metric, params string[] order)
    {
        static BrawlSample Sample(int games, double gain) => new(games + 1, 5, games, 4, 2, 1200, gain);
        static BrawlCell Cell(double strength, double difference) => new(Sample(12, 1), Sample(10, 0), 1,
            strength, difference, BrawlSupport.VerySparse, BrawlSupport.VerySparse, 1, []);
        var stats = new Mock<IStatsService>();
        stats.Setup(s => s.GetStatsAsync<BrawlStatsResponse>(StatsType.Brawl, It.IsAny<StatsRequest>(),
            It.IsAny<CancellationToken>())).ReturnsAsync(new BrawlStatsResponse
            {
                AsOfUtc = DateTime.UtcNow, Coverage = new() { Decoded = 100, Total = 100, Eligible = 80 },
                History = [new("Aura", Date, Date, 30, 30, 30, 20, 1, 0)],
                Baselines = new()
                {
                    [Commander.Abathur] = Sample(25, 2),
                    [Commander.Alarak] = Sample(26, 2),
                    [Commander.Nova] = Sample(9, 20),
                    [Commander.Raynor] = Sample(24, 2.001)
                },
                Columns = [new("Aura", false, 30, new()
                {
                    [Commander.Abathur] = Cell(3, 1), [Commander.Alarak] = Cell(2, 3),
                    [Commander.Raynor] = Cell(1, 2),
                    [Commander.Nova] = BrawlAggregation.Score(Sample(4, 20), Sample(5, 20), 20, 1, [])
                })]
            });
        await using var services = new ServiceCollection().AddLogging().AddSingleton(stats.Object)
            .AddSingleton<NavigationManager>(new TestNavigation($"mod=Aura&metric={metric}")).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            WebUtility.HtmlDecode((await renderer.RenderComponentAsync<BrawlDashboard>()).ToHtmlString()));
        var bodies = html.Split("<tbody").Skip(1).Select(part => part.Split("</tbody>")[0]).ToArray();
        Assert.AreEqual(2, bodies.Length);
        foreach (var body in bodies)
        {
            var names = System.Text.RegularExpressions.Regex.Matches(body, @">([A-Za-z]+)</button>")
                .Select(match => match.Groups[1].Value).ToArray();
            CollectionAssert.AreEqual(order, names);
        }
        if (metric == "overall")
        {
            StringAssert.Contains(html, "80 eligible games");
            StringAssert.Contains(html, "Overall ↓");
            StringAssert.Contains(html, "Appearances");
            StringAssert.Contains(bodies[1], "Unranked");
            StringAssert.Contains(html, "Too few games or players");
            Assert.IsFalse(html.Contains("class=\"selection\""));
        }
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation(string query = "view=history&region=2&decoded=1&from=2025-01-05&through=2025-01-05")
            => Initialize("https://localhost/", $"https://localhost/brawl?{query}");
    }
}

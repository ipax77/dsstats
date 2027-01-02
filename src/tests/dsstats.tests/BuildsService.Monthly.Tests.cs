using dsstats.api.Controllers;
using dsstats.api.Services;
using dsstats.db;
using dsstats.dbServices.Builds;
using dsstats.shared;
using dsstats.shared.Interfaces;
using dsstats.shared.UpgradeImpact;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Data.Common;

namespace dsstats.tests;

public sealed partial class BuildsServiceTests
{
    // Pause before reading pairs so the test can control the interleaving without sleeps.
    private sealed class PairReadBarrier : DbCommandInterceptor
    {
        public readonly TaskCompletionSource Reading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Reads;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM \"ReplayPlayerRatings\""))
            {
                Interlocked.Increment(ref Reads);
                Reading.TrySetResult();
                await Resume.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }
            return result;
        }
    }

    private static BuildsService WithBarrier(TestFixture f, ImpactClock clock, PairReadBarrier barrier)
    {
        var options = new DbContextOptionsBuilder<DsstatsContext>()
            .UseSqlite(f.Connection, o => o.MigrationsAssembly("dsstats.migrations.sqlite"))
            .AddInterceptors(barrier).Options;
        return new BuildsService(new TestDbContextFactory<DsstatsContext>(options), f.Caching.Cache, f.Caching.Balances, f.UnitLifeCostService, clock: clock);
    }

    [TestMethod]
    public async Task LiveCacheSharesConcurrentWorkExpiresAndAllowsCancelledWaiters()
    {
        var clock = new ImpactClock();
        await using var f = await TestFixture.CreateAsync(clock);
        await SeedPriorityMatch(f, 1, clock.Current);
        var barrier = new PairReadBarrier();
        var first = WithBarrier(f, clock, barrier);
        var second = WithBarrier(f, clock, barrier);
        var request = GeneralRequest(TimePeriod.Last90Days);
        var loading = first.GetUpgradePriorities(request);
        await barrier.Reading.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using var cancellation = new CancellationTokenSource();
        var cancelled = second.GetUpgradePriorities(request, cancellation.Token);
        cancellation.Cancel();
        var queued = second.GetUpgradePriorities(request);
        barrier.Resume.SetResult();
        await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled);
        var result = await loading;
        AssertSameScores(result, await queued);
        Assert.AreEqual(1, barrier.Reads);
        await SeedPriorityMatch(f, 2, clock.Current);
        clock.Now = clock.Now.AddMinutes(14);
        AssertSameScores(result, await second.GetUpgradePriorities(request));
        clock.Now = clock.Now.AddMinutes(1);
        Assert.AreEqual(4, (await first.GetUpgradePriorities(request)).Snapshots);
        Assert.AreEqual(2, barrier.Reads);
    }

    [TestMethod]
    public async Task PublicationDuringLiveScoringRetriesUnderTheNewVersion()
    {
        var clock = new ImpactClock();
        await using var f = await TestFixture.CreateAsync(clock);
        await SeedPriorityMatch(f, 1, clock.Current);
        var barrier = new PairReadBarrier();
        var service = WithBarrier(f, clock, barrier);
        var request = GeneralRequest(TimePeriod.Last90Days);
        var loading = service.GetUpgradePriorities(request);
        await barrier.Reading.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            await f.Service.RefreshUpgradePriorities(default);
        }
        finally { barrier.Resume.TrySetResult(); }

        var result = await loading;
        Assert.AreEqual(2, result.Snapshots);
        Assert.AreEqual(2, barrier.Reads);
        AssertSameScores(result, await service.GetUpgradePriorities(request));
        Assert.AreEqual(2, barrier.Reads);
    }

    [TestMethod]
    public async Task CancelledLiveCalculationCanBeRetried()
    {
        var clock = new ImpactClock();
        await using var f = await TestFixture.CreateAsync(clock);
        await SeedPriorityMatch(f, 1, clock.Current);
        var barrier = new PairReadBarrier();
        var service = WithBarrier(f, clock, barrier);
        var request = GeneralRequest(TimePeriod.Last12Months);
        using var cancel = new CancellationTokenSource();
        var loading = service.GetUpgradePriorities(request, cancel.Token);
        await barrier.Reading.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => loading);
        barrier.Resume.SetResult();
        Assert.AreEqual(2, (await service.GetUpgradePriorities(request)).Snapshots);
        Assert.AreEqual(2, barrier.Reads);
    }

    [TestMethod]
    public async Task MonthlyScoringDoesNotPublishAcrossARatingsSwap()
    {
        var clock = new ImpactClock();
        await using var f = await TestFixture.CreateAsync(clock);
        await SeedPriorityMatch(f, 1, clock.Current.AddDays(-1));
        var barrier = new PairReadBarrier();
        var service = WithBarrier(f, clock, barrier);
        var refresh = service.RefreshUpgradePriorities(default);
        await barrier.Reading.Task.WaitAsync(TimeSpan.FromSeconds(10));
        f.Context.PlayerReplayCounts.Add(new() { PlayerId = 1001, PublishedAtUtc = clock.Now, AsOfUtc = clock.Now });
        await f.Context.SaveChangesAsync();
        barrier.Resume.SetResult();
        Assert.AreEqual(0, await refresh);
        Assert.IsFalse(await f.Context.UpgradeImpactMonths.AnyAsync());
        Assert.AreEqual(1, await service.RefreshUpgradePriorities(default));
    }

    [TestMethod]
    [DataRow("mysql")]
    [DataRow("postgresql")]
    public void MonthlyMigrationsReplaceOnlyDerivedTables(string provider)
    {
        var options = new DbContextOptionsBuilder<DsstatsContext>();
        if (provider == "mysql")
            options.UseMySql("Server=localhost;Database=dsstats", new MySqlServerVersion(new Version(8, 4, 0)),
                o => o.MigrationsAssembly("dsstats.migrations.mysql"));
        else
            options.UseNpgsql("Host=localhost;Database=dsstats", o => o.MigrationsAssembly("dsstats.migrations.postgresql"));
        using var db = new DsstatsContext(options.Options);
        var migrator = db.GetService<IMigrator>();
        var up = migrator.GenerateScript("UpgradeImpactDaily", "UpgradeImpactMonthly")
            .Replace("\"", "").Replace("`", "");
        var down = migrator.GenerateScript("UpgradeImpactMonthly", "UpgradeImpactDaily")
            .Replace("\"", "").Replace("`", "");
        foreach (var table in new[] { "UpgradeImpactDays", "UpgradeImpactTotals" })
        {
            StringAssert.Contains(up, $"DROP TABLE {table}");
            StringAssert.Contains(down, $"CREATE TABLE {table}");
        }
        Assert.AreEqual(2, up.Split("DROP TABLE").Length - 1);
        foreach (var table in new[] { "UpgradeImpactMonths", "UpgradeImpactMonthlyTotals", "UpgradeImpactActivations" })
        {
            StringAssert.Contains(up, $"CREATE TABLE {table}");
            StringAssert.Contains(down, $"DROP TABLE {table}");
        }
    }

    [TestMethod]
    public async Task MonthlyMigrationDropsDailyScoresAndKeepsReplaysAndRatings()
    {
        await using var f = await TestFixture.CreateAsync();
        await SeedPriorityMatch(f, 1, new DateTime(2024, 5, 1));
        var db = f.Context;
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("UpgradeImpactDaily");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO UpgradeImpactDays (Day, RatingCount, RatingIdSum) VALUES ('2024-05-01', 1, 10);
            INSERT INTO UpgradeImpactTotals (Day, Interest, Versus, RatingType, Scores)
                VALUES ('2024-05-01', 2, 3, 2, '{{}}');
            """);
        await migrator.MigrateAsync("UpgradeImpactMonthly");
        Assert.AreEqual(0, await db.Database.SqlQueryRaw<int>(
            "SELECT count(*) AS Value FROM sqlite_master WHERE name IN ('UpgradeImpactDays','UpgradeImpactTotals')").SingleAsync());
        Assert.IsFalse(await db.UpgradeImpactMonths.AnyAsync());
        Assert.IsFalse(await db.UpgradeImpactActivations.AnyAsync());
        Assert.AreEqual(1, await db.Replays.CountAsync());
        Assert.AreEqual(1, await db.ReplayRatings.CountAsync());
        Assert.AreEqual(2, await db.ReplayPlayerRatings.CountAsync());
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO UpgradeImpactMonths (Month, SourceHash, RefreshedUtc)
                VALUES ('2024-05-01', 'test', '2024-06-01');
            """);
        const string insert = """
            INSERT INTO UpgradeImpactMonthlyTotals (Month, Interest, Versus, RatingType, Scores)
                VALUES ('2024-05-01', 2, 3, 2, '{{}}')
            """;
        await db.Database.ExecuteSqlRawAsync(insert);
        await Assert.ThrowsExactlyAsync<Microsoft.Data.Sqlite.SqliteException>(() => db.Database.ExecuteSqlRawAsync(insert));
        await migrator.MigrateAsync("UpgradeImpactDaily");
        Assert.AreEqual(0, await db.Database.SqlQueryRaw<int>("SELECT count(*) AS Value FROM UpgradeImpactTotals").SingleAsync());
        Assert.AreEqual(1, await db.Replays.CountAsync());
    }

    [TestMethod]
    [DataRow(TimePeriod.Last90Days)]
    [DataRow(TimePeriod.Previous90Days)]
    [DataRow(TimePeriod.Last12Months)]
    [DataRow(TimePeriod.Previous12Months)]
    [DataRow(TimePeriod.ThisYear)]
    [DataRow(TimePeriod.LastYear)]
    public async Task GeneralLivePresetsRespectBuildsDatesAndDoNotNeedMonthlyTables(TimePeriod preset)
    {
        var clock = new ImpactClock { Now = new(2024, 2, 29, 23, 59, 59, DateTimeKind.Utc) };
        await using var f = await TestFixture.CreateAsync(clock);
        var period = Data.GetTimePeriodInfo(preset, clock.Now);
        await SeedPriorityMatch(f, 1, period.Start.AddSeconds(-1));
        await SeedPriorityMatch(f, 2, period.Start);
        await SeedPriorityMatch(f, 3, period.HasEnd ? period.End.AddSeconds(-1) : clock.Now);
        if (period.HasEnd) await SeedPriorityMatch(f, 4, period.End);
        await f.Context.Database.ExecuteSqlRawAsync("DROP TABLE UpgradeImpactMonthlyTotals");
        await f.Context.Database.ExecuteSqlRawAsync("DROP TABLE UpgradeImpactMonths");
        var barrier = new PairReadBarrier();
        barrier.Resume.SetResult();
        var service = WithBarrier(f, clock, barrier);
        var request = GeneralRequest(preset);
        var result = await service.GetUpgradePriorities(request);
        Assert.AreEqual(4, result.Snapshots);
        var firstReads = barrier.Reads;
        AssertSameScores(result, await service.GetUpgradePriorities(request));
        Assert.AreEqual(firstReads, barrier.Reads);

        var reverse = GeneralRequest(preset);
        (reverse.Builds.Interest, reverse.Builds.Versus) = (reverse.Builds.Versus, reverse.Builds.Interest);
        await service.GetUpgradePriorities(reverse);
        Assert.IsTrue(barrier.Reads > firstReads);
        var different = GeneralRequest(preset);
        different.Builds.RatingType = RatingType.Standard;
        Assert.AreEqual(0, (await service.GetUpgradePriorities(different)).Snapshots);
        clock.Now = clock.Now.AddSeconds(1);
        var beforeRollover = barrier.Reads;
        await service.GetUpgradePriorities(request);
        Assert.IsTrue(barrier.Reads > beforeRollover);
    }

    [TestMethod]
    public async Task MonthlySourcesIgnoreRatingIdsButTrackChangesToEligibilityAndMonth()
    {
        var clock = new ImpactClock();
        await using var f = await TestFixture.CreateAsync(clock);
        var first = clock.Current.AddMonths(-2);
        await SeedPriorityMatch(f, 1, first);
        await SeedPriorityMatch(f, 2, first.AddMonths(1));
        Assert.AreEqual(2, await f.Service.RefreshUpgradePriorities(default));

        // Mimic nightly sequential renumbering, preserving the replay and rating type.
        await using (var tx = await f.Context.Database.BeginTransactionAsync())
        {
            await f.Context.Database.ExecuteSqlRawAsync("PRAGMA defer_foreign_keys=ON");
            await f.Context.Database.ExecuteSqlRawAsync("UPDATE ReplayRatings SET ReplayRatingId = ReplayRatingId + 100");
            await f.Context.Database.ExecuteSqlRawAsync("UPDATE ReplayPlayerRatings SET ReplayRatingId = ReplayRatingId + 100");
            await tx.CommitAsync();
        }
        Assert.AreEqual(0, await f.Service.RefreshUpgradePriorities(default));
        await f.Context.Replays.Where(r => r.ReplayId == 2)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.Gametime, first.AddDays(1)));
        Assert.AreEqual(2, await f.Service.RefreshUpgradePriorities(default));
        Assert.IsFalse(await f.Context.UpgradeImpactMonthlyTotals.AnyAsync(t => t.Month != first));
        await f.Context.ReplayRatings.Where(r => r.ReplayId == 1)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.LeaverType, LeaverType.OneLeaver));
        await SeedPriorityMatch(f, 3, first);
        Assert.AreEqual(1, await f.Service.RefreshUpgradePriorities(default));
        await f.Context.ReplayRatings.Where(r => r.ReplayId == 3)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.RatingType, RatingType.Standard));
        Assert.AreEqual(1, await f.Service.RefreshUpgradePriorities(default));
        await f.Context.ReplayRatings.ExecuteDeleteAsync();
        Assert.AreEqual(1, await f.Service.RefreshUpgradePriorities(default));
        Assert.IsFalse(await f.Context.UpgradeImpactMonthlyTotals.AnyAsync());
        Assert.AreEqual(0, await f.Service.RefreshUpgradePriorities(default));
        Assert.AreEqual(0, (await f.Service.GetUpgradePriorities(GeneralRequest())).Snapshots);
    }

    [TestMethod]
    public async Task FailedMonthlyPublicationRollsBackAndCanResume()
    {
        var clock = new ImpactClock();
        await using var f = await TestFixture.CreateAsync(clock);
        var start = clock.Current.AddMonths(-1);
        await SeedPriorityMatch(f, 1, start);
        await f.Service.RefreshUpgradePriorities(default);
        var before = await f.Context.UpgradeImpactMonthlyTotals.OrderBy(t => t.Interest).Select(t => t.Scores).ToListAsync();
        await SeedPriorityMatch(f, 2, start.AddDays(1));
        await f.Context.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER reject_totals BEFORE INSERT ON UpgradeImpactMonthlyTotals
            BEGIN SELECT RAISE(ABORT, 'simulated failure'); END
            """);
        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => f.Service.RefreshUpgradePriorities(default));
        CollectionAssert.AreEqual(before,
            await f.Context.UpgradeImpactMonthlyTotals.OrderBy(t => t.Interest).Select(t => t.Scores).ToListAsync());
        Assert.IsNull((await f.Context.UpgradeImpactMonths.AsNoTracking().SingleAsync()).Revision);
        Assert.AreEqual(4, (await f.Service.GetUpgradePriorities(GeneralRequest())).Snapshots);
        await f.Context.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_totals");
        Assert.AreEqual(1, await f.Service.RefreshUpgradePriorities(default));
        Assert.AreEqual(4, (await f.Service.GetUpgradePriorities(GeneralRequest())).Snapshots);
    }

    [TestMethod]
    public async Task ActivationFailureReleasesReservationAndShutdownLeavesUnfinishedWorkForNextNight()
    {
        var clock = new ImpactClock();
        await using var f = await TestFixture.CreateAsync(clock);
        await SeedPriorityMatch(f, 1, clock.Current.AddDays(-1));
        var barrier = new PairReadBarrier();
        var service = WithBarrier(f, clock, barrier);
        await using var services = new ServiceCollection().AddScoped(_ => service).BuildServiceProvider();
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        using var job = new UpgradeImpactJob(scopes, PriorityFactory(f), NullLogger<UpgradeImpactJob>.Instance);
        await f.Context.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER reject_start BEFORE INSERT ON UpgradeImpactActivations
            BEGIN SELECT RAISE(ABORT, 'simulated failure'); END
            """);
        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => job.TryStartAsync(true, default));
        Assert.IsFalse(await job.TryStartAsync(false, default));
        await f.Context.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_start");
        Assert.IsTrue(await job.TryStartAsync(true, default));
        await barrier.Reading.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await job.StopAsync(default);
        Assert.IsTrue(await f.Context.UpgradeImpactActivations.AnyAsync());
        Assert.IsFalse(await f.Context.UpgradeImpactMonths.AnyAsync());
        barrier.Resume.SetResult();
        using var restarted = new UpgradeImpactJob(scopes, PriorityFactory(f), NullLogger<UpgradeImpactJob>.Instance);
        Assert.IsTrue(await restarted.TryStartAsync(false, default));
        await restarted.Completion;
        Assert.AreEqual(1, await f.Context.UpgradeImpactMonths.CountAsync());
    }

    [TestMethod]
    public async Task ManualUpgradeTriggerPersistsActivationAndRejectsOverlaps()
    {
        var clock = new ImpactClock();
        await using var f = await TestFixture.CreateAsync(clock);
        await SeedPriorityMatch(f, 1, clock.Current.AddMonths(-1));
        using var release = new ManualResetEventSlim();
        await using var services = new ServiceCollection().AddScoped(_ =>
        {
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return f.Service;
        }).BuildServiceProvider();
        using var job = new UpgradeImpactJob(services.GetRequiredService<IServiceScopeFactory>(),
            PriorityFactory(f), NullLogger<UpgradeImpactJob>.Instance);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["dsstats:AdminAuth"] = "test" }).Build();
        var controller = new AdminController(null!, null!, config)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext() }
        };
        controller.Request.Headers.Authorization = "test";
        try
        {
            Assert.IsInstanceOfType<OkObjectResult>(await controller.TriggerUpgradeImpact(job, default));
            Assert.IsTrue(await f.Context.UpgradeImpactActivations.AnyAsync());
            Assert.IsFalse(await f.Context.UpgradeImpactMonths.AnyAsync());
            Assert.IsInstanceOfType<ConflictObjectResult>(await controller.TriggerUpgradeImpact(job, default));
            Assert.IsFalse(await job.TryStartAsync(false, default));
        }
        finally
        {
            release.Set();
            await job.Completion;
        }
        Assert.AreEqual(1, await f.Context.UpgradeImpactMonths.CountAsync());
        Assert.IsTrue(await job.TryStartAsync(false, default));
        await job.Completion;
        Assert.AreEqual(1, await f.Context.UpgradeImpactActivations.CountAsync());
    }

    [TestMethod]
    [DataRow(UpgradePriorityStatus.AwaitingActivation, "waiting for the first calculation")]
    [DataRow(UpgradePriorityStatus.Refreshing, "being refreshed")]
    public async Task UpgradeImpactPendingIsDistinctFromZeroAndFailure(UpgradePriorityStatus status, string message)
    {
        var mock = new Mock<IBuildsService>();
        mock.Setup(x => x.GetUpgradePriorities(It.IsAny<UpgradePriorityRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UpgradePriorityResult { Status = status });
        var controller = new BuildsController(mock.Object, Mock.Of<IUnitLifeCostService>());
        using var client = new HttpClient(new PriorityHandler(controller)) { BaseAddress = new("http://localhost/") };
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(x => x.CreateClient("api")).Returns(client);
        var proxy = new apiServices.BuildsService(factory.Object);
        var html = await RenderPriorities(proxy, GeneralRequest().Builds);
        StringAssert.Contains(html, message);
        StringAssert.Contains(html, "Retry");
        Assert.IsFalse(html.Contains("0 paired snapshots"));
    }
}

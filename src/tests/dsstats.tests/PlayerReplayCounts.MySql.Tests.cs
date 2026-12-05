using dsstats.db;
using dsstats.ratings;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MySqlConnector;
using System.Data.Common;

namespace dsstats.tests;

/// <summary>Opt-in tests against a local MySQL server; each test owns a fresh random database.</summary>
[TestClass]
[TestCategory("MySqlIntegration")]
public sealed partial class PlayerReplayCountsMySqlTests
{
    [TestMethod]
    public async Task Aggregation_UsesOneSnapshot_WhileImportsContinue()
    {
        await using var fixture = await Fixture.Create();
        await fixture.Service.ClearRatings();
        var gateName = "counts_" + Guid.NewGuid().ToString("N");
        await using var gate = new MySqlConnection(fixture.ConnectionString);
        await gate.OpenAsync();
        await using var gateCommand = gate.CreateCommand();
        gateCommand.CommandText = "SELECT GET_LOCK(@name, 0)";
        gateCommand.Parameters.AddWithValue("name", gateName);
        Assert.AreEqual(1L, Convert.ToInt64(await gateCommand.ExecuteScalarAsync()));
        fixture.Failures.SnapshotGate = gateName;
        var staging = fixture.Service.StagePlayerReplayCounts();
        try
        {
            // The test interceptor pauses the SELECT projection after source reads
            // have begun. Wait for MySQL to confirm the query is waiting on our gate.
            await using var probe = gate.CreateCommand();
            probe.CommandText = "SELECT COUNT(*) FROM information_schema.processlist WHERE STATE = 'User lock' AND DB = @database";
            probe.Parameters.AddWithValue("database", gate.Database);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (Convert.ToInt64(await probe.ExecuteScalarAsync(timeout.Token)) == 0)
                await Task.Delay(25, timeout.Token);

            await using var writer = fixture.CreateContext();
            writer.Replays.Add(new()
            {
                ReplayId = 5, ReplayHash = "concurrent-import", Gametime = new(2020, 1, 1), Imported = DateTime.UtcNow,
                Players = [new() { PlayerId = 1 }]
            });
            writer.ArcadeReplays.Add(new()
            {
                ArcadeReplayId = 13, RegionId = 1, BnetRecordId = 13, CreatedAt = new(2020, 1, 1), Imported = DateTime.UtcNow,
                Players = [new() { PlayerId = 1 }]
            });
            writer.ReplayArcadeMatches.Add(new() { ReplayId = 5, ArcadeReplayId = 13, MatchTime = DateTime.UtcNow });
            // This must complete while aggregation is paused: no source read locks.
            await writer.SaveChangesAsync(timeout.Token);
        }
        finally
        {
            gateCommand.CommandText = "SELECT RELEASE_LOCK(@name)";
            await gateCommand.ExecuteScalarAsync();
            await staging;
            fixture.Failures.SnapshotGate = null;
        }

        await using (var context = fixture.CreateStaging())
            PlayerReplayCountsTests.AssertCounts(await context.PlayerReplayCounts.SingleAsync(x => x.PlayerId == 1), 3, 2, 1);
        await fixture.Service.StagePlayerReplayCounts();
        await using (var context = fixture.CreateStaging())
            PlayerReplayCountsTests.AssertCounts(await context.PlayerReplayCounts.SingleAsync(x => x.PlayerId == 1), 4, 3, 2);
    }

    [TestMethod]
    public async Task Migration_CreatesCountsAndIndexes_WithoutChangingSourceData()
    {
        await using var fixture = await Fixture.Create();
        await using var context = fixture.CreateContext();
        var migration = new dsstats.migrations.mysql.Migrations.PlayerReplayCounts();
        var generator = context.GetService<IMigrationsSqlGenerator>();
        foreach (var command in generator.Generate(migration.DownOperations, migration.TargetModel))
            await context.Database.ExecuteSqlRawAsync(command.CommandText);
        foreach (var command in generator.Generate(migration.UpOperations, migration.TargetModel))
            await context.Database.ExecuteSqlRawAsync(command.CommandText);

        Assert.AreEqual(0, await context.PlayerReplayCounts.CountAsync());
        Assert.AreEqual(4, await context.Replays.CountAsync());
        Assert.AreEqual(3, await context.ArcadeReplays.CountAsync());
        await fixture.Service.ClearRatings();
        await fixture.Service.StagePlayerReplayCounts();
        await fixture.Service.SwapStagingTables();
        PlayerReplayCountsTests.AssertCounts(await context.PlayerReplayCounts.SingleAsync(x => x.PlayerId == 1), 3, 2, 1);
    }

    [TestMethod]
    public async Task DailyRefresh_PublishesAbsoluteCounts_AndContinuationLeavesThemUnchanged()
    {
        await using var fixture = await Fixture.Create();
        await fixture.Service.ClearRatings();
        await fixture.Service.StagePlayerReplayCounts();
        await using (var context = fixture.CreateContext())
        {
            PlayerReplayCountsTests.AssertCounts(await context.PlayerReplayCounts.SingleAsync(x => x.PlayerId == 1), 777, 888, 0);
            // An import after aggregation cannot alter the staged snapshot.
            context.Players.Add(new() { PlayerId = 5, Name = "After snapshot", ToonId = new() { Id = 5, Region = 1, Realm = 1 } });
            await context.SaveChangesAsync();
        }
        await using (var staging = fixture.CreateStaging())
        {
            Assert.AreEqual(4, await staging.PlayerReplayCounts.CountAsync());
            PlayerReplayCountsTests.AssertCounts(await staging.PlayerReplayCounts.SingleAsync(x => x.PlayerId == 1), 3, 2, 1);
        }

        await fixture.Service.SwapStagingTables();
        DateTime published;
        await using (var context = fixture.CreateContext())
        {
            var counts = await context.PlayerReplayCounts.SingleAsync(x => x.PlayerId == 1);
            PlayerReplayCountsTests.AssertCounts(counts, 3, 2, 1);
            Assert.IsTrue(counts.PublishedAtUtc >= counts.AsOfUtc);
            published = counts.PublishedAtUtc;
            Assert.IsFalse(await context.PlayerReplayCounts.AnyAsync(x => x.PlayerId == 5));
        }
        await fixture.Service.ContinueRatings();
        await using (var context = fixture.CreateContext())
            Assert.AreEqual(published, (await context.PlayerReplayCounts.SingleAsync(x => x.PlayerId == 1)).PublishedAtUtc);

        // A fresh run includes late imports and still counts duplicates only once.
        await fixture.Service.ClearRatings();
        await fixture.Service.StagePlayerReplayCounts();
        await fixture.Service.StagePlayerReplayCounts(); // retry before publication
        await fixture.Service.SwapStagingTables();
        await using (var context = fixture.CreateContext())
        {
            Assert.AreEqual(5, await context.PlayerReplayCounts.CountAsync());
            PlayerReplayCountsTests.AssertCounts(await context.PlayerReplayCounts.SingleAsync(x => x.PlayerId == 1), 3, 2, 1);
            PlayerReplayCountsTests.AssertCounts(await context.PlayerReplayCounts.SingleAsync(x => x.PlayerId == 5), 0, 0, 0);
        }
    }

    [TestMethod]
    public async Task PublicationFailure_PreservesLiveCounts_AndCleanupFailureDoesNotUndoPublication()
    {
        await using var fixture = await Fixture.Create();
        await fixture.Service.ClearRatings();
        await fixture.Service.StagePlayerReplayCounts();
        fixture.Failures.FailRename = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.SwapStagingTables());
        await using (var context = fixture.CreateContext())
            Assert.AreEqual(777L, (await context.PlayerReplayCounts.SingleAsync()).DsstatsReplayCount);

        fixture.Failures.FailRename = false;
        fixture.Failures.FailCleanupAfterRename = true;
        await fixture.Service.SwapStagingTables(); // Cleanup failure is logged, not reported as failed publication.
        await using (var context = fixture.CreateContext())
            PlayerReplayCountsTests.AssertCounts(await context.PlayerReplayCounts.SingleAsync(x => x.PlayerId == 1), 3, 2, 1);

        fixture.Failures.FailCleanupAfterRename = false;
        await fixture.Service.ClearRatings();
        await fixture.Service.StagePlayerReplayCounts();
        await fixture.Service.SwapStagingTables(); // Removes old tables left by the failed cleanup.
    }

    [TestMethod]
    public async Task FullCalculationFailureAfterAggregation_IsReportedWithoutPublishingCounts()
    {
        await using var fixture = await Fixture.Create();
        await using (var context = fixture.CreateContext())
            await context.Database.ExecuteSqlRawAsync("CREATE PROCEDURE BatchImportCombinedReplays() SELECT 1;");
        fixture.Failures.FailRatingRead = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.CreateRatings());
        await using (var context = fixture.CreateContext())
            Assert.AreEqual(777L, (await context.PlayerReplayCounts.SingleAsync()).DsstatsReplayCount);
        await using (var staging = fixture.CreateStaging())
            PlayerReplayCountsTests.AssertCounts(await staging.PlayerReplayCounts.SingleAsync(x => x.PlayerId == 1), 3, 2, 1);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string connectionString;
        public string ConnectionString => connectionString;
        public FailureInterceptor Failures { get; } = new();
        public RatingService Service { get; }
        private readonly DbContextOptions<DsstatsContext> options;
        private readonly DbContextOptions<StagingDsstatsContext> stagingOptions;

        private Fixture(string connectionString)
        {
            this.connectionString = connectionString;
            var version = new MySqlServerVersion(new Version(8, 4, 0));
            options = new DbContextOptionsBuilder<DsstatsContext>()
                .UseMySql(connectionString, version, o => o.EnableRetryOnFailure())
                .AddInterceptors(Failures).Options;
            stagingOptions = new DbContextOptionsBuilder<StagingDsstatsContext>()
                .UseMySql(connectionString, version, o => o.EnableRetryOnFailure())
                .AddInterceptors(Failures).Options;
            Service = new(new TestDbContextFactory<DsstatsContext>(options),
                new TestDbContextFactory<StagingDsstatsContext>(stagingOptions),
                Options.Create(new ImportOptions { ConnectionString = connectionString }), NullLogger<RatingService>.Instance);
        }

        public static async Task<Fixture> Create()
        {
            var configured = Environment.GetEnvironmentVariable("DSS_COUNTS_MYSQL_TEST_CONNECTION");
            if (string.IsNullOrWhiteSpace(configured))
                Assert.Inconclusive("Set DSS_COUNTS_MYSQL_TEST_CONNECTION to a local MySQL server with CREATE DATABASE permission.");
            var builder = new MySqlConnectionStringBuilder(configured);
            if (builder.Server is not ("localhost" or "127.0.0.1" or "::1"))
                throw new InvalidOperationException("Count integration tests only accept a local MySQL server.");
            builder.Database = "dsstats_counts_test_" + Guid.NewGuid().ToString("N");
            var fixture = new Fixture(builder.ConnectionString);
            try
            {
                await using var context = fixture.CreateContext();
                await context.Database.EnsureCreatedAsync();
                PlayerReplayCountsTests.Seed(context);
                context.PlayerReplayCounts.Add(new()
                {
                    PlayerId = 1, DsstatsReplayCount = 777, ArcadeReplayCount = 888,
                    AsOfUtc = new(2026, 12, 1), PublishedAtUtc = new(2026, 12, 1)
                });
                await context.SaveChangesAsync();
                return fixture;
            }
            catch
            {
                await fixture.DisposeAsync();
                throw;
            }
        }

        public DsstatsContext CreateContext() => new(options);
        public StagingDsstatsContext CreateStaging() => new(stagingOptions);

        public async ValueTask DisposeAsync()
        {
            // Only the randomly generated database created by this fixture is removed.
            var database = new MySqlConnectionStringBuilder(connectionString).Database;
            if (!database.StartsWith("dsstats_counts_test_", StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected test database name.");
            await using var context = CreateContext();
            await context.Database.EnsureDeletedAsync();
        }
    }

    private sealed class FailureInterceptor : DbCommandInterceptor
    {
        public bool FailRename { get; set; }
        public bool FailCleanupAfterRename { get; set; }
        public bool FailRatingRead { get; set; }
        public string? SnapshotGate { get; set; }
        private bool renamed;

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (SnapshotGate is { } gate && command.CommandText.StartsWith("INSERT INTO PlayerReplayCounts_tmp", StringComparison.Ordinal))
            {
                // Gate is a generated alphanumeric identifier, never external input.
                command.CommandText = command.CommandText.Replace("COALESCE(ds.Total, 0)",
                    $"(COALESCE(ds.Total, 0) + 0 * GET_LOCK('{gate}', 15))");
            }
            if (FailRename && command.CommandText.TrimStart().StartsWith("RENAME TABLE", StringComparison.Ordinal))
                throw new InvalidOperationException("Injected failure before atomic publication.");
            if (renamed && FailCleanupAfterRename && command.CommandText.Contains("DROP TABLE IF EXISTS ReplayPlayerRatings_old"))
                throw new InvalidOperationException("Injected failure cleaning up published tables.");
            return ValueTask.FromResult(result);
        }

        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            if (SnapshotGate is { } gate && command.CommandText.StartsWith("INSERT INTO PlayerReplayCounts_tmp", StringComparison.Ordinal))
            {
                await using var release = command.Connection!.CreateCommand();
                release.Transaction = command.Transaction;
                // GET_LOCK is acquired for each projected player; release every acquisition.
                release.CommandText = "SELECT RELEASE_ALL_LOCKS()";
                await release.ExecuteScalarAsync(cancellationToken);
            }
            if (command.CommandText.TrimStart().StartsWith("RENAME TABLE", StringComparison.Ordinal))
                renamed = true;
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (FailRatingRead && command.CommandText.Contains("CombinedReplays"))
                throw new InvalidOperationException("Injected rating calculation failure after counts were staged.");
            return ValueTask.FromResult(result);
        }
    }
}

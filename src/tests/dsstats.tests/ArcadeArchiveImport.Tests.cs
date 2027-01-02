using dsstats.db;
using dsstats.dbServices;
using dsstats.shared;
using dsstats.shared.Arcade;
using dsstats.shared.Interfaces;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using System.Data.Common;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using sc2arcade.backfill;

namespace dsstats.tests;

[TestClass]
public class ArcadeArchiveImportTests
{
    private const string Hash = "d1d7eb51bae26f818089c13c3fd93db6e6167d617ba20ef56d5a52883ecd0bc3";

    [TestMethod]
    public async Task ArcadeTotal_SharesInFlightReadAndRetriesAfterFailure()
    {
        using var cache = new TestCache();
        using var cancellation = new CancellationTokenSource();
        var pending = new TaskCompletionSource<DsstatsContext>(TaskCreationOptions.RunContinuationsAsynchronously);
        var factory = new Mock<IDbContextFactory<DsstatsContext>>();
        factory.SetupSequence(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .Returns(pending.Task)
            .ThrowsAsync(new InvalidOperationException("Retry"));

        var first = cache.ArcadeCounts.GetAsync(factory.Object, cancellation.Token);
        var second = cache.ArcadeCounts.GetAsync(factory.Object, default);
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => first);
        Assert.IsFalse(second.IsCompleted);
        pending.SetException(new InvalidOperationException("First read"));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => second);
        var retry = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            cache.ArcadeCounts.GetAsync(factory.Object, default));
        Assert.AreEqual("Retry", retry.Message);
        factory.Verify(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    private sealed class CountBarrier : DbCommandInterceptor
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Reads;

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,
            CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("COUNT(") && command.CommandText.Contains("ArcadeReplays")
                && Interlocked.Increment(ref Reads) == 1)
            {
                // Buffer the SQL result before pausing so SQLite can reuse the connection for the import.
                using var buffer = new System.Data.DataTable();
                buffer.Columns.Add("Count", typeof(int));
                Assert.IsTrue(await result.ReadAsync(cancellationToken));
                buffer.Rows.Add(result.GetInt32(0));
                await result.DisposeAsync();
                Started.SetResult();
                await Resume.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
                return buffer.CreateDataReader();
            }
            return result;
        }
    }

    [TestMethod]
    public async Task ArcadeTotal_ImportDuringColdReadCannotRepublishOldCount()
    {
        await using var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        using var services = Build(connection);
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.MigrateAsync();
        var barrier = new CountBarrier();
        using var readers = Build(connection, barrier);
        var reads = readers.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        using var cache = new TestCache();
        var importer = new ImportService(factory, services.GetRequiredService<IServiceScopeFactory>(),
            Mock.Of<IRatingService>(), NullLogger<ImportService>.Instance, arcadeCounts: cache.ArcadeCounts);
        Task<int> Count() => cache.ArcadeCounts.GetAsync(reads, default);
        var old = Count();
        await barrier.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            await importer.ImportArcadeReplaysRaw([Replay()]);
            Assert.AreEqual(1, await Count().WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally { barrier.Resume.TrySetResult(); }
        Assert.AreEqual(0, await old);
        Assert.AreEqual(1, await Count());
        Assert.AreEqual(2, barrier.Reads);
    }

    [TestMethod]
    public async Task ArcadeTotal_IsSharedAcrossRequestsAndInvalidatedOnlyByNewReplays()
    {
        await using var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        using var services = Build(connection);
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.MigrateAsync();
        using var cache = new TestCache();
        var importer = new ImportService(factory, services.GetRequiredService<IServiceScopeFactory>(),
            Mock.Of<IRatingService>(), NullLogger<ImportService>.Instance, arcadeCounts: cache.ArcadeCounts);
        var reads = new Mock<IDbContextFactory<DsstatsContext>>();
        reads.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken token) => factory.CreateDbContextAsync(token));
        Task<int> Count(string? name = null) =>
            new ReplayRepository(reads.Object, NullLogger<ReplayRepository>.Instance, cache.Cache, cache.ArcadeCounts)
                .GetArcadeReplaysCount(new() { Name = name });

        Assert.AreEqual(0, await Count());
        Assert.AreEqual(0, await Count(" "));
        reads.Verify(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>()), Times.Once);

        await importer.ImportArcadeReplaysRaw([Replay()]);
        Assert.AreEqual(1, await Count());
        await importer.ImportArcadeReplays([Replay()]);
        Assert.AreEqual(1, await Count());
        reads.Verify(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));

        var next = Replay();
        next.BnetRecordId++;
        await importer.ImportArcadeReplays([next]);
        Assert.AreEqual(2, await Count());
        Assert.AreEqual(0, await Count("missing"));
        Assert.AreEqual(2, await Count("Player1"));
        Assert.AreEqual(2, await Count());
        reads.Verify(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>()), Times.Exactly(5));
    }

    [TestMethod]
    public void MySqlHashMigrationOnlyCreatesOneEmptyTable()
    {
        var migration = new migrations.mysql.Migrations.ArcadeReplayS2gsHashes();
        var table = (CreateTableOperation)migration.UpOperations.Single();
        Assert.AreEqual("ArcadeReplayS2gsHashes", table.Name);
        Assert.AreEqual("binary(32)", table.Columns.Single(c => c.Name == "Hash").ColumnType);
        Assert.AreEqual("ArcadeReplayId", table.PrimaryKey!.Columns.Single());
        Assert.AreEqual("ArcadeReplays", table.ForeignKeys.Single().PrincipalTable);
        Assert.AreEqual(table.Name, ((DropTableOperation)migration.DownOperations.Single()).Name);
    }

    [TestMethod]
    public async Task LiveImportAfterUpgradeFillsOnlyMissingHashesAndPreservesLegacyRows()
    {
        using var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        using var services = Build(connection);
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.MigrateAsync("20261209000000_SessionRatingMode");
        var importer = new ImportService(factory, services.GetRequiredService<IServiceScopeFactory>(),
            Mock.Of<IRatingService>(), NullLogger<ImportService>.Instance);
        var replay = Replay();
        await importer.ImportArcadeReplaysRaw([replay]);
        var original = await db.ArcadeReplays.AsNoTracking().SingleAsync();
        await db.Database.MigrateAsync();
        Assert.AreEqual(0, await db.ArcadeReplaySummaries.CountAsync());

        replay.S2gsHash = Hash.ToUpperInvariant();
        var other = Replay();
        other.BnetBucketId++;
        other.S2gsHash = new string('b', 64);
        await importer.ImportArcadeReplays([Replay(), replay, other, other]);
        replay.S2gsHash = new string('c', 64);
        await importer.ImportArcadeReplays([replay, other]);

        var saved = await db.ArcadeReplays.AsNoTracking().Include(r => r.Summary).OrderBy(r => r.BnetBucketId).ToListAsync();
        Assert.AreEqual(2, saved.Count);
        Assert.AreEqual(original.ArcadeReplayId, saved[0].ArcadeReplayId);
        Assert.AreEqual(original.Imported, saved[0].Imported);
        Assert.AreEqual(Hash, saved[0].ToArcadeDto().S2gsHash);
        Assert.AreEqual(other.S2gsHash, saved[1].ToArcadeDto().S2gsHash);
        Assert.AreEqual(12, await db.ArcadeReplayPlayers.CountAsync());
        await db.ArcadeReplays.Where(r => r.ArcadeReplayId == original.ArcadeReplayId).ExecuteDeleteAsync();
        Assert.AreEqual(saved[1].ArcadeReplayId, (await db.ArcadeReplaySummaries.SingleAsync()).ArcadeReplayId);
    }

    [TestMethod]
    public async Task InvalidHashDoesNotBlockImportOrPreventLaterArchiveEnrichment()
    {
        using var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        using var services = Build(connection);
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.MigrateAsync();
        var importer = new ArcadeArchiveImporter(factory);
        var replay = Replay();
        replay.S2gsHash = new string('z', 64);
        Assert.AreEqual(1, (await importer.ImportAsync([replay], true)).Inserted);
        replay.S2gsHash = Hash;
        await importer.ImportAsync([replay], false);
        Assert.AreEqual(0, await db.ArcadeReplaySummaries.CountAsync());
        Assert.AreEqual(0, (await importer.ImportAsync([replay], true)).Inserted);
        CollectionAssert.AreEqual(Convert.FromHexString(Hash), (await db.ArcadeReplaySummaries.SingleAsync()).Hash);
    }

    [TestMethod]
    public async Task PreviewDoesNotWrite_ExecuteAndResumeDeduplicate()
    {
        using var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        using var services = Build(connection);
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        await using var context = await factory.CreateDbContextAsync();
        await context.Database.MigrateAsync();
        var importer = new ArcadeArchiveImporter(factory);
        var replay = Replay();
        replay.S2gsHash = Hash;
        var preview = await importer.ImportAsync([replay, replay], false);
        Assert.AreEqual(1, preview.Missing);
        Assert.AreEqual(0, await context.Players.CountAsync());
        Assert.AreEqual(0, await context.ArcadeReplays.CountAsync());
        var first = await importer.ImportAsync([replay, replay], true);
        Assert.AreEqual(1, first.Inserted);
        Assert.AreEqual(6, first.NewPlayers);
        var second = await importer.ImportAsync([replay], true);
        Assert.AreEqual(1, second.Existing);
        Assert.AreEqual(0, second.Inserted);
        Assert.AreEqual(1, await context.ArcadeReplays.CountAsync());
        Assert.AreEqual(6, await context.ArcadeReplayPlayers.CountAsync());
        CollectionAssert.AreEqual(Convert.FromHexString(Hash), (await context.ArcadeReplaySummaries.SingleAsync()).Hash);
    }

    [TestMethod]
    public async Task FailedReplaySaveRollsBackPlayers_ResumeRetriesWholeBatch()
    {
        using var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        var failure = new ReplayFailure();
        using var services = Build(connection, failure);
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        await using var context = await factory.CreateDbContextAsync();
        await context.Database.MigrateAsync();
        var importer = new ArcadeArchiveImporter(factory);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await importer.ImportAsync([Replay()], true));
        Assert.AreEqual(0, await context.Players.CountAsync());
        Assert.AreEqual(0, await context.ArcadeReplays.CountAsync());
        failure.Fail = false;
        Assert.AreEqual(1, (await importer.ImportAsync([Replay()], true)).Inserted);
    }

    [TestMethod]
    public async Task LiveImporterRetriesReplayAndHashAfterFailedSave()
    {
        using var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        var failure = new LiveReplayFailure();
        using var services = Build(connection, failure);
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        await using var context = await factory.CreateDbContextAsync();
        await context.Database.MigrateAsync();
        using var caching = new TestCache();
        var reads = new Mock<IDbContextFactory<DsstatsContext>>();
        reads.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken token) => factory.CreateDbContextAsync(token));
        Task<int> Count() => caching.ArcadeCounts.GetAsync(reads.Object, default);
        var importer = new ImportService(factory, services.GetRequiredService<IServiceScopeFactory>(),
            Mock.Of<IRatingService>(), NullLogger<ImportService>.Instance, arcadeCounts: caching.ArcadeCounts);
        var replay = Replay();
        replay.S2gsHash = Hash;
        Assert.AreEqual(0, await Count());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => importer.ImportArcadeReplays([replay]));
        Assert.AreEqual(0, await Count());
        reads.Verify(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>()), Times.Once);
        failure.Fail = false;
        await importer.ImportArcadeReplays([replay]);
        Assert.AreEqual(1, await Count());
        Assert.AreEqual(1, await context.ArcadeReplays.CountAsync());
        Assert.AreEqual(1, await context.ArcadeReplaySummaries.CountAsync());
    }

    [TestMethod]
    [DataRow("mysql")]
    [DataRow("postgresql")]
    public void SummaryMigrationRenamesInPlaceAndAddsNullableFields(string provider)
    {
        var builder = new DbContextOptionsBuilder<DsstatsContext>();
        if (provider == "mysql")
            builder.UseMySql("Server=localhost;Database=dsstats", new MySqlServerVersion(new Version(8, 4, 0)),
                o => o.MigrationsAssembly("dsstats.migrations.mysql"));
        else
            builder.UseNpgsql("Host=localhost;Database=dsstats", o => o.MigrationsAssembly("dsstats.migrations.postgresql"));
        using var db = new DsstatsContext(builder.Options);
        var sql = db.GetService<IMigrator>().GenerateScript("20261212060500_ReplayRandomSeed",
            "20261215091000_ArcadeReplaySummaries").Replace("\"", "").Replace("`", "");
        StringAssert.Contains(sql.Replace("RENAME TO", "RENAME"), "ArcadeReplayS2gsHashes RENAME ArcadeReplaySummaries");
        foreach (var column in new[] { "RandomSeed", "DurationSeconds", "EndedAt", "LobbyMode" })
        {
            var line = sql.Split('\n').Single(l => l.Contains($"ArcadeReplaySummaries ADD {column} "));
            Assert.IsFalse(line.Contains("NOT NULL"));
        }
        Assert.IsFalse(sql.Contains("DROP TABLE") || sql.Contains("CREATE TABLE") || sql.Contains("ALTER TABLE ArcadeReplays "));
        var snapshot = db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        var source = db.GetService<IModelRuntimeInitializer>().Initialize(snapshot, designTime: true);
        var target = db.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>().Model;
        var differences = db.GetService<IMigrationsModelDiffer>().GetDifferences(source.GetRelationalModel(), target.GetRelationalModel());
        // The PostgreSQL snapshot predates unrelated uploads, folders and patch notes changes.
        if (provider == "mysql") Assert.IsEmpty(differences);
        Assert.IsEmpty(differences.OfType<ITableMigrationOperation>()
            .Where(d => d.Table.StartsWith("ArcadeReplay", StringComparison.Ordinal)).ToList());
    }

    [TestMethod]
    public async Task SqliteSummaryMigrationRetainsHashAndRelationship()
    {
        using var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        using var services = Build(connection);
        await using var db = services.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContext();
        await db.Database.MigrateAsync("20261212060500_ReplayRandomSeed");
        db.ArcadeReplays.AddRange(new ArcadeReplay { ArcadeReplayId = 11 }, new ArcadeReplay { ArcadeReplayId = 12, BnetRecordId = 2 });
        await db.SaveChangesAsync();
        var bytes = Convert.FromHexString(Hash);
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO ArcadeReplayS2gsHashes VALUES (11, {bytes})");
        await db.Database.MigrateAsync();
        Assert.IsFalse(db.Database.HasPendingModelChanges());
        var summary = await db.ArcadeReplaySummaries.AsNoTracking().SingleAsync();
        Assert.AreEqual(11, summary.ArcadeReplayId);
        CollectionAssert.AreEqual(bytes, summary.Hash);
        Assert.IsNull(summary.RandomSeed);
        Assert.IsNull(summary.EndedAt);
        Assert.IsNull(summary.DurationSeconds);
        Assert.IsNull(summary.LobbyMode);
        await Assert.ThrowsExactlyAsync<SqliteException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO ArcadeReplaySummaries (ArcadeReplayId, Hash) VALUES (11, {bytes})"));
        await db.Database.MigrateAsync("20261212060500_ReplayRandomSeed");
        await db.Database.MigrateAsync();
        CollectionAssert.AreEqual(bytes, (await db.ArcadeReplaySummaries.SingleAsync()).Hash);
        await db.ArcadeReplays.Where(a => a.ArcadeReplayId == 11).ExecuteDeleteAsync();
        Assert.AreEqual(0, await db.ArcadeReplaySummaries.CountAsync());
        Assert.AreEqual(1, await db.ArcadeReplays.CountAsync());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ComplementarySummaryFieldsAreMergedWithoutReplacingExistingData(bool archive)
    {
        using var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        using var services = Build(connection);
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        await using var db = factory.CreateDbContext();
        await db.Database.MigrateAsync();
        var live = new ImportService(factory, services.GetRequiredService<IServiceScopeFactory>(),
            Mock.Of<IRatingService>(), NullLogger<ImportService>.Instance);
        var backfill = new ArcadeArchiveImporter(factory);
        async Task Save(params ArcadeReplayDto[] dtos)
        {
            if (archive) await backfill.ImportAsync(dtos, true);
            else await live.ImportArcadeReplays(dtos.ToList());
        }
        var original = Replay() with { S2gsHash = Hash };
        var other = original with { BnetRecordId = 2 };
        var end = DateTime.UtcNow.Date;
        await Save(original, other with { RandomSeed = uint.MaxValue }, other with { EndedAt = end });
        var before = await db.ArcadeReplays.AsNoTracking().SingleAsync(a => a.BnetRecordId == original.BnetRecordId);
        var seeded = original with { RandomSeed = 0, Duration = 42 };
        Assert.AreEqual(1, (await backfill.ImportAsync([seeded], false)).SummaryChanges);
        Assert.IsFalse(await db.ArcadeReplaySummaries.AnyAsync(s => s.RandomSeed == 0));
        await Save(seeded);
        var conflict = original with { S2gsHash = new string('a', 64), EndedAt = end.AddDays(-1), DurationSeconds = 1 };
        await Save(conflict, original with { EndedAt = end }, original with { DurationSeconds = 890, LobbyMode = ArcadeLobbyMode.Unknown });
        await Save(original, seeded, seeded with { RandomSeed = 7, DurationSeconds = 500, LobbyMode = ArcadeLobbyMode.Public });
        var rows = await db.ArcadeReplays.AsNoTracking().Include(a => a.Summary).ToListAsync();
        Assert.HasCount(2, rows);
        var saved = rows.Single(a => a.ArcadeReplayId == before.ArcadeReplayId);
        Assert.AreEqual(before.Imported, saved.Imported);
        Assert.AreEqual(before.Duration, saved.Duration);
        var dto = saved.ToArcadeDto();
        Assert.AreEqual(0L, dto.RandomSeed);
        Assert.AreEqual(Hash, dto.S2gsHash);
        Assert.AreEqual(end, dto.EndedAt);
        Assert.AreEqual(DateTimeKind.Utc, dto.EndedAt!.Value.Kind);
        Assert.AreEqual(890, dto.DurationSeconds);
        Assert.AreEqual(ArcadeLobbyMode.Unknown, dto.LobbyMode);
        var second = rows.Single(a => a.BnetRecordId == 2).ToArcadeDto();
        Assert.AreEqual((long)uint.MaxValue, second.RandomSeed);
        Assert.AreEqual(end, second.EndedAt);
        Assert.AreEqual(0, (await backfill.ImportAsync([seeded, original, other], true)).SummaryChanges);
    }

    private static ServiceProvider Build(SqliteConnection connection, IInterceptor? failure = null)
    {
        var services = new ServiceCollection();
        services.AddDbContextFactory<DsstatsContext>(o =>
        {
            o.UseSqlite(connection, s => s.MigrationsAssembly("dsstats.migrations.sqlite"));
            if (failure is not null) o.AddInterceptors(failure);
        });
        return services.BuildServiceProvider();
    }

    private static ArcadeReplayDto Replay() => new()
    {
        RegionId = 1, BnetBucketId = 123, BnetRecordId = 456, CreatedAt = new(2026, 9, 1),
        GameMode = GameMode.Commanders, PlayerCount = 6, Duration = 1000, WinnerTeam = 1,
        Players = Enumerable.Range(1, 6).Select(i => new ArcadeReplayPlayerDto
        {
            SlotNumber = i, Team = i <= 3 ? 1 : 2,
            Player = new() { Name = $"Player{i}", ToonId = new() { Region = 1, Realm = 1, Id = i } }
        }).ToList()
    };

    private sealed class ReplayFailure : DbCommandInterceptor
    {
        public bool Fail { get; set; } = true;
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Fail && command.CommandText.StartsWith("INSERT INTO `ArcadeReplays`", StringComparison.Ordinal))
                throw new InvalidOperationException("Simulated failed replay write.");
            return ValueTask.FromResult(result);
        }
    }

    private sealed class LiveReplayFailure : SaveChangesInterceptor
    {
        public bool Fail { get; set; } = true;
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Fail && eventData.Context!.ChangeTracker.Entries<ArcadeReplay>().Any())
                throw new InvalidOperationException("Simulated replay save failure.");
            return ValueTask.FromResult(result);
        }
    }
}

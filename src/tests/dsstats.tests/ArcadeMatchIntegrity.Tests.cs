using dsstats.db;
using dsstats.dbServices;
using dsstats.shared.Interfaces;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace dsstats.tests;

public partial class ArcadeMatchDb
{
    [TestMethod]
    [DataRow(0, false)]
    [DataRow(1, false)]
    [DataRow(2, false)]
    [DataRow(0, true)]
    [DataRow(1, true)]
    [DataRow(2, true)]
    public async Task Matching_RespectsPersistentExclusions(int entryPoint, bool seeded)
    {
        using var services = BuildServiceProvider(out var connection);
        using var connectionLifetime = connection;
        var importer = services.GetRequiredService<IImportService>();
        var matcher = services.GetRequiredService<IRatingService>();
        var replay = CreateReplay(1);
        if (seeded) replay.RandomSeed = 42;
        await importer.InsertReplays([replay]);
        var arcade = seeded ? Seeded(1, replay.Gametime, null) : CreateArcadeReplay(1, replay.Gametime);
        await importer.ImportArcadeReplays([arcade]);
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.ReplayArcadeMatchExclusions.Add(new()
            {
                ReplayId = await db.Replays.Select(x => x.ReplayId).SingleAsync(),
                Reason = "Ambiguous historical link", ExcludedAtUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }
        if (seeded) await importer.ImportArcadeReplays([arcade with { RandomSeed = 42 }]);
        if (entryPoint == 0) await matcher.FindSc2ArcadeMatches();
        else if (entryPoint == 1) await matcher.MatchNewDsstatsReplays(DateTime.MinValue);
        else await matcher.MatchWithNewArcadeReplays(DateTime.MinValue);
        await using var check = await factory.CreateDbContextAsync();
        Assert.AreEqual(0, await check.ReplayArcadeMatches.CountAsync());
        Assert.AreEqual(1, await check.Replays.CountAsync());
        await check.ReplayArcadeMatchExclusions.ExecuteDeleteAsync();
        await matcher.FindSc2ArcadeMatches();
        Assert.AreEqual(1, await check.ReplayArcadeMatches.CountAsync());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Matching_PreservesExistingPairsAcrossRepeatedRuns(bool full)
    {
        using var services = BuildServiceProvider(out var connection);
        using var connectionLifetime = connection;
        var importer = services.GetRequiredService<IImportService>();
        var matcher = services.GetRequiredService<IRatingService>();
        var first = CreateReplay(1);
        first.Gametime = new(2021, 2, 1, 12, 10, 0);
        var second = CreateReplay(2);
        second.Gametime = first.Gametime.AddMinutes(-5);
        await importer.InsertReplays([first, second]);
        await importer.ImportArcadeReplays([
            CreateArcadeReplay(1, second.Gametime),
            CreateArcadeReplay(2, second.Gametime.AddMinutes(-5))]);
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        int firstId, reservedArcadeId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            firstId = await db.Replays.Where(x => x.Gametime == first.Gametime).Select(x => x.ReplayId).SingleAsync();
            reservedArcadeId = await db.ArcadeReplays.Where(x => x.CreatedAt == second.Gametime)
                .Select(x => x.ArcadeReplayId).SingleAsync();
            db.ReplayArcadeMatches.Add(new() { ReplayId = firstId, ArcadeReplayId = reservedArcadeId });
            await db.SaveChangesAsync();
        }

        for (int i = 0; i < 2; i++)
        {
            if (full) await matcher.FindSc2ArcadeMatches();
            else await matcher.ContinueFindSc2ArcadeMatches(DateTime.MinValue);
        }

        await using var check = await factory.CreateDbContextAsync();
        var links = await check.ReplayArcadeMatches.ToListAsync();
        Assert.HasCount(2, links);
        Assert.AreEqual(reservedArcadeId, links.Single(x => x.ReplayId == firstId).ArcadeReplayId);
        Assert.AreEqual(2, links.Select(x => x.ArcadeReplayId).Distinct().Count());
    }

    [TestMethod]
    public async Task Matching_ConcurrentEntryPoints_DoNotReuseArcadeReplay()
    {
        using var services = BuildServiceProvider(out var connection);
        using var connectionLifetime = connection;
        var importer = services.GetRequiredService<IImportService>();
        var matcher = services.GetRequiredService<IRatingService>();
        var first = CreateReplay(1);
        var second = CreateReplay(2);
        second.Gametime = first.Gametime.AddMinutes(10);
        await importer.InsertReplays([first, second]);
        await importer.ImportArcadeReplays([CreateArcadeReplay(1, first.Gametime)]);
        await Task.WhenAll(matcher.FindSc2ArcadeMatches(),
            matcher.MatchNewDsstatsReplays(DateTime.MinValue),
            matcher.MatchWithNewArcadeReplays(DateTime.MinValue));
        await using var db = await services.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContextAsync();
        Assert.AreEqual(1, await db.ReplayArcadeMatches.CountAsync());
    }

    [TestMethod]
    public async Task LinkConstraints_RejectEitherSideReuseAndOrphans_AndCascadeEitherDeletion()
    {
        using var services = BuildServiceProvider(out var connection);
        using var connectionLifetime = connection;
        await using var db = await services.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContextAsync();
        await SeedIntegrityRows(db);
        foreach (var (replayId, arcadeId) in new[] { (1, 2), (2, 1), (999, 2), (2, 999) })
        {
            await Assert.ThrowsExactlyAsync<SqliteException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO ReplayArcadeMatches (ReplayId, ArcadeReplayId, MatchTime) VALUES ({replayId}, {arcadeId}, '2026-01-01')"));
        }
        Assert.AreEqual(1, await db.ReplayArcadeMatches.CountAsync());
        await db.Replays.Where(x => x.ReplayId == 1).ExecuteDeleteAsync();
        Assert.AreEqual(0, await db.ReplayArcadeMatches.CountAsync());
        Assert.AreEqual(2, await db.ArcadeReplays.CountAsync());
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO ReplayArcadeMatches (ReplayId, ArcadeReplayId, MatchTime) VALUES (2, 2, '2026-01-01')");
        await db.ArcadeReplays.Where(x => x.ArcadeReplayId == 2).ExecuteDeleteAsync();
        Assert.AreEqual(0, await db.ReplayArcadeMatches.CountAsync());
        Assert.AreEqual(1, await db.Replays.CountAsync());
    }

    [TestMethod]
    public async Task LinkMigration_RefusesConflicts_AndPreservesCleanLinksOnRoundTrip()
    {
        using var services = BuildServiceProvider(out var connection);
        using var connectionLifetime = connection;
        await using var db = await services.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContextAsync();
        await SeedIntegrityRows(db);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261205212145_PlayerReplayCounts");
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO ReplayArcadeMatches (ReplayId, ArcadeReplayId, MatchTime) VALUES (2, 1, '2026-01-01')");
        await Assert.ThrowsExactlyAsync<SqliteException>(() => migrator.MigrateAsync());
        Assert.AreEqual(2, await db.ReplayArcadeMatches.CountAsync(), "Migration must not choose historical winners.");
        await db.ReplayArcadeMatches.Where(x => x.ReplayId == 2).ExecuteDeleteAsync();
        await migrator.MigrateAsync();
        Assert.AreEqual(1, await db.ReplayArcadeMatches.CountAsync());
        Assert.AreEqual(2, await db.Replays.CountAsync());
        Assert.AreEqual(2, await db.ArcadeReplays.CountAsync());
    }

    private static async Task SeedIntegrityRows(DsstatsContext db)
    {
        for (int id = 1; id <= 2; id++)
        {
            db.Replays.Add(new() { ReplayId = id, ReplayHash = $"integrity-{id}" });
            db.ArcadeReplays.Add(new() { ArcadeReplayId = id, BnetRecordId = id });
        }
        db.ReplayArcadeMatches.Add(new() { ReplayId = 1, ArcadeReplayId = 1 });
        await db.SaveChangesAsync();
    }
}

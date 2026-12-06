using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MySqlConnector;

namespace dsstats.tests;

public sealed partial class PlayerReplayCountsMySqlTests
{
    [TestMethod]
    public async Task FullMatching_RecoversHistoricalShortReplayOnMySql()
    {
        await using var fixture = await Fixture.Create();
        await using var db = fixture.CreateContext();
        var players = Enumerable.Range(100, 6).Select(id => new dsstats.db.Player
        {
            PlayerId = id, Name = $"Recovery{id}", ToonId = new() { Region = 2, Realm = 1, Id = id }
        }).ToList();
        db.Players.AddRange(players);
        db.Replays.Add(new()
        {
            ReplayId = 100, ReplayHash = "historical-short", Gametime = new(2021, 2, 1),
            Imported = new(2021, 2, 2), Duration = 179, PlayerCount = 6, WinnerTeam = 0,
            Players = players.Select(p => new dsstats.db.ReplayPlayer { PlayerId = p.PlayerId }).ToList()
        });
        db.ArcadeReplays.Add(new()
        {
            ArcadeReplayId = 100, RegionId = 2, BnetRecordId = 100,
            CreatedAt = new(2021, 1, 31, 23, 50, 0), Imported = new(2021, 2, 3),
            Players = players.Select(p => new dsstats.db.ArcadeReplayPlayer { PlayerId = p.PlayerId }).ToList()
        });
        await db.SaveChangesAsync();
        await fixture.Service.FindSc2ArcadeMatches();
        await fixture.Service.FindSc2ArcadeMatches();
        Assert.AreEqual(100, (await db.ReplayArcadeMatches.SingleAsync(m => m.ReplayId == 100)).ArcadeReplayId);
    }

    [TestMethod]
    public async Task LinkMigration_IsAtomicOnDirtyData_AndEnforcesBothSides()
    {
        await using var fixture = await Fixture.Create();
        await using var db = fixture.CreateContext();
        var migration = new dsstats.migrations.mysql.Migrations.UniqueReplayArcadeLinks();
        var generator = db.GetService<IMigrationsSqlGenerator>();
        async Task Apply(IReadOnlyList<Microsoft.EntityFrameworkCore.Migrations.Operations.MigrationOperation> operations)
        {
            foreach (var command in generator.Generate(operations, migration.TargetModel))
                await db.Database.ExecuteSqlRawAsync(command.CommandText);
        }

        await Apply(migration.DownOperations);
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO ReplayArcadeMatches (ReplayId, ArcadeReplayId, MatchTime) VALUES (3, 10, '2026-01-01')");
        await Assert.ThrowsExactlyAsync<MySqlException>(() => Apply(migration.UpOperations));
        Assert.AreEqual(3, await db.ReplayArcadeMatches.CountAsync());
        var indexCount = await db.Database.SqlQueryRaw<long>("""
            SELECT COUNT(*) AS Value FROM information_schema.STATISTICS
            WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='ReplayArcadeMatches'
              AND INDEX_NAME IN ('IX_ReplayArcadeMatches_ReplayId','IX_ReplayArcadeMatches_ArcadeReplayId')
            """).SingleAsync();
        Assert.AreEqual(0L, indexCount, "A rejected migration must not leave the first index behind.");
        await db.ReplayArcadeMatches.Where(x => x.ReplayId == 3).ExecuteDeleteAsync();
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO ReplayArcadeMatches (ReplayId, ArcadeReplayId, MatchTime) VALUES (3, 999, '2026-01-01')");
        await Assert.ThrowsExactlyAsync<MySqlException>(() => Apply(migration.UpOperations));
        await db.ReplayArcadeMatches.Where(x => x.ReplayId == 3).ExecuteDeleteAsync();
        await Apply(migration.UpOperations);

        foreach (var (replayId, arcadeId) in new[] { (1, 11), (3, 10), (999, 11), (3, 999) })
            await Assert.ThrowsExactlyAsync<MySqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO ReplayArcadeMatches (ReplayId, ArcadeReplayId, MatchTime) VALUES ({replayId}, {arcadeId}, '2026-01-01')"));

        await db.Replays.Where(x => x.ReplayId == 1).ExecuteDeleteAsync();
        await db.ArcadeReplays.Where(x => x.ArcadeReplayId == 12).ExecuteDeleteAsync();
        Assert.AreEqual(0, await db.ReplayArcadeMatches.CountAsync());
        Assert.IsTrue(await db.ArcadeReplays.AnyAsync(x => x.ArcadeReplayId == 10));
        Assert.IsTrue(await db.Replays.AnyAsync(x => x.ReplayId == 2));
    }

    [TestMethod]
    public async Task LinkConstraints_AllowOnlyOneConcurrentClaimAcrossConnections()
    {
        await using var fixture = await Fixture.Create();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> Claim(int replayId)
        {
            await using var db = fixture.CreateContext();
            await start.Task;
            try
            {
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO ReplayArcadeMatches (ReplayId, ArcadeReplayId, MatchTime) VALUES ({replayId}, 11, '2026-01-01')");
                return true;
            }
            catch (MySqlException ex) when (ex.Number == 1062) { return false; }
        }
        var claims = new[] { Claim(3), Claim(4) };
        start.SetResult();
        var results = await Task.WhenAll(claims);
        Assert.AreEqual(1, results.Count(x => x));
        await using var check = fixture.CreateContext();
        Assert.AreEqual(1, await check.ReplayArcadeMatches.CountAsync(x => x.ArcadeReplayId == 11));
    }
}

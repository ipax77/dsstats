using dsstats.db;
using dsstats.shared;
using dsstats.shared.Upload;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text.Json;

namespace dsstats.tests;

[TestClass]
public sealed class ReplayRandomSeedTests
{
    [TestMethod]
    public void MySqlMigrationOnlyAddsNullableColumnWithInstantAlgorithm()
    {
        var options = new DbContextOptionsBuilder<DsstatsContext>()
            .UseMySql("Server=localhost;Database=dsstats", new MySqlServerVersion(new Version(8, 4, 0)),
                o => o.MigrationsAssembly("dsstats.migrations.mysql"))
            .Options;
        using var db = new DsstatsContext(options);
        var script = db.GetService<IMigrator>().GenerateScript(
            "20261212042606_ArcadeReplayS2gsHashes", "20261212060500_ReplayRandomSeed");
        Assert.HasCount(1, new migrations.mysql.Migrations.ReplayRandomSeed().UpOperations);
        StringAssert.Contains(script, "ALTER TABLE `Replays` ADD COLUMN `RandomSeed` BIGINT NULL, ALGORITHM=INSTANT;");
    }

    [TestMethod]
    public async Task SqliteUpgradePreservesExistingReplayAndLeavesSeedUnknown()
    {
        await using var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DsstatsContext>()
            .UseSqlite(connection, o => o.MigrationsAssembly("dsstats.migrations.sqlite"))
            .Options;
        await using var db = new DsstatsContext(options);
        await db.Database.MigrateAsync("20261212042612_ArcadeReplayS2gsHashes");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Replays (ReplayId, ReplayHash, CompatHash, Title, Version, GameMode, RegionId,
                TE, PlayerCount, Gametime, Imported, BaseBuild, Duration, Cannon, Bunker, WinnerTeam, MiddleChanges, Uploaded)
            VALUES (17, 'old-hash', 'compat', 'Direct Strike', '5', 1, 1, 0, 6, '2026-01-01', '2026-01-01',
                94137, 900, 0, 0, 1, '[]', 1)
            """);
        await db.Database.MigrateAsync();
        var replay = await db.Replays.SingleAsync();
        Assert.AreEqual(17, replay.ReplayId);
        Assert.AreEqual("old-hash", replay.ReplayHash);
        Assert.IsTrue(replay.Uploaded);
        Assert.IsNull(replay.RandomSeed);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(0L)]
    [DataRow(4294967295L)]
    public void ClientUploadRoundTripsOptionalSeedWithoutChangingIdentity(long? seed)
    {
        var replay = new ReplayDto { Title = "Direct Strike", RegionId = 1 };
        var hash = replay.ComputeHash();
        var candidateHash = replay.ComputeCandidateHash();
        replay.RandomSeed = seed;
        var request = new UploadRequestDto { Replays = [replay.ToEntity().ToDto()] };
        var json = JsonSerializer.Serialize(request, JsonSerializerOptions.Web);
        Assert.AreEqual(seed.HasValue, json.Contains("\"randomSeed\""));
        var received = JsonSerializer.Deserialize<UploadRequestDto>(json, JsonSerializerOptions.Web)!.Replays.Single();
        Assert.AreEqual(seed, received.RandomSeed);
        Assert.AreEqual(hash, received.ComputeHash());
        Assert.AreEqual(candidateHash, received.ComputeCandidateHash());
    }
}

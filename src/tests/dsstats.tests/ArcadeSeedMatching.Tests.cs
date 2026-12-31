using dsstats.db;
using dsstats.dbServices;
using dsstats.ratings;
using dsstats.shared;
using dsstats.shared.Arcade;
using dsstats.shared.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace dsstats.tests;

public partial class ArcadeMatchDb
{
    private static ArcadeReplayDto Seeded(int id, DateTime created, long? seed) =>
        CreateArcadeReplay(id, created) with
        {
            BnetBucketId = 77, BnetRecordId = id,
            S2gsHash = new string('a', 64), RandomSeed = seed
        };

    private static Task Match(IRatingService service, int path) => path switch
    {
        0 => service.MatchNewDsstatsReplays(DateTime.MinValue),
        1 => service.MatchWithNewArcadeReplays(DateTime.MinValue),
        _ => service.FindSc2ArcadeMatches()
    };

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task BrawlFallbackRejectsOtherModesRegionsAndTournamentEdition(bool useSeeds)
    {
        using var services = BuildServiceProvider(out var connection, useSeeds);
        using var lifetime = connection;
        var importer = services.GetRequiredService<IImportService>();
        var brawl = CreateReplay(1);
        brawl.GameMode = GameMode.BrawlCommanders;
        var standard = CreateReplay(2);
        standard.Gametime = brawl.Gametime.AddDays(2);
        // TE only supports Standard and Commanders. A mislabelled upload must not claim a Brawl.
        var tournament = CreateReplay(3);
        tournament.GameMode = GameMode.BrawlCommanders;
        tournament.Title = "Direct Strike TE";
        tournament.Gametime = brawl.Gametime.AddDays(4);
        await importer.InsertReplays([brawl, standard, tournament]);
        await importer.ImportArcadeReplays([
            Seeded(1, brawl.Gametime, null) with { GameMode = GameMode.Commanders },
            Seeded(2, brawl.Gametime, null) with { GameMode = GameMode.BrawlCommanders, RegionId = 2 },
            Seeded(3, standard.Gametime, null) with { GameMode = GameMode.BrawlCommanders },
            Seeded(4, tournament.Gametime, null) with { GameMode = GameMode.BrawlCommanders }
        ]);
        var matcher = services.GetRequiredService<IRatingService>();
        await matcher.FindSc2ArcadeMatches();
        Assert.IsEmpty(await GetOrderdReplayMatches(services));

        await importer.ImportArcadeReplays([
            Seeded(5, brawl.Gametime.AddMinutes(-20), null) with { GameMode = GameMode.BrawlCommanders }
        ]);
        await matcher.MatchWithNewArcadeReplays(DateTime.MinValue);
        Assert.AreEqual(5L, (await GetOrderdReplayMatches(services)).Single().ArcadeReplay.BnetRecordId);
    }

    [TestMethod]
    public async Task LateBrawlUploadMatchesOnlyTheCorrectSeedForRepeatedRoster()
    {
        using var services = BuildServiceProvider(out var connection);
        using var lifetime = connection;
        var importer = services.GetRequiredService<IImportService>();
        var upload = CreateReplay(1);
        upload.GameMode = GameMode.BrawlCommanders;
        upload.RandomSeed = 42;
        await importer.ImportArcadeReplays([
            Seeded(1, upload.Gametime, 43) with { GameMode = GameMode.BrawlCommanders },
            Seeded(2, upload.Gametime.AddMinutes(-20), 42) with { GameMode = GameMode.BrawlCommanders }
        ]);
        var matcher = (RatingService)services.GetRequiredService<IRatingService>();
        Assert.IsEmpty(await matcher.GetArcadeMatches());
        await importer.InsertReplays([upload]);
        await using var db = await services.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContextAsync();
        await StageRatingUploads(db);
        var matched = await matcher.GetArcadeMatches();
        var link = (await GetOrderdReplayMatches(services)).Single();
        Assert.AreEqual(2L, link.ArcadeReplay.BnetRecordId);
        Assert.IsTrue(matched.SetEquals([link.ArcadeReplay.ArcadeReplayId]));
        Assert.IsTrue(matched.SetEquals(await matcher.GetArcadeMatches()));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public async Task SeededPairsClaimTheirLobbyBeforeFallbackAndMismatchIsRejected(int path)
    {
        using var services = BuildServiceProvider(out var connection);
        using var lifetime = connection;
        var importer = services.GetRequiredService<IImportService>();
        var early = CreateReplay(1);
        var later = CreateReplay(2);
        later.Gametime = early.Gametime.AddMinutes(20);
        later.RandomSeed = uint.MaxValue;
        var mismatch = CreateReplay(3);
        mismatch.Gametime = early.Gametime.AddDays(2);
        mismatch.RandomSeed = 0;
        await importer.InsertReplays([early, later, mismatch]);
        await importer.ImportArcadeReplays([
            Seeded(1, early.Gametime, uint.MaxValue),
            Seeded(2, later.Gametime, null) with { S2gsHash = null },
            Seeded(3, mismatch.Gametime, 2),
            Seeded(4, mismatch.Gametime, 0) with { GameMode = GameMode.Commanders },
            Seeded(5, mismatch.Gametime, 0) with { RegionId = 2 },
            Seeded(6, mismatch.Gametime.AddHours(-13), 0)
        ]);
        var matcher = services.GetRequiredService<IRatingService>();
        await Match(matcher, path);
        await Match(matcher, path);
        var links = await GetOrderdReplayMatches(services);
        Assert.HasCount(2, links);
        Assert.AreEqual(2L, links[0].ArcadeReplay.BnetRecordId);
        Assert.AreEqual(1L, links[1].ArcadeReplay.BnetRecordId);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public async Task EqualSeedCollisionsInEitherDirectionRemainUnlinkedEvenWithFallback(int path)
    {
        using var services = BuildServiceProvider(out var connection);
        using var lifetime = connection;
        var importer = services.GetRequiredService<IImportService>();
        var first = CreateReplay(1);
        first.RandomSeed = 0;
        var second = CreateReplay(2);
        second.Gametime = first.Gametime.AddMinutes(10);
        second.RandomSeed = 0;
        var third = CreateReplay(3);
        third.Gametime = first.Gametime.AddDays(2);
        third.RandomSeed = 7;
        await importer.InsertReplays([first, second, third]);
        await importer.ImportArcadeReplays([
            Seeded(1, first.Gametime.AddMinutes(-5), 0) with { EndedAt = first.Gametime.AddMinutes(5) },
            Seeded(2, first.Gametime, null),
            Seeded(3, third.Gametime, 7), Seeded(4, third.Gametime, 7), Seeded(5, third.Gametime, null)
        ]);
        await Match(services.GetRequiredService<IRatingService>(), path);
        Assert.IsEmpty(await GetOrderdReplayMatches(services));
        await using var db = services.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContext();
        var report = await RatingService.CompareArcadeMatchesAsync(db, first.Gametime.Date, third.Gametime.Date.AddDays(1));
        Assert.HasCount(3, report);
        Assert.IsTrue(report.All(r => r.Ambiguous && r.ProposedId == null));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public async Task TimingBreaksSeedTiesAndLargeDurationDifferenceAloneDoesNotReject(int path)
    {
        using var services = BuildServiceProvider(out var connection);
        using var lifetime = connection;
        var importer = services.GetRequiredService<IImportService>();
        var replay = CreateReplay(1);
        replay.RandomSeed = 42;
        var end = replay.Gametime.AddSeconds(267);
        await importer.InsertReplays([replay]);
        await importer.ImportArcadeReplays([
            Seeded(1, replay.Gametime, 42) with { EndedAt = end, DurationSeconds = 500 },
            Seeded(2, replay.Gametime.AddMinutes(-30), 42) with { EndedAt = end, DurationSeconds = 742 },
            Seeded(3, replay.Gametime, null)
        ]);
        await Match(services.GetRequiredService<IRatingService>(), path);
        Assert.AreEqual(2L, (await GetOrderdReplayMatches(services)).Single().ArcadeReplay.BnetRecordId);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task SeedOnlyEnrichmentReconsidersOldUnlinkedGamesAndPreservesLinks(bool arcadeLate)
    {
        using var services = BuildServiceProvider(out var connection);
        using var lifetime = connection;
        var importer = services.GetRequiredService<IImportService>();
        var replay = CreateReplay(1);
        replay.RandomSeed = arcadeLate ? 0 : null;
        var arcade = Seeded(1, replay.Gametime.AddMinutes(-10), arcadeLate ? null : 0);
        await importer.InsertReplays([replay]);
        await importer.ImportArcadeReplays([arcade]);
        await using var db = services.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContext();
        var original = replay.Gametime.AddHours(1);
        await db.Replays.ExecuteUpdateAsync(s => s.SetProperty(r => r.Imported, original));
        await db.ArcadeReplays.ExecuteUpdateAsync(s => s.SetProperty(r => r.Imported, original));
        if (arcadeLate) await importer.ImportArcadeReplays([arcade with { RandomSeed = 0 }]);
        else
        {
            replay.RandomSeed = 0;
            await importer.InsertReplays([replay]);
        }
        var link = await db.ReplayArcadeMatches.AsNoTracking().SingleAsync();
        Assert.AreEqual(original, (await db.Replays.AsNoTracking().SingleAsync()).Imported);
        Assert.AreEqual(original, (await db.ArcadeReplays.AsNoTracking().SingleAsync()).Imported);
        await db.ArcadeReplaySummaries.ExecuteUpdateAsync(s => s.SetProperty(r => r.RandomSeed, (long?)null));
        await importer.ImportArcadeReplays([arcade with { RandomSeed = 9 }]);
        Assert.AreEqual(link.ReplayArcadeMatchId, (await db.ReplayArcadeMatches.AsNoTracking().SingleAsync()).ReplayArcadeMatchId);
        Assert.AreEqual(0, await db.ArcadeReplayRatings.CountAsync());
    }

    [TestMethod]
    public async Task NewAndEnrichedUploadsCompeteForTheSameSeedWithinOneBatch()
    {
        using var services = BuildServiceProvider(out var connection);
        using var lifetime = connection;
        var importer = services.GetRequiredService<IImportService>();
        var first = CreateReplay(1);
        await importer.InsertReplays([first]);
        var stronger = CreateReplay(2);
        stronger.Gametime = first.Gametime.AddMinutes(10);
        stronger.RandomSeed = 123;
        await importer.ImportArcadeReplays([Seeded(1, first.Gametime, 123) with { EndedAt = stronger.Gametime }]);
        first.RandomSeed = 123;
        await importer.InsertReplays([first, stronger]);
        Assert.AreEqual(stronger.Gametime, (await GetOrderdReplayMatches(services)).Single().Replay.Gametime);
    }

    [TestMethod]
    public async Task RecoveryResolvesSeedPriorityAcrossPageBoundary()
    {
        using var services = BuildServiceProvider(out var connection);
        using var lifetime = connection;
        var importer = services.GetRequiredService<IImportService>();
        var early = CreateReplay(1);
        var later = CreateReplay(2);
        later.Gametime = early.Gametime.AddMinutes(10);
        later.RandomSeed = 123;
        await importer.InsertReplays([early, later]);
        await importer.ImportArcadeReplays([Seeded(1, early.Gametime, 123)]);
        await using var db = services.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContext();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH RECURSIVE seq(id) AS (SELECT 1 UNION ALL SELECT id+1 FROM seq WHERE id < 4999)
            INSERT INTO Replays (ReplayHash, CompatHash, Title, Version, GameMode, RegionId,
                TE, PlayerCount, Gametime, Imported, BaseBuild, Duration, Cannon, Bunker, WinnerTeam, MiddleChanges, Uploaded)
            SELECT 'padding-' || id, '', '', '', 7, 1, 0, 0, {early.Gametime.AddMinutes(5)}, {early.Gametime},
                0, 0, 0, 0, 0, '[]', 1 FROM seq
            """);
        await services.GetRequiredService<IRatingService>().FindSc2ArcadeMatches();
        Assert.AreEqual(later.Gametime, (await GetOrderdReplayMatches(services)).Single().Replay.Gametime);
    }

    [TestMethod]
    public async Task ComparisonIsReadOnlyAndDefaultPolicyKeepsLegacyDecision()
    {
        using var services = BuildServiceProvider(out var connection, useSeeds: false);
        using var lifetime = connection;
        var importer = services.GetRequiredService<IImportService>();
        var replay = CreateReplay(1);
        replay.RandomSeed = 15;
        await importer.InsertReplays([replay]);
        await importer.ImportArcadeReplays([
            Seeded(1, replay.Gametime, 16),
            Seeded(2, replay.Gametime.AddMinutes(-25), 15) with { EndedAt = replay.Gametime.AddSeconds(20), DurationSeconds = 300 }
        ]);
        await using var db = services.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContext();
        async Task<ArcadeMatchComparison> Compare() => (await RatingService.CompareArcadeMatchesAsync(
            db, replay.Gametime.Date, replay.Gametime.Date.AddDays(1))).Single();
        var comparison = await Compare();
        Assert.AreNotEqual(comparison.LegacyId, comparison.ProposedId);
        Assert.IsTrue(comparison.SeedConfirmed);
        Assert.AreEqual(20d, comparison.EndOffsetSeconds);
        Assert.AreEqual(220d, comparison.StartOffsetSeconds);
        Assert.AreEqual(-200, comparison.DurationDifferenceSeconds);
        Assert.IsTrue(comparison.CrossesRatingCutoff);
        Assert.AreEqual(0, await db.ReplayArcadeMatches.CountAsync());
        await services.GetRequiredService<IRatingService>().FindSc2ArcadeMatches();
        var after = await Compare();
        Assert.AreEqual(comparison.LegacyId, after.ExistingId);
        Assert.AreEqual(comparison.ProposedId, after.ProposedId);
        Assert.AreEqual(comparison.LegacyId, (await db.ReplayArcadeMatches.SingleAsync()).ArcadeReplayId);
    }
}

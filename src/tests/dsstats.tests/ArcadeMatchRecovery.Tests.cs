using dsstats.db;
using dsstats.dbServices;
using dsstats.ratings;
using dsstats.shared;
using dsstats.shared.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace dsstats.tests;

public partial class ArcadeMatchDb
{
    // SQLite has no BatchImportCombinedReplays procedure. Populate its upload side
    // before asking which Arcade results the rating rebuild should skip.
    private static Task StageRatingUploads(DsstatsContext db) => db.Database.ExecuteSqlRawAsync("""
        INSERT INTO CombinedReplays (ReplayId, Gametime, GameMode, Duration, TE, PlayerCount, WinnerTeam, Imported)
        SELECT ReplayId, Gametime, GameMode, Duration, TE, PlayerCount, WinnerTeam, Imported
        FROM Replays WHERE PlayerCount > 1 AND Duration > 300 AND WinnerTeam > 0
        """);

    [TestMethod]
    [DataRow(GameMode.BrawlCommanders, 300, 1, false)]
    [DataRow(GameMode.BrawlCommanders, 301, 1, true)]
    [DataRow(GameMode.BrawlCommanders, 900, 0, false)]
    [DataRow(GameMode.Standard, 900, 0, false)]
    [DataRow(GameMode.Commanders, 900, 1, true)]
    [DataRow(GameMode.Commanders, 900, 3, false)]
    public async Task OnlyEligibleUploadsSuppressLinkedArcadeResults(GameMode mode, int duration, int winner, bool suppress)
    {
        using var services = BuildServiceProvider(out var connection);
        using var lifetime = connection;
        var importer = services.GetRequiredService<IImportService>();
        var matcher = (RatingService)services.GetRequiredService<IRatingService>();
        var upload = CreateReplay(1);
        upload.GameMode = mode;
        upload.Duration = duration;
        upload.WinnerTeam = winner;
        upload.RandomSeed = 42;
        await importer.InsertReplays([upload]);
        await importer.ImportArcadeReplays([Seeded(1, upload.Gametime.AddMinutes(-10), 42) with { GameMode = mode }]);
        await using var db = await services.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContextAsync();
        await StageRatingUploads(db);

        var skipped = await matcher.GetArcadeMatches();
        var link = await db.ReplayArcadeMatches.SingleAsync();
        Assert.AreEqual(suppress, skipped.Contains(link.ArcadeReplayId));
        Assert.AreEqual(suppress ? 1 : 0, skipped.Count);
    }

    [TestMethod]
    public async Task UploadOutsideRebuildWindowDoesNotSuppressArcadeResult()
    {
        using var services = BuildServiceProvider(out var connection);
        using var lifetime = connection;
        var importer = services.GetRequiredService<IImportService>();
        var matcher = (RatingService)services.GetRequiredService<IRatingService>();
        var upload = CreateReplay(1);
        upload.Gametime = new DateTime(2021, 1, 31, 23, 59, 59);
        await importer.InsertReplays([upload]);
        await importer.ImportArcadeReplays([CreateArcadeReplay(1, upload.Gametime.AddSeconds(1))]);
        await using var db = await services.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContextAsync();
        await StageRatingUploads(db);
        Assert.IsEmpty(await matcher.GetArcadeMatches());
        Assert.AreEqual(1, await db.ReplayArcadeMatches.CountAsync());
    }

    [TestMethod]
    public async Task RebuildRechecksAnExistingLinkWhenTheUploadBecomesEligible()
    {
        using var services = BuildServiceProvider(out var connection);
        using var lifetime = connection;
        var importer = services.GetRequiredService<IImportService>();
        var matcher = (RatingService)services.GetRequiredService<IRatingService>();
        var upload = CreateReplay(1);
        upload.Duration = 300;
        await importer.InsertReplays([upload]);
        await importer.ImportArcadeReplays([CreateArcadeReplay(1, upload.Gametime.AddMinutes(-10))]);
        await using var db = await services.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContextAsync();
        await StageRatingUploads(db);
        Assert.IsEmpty(await matcher.GetArcadeMatches());
        var link = await db.ReplayArcadeMatches.SingleAsync();

        await db.Replays.ExecuteUpdateAsync(s => s.SetProperty(r => r.Duration, 600));
        await StageRatingUploads(db);
        Assert.IsTrue((await matcher.GetArcadeMatches()).SetEquals([link.ArcadeReplayId]));
        Assert.AreEqual(link.ReplayArcadeMatchId, (await db.ReplayArcadeMatches.SingleAsync()).ReplayArcadeMatchId);
    }

    [TestMethod]
    public async Task DailyRatingMatching_UsesImportTime_AndFullRecoveryIsExplicit()
    {
        using var services = BuildServiceProvider(out var connection);
        using var lifetime = connection;
        var importer = services.GetRequiredService<IImportService>();
        var matcher = (RatingService)services.GetRequiredService<IRatingService>();
        var replay = CreateReplay(1);
        await importer.InsertReplays([replay]);
        await importer.ImportArcadeReplays([CreateArcadeReplay(1, replay.Gametime.AddMinutes(-20))]);
        await using var db = await services.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContextAsync();
        await db.Replays.ExecuteUpdateAsync(s => s.SetProperty(r => r.Imported, DateTime.UtcNow.AddMonths(-6)));
        await db.ArcadeReplays.ExecuteUpdateAsync(s => s.SetProperty(r => r.Imported, DateTime.UtcNow.AddMonths(-8)));

        // An old game imported today must still be matched by daily work.
        var recentImport = CreateReplay(2, startingPlayerId: 10);
        recentImport.Gametime = replay.Gametime.AddDays(1);
        await importer.InsertReplays([recentImport]);
        await importer.ImportArcadeReplays([CreateArcadeReplay(2, recentImport.Gametime.AddMinutes(-20), startingPlayerId: 10)]);
        var recentId = await db.Replays.Where(r => r.Gametime == recentImport.Gametime)
            .Select(r => r.ReplayId).SingleAsync();
        await StageRatingUploads(db);

        Assert.HasCount(1, await matcher.GetArcadeMatches());
        Assert.AreEqual(recentId, (await db.ReplayArcadeMatches.SingleAsync()).ReplayId,
            "Daily matching must use Imported, not the historical game date.");
        Assert.HasCount(1, await matcher.GetArcadeMatches(), "Daily work must not rescan the old import backlog.");

        await matcher.FindSc2ArcadeMatches();
        Assert.AreEqual(2, await db.ReplayArcadeMatches.CountAsync(), "Explicit recovery must catch the old import.");
        await matcher.FindSc2ArcadeMatches();
        Assert.AreEqual(2, await db.ReplayArcadeMatches.CountAsync(), "Recovery must be idempotent.");
    }

    [TestMethod]
    [DataRow(0, 0)]
    [DataRow(179, 1)]
    [DataRow(1691, 0)]
    public async Task FullMatching_DoesNotRequireRatingEligibility(int duration, int winner)
    {
        using var services = BuildServiceProvider(out var connection);
        using var lifetime = connection;
        var importer = services.GetRequiredService<IImportService>();
        var replay = CreateReplay(1);
        replay.Duration = duration;
        replay.WinnerTeam = winner;
        replay.Gametime = new(2021, 2, 1); // Previously excluded by the strict start-date cutoff.
        await importer.InsertReplays([replay]);
        await importer.ImportArcadeReplays([CreateArcadeReplay(1, replay.Gametime.AddMinutes(-15))]);
        await services.GetRequiredService<IRatingService>().FindSc2ArcadeMatches();
        await using var db = await services.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContextAsync();
        Assert.AreEqual(1, await db.ReplayArcadeMatches.CountAsync());
    }

    [TestMethod]
    [DataRow(1, 2)]
    [DataRow(2, 1)]
    public async Task Matching_DoesNotConflateRealmsOrRegions(int region, int realm)
    {
        using var services = BuildServiceProvider(out var connection);
        using var lifetime = connection;
        var importer = services.GetRequiredService<IImportService>();
        var replay = CreateReplay(1);
        var arcade = CreateArcadeReplay(1, replay.Gametime);
        arcade.Players[0].Player.ToonId.Region = region;
        arcade.Players[0].Player.ToonId.Realm = realm;
        await importer.InsertReplays([replay]);
        await importer.ImportArcadeReplays([arcade]);
        await services.GetRequiredService<IRatingService>().ContinueFindSc2ArcadeMatches(DateTime.MinValue);
        await using var db = await services.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContextAsync();
        Assert.AreEqual(0, await db.ReplayArcadeMatches.CountAsync());
    }

    [TestMethod]
    public async Task Matching_RejectsRosterOutsideWindowEvenWhenPrefetched()
    {
        using var services = BuildServiceProvider(out var connection);
        using var lifetime = connection;
        var importer = services.GetRequiredService<IImportService>();
        var replay = CreateReplay(1);
        await importer.InsertReplays([replay]);
        await importer.ImportArcadeReplays([CreateArcadeReplay(1, replay.Gametime.AddHours(13))]);
        await services.GetRequiredService<IRatingService>().MatchNewDsstatsReplays(DateTime.MinValue);
        await using var db = await services.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContextAsync();
        Assert.AreEqual(0, await db.ReplayArcadeMatches.CountAsync());
    }

    [TestMethod]
    public async Task FullMatching_PagesThroughEqualTimestamps()
    {
        using var services = BuildServiceProvider(out var connection);
        using var lifetime = connection;
        var importer = services.GetRequiredService<IImportService>();
        var replay = CreateReplay(1);
        await using var db = await services.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContextAsync();
        db.Replays.AddRange(Enumerable.Range(0, 5000).Select(i => new Replay
        {
            ReplayHash = $"boundary-{i}", Gametime = replay.Gametime,
            PlayerCount = 6, Duration = 500, WinnerTeam = 1
        }));
        await db.SaveChangesAsync();
        await importer.InsertReplays([replay]);
        await importer.ImportArcadeReplays([CreateArcadeReplay(1, replay.Gametime)]);
        await services.GetRequiredService<IRatingService>().FindSc2ArcadeMatches();
        var linked = await db.ReplayArcadeMatches.SingleAsync();
        Assert.AreEqual(await db.Replays.MaxAsync(r => r.ReplayId), linked.ReplayId);
    }

    [TestMethod]
    public async Task Matching_RefreshIncludesEarlierLobbiesAfterGap()
    {
        using var services = BuildServiceProvider(out var connection);
        using var lifetime = connection;
        var importer = services.GetRequiredService<IImportService>();
        var first = CreateReplay(1);
        var later = CreateReplay(2, startingPlayerId: 10);
        later.Gametime = first.Gametime.AddMonths(1);
        await importer.InsertReplays([first, later]);
        await using var db = await services.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContextAsync();
        // Fill the old fixed-size cache entirely before the later game's lobby.
        db.ArcadeReplays.AddRange(Enumerable.Range(1, 25000).Select(i => new ArcadeReplay
        {
            RegionId = 1, BnetRecordId = i, CreatedAt = first.Gametime
        }));
        await db.SaveChangesAsync();
        await importer.ImportArcadeReplays([CreateArcadeReplay(1, later.Gametime.AddMinutes(-20), startingPlayerId: 10)]);
        await services.GetRequiredService<IRatingService>().MatchNewDsstatsReplays(DateTime.MinValue);
        Assert.AreEqual(1, await db.ReplayArcadeMatches.CountAsync());
    }
}

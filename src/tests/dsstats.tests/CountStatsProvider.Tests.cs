using dsstats.db;
using dsstats.dbServices.Stats;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using static dsstats.tests.SynergyStatsProviderTests;

namespace dsstats.tests;

[TestClass]
public sealed class CountStatsProviderTests
{
    private static readonly DateTime Date = new(2026, 2, 15);
    private static readonly ToonIdDto Player = new() { Region = 1, Realm = 1, Id = 101 };

    private static StatsRequest Request() => new()
    {
        Type = StatsType.Count,
        RatingType = RatingType.Commanders,
        TimePeriod = TimePeriod.AllTime
    };

    [TestMethod]
    public void MySqlAggregatesReplayTotalsAndOnlyQueriesRequiredTables()
    {
        var options = new DbContextOptionsBuilder<DsstatsContext>()
            .UseMySql("Server=localhost;Database=dsstats", new MySqlServerVersion(new Version(8, 4, 0)));
        using var db = new DsstatsContext(options.Options);
        var request = Request();
        var filter = StatsFilterResolver.Resolve(request);
        var games = CountStatsProvider.QueryGames(db, request.RatingType, filter);
        var totals = CountStatsProvider.QueryTotals(games, coverage: false).ToQueryString();
        StringAssert.Contains(totals, "COUNT(");
        Assert.IsFalse(totals.Contains("ReplayPlayers"), totals);
        Assert.IsFalse(totals.Contains("BrawlModifiers"), totals);
        var entries = CountStatsProvider.QueryCommanders(db, games, request, filter, null).ToQueryString();
        Assert.IsFalse(entries.Contains("ReplayPlayerRatings"), entries);

        var bounded = new ResolvedStatsFilter { RatingFrom = 1800 };
        var personal = CountStatsProvider.QueryCommanders(db, games, request, bounded, 101).ToQueryString();
        StringAssert.Contains(personal, "ReplayPlayerRatings");
        var brawls = CountStatsProvider.QueryGames(db, RatingType.Brawl, filter);
        StringAssert.Contains(CountStatsProvider.QueryTotals(brawls, coverage: true).ToQueryString(), "BrawlModifiers");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UnfilteredCountsAggregateInSqlWithoutReadingPlayerRatings(bool personal)
    {
        var capture = new PlayerProfileTests.QueryCapture();
        await using var fixture = await TestFixture.CreateAsync(capture);
        var db = fixture.Context;
        await SeedReplayAsync(db, 1, Date, duration: 300);
        await SeedReplayAsync(db, 2, Date, duration: 299, leaverType: LeaverType.OneLeaver);
        await SeedReplayAsync(db, 3, Date);
        await SeedReplayAsync(db, 4, Date);
        db.Replays.Local.Single(r => r.ReplayId == 2).WinnerTeam = 0;
        db.ReplayRatings.Remove(db.ReplayRatings.Local.Single(r => r.ReplayId == 3));
        // Two slots for the same player still represent one replay in the summary.
        foreach (var slot in db.ReplayPlayers.Local.Where(p => p.ReplayPlayerId is 2001 or 3001 or 3002))
            slot.PlayerId = Player.Id;
        await db.SaveChangesAsync();

        var provider = new CountStatsProvider(fixture.ContextFactory, fixture.Caching.Cache);
        var request = Request();
        request.Interest = Commander.Abathur;
        capture.Commands.Clear();
        var result = personal
            ? await provider.GetUserStatsAsync(request, Player)
            : await provider.GetStatsAsync(request);

        Assert.AreEqual(personal ? 3 : 4, result.Count);
        Assert.AreEqual(1, result.ReplaysWithLeaver);
        Assert.AreEqual(1, result.ReplaysWithoutRating);
        Assert.AreEqual(1, result.NoResult);
        Assert.AreEqual(1, result.Under5Min);
        Assert.AreEqual(personal ? 2 : 3, result.CountEnts.Single().Count);
        Assert.IsFalse(capture.Commands.Any(sql => sql.Contains("ReplayPlayerRatings")));
        var replayQueries = capture.Commands.Where(sql => sql.Contains("\"Replays\"")).ToList();
        Assert.HasCount(2, replayQueries);
        Assert.IsTrue(replayQueries.All(sql => sql.Contains("COUNT(", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public async Task RatingBoundsUseOnlyTheSelectedRatingAndLeaveReplayTotalsUnchanged()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var db = fixture.Context;
        await SeedReplayAsync(db, 1, Date, ratingBefore: 2200);
        db.ReplayPlayerRatings.Local.Single(r => r.PlayerId == 101).RatingBefore = 2000;
        db.ReplayRatings.Add(new ReplayRating
        {
            ReplayId = 1,
            RatingType = RatingType.All,
            ReplayPlayerRatings = db.ReplayPlayers.Local.Select(p => new ReplayPlayerRating
            {
                ReplayPlayerId = p.ReplayPlayerId, PlayerId = p.PlayerId,
                RatingType = RatingType.All, RatingBefore = 1500
            }).ToList()
        });
        await db.SaveChangesAsync();
        var provider = new CountStatsProvider(fixture.ContextFactory, fixture.Caching.Cache);
        var request = Request();
        request.Filter = new StatsFilter { DateRange = new() { From = Date, To = Date.AddDays(1) } };

        var cases = new[]
        {
            (Data.MinBuildRating, Data.MaxBuildRating, 6, 1),
            (Data.MinBuildRating, 1800, 0, 0), // Only the All ratings are this low.
            (Data.MinBuildRating, 2000, 1, 1),
            (2200, Data.MaxBuildRating, 5, 0),
            (2000, 2200, 6, 1)
        };
        foreach (var (min, max, participants, appearances) in cases)
        {
            request.Filter.RatingRange = new() { From = min, To = max };
            var global = await provider.GetStatsAsync(request);
            var personal = await provider.GetUserStatsAsync(request, Player);
            Assert.AreEqual(1, global.Count);
            Assert.AreEqual(1, personal.Count);
            Assert.AreEqual(participants, global.CountEnts.Sum(x => x.Count));
            Assert.AreEqual(appearances, personal.CountEnts.Sum(x => x.Count));
        }
    }

    [TestMethod]
    public async Task EmptyDateRangeReturnsZeroesForGlobalAndKnownPlayer()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await SeedReplayAsync(fixture.Context, 1, Date);
        var provider = new CountStatsProvider(fixture.ContextFactory, fixture.Caching.Cache);
        var request = Request();
        request.Filter = new StatsFilter { DateRange = new() { From = Date.AddDays(-1), To = Date } };

        foreach (var result in new[] { await provider.GetStatsAsync(request), await provider.GetUserStatsAsync(request, Player) })
        {
            Assert.AreEqual(0, result.Count);
            Assert.AreEqual(0, result.ReplaysWithLeaver);
            Assert.AreEqual(0, result.ReplaysWithoutRating);
            Assert.AreEqual(0, result.NoResult);
            Assert.AreEqual(0, result.Under5Min);
            Assert.IsEmpty(result.CountEnts);
        }
    }
}

using dsstats.db;
using dsstats.ratings;
using dsstats.shared;
using dsstats.weblib.Players.Profile;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace dsstats.tests;

[TestClass]
public sealed class PlayerReplayCountsTests
{
    [TestMethod]
    public async Task Aggregation_CountsDistinctParticipationAndValidLinksSinceArcadeStart()
    {
        using var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        await using var context = new StagingDsstatsContext(
            new DbContextOptionsBuilder<StagingDsstatsContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        await UseLegacyLinkTable(context);
        Seed(context);
        context.Replays.Add(new()
        {
            ReplayId = 5, ReplayHash = "before-arcade", Gametime = new(2021, 1, 31, 23, 59, 59),
            Imported = new(2026, 1, 1), Players = [new() { PlayerId = 1 }]
        });
        context.ArcadeReplays.Add(new()
        {
            ArcadeReplayId = 9, RegionId = 1, BnetRecordId = 9, CreatedAt = new(2021, 1, 31, 23, 59, 59),
            Imported = new(2026, 1, 1), Players = [new() { PlayerId = 1 }]
        });
        await context.SaveChangesAsync();
        await AddLegacyLinks(context);
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO ReplayArcadeMatches (ReplayId, ArcadeReplayId, MatchTime)
            VALUES (5, 11, '2026-01-01'), (2, 9, '2026-01-01')
            """);

        await Rebuild(context);
        var counts = await context.PlayerReplayCounts.AsNoTracking().ToDictionaryAsync(x => x.PlayerId);
        AssertCounts(counts[1], 3, 2, 1);
        AssertCounts(counts[2], 0, 1, 0); // Arcade only, despite matching numeric ToonId.
        AssertCounts(counts[3], 0, 0, 0);
        AssertCounts(counts[4], 1, 0, 0); // dsstats only.
        Assert.IsTrue(counts.Values.All(x => x.AsOfUtc > DateTime.UtcNow.AddMinutes(-1)));

        // Full rebuilds replace totals; retries never add to the previous snapshot.
        await Rebuild(context);
        AssertCounts(await context.PlayerReplayCounts.AsNoTracking().SingleAsync(x => x.PlayerId == 1), 3, 2, 1);

        await context.Database.ExecuteSqlRawAsync(
            "INSERT INTO ReplayArcadeMatches (ReplayId, ArcadeReplayId, MatchTime) VALUES (2, 11, '2026-01-01')");
        await Rebuild(context);
        AssertCounts(await context.PlayerReplayCounts.AsNoTracking().SingleAsync(x => x.PlayerId == 1), 3, 2, 2);

        await context.Replays.Where(x => x.ReplayId == 1).ExecuteDeleteAsync();
        await Rebuild(context);
        AssertCounts(await context.PlayerReplayCounts.AsNoTracking().SingleAsync(x => x.PlayerId == 1), 2, 2, 1);
    }

    [TestMethod]
    public async Task Aggregation_EmptyDatabaseAndSharedArcadeLinks_PreserveDistinctDsstatsCounts()
    {
        using var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        await using var context = new StagingDsstatsContext(
            new DbContextOptionsBuilder<StagingDsstatsContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        await UseLegacyLinkTable(context);
        await Rebuild(context);
        Assert.AreEqual(0, await context.PlayerReplayCounts.CountAsync());

        Seed(context);
        await context.SaveChangesAsync();
        await AddLegacyLinks(context);
        await Rebuild(context);
        // Historical data can link several dsstats replays to one Arcade record.
        // MatchedReplayCount counts distinct dsstats IDs, so it can exceed ArcadeReplayCount.
        await context.ArcadeReplays.Where(x => x.ArcadeReplayId == 11).ExecuteDeleteAsync();
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO ReplayArcadeMatches (ReplayId, ArcadeReplayId, MatchTime)
            VALUES (2, 10, '2026-01-01'), (3, 10, '2026-01-01')
            """);
        await Rebuild(context);
        AssertCounts(await context.PlayerReplayCounts.AsNoTracking().SingleAsync(x => x.PlayerId == 1), 3, 1, 3);
    }

    [TestMethod]
    public async Task Overview_ReadsPersistedCountsAcrossRatingTypes_AndDistinguishesMissingFromZero()
    {
        var capture = new PlayerProfileTests.QueryCapture();
        using var fixture = new PlayerServiceTests.Fixture(capture);
        using (var context = fixture.CreateContext())
        {
            await context.PlayerRatings.ExecuteDeleteAsync(); // Unrated profiles are supported.
            context.PlayerReplayCounts.AddRange(
                new PlayerReplayCounts
                {
                    PlayerId = 1, DsstatsReplayCount = (long)int.MaxValue + 1, ArcadeReplayCount = 200,
                    MatchedReplayCount = 90, AsOfUtc = new(2026, 12, 4), PublishedAtUtc = new(2026, 12, 4, 4, 0, 0)
                },
                new PlayerReplayCounts { PlayerId = 3, AsOfUtc = new(2026, 12, 4), PublishedAtUtc = new(2026, 12, 4) });
            await context.SaveChangesAsync();
        }

        capture.Commands.Clear();
        var commanders = (await fixture.Service.GetOverview(PlayerProfileTests.Request()))!;
        var standard = (await fixture.Service.GetOverview(PlayerProfileTests.Request(type: RatingType.Standard)))!;
        Assert.AreEqual(commanders.ReplayCounts, standard.ReplayCounts);
        Assert.AreEqual((long)int.MaxValue + 1, commanders.ReplayCounts!.DsstatsReplayCount);
        Assert.AreEqual(DateTimeKind.Utc, commanders.ReplayCounts.AsOfUtc.Kind);
        Assert.AreEqual(DateTimeKind.Utc, commanders.ReplayCounts.PublishedAtUtc.Kind);
        var queries = capture.Commands.Where(x => x.Contains("PlayerOverview: persisted replay counts")).ToList();
        Assert.HasCount(2, queries);
        Assert.IsTrue(queries.All(x => x.Contains("PlayerReplayCounts") && !x.Contains("ReplayPlayers") && !x.Contains("COUNT(")));

        Assert.AreEqual(0L, (await fixture.Service.GetOverview(PlayerProfileTests.Request(3)))!.ReplayCounts!.DsstatsReplayCount);
        var missing = await fixture.Service.GetOverview(new()
        {
            ToonId = new() { Id = 2, Region = 2, Realm = 1 }, RatingType = RatingType.All
        });
        Assert.IsNotNull(missing);
        Assert.IsNull(missing.ReplayCounts);
        Assert.IsNull(await fixture.Service.GetOverview(PlayerProfileTests.Request(999)));
    }

    [TestMethod]
    public async Task CoverageComponent_RendersCountsTimestampAndPendingState()
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var pending = await renderer.RenderComponentAsync<ProfileReplayCounts>();
            StringAssert.Contains(pending.ToHtmlString(), "Counts will be available");
            Assert.IsFalse(pending.ToHtmlString().Contains("<dd>0</dd>"));
            var rendered = await renderer.RenderComponentAsync<ProfileReplayCounts>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(ProfileReplayCounts.Counts)] = new PlayerReplayCountsDto
                {
                    DsstatsReplayCount = 360, ArcadeReplayCount = 200, MatchedReplayCount = 190,
                    AsOfUtc = new(2026, 12, 5, 3, 30, 0, DateTimeKind.Utc)
                }
            }));
            var html = rendered.ToHtmlString();
            foreach (var expected in new[] { "SC2Arcade coverage", 0.95.ToString("P1"), "2021-02-01", "Available on dsstats</dt>", "SC2Arcade replays</dt>", ">190</dd>", ">200</dd>", "2026-12-05T03:30:00", "UTC" })
                StringAssert.Contains(html, expected);
            Assert.IsFalse(html.Contains(">360</dd>"));

            var legacy = await renderer.RenderComponentAsync<ProfileReplayCounts>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(ProfileReplayCounts.Counts)] = new PlayerReplayCountsDto
                {
                    DsstatsReplayCount = 3, ArcadeReplayCount = 1, MatchedReplayCount = 3
                }
            }));
            Assert.IsFalse(legacy.ToHtmlString().Contains(3.0.ToString("P1")));
            Assert.IsFalse(legacy.ToHtmlString().Contains(">3</dd>"));

            var zeroArcade = await renderer.RenderComponentAsync<ProfileReplayCounts>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(ProfileReplayCounts.Counts)] = new PlayerReplayCountsDto { DsstatsReplayCount = 10 }
            }));
            StringAssert.Contains(zeroArcade.ToHtmlString(), "No SC2Arcade replays are available for this player.");
        });
    }

    // These two aggregation tests deliberately exercise historical data from
    // before one-to-one/FK constraints. Other fixtures use the current schema.
    private static async Task UseLegacyLinkTable(DsstatsContext context)
    {
        await context.Database.ExecuteSqlRawAsync("DROP TABLE ReplayArcadeMatches");
        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE ReplayArcadeMatches (
                ReplayArcadeMatchId INTEGER PRIMARY KEY AUTOINCREMENT,
                ReplayId INTEGER NOT NULL, ArcadeReplayId INTEGER NOT NULL, MatchTime TEXT NOT NULL)
            """);
    }

    private static Task AddLegacyLinks(DsstatsContext context) => context.Database.ExecuteSqlRawAsync("""
        INSERT INTO ReplayArcadeMatches (ReplayId, ArcadeReplayId, MatchTime)
        VALUES (1, 10, '2026-01-01'), (3, 999, '2026-01-01'), (999, 11, '2026-01-01')
        """);

    internal static void Seed(DsstatsContext context)
    {
        for (int id = 1; id <= 4; id++)
            context.Players.Add(new() { PlayerId = id, Name = $"Player{id}", ToonId = new() { Id = id == 2 ? 1 : id, Region = id == 2 ? 2 : 1, Realm = 1 } });
        for (int id = 1; id <= 4; id++)
            context.Replays.Add(new()
            {
                ReplayId = id, ReplayHash = $"counts-{id}", Gametime = new(2021, 2, 1), Imported = new(2026, 1, 1),
                Duration = 10, WinnerTeam = 0, GameMode = id == 1 ? GameMode.Standard : GameMode.Commanders,
                Players = [new() { PlayerId = id == 4 ? 4 : 1 }]
            });
        context.ReplayPlayers.Add(new() { ReplayId = 1, PlayerId = 1 });
        for (int id = 10; id <= 12; id++)
            context.ArcadeReplays.Add(new()
            {
                ArcadeReplayId = id, RegionId = 1, BnetRecordId = id, CreatedAt = new(2021, 2, 1), Imported = new(2026, 1, 1),
                Players = [new() { PlayerId = id == 12 ? 2 : 1 }]
            });
        context.ArcadeReplayPlayers.Add(new() { ArcadeReplayId = 10, PlayerId = 1 });
        context.ReplayArcadeMatches.AddRange(
            new ReplayArcadeMatch { ReplayId = 1, ArcadeReplayId = 10, MatchTime = new(2026, 1, 1) },
            new ReplayArcadeMatch { ReplayId = 2, ArcadeReplayId = 12, MatchTime = new(2026, 1, 1) }); // wrong player
    }

    internal static void AssertCounts(PlayerReplayCounts counts, long dsstats, long arcade, long matched)
    {
        Assert.AreEqual(dsstats, counts.DsstatsReplayCount);
        Assert.AreEqual(arcade, counts.ArcadeReplayCount);
        Assert.AreEqual(matched, counts.MatchedReplayCount);
    }

    private static async Task Rebuild(StagingDsstatsContext context)
    {
        await using var transaction = await context.Database.BeginTransactionAsync();
        await RatingService.PopulatePlayerReplayCounts(context);
        await transaction.CommitAsync();
    }
}

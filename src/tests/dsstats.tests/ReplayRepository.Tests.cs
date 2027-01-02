using dsstats.db;
using dsstats.dbServices;
using dsstats.shared;
using dsstats.shared.Interfaces;
using dsstats.weblib.Replays;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Data.Common;

namespace dsstats.tests;

[TestClass]
public sealed class ReplayRepositoryTests
{
    [TestMethod]
    public async Task SqliteReplayLookupsUseIndexes()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await SeedReplayAsync(fixture.Context, 1, new DateTime(2026, 5, 1));
        fixture.Context.ReplayHashAliases.Add(new() { Hash = "alias", ReplayId = 1 });
        await fixture.Context.SaveChangesAsync();

        var capture = new PlayerProfileTests.QueryCapture();
        var factory = new TestDbContextFactory<DsstatsContext>(new DbContextOptionsBuilder<DsstatsContext>()
            .UseSqlite(fixture.Connection, o => o.UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery))
            .AddInterceptors(capture).Options);
        var repository = new ReplayRepository(factory, NullLogger<ReplayRepository>.Instance);
        var cache = new SqliteReplayRatingCache(factory);
        await cache.SaveAsync("alias", [new() { RatingType = RatingType.All }], default);
        Assert.AreEqual("hash-1", (await repository.GetReplayDetails("alias"))?.ReplayHash);
        Assert.IsTrue((await cache.ReadAsync("hash-1", default)).IsComplete);

        var queries = capture.Commands.Where(sql => sql.StartsWith("SELECT")).ToList();
        Assert.IsTrue(queries.Any(sql => sql.Contains("ReplayPlayerRatings")));
        foreach (var sql in queries)
        {
            await using var command = fixture.Connection.CreateCommand();
            command.CommandText = "EXPLAIN QUERY PLAN " + sql;
            await using var reader = await command.ExecuteReaderAsync();
            var plan = new List<string>();
            while (await reader.ReadAsync())
                plan.Add(reader.GetString(3));

            var steps = string.Join(Environment.NewLine, plan);
            if (sql.Contains("ReplayHashAliases"))
                Assert.IsFalse(steps.Contains("CORRELATED SCALAR SUBQUERY"), steps);
            if (sql.Contains("ReplayPlayerRatings"))
                StringAssert.Contains(steps, "IX_ReplayPlayerRatings_ReplayRatingId", steps);
            if (sql.Contains("ReplayPlayers"))
                StringAssert.Contains(steps, "IX_ReplayPlayers_ReplayId", steps);
        }
    }

    [TestMethod]
    public async Task ArcadeList_PagesTiedTimesAndReturnsOneRowPerReplayWithOptionalRatings()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var db = fixture.Context;
        var time = new DateTime(2026, 12, 1);
        db.ArcadeReplays.AddRange(
            new ArcadeReplay { ArcadeReplayId = 1, BnetRecordId = 1, CreatedAt = time, Duration = 800 },
            new ArcadeReplay { ArcadeReplayId = 2, BnetRecordId = 2, CreatedAt = time, Duration = 900 },
            new ArcadeReplay { ArcadeReplayId = 3, BnetRecordId = 3, CreatedAt = time.AddDays(-1), Duration = 700 });
        db.ArcadeReplayRatings.AddRange(
            new ArcadeReplayRating { ArcadeReplayRatingId = 1, ArcadeReplayId = 1, AvgRating = 1450, ExpectedWinProbability = 65 },
            new ArcadeReplayRating { ArcadeReplayRatingId = 2, ArcadeReplayId = 1, AvgRating = 1500, ExpectedWinProbability = 55 });
        await db.SaveChangesAsync();

        var request = new ArcadeReplaysRequest { PageSize = 2, Take = 2 };
        var first = await fixture.Repository.GetArcadeReplays(request);
        CollectionAssert.AreEqual(new[] { "1", "2" }, first.Select(x => x.ReplayHash).ToArray());
        Assert.AreEqual(1450, first[0].AvgRating);
        Assert.AreEqual(0.65, first[0].Exp2Win);
        Assert.IsNull(first[1].AvgRating);
        Assert.IsNull(first[1].Exp2Win);

        request.Page = 2;
        Assert.AreEqual("3", (await fixture.Repository.GetArcadeReplays(request)).Single().ReplayHash);
        request.Page = 1;
        request.TableOrders = [new() { Column = "GameTime", Ascending = true }];
        var ascending = await fixture.Repository.GetArcadeReplays(request);
        CollectionAssert.AreEqual(new[] { "3", "2" }, ascending.Select(x => x.ReplayHash).ToArray());
    }

    [TestMethod]
    public async Task ArcadeList_NameTermsMatchPlayersOnTheSameReplayAndPreserveTeamSizes()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var db = fixture.Context;
        var alice = new Player { Name = "Alice", ToonId = new() { Id = 1, Region = 1, Realm = 1 } };
        var bob = new Player { Name = "Bob", ToonId = new() { Id = 2, Region = 1, Realm = 1 } };
        db.ArcadeReplays.AddRange(
            new ArcadeReplay
            {
                ArcadeReplayId = 1, BnetRecordId = 1,
                Players = [new() { Player = alice, Team = 1 }, new() { Player = bob, Team = 2 }]
            },
            new ArcadeReplay
            {
                ArcadeReplayId = 2, BnetRecordId = 2,
                Players = [new() { Player = alice, Team = 1 }]
            });
        await db.SaveChangesAsync();

        var request = new ArcadeReplaysRequest { Name = "Ali  Bo", Take = 10 };
        Assert.AreEqual(1, await fixture.Repository.GetArcadeReplaysCount(request));
        var replay = (await fixture.Repository.GetArcadeReplays(request)).Single();
        Assert.AreEqual("1", replay.ReplayHash);
        Assert.HasCount(1, replay.CommandersTeam1);
        Assert.HasCount(1, replay.CommandersTeam2);
    }

    [TestMethod]
    public async Task MySqlReplayLookupsDoNotSelectAnUnorderedFirstRow()
    {
        var options = new DbContextOptionsBuilder<DsstatsContext>()
            .UseMySql("Server=localhost;Database=dsstats", new MySqlServerVersion(new Version(8, 4, 0)))
            .ConfigureWarnings(w => w.Throw(CoreEventId.FirstWithoutOrderByAndFilterWarning))
            .AddInterceptors(new StopBeforeConnection()).Options;
        var factory = new TestDbContextFactory<DsstatsContext>(options);
        var repository = new ReplayRepository(factory, NullLogger<ReplayRepository>.Instance);
        var ratings = new ReplayUserRatingService(factory, Options.Create(new ReplayUserRatingOptions()),
            NullLogger<ReplayUserRatingService>.Instance);

        await Assert.ThrowsExactlyAsync<QueryTranslatedException>(() => repository.GetReplayDetails("hash"));
        await Assert.ThrowsExactlyAsync<QueryTranslatedException>(() => ratings.GetRatingAsync("hash", "ip"));
        await Assert.ThrowsExactlyAsync<QueryTranslatedException>(() => repository.GetReplaySpawnPlayback("hash"));
        await Assert.ThrowsExactlyAsync<QueryTranslatedException>(() => repository.GetNextReplay(true, "hash"));
        await Assert.ThrowsExactlyAsync<QueryTranslatedException>(() => ratings.SubmitRatingAsync("hash", "ip", 5));
    }

    // Exercise MySQL's UNION translation without requiring a running MySQL server.
    private sealed class QueryTranslatedException : Exception;

    private sealed class StopBeforeConnection : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default) => throw new QueryTranslatedException();
    }

    [TestMethod]
    public void MySqlReplayLookupsAvoidDependentHashSubqueries()
    {
        var options = new DbContextOptionsBuilder<DsstatsContext>()
            .UseMySql("Server=localhost;Database=dsstats", new MySqlServerVersion(new Version(8, 4, 0)));
        using var db = new DsstatsContext(options.Options);
        foreach (var sql in new[]
        {
            db.ByReplayHash("test").Take(1).ToQueryString(),
            ReplayRepository.QueryRatings(db, "test").ToQueryString()
        })
        {
            StringAssert.Contains(sql, "ReplayHashAliases");
            Assert.IsFalse(sql.Contains("`ReplayId` IN (", StringComparison.OrdinalIgnoreCase), sql);
        }
    }

    [TestMethod]
    [DataRow(0, 900)]
    [DataRow(1, 904)]
    [DataRow(2, 904)]
    public async Task GetReplayDetails_CorrectsLegacyStartOnlyForRecordedWinners(int winnerTeam, int elapsedSeconds)
    {
        await using var fixture = await TestFixture.CreateAsync();
        var end = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        await SeedReplayAsync(fixture.Context, 1, end);
        var replay = await fixture.Context.Replays.SingleAsync();
        replay.WinnerTeam = winnerTeam;
        await fixture.Context.SaveChangesAsync();

        var details = await fixture.Repository.GetReplayDetails("hash-1");
        Assert.IsNotNull(details);
        Assert.AreEqual(end.AddSeconds(-elapsedSeconds), details.Replay.GameStartTime);
        Assert.AreEqual(GameStartTimeSource.LegacyDuration, details.Replay.GameStartTimeSource);
        Assert.AreEqual(900, details.Replay.Duration);
        Assert.IsNull(await fixture.Context.Replays.Select(r => r.GameStartTime).SingleAsync());
    }

    [TestMethod]
    public async Task GetReplays_PositionalFilter_MatchesExactPlayerAndTheirCommander()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await SeedReplayAsync(fixture.Context, 1, new DateTime(2026, 5, 1));
        await SeedReplayAsync(fixture.Context, 2, new DateTime(2026, 5, 2));

        // Same player in the second replay, but on Alarak while someone else plays Abathur.
        var secondReplayPlayer = await fixture.Context.ReplayPlayers.SingleAsync(x => x.ReplayPlayerId == 2002);
        secondReplayPlayer.PlayerId = 101;
        await fixture.Context.SaveChangesAsync();

        var request = new ReplaysRequest
        {
            RatingType = RatingType.Commanders,
            Take = 10,
            Filter = new()
            {
                TimePeriod = TimePeriod.AllTime,
                GameModes = [GameMode.Commanders],
                PosFilters = [new()
                {
                    Commander = Commander.Abathur,
                    PlayerNameOrId = Data.GetToonIdString(new() { Region = 1, Realm = 1, Id = 101 })
                }]
            }
        };

        var replays = await fixture.Repository.GetReplays(request);
        CollectionAssert.AreEqual(new[] { "hash-1" }, replays.Select(x => x.ReplayHash).ToArray());
        Assert.AreEqual(1, await fixture.Repository.GetReplaysCount(request));

        request.Commander = Commander.Abathur.ToString();
        request.Filter.PosFilters.Clear();
        var anotherAbathur = await fixture.Context.ReplayPlayers.SingleAsync(x => x.ReplayPlayerId == 1002);
        anotherAbathur.Race = Commander.Abathur;
        await fixture.Context.SaveChangesAsync();
        Assert.AreEqual(2, await fixture.Repository.GetReplaysCount(request));
        Assert.HasCount(2, await fixture.Repository.GetReplays(request));

        request.Filter.PosFilters.Add(new()
        {
            Commander = Commander.Abathur,
            PlayerNameOrId = Data.GetToonIdString(new() { Region = 2, Realm = 1, Id = 101 })
        });
        Assert.AreEqual(0, await fixture.Repository.GetReplaysCount(request));
        Assert.IsEmpty(await fixture.Repository.GetReplays(request));
    }

    [TestMethod]
    public async Task GetReplays_SortsByLeaverType_WithAndWithoutRatings()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await SeedReplayAsync(fixture.Context, replayId: 1, gametime: new DateTime(2026, 5, 1), leaverType: LeaverType.None);
        await SeedReplayAsync(fixture.Context, replayId: 2, gametime: new DateTime(2026, 5, 2), leaverType: LeaverType.OneLeaver);
        await SeedReplayAsync(fixture.Context, replayId: 3, gametime: new DateTime(2026, 4, 30), seedRating: false);
        await SeedReplayAsync(fixture.Context, replayId: 4, gametime: new DateTime(2026, 5, 4), leaverType: LeaverType.TwoSameTeam);

        var ascending = await fixture.Repository.GetReplays(new ReplaysRequest
        {
            RatingType = RatingType.Commanders,
            Take = 10,
            TableOrders =
            [
                new() { Column = "LeaverType", Ascending = true },
                new() { Column = "GameTime", Ascending = true }
            ]
        });

        CollectionAssert.AreEqual(
            new[] { "hash-3", "hash-1", "hash-2", "hash-4" },
            ascending.Select(s => s.ReplayHash).ToArray());
        Assert.AreEqual(LeaverType.None, ascending[0].LeaverType);
        Assert.IsNull(ascending[0].AvgRating);
        Assert.IsNull(ascending[0].Exp2Win);

        var descending = await fixture.Repository.GetReplays(new ReplaysRequest
        {
            RatingType = RatingType.Commanders,
            Take = 10,
            TableOrders = [new() { Column = "LeaverType", Ascending = false }]
        });

        Assert.AreEqual("hash-4", descending[0].ReplayHash);
        Assert.AreEqual(LeaverType.TwoSameTeam, descending[0].LeaverType);
    }

    [TestMethod]
    public async Task GetReplays_SortsByAverageRatingAndExpectedWinProbability()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await SeedReplayAsync(fixture.Context, replayId: 1, gametime: new DateTime(2026, 5, 1), avgRating: 1500, exp2Win: 0.40);
        await SeedReplayAsync(fixture.Context, replayId: 2, gametime: new DateTime(2026, 5, 2), avgRating: 2000, exp2Win: 0.80);
        await SeedReplayAsync(fixture.Context, replayId: 3, gametime: new DateTime(2026, 5, 3), seedRating: false);
        await SeedReplayAsync(fixture.Context, replayId: 4, gametime: new DateTime(2026, 5, 4), avgRating: 1000, exp2Win: 0.20);

        var byAverageRating = await fixture.Repository.GetReplays(new ReplaysRequest
        {
            RatingType = RatingType.Commanders,
            Take = 10,
            TableOrders = [new() { Column = "AvgRating", Ascending = false }]
        });

        CollectionAssert.AreEqual(
            new[] { "hash-2", "hash-1", "hash-4", "hash-3" },
            byAverageRating.Select(s => s.ReplayHash).ToArray());

        var byExpectedWin = await fixture.Repository.GetReplays(new ReplaysRequest
        {
            RatingType = RatingType.Commanders,
            Take = 10,
            TableOrders = [new() { Column = "Exp2Win", Ascending = true }]
        });

        CollectionAssert.AreEqual(
            new[] { "hash-3", "hash-4", "hash-1", "hash-2" },
            byExpectedWin.Select(s => s.ReplayHash).ToArray());
    }

    [TestMethod]
    public async Task GetReplays_DefaultGameTimeSort_LoadsRatingsForPage()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await SeedReplayAsync(fixture.Context, replayId: 1, gametime: new DateTime(2026, 5, 1), avgRating: 1500, exp2Win: 0.40);
        await SeedReplayAsync(fixture.Context, replayId: 2, gametime: new DateTime(2026, 5, 2), avgRating: 2000, exp2Win: 0.80, leaverType: LeaverType.OneLeaver);
        await SeedReplayAsync(fixture.Context, replayId: 3, gametime: new DateTime(2026, 5, 3), seedRating: false);
        await SeedReplayAsync(fixture.Context, replayId: 4, gametime: new DateTime(2026, 5, 4), avgRating: 1000, exp2Win: 0.20, leaverType: LeaverType.TwoSameTeam);

        var replays = await fixture.Repository.GetReplays(new ReplaysRequest
        {
            RatingType = RatingType.Commanders,
            Take = 4
        });

        CollectionAssert.AreEqual(
            new[] { "hash-4", "hash-3", "hash-2", "hash-1" },
            replays.Select(s => s.ReplayHash).ToArray());
        Assert.AreEqual(1000, replays[0].AvgRating);
        Assert.AreEqual(0.20, replays[0].Exp2Win);
        Assert.AreEqual(LeaverType.TwoSameTeam, replays[0].LeaverType);
        Assert.IsNull(replays[1].AvgRating);
        Assert.IsNull(replays[1].Exp2Win);
        Assert.AreEqual(LeaverType.None, replays[1].LeaverType);
    }

    [TestMethod]
    public async Task GetReplays_DefaultGameTimeSort_LoadsReplayUserRatingsOnlyWhenRequested()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await SeedReplayAsync(
            fixture.Context,
            replayId: 1,
            gametime: new DateTime(2026, 5, 1),
            replayUserVoteCount: 2,
            replayUserScoreSum: 8);

        var defaultReplays = await fixture.Repository.GetReplays(new ReplaysRequest
        {
            RatingType = RatingType.Commanders,
            Take = 10
        });

        Assert.IsNull(defaultReplays[0].ReplayUserVoteCount);
        Assert.IsNull(defaultReplays[0].ReplayUserScore);

        var requestedReplays = await fixture.Repository.GetReplays(new ReplaysRequest
        {
            RatingType = RatingType.Commanders,
            IncludeReplayUserRatings = true,
            Take = 10
        });

        Assert.AreEqual(2, requestedReplays[0].ReplayUserVoteCount);
        Assert.AreEqual(4.0, requestedReplays[0].ReplayUserScore);
    }

    [TestMethod]
    public async Task GetReplays_RatedOnly_ExcludesUnratedAndZeroVoteReplays()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await SeedReplayAsync(
            fixture.Context,
            replayId: 1,
            gametime: new DateTime(2026, 5, 1),
            replayUserVoteCount: 2,
            replayUserScoreSum: 8);
        await SeedReplayAsync(fixture.Context, replayId: 2, gametime: new DateTime(2026, 5, 2));
        await SeedReplayAsync(
            fixture.Context,
            replayId: 3,
            gametime: new DateTime(2026, 5, 3),
            replayUserVoteCount: 0,
            replayUserScoreSum: 0);

        var request = new ReplaysRequest
        {
            IncludeReplayUserRatings = true,
            Filter = new() { RatedOnly = true },
            Take = 10
        };

        var count = await fixture.Repository.GetReplaysCount(request);
        var replays = await fixture.Repository.GetReplays(request);

        Assert.AreEqual(1, count);
        Assert.AreEqual(1, replays.Count);
        Assert.AreEqual("hash-1", replays[0].ReplayHash);
        Assert.AreEqual(2, replays[0].ReplayUserVoteCount);
        Assert.AreEqual(4.0, replays[0].ReplayUserScore);
    }

    [TestMethod]
    public async Task GetReplays_TimePeriod_ComposesWithRatedOnly()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var timeInfo = Data.GetTimePeriodInfo(TimePeriod.Last90Days);
        await SeedReplayAsync(
            fixture.Context,
            replayId: 1,
            gametime: timeInfo.Start.AddDays(-1),
            replayUserVoteCount: 10,
            replayUserScoreSum: 50);
        await SeedReplayAsync(
            fixture.Context,
            replayId: 2,
            gametime: timeInfo.Start,
            replayUserVoteCount: 2,
            replayUserScoreSum: 8);
        await SeedReplayAsync(
            fixture.Context,
            replayId: 3,
            gametime: timeInfo.Start.AddDays(1));
        await SeedReplayAsync(
            fixture.Context,
            replayId: 4,
            gametime: timeInfo.Start.AddDays(2),
            replayUserVoteCount: 0,
            replayUserScoreSum: 0);

        var request = new ReplaysRequest
        {
            IncludeReplayUserRatings = true,
            Filter = new()
            {
                RatedOnly = true,
                TimePeriod = TimePeriod.Last90Days
            },
            Take = 10,
            TableOrders = [new() { Column = nameof(ReplayListDto.ReplayUserScore), Ascending = false }]
        };

        var count = await fixture.Repository.GetReplaysCount(request);
        var replays = await fixture.Repository.GetReplays(request);

        Assert.AreEqual(1, count);
        Assert.AreEqual(1, replays.Count);
        Assert.AreEqual("hash-2", replays[0].ReplayHash);
        Assert.AreEqual(2, replays[0].ReplayUserVoteCount);
        Assert.AreEqual(4.0, replays[0].ReplayUserScore);
    }

    [TestMethod]
    public async Task GetReplays_AllTimeTimePeriod_DoesNotFilterByDate()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var timeInfo = Data.GetTimePeriodInfo(TimePeriod.Last90Days);
        await SeedReplayAsync(
            fixture.Context,
            replayId: 1,
            gametime: timeInfo.Start.AddDays(-1),
            replayUserVoteCount: 10,
            replayUserScoreSum: 50);
        await SeedReplayAsync(
            fixture.Context,
            replayId: 2,
            gametime: timeInfo.Start,
            replayUserVoteCount: 2,
            replayUserScoreSum: 8);

        var request = new ReplaysRequest
        {
            IncludeReplayUserRatings = true,
            Filter = new()
            {
                RatedOnly = true,
                TimePeriod = TimePeriod.AllTime
            },
            Take = 10,
            TableOrders = [new() { Column = nameof(ReplayListDto.ReplayUserScore), Ascending = false }]
        };

        var count = await fixture.Repository.GetReplaysCount(request);
        var replays = await fixture.Repository.GetReplays(request);

        Assert.AreEqual(2, count);
        CollectionAssert.AreEqual(
            new[] { "hash-1", "hash-2" },
            replays.Select(s => s.ReplayHash).ToArray());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task GetReplays_TopRatedLandingPageRequest_CachesOnlyWhenRegistered(bool useCache)
    {
        await using var fixture = await TestFixture.CreateAsync(useCache);
        Assert.IsEmpty(await fixture.Repository.GetReplays(CreateTopRatedReplaysRequest()));
        var timeInfo = Data.GetTimePeriodInfo(TimePeriod.Last90Days);
        await SeedReplayAsync(
            fixture.Context,
            replayId: 1,
            gametime: timeInfo.Start,
            replayUserVoteCount: 2,
            replayUserScoreSum: 8);

        var request = CreateTopRatedReplaysRequest();

        var first = await fixture.Repository.GetReplays(request);

        await SeedReplayAsync(
            fixture.Context,
            replayId: 2,
            gametime: timeInfo.Start.AddDays(1),
            replayUserVoteCount: 2,
            replayUserScoreSum: 10);

        var second = await fixture.Repository.GetReplays(request);

        Assert.AreEqual(1, first.Count);
        Assert.AreEqual("hash-1", first[0].ReplayHash);
        Assert.AreEqual(useCache ? 1 : 2, second.Count);
        Assert.AreEqual(useCache ? "hash-1" : "hash-2", second[0].ReplayHash);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task GetArcadeReplaysCount_Unfiltered_CachesOnlyWhenRegistered(bool useCache)
    {
        await using var fixture = await TestFixture.CreateAsync(useCache);
        var db = fixture.Context;
        db.ArcadeReplays.Add(new() { BnetRecordId = 1, CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        Assert.AreEqual(1, await fixture.Repository.GetArcadeReplaysCount(new()));

        db.ArcadeReplays.Add(new() { BnetRecordId = 2, CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        Assert.AreEqual(useCache ? 1 : 2, await fixture.Repository.GetArcadeReplaysCount(new()));
    }

    [TestMethod]
    public async Task GetReplays_WithSpawnPlayback_ExcludesReplaysWithoutSpawnPlayback()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await SeedReplayAsync(
            fixture.Context,
            replayId: 1,
            gametime: new DateTime(2026, 5, 1),
            seedSpawnPlayback: true);
        await SeedReplayAsync(fixture.Context, replayId: 2, gametime: new DateTime(2026, 5, 2));
        await SeedReplayAsync(
            fixture.Context,
            replayId: 3,
            gametime: new DateTime(2026, 5, 3),
            seedSpawnPlayback: true);

        var request = new ReplaysRequest
        {
            Filter = new() { WithSpawnPlayback = true },
            Take = 10
        };

        var count = await fixture.Repository.GetReplaysCount(request);
        var replays = await fixture.Repository.GetReplays(request);

        Assert.AreEqual(2, count);
        CollectionAssert.AreEqual(
            new[] { "hash-3", "hash-1" },
            replays.Select(s => s.ReplayHash).ToArray());
    }

    [TestMethod]
    public async Task GetReplays_WithSpawnPlayback_ComposesWithRatedOnly()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await SeedReplayAsync(
            fixture.Context,
            replayId: 1,
            gametime: new DateTime(2026, 5, 1),
            replayUserVoteCount: 2,
            replayUserScoreSum: 8,
            seedSpawnPlayback: true);
        await SeedReplayAsync(
            fixture.Context,
            replayId: 2,
            gametime: new DateTime(2026, 5, 2),
            replayUserVoteCount: 2,
            replayUserScoreSum: 10);
        await SeedReplayAsync(
            fixture.Context,
            replayId: 3,
            gametime: new DateTime(2026, 5, 3),
            seedSpawnPlayback: true);

        var request = new ReplaysRequest
        {
            IncludeReplayUserRatings = true,
            Filter = new()
            {
                RatedOnly = true,
                WithSpawnPlayback = true
            },
            Take = 10
        };

        var count = await fixture.Repository.GetReplaysCount(request);
        var replays = await fixture.Repository.GetReplays(request);

        Assert.AreEqual(1, count);
        Assert.AreEqual(1, replays.Count);
        Assert.AreEqual("hash-1", replays[0].ReplayHash);
        Assert.AreEqual(2, replays[0].ReplayUserVoteCount);
    }

    [TestMethod]
    public async Task GetReplays_SortsByReplayUserVoteCount()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await SeedReplayAsync(
            fixture.Context,
            replayId: 1,
            gametime: new DateTime(2026, 5, 1),
            replayUserVoteCount: 1,
            replayUserScoreSum: 5);
        await SeedReplayAsync(
            fixture.Context,
            replayId: 2,
            gametime: new DateTime(2026, 5, 2),
            replayUserVoteCount: 5,
            replayUserScoreSum: 20);

        var ascending = await fixture.Repository.GetReplays(new ReplaysRequest
        {
            Filter = new() { RatedOnly = true },
            Take = 10,
            TableOrders = [new() { Column = nameof(ReplayListDto.ReplayUserVoteCount), Ascending = true }]
        });

        CollectionAssert.AreEqual(
            new[] { "hash-1", "hash-2" },
            ascending.Select(s => s.ReplayHash).ToArray());

        var descending = await fixture.Repository.GetReplays(new ReplaysRequest
        {
            Filter = new() { RatedOnly = true },
            Take = 10,
            TableOrders = [new() { Column = nameof(ReplayListDto.ReplayUserVoteCount), Ascending = false }]
        });

        CollectionAssert.AreEqual(
            new[] { "hash-2", "hash-1" },
            descending.Select(s => s.ReplayHash).ToArray());
    }

    [TestMethod]
    public async Task GetReplays_SortsByReplayUserScoreThenVoteCountAndGameTime()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await SeedReplayAsync(
            fixture.Context,
            replayId: 1,
            gametime: new DateTime(2026, 5, 1),
            replayUserVoteCount: 1,
            replayUserScoreSum: 5);
        await SeedReplayAsync(
            fixture.Context,
            replayId: 2,
            gametime: new DateTime(2026, 5, 2),
            replayUserVoteCount: 3,
            replayUserScoreSum: 15);
        await SeedReplayAsync(
            fixture.Context,
            replayId: 3,
            gametime: new DateTime(2026, 5, 3),
            replayUserVoteCount: 10,
            replayUserScoreSum: 45);

        var descending = await fixture.Repository.GetReplays(new ReplaysRequest
        {
            Filter = new() { RatedOnly = true },
            Take = 10,
            TableOrders = [new() { Column = nameof(ReplayListDto.ReplayUserScore), Ascending = false }]
        });

        CollectionAssert.AreEqual(
            new[] { "hash-2", "hash-1", "hash-3" },
            descending.Select(s => s.ReplayHash).ToArray());

        var ascending = await fixture.Repository.GetReplays(new ReplaysRequest
        {
            Filter = new() { RatedOnly = true },
            Take = 10,
            TableOrders = [new() { Column = nameof(ReplayListDto.ReplayUserScore), Ascending = true }]
        });

        CollectionAssert.AreEqual(
            new[] { "hash-3", "hash-1", "hash-2" },
            ascending.Select(s => s.ReplayHash).ToArray());
    }

    [TestMethod]
    public async Task GetReplays_NameFilter_DoesNotDuplicateReplayRows()
    {
        await using var fixture = await TestFixture.CreateAsync();
        await SeedReplayAsync(
            fixture.Context,
            replayId: 1,
            gametime: new DateTime(2026, 5, 1),
            playerNames: ["Duplicate", "Duplicate", "OtherA", "OtherB", "OtherC", "OtherD"]);
        await SeedReplayAsync(
            fixture.Context,
            replayId: 2,
            gametime: new DateTime(2026, 5, 2),
            playerNames: ["Alpha", "Bravo", "Charlie", "Delta", "Echo", "Foxtrot"]);

        var request = new ReplaysRequest
        {
            Name = "Duplicate",
            RatingType = RatingType.Commanders,
            Take = 10
        };

        var count = await fixture.Repository.GetReplaysCount(request);
        var replays = await fixture.Repository.GetReplays(request);

        Assert.AreEqual(1, count);
        Assert.AreEqual(1, replays.Count);
        Assert.AreEqual("hash-1", replays[0].ReplayHash);
    }

    private static ReplaysRequest CreateTopRatedReplaysRequest()
    {
        return new()
        {
            IncludeReplayUserRatings = true,
            Page = 1,
            PageSize = 7,
            Skip = 0,
            Take = 7,
            Filter = new()
            {
                RatedOnly = true,
                TimePeriod = TimePeriod.Last90Days
            },
            TableOrders = [new() { Column = nameof(ReplayListDto.ReplayUserScore), Ascending = false }]
        };
    }

    [TestMethod]
    public async Task RatingLookupsHonorCancellation()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var token = new CancellationToken(canceled: true);

        await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.Repository.GetReplayRating("hash-1", token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.Repository.GetReplayRatings("hash-1", token));
    }

    [TestMethod]
    [DataRow(RatingType.Standard)]
    [DataRow(RatingType.StandardTE)]
    [DataRow(RatingType.Commanders)]
    [DataRow(RatingType.CommandersTE)]
    public async Task DecoderRatings_UpgradeLegacyCacheAndSwitchPlayerDeltas(RatingType main)
    {
        await using var fixture = await TestFixture.CreateAsync();
        await SeedReplayAsync(fixture.Context, 1, DateTime.UtcNow, seedRating: false);
        var cache = new SqliteReplayRatingCache(fixture.ServiceProvider.GetRequiredService<IDbContextFactory<DsstatsContext>>());
        var details = (await fixture.Repository.GetReplayDetails("hash-1"))!;
        var sidecars = new SpawnPlaybackSidecarCache(new DotNetSpawnPlaybackSidecarDecoder());
        Assert.IsFalse(new ReplayHelper(details, sidecars).HasRating);

        fixture.Context.ReplayRatings.Add(new ReplayRating { ReplayId = 1, RatingType = RatingType.All });
        await fixture.Context.SaveChangesAsync();
        var legacy = await cache.ReadAsync("hash-1", default);
        Assert.IsFalse(legacy.IsComplete);
        Assert.AreEqual(RatingType.All, legacy.Ratings.Single().RatingType);

        var player = details.Replay.Players[0];
        ReplayRatingDto Rating(RatingType type, double delta) => new()
        {
            RatingType = type,
            ReplayPlayerRatings = [new() { ToonId = player.Player.ToonId, RatingType = type, RatingDelta = delta }]
        };
        await cache.SaveAsync("hash-1", [Rating(RatingType.All, 3), Rating(main, 9)], default);
        var cached = await cache.ReadAsync("hash-1", default);
        Assert.IsTrue(cached.IsComplete);
        details.ReplayRatings = await fixture.Repository.GetReplayRatings("hash-1");
        details.Replay.GameMode = main is RatingType.Standard or RatingType.StandardTE ? GameMode.Standard : GameMode.Commanders;
        details.Replay.Title = main is RatingType.StandardTE or RatingType.CommandersTE ? "Direct Strike TE" : "Direct Strike";
        var helper = new ReplayHelper(details, sidecars);
        Assert.AreEqual(main, helper.RatingType);
        Assert.AreEqual(9d, helper.GetRating(player)!.RatingDelta);
        helper.RatingType = RatingType.All;
        Assert.AreEqual(3d, helper.GetRating(player)!.RatingDelta);
        Assert.AreEqual(RatingType.All, (await fixture.Repository.GetReplayRating("hash-1"))!.RatingType);

        await cache.SaveAsync("hash-1", [Rating(RatingType.All, 4)], default);
        var refreshed = await cache.ReadAsync("hash-1", default);
        Assert.IsTrue(refreshed.IsComplete);
        Assert.AreEqual(4d, refreshed.Ratings.Single().ReplayPlayerRatings.Single().RatingDelta);
    }

    private static async Task SeedReplayAsync(
        DsstatsContext context,
        int replayId,
        DateTime gametime,
        LeaverType leaverType = LeaverType.None,
        int avgRating = 1500,
        double exp2Win = 0.50,
        bool seedRating = true,
        int? replayUserVoteCount = null,
        int replayUserScoreSum = 0,
        bool seedSpawnPlayback = false,
        string[]? playerNames = null)
    {
        playerNames ??= ["PlayerA", "PlayerB", "PlayerC", "PlayerD", "PlayerE", "PlayerF"];
        Commander[] commanders =
        [
            Commander.Abathur,
            Commander.Alarak,
            Commander.Artanis,
            Commander.Dehaka,
            Commander.Fenix,
            Commander.Horner
        ];

        var replay = new Replay
        {
            ReplayId = replayId,
            FileName = $"Replay-{replayId}.SC2Replay",
            Title = $"Replay {replayId}",
            Version = "1.0",
            GameMode = GameMode.Commanders,
            RegionId = 1,
            TE = false,
            PlayerCount = 6,
            Gametime = gametime,
            BaseBuild = 90000,
            Duration = 900,
            WinnerTeam = 1,
            ReplayHash = $"hash-{replayId}",
            CompatHash = $"compat-{replayId}",
            Imported = gametime.AddMinutes(1),
            Uploaded = true
        };

        var players = new List<Player>(6);
        var replayPlayers = new List<ReplayPlayer>(6);

        for (int i = 0; i < 6; i++)
        {
            var playerId = replayId * 100 + i + 1;
            var replayPlayerId = replayId * 1000 + i + 1;
            var teamId = i < 3 ? 1 : 2;

            players.Add(new Player
            {
                PlayerId = playerId,
                Name = playerNames[i],
                ToonId = new ToonId
                {
                    Region = 1,
                    Realm = 1,
                    Id = playerId
                }
            });

            replayPlayers.Add(new ReplayPlayer
            {
                ReplayPlayerId = replayPlayerId,
                Name = playerNames[i],
                Race = commanders[i],
                SelectedRace = commanders[i],
                OppRace = Commander.None,
                TeamId = teamId,
                GamePos = i + 1,
                Duration = replay.Duration,
                Result = teamId == 1 ? PlayerResult.Win : PlayerResult.Los,
                TierUpgrades = [],
                Refineries = [],
                ReplayId = replayId,
                PlayerId = playerId
            });
        }

        context.Players.AddRange(players);
        context.Replays.Add(replay);
        context.ReplayPlayers.AddRange(replayPlayers);

        if (seedRating)
        {
            context.ReplayRatings.Add(new ReplayRating
            {
                ReplayRatingId = replayId * 10,
                RatingType = RatingType.Commanders,
                LeaverType = leaverType,
                ExpectedWinProbability = exp2Win,
                AvgRating = avgRating,
                ReplayId = replayId
            });
        }

        if (replayUserVoteCount.HasValue)
        {
            context.ReplayUserRatingSummaries.Add(new ReplayUserRatingSummary
            {
                ReplayUserRatingSummaryId = replayId * 100,
                ReplayId = replayId,
                VoteCount = replayUserVoteCount.Value,
                ScoreSum = replayUserScoreSum,
                UpdatedAt = gametime
            });
        }

        if (seedSpawnPlayback)
        {
            context.ReplaySpawnPlaybacks.Add(new ReplaySpawnPlayback
            {
                ReplayId = replayId,
                FormatVersion = SpawnPlaybackSidecarCodec.FormatVersion,
                Compression = SpawnPlaybackCompression.Brotli,
                CompressedLength = 3,
                UncompressedLength = 10,
                UnitCount = 1,
                Payload = [1, 2, 3],
                CreatedAt = gametime
            });
        }

        await context.SaveChangesAsync();
    }

    private sealed class TestFixture : IAsyncDisposable
    {
        private TestFixture(SqliteConnection connection, ServiceProvider serviceProvider, DsstatsContext context)
        {
            Connection = connection;
            ServiceProvider = serviceProvider;
            Context = context;
            Repository = serviceProvider.GetRequiredService<IReplayRepository>();
        }

        public SqliteConnection Connection { get; }
        public ServiceProvider ServiceProvider { get; }
        public DsstatsContext Context { get; }
        public IReplayRepository Repository { get; }

        public static async Task<TestFixture> CreateAsync(bool useCache = true)
        {
            var connection = new SqliteConnection("Filename=:memory:");
            await connection.OpenAsync();

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddScoped<IReplayRepository, ReplayRepository>();
            if (useCache)
            {
                services.AddHybridCache();
                services.AddSingleton<ArcadeReplayCountCache>();
            }
            services.AddDbContextFactory<DsstatsContext>(options => options.UseSqlite(connection, sqlite =>
                sqlite.MigrationsAssembly("dsstats.migrations.sqlite")));

            var serviceProvider = services.BuildServiceProvider();
            var context = serviceProvider.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContext();
            await context.Database.EnsureDeletedAsync();
            await context.Database.MigrateAsync();

            return new TestFixture(connection, serviceProvider, context);
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await ServiceProvider.DisposeAsync();
            await Connection.DisposeAsync();
        }
    }
}

using dsstats.apiServices;
using dsstats.dbServices;
using dsstats.shared;
using dsstats.shared.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Text.Json;

namespace dsstats.tests;

[TestClass]
public sealed class SessionProgressTests
{
    [TestMethod]
    public void OldBrowserSettingsUseDefaultAndUnsupportedValuesNormalize()
    {
        var old = JsonSerializer.Deserialize<SessionWindowSettings>(
            """{"mode":1,"hours":12,"replayCount":30,"gameMode":6}""", JsonSerializerOptions.Web)!;
        Assert.AreEqual(new SessionWindowSettings { Mode = SessionWindowMode.Count, Hours = 12,
            ReplayCount = 30, GameMode = GameMode.Sabotage, RatingMode = SessionRatingMode.Default }, old.Normalize());
        var invalid = new SessionWindowSettings { Mode = (SessionWindowMode)8, Hours = 5, ReplayCount = 42,
            GameMode = (GameMode)99, RatingMode = (SessionRatingMode)9 };
        Assert.AreEqual(new SessionWindowSettings(), invalid.Normalize());
    }

    [TestMethod]
    [DataRow(GameMode.Standard, 6, "Direct Strike", RatingType.Standard)]
    [DataRow(GameMode.Standard, 6, "Direct Strike TE", RatingType.StandardTE)]
    [DataRow(GameMode.Commanders, 6, "TE in the middle", RatingType.Commanders)]
    [DataRow(GameMode.Commanders, 6, "Direct Strike TE", RatingType.CommandersTE)]
    [DataRow(GameMode.CommandersHeroic, 6, "Direct Strike TE", RatingType.All)]
    [DataRow(GameMode.BrawlCommanders, 6, "Direct Strike", RatingType.Brawl)]
    [DataRow(GameMode.BrawlStandard, 6, "Direct Strike", RatingType.All)]
    [DataRow(GameMode.Standard, 5, "Direct Strike TE", RatingType.All)]
    public void DefaultRatingMatchesTheReplayRegardlessOfCollectionOrder(GameMode mode, int players,
        string title, RatingType expected)
    {
        var replay = Replay("one", mode);
        replay.Replay.Title = title;
        replay.Replay.Players = replay.Replay.Players.Take(players).ToList();
        replay.ReplayRatings = Enum.GetValues<RatingType>().Select(t => Rating(t, (int)t + 10)).ToList();
        Assert.AreEqual(expected, replay.GetDefaultRating()!.RatingType);
        replay.ReplayRatings.Reverse();
        Assert.AreEqual((int)expected + 10d, replay.GetDefaultRating()!.ReplayPlayerRatings[0].RatingDelta);
    }

    private static readonly SessionProfile main = new("Main", new() { Region = 1, Realm = 1, Id = 1 });
    private static readonly SessionProfile alt = new("Alt", new() { Region = 2, Realm = 1, Id = 1 });

    [TestMethod]
    [DataRow(SessionRatingMode.Default, 19d, 15d)]
    [DataRow(SessionRatingMode.All, 5d, 3d)]
    public async Task SessionUsesSelectedDeltasAndLatestRatedReplayPerProfile(SessionRatingMode mode,
        double total, double latestGain)
    {
        var newest = Replay("newest", GameMode.Standard);
        var standard = Replay("standard", GameMode.Standard, Rating(RatingType.All, 3), Rating(RatingType.Standard, 15));
        var commanders = Replay("commanders", GameMode.Commanders, Rating(RatingType.Commanders, 2));
        var legacy = Replay("legacy", GameMode.Standard, Rating(RatingType.All, 2));
        newest.Replay.WinnerTeam = 2;
        var service = Service([newest, standard, commanders, legacy]);
        List<SessionReplayResult> updates = [];
        await foreach (var update in service.GetProgressAsync(new() { RatingMode = mode }, [main, alt], default))
            updates.Add(update.Result);

        Assert.HasCount(4, updates);
        Assert.HasCount(1, updates[0].Replays);
        var result = updates[^1];
        Assert.AreEqual(2400L, result.TotalDuration);
        Assert.AreEqual(0.75, result.Winrate);
        Assert.AreEqual(total, result.TotalGain);
        Assert.IsNull(result.Replays[0].RatingGain);
        Assert.AreEqual(RatingType.All, result.Replays[^1].RatingType);
        Assert.AreEqual(mode == SessionRatingMode.All ? null : RatingType.Commanders, result.Replays[2].RatingType);
        Assert.HasCount(2, result.ProfileRatings);
        foreach (var rating in result.ProfileRatings)
        {
            Assert.AreEqual("standard", rating.Replay.ReplayHash);
            Assert.AreEqual(mode == SessionRatingMode.Default ? RatingType.Standard : RatingType.All, rating.RatingType);
            Assert.AreEqual(1500 + (rating.Profile == main ? latestGain : -latestGain), rating.Rating);
        }
    }

    [TestMethod]
    public async Task SessionFiltersGameModeAndMatchesEveryPartOfTheToonId()
    {
        var replay = Replay("match", GameMode.Standard, Rating(RatingType.Standard, 0));
        var other = Replay("other mode", GameMode.Commanders);
        var wrongRealm = new SessionProfile("Different realm", main.ToonId with { Realm = 2 });
        var service = Service([other, replay]);
        await using var updates = service.GetProgressAsync(new() { GameMode = GameMode.Standard },
            [wrongRealm, alt], default).GetAsyncEnumerator();
        Assert.IsTrue(await updates.MoveNextAsync());
        var result = updates.Current.Result;
        Assert.AreEqual("match", result.Replays.Single().ReplayHash);
        Assert.IsFalse(result.Replays[0].IsWin);
        Assert.AreEqual(0d, result.Replays[0].RatingGain);
        Assert.AreEqual(alt, result.ProfileRatings.Single().Profile);
        Assert.IsFalse(await updates.MoveNextAsync());
    }

    [TestMethod]
    public async Task SwitchingWhileAReplayIsLoadingOnlyPublishesTheNewSelection()
    {
        var replay = Replay("one", GameMode.Standard, Rating(RatingType.Standard, 15), Rating(RatingType.All, 3));
        var delayed = new TaskCompletionSource<List<SessionReplaySummary>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new Mock<ISessionProgressStore>();
        store.SetupSequence(s => s.GetSessionReplaysAsync(It.IsAny<SessionWindowSettings>(), It.IsAny<CancellationToken>()))
            .Returns(delayed.Task).ReturnsAsync([Summary(replay)]);
        var service = new SessionProgressService(store.Object, Decoder());
        using var cts = new CancellationTokenSource();
        await using var old = service.GetProgressAsync(new(), [main], cts.Token).GetAsyncEnumerator();
        var pending = old.MoveNextAsync().AsTask();
        cts.Cancel();
        await using var current = service.GetProgressAsync(new() { RatingMode = SessionRatingMode.All }, [main], default)
            .GetAsyncEnumerator();
        Assert.IsTrue(await current.MoveNextAsync());
        Assert.AreEqual(3d, current.Current.Result.TotalGain);
        delayed.SetResult([Summary(replay)]);
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
    }

    [TestMethod]
    public async Task CachedWindowNeedsOneStoreCallAndNoIndividualLookups()
    {
        var window = Enumerable.Range(1, 50).Select(i => Summary(Replay(i.ToString(), GameMode.Standard,
            Rating(RatingType.Standard, 1)))).ToList();
        var store = new Mock<ISessionProgressStore>();
        var settings = new SessionWindowSettings { Mode = SessionWindowMode.Count, ReplayCount = 50 };
        store.Setup(s => s.GetSessionReplaysAsync(settings, default)).ReturnsAsync(window);
        var server = new Mock<IReplayRepository>();
        var cache = new Mock<IReplayRatingCache>();
        var service = new SessionProgressService(store.Object,
            new(cache.Object, server.Object, NullLogger<DecoderReplayRatings>.Instance));
        var final = SessionReplayResult.Empty;
        await foreach (var update in service.GetProgressAsync(settings, [main], default))
            final = update.Result;
        Assert.HasCount(50, final.Replays);
        Assert.AreEqual(50d, final.TotalGain);
        store.Verify(s => s.GetSessionReplaysAsync(settings, default), Times.Once);
        server.VerifyNoOtherCalls();
        cache.VerifyNoOtherCalls();
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task LegacySessionRatingsUpgradeWhenOnlineAndSurviveOffline(bool online)
    {
        var all = Rating(RatingType.All, 3);
        var summary = Summary(Replay("match", GameMode.Standard)) with
        {
            TournamentEdition = true,
            CachedRatings = new([all], false)
        };
        var store = new Mock<ISessionProgressStore>();
        store.Setup(s => s.GetSessionReplaysAsync(It.IsAny<SessionWindowSettings>(), default))
            .ReturnsAsync([summary with { ReplayHash = "short", Duration = 299 }, summary]);
        var server = new Mock<IReplayRepository>();
        var cache = new Mock<IReplayRatingCache>();
        List<ReplayRatingDto> refreshed = [all, Rating(RatingType.StandardTE, 15)];
        var fetch = server.Setup(r => r.GetReplayRatings("match", default));
        if (online) fetch.ReturnsAsync(refreshed);
        else fetch.ThrowsAsync(new HttpRequestException("Offline"));
        var service = new SessionProgressService(store.Object,
            new(cache.Object, server.Object, NullLogger<DecoderReplayRatings>.Instance));

        await using var updates = service.GetProgressAsync(new(), [main], default).GetAsyncEnumerator();
        Assert.IsTrue(await updates.MoveNextAsync());
        Assert.AreEqual(3d, updates.Current.Result.TotalGain);
        Assert.IsTrue(await updates.MoveNextAsync());
        Assert.AreEqual(online ? 18d : 6d, updates.Current.Result.TotalGain);
        Assert.AreEqual("match", updates.Current.Ratings.ReplayHash);
        Assert.HasCount(online ? 2 : 1, updates.Current.Ratings.ReplayRatings);
        server.Verify(r => r.GetReplayRatings("match", default), Times.Once);
        server.VerifyNoOtherCalls();
        cache.Verify(c => c.SaveAsync("match", refreshed, default), online ? Times.Once() : Times.Never());
        cache.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task SessionRechecksAnIncompleteSnapshotWhenTheOpenReplayHasJustFetchedItsRatings()
    {
        var replay = Replay("match", GameMode.Standard);
        var snapshot = Summary(replay) with { CachedRatings = new([], false) };
        var store = new Mock<ISessionProgressStore>();
        store.Setup(s => s.GetSessionReplaysAsync(It.IsAny<SessionWindowSettings>(), default)).ReturnsAsync([snapshot]);
        var server = new Mock<IReplayRepository>();
        var cache = new Mock<IReplayRatingCache>();
        List<ReplayRatingDto> refreshed = [Rating(RatingType.Standard, 15)];
        cache.SetupSequence(c => c.ReadAsync("match", default))
            .ReturnsAsync(snapshot.CachedRatings).ReturnsAsync(new CachedReplayRatings(refreshed, true));
        server.Setup(r => r.GetReplayRatings("match", default)).ReturnsAsync(refreshed);
        var decoder = new DecoderReplayRatings(cache.Object, server.Object, NullLogger<DecoderReplayRatings>.Instance);
        var service = new SessionProgressService(store.Object, decoder);
        await decoder.LoadAsync(replay);
        await using var updates = service.GetProgressAsync(new(), [main], default).GetAsyncEnumerator();
        Assert.IsTrue(await updates.MoveNextAsync());
        Assert.AreEqual(15d, updates.Current.Result.TotalGain);
        server.Verify(r => r.GetReplayRatings("match", default), Times.Once);
    }

    [TestMethod]
    public async Task SqliteReadsBoundedWindowWithRosterAndCompleteOrLegacyRatings()
    {
        var capture = new PlayerProfileTests.QueryCapture();
        await using var fixture = await SynergyStatsProviderTests.TestFixture.CreateAsync(capture);
        var db = fixture.Context;
        var now = new DateTime(2026, 1, 10, 12, 0, 0, DateTimeKind.Utc);
        for (int id = 1; id <= 12; id++)
            await SynergyStatsProviderTests.SeedReplayAsync(db, id, now.AddHours(id - 12));
        db.Replays.Local.Single(r => r.ReplayId == 12).Title = "Direct Strike TE";
        await db.SaveChangesAsync();
        var cache = new SqliteReplayRatingCache(fixture.ContextFactory);
        var cached = await cache.ReadAsync("hash-12", default);
        await cache.SaveAsync("hash-12", cached.Ratings, default);
        capture.Commands.Clear();
        var newest = await SqliteSessionReplays.ReadAsync(db, new() { Mode = SessionWindowMode.Count }, now, default);
        Assert.HasCount(10, newest);
        Assert.AreEqual("hash-12", newest[0].ReplayHash);
        Assert.AreEqual("hash-3", newest[^1].ReplayHash);
        Assert.IsTrue(newest[0].TournamentEdition);
        Assert.HasCount(6, newest[0].Players);
        Assert.AreEqual(new SessionParticipant(new() { Region = 1, Realm = 1, Id = 1201 }, 1), newest[0].Players[0]);
        Assert.IsTrue(newest[0].CachedRatings.IsComplete);
        Assert.IsFalse(newest[1].CachedRatings.IsComplete);
        Assert.HasCount(6, newest[0].CachedRatings.Ratings.Single().ReplayPlayerRatings);
        Assert.AreEqual(10d, newest[1].CachedRatings.Ratings.Single().ReplayPlayerRatings.Single(r => r.ToonId.Id == 1101).RatingDelta);
        Assert.HasCount(4, capture.Commands);
        Assert.IsFalse(capture.Commands.Any(c => c.Contains("Spawns") || c.Contains("Upgrades") || c.Contains("MiddleChanges")));
        capture.Commands.Clear();
        var timed = await SqliteSessionReplays.ReadAsync(db, new() { Hours = 3 }, now, default);
        Assert.HasCount(4, timed);
        Assert.AreEqual(now.AddHours(-3), timed[^1].Gametime);
        Assert.HasCount(4, capture.Commands);
    }

    private static SessionReplaySummary Summary(ReplayDetails details) =>
        new(details.ReplayHash, details.Replay.Gametime, details.Replay.GameMode, details.Replay.Duration,
            details.Replay.WinnerTeam, details.Replay.Title.EndsWith("TE", StringComparison.Ordinal),
            details.Replay.Players.Select(p => new SessionParticipant(p.Player.ToonId, p.TeamId)).ToList(),
            new(details.ReplayRatings, true));

    private static DecoderReplayRatings Decoder() =>
        new(Mock.Of<IReplayRatingCache>(), Mock.Of<IReplayRepository>(), NullLogger<DecoderReplayRatings>.Instance);

    private static SessionProgressService Service(List<ReplayDetails> replays)
    {
        var store = new Mock<ISessionProgressStore>();
        store.Setup(s => s.GetSessionReplaysAsync(It.IsAny<SessionWindowSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(replays.Select(Summary).ToList());
        return new(store.Object, Decoder());
    }

    private static ReplayRatingDto Rating(RatingType type, double delta) => new()
    {
        RatingType = type,
        ReplayPlayerRatings = [new() { ToonId = main.ToonId, RatingBefore = 1500, RatingDelta = delta },
            new() { ToonId = alt.ToonId, RatingBefore = 1500, RatingDelta = -delta }],
    };

    private static ReplayDetails Replay(string hash, GameMode mode, params ReplayRatingDto[] ratings) => new()
    {
        ReplayHash = hash, ReplayRatings = [.. ratings],
        Replay = new() { GameMode = mode, Duration = 600, WinnerTeam = 1,
            Players = [new() { TeamId = 1, Player = new() { ToonId = main.ToonId with { } } },
                new() { TeamId = 2, Player = new() { ToonId = alt.ToonId with { } } }, new(), new(), new(), new()] },
    };
}

using dsstats.apiServices;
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
        var delayed = new TaskCompletionSource<ReplayDetails?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var repository = new Mock<IReplayRepository>();
        repository.SetupSequence(r => r.GetReplayDetails("one")).Returns(delayed.Task).ReturnsAsync(replay);
        var service = Service([replay], repository);
        using var cts = new CancellationTokenSource();
        await using var old = service.GetProgressAsync(new(), [main], cts.Token).GetAsyncEnumerator();
        var pending = old.MoveNextAsync().AsTask();
        cts.Cancel();
        await using var current = service.GetProgressAsync(new() { RatingMode = SessionRatingMode.All }, [main], default)
            .GetAsyncEnumerator();
        Assert.IsTrue(await current.MoveNextAsync());
        Assert.AreEqual(3d, current.Current.Result.TotalGain);
        delayed.SetResult(replay);
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
    }

    private static SessionProgressService Service(List<ReplayDetails> replays, Mock<IReplayRepository>? repository = null)
    {
        var store = new Mock<ISessionProgressStore>();
        store.Setup(s => s.GetReplayHashesAsync(It.IsAny<SessionWindowSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(replays.Select(r => r.ReplayHash).ToList());
        if (repository is null)
        {
            repository = new();
            foreach (var replay in replays)
                repository.Setup(r => r.GetReplayDetails(replay.ReplayHash)).ReturnsAsync(replay);
        }
        var cache = new Mock<IReplayRatingCache>();
        foreach (var replay in replays)
            cache.Setup(c => c.ReadAsync(replay.ReplayHash, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new CachedReplayRatings(replay.ReplayRatings, true));
        return new(store.Object, repository.Object,
            new DecoderReplayRatings(cache.Object, repository.Object, NullLogger<DecoderReplayRatings>.Instance));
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

using dsstats.apiServices;
using dsstats.shared;
using dsstats.shared.Interfaces;
using dsstats.weblib.Replays;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using Moq;

namespace dsstats.tests;

[TestClass]
public sealed class DecoderReplayRatingsTests
{
    [TestMethod]
    public async Task ReplayRendersWhileRatingsArePendingAndUpdatesWhenTheyArrive()
    {
        await using var services = new ServiceCollection().AddLogging()
            .Configure<HostOptions>(o => o.Kind = HostAppKind.MauiBlazor)
            .AddSingleton(Mock.Of<IPlayerService>())
            .AddSingleton(Mock.Of<IReplayRepository>())
            .AddSingleton(Mock.Of<IJSRuntime>())
            .AddSingleton(new SpawnPlaybackSidecarCache(new DotNetSpawnPlaybackSidecarDecoder()))
            .BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Load(ReplayDetails replay, CancellationToken token)
        {
            await pending.Task.WaitAsync(token);
            replay.ReplayRatings = [new() { RatingType = RatingType.All }];
        }

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var result = renderer.BeginRenderingComponent<ReplayComponent>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(ReplayComponent.ReplayDetails)] = new ReplayDetails { ReplayHash = "hash", Replay = new() { WinnerTeam = 1 } },
                [nameof(ReplayComponent.ModalPresentation)] = true,
                [nameof(ReplayComponent.LoadRatings)] = (Func<ReplayDetails, CancellationToken, Task>)Load
            }));
            var initial = result.ToHtmlString();
            pending.SetResult();
            await result.QuiescenceTask;
            StringAssert.Contains(initial, "Team 1 victory");
            Assert.IsFalse(initial.Contains("ratingSelect"));
            StringAssert.Contains(result.ToHtmlString(), "ratingSelect");
        });
    }

    [TestMethod]
    public async Task LegacyAllSurvivesOfflineAndUpgradesOnReopen()
    {
        var replay = new ReplayDetails { ReplayHash = "hash", Replay = new() { Duration = 600, Players = [new(), new()] } };
        var all = new ReplayRatingDto { RatingType = RatingType.All };
        var main = new ReplayRatingDto { RatingType = RatingType.StandardTE };
        var entry = new CachedReplayRatings([all], false);
        var cache = new Mock<IReplayRatingCache>();
        cache.Setup(c => c.ReadAsync("hash", default)).ReturnsAsync(() => entry);
        cache.Setup(c => c.SaveAsync("hash", It.IsAny<List<ReplayRatingDto>>(), default))
            .Callback<string, List<ReplayRatingDto>, CancellationToken>((_, ratings, _) => entry = new(ratings, true))
            .Returns(Task.CompletedTask);
        var server = new Mock<IReplayRepository>();
        server.SetupSequence(r => r.GetReplayRatings("hash", default))
            .ThrowsAsync(new HttpRequestException("Offline"))
            .ReturnsAsync([main, all])
            .ReturnsAsync([all]);
        DecoderReplayRatings Open() => new(cache.Object, server.Object, NullLogger<DecoderReplayRatings>.Instance);

        await Open().LoadAsync(replay);
        Assert.AreSame(all, replay.ReplayRatings.Single());
        Assert.IsFalse(entry.IsComplete);

        await Open().LoadAsync(replay);
        Assert.IsTrue(entry.IsComplete);
        Assert.HasCount(2, replay.ReplayRatings);
        Assert.AreSame(all, replay.GetAllRating());

        await Open().LoadAsync(replay, forceRefresh: true);
        await Open().LoadAsync(replay);
        Assert.AreSame(all, replay.ReplayRatings.Single());
        server.Verify(r => r.GetReplayRatings("hash", default), Times.Exactly(3));
    }

    [TestMethod]
    public async Task UnratedReplayRemainsEligibleForAnotherFetch()
    {
        var replay = new ReplayDetails { ReplayHash = "hash", Replay = new() { Duration = 600, Players = [new(), new()] } };
        var cache = new Mock<IReplayRatingCache>();
        cache.Setup(c => c.ReadAsync("hash", default)).ReturnsAsync(new CachedReplayRatings([], false));
        var server = new Mock<IReplayRepository>();
        server.Setup(r => r.GetReplayRatings("hash", default)).ReturnsAsync([]);
        for (int i = 0; i < 2; i++)
            await new DecoderReplayRatings(cache.Object, server.Object, NullLogger<DecoderReplayRatings>.Instance).LoadAsync(replay);

        Assert.IsEmpty(replay.ReplayRatings);
        server.Verify(r => r.GetReplayRatings("hash", default), Times.Exactly(2));
        cache.Verify(c => c.SaveAsync("hash", It.IsAny<List<ReplayRatingDto>>(), default), Times.Never);
    }
}

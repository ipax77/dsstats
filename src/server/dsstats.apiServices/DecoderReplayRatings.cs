using dsstats.shared;
using dsstats.shared.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace dsstats.apiServices;

public sealed class DecoderReplayRatings(
    IReplayRatingCache cache,
    [FromKeyedServices("api")] IReplayRepository server,
    ILogger<DecoderReplayRatings> logger)
{
    private readonly SemaphoreSlim fetchLock = new(1, 1);
    private DateTimeOffset nextRequest;

    public async Task LoadAsync(ReplayDetails replay, bool forceRefresh = false, CancellationToken token = default)
    {
        await fetchLock.WaitAsync(token);
        try
        {
            var cached = await cache.ReadAsync(replay.ReplayHash, token);
            replay.ReplayRatings = cached.Ratings;
            if (!forceRefresh && (cached.IsComplete || replay.Replay.Players.Count <= 1 || replay.Replay.Duration < 300))
                return;

            var delay = nextRequest - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, token);

            try
            {
                var ratings = await server.GetReplayRatings(replay.ReplayHash, token);
                if (ratings.Count > 0)
                {
                    await cache.SaveAsync(replay.ReplayHash, ratings, token);
                    replay.ReplayRatings = ratings;
                }
            }
            finally
            {
                nextRequest = DateTimeOffset.UtcNow.AddSeconds(3);
            }
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Could not load ratings for replay {ReplayHash}", replay.ReplayHash);
        }
        finally
        {
            fetchLock.Release();
        }
    }
}

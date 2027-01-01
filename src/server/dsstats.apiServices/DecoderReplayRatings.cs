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
    private string? lastSavedHash;

    public async Task LoadAsync(ReplayDetails replay, bool forceRefresh = false, CancellationToken token = default)
    {
        replay.ReplayRatings = await GetRatingsAsync(replay.ReplayHash, replay.Replay.Players.Count,
            replay.Replay.Duration, null, forceRefresh, token) ?? replay.ReplayRatings;
    }

    internal async Task<List<ReplayRatingDto>> LoadSessionAsync(SessionReplaySummary replay, CancellationToken token)
        => await GetRatingsAsync(replay.ReplayHash, replay.Players.Count, replay.Duration, replay.CachedRatings, false, token)
            ?? replay.CachedRatings.Ratings;

    private async Task<List<ReplayRatingDto>?> GetRatingsAsync(string hash, int playerCount, int duration,
        CachedReplayRatings? cached, bool forceRefresh, CancellationToken token)
    {
        bool eligible = playerCount > 1 && duration >= 300;
        if (cached != null && !forceRefresh && (cached.IsComplete || !eligible))
            return cached.Ratings;

        await fetchLock.WaitAsync(token);
        try
        {
            // The open replay can finish fetching while the session is reading its window.
            if (cached == null || hash == lastSavedHash)
                cached = await cache.ReadAsync(hash, token);
            if (!forceRefresh && (cached.IsComplete || !eligible))
                return cached.Ratings;

            var delay = nextRequest - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, token);

            try
            {
                var ratings = await server.GetReplayRatings(hash, token);
                if (ratings.Count > 0)
                {
                    await cache.SaveAsync(hash, ratings, token);
                    lastSavedHash = hash;
                    return ratings;
                }
            }
            finally
            {
                nextRequest = DateTimeOffset.UtcNow.AddSeconds(3);
            }
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Could not load ratings for replay {ReplayHash}", hash);
        }
        finally
        {
            fetchLock.Release();
        }
        return cached?.Ratings;
    }
}

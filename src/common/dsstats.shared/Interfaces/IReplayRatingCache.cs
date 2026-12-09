namespace dsstats.shared.Interfaces;

public record CachedReplayRatings(List<ReplayRatingDto> Ratings, bool IsComplete);

public interface IReplayRatingCache
{
    Task<CachedReplayRatings> ReadAsync(string replayHash, CancellationToken token);
    Task SaveAsync(string replayHash, List<ReplayRatingDto> ratings, CancellationToken token);
}

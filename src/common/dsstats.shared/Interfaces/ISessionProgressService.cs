namespace dsstats.shared.Interfaces;

public interface ISessionProgressService
{
    IAsyncEnumerable<(SessionReplayResult Result, SessionRatingUpdate Ratings)> GetProgressAsync(
        SessionWindowSettings settings, IReadOnlyList<SessionProfile> profiles, CancellationToken token);
}

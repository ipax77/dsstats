namespace dsstats.shared.Interfaces;

public interface ISessionProgressService
{
    IAsyncEnumerable<(SessionReplayResult Result, ReplayDetails Details)> GetProgressAsync(
        SessionWindowSettings settings, IReadOnlyList<SessionProfile> profiles, CancellationToken token);
}

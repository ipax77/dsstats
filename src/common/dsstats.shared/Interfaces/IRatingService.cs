namespace dsstats.shared.Interfaces;

public interface IRatingService
{
    Task CreateRatings();
    Task ContinueRatings();
    Task PreRatings(List<int> replayIds);
    Task PreRatings(List<ReplayCalcDto> replays);
    Task ProcessPendingRatings(int[]? replayIds, CancellationToken token) => Task.CompletedTask;
    Task ContinueFindSc2ArcadeMatches(DateTime? lastCheckTime = null);
    Task FindSc2ArcadeMatches();
    // Desktop implementations do not import Arcade data.
    Task MatchSeedUpdates(IReadOnlyCollection<int> replayIds, IReadOnlyCollection<int> arcadeIds,
        CancellationToken token = default) => Task.CompletedTask;
    Task MatchWithNewArcadeReplays(DateTime? arcadeImportedAfter = null);
    Task MatchNewDsstatsReplays(DateTime? dsstatsImportedAfter = null);
}
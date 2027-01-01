namespace dsstats.shared.Interfaces;

public interface IReplayRepository
{
    Task<ReplayDetails?> GetSharedReplay(int version, string digest, CancellationToken token = default)
        => Task.FromResult<ReplayDetails?>(null);
    Task<ReplayDetails?> GetReplayDetails(string replayHash);
    Task<byte[]?> GetReplaySpawnPlayback(string replayHash, CancellationToken token = default);
    Task<ReplaySpawnPositionsDto?> GetReplaySpawnPositions(string replayHash, CancellationToken token = default);
    Task<ReplayRatingDto?> GetReplayRating(string replayHash, CancellationToken token = default);
    Task<List<ReplayRatingDto>> GetReplayRatings(string replayHash, CancellationToken token = default);
    Task<ReplayDetails?> GetLatestReplay();
    Task<ReplayDetails?> GetNextReplay(bool after, string replayHash);
    Task<List<ReplayListDto>> GetReplays(ReplaysRequest request, CancellationToken token = default);
    Task<int> GetReplaysCount(ReplaysRequest request, CancellationToken token = default);
    Task<ReplayDetails?> GetArcadeReplayDetails(string replayHash);
    Task<List<ReplayListDto>> GetArcadeReplays(ArcadeReplaysRequest request, CancellationToken token = default);
    Task<int> GetArcadeReplaysCount(ArcadeReplaysRequest request, CancellationToken token = default);
}

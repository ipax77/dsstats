using dsstats.shared;
using dsstats.shared.Interfaces;

namespace dsstats.weblib.Replays;

public sealed class SpawnPositionHydrationState
{
    private readonly Lock hydrationLock = new();
    private (string Hash, int Duration, SpawnPlaybackCompression Compression) key;
    private Task<SpawnPlaybackSidecarDto?>? sidecarTask;

    public Task<SpawnPlaybackSidecarDto?> GetSidecar(
        ReplayDetails replayDetails,
        SpawnPlaybackSidecarCache sidecarCache,
        IReplayRepository replayRepository,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(replayDetails);
        ArgumentNullException.ThrowIfNull(sidecarCache);
        ArgumentNullException.ThrowIfNull(replayRepository);

        if (replayDetails.Replay.SpawnPlayback?.Available != true)
        {
            return Task.FromResult<SpawnPlaybackSidecarDto?>(null);
        }

        lock (hydrationLock)
        {
            return GetOrLoadSidecar(
                replayDetails.ReplayHash, replayDetails.Replay.Duration,
                replayDetails.Replay.SpawnPlayback.Compression,
                sidecarCache,
                replayRepository,
                token);
        }
    }

    private Task<SpawnPlaybackSidecarDto?> GetOrLoadSidecar(
        string replayHash, int duration,
        SpawnPlaybackCompression compression,
        SpawnPlaybackSidecarCache sidecarCache,
        IReplayRepository replayRepository,
        CancellationToken token)
    {
        if (key == (replayHash, duration, compression) && sidecarTask is not null)
        {
            return sidecarTask;
        }

        key = (replayHash, duration, compression);
        sidecarTask = sidecarCache.GetSidecar(replayHash, compression, replayRepository, token, duration);
        return sidecarTask;
    }
}

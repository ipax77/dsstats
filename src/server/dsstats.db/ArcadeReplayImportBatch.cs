using dsstats.shared.Arcade;
using Microsoft.EntityFrameworkCore;

namespace dsstats.db;

public sealed record ArcadeReplayImportBatch(
    int Existing, List<ArcadeReplayDto> Missing, List<ArcadeReplayS2gsHash> MissingHashes)
{
    public static async Task<ArcadeReplayImportBatch> PrepareAsync(DsstatsContext context,
        IEnumerable<ArcadeReplayDto> replays, CancellationToken token)
    {
        var distinct = replays.GroupBy(r => r.GetKey())
            .Select(g => g.FirstOrDefault(r => r.S2gsHash != null) ?? g.First());
        List<ArcadeReplayDto> missing = [];
        List<ArcadeReplayS2gsHash> missingHashes = [];
        int existing = 0;
        // Use the unique (region, bucket, record) index instead of caching the entire replay history.
        foreach (var group in distinct.GroupBy(r => new { r.RegionId, r.BnetBucketId }))
        {
            foreach (var chunk in group.Chunk(500))
            {
                var ids = chunk.Select(r => r.BnetRecordId).ToArray();
                var found = await context.ArcadeReplays
                    .Where(r => r.RegionId == group.Key.RegionId && r.BnetBucketId == group.Key.BnetBucketId
                        && ids.Contains(r.BnetRecordId))
                    .Select(r => new { r.BnetRecordId, r.ArcadeReplayId, HasHash = r.S2gsHash != null })
                    .ToDictionaryAsync(r => r.BnetRecordId, token);
                existing += found.Count;
                foreach (var replay in chunk)
                {
                    if (!found.TryGetValue(replay.BnetRecordId, out var row))
                        missing.Add(replay);
                    else if (!row.HasHash && replay.S2gsHash is { } hash)
                        missingHashes.Add(new() { ArcadeReplayId = row.ArcadeReplayId, Hash = Convert.FromHexString(hash) });
                }
            }
        }
        return new(existing, missing, missingHashes);
    }
}

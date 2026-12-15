using dsstats.shared.Arcade;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace dsstats.db;

// Existing summaries are tracked by the caller's context. Save them in the same
// transaction as the inserts, or dispose the context without saving for preview.
public sealed record ArcadeReplayImportBatch(
    int Existing, List<ArcadeReplayDto> Missing, List<ArcadeReplaySummary> NewSummaries,
    List<int> SeedUpdates, int Updated, Dictionary<int, int> DelayedSeeds, Dictionary<int, int> DelayedCrossings)
{
    public static async Task<ArcadeReplayImportBatch> PrepareAsync(DsstatsContext context,
        IEnumerable<ArcadeReplayDto> replays, ILogger logger, CancellationToken token)
    {
        List<ArcadeReplayDto> missing = [];
        List<ArcadeReplaySummary> summaries = [];
        List<int> seedUpdates = [];
        Dictionary<int, int> delayedSeeds = [], delayedCrossings = [];
        int existing = 0, updated = 0;
        var lobbies = replays.GroupBy(r => r.GetKey());
        // Use the unique lobby index instead of caching the entire replay history.
        foreach (var group in lobbies.GroupBy(g => new { g.Key.RegionId, g.Key.BnetBucketId }))
        {
            foreach (var chunk in group.Chunk(500))
            {
                var ids = chunk.Select(g => g.Key.BnetRecordId).ToArray();
                var found = await context.ArcadeReplays.AsTracking()
                    .Where(r => r.RegionId == group.Key.RegionId && r.BnetBucketId == group.Key.BnetBucketId
                        && ids.Contains(r.BnetRecordId))
                    .Select(r => new { r.BnetRecordId, r.ArcadeReplayId, r.Duration, r.Summary })
                    .ToDictionaryAsync(r => r.BnetRecordId, token);
                existing += found.Count;
                foreach (var lobby in chunk)
                {
                    found.TryGetValue(lobby.Key.BnetRecordId, out var row);
                    var summary = row?.Summary;
                    var hash = summary == null ? lobby.FirstOrDefault(r => r.S2gsHash != null)?.S2gsHash
                        : Convert.ToHexStringLower(summary.Hash);
                    if (hash == null)
                    {
                        if (row == null) missing.Add(lobby.First());
                        continue;
                    }

                    var seed = summary?.RandomSeed;
                    var duration = summary?.DurationSeconds;
                    var end = summary?.EndedAt;
                    var mode = summary?.LobbyMode;
                    foreach (var replay in lobby)
                    {
                        if (replay.S2gsHash != null && replay.S2gsHash != hash)
                        {
                            logger.LogWarning("Conflicting S2GS hash for {Lobby}, ignoring that summary", lobby.Key);
                            continue;
                        }
                        Merge(ref seed, replay.RandomSeed, nameof(replay.RandomSeed));
                        Merge(ref duration, replay.DurationSeconds, nameof(replay.DurationSeconds));
                        Merge(ref end, replay.EndedAt, nameof(replay.EndedAt));
                        Merge(ref mode, replay.LobbyMode, nameof(replay.LobbyMode));
                    }

                    if (row == null)
                    {
                        missing.Add(lobby.First() with
                        {
                            S2gsHash = hash, RandomSeed = seed, DurationSeconds = duration, EndedAt = end, LobbyMode = mode
                        });
                        continue;
                    }
                    int region = group.Key.RegionId;
                    if (summary?.RandomSeed == null && seed.HasValue)
                    {
                        seedUpdates.Add(row.ArcadeReplayId);
                        delayedSeeds[region] = delayedSeeds.GetValueOrDefault(region) + 1;
                    }
                    if (summary?.DurationSeconds == null && duration.HasValue && (duration > 300) != (row.Duration > 300))
                        delayedCrossings[region] = delayedCrossings.GetValueOrDefault(region) + 1;
                    if (summary == null)
                    {
                        summary = new() { ArcadeReplayId = row.ArcadeReplayId, Hash = Convert.FromHexString(hash) };
                        summaries.Add(summary);
                    }
                    else if (summary.RandomSeed != seed || summary.DurationSeconds != duration
                        || summary.EndedAt != end || summary.LobbyMode != mode) updated++;

                    summary.RandomSeed = seed;
                    summary.DurationSeconds = duration;
                    summary.EndedAt = end;
                    summary.LobbyMode = mode;

                    void Merge<T>(ref T? current, T? incoming, string field) where T : struct
                    {
                        if (incoming == null) return;
                        if (current == null) current = incoming;
                        else if (!current.Equals(incoming))
                            logger.LogWarning("Conflicting {Field} for {Lobby}, keeping {Current} over {Incoming}",
                                field, lobby.Key, current, incoming);
                    }
                }
            }
        }
        return new(existing, missing, summaries, seedUpdates, updated, delayedSeeds, delayedCrossings);
    }
}

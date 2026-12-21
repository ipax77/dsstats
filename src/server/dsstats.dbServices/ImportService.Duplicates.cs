
using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;

namespace dsstats.dbServices;

public partial class ImportService
{
    private async Task<DuplicateResult> HandleDuplicates(
        List<Replay> replays,
        DsstatsContext context,
        IReadOnlyDictionary<string, SpawnPlaybackEncodedSidecar> sidecarsByReplayHash)
    {
        var dedupedReplays = replays
            .GroupBy(r => r.ReplayHash)
            .Select(g =>
            {
                var keeper = g.OrderByDescending(r => r.Duration).First();
                // Collect optional metadata even when the longest recording came from an older client.
                foreach (var duplicate in g.Where(x => x != keeper))
                {
                    MergeBrawl(keeper, duplicate);
                    SetUploaders(keeper, duplicate);
                    keeper.RandomSeed ??= duplicate.RandomSeed;
                    KeepTiming(keeper, duplicate);
                }
                return keeper;
            })
            .ToList();

        var importReplayHashes = dedupedReplays.Select(s => s.ReplayHash).ToHashSet();
        var dbReplays = await context.Replays
            .Include(i => i.Players)
            .Where(x => importReplayHashes.Contains(x.ReplayHash))
            .ToDictionaryAsync(k => k.ReplayHash, v => v);
        await LoadTrackedBrawls(context, dbReplays.Values, CancellationToken.None);
        var dbReplayHashesWithSidecars = await context.ReplaySpawnPlaybacks
            .Where(x => x.Replay != null && importReplayHashes.Contains(x.Replay.ReplayHash))
            .Select(x => x.Replay!.ReplayHash)
            .ToHashSetAsync();

        DuplicateResult result = new();

        foreach (var replay in dedupedReplays)
        {
            sidecarsByReplayHash.TryGetValue(replay.ReplayHash, out var incomingSidecar);
            if (dbReplays.TryGetValue(replay.ReplayHash, out var dbReplay))
            {
                if (replay.Duration > dbReplay.Duration)
                {
                    var sidecarToSave = incomingSidecar;
                    if (sidecarToSave is null && dbReplayHashesWithSidecars.Contains(dbReplay.ReplayHash))
                    {
                        sidecarToSave = await GetSpawnPlaybackSidecar(dbReplay.ReplayId, context);
                    }

                    if (dbReplay.BrawlModifiers is { Count: > 0 })
                    {
                        // Deleting the old recording cascades to its dependent rows.
                        // Preserve the best compatible sequence on the new recording.
                        MergeBrawl(dbReplay, replay);
                        replay.BrawlModifiers = null;
                        foreach (var player in replay.Players) player.AuraPicks = null;
                        MergeBrawl(replay, dbReplay);
                    }
                    SetUploaders(replay, dbReplay);
                    replay.RandomSeed = dbReplay.RandomSeed ?? replay.RandomSeed;
                    KeepTiming(replay, dbReplay, preferOtherOnTie: true);
                    await DeleteReplay(dbReplay.ReplayHash, context);
                    result.ReplaysToImport.Add(replay);
                    if (sidecarToSave is not null)
                    {
                        result.SidecarsToSave.Add(new(replay, null, sidecarToSave, ReplaceExisting: true));
                    }
                    result.Replaced++;
                }
                else
                {
                    MergeBrawl(dbReplay, replay);
                    SetUploaders(dbReplay, replay);
                    KeepTiming(dbReplay, replay);
                    if (dbReplay.RandomSeed == null && replay.RandomSeed.HasValue)
                    {
                        dbReplay.RandomSeed = replay.RandomSeed;
                        result.SeedUpdates.Add(dbReplay.ReplayId);
                    }
                    if (incomingSidecar is not null && !dbReplayHashesWithSidecars.Contains(dbReplay.ReplayHash))
                    {
                        result.SidecarsToSave.Add(new(null, dbReplay.ReplayId, incomingSidecar, ReplaceExisting: false));
                        dbReplayHashesWithSidecars.Add(dbReplay.ReplayHash);
                    }
                    result.Duplicates++;
                }
            }
            else
            {
                result.ReplaysToImport.Add(replay);
                if (incomingSidecar is not null)
                {
                    result.SidecarsToSave.Add(new(replay, null, incomingSidecar, ReplaceExisting: true));
                }
            }
        }

        return result;
    }

    private static void KeepTiming(Replay selected, Replay other, bool preferOtherOnTie = false)
    {
        if (selected.Gametime == other.Gametime && selected.Duration == other.Duration)
            selected.RecordingDurationMs ??= other.RecordingDurationMs;
        if (other.GameStartTimeSource > selected.GameStartTimeSource ||
            (preferOtherOnTie && selected.GameStartTimeSource == other.GameStartTimeSource))
        {
            selected.GameStartTime = other.GameStartTime;
            selected.GameStartTimeSource = other.GameStartTimeSource;
            selected.GameStartHash = other.GameStartHash;
        }
    }

    private static void SetUploaders(Replay keepReplay, Replay dupReplay)
    {
        var dupPlayers = dupReplay.Players.Where(x => x.IsUploader).ToList();
        if (dupPlayers.Count == 0)
        {
            return;
        }

        foreach (var replayPlayer in keepReplay.Players.Where(x => !x.IsUploader))
        {
            var dupPlayer = dupPlayers.FirstOrDefault(f => f.PlayerId == replayPlayer.PlayerId);
            if (dupPlayer is not null)
            {
                replayPlayer.IsUploader = true;
            }
        }
    }

    private static async Task DeleteReplay(string replayHash, DsstatsContext context)
    {
        try
        {
            var replay = await context.Replays
                .Include(i => i.Players)
                    .ThenInclude(i => i.Spawns)
                        .ThenInclude(i => i.Units)
                .Include(i => i.Ratings)
                    .ThenInclude(i => i.ReplayPlayerRatings)
                .Include(i => i.Players)
                    .ThenInclude(i => i.Ratings)
                .Include(i => i.Players)
                    .ThenInclude(i => i.Upgrades)
                .FirstOrDefaultAsync(f => f.ReplayHash == replayHash);

            if (replay is not null)
            {
                // Include links in the same SaveChanges transaction as the deletion.
                // This also works before the FK migration has been deployed.
                var links = await context.ReplayArcadeMatches
                    .Where(x => x.ReplayId == replay.ReplayId)
                    .ToListAsync();
                context.ReplayArcadeMatches.RemoveRange(links);
                // The optional upgrade relationship otherwise leaves rows with a null ReplayPlayerId.
                context.PlayerUpgrades.RemoveRange(replay.Players.SelectMany(player => player.Upgrades));
                context.Replays.Remove(replay);
                await context.SaveChangesAsync();
            }
        }
        catch (Exception)
        {
            throw;
        }
    }

    private static async Task<SpawnPlaybackEncodedSidecar?> GetSpawnPlaybackSidecar(int replayId, DsstatsContext context)
    {
        return await context.ReplaySpawnPlaybacks
            .AsNoTracking()
            .Where(x => x.ReplayId == replayId)
            .Select(x => new SpawnPlaybackEncodedSidecar(
                x.Payload,
                x.CompressedLength,
                x.UncompressedLength,
                x.UnitCount,
                x.FormatVersion,
                x.Compression))
            .FirstOrDefaultAsync();
    }

    private static async Task SaveSpawnPlaybackSidecars(List<SpawnPlaybackSidecarSave> sidecars, DsstatsContext context, CancellationToken token = default)
    {
        var replayIds = sidecars
            .Select(sidecar => sidecar.Replay?.ReplayId ?? sidecar.ReplayId.GetValueOrDefault())
            .Where(replayId => replayId > 0)
            .Distinct()
            .ToList();
        if (replayIds.Count == 0)
        {
            return;
        }

        var existingByReplayId = await context.ReplaySpawnPlaybacks
            .Where(x => replayIds.Contains(x.ReplayId))
            .ToDictionaryAsync(k => k.ReplayId, token);

        bool changed = false;
        foreach (var sidecar in sidecars)
        {
            int replayId = sidecar.Replay?.ReplayId ?? sidecar.ReplayId.GetValueOrDefault();
            if (replayId == 0)
            {
                continue;
            }

            if (existingByReplayId.TryGetValue(replayId, out var existing))
            {
                if (!sidecar.ReplaceExisting)
                {
                    continue;
                }

                ApplySpawnPlayback(existing, sidecar.SpawnPlayback);
                changed = true;
            }
            else
            {
                var entity = new ReplaySpawnPlayback
                {
                    ReplayId = replayId,
                    CreatedAt = DateTime.UtcNow
                };
                ApplySpawnPlayback(entity, sidecar.SpawnPlayback);
                context.ReplaySpawnPlaybacks.Add(entity);
                existingByReplayId[replayId] = entity;
                changed = true;
            }
        }

        if (changed)
        {
            await context.SaveChangesAsync(token);
        }
    }

    private static void ApplySpawnPlayback(ReplaySpawnPlayback entity, SpawnPlaybackEncodedSidecar sidecar)
    {
        entity.FormatVersion = sidecar.FormatVersion;
        entity.Compression = sidecar.Compression;
        entity.CompressedLength = sidecar.CompressedLength;
        entity.UncompressedLength = sidecar.UncompressedLength;
        entity.UnitCount = sidecar.UnitCount;
        entity.Payload = sidecar.Payload;
        entity.CreatedAt = DateTime.UtcNow;
    }
}

internal sealed class DuplicateResult
{
    public List<int> SeedUpdates { get; } = [];
    public int Duplicates { get; set; }
    public int Replaced { get; set; }
    public List<Replay> ReplaysToImport { get; set; } = [];
    public List<SpawnPlaybackSidecarSave> SidecarsToSave { get; } = [];
}

internal sealed record SpawnPlaybackSidecarSave(
    Replay? Replay,
    int? ReplayId,
    SpawnPlaybackEncodedSidecar SpawnPlayback,
    bool ReplaceExisting);

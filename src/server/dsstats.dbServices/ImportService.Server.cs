using dsstats.db;
using dsstats.db.Extensions;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Data;
using System.Data.Common;

namespace dsstats.dbServices;

public partial class ImportService
{
    // Both channels and InHouse use the API singleton. Serializable transactions
    // also protect the candidate reads when more than one API process is running.
    private readonly SemaphoreSlim importGate = new(1, 1);

    public async Task<ReplayImportReport> ImportBatchAsync(List<ReplayImportDto> imports, string source, CancellationToken token)
    {
        if (matching != null) return await ImportServerBatch(imports, source, token);
        await InsertReplayImports(imports);
        return new(imports.Select(x => x.Replay.ComputeHash()).Distinct().ToDictionary(h => h), 0);
    }

    private async Task<ReplayImportReport> ImportServerBatch(List<ReplayImportDto> imports, string source,
        CancellationToken token, List<string>? payloadHashes = null)
    {
        List<Recording> inputs = [];
        for (int i = 0; i < imports.Count; i++)
        {
            var dto = imports[i].Replay;
            if (!dto.IsValid()) continue;
            NormalizeReplayPlayerCompatHashes(dto);
            AdjustReplayResult(dto);
            inputs.Add(new(imports[i], ReplayEvidence.From(dto, payloadHashes?[i])));
        }
        if (inputs.Count == 0) return new([], 0);

        await importGate.WaitAsync(token);
        try
        {
            Init();
            for (int attempt = 0; ; attempt++)
            {
                await using var db = await contextFactory.CreateDbContextAsync(token);
                List<Replay> changed = [];
                List<int> enriched = [];
                ReplayImportReport report;
                await playerSs.WaitAsync(token);
                try
                {
                    await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
                    var unchanged = await TryUnchangedBatch(db, inputs, token);
                    if (unchanged != null)
                    {
                        await tx.CommitAsync(token);
                        logger.LogInformation("Replay matching {Source}: {Count} unchanged recordings", source, inputs.Count);
                        return unchanged;
                    }
                    var (games, conflicts) = await MatchBatch(db, inputs, source, token);
                    report = new([], conflicts);
                    foreach (var game in games)
                        foreach (var recording in game.Inputs)
                            report.CanonicalHashes[recording.Evidence.Hash] = game.Hash;
                    var definitions = await PersistGames(db, games, changed, enriched, token);
                    await tx.CommitAsync(token);
                    definitions.Publish();
                }
                catch (Exception ex) when (attempt < 2 && IsImportRace(ex))
                {
                    logger.LogWarning("Retrying replay identity lookup for {Source} after a concurrent write", source);
                    lock (initLock) isInit = false;
                    Init();
                    await Task.Delay(TimeSpan.FromMilliseconds(50 * (attempt + 1)), token);
                    continue;
                }
                finally { playerSs.Release(); }

                // Rebuild derived data after commit. Older games receive their final
                // ratings through the regular full rebuild.
                var recent = changed.Where(r => r.Gametime > DateTime.UtcNow.AddHours(-3))
                    .AsQueryable().ToReplayCalcDtos().ToList();
                if (recent.Count > 0) await ratingService.PreRatings(recent);
                if (enriched.Count > 0)
                    await ratingService.MatchSeedUpdates(enriched.Concat(changed.Select(r => r.ReplayId)).Distinct().ToArray(), [], token);
                return report;
            }
        }
        finally { importGate.Release(); }
    }

    private static bool IsImportRace(Exception ex) =>
        ex.GetBaseException() is DbException error &&
        (error.SqlState is "23505" or "40001" or "40P01"
            || error.Message.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase)
            || error.Message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase)
            || error.Message.Contains("database is locked", StringComparison.OrdinalIgnoreCase));

    private async Task<BatchDefinitions> PersistGames(DsstatsContext db, List<Game> games, List<Replay> changed,
        List<int> enriched, CancellationToken token)
    {
        var ids = games.Where(g => g.Id != 0).Select(g => g.Id).ToArray();
        Dictionary<int, Replay> existing = ids.Length == 0 ? [] : await db.Replays.Include(r => r.Players)
            .Where(r => ids.Contains(r.ReplayId)).ToDictionaryAsync(r => r.ReplayId, token);
        HashSet<int> sidecarIds = ids.Length == 0 || !games.Any(g => g.Inputs.Any(x => x.Import.SpawnPlayback != null))
            ? [] : await db.ReplaySpawnPlaybacks.Where(s => ids.Contains(s.ReplayId))
            .Select(s => s.ReplayId).ToHashSetAsync(token);
        var upgraded = games.Where(g => g.Upgrade != null && g.Id != 0).Select(g => g.Id).ToArray();
        if (upgraded.Length > 0)
        {
            // Keep the replay and player IDs, including all external references.
            // Only derived results and the old recording's child rows are stale.
            await db.ReplayBuildDetails.Where(b => upgraded.Contains(b.ReplayId)).ExecuteDeleteAsync(token);
            await db.ReplayRatings.Where(r => upgraded.Contains(r.ReplayId)).ExecuteDeleteAsync(token);
            var playerIds = existing.Values.Where(r => upgraded.Contains(r.ReplayId))
                .SelectMany(r => r.Players).Select(p => p.ReplayPlayerId).ToArray();
            await db.PlayerUpgrades.Where(u => playerIds.Contains(EF.Property<int>(u, "ReplayPlayerId")))
                .ExecuteDeleteAsync(token);
            await db.Spawns.Where(s => playerIds.Contains(s.ReplayPlayerId)).ExecuteDeleteAsync(token);
        }

        var definitions = await PrepareDefinitions(db, games, token);
        List<SpawnPlaybackSidecarSave> sidecars = [];
        foreach (var game in games)
        {
            var bestSidecar = game.Inputs.Where(x => x.Import.SpawnPlayback is { UnitCount: > 0 }
                    && SpawnPlaybackEligibility.IsEligible(x.Evidence.Roster.Length, x.Evidence.Duration))
                .OrderByDescending(x => x.Evidence.Duration).FirstOrDefault();
            existing.TryGetValue(game.Id, out var replay);
            bool suppliedSeed = replay != null && !replay.RandomSeed.HasValue && game.Evidence.Seed.HasValue;
            if (game.Upgrade is { } winner)
            {
                var incoming = winner.Import.Replay.ToEntity(bestSidecar?.Evidence.Duration == winner.Evidence.Duration, winner.Evidence);
                incoming.ReplayHash = game.Hash;
                incoming.Gametime = winner.Evidence.End;
                definitions.Resolve(incoming);
                if (replay == null)
                {
                    replay = incoming;
                    db.Replays.Add(replay);
                }
                else
                {
                    UpdateRecording(db, replay, incoming);
                }
                changed.Add(replay);
            }
            ArgumentNullException.ThrowIfNull(replay);
            replay.RandomSeed = game.Evidence.Seed;
            if (suppliedSeed) enriched.Add(replay.ReplayId);

            var uploaders = game.Inputs.SelectMany(x => x.Import.Replay.Players).Where(p => p.IsUploader)
                .Select(p => definitions.PlayerId(ToKey(p.Player.ToonId))).ToHashSet();
            foreach (var player in replay.Players)
                player.IsUploader |= uploaders.Contains(player.PlayerId);

            foreach (var hash in game.Inputs.Select(r => r.Evidence.Hash).Distinct())
            {
                // Already resolved aliases can recur even when merging is disabled.
                if (hash != game.Hash && !game.KnownAliases.Contains(hash))
                    db.ReplayHashAliases.Add(new() { Hash = hash, Replay = replay });
            }

            if (bestSidecar != null && (!sidecarIds.Contains(game.Id)
                || (game.Upgrade != null && bestSidecar.Evidence.Duration == replay.Duration)))
                sidecars.Add(new(replay, null, bestSidecar.Import.SpawnPlayback!, ReplaceExisting: true));
        }
        await db.SaveChangesAsync(token);
        if (sidecars.Count > 0) await SaveSpawnPlaybackSidecars(sidecars, db, token);
        return definitions;
    }

    private static ToonIdRec ToKey(ToonIdDto toon) => new(toon.Region, toon.Realm, toon.Id);

    private static void UpdateRecording(DsstatsContext db, Replay replay, Replay incoming)
    {
        incoming.ReplayId = replay.ReplayId;
        incoming.Imported = replay.Imported;
        incoming.Uploaded = replay.Uploaded;
        db.Entry(replay).CurrentValues.SetValues(incoming);
        foreach (var p in incoming.Players)
        {
            var stored = replay.Players.Single(x => x.PlayerId == p.PlayerId);
            p.ReplayId = replay.ReplayId;
            p.ReplayPlayerId = stored.ReplayPlayerId;
            p.IsUploader |= stored.IsUploader;
            p.CompatHash ??= stored.CompatHash;
            db.Entry(stored).CurrentValues.SetValues(p);
            stored.Upgrades = p.Upgrades;
            stored.Spawns = p.Spawns;
        }
    }
}

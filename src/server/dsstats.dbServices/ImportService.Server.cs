using dsstats.db;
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

    // MySQL rounds DATETIME(0) half up. Only infer a match at that precision
    // when the stored time is a whole second. Never round the recording key.
    private static bool MatchesStoredEnd(DateTime gametime, long endTicks)
    {
        if (gametime.Ticks % TimeSpan.TicksPerSecond != 0) return gametime.Ticks == endTicks;
        const long halfSecond = TimeSpan.TicksPerSecond / 2;
        return endTicks >= gametime.Ticks - halfSecond && endTicks < gametime.Ticks + halfSecond;
    }

    private static ReplayRecording? FindLegacyRecording(string hash, DateTime gametime, int duration,
        IEnumerable<ReplayRecording> recordings)
    {
        ReplayRecording? match = null;
        foreach (var row in recordings)
        {
            if (row.Selected) return null;
            if (row.Hash != hash || row.Duration != duration || !MatchesStoredEnd(gametime, row.EndTicks)) continue;
            if (match != null) return null;
            match = row;
        }
        return match;
    }

    private async Task<ReplayImportReport> ImportServerBatch(List<ReplayImportDto> imports, string source,
        CancellationToken token, List<string>? payloadHashes = null)
    {
        List<Recording> inputs = [];
        for (int i = 0; i < imports.Count; i++)
        {
            var dto = imports[i].Replay;
            if (!dto.IsValid()) continue;
            ReplayTiming.Validate(dto);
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
                    await ReplayIdentityLock.AcquireAsync(db, token);
                    var unchanged = inputs.Any(r => r.Import.Replay.BrawlModifiers is { Count: > 0 })
                        ? null : await TryUnchangedBatch(db, inputs, token);
                    if (unchanged != null)
                    {
                        await tx.CommitAsync(token);
                        logger.LogWarning("Replay {Source} unchanged (recordings {Count})", source, inputs.Count);
                        return unchanged;
                    }
                    var (games, conflicts) = await MatchBatch(db, inputs, source, token);
                    report = new([], conflicts);
                    foreach (var game in games)
                        foreach (var recording in game.Inputs)
                            report.CanonicalHashes[recording.Evidence.Hash] = game.Hash;
                    var definitions = await PersistGames(db, games, changed, enriched, source, token);
                    await tx.CommitAsync(token);
                    definitions.Publish();
                    var newGames = games.Count(g => g.Id == 0);
                    logger.LogWarning("Replay {Source} processed (recordings {Count}, new games {NewGames}, upgrades {Upgrades}, conflicts {Conflicts})",
                        source, inputs.Count, newGames, changed.Count - newGames, conflicts);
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
                if (changed.Count > 0)
                    await ratingService.ProcessPendingRatings(changed.Select(r => r.ReplayId).ToArray(), token);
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
            || error.Message.Contains("Deadlock", StringComparison.OrdinalIgnoreCase)
            || error.Message.Contains("Lock wait timeout", StringComparison.OrdinalIgnoreCase)
            || error.Message.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase)
            || error.Message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase)
            || error.Message.Contains("database is locked", StringComparison.OrdinalIgnoreCase));

    private async Task<BatchDefinitions> PersistGames(DsstatsContext db, List<Game> games, List<Replay> changed,
        List<int> enriched, string source, CancellationToken token)
    {
        var ids = games.Where(g => g.Id != 0).Select(g => g.Id).ToArray();
        Dictionary<int, Replay> existing = ids.Length == 0 ? [] : await db.Replays.Include(r => r.Players)
            .Where(r => ids.Contains(r.ReplayId)).ToDictionaryAsync(r => r.ReplayId, token);
        await LoadTrackedBrawls(db, existing.Values, token);
        HashSet<int> sidecarIds = ids.Length == 0 || !games.Any(g => g.Inputs.Any(x => x.Import.SpawnPlayback != null))
            ? [] : await db.ReplaySpawnPlaybacks.Where(s => ids.Contains(s.ReplayId))
            .Select(s => s.ReplayId).ToHashSetAsync(token);
        // A second API may have created these players after this instance initialized.
        var existingPlayers = ids.Length == 0 ? [] : await db.ReplayPlayers.AsNoTracking().Where(p => ids.Contains(p.ReplayId))
            .Select(p => new { p.PlayerId, p.Player!.ToonId }).ToListAsync(token);
        var playerIdsByToon = existingPlayers.DistinctBy(p => p.PlayerId)
            .ToDictionary(p => new ToonIdRec(p.ToonId.Region, p.ToonId.Realm, p.ToonId.Id), p => p.PlayerId);
        var upgraded = games.Where(g => g.Upgrade != null && g.Id != 0).Select(g => g.Id).ToArray();
        if (upgraded.Length > 0)
        {
            // Keep the replay and player IDs, including all external references.
            // Only derived results and the old recording's child rows are stale.
            await db.ReplayBuildDetails.Where(b => upgraded.Contains(b.ReplayId)).ExecuteDeleteAsync(token);
            var playerIds = existing.Values.Where(r => upgraded.Contains(r.ReplayId))
                .SelectMany(r => r.Players).Select(p => p.ReplayPlayerId).ToArray();
            // MySQL's published staging tables lack the original cascade constraints.
            await db.ReplayPlayerRatings.Where(r => playerIds.Contains(r.ReplayPlayerId)).ExecuteDeleteAsync(token);
            await db.ReplayRatings.Where(r => upgraded.Contains(r.ReplayId)).ExecuteDeleteAsync(token);
            await db.PlayerUpgrades.Where(u => playerIds.Contains(EF.Property<int>(u, "ReplayPlayerId")))
                .ExecuteDeleteAsync(token);
            await db.Spawns.Where(s => playerIds.Contains(s.ReplayPlayerId)).ExecuteDeleteAsync(token);
        }

        var history = await db.ReplayRecordings.Where(r => ids.Contains(r.ReplayId)).ToListAsync(token);
        var historyByReplay = history.ToLookup(r => r.ReplayId);
        var byRecording = history.ToDictionary(r => (r.Hash, r.EndTicks));
        var pending = await db.ReplayRatingQueue.Where(q => ids.Contains(q.ReplayId)).ToDictionaryAsync(q => q.ReplayId, token);
        List<(Replay Replay, Game Game)> accepted = [];
        var definitions = await PrepareDefinitions(db, games, token);
        List<SpawnPlaybackSidecarSave> sidecars = [];
        HashSet<Recording> playbackSources = [];
        HashSet<int> replacedLengths = [];
        HashSet<int> replacedStarts = [];
        foreach (var game in games)
        {
            var bestSidecar = game.Inputs.Where(x => x.Import.SpawnPlayback is { UnitCount: > 0 }
                    && SpawnPlaybackEligibility.IsEligible(x.Evidence.Roster.Length, x.Evidence.Duration))
                .OrderByDescending(x => x.Evidence.Duration).FirstOrDefault();
            existing.TryGetValue(game.Id, out var replay);
            bool suppliedSeed = replay != null && !replay.RandomSeed.HasValue && game.Evidence.Seed.HasValue;
            if (replay?.GameStartTime != null && game.Evidence.Source > replay.GameStartTimeSource)
                replacedStarts.Add(game.Id);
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
                    // Length belongs to the selected recording, even when two headers agree.
                    if (replay.RecordingDurationMs.HasValue &&
                        (!byRecording.TryGetValue((winner.Evidence.Hash, winner.Evidence.End.Ticks), out var prior)
                         || !prior.Selected || (incoming.RecordingDurationMs.HasValue
                            && incoming.RecordingDurationMs != replay.RecordingDurationMs)))
                        replacedLengths.Add(game.Id);
                    UpdateRecording(db, replay, incoming);
                }
                changed.Add(replay);
            }
            ArgumentNullException.ThrowIfNull(replay);
            if (replay.GameMode == GameMode.BrawlCommanders)
            {
                foreach (var input in game.Inputs)
                {
                    if (game.Id == 0 && input == game.Upgrade) continue;
                    MergeServerBrawl(replay, input.Import.Replay, key =>
                        playerIdsByToon.TryGetValue(key, out int id) ? id : definitions.PlayerId(key));
                }
            }
            accepted.Add((replay, game));
            replay.RandomSeed = game.Evidence.Seed;
            replay.GameStartTime = game.Evidence.GameStartTime;
            replay.GameStartTimeSource = game.Evidence.Source;
            replay.GameStartHash = game.Evidence.StartHash;
            if (suppliedSeed) enriched.Add(replay.ReplayId);

            var uploaders = game.Inputs.SelectMany(x => x.Import.Replay.Players).Where(p => p.IsUploader)
                .Select(p => playerIdsByToon.TryGetValue(ToKey(p.Player.ToonId), out int id)
                    ? id : definitions.PlayerId(ToKey(p.Player.ToonId))).ToHashSet();
            foreach (var player in replay.Players)
                player.IsUploader |= uploaders.Contains(player.PlayerId);

            foreach (var hash in game.Inputs.Select(r => r.Evidence.Hash).Distinct())
            {
                // Already resolved aliases can recur even when merging is disabled.
                if (hash != game.Hash && !game.KnownAliases.Contains(hash))
                    db.ReplayHashAliases.Add(new() { Hash = hash, Replay = replay });
            }

            // Keep the only available playback until a matching replacement arrives.
            var priorPlayback = historyByReplay[game.Id].FirstOrDefault(r => r.PlaybackSource);
            if (bestSidecar != null && bestSidecar.Evidence.Duration == replay.Duration
                && (!sidecarIds.Contains(game.Id) || game.Upgrade != null || priorPlayback?.Duration != replay.Duration))
            {
                if (priorPlayback != null) priorPlayback.PlaybackSource = false;
                playbackSources.Add(bestSidecar);
                sidecars.Add(new(replay, null, bestSidecar.Import.SpawnPlayback!, ReplaceExisting: true));
            }
        }
        if (upgraded.Length > 0)
            await RefreshCombinedReplays(db, upgraded, existing, token);
        await db.SaveChangesAsync(token);
        foreach (var (replay, game) in accepted)
        {
            var recordings = historyByReplay[replay.ReplayId].ToList();
            if (game.Upgrade != null)
                foreach (var previous in recordings) previous.Selected = false;
            foreach (var input in game.Inputs)
            {
                var e = input.Evidence;
                if (!byRecording.TryGetValue((e.Hash, e.End.Ticks), out var row))
                {
                    row = new() { Hash = e.Hash, EndTicks = e.End.Ticks, ReplayId = replay.ReplayId, Duration = e.Duration };
                    db.ReplayRecordings.Add(row);
                    byRecording.Add((row.Hash, row.EndTicks), row);
                    recordings.Add(row);
                }
                if (input == game.Upgrade) row.Duration = e.Duration;
                row.PlaybackSource |= playbackSources.Contains(input);
                row.Selected |= input == game.Upgrade;
                row.RecordingDurationMs ??= e.RecordingDurationMs;
                if (row.Selected) replay.RecordingDurationMs ??= row.RecordingDurationMs;
            }
            if (game.Upgrade == null)
            {
                if (FindLegacyRecording(replay.ReplayHash, replay.Gametime, replay.Duration, recordings) is { } match)
                {
                    match.Selected = true;
                    replay.RecordingDurationMs ??= match.RecordingDurationMs;
                }
                continue;
            }
            logger.LogInformation("Selected {Hash} for replay {ReplayId}, duration {Seconds}s, start from {Origin}",
                game.Upgrade.Evidence.Hash, replay.ReplayId, replay.Duration, replay.GameStartHash);
            pending.TryGetValue(replay.ReplayId, out var work);
            if (replay.Gametime > DateTime.UtcNow.AddHours(-3))
            {
                if (work == null) db.ReplayRatingQueue.Add(work = new() { ReplayId = replay.ReplayId });
                work.Revision = Guid.NewGuid();
                work.QueuedAt = DateTime.UtcNow;
            }
            else if (work != null) db.ReplayRatingQueue.Remove(work);
        }
        await ReplayMetadataService.SupersedeReplacedEvidence(db, replacedLengths, replacedStarts, token);
        if (!source.StartsWith("inhouse/", StringComparison.OrdinalIgnoreCase))
            await ReplayShareStore.PublishAsync(db, accepted.Select(x => (x.Replay.ReplayId, x.Game.Evidence.Digest)), token);
        await db.SaveChangesAsync(token);
        if (sidecars.Count > 0) await SaveSpawnPlaybackSidecars(sidecars, db, token);
        return definitions;
    }

    private static ToonIdRec ToKey(ToonIdDto toon) => new(toon.Region, toon.Realm, toon.Id);

    private static async Task RefreshCombinedReplays(DsstatsContext db, int[] upgraded,
        Dictionary<int, Replay> existing, CancellationToken token)
    {
        var rows = await db.CombinedReplays.Where(c => c.ReplayId.HasValue && upgraded.Contains(c.ReplayId.Value))
            .ToDictionaryAsync(c => c.ReplayId!.Value, token);
        DateTime? watermark = null;
        foreach (var id in upgraded)
        {
            var replay = existing[id];
            // Keep the eligibility rules of BatchImportCombinedReplays.
            if (replay.PlayerCount <= 1 || replay.Duration <= 300 || replay.WinnerTeam <= 0)
            {
                if (rows.TryGetValue(id, out var stale)) db.CombinedReplays.Remove(stale);
                continue;
            }
            if (!rows.TryGetValue(id, out var row))
            {
                // The procedure starts its next scan at MAX(Imported). An individual repair
                // must not move that cursor past other uploads still awaiting the scan.
                watermark ??= await db.CombinedReplays.Where(c => c.ReplayId != null)
                    .OrderByDescending(c => c.Imported).Select(c => (DateTime?)c.Imported).FirstOrDefaultAsync(token)
                    ?? new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                row = new() { ReplayId = id, Imported = replay.Imported < watermark.Value ? replay.Imported : watermark.Value };
                db.CombinedReplays.Add(row);
            }
            row.Gametime = replay.Gametime;
            row.GameMode = replay.GameMode;
            row.Duration = replay.Duration;
            row.TE = replay.TE;
            row.PlayerCount = replay.PlayerCount;
            row.WinnerTeam = replay.WinnerTeam;
        }
    }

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

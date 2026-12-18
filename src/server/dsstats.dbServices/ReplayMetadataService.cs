using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Text.Json;

namespace dsstats.dbServices;

public sealed partial class ReplayMetadataService(IDbContextFactory<DsstatsContext> factory, ReplayMatchingOptions options)
{
    private sealed record Values(long? Seed, int? Length, DateTime? Start, GameStartTimeSource Source,
        string? Origin, int? EvidenceLength)
    {
        public static Values Capture(Replay replay, ReplayRecording? recording) =>
            new(replay.RandomSeed, replay.RecordingDurationMs, replay.GameStartTime is { } time ? ReplayEvidence.Utc(time) : null,
                replay.GameStartTimeSource, replay.GameStartHash, recording?.RecordingDurationMs);

        public void Restore(Replay replay, ReplayRecording? recording)
        {
            replay.RandomSeed = Seed;
            replay.RecordingDurationMs = Length;
            replay.GameStartTime = Start;
            replay.GameStartTimeSource = Source;
            replay.GameStartHash = Origin;
            if (recording != null) recording.RecordingDurationMs = EvidenceLength;
        }
    }

    public async Task<List<ReplayMetadataResult>> ApplyAsync(Guid runId, List<ReplayMetadataUpdate> items, CancellationToken token)
    {
        if (!options.MetadataSync || runId == Guid.Empty || items.Count is < 1 or > 50)
            throw new InvalidOperationException("Metadata synchronization is disabled or the batch is invalid.");
        await using var db = await factory.CreateDbContextAsync(token);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        await ReplayIdentityLock.AcquireAsync(db, token);
        List<ReplayMetadataResult> results = [];
        List<(int, string?)> claims = [];
        foreach (var item in items)
        {
            var status = await ApplyOne(item);
            results.Add(new(item.Hash, status));
        }
        await ReplayShareStore.PublishAsync(db, claims, token);
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return results;

        async Task<string> ApplyOne(ReplayMetadataUpdate item)
        {
            if (string.IsNullOrEmpty(item.Hash) || item.Hash.Length > 64 || item.Gametime.Kind != DateTimeKind.Utc)
                return "skipped";
            var replay = await db.ByReplayHash(item.Hash).Include(r => r.Players).ThenInclude(p => p.Player)
                .SingleOrDefaultAsync(token);
            if (replay == null) return "skipped";
            var recording = await db.ReplayRecordings.FindAsync([item.Hash, item.Gametime.Ticks], token);
            // Old databases lack recording rows. Only the original canonical recording
            // can be independently checked, to the precision of the old Gametime column.
            if (recording == null)
            {
                if (item.Hash != replay.ReplayHash || Math.Abs((replay.Gametime - item.Gametime).TotalSeconds) >= 1
                    || await db.ReplayRecordings.AnyAsync(r => r.ReplayId == replay.ReplayId && r.Selected, token))
                    return "skipped";
                var original = replay.ToDto();
                original.Gametime = item.Gametime;
                if (original.ComputeHash() != item.Hash) return "skipped";
            }
            else if (recording.ReplayId != replay.ReplayId || recording.Hash != item.Hash) return "skipped";

            var before = Values.Capture(replay, recording);
            var start = ReplayTiming.HeaderStart(item.Gametime, recording?.Duration ?? replay.Duration, item.RecordingDurationMs);
            var known = recording?.RecordingDurationMs ?? (recording?.Selected != false ? replay.RecordingDurationMs : null);
            if (item.RandomSeed is < 0 or > uint.MaxValue ||
                (item.RandomSeed.HasValue && replay.RandomSeed.HasValue && item.RandomSeed != replay.RandomSeed) ||
                (item.RecordingDurationMs.HasValue && (start == null || (known.HasValue && known != item.RecordingDurationMs))) ||
                (start.HasValue && replay.GameStartTimeSource == GameStartTimeSource.ReplayHeader
                    && replay.GameStartTime.HasValue && Math.Abs((start.Value - replay.GameStartTime.Value).TotalSeconds)
                        > (options.Timing ?? new()).HeaderSeconds))
            {
                Audit("conflict", JsonSerializer.Serialize(item));
                return "conflict";
            }
            // Metadata alone cannot establish that an existing public key is ambiguous.
            if (replay.RandomSeed == null && item.RandomSeed != null)
            {
                var proposed = replay.ToDto();
                proposed.RandomSeed = item.RandomSeed;
                if (MatchHashV1.Compute(proposed) is { } digest &&
                    (claims.Any(c => c.Item2 == digest && c.Item1 != replay.ReplayId)
                    || await db.ReplayShares.AnyAsync(s => s.Version == 1 && s.Digest == digest
                        && s.ReplayId != replay.ReplayId, token)))
                {
                    Audit("conflict", JsonSerializer.Serialize(item));
                    return "conflict";
                }
            }
            replay.RandomSeed ??= item.RandomSeed;
            if (recording != null) recording.RecordingDurationMs ??= item.RecordingDurationMs;
            if (recording?.Selected != false) replay.RecordingDurationMs ??= item.RecordingDurationMs;
            if (start.HasValue && replay.GameStartTimeSource < GameStartTimeSource.ReplayHeader)
            {
                replay.GameStartTime = start;
                replay.GameStartTimeSource = GameStartTimeSource.ReplayHeader;
                replay.GameStartHash = item.Hash;
            }
            var after = Values.Capture(replay, recording);
            if (item.RandomSeed.HasValue)
                claims.Add((replay.ReplayId, MatchHashV1.Compute(replay.ToDto())));
            if (before == after) return "unchanged";
            Audit("synced", JsonSerializer.Serialize(after));
            return "synced";

            void Audit(string status, string afterJson) => db.ReplayMetadataAudits.Add(new()
            {
                RunId = runId, ReplayId = replay.ReplayId, Hash = item.Hash, EndTicks = item.Gametime.Ticks,
                CreatedAt = DateTime.UtcNow, Status = status, Before = JsonSerializer.Serialize(before), After = afterJson
            });
        }
    }

    // Imports only fill missing seeds and per-recording lengths. The selected length
    // and best start can be replaced, but only invalidate audits that supplied them.
    internal static async Task SupersedeReplacedEvidence(DsstatsContext db, HashSet<int> lengths,
        HashSet<int> starts, CancellationToken token)
    {
        if (lengths.Count == 0 && starts.Count == 0) return;
        var ids = lengths.Union(starts).ToArray();
        var audits = await db.ReplayMetadataAudits.Where(a => ids.Contains(a.ReplayId)
            && !a.Superseded && a.Status == "synced").ToListAsync(token);
        foreach (var audit in audits)
        {
            var before = JsonSerializer.Deserialize<Values>(audit.Before)!;
            var after = JsonSerializer.Deserialize<Values>(audit.After)!;
            if ((lengths.Contains(audit.ReplayId) && before.Length != after.Length)
                || (starts.Contains(audit.ReplayId) && before.Source != after.Source))
                audit.Superseded = true;
        }
    }

    public async Task<int> RestoreAsync(Guid runId, int afterId, CancellationToken token)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        await ReplayIdentityLock.AcquireAsync(db, token);
        var ids = await db.ReplayMetadataAudits.Where(a => a.RunId == runId && a.ReplayId > afterId
            && !a.Superseded && a.Status == "synced").Select(a => a.ReplayId).Distinct().Order().Take(50).ToListAsync(token);
        var rows = await db.ReplayMetadataAudits.Where(a => a.RunId == runId && ids.Contains(a.ReplayId)
            && !a.Superseded && a.Status == "synced").OrderByDescending(a => a.ReplayMetadataAuditId).ToListAsync(token);
        foreach (var row in rows)
        {
            var replay = await db.Replays.FindAsync([row.ReplayId], token);
            var evidence = await db.ReplayRecordings.FindAsync([row.Hash, row.EndTicks], token);
            if (replay == null || Values.Capture(replay, evidence) != JsonSerializer.Deserialize<Values>(row.After)) continue;
            JsonSerializer.Deserialize<Values>(row.Before)!.Restore(replay, evidence);
            row.Superseded = true;
        }
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return ids.LastOrDefault();
    }
}

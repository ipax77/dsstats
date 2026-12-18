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

        // Materialize the hash matches first. MySQL can scan and lock all of Replays
        // for each recording when the UNION ALL is nested inside an IN subquery.
        static bool ValidKey(ReplayMetadataUpdate item) =>
            item.Hash is { Length: > 0 and <= 64 } && item.Gametime.Kind == DateTimeKind.Utc;
        var hashes = items.Where(ValidKey).Select(i => i.Hash).Distinct().ToArray();
        var matches = await db.Replays.Where(r => hashes.Contains(r.ReplayHash))
            .Select(r => new { Hash = r.ReplayHash, r.ReplayId })
            .Concat(db.ReplayHashAliases.Where(a => hashes.Contains(a.Hash)).Select(a => new { a.Hash, a.ReplayId }))
            .ToListAsync(token);
        var ids = matches.Select(m => m.ReplayId).Distinct().ToArray();
        var replays = await db.Replays.Where(r => ids.Contains(r.ReplayId))
            .Include(r => r.Players).ThenInclude(p => p.Player).ToDictionaryAsync(r => r.ReplayId, token);
        var byHash = matches.Distinct().ToDictionary(m => m.Hash, m => replays[m.ReplayId]);
        var recordings = await db.ReplayRecordings.Where(r => hashes.Contains(r.Hash))
            .ToDictionaryAsync(r => (r.Hash, r.EndTicks), token);
        var selected = await db.ReplayRecordings.Where(r => ids.Contains(r.ReplayId) && r.Selected)
            .Select(r => r.ReplayId).ToHashSetAsync(token);

        // Compute proposed keys before applying any changes. Aliases in the same
        // batch still share one tracked replay and are validated in request order.
        var candidates = items.Select(item =>
        {
            var replay = ValidKey(item) ? byHash.GetValueOrDefault(item.Hash) : null;
            string? digest = null;
            if (replay != null && item.RandomSeed.HasValue)
            {
                var proposed = replay.ToDto();
                proposed.RandomSeed = item.RandomSeed;
                digest = MatchHashV1.Compute(proposed);
            }
            return (item, replay, digest);
        }).ToList();
        var digests = candidates.Select(c => c.digest).OfType<string>().Distinct().ToArray();
        var owners = await db.ReplayShares.Where(s => s.Version == 1 && digests.Contains(s.Digest))
            .ToDictionaryAsync(s => s.Digest, s => s.ReplayId, token);

        List<ReplayMetadataResult> results = [];
        List<(int, string?)> claims = [];
        foreach (var (item, replay, digest) in candidates)
        {
            var status = replay == null ? "skipped" : ApplyOne(item, replay, digest);
            results.Add(new(item.Hash, status));
        }
        await ReplayShareStore.PublishAsync(db, claims, token);
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return results;

        string ApplyOne(ReplayMetadataUpdate item, Replay replay, string? digest)
        {
            var recording = recordings.GetValueOrDefault((item.Hash, item.Gametime.Ticks));
            // Old databases lack recording rows. Only the original canonical recording
            // can be independently checked, to the precision of the old Gametime column.
            if (recording == null)
            {
                if (item.Hash != replay.ReplayHash || Math.Abs((replay.Gametime - item.Gametime).TotalSeconds) >= 1
                    || selected.Contains(replay.ReplayId))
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
            if (replay.RandomSeed == null && digest != null &&
                (claims.Any(c => c.Item2 == digest && c.Item1 != replay.ReplayId)
                 || owners.TryGetValue(digest, out var owner) && owner != replay.ReplayId))
            {
                Audit("conflict", JsonSerializer.Serialize(item));
                return "conflict";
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
            if (digest != null) claims.Add((replay.ReplayId, digest));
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

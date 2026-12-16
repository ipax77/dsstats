using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Text.Json;

namespace dsstats.dbServices;

public sealed partial class ReplayMetadataService
{
    // One restartable page. An existing Arcade link is only a hint: the seed,
    // region, mode and complete roster must identify one game independently.
    public async Task<(int LastId, int Changed)> ArcadePageAsync(Guid runId, int afterId, CancellationToken token)
    {
        if (!options.MetadataSync || runId == Guid.Empty) throw new InvalidOperationException();
        await using var db = await factory.CreateDbContextAsync(token);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        await ReplayIdentityLock.AcquireAsync(db, token);
        var links = await db.ReplayArcadeMatches.Where(l => l.ReplayId > afterId)
            .OrderBy(l => l.ReplayId).Take(50).ToDictionaryAsync(l => l.ReplayId, l => l.ArcadeReplayId, token);
        var ids = links.Keys.ToArray();
        var rows = await db.Replays.Include(r => r.Players).Where(r => ids.Contains(r.ReplayId)
            && !r.TE && r.RandomSeed != null && r.GameStartTimeSource < GameStartTimeSource.ArcadeSummary).ToListAsync(token);
        int changed = 0;
        foreach (var replay in rows)
        {
            if (replay.RandomSeed is < 0 or > uint.MaxValue || replay.Players.Count != 6
                || replay.Players.DistinctBy(p => p.PlayerId).Count() != 6) continue;
            var sameSeed = await db.ArcadeReplaySummaries.Where(s => s.RandomSeed == replay.RandomSeed)
                .Select(s => s.ArcadeReplayId).Take(2).ToListAsync(token);
            if (sameSeed.Count != 1 || sameSeed[0] != links[replay.ReplayId]) continue;
            if (await db.Replays.AnyAsync(r => r.RegionId == replay.RegionId && r.RandomSeed == replay.RandomSeed
                && r.ReplayId != replay.ReplayId, token)) continue;
            var arcade = await db.ArcadeReplays.Include(r => r.Summary).Include(r => r.Players)
                .SingleAsync(r => r.ArcadeReplayId == sameSeed[0], token);
            if (arcade.RegionId != replay.RegionId || arcade.GameMode != replay.GameMode
                || arcade.Summary is not { EndedAt: { } end, DurationSeconds: > 0 and <= 43200 } summary
                || !arcade.Players.Select(p => p.PlayerId).Order().SequenceEqual(replay.Players.Select(p => p.PlayerId).Order()))
                continue;
            var start = ReplayTiming.ArcadeStart(end, summary.DurationSeconds.Value);
            if (start == null || start < arcade.CreatedAt || start > replay.Gametime
                || replay.Gametime - start > ReplayDuplicateMatcher.Window) continue;
            var before = Values.Capture(replay, null);
            replay.GameStartTime = start;
            replay.GameStartTimeSource = GameStartTimeSource.ArcadeSummary;
            replay.GameStartHash = Convert.ToHexStringLower(summary.Hash);
            db.ReplayMetadataAudits.Add(new()
            {
                RunId = runId, ReplayId = replay.ReplayId, Hash = replay.GameStartHash, EndTicks = end.Ticks,
                CreatedAt = DateTime.UtcNow, Status = "synced", Before = JsonSerializer.Serialize(before),
                After = JsonSerializer.Serialize(Values.Capture(replay, null))
            });
            changed++;
        }
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return (ids.LastOrDefault(), changed);
    }

    public async Task<(int LastId, int Eligible, int Collisions, int Changes)> SharePageAsync(
        int afterId, bool write, CancellationToken token)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        await using var tx = write ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token) : null;
        if (write) await ReplayIdentityLock.AcquireAsync(db, token);
        var page = await ReplayDuplicateAudit.Project(db.Replays.Where(r => r.ReplayId > afterId && r.RandomSeed != null)
            .OrderBy(r => r.ReplayId).Take(100)).ToListAsync(token);
        if (page.Count == 0) return default;
        var keys = page.Select(r => r.Evidence.Digest).OfType<string>().ToHashSet();
        // Inspect all repeat seeds before exposing the first ID, even across page boundaries.
        var seeds = page.Select(r => r.Evidence.Seed!.Value).Distinct().ToArray();
        var regions = page.Select(r => r.Evidence.Region).Distinct().ToArray();
        var rows = await ReplayDuplicateAudit.Project(db.Replays.Where(r => regions.Contains(r.RegionId)
            && r.RandomSeed.HasValue && seeds.Contains(r.RandomSeed.Value))).ToListAsync(token);
        var claims = rows.Select(r => (r.Id, r.Evidence.Digest)).Where(c => c.Digest != null && keys.Contains(c.Digest)).ToList();
        var collisions = claims.GroupBy(c => c.Digest).Count(g => g.Count() > 1 && g.Min(c => c.Id) > afterId);
        int changes = 0;
        if (write)
        {
            await ReplayShareStore.PublishAsync(db, claims.OrderBy(c => c.Id), token);
            changes = await db.SaveChangesAsync(token);
            await tx!.CommitAsync(token);
        }
        return (page.Max(r => r.Id), page.Count(r => r.Evidence.Digest != null), collisions, changes);
    }
}

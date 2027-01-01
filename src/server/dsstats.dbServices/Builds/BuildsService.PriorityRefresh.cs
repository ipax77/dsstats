using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Text.Json;

namespace dsstats.dbServices.Builds;

public partial class BuildsService
{
    private static DateTime MonthStart(DateTime utc) =>
        new(utc.Year, utc.Month, 1, 0, 0, 0, DateTimeKind.Utc);

    // RatingService.SwapStagingTables stamps all count rows and swaps them in
    // the same RENAME as both rating tables. Use this only to detect a swap
    // during a run. It must not invalidate unchanged months between runs.
    private static Task<DateTime?> RatingsPublishedUtc(DsstatsContext db, CancellationToken token) =>
        db.PlayerReplayCounts.OrderBy(p => p.PlayerId).Select(p => (DateTime?)p.PublishedAtUtc)
            .FirstOrDefaultAsync(token);

    // Keep only the ordered source keys in memory. Nightly publication renumbers
    // ReplayRatingId even on months where the eligible replays have not changed.
    private static async Task<Dictionary<DateTime, List<long>>> ReadSources(DsstatsContext db,
        DateTime? start, DateTime end, CancellationToken token)
    {
        var ratings = db.ReplayRatings.AsNoTracking().Where(r =>
            r.LeaverType == LeaverType.None && r.Replay!.Gametime < end);
        if (start.HasValue) ratings = ratings.Where(r => r.Replay!.Gametime >= start.Value);
        var keys = ratings.OrderBy(r => r.ReplayId).ThenBy(r => r.RatingType)
            .Select(r => new { r.Replay!.Gametime, r.ReplayId, r.RatingType });
        Dictionary<DateTime, List<long>> sources = [];
        await foreach (var key in keys.AsAsyncEnumerable().WithCancellation(token))
        {
            var month = MonthStart(key.Gametime);
            if (!sources.TryGetValue(month, out var ids)) sources[month] = ids = [];
            ids.Add(((long)key.ReplayId << 32) | (uint)key.RatingType);
        }
        return sources;
    }

    public async Task<int> RefreshUpgradePriorities(CancellationToken token)
    {
        await using var db = await contextFactory.CreateDbContextAsync(token);
        var balance = await balances.GetAsync(db, token, refresh: true);
        if (balance.Rosters.Count == 0) return 0;
        var current = MonthStart(time.GetUtcNow().UtcDateTime);
        var publication = await RatingsPublishedUtc(db, token);
        var sources = await ReadSources(db, null, current, token);
        var months = await db.UpgradeImpactMonths.ToDictionaryAsync(m => m.Month, token);
        // Keep a checkpoint for a gap or a month that lost its last replay.
        var first = sources.Keys.Concat(months.Keys).DefaultIfEmpty(current).Min();
        List<(DateTime Month, string Hash)> pending = [];
        for (var month = current; month > first;)
        {
            month = month.AddMonths(-1);
            var hash = PilotBalance.Hash(sources.GetValueOrDefault(month) ?? []);
            if (months.TryGetValue(month, out var stored))
            {
                if (stored.Revision == balance.Revision && stored.SourceHash == hash) continue;
                stored.Revision = null;
            }
            pending.Add((month, hash));
        }
        await db.SaveChangesAsync(token);
        db.ChangeTracker.Clear();
        balance.InvalidateLiveResults();
        logger?.LogInformation("Upgrade Impact has {Pending} pending months and {Unchanged} unchanged months.",
            pending.Count, (current.Year - first.Year) * 12 + current.Month - first.Month - pending.Count);

        int completed = 0;
        foreach (var (month, hash) in pending)
        {
            token.ThrowIfCancellationRequested();
            var timer = Stopwatch.StartNew();
            var keys = sources.GetValueOrDefault(month) ?? [];
            var totals = await ScoreMonth(db, balance, keys, token);
            // A reimport or a rating publication can happen while scoring. Leave
            // this month pending if its input set changed during the calculation.
            var check = await ReadSources(db, month, month.AddMonths(1), token);
            if (!(check.GetValueOrDefault(month) ?? []).SequenceEqual(keys))
            {
                logger?.LogWarning("Upgrade Impact inputs changed for {Month}, leaving it pending.", month);
                continue;
            }
            if (await RatingsPublishedUtc(db, token) != publication ||
                (await balances.GetAsync(db, token, refresh: true)).Revision != balance.Revision)
            {
                logger?.LogWarning("Ratings or balance changed during the refresh. Leaving unfinished months pending.");
                break;
            }
            await PublishMonth(db, month, hash, balance.Revision, totals, token);
            completed++;
            logger?.LogInformation("Published Upgrade Impact for {Month} in {Elapsed} ms ({Done}/{Pending}).",
                month, timer.ElapsedMilliseconds, completed, pending.Count);
        }
        return completed;
    }

    private static async Task<Dictionary<(Commander Own, Commander Enemy, RatingType Rating), PriorityScores>>
        ScoreMonth(DsstatsContext db, Balance balance, List<long> keys, CancellationToken token)
    {
        Dictionary<(Commander, Commander, RatingType), PriorityScores> totals = [];
        // Bound each join by stable replay IDs. One replay can have both All and
        // mode-specific ratings and must appear in only one batch.
        foreach (var ids in keys.Select(k => (int)(k >> 32)).Distinct().Chunk(200))
        {
            var ratings = db.ReplayPlayerRatings.AsNoTracking().Where(r =>
                ids.Contains(r.ReplayPlayer!.ReplayId) && r.ReplayRating!.LeaverType == LeaverType.None &&
                r.RatingType == r.ReplayRating.RatingType && r.ReplayRating.ReplayId == r.ReplayPlayer.ReplayId);
            await foreach (var pair in Pairs(db, ratings, null, balance, token))
            {
                var key = (pair.Own.Commander, pair.Enemy.Commander, pair.Rating);
                if (!totals.TryGetValue(key, out var scores)) totals[key] = scores = new();
                pair.Score(balance, scores);
            }
        }
        return totals;
    }

    private async Task PublishMonth(DsstatsContext db, DateTime month, string hash, string revision,
        Dictionary<(Commander Own, Commander Enemy, RatingType Rating), PriorityScores> totals, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await db.UpgradeImpactMonthlyTotals.Where(t => t.Month == month).ExecuteDeleteAsync(token);
        var stamp = await db.UpgradeImpactMonths.SingleOrDefaultAsync(m => m.Month == month, token);
        if (stamp == null)
        {
            stamp = new() { Month = month };
            db.UpgradeImpactMonths.Add(stamp);
        }
        stamp.SourceHash = hash;
        stamp.Revision = revision;
        stamp.RefreshedUtc = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(token);
        db.ChangeTracker.Clear();
        // Keep the change tracker and individual insert commands small on busy months.
        foreach (var batch in totals.Chunk(20))
        {
            foreach (var (key, scores) in batch)
                db.UpgradeImpactMonthlyTotals.Add(new()
                {
                    Month = month, Interest = key.Own, Versus = key.Enemy, RatingType = key.Rating,
                    Scores = JsonSerializer.Serialize(scores)
                });
            await db.SaveChangesAsync(token);
            db.ChangeTracker.Clear();
        }
        await transaction.CommitAsync(token);
    }
}

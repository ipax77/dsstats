using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace dsstats.dbServices.Builds;

public partial class BuildsService
{
    // Game date, not import date, determines which period a late upload belongs to.
    // The rating count and id sum also catch removals and rating replacements.
    public async Task<int> RefreshUpgradePriorities(CancellationToken token)
    {
        await using var db = await contextFactory.CreateDbContextAsync(token);
        var balance = await GetBalance(db, token, refresh: true);
        if (balance.Rosters.Count == 0) return 0;
        var source = await db.ReplayRatings.AsNoTracking().Where(r => r.LeaverType == LeaverType.None)
            .GroupBy(r => r.Replay!.Gametime.Date)
            .Select(g => new { Day = g.Key, Count = g.LongCount(), Sum = g.Sum(r => (long)r.ReplayRatingId) })
            .OrderByDescending(g => g.Day).ToListAsync(token);
        var stored = await db.UpgradeImpactDays.ToListAsync(token);
        var byDay = stored.ToDictionary(d => d.Day);
        var dates = source.Select(s => s.Day).ToHashSet();
        db.UpgradeImpactDays.RemoveRange(stored.Where(d => !dates.Contains(d.Day)));
        foreach (var day in dates)
            if (!byDay.ContainsKey(day)) db.UpgradeImpactDays.Add(new() { Day = day });
        await db.SaveChangesAsync(token);
        db.ChangeTracker.Clear();

        int refreshed = 0;
        foreach (var stamp in source)
        {
            token.ThrowIfCancellationRequested();
            if (byDay.TryGetValue(stamp.Day, out var existing) && existing.Revision == balance.Revision &&
                existing.RatingCount == stamp.Count && existing.RatingIdSum == stamp.Sum) continue;

            var start = DateTime.SpecifyKind(stamp.Day, DateTimeKind.Utc);
            var end = start.AddDays(1);
            var ratings = db.ReplayPlayerRatings.AsNoTracking().Where(r =>
                r.ReplayRating!.LeaverType == LeaverType.None && r.RatingType == r.ReplayRating.RatingType &&
                r.ReplayRating.ReplayId == r.ReplayPlayer!.ReplayId &&
                r.ReplayPlayer.Replay!.Gametime >= start && r.ReplayPlayer.Replay.Gametime < end);
            Dictionary<(Commander Own, Commander Enemy, RatingType Rating), PriorityScores> totals = [];
            await foreach (var pair in Pairs(db, ratings, null, balance, token))
            {
                var key = (pair.Own.Commander, pair.Enemy.Commander, pair.Rating);
                if (!totals.TryGetValue(key, out var scores)) totals[key] = scores = new();
                pair.Score(balance, scores);
            }

            // Replace one day atomically. An interrupted backfill resumes at the
            // first unfinished day and cannot double-count already published results.
            var day = await db.UpgradeImpactDays.Include(d => d.Totals).SingleAsync(d => d.Day == start, token);
            var old = day.Totals.ToDictionary(t => (t.Interest, t.Versus, t.RatingType));
            foreach (var (key, scores) in totals)
            {
                if (!old.Remove(key, out var row))
                {
                    row = new() { Day = start, Interest = key.Own, Versus = key.Enemy, RatingType = key.Rating };
                    day.Totals.Add(row);
                }
                row.Scores = JsonSerializer.Serialize(scores);
            }
            db.UpgradeImpactTotals.RemoveRange(old.Values);
            day.Revision = balance.Revision;
            day.RatingCount = stamp.Count;
            day.RatingIdSum = stamp.Sum;
            day.RefreshedUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(token);
            db.ChangeTracker.Clear();
            refreshed++;
        }
        return refreshed;
    }
}

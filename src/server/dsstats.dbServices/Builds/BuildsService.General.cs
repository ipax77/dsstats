using dsstats.db;
using dsstats.shared;
using dsstats.shared.UpgradeImpact;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using System.Text.Json;

namespace dsstats.dbServices.Builds;

public partial class BuildsService
{
    private const int MaxMissingMonths = 12;
    private static readonly TimeSpan LiveLifetime = TimeSpan.FromMinutes(15);
    private sealed record Coverage(DateTime Start, List<DateTime> Missing, string Version);

    private async Task<Coverage> GetCoverage(DsstatsContext db, DateTime current, Balance balance,
        CancellationToken token)
    {
        var start = await memoryCache.GetOrCreateAsync(("impact-first", current, balance.LiveVersion), async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = LiveLifetime;
            // A correlated count lets MySQL walk the Gametime index. EXISTS
            // instead chose a full scan and sort of the entire ratings table.
            var first = await db.Replays.AsNoTracking().Where(r => r.Gametime < current &&
                    r.Ratings.Count(rr => rr.LeaverType == LeaverType.None) > 0)
                .OrderBy(r => r.Gametime).Select(r => (DateTime?)r.Gametime).FirstOrDefaultAsync(token);
            return first.HasValue ? MonthStart(first.Value) : current;
        });
        var ready = await db.UpgradeImpactMonths.AsNoTracking()
            .Where(m => m.Month >= start && m.Month < current && m.Revision == balance.Revision)
            .OrderBy(m => m.Month).Select(m => new { m.Month, m.RefreshedUtc, m.SourceHash }).ToListAsync(token);
        var published = ready.Select(m => m.Month).ToHashSet();
        List<DateTime> missing = [];
        for (var month = start; month < current && missing.Count <= MaxMissingMonths; month = month.AddMonths(1))
            if (!published.Contains(month)) missing.Add(month);
        return new(start, missing, PilotBalance.Hash(new { start, ready }));
    }

    private async Task<UpgradePriorityResult> General(DsstatsContext db, BuildsRequest request,
        TimePeriodInfo period, DateTime now, Balance balance, CancellationToken token)
    {
        // General deliberately ignores the composition, player and rating range filters.
        var builds = new BuildsRequest
        {
            Interest = request.Interest, Versus = request.Versus,
            TimePeriod = request.TimePeriod, RatingType = request.RatingType
        };
        var match = (builds.Interest, builds.Versus, builds.RatingType, builds.TimePeriod);
        var gate = balance.Reads.GetOrAdd(match, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(token);
        try
        {
            // A release can win the race with cancellation of a queued waiter.
            token.ThrowIfCancellationRequested();
            var current = MonthStart(now);
            var all = builds.TimePeriod == TimePeriod.AllTime;
            // A publication between the coverage and score queries must not cause
            // a month to be included twice or skipped. Retry against fresh coverage.
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var coverage = all ? await GetCoverage(db, current, balance, token) : null;
                if (coverage?.Missing.Count > MaxMissingMonths)
                    return new()
                    {
                        Status = await db.UpgradeImpactActivations.AnyAsync(token)
                            ? UpgradePriorityStatus.Refreshing : UpgradePriorityStatus.AwaitingActivation
                    };
                var key = ("general", match, balance.Revision, balance.LiveVersion, now.Date,
                    period.Start, period.End, coverage?.Version);
                if (memoryCache.TryGetValue(key, out UpgradePriorityResult? cached) && cached != null)
                    return cached;

                PriorityScores scores = new();
                if (coverage == null)
                    await ScoreRange(db, builds, period, scores, balance, token);
                else
                {
                    var stored = db.UpgradeImpactMonthlyTotals.AsNoTracking().Where(t =>
                            t.Interest == builds.Interest && t.Versus == builds.Versus &&
                            t.RatingType == builds.RatingType && t.Month >= coverage.Start && t.Month < current &&
                            t.Source.Revision == balance.Revision)
                        .OrderBy(t => t.Month).Select(t => t.Scores);
                    await foreach (var json in stored.AsAsyncEnumerable().WithCancellation(token))
                        scores.Merge(JsonSerializer.Deserialize<PriorityScores>(json)!);
                    if ((await GetCoverage(db, current, balance, token)).Version != coverage.Version)
                        continue;
                    foreach (var range in LiveRanges(coverage.Missing, current))
                        await ScoreRange(db, builds, range, scores, balance, token);
                }
                var result = scores.Result(time.GetUtcNow().UtcDateTime, balance.Rosters[builds.Interest],
                    balance.Rosters[builds.Versus]);
                return memoryCache.Set(key, result, LiveLifetime);
            }
            return new() { Status = UpgradePriorityStatus.Refreshing };
        }
        finally
        {
            gate.Release();
        }
    }

    // Missing months are sorted. Join adjacent intervals, including a newly closed
    // month before the nightly job publishes it. The final interval is open-ended.
    private static IEnumerable<TimePeriodInfo> LiveRanges(List<DateTime> missing, DateTime current)
    {
        DateTime? start = null;
        foreach (var month in missing.Append(current))
        {
            start ??= month;
            var end = month.AddMonths(1);
            if (month != current && (end == current || missing.Contains(end))) continue;
            yield return new(start.Value, end, "All Time", month != current);
            start = null;
        }
    }

    private static async Task ScoreRange(DsstatsContext db, BuildsRequest builds, TimePeriodInfo range,
        PriorityScores scores, Balance balance, CancellationToken token)
    {
        var ratings = MatchingRatings(builds, range, db);
        await foreach (var pair in Pairs(db, ratings, null, balance, token))
            pair.Score(balance, scores);
    }
}

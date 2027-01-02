using dsstats.db;
using dsstats.shared;
using dsstats.shared.UpgradeImpact;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel;
using System.Text.Json;

namespace dsstats.dbServices.Builds;

public partial class BuildsService
{
    private const int MaxMissingMonths = 12;
    private sealed record Coverage(DateTime Start, List<DateTime> Missing, string Version);

    // Own the freshly scored result exclusively. HybridCache can reuse this local
    // object without a JSON round trip. Only immutable leaves may escape by reference.
    [ImmutableObject(true)]
    private sealed class GeneralSnapshot(UpgradePriorityResult result)
    {
        public UpgradePriorityResult CreateResponse() => result with
        {
            Own = [.. result.Own],
            Enemy = [.. result.Enemy],
            Warnings = [.. result.Warnings],
            Rankings = Array.ConvertAll(result.Rankings, static ranking => ranking with
            {
                Contributions = [.. ranking.Contributions],
                Changes = CopyChanges(ranking.Changes),
                Levels = Array.ConvertAll(ranking.Levels, static level => level with
                {
                    Contributions = [.. level.Contributions],
                    Changes = CopyChanges(level.Changes)
                })
            })
        };

        private static UpgradeVolleyChange[] CopyChanges(UpgradeVolleyChange[] changes) =>
            Array.ConvertAll(changes, static change => change with
            {
                Conditions = Array.ConvertAll(change.Conditions, static condition =>
                    condition.AttackerResearch.Length == 0 && condition.TargetResearch.Length == 0
                        ? condition
                        : condition with
                        {
                            AttackerResearch = [.. condition.AttackerResearch],
                            TargetResearch = [.. condition.TargetResearch]
                        })
            });
    }

    private async Task<Coverage> GetCoverage(DsstatsContext db, DateTime current, Balance balance,
        CancellationToken token)
    {
        var key = $"impact:first:{current.Ticks}:{balance.Revision}:{balance.LiveVersion}";
        var start = await cache.GetOrCreateAsync(key, async ct =>
        {
            await using var context = await contextFactory.CreateDbContextAsync(ct);
            // A correlated count lets MySQL walk the Gametime index. EXISTS
            // instead chose a full scan and sort of the entire ratings table.
            var first = await context.Replays.AsNoTracking().Where(r => r.Gametime < current &&
                    r.Ratings.Count(rr => rr.LeaverType == LeaverType.None) > 0)
                .OrderBy(r => r.Gametime).Select(r => (DateTime?)r.Gametime).FirstOrDefaultAsync(ct);
            return first.HasValue ? MonthStart(first.Value) : current;
        }, CachePolicies.Live, cancellationToken: token);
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
                var version = balance.LiveVersion;
                var coverage = all ? await GetCoverage(db, current, balance, token) : null;
                if (coverage?.Missing.Count > MaxMissingMonths)
                    return new()
                    {
                        Status = await db.UpgradeImpactActivations.AnyAsync(token)
                            ? UpgradePriorityStatus.Refreshing : UpgradePriorityStatus.AwaitingActivation
                    };
                var key = $"impact:general:{builds.Interest}:{builds.Versus}:{builds.RatingType}:{builds.TimePeriod}"
                    + $":{balance.Revision}:{version}:{now.Date.Ticks}:{period.Start.Ticks}:{period.End.Ticks}:{coverage?.Version}";
                var cached = await cache.GetOrCreateAsync<GeneralSnapshot?>(key,
                    static _ => default, CachePolicies.LocalLookupOnly, cancellationToken: token);
                if (version != balance.LiveVersion) continue;
                if (cached != null) return cached.CreateResponse();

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
                var snapshot = new GeneralSnapshot(scores.Result(time.GetUtcNow().UtcDateTime,
                    balance.Rosters[builds.Interest], balance.Rosters[builds.Versus]));
                if (version != balance.LiveVersion) continue;
                await cache.SetAsync(key, snapshot, CachePolicies.LocalLive, cancellationToken: token);
                return snapshot.CreateResponse();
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

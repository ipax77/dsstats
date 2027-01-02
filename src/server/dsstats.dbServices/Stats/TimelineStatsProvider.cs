using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using System.Collections.Immutable;
using System.ComponentModel;

namespace dsstats.dbServices.Stats;

public sealed class TimelineStatsProvider(IDbContextFactory<DsstatsContext> contextFactory, HybridCache cache) : StatsProviderBase<TimelineResponse>
{
    public override StatsType StatsType => StatsType.Timeline;

    public override Task<TimelineResponse> GetStatsAsync(StatsRequest request, CancellationToken token = default)
        => GetTimeline(request.Snapshot(), null, token);

    public override Task<TimelineResponse> GetUserStatsAsync(StatsRequest request, ToonIdDto toonId, CancellationToken token = default)
        => GetTimeline(request.Snapshot(), toonId with { }, token);

    // Share immutable steps locally. Each caller still owns both mutable list layers.
    private sealed record Series(Commander Commander, ImmutableArray<TimelineStep> Steps);
    [ImmutableObject(true)]
    private sealed record Timeline(ImmutableArray<Series> Series);

    private async Task<TimelineResponse> GetTimeline(StatsRequest request, ToonIdDto? player, CancellationToken token)
    {
        var timeline = await cache.GetOrCreateAsync(request.GetMemKey(StatsType, player), async ct =>
        {
            var rows = player == null
                ? await GetTimelineDataAsync(request, ct)
                : await GetUserTimelineDataAsync(request, player, ct);
            return new Timeline(rows.GroupBy(e => e.Commander)
                .Select(g => new Series(g.Key, g.OrderBy(e => e.BucketStart).Select(e => new TimelineStep
                {
                    BucketStart = e.BucketStart,
                    Count = e.Count,
                    Wins = e.Wins,
                    AvgGain = e.AvgGain
                }).ToImmutableArray())).ToImmutableArray());
        }, CachePolicies.Stats, cancellationToken: token);

        return new TimelineResponse
        {
            TimelineEnts = timeline.Series.Select(s => new TimelineEnt
            {
                Commander = s.Commander, Steps = [.. s.Steps]
            }).ToList()
        };
    }

    private async Task<List<TimelineDbEnt>> GetUserTimelineDataAsync(StatsRequest request, ToonIdDto toonId, CancellationToken token)
    {
        await using var context = await contextFactory.CreateDbContextAsync(token);
        var f = StatsFilterResolver.Resolve(request);
        var playerId = await context.Players.Where(f => f.ToonId.Id == toonId.Id
            && f.ToonId.Region == toonId.Region
            && f.ToonId.Realm == toonId.Realm)
            .Select(s => s.PlayerId)
            .FirstOrDefaultAsync(token);

        var gameMode = ReplayRules.GetRatingGameMode(request.RatingType) ?? GameMode.Commanders;
        bool isTE = request.RatingType is RatingType.StandardTE or RatingType.CommandersTE;

        var query =
            from r in context.Replays
            from rp in r.Players
            from rr in r.Ratings
            join rpr in context.ReplayPlayerRatings
                on new { rp.ReplayPlayerId, rr.ReplayRatingId }
                equals new { rpr.ReplayPlayerId, rpr.ReplayRatingId }

            where
                r.Gametime >= f.FromDate &&
                (!f.HasToDate || r.Gametime < f.ToDate) &&
                r.GameMode == gameMode &&
                (request.RatingType == RatingType.Brawl || r.TE == isTE) &&
                r.PlayerCount == 6 &&
                rr.RatingType == request.RatingType &&
                (request.WithLeavers || rr.LeaverType == LeaverType.None) &&
                (f.RatingFrom == null || rpr.RatingBefore >= f.RatingFrom) &&
                (f.RatingTo == null || rpr.RatingBefore <= f.RatingTo) &&
                (f.DurationFrom == null || r.Duration >= f.DurationFrom) &&
                (f.DurationTo == null || r.Duration <= f.DurationTo) &&
                (f.Exp2WinFrom == null || rr.ExpectedWinProbability >= f.Exp2WinFrom) &&
                (f.Exp2WinTo == null || rr.ExpectedWinProbability <= f.Exp2WinTo) &&
                (f.TeamRatingTo == null || rr.AvgRating <= f.TeamRatingTo) &&
                (f.TeamRatingFrom == null || rr.AvgRating >= f.TeamRatingFrom) &&
                (int)rp.Race > 0 &&
                rp.PlayerId == playerId &&
                r.Duration >= 5 * 60

            let bucket =
                r.Duration >= 35 * 60
                    ? -1
                    : (int)Math.Floor(((double)r.Duration / 60.0 - 5.0) / 3.0)

            group new { rp, rpr, r } by new
            {
                Bucket = bucket
            }
            into g

            select new TimelineDbEnt(
                Commander.None,

                // Bucket label or start (depending on your DTO)
                g.Key.Bucket == -1
                    ? 35
                    : g.Key.Bucket * 3 + 5,

                g.Count(),

                g.Sum(x => x.rp.Result == PlayerResult.Win ? 1 : 0),

                Math.Round(g.Average(x => x.rpr.RatingDelta), 2)
            );

        return await query.ToListAsync(token);
    }

    private async Task<List<TimelineDbEnt>> GetTimelineDataAsync(StatsRequest request, CancellationToken token)
    {
        await using var context = await contextFactory.CreateDbContextAsync(token);
        var f = StatsFilterResolver.Resolve(request);
        var gameMode = request.RatingType == RatingType.Brawl ? GameMode.BrawlCommanders : GameMode.Commanders;

        var query =
            from r in context.Replays
            from rp in r.Players
            from rr in r.Ratings
            join rpr in context.ReplayPlayerRatings
                on new { rp.ReplayPlayerId, rr.ReplayRatingId }
                equals new { rpr.ReplayPlayerId, rpr.ReplayRatingId }

            where
                r.Gametime >= f.FromDate &&
                (!f.HasToDate || r.Gametime < f.ToDate) &&
                r.GameMode == gameMode &&
                r.PlayerCount == 6 &&
                rr.RatingType == request.RatingType &&
                (request.WithLeavers || rr.LeaverType == LeaverType.None) &&
                (f.RatingFrom == null || rpr.RatingBefore >= f.RatingFrom) &&
                (f.RatingTo == null || rpr.RatingBefore <= f.RatingTo) &&
                (f.DurationFrom == null || r.Duration >= f.DurationFrom) &&
                (f.DurationTo == null || r.Duration <= f.DurationTo) &&
                (f.Exp2WinFrom == null || rr.ExpectedWinProbability >= f.Exp2WinFrom) &&
                (f.Exp2WinTo == null || rr.ExpectedWinProbability <= f.Exp2WinTo) &&
                (f.TeamRatingTo == null || rr.AvgRating <= f.TeamRatingTo) &&
                (f.TeamRatingFrom == null || rr.AvgRating >= f.TeamRatingFrom) &&
                (int)rp.Race > 3 &&
                r.Duration >= 5 * 60

            let bucket =
                r.Duration >= 35 * 60
                    ? -1
                    : (int)Math.Floor(((double)r.Duration / 60.0 - 5.0) / 3.0)

            group new { rp, rpr, r } by new
            {
                Commander = rp.Race,
                Bucket = bucket
            }
            into g

            select new TimelineDbEnt(
                g.Key.Commander,

                // Bucket label or start (depending on your DTO)
                g.Key.Bucket == -1
                    ? 35
                    : g.Key.Bucket * 3 + 5,

                g.Count(),

                g.Sum(x => x.rp.Result == PlayerResult.Win ? 1 : 0),

                Math.Round(g.Average(x => x.rpr.RatingDelta), 2)
            );

        return await query.ToListAsync(token);
    }
}

internal sealed record TimelineDbEnt(Commander Commander, int BucketStart, int Count, int Wins, double AvgGain);

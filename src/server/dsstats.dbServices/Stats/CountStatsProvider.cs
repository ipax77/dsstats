using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace dsstats.dbServices.Stats;

public class CountStatsProvider(IDbContextFactory<DsstatsContext> contextFactory, IMemoryCache memoryCache) : StatsProviderBase<CountResponse>
{
    public override StatsType StatsType => StatsType.Count;

    // Counts include unrated replays, so their mode cannot be inferred from a rating row.
    private static IQueryable<Replay> GetReplays(DsstatsContext context, RatingType type)
        => type == RatingType.Brawl
            ? context.Replays.Where(r => r.GameMode == GameMode.BrawlCommanders && r.PlayerCount == 6)
            : context.Replays;

    public override async Task<CountResponse> GetStatsAsync(StatsRequest request, CancellationToken token = default)
    {
        var memKey = request.GetMemKey(StatsType);

        return await memoryCache.GetOrCreateAsync(memKey, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(3);

            var countEnts = await GetCountBaseData(request, token);
            var countStats = await GetCountStats(request, token);

            var response = new CountResponse()
            {
                Count = countStats.Count,
                ReplaysWithLeaver = countStats.ReplaysWithLeaver,
                ReplaysWithoutRating = countStats.ReplaysWithoutRating,
                NoResult = countStats.NoResult,
                Under5Min = countStats.Under5Min,
                CountEnts =  FilterEnts(countEnts, request.RatingType),
            };
            return response;
        }) ?? new();
    }

    private async Task<List<CountEnt>> GetCountBaseData(StatsRequest request, CancellationToken token)
    {
        await using var context = await contextFactory.CreateDbContextAsync(token);
        var f = StatsFilterResolver.Resolve(request);

        var query =
            from r in GetReplays(context, request.RatingType)
            from rp in r.Players
            join rr in context.Set<ReplayRating>()
                on r.ReplayId equals rr.ReplayId into rrGrouping
            from grr in rrGrouping.DefaultIfEmpty()
            join rpr in context.Set<ReplayPlayerRating>()
                on new { rp.ReplayPlayerId, grr.ReplayRatingId }
                equals new { rpr.ReplayPlayerId, rpr.ReplayRatingId } into rprGrouping
            from grpr in rprGrouping.DefaultIfEmpty()
            where
                r.Gametime >= f.FromDate &&
                (!f.HasToDate || r.Gametime < f.ToDate) &&
                (grr == null || grr.RatingType == request.RatingType) &&
                (request.WithLeavers || grr == null || grr.LeaverType == LeaverType.None) &&
                (f.RatingFrom == null || grpr.RatingBefore >= f.RatingFrom) &&
                (f.RatingTo == null || grpr.RatingBefore <= f.RatingTo) &&
                (f.DurationFrom == null || r.Duration >= f.DurationFrom) &&
                (f.DurationTo == null || r.Duration <= f.DurationTo) &&
                (f.Exp2WinFrom == null || grr.ExpectedWinProbability >= f.Exp2WinFrom) &&
                (f.Exp2WinTo == null || grr.ExpectedWinProbability <= f.Exp2WinTo) &&
                (f.TeamRatingTo == null || grr.AvgRating <= f.TeamRatingTo) &&
                (f.TeamRatingFrom == null || grr.AvgRating >= f.TeamRatingFrom) &&
                (request.Interest == Commander.None || rp.Race == request.Interest)
            group new { r, rp } by rp.Race into g
            select new CountEnt()
            {
                Commander = g.Key,
                Count = g.Count(),
            };

        var ents = await query.ToListAsync(token);
        return ents.OrderByDescending(o => o.Count).ToList();
    }

    private async Task<CountStats> GetCountStats(StatsRequest request, CancellationToken token)
    {
        await using var context = await contextFactory.CreateDbContextAsync(token);
        var f = StatsFilterResolver.Resolve(request);

        var baseQuery =
            from r in GetReplays(context, request.RatingType)
            join rr in context.Set<ReplayRating>()
                on r.ReplayId equals rr.ReplayId into rrGrouping
            from grr in rrGrouping.DefaultIfEmpty()
            where
                r.Gametime >= f.FromDate &&
                (!f.HasToDate || r.Gametime < f.ToDate) &&
                (grr == null || grr.RatingType == request.RatingType) &&
                (f.DurationFrom == null || r.Duration >= f.DurationFrom) &&
                (f.DurationTo == null || r.Duration <= f.DurationTo) &&
                (f.Exp2WinFrom == null || grr.ExpectedWinProbability >= f.Exp2WinFrom) &&
                (f.Exp2WinTo == null || grr.ExpectedWinProbability <= f.Exp2WinTo) &&
                (f.TeamRatingTo == null || grr.AvgRating <= f.TeamRatingTo) &&
                (f.TeamRatingFrom == null || grr.AvgRating >= f.TeamRatingFrom)
            select new
            {
                r.ReplayId,
                HasLeaver = grr != null && grr.LeaverType != LeaverType.None,
                HasRating = grr != null,
                NoResult = r.WinnerTeam == 0,
                Under5Min = r.Duration < 300
            };

        var stats = await baseQuery.ToListAsync(token);

        var count = stats.Select(s => s.ReplayId).Distinct().Count();
        var replaysWithLeaver = stats.Where(x => x.HasLeaver).Select(s => s.ReplayId).Distinct().Count();
        var replaysWithoutRating = stats.Where(x => !x.HasRating).Select(s => s.ReplayId).Distinct().Count();
        var noResult = stats.Where(x => x.NoResult).Select(s => s.ReplayId).Distinct().Count();
        var under5min = stats.Where(x => x.Under5Min).Select(s => s.ReplayId).Distinct().Count();
        return new(count, replaysWithLeaver, replaysWithoutRating, noResult, under5min);
    }

    public override async Task<CountResponse> GetUserStatsAsync(StatsRequest request, ToonIdDto toonId, CancellationToken token = default)
    {
        var memKey = request.GetMemKey(StatsType) + $"|{toonId.Id}|{toonId.Realm}|{toonId.Region}";

        return await memoryCache.GetOrCreateAsync(memKey, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(3);

            var countResponse = await GetUserCountResponse(request, toonId, token);

            return countResponse;
        }) ?? new();
    }

    private async Task<CountResponse> GetUserCountResponse(StatsRequest request, ToonIdDto toonId, CancellationToken token)
    {
        await using var context = await contextFactory.CreateDbContextAsync(token);
        var f = StatsFilterResolver.Resolve(request);

        var playerId = await context.Players.Where(f => f.ToonId.Id == toonId.Id
            && f.ToonId.Region == toonId.Region
            && f.ToonId.Realm == toonId.Realm)
            .Select(s => s.PlayerId)
            .FirstOrDefaultAsync(token);

        if (playerId == 0) return new();

        var query =
            from r in GetReplays(context, request.RatingType)
            from rp in r.Players
            join rr in context.Set<ReplayRating>()
                on r.ReplayId equals rr.ReplayId into rrGrouping
            from grr in rrGrouping.DefaultIfEmpty()
            join rpr in context.Set<ReplayPlayerRating>()
                on new { rp.ReplayPlayerId, grr.ReplayRatingId }
                equals new { rpr.ReplayPlayerId, rpr.ReplayRatingId } into rprGrouping
            from grpr in rprGrouping.DefaultIfEmpty()
            where
                r.Gametime >= f.FromDate &&
                (!f.HasToDate || r.Gametime < f.ToDate) &&
                (grr == null || grr.RatingType == request.RatingType) &&
                (request.WithLeavers || grr == null || grr.LeaverType == LeaverType.None) &&
                (f.RatingFrom == null || grpr.RatingBefore >= f.RatingFrom) &&
                (f.RatingTo == null || grpr.RatingBefore <= f.RatingTo) &&
                (f.DurationFrom == null || r.Duration >= f.DurationFrom) &&
                (f.DurationTo == null || r.Duration <= f.DurationTo) &&
                (f.Exp2WinFrom == null || grr.ExpectedWinProbability >= f.Exp2WinFrom) &&
                (f.Exp2WinTo == null || grr.ExpectedWinProbability <= f.Exp2WinTo) &&
                (f.TeamRatingTo == null || grr.AvgRating <= f.TeamRatingTo) &&
                (f.TeamRatingFrom == null || grr.AvgRating >= f.TeamRatingFrom) &&
                (request.Interest == Commander.None || rp.Race == request.Interest) &&
                rp.PlayerId == playerId
            group new { r, rp } by rp.Race into g
            select new CountEnt()
            {
                Commander = g.Key,
                Count = g.Count(),
            };

        var ents = await query.ToListAsync(token);

        var baseQuery =
            from r in GetReplays(context, request.RatingType)
            from rp in r.Players
            join rr in context.Set<ReplayRating>()
                on r.ReplayId equals rr.ReplayId into rrGrouping
            from grr in rrGrouping.DefaultIfEmpty()
            where
                r.Gametime >= f.FromDate &&
                (!f.HasToDate || r.Gametime < f.ToDate) &&
                (grr == null || grr.RatingType == request.RatingType) &&
                (f.DurationFrom == null || r.Duration >= f.DurationFrom) &&
                (f.DurationTo == null || r.Duration <= f.DurationTo) &&
                (f.Exp2WinFrom == null || grr.ExpectedWinProbability >= f.Exp2WinFrom) &&
                (f.Exp2WinTo == null || grr.ExpectedWinProbability <= f.Exp2WinTo) &&
                (f.TeamRatingTo == null || grr.AvgRating <= f.TeamRatingTo) &&
                (f.TeamRatingFrom == null || grr.AvgRating >= f.TeamRatingFrom) &&
                rp.PlayerId == playerId
            select new
            {
                r.ReplayId,
                HasLeaver = grr != null && grr.LeaverType != LeaverType.None,
                HasRating = grr != null,
                NoResult = r.WinnerTeam == 0,
                Under5Min = r.Duration < 300
            };

        var stats = await baseQuery.ToListAsync(token);

        var count = stats.Select(s => s.ReplayId).Distinct().Count();
        var replaysWithLeaver = stats.Where(x => x.HasLeaver).Select(s => s.ReplayId).Distinct().Count();
        var replaysWithoutRating = stats.Where(x => !x.HasRating).Select(s => s.ReplayId).Distinct().Count();
        var noResult = stats.Where(x => x.NoResult).Select(s => s.ReplayId).Distinct().Count();
        var under5min = stats.Where(x => x.Under5Min).Select(s => s.ReplayId).Distinct().Count();

        return new()
        {
            Count = count,
            ReplaysWithLeaver = replaysWithLeaver,
            ReplaysWithoutRating = replaysWithoutRating,
            NoResult = noResult,
            Under5Min = under5min,
            CountEnts = FilterEnts(ents, request.RatingType)
        };
    }
    private static List<CountEnt> FilterEnts(List<CountEnt> ents, RatingType ratingType)
    {
        return (ratingType switch
        {
            RatingType.Standard => ents.Where(x => (int)x.Commander > 0 && (int)x.Commander <= 3),
            RatingType.StandardTE => ents.Where(x => (int)x.Commander > 0 && (int)x.Commander <= 3),
            RatingType.Commanders or RatingType.CommandersTE or RatingType.Brawl => ents.Where(x => (int)x.Commander >= 10),
            _ => ents
        }).OrderByDescending(o => o.Count).ToList();
    }
}



internal sealed record CountStats(int Count, int ReplaysWithLeaver, int ReplaysWithoutRating, int NoResult, int Under5Min);


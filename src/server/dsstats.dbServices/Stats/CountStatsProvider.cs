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

    // Older Brawls can have only an All rating. Keep them as unrated in the Brawl left join.
    private static IQueryable<ReplayRating> GetRatings(DsstatsContext context, RatingType type)
        => type == RatingType.Brawl
            ? context.ReplayRatings.Where(r => r.RatingType == RatingType.Brawl)
            : context.ReplayRatings;

    public override Task<CountResponse> GetStatsAsync(StatsRequest request, CancellationToken token = default)
        => GetCountsAsync(request, null, token);

    public override Task<CountResponse> GetUserStatsAsync(StatsRequest request, ToonIdDto toonId, CancellationToken token = default)
        => GetCountsAsync(request, toonId, token);

    private async Task<CountResponse> GetCountsAsync(StatsRequest request, ToonIdDto? toonId, CancellationToken token)
    {
        var memKey = request.GetMemKey(StatsType);
        if (toonId != null)
            memKey += $"|{toonId.Id}|{toonId.Realm}|{toonId.Region}";

        return await memoryCache.GetOrCreateAsync(memKey, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(3);
            await using var context = await contextFactory.CreateDbContextAsync(token);
            int? playerId = null;
            if (toonId != null)
            {
                playerId = await context.Players
                    .Where(p => p.ToonId.Id == toonId.Id && p.ToonId.Region == toonId.Region && p.ToonId.Realm == toonId.Realm)
                    .Select(p => (int?)p.PlayerId)
                    .FirstOrDefaultAsync(token);
                if (playerId == null)
                    return new CountResponse();
            }

            var filter = StatsFilterResolver.Resolve(request);
            var games = QueryGames(context, request.RatingType, filter);
            var entries = await QueryCommanders(context, games, request, filter, playerId).ToListAsync(token);

            // ReplayId + RatingType is unique. An existence check preserves one row per
            // replay even if a player occupies multiple slots.
            if (playerId.HasValue)
                games = games.Where(g => g.Replay.Players.Any(p => p.PlayerId == playerId.Value));

            bool coverage = playerId == null && request.RatingType == RatingType.Brawl;
            var totals = await QueryTotals(games, coverage).SingleOrDefaultAsync(token) ?? new();
            return new CountResponse
            {
                Count = totals.Count,
                ReplaysWithLeaver = totals.ReplaysWithLeaver,
                ReplaysWithoutRating = totals.ReplaysWithoutRating,
                NoResult = totals.NoResult,
                Under5Min = totals.Under5Min,
                BrawlCoverage = coverage ? await GetCoverageAsync(games, totals, token) : null,
                CountEnts = FilterEnts(entries, request.RatingType)
            };
        }) ?? new();
    }

    internal sealed class CountGame
    {
        public required Replay Replay { get; init; }
        public ReplayRating? Rating { get; init; }
    }

    internal static IQueryable<CountGame> QueryGames(DsstatsContext context, RatingType type, ResolvedStatsFilter f)
        => from r in GetReplays(context, type)
           join rr in GetRatings(context, type) on r.ReplayId equals rr.ReplayId into ratings
           from rating in ratings.DefaultIfEmpty()
           where r.Gametime >= f.FromDate &&
               (!f.HasToDate || r.Gametime < f.ToDate) &&
               (rating == null || rating.RatingType == type) &&
               (f.DurationFrom == null || r.Duration >= f.DurationFrom) &&
               (f.DurationTo == null || r.Duration <= f.DurationTo) &&
               (f.Exp2WinFrom == null || rating.ExpectedWinProbability >= f.Exp2WinFrom) &&
               (f.Exp2WinTo == null || rating.ExpectedWinProbability <= f.Exp2WinTo) &&
               (f.TeamRatingTo == null || rating.AvgRating <= f.TeamRatingTo) &&
               (f.TeamRatingFrom == null || rating.AvgRating >= f.TeamRatingFrom)
           select new CountGame { Replay = r, Rating = rating };

    // Leaver, commander and individual rating filters apply to appearances only.
    internal static IQueryable<CountEnt> QueryCommanders(DsstatsContext context, IQueryable<CountGame> games,
        StatsRequest request, ResolvedStatsFilter f, int? playerId)
    {
        var players = from game in games
                      from p in game.Replay.Players
                      where (playerId == null || p.PlayerId == playerId) &&
                          (request.WithLeavers || game.Rating == null || game.Rating.LeaverType == LeaverType.None) &&
                          (request.Interest == Commander.None || p.Race == request.Interest)
                      select new { p.Race, p.ReplayPlayerId, RatingId = (int?)game.Rating!.ReplayRatingId };

        if (f.RatingFrom.HasValue || f.RatingTo.HasValue)
        {
            players = players.Where(p => context.ReplayPlayerRatings.Any(r =>
                r.ReplayRatingId == p.RatingId && r.ReplayPlayerId == p.ReplayPlayerId &&
                (f.RatingFrom == null || r.RatingBefore >= f.RatingFrom) &&
                (f.RatingTo == null || r.RatingBefore <= f.RatingTo)));
        }

        return players.GroupBy(p => p.Race).Select(g => new CountEnt { Commander = g.Key, Count = g.Count() });
    }

    internal sealed record CountTotals(int Count = 0, int ReplaysWithLeaver = 0, int ReplaysWithoutRating = 0,
        int NoResult = 0, int Under5Min = 0, int Decoded = 0, int DecodedWithAura = 0);

    internal static IQueryable<CountTotals> QueryTotals(IQueryable<CountGame> games, bool coverage)
        => games.GroupBy(_ => 1).Select(g => new CountTotals(
            g.Count(),
            g.Count(x => x.Rating != null && x.Rating.LeaverType != LeaverType.None),
            g.Count(x => x.Rating == null),
            g.Count(x => x.Replay.WinnerTeam == 0),
            g.Count(x => x.Replay.Duration < 300),
            coverage ? g.Count(x => x.Replay.BrawlModifiers!.Any()) : 0,
            coverage ? g.Count(x => x.Replay.BrawlModifiers!.Any(m => m.ModifierId == BrawlModifier.Aura)) : 0));

    private static async Task<BrawlModifierCoverage> GetCoverageAsync(
        IQueryable<CountGame> games, CountTotals totals, CancellationToken token)
    {
        // Only replays without decoded modifiers need the in-memory schedule lookup.
        int scheduled = 0, scheduledAura = 0;
        if (totals.Count > totals.Decoded)
        {
            var missing = games.Where(x => !x.Replay.BrawlModifiers!.Any()).Select(x => new
            {
                x.Replay.RegionId, x.Replay.GameStartTime, x.Replay.Gametime, x.Replay.Duration,
                x.Replay.WinnerTeam, x.Replay.RecordingDurationMs
            });
            await foreach (var game in missing.AsAsyncEnumerable().WithCancellation(token))
            {
                var start = game.GameStartTime
                    ?? ReplayTiming.HeaderStart(game.Gametime, game.Duration, game.RecordingDurationMs)
                    ?? ReplayTiming.LegacyStart(game.Gametime, game.Duration, game.WinnerTeam);
                var modifiers = BrawlSchedule.Resolve(GameMode.BrawlCommanders, null, game.RegionId, start);
                if (modifiers.Source == BrawlModifierSource.Scheduled)
                {
                    scheduled++;
                    if (modifiers.AuraSlots > 0) scheduledAura++;
                }
            }
        }
        return new(totals.Decoded, scheduled, totals.DecodedWithAura, scheduledAura);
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


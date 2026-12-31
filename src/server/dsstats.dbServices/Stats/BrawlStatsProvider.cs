using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace dsstats.dbServices.Stats;

public sealed class BrawlStatsProvider(IDbContextFactory<DsstatsContext> factory, IMemoryCache cache)
    : StatsProviderBase<BrawlStatsResponse>
{
    public override StatsType StatsType => StatsType.Brawl;

    public override Task<BrawlStatsResponse> GetUserStatsAsync(StatsRequest request, ToonIdDto toonId,
        CancellationToken token = default) => throw new NotSupportedException("Global Brawl stats only.");

    // A single compact snapshot avoids repeating the historical scan for every filter or example page.
    private static readonly SemaphoreSlim Refresh = new(1, 1);
    private sealed record Snapshot(DateTime AsOf, List<BrawlGame> Games)
    {
        public MemoryCache Responses { get; } = new(new MemoryCacheOptions { SizeLimit = 32 });
    }

    public override async Task<BrawlStatsResponse> GetStatsAsync(StatsRequest request, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (BrawlStatsOptions.Validate(request) is { } error) throw new ArgumentException(error);
        var snapshot = await GetSnapshot(token);
        var key = request.GetMemKey(StatsType);
        if (snapshot.Responses.TryGetValue(key, out BrawlStatsResponse? hit)) return hit!;

        var response = BrawlAggregation.Calculate(snapshot.Games, snapshot.AsOf, request, ResolveFilter(request), token);
        if (request.Brawl!.View is BrawlStatsView.Matrix or BrawlStatsView.Auras)
            snapshot.Responses.Set(key, response, new MemoryCacheEntryOptions().SetSize(1));
        return response;
    }

    internal static ResolvedStatsFilter ResolveFilter(StatsRequest request)
    {
        if (request.Filter != null) return StatsFilterResolver.Resolve(request);
        var period = Data.GetTimePeriodInfo(request.TimePeriod);
        return new()
        {
            FromDate = period.Start == DateTime.MinValue ? new DateTime(2010, 1, 1) : period.Start,
            ToDate = (period.HasEnd ? period.End : DateTime.UtcNow.Date).AddDays(1),
            HasToDate = true
        };
    }

    private async Task<Snapshot> GetSnapshot(CancellationToken token)
    {
        if (cache.TryGetValue(typeof(Snapshot), out Snapshot? value)) return value!;
        await Refresh.WaitAsync(token);
        try
        {
            if (cache.TryGetValue(typeof(Snapshot), out value)) return value!;
            var now = DateTime.UtcNow;
            await using var db = await factory.CreateDbContextAsync(token);
            var snapshot = new Snapshot(now, await LoadGames(db, token));
            return cache.Set(typeof(Snapshot), snapshot, TimeSpan.FromHours(3));
        }
        finally { Refresh.Release(); }
    }

    private static async Task<List<BrawlGame>> LoadGames(DsstatsContext db, CancellationToken token)
    {
        const int batchSize = 5000;
        var games = new List<BrawlGame>();
        var combinations = new Dictionary<string, BrawlCombination>(StringComparer.Ordinal);
        int lastId = 0;
        while (true)
        {
            var batch = await (
                from r in db.Replays.AsNoTracking()
                where r.GameMode == GameMode.BrawlCommanders && r.PlayerCount == 6 && r.ReplayId > lastId
                join rating in db.ReplayRatings.Where(x => x.RatingType == RatingType.Brawl)
                    on r.ReplayId equals rating.ReplayId into ratings
                from rr in ratings.DefaultIfEmpty()
                orderby r.ReplayId
                select new
                {
                    r.ReplayId, r.Gametime, r.GameStartTime, r.Duration, r.WinnerTeam, r.RecordingDurationMs,
                    r.RegionId, r.ReplayHash,
                    Rating = rr == null ? null : new BrawlRating(rr.ReplayRatingId, rr.AvgRating,
                        rr.ExpectedWinProbability, rr.IsPreRating, rr.LeaverType),
                    Modifiers = r.BrawlModifiers!.OrderBy(m => m.Ordinal).ToList()
                }).Take(batchSize).ToListAsync(token);
            if (batch.Count == 0) break;

            var known = new List<BrawlGame>();
            foreach (var r in batch)
            {
                var start = r.GameStartTime ?? ReplayTiming.HeaderStart(r.Gametime, r.Duration, r.RecordingDurationMs)
                    ?? ReplayTiming.LegacyStart(r.Gametime, r.Duration, r.WinnerTeam);
                var set = BrawlSchedule.Resolve(GameMode.BrawlCommanders,
                    r.Modifiers.ConvertAll(m => m.Name), r.RegionId, start);
                BrawlCombination? combo = null;
                if (set.Source != BrawlModifierSource.Unavailable)
                {
                    var key = BrawlStatsOptions.Key(set.Names);
                    if (!combinations.TryGetValue(key, out combo))
                        combinations[key] = combo = new(key, set.AuraSlots);
                }
                var game = new BrawlGame(r.ReplayId, r.Gametime, r.RegionId, r.Duration, r.Rating,
                    set.Source, combo, combo == null ? "" : r.ReplayHash);
                games.Add(game);
                if (combo != null) known.Add(game);
            }

            // Never join the slot collection to appearances. Preserve missing ratings to diagnose partial games.
            if (known.Count > 0)
            {
                var ids = known.Select(g => g.Id).ToArray();
                var players = await (
                    from p in db.ReplayPlayers.AsNoTracking()
                    where ids.Contains(p.ReplayId)
                    join rating in db.ReplayRatings.Where(x => x.RatingType == RatingType.Brawl)
                        on p.ReplayId equals rating.ReplayId into ratings
                    from rr in ratings.DefaultIfEmpty()
                    join pr in db.ReplayPlayerRatings.Where(x => x.RatingType == RatingType.Brawl)
                        on new { p.ReplayPlayerId, rr.ReplayRatingId, p.PlayerId }
                        equals new { pr.ReplayPlayerId, pr.ReplayRatingId, pr.PlayerId } into deltas
                    from d in deltas.DefaultIfEmpty()
                    select new
                    {
                        p.ReplayId, p.ReplayPlayerId,
                        Player = new BrawlAppearance(p.PlayerId, p.Race, p.Result == PlayerResult.Win,
                            (int?)d.ReplayRatingId, (double?)d.RatingBefore, (double?)d.RatingDelta)
                    }).ToListAsync(token);
                var auraGames = known.Where(g => g.Source == BrawlModifierSource.Decoded && g.Combo!.Slots > 0)
                    .Select(g => g.Id).ToHashSet();
                var playerIds = players.Where(p => auraGames.Contains(p.ReplayId)).Select(p => p.ReplayPlayerId).ToArray();
                var picks = await LoadPicks(db, playerIds, token);
                var byGame = players.ToLookup(x => x.ReplayId,
                    x => x.Player with { Picks = picks.GetValueOrDefault(x.ReplayPlayerId) });
                foreach (var game in known) game.Players = byGame[game.Id].ToArray();
            }

            lastId = batch[^1].ReplayId;
            if (batch.Count < batchSize) break;
        }
        games.Sort((a, b) => a.Time != b.Time ? a.Time.CompareTo(b.Time) : a.Id.CompareTo(b.Id));
        return games;
    }

    private static async Task<Dictionary<int, BrawlPick[]>> LoadPicks(DsstatsContext db, int[] ids, CancellationToken token)
    {
        if (ids.Length == 0) return [];
        var rows = await db.ReplayPlayerAuras.AsNoTracking().Where(a => ids.Contains(a.ReplayPlayerId))
            .Select(a => new { a.ReplayPlayerId, a.Ordinal, a.AuraId, a.UnknownName }).ToListAsync(token);
        return rows.GroupBy(a => a.ReplayPlayerId).ToDictionary(g => g.Key, g => g.OrderBy(a => a.Ordinal)
            .Select(a => new BrawlPick(a.Ordinal, a.UnknownName == null ? a.AuraId : BrawlAura.Unknown)).ToArray());
    }
}

internal sealed record BrawlCombination(string Key, int Slots)
{
    public string[] Names { get; } = Key.Split(',').Distinct().ToArray();
    public Dictionary<string, int> Counts { get; } = Key.Split(',').CountBy(x => x).ToDictionary();
}

internal sealed record BrawlRating(int ReplayRatingId, int AvgRating, double ExpectedWinProbability,
    bool IsPreRating, LeaverType LeaverType);

internal sealed record BrawlGame(int Id, DateTime Time, int Region, int Duration, BrawlRating? Rating,
    BrawlModifierSource Source, BrawlCombination? Combo, string Hash)
{
    public BrawlAppearance[] Players { get; set; } = [];
}

internal readonly record struct BrawlAppearance(int Player, Commander Commander, bool Win,
    int? RatingId, double? Rating, double? Gain, BrawlPick[]? Picks = null);

internal readonly record struct BrawlPick(int Ordinal, BrawlAura Aura);

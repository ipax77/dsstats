using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.Memory;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace dsstats.dbServices.Stats;

public sealed class BrawlStatsProvider(IDbContextFactory<DsstatsContext> factory, HybridCache cache)
    : StatsProviderBase<BrawlStatsResponse>
{
    public override StatsType StatsType => StatsType.Brawl;

    public override Task<BrawlStatsResponse> GetUserStatsAsync(StatsRequest request, ToonIdDto toonId,
        CancellationToken token = default) => throw new NotSupportedException("Global Brawl stats only.");

    internal const string SnapshotKey = "stats:brawl:history:v1";
    private static readonly HybridCacheEntryOptions History = new()
    {
        Expiration = TimeSpan.FromHours(3),
        Flags = HybridCacheEntryFlags.DisableDistributedCache
    };

    // LoadGames completes all mutations before publication. Share this history across
    // filters without serializing every game and its player slots on each request.
    [ImmutableObject(true)]
    private sealed record Snapshot(DateTime AsOf, List<BrawlGame> Games);

    // Keep each bounded matrix cache alive only as long as its exact snapshot.
    private static readonly ConditionalWeakTable<Snapshot, MemoryCache> Matrices = new();

    public override async Task<BrawlStatsResponse> GetStatsAsync(StatsRequest request, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (BrawlStatsOptions.Validate(request) is { } error) throw new ArgumentException(error);
        request = request.Snapshot();
        var snapshot = await cache.GetOrCreateAsync(SnapshotKey, async ct =>
        {
            var now = DateTime.UtcNow;
            await using var db = await factory.CreateDbContextAsync(ct);
            return new Snapshot(now, await LoadGames(db, ct));
        }, History, cancellationToken: token);

        BrawlStatsResponse Calculate() =>
            BrawlAggregation.Calculate(snapshot.Games, snapshot.AsOf, request, ResolveFilter(request), token);
        if (request.Brawl!.View != BrawlStatsView.Matrix) return Calculate();

        var matrices = Matrices.GetValue(snapshot, static _ => new(new MemoryCacheOptions { SizeLimit = 32 }));
        var key = request.GetMemKey(StatsType);
        if (matrices.TryGetValue(key, out BrawlStatsResponse? hit)) return hit!;
        return matrices.Set(key, Calculate(), new MemoryCacheEntryOptions().SetSize(1));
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
                        p.ReplayId,
                        Player = new BrawlAppearance(p.PlayerId, p.Race, p.Result == PlayerResult.Win,
                            (int?)d.ReplayRatingId, (double?)d.RatingBefore, (double?)d.RatingDelta)
                    }).ToListAsync(token);
                var byGame = players.ToLookup(x => x.ReplayId, x => x.Player);
                foreach (var game in known) game.Players = byGame[game.Id].ToArray();
            }

            lastId = batch[^1].ReplayId;
            if (batch.Count < batchSize) break;
        }
        games.Sort((a, b) => a.Time != b.Time ? a.Time.CompareTo(b.Time) : a.Id.CompareTo(b.Id));
        return games;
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
    int? RatingId, double? Rating, double? Gain);

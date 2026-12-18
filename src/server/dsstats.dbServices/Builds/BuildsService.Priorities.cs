using dsstats.db;
using dsstats.shared;
using dsstats.shared.UpgradeImpact;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace dsstats.dbServices.Builds;

public partial class BuildsService
{
    private sealed class Balance(List<ImpactUnit> units, string revision)
    {
        public string Revision { get; } = revision;
        public Dictionary<Commander, PriorityRoster> Rosters { get; } = units.GroupBy(u => u.Commander)
            .ToDictionary(g => g.Key, g => new PriorityRoster(g.ToArray()));
        private readonly ConcurrentDictionary<(Commander, Commander), Lazy<PriorityScoring>> matchups = new();

        public PriorityScoring Matchup(Commander own, Commander enemy) =>
            matchups.GetOrAdd((own, enemy), key => new(() =>
            {
                var scoring = new PriorityScoring(Rosters[key.Item1], Rosters[key.Item2]);
                scoring.Precompute();
                return scoring;
            })).Value;
    }

    private async Task<Balance> GetBalance(DsstatsContext db, CancellationToken token, bool refresh = false)
    {
        const string key = "builds-priority-balance";
        var balance = memoryCache.Get<Balance>(key);
        if (!refresh && balance != null && memoryCache.Get<string>(key + "_checked") == balance.Revision)
            return balance;
        var units = await ReadRosters(db.DsUnits, token);
        // Bump Rules when scoring, replay mappings or unit normalization change.
        var revision = PilotBalance.Hash(new
        {
            Rules = 4, Units = units,
            Research = units.GroupBy(u => u.Commander).Select(g => ImpactResearch.Available(g.ToList()))
        });
        if (balance?.Revision != revision)
        {
            balance = new Balance(units, revision);
            memoryCache.Set(key, balance, new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromHours(24) });
        }
        memoryCache.Set(key + "_checked", revision, TimeSpan.FromMinutes(15));
        return balance;
    }

    public async Task<UpgradePriorityResult> GetUpgradePriorities(UpgradePriorityRequest request,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!request.IsValid()) return new() { Warnings = ["Choose a specific matchup and a valid snapshot."] };
        var builds = request.Builds;
        NormalizeRequest(builds);
        await using var db = await contextFactory.CreateDbContextAsync(token);
        var balance = await GetBalance(db, token);
        if (!balance.Rosters.TryGetValue(builds.Interest, out var own) ||
            !balance.Rosters.TryGetValue(builds.Versus, out var enemy))
            return new() { Warnings = ["Combat data is unavailable for this matchup."] };

        var period = Data.GetTimePeriodInfo(builds.TimePeriod);
        if (!request.Distribution)
            return await General(db, builds, period, balance, token);

        var sample = await memoryCache.GetOrCreateAsync($"distribution_{balance.Revision}_{builds.GetMemKey()}", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(3);
            var distribution = new Distribution();
            var ratings = MatchingRatings(builds, period, db);
            await foreach (var pair in Pairs(db, ratings, builds.Breakpoint, balance, token))
                distribution.Add(pair);
            return distribution;
        });
        return sample!.Calculate(balance.Matchup(builds.Interest, builds.Versus), own, enemy, request, token);
    }

    private sealed class Distribution
    {
        private readonly Dictionary<ArmyUnit, double> ours = [], theirs = [];
        private readonly Dictionary<(string Own, string Enemy), Observations> frequencies = [];
        private sealed class Observations
        {
            public int Count;
            public Dictionary<(ArmyUnit Own, ArmyUnit Enemy), int> Pairs { get; } = [];
        }
        private readonly HashSet<string> warnings = [];
        private readonly DateTime loaded = DateTime.UtcNow;
        private int count;

        public void Add(Pair pair)
        {
            count++;
            foreach (var (unit, number) in pair.Own.Counts) ours[unit] = ours.GetValueOrDefault(unit) + number;
            foreach (var (unit, number) in pair.Enemy.Counts) theirs[unit] = theirs.GetValueOrDefault(unit) + number;
            var key = (pair.Own.State, pair.Enemy.State);
            if (!frequencies.TryGetValue(key, out var observed)) frequencies[key] = observed = new();
            observed.Count++;
            foreach (var a in pair.Own.Counts.Keys)
            foreach (var b in pair.Enemy.Counts.Keys)
                observed.Pairs[(a, b)] = observed.Pairs.GetValueOrDefault((a, b)) + 1;
            warnings.UnionWith(pair.Warnings);
        }

        public UpgradePriorityResult Calculate(PriorityScoring model, PriorityRoster own, PriorityRoster enemy,
            UpgradePriorityRequest request, CancellationToken token)
        {
            var scores = new PriorityScores();
            scores.Warnings.UnionWith(warnings);
            var a = ours.ToDictionary(x => x.Key, x => x.Value / count);
            var b = theirs.ToDictionary(x => x.Key, x => x.Value / count);
            foreach (var (levels, observed) in frequencies)
            {
                token.ThrowIfCancellationRequested();
                model.Score(scores, a, b, own.Apply(levels.Own, request.Own),
                    enemy.Apply(levels.Enemy, request.Enemy), observed.Count, observed.Pairs);
            }
            return scores.Result(loaded, own, enemy, composition: true);
        }
    }

    private async Task<UpgradePriorityResult> General(DsstatsContext db, BuildsRequest request,
        TimePeriodInfo period, Balance balance, CancellationToken token)
    {
        var builds = new BuildsRequest
        {
            Interest = request.Interest, Versus = request.Versus,
            TimePeriod = request.TimePeriod, RatingType = request.RatingType
        };
        var days = db.UpgradeImpactDays.AsNoTracking().Where(d =>
            d.Day >= period.Start && (!period.HasEnd || d.Day < period.End));
        var status = await days.GroupBy(d => 1).Select(g => new
        {
            Ready = g.All(d => d.Revision == balance.Revision), Updated = g.Max(d => d.RefreshedUtc),
            Days = g.Count()
        }).SingleOrDefaultAsync(token);
        // Partial publications do not change the direct calculation.
        var source = status?.Ready == true ? $"published_{status.Updated?.Ticks}_{status.Days}" : "direct";
        var key = $"general_{balance.Revision}_{builds.GetMemKey()}_{source}";
        return (await memoryCache.GetOrCreateAsync(key, async entry =>
        {
            var scores = new PriorityScores();
            if (status?.Ready == true)
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(3);
                var rows = await days.SelectMany(d => d.Totals)
                    .Where(t => t.Interest == builds.Interest && t.Versus == builds.Versus &&
                        t.RatingType == builds.RatingType)
                    .Select(t => t.Scores).ToListAsync(token);
                foreach (var row in rows) scores.Merge(JsonSerializer.Deserialize<PriorityScores>(row)!);
                return scores.Result(status.Updated, balance.Rosters[builds.Interest], balance.Rosters[builds.Versus]);
            }
            // Development and first deployment can serve a single matchup before the
            // scheduled job has finished. Never combine different balance revisions.
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(15);
            var ratings = MatchingRatings(builds, period, db);
            await foreach (var pair in Pairs(db, ratings, null, balance, token))
                pair.Score(balance, scores);
            return scores.Result(DateTime.UtcNow, balance.Rosters[builds.Interest], balance.Rosters[builds.Versus]);
        }))!;
    }

    private sealed record Side(Commander Commander, Dictionary<ArmyUnit, double> Counts, string State);

    private sealed record Pair(RatingType Rating, Side Own, Side Enemy, HashSet<string> Warnings)
    {
        public void Score(Balance balance, PriorityScores scores)
        {
            scores.Warnings.UnionWith(Warnings);
            balance.Matchup(Own.Commander, Enemy.Commander).Score(scores, Own.Counts, Enemy.Counts,
                Own.State.ToCharArray(), Enemy.State.ToCharArray());
        }
    }

    // Page by rating id, then batch units and purchases separately. A single join
    // across the two armies and both upgrade lists would multiply the observations.
    private static async IAsyncEnumerable<Pair> Pairs(DsstatsContext db, IQueryable<ReplayPlayerRating> ratings,
        Breakpoint? selected, Balance balance, [EnumeratorCancellation] CancellationToken token)
    {
        var query = from rating in ratings
                    let a = rating.ReplayPlayer!
                    join b in db.ReplayPlayers on a.ReplayId equals b.ReplayId
                    where a.GamePos >= 1 && a.GamePos <= 6 && a.TeamId != b.TeamId
                        && b.GamePos == (a.GamePos <= 3 ? a.GamePos + 3 : a.GamePos - 3)
                        && a.Race == b.OppRace && a.OppRace == b.Race
                        && !db.ReplayPlayers.Any(p => p.ReplayId == a.ReplayId &&
                            (p.GamePos == a.GamePos || p.GamePos == b.GamePos) &&
                            p.ReplayPlayerId != a.ReplayPlayerId && p.ReplayPlayerId != b.ReplayPlayerId)
                    select new
                    {
                        Id = rating.ReplayPlayerRatingId, rating.RatingType,
                        Own = a.ReplayPlayerId, Enemy = b.ReplayPlayerId, a.Race, a.OppRace
                    };
        int cursor = 0;
        const int size = 400;
        while (true)
        {
            var batch = await query.Where(p => p.Id > cursor).OrderBy(p => p.Id).Take(size).ToListAsync(token);
            if (batch.Count == 0) yield break;
            cursor = batch[^1].Id;
            var ids = batch.SelectMany(p => new[] { p.Own, p.Enemy }).Distinct().ToArray();
            var rows = await db.Spawns.AsNoTracking().Where(s => ids.Contains(s.ReplayPlayerId)
                    && s.Breakpoint >= Breakpoint.Min5 && s.Breakpoint <= Breakpoint.All
                    && (selected == null || s.Breakpoint == selected))
                .Select(s => new
                {
                    s.ReplayPlayerId, s.Breakpoint,
                    Units = s.Units.Where(u => u.Count > 0).Select(u => new { u.Unit!.Name, u.Count }).ToList()
                }).ToListAsync(token);
            var upgrades = await db.ReplayPlayers.AsNoTracking().Where(p => ids.Contains(p.ReplayPlayerId))
                .SelectMany(p => p.Upgrades, (p, u) => new { p.ReplayPlayerId, u.Upgrade!.Name, u.Gameloop })
                .Where(u => !u.Name.StartsWith("PlayerState") && u.Name != VanadiumPlatingControllerUpgrade)
                .ToListAsync(token);
            var histories = upgrades.GroupBy(u => u.ReplayPlayerId)
                .ToDictionary(g => g.Key, g => g.Select(x => new Purchase(x.Name, x.Gameloop)).ToArray());
            var spawns = rows.GroupBy(s => (s.ReplayPlayerId, s.Breakpoint))
                .Where(g => g.Count() == 1 && g.First().Units.Count > 0).ToDictionary(g => g.Key, g => g.First());
            foreach (var row in batch)
            {
                token.ThrowIfCancellationRequested();
                if (!balance.Rosters.TryGetValue(row.Race, out var own) ||
                    !balance.Rosters.TryGetValue(row.OppRace, out var enemy)) continue;
                for (var point = selected ?? Breakpoint.Min5; point <= (selected ?? Breakpoint.All); point++)
                {
                    if (!spawns.ContainsKey((row.Own, point)) || !spawns.ContainsKey((row.Enemy, point))) continue;
                    HashSet<string> warnings = [];
                    Side Read(int id, PriorityRoster roster)
                    {
                        Dictionary<ArmyUnit, double> counts = [];
                        foreach (var unit in spawns[(id, point)].Units)
                        {
                            if (roster.Resolve(unit.Name) is { } mapped)
                                counts[mapped] = counts.GetValueOrDefault(mapped) + unit.Count;
                            else warnings.Add($"Omitted {roster.Commander} unit {unit.Name} without a combat profile.");
                        }
                        var state = roster.Observe(histories.GetValueOrDefault(id) ?? [], GetBreakpointSeconds(point));
                        return new(roster.Commander, counts, state);
                    }
                    yield return new(row.RatingType, Read(row.Own, own), Read(row.Enemy, enemy), warnings);
                }
            }
            if (batch.Count < size) yield break;
        }
    }
}

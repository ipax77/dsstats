using dsstats.db;
using dsstats.shared;
using dsstats.shared.UpgradeImpact;
using Microsoft.EntityFrameworkCore;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace dsstats.dbServices.Builds;

public partial class BuildsService
{
    public async Task<UpgradePriorityResult> GetUpgradePriorities(UpgradePriorityRequest request,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!request.IsValid()) return new() { Warnings = ["Choose a specific matchup and a valid snapshot."] };
        var builds = NormalizeRequest(request.Builds);
        request = request with { Builds = builds, Own = new(request.Own), Enemy = new(request.Enemy) };
        await using var db = await contextFactory.CreateDbContextAsync(token);
        var balance = await balances.GetAsync(db, token);
        if (!balance.Rosters.TryGetValue(builds.Interest, out var own) ||
            !balance.Rosters.TryGetValue(builds.Versus, out var enemy))
            return new() { Warnings = ["Combat data is unavailable for this matchup."] };

        var now = time.GetUtcNow().UtcDateTime;
        var period = Data.GetTimePeriodInfo(builds.TimePeriod, now);
        if (!request.Distribution)
            return await General(db, builds, period, now, balance, token);

        var key = $"distribution_{balance.Revision}_{builds.GetMemKey()}";
        var sample = await cache.GetOrCreateAsync(key, async ct =>
        {
            await using var context = await contextFactory.CreateDbContextAsync(ct);
            var distribution = new Distribution();
            var ratings = MatchingRatings(builds, period, context);
            await foreach (var pair in Pairs(context, ratings, builds.Breakpoint, balance, ct))
                distribution.Add(pair);
            return distribution.Snapshot();
        }, CachePolicies.LocalStats, cancellationToken: token);
        return sample.Calculate(balance.Matchup(builds.Interest, builds.Versus), own, enemy, request, token);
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

        public DistributionSnapshot Snapshot() => new(
            ours.Select(x => new UnitTotal(x.Key, x.Value)).ToImmutableArray(),
            theirs.Select(x => new UnitTotal(x.Key, x.Value)).ToImmutableArray(),
            frequencies.Select(x => new LevelFrequency(x.Key.Own, x.Key.Enemy, x.Value.Count,
                x.Value.Pairs.ToFrozenDictionary())).ToImmutableArray(),
            [.. warnings], loaded, count);
    }

    private sealed record UnitTotal(ArmyUnit Unit, double Total);
    private sealed record LevelFrequency(string Own, string Enemy, int Count,
        [property: System.Text.Json.Serialization.JsonIgnore] FrozenDictionary<(ArmyUnit Own, ArmyUnit Enemy), int> Pairs)
    {
        // HybridCache sizes local entries with JSON. Project the tuple keys only on write,
        // so the shared snapshot keeps just one lookup per observed level combination.
        public IEnumerable<PairCount> Observations =>
            Pairs.Select(p => new PairCount(p.Key.Own, p.Key.Enemy, p.Value));
    }

    private readonly record struct PairCount(ArmyUnit Own, ArmyUnit Enemy, int Count);

    [ImmutableObject(true)]
    private sealed record DistributionSnapshot(ImmutableArray<UnitTotal> Ours, ImmutableArray<UnitTotal> Theirs,
        ImmutableArray<LevelFrequency> Frequencies, ImmutableArray<string> Warnings, DateTime Loaded, int Count)
    {
        public UpgradePriorityResult Calculate(PriorityScoring model, PriorityRoster own, PriorityRoster enemy,
            UpgradePriorityRequest request, CancellationToken token)
        {
            var scores = new PriorityScores();
            scores.Warnings.UnionWith(Warnings);
            var a = Ours.ToDictionary(x => x.Unit, x => x.Total / Count);
            var b = Theirs.ToDictionary(x => x.Unit, x => x.Total / Count);
            foreach (var observed in Frequencies)
            {
                token.ThrowIfCancellationRequested();
                model.Score(scores, a, b, own.Apply(observed.Own, request.Own),
                    enemy.Apply(observed.Enemy, request.Enemy), observed.Count, observed.Pairs);
            }
            return scores.Result(Loaded, own, enemy, composition: true);
        }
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
        // Page lightweight keys separately to avoid repeating the join and sort
        // for every batch of armies. Only materialize 400 pairs of armies at once.
        const int pageSize = 8192;
        int cursor = 0;
        while (true)
        {
            var page = await query.Where(p => p.Id > cursor).OrderBy(p => p.Id).Take(pageSize).ToListAsync(token);
            foreach (var batch in page.Chunk(400))
            {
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
            }
            if (page.Count < pageSize) yield break;
            cursor = page[^1].Id;
        }
    }
}

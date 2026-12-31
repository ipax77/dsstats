using dsstats.shared;

namespace dsstats.dbServices.Stats;

internal static partial class BrawlAggregation
{
    private static string BuildKey(BrawlAppearance p) => BrawlStatsOptions.BuildKey(p.Picks!.Select(x => x.Aura));

    private sealed record BuildGroup(string Combination, string Key, Build[] Target, Build[] Context,
        double Baseline, int Games, double? Score, double? EqualScore, double? WithoutTopScore);

    private static BrawlBuildReport BuildReport(Observation[] games, Commander commander,
        BrawlStatsOptions options, Selection selection, CancellationToken token)
    {
        var slots = options.AuraSlots!.Value;
        var bySlots = new Dictionary<int, int>();
        var combinations = new Dictionary<string, int>();
        var pool = new List<Build>();
        int appearances = 0;
        foreach (var row in games)
        {
            token.ThrowIfCancellationRequested();
            var combo = row.Game.Combo!;
            foreach (var player in row.Players.Where(p => p.Commander == commander))
            {
                bySlots.TryAdd(combo.Slots, 0);
                bool include = combo.Slots == slots && selection.Matches(combo);
                if (include) appearances++;
                if (!Complete(player.Picks, combo.Slots, null)) continue;
                bySlots[combo.Slots]++;
                if (combo.Slots != slots) continue;
                combinations[combo.Key] = combinations.GetValueOrDefault(combo.Key) + 1;
                if (include) pool.Add(new(row.Game, player));
            }
        }

        BrawlEstimate? presence = null;
        var stacks = new List<BrawlStack>();
        if (options.Aura != BrawlAura.Unknown)
        {
            var buckets = pool.ToLookup(b => b.Player.Picks!.Count(p => p.Aura == options.Aura));
            Build[] previous = [];
            for (int count = 0; count <= slots; count++)
            {
                var bucket = buckets[count].ToArray();
                var remaining = bucket.SelectMany(b => b.Player.Picks!).Where(p => p.Aura != options.Aura)
                    .CountBy(p => p.Aura).OrderByDescending(x => x.Value).ThenBy(x => x.Key).ToDictionary();
                stacks.Add(new(count, Estimate(bucket, previous, token), remaining));
                previous = bucket;
            }
            presence = slots == 1 ? stacks[1].Estimate : Estimate(pool.Where(b =>
                b.Player.Picks!.Any(p => p.Aura == options.Aura)).ToArray(), buckets[0].ToArray(), token);
        }

        var groups = new List<BuildGroup>();
        foreach (var g in pool.GroupBy(b => b.Game.Combo!.Key))
        {
            var context = g.ToArray();
            double baseline = context.Average(b => b.Player.Gain!.Value);
            foreach (var group in context.GroupBy(b => BuildKey(b.Player)))
            {
                token.ThrowIfCancellationRequested();
                var target = group.ToArray();
                var sample = Summarize(target);
                double? Adjust(double? mean) => BrawlSample.GetSupport(sample.Replays, sample.Players) >= BrawlSupport.VerySparse
                    ? baseline + Weight(sample.Replays) * (mean - baseline) : null;
                var top = target.CountBy(b => b.Player.Player).OrderByDescending(x => x.Value).ThenBy(x => x.Key).First().Key;
                groups.Add(new(g.Key, group.Key, target, context, baseline, sample.Replays, Adjust(sample.AvgGain),
                    Adjust(EqualPlayers(target)), Adjust(target.Where(b => b.Player.Player != top).Average(b => b.Player.Gain))));
            }
        }

        // A rank change is meaningful only among builds facing the same modifier combination.
        var unstable = new HashSet<BuildGroup>();
        foreach (var group in groups.Where(g => g.Score.HasValue).GroupBy(g => g.Combination))
        {
            BuildGroup[] Order(Func<BuildGroup, double?> score) => group.OrderByDescending(score)
                .ThenByDescending(b => b.Games).ThenBy(b => b.Key, StringComparer.Ordinal).ToArray();
            var ranked = Order(b => b.Score);
            var equal = Order(b => b.EqualScore);
            var removed = Order(b => b.WithoutTopScore);
            for (int i = 0; i < ranked.Length; i++)
                if (ranked[i] != equal[i] || ranked[i] != removed[i]) unstable.Add(ranked[i]);
        }

        var ordered = options.RankBuilds ? groups.OrderByDescending(g => g.Context.Length)
                .ThenBy(g => g.Combination, StringComparer.Ordinal).ThenByDescending(g => g.Score).ThenByDescending(g => g.Games)
            : groups.OrderByDescending(g => g.Target.Length).ThenByDescending(g => g.Games);
        var page = ordered.ThenBy(g => g.Key, StringComparer.Ordinal).ThenBy(g => g.Combination, StringComparer.Ordinal)
            .Skip(options.Page * BrawlStatsOptions.BuildsPerPage).Take(BrawlStatsOptions.BuildsPerPage);
        var rows = new List<BrawlBuildRow>();
        foreach (var group in page)
        {
            token.ThrowIfCancellationRequested();
            var estimate = Estimate(group.Target, group.Context, token);
            if (unstable.Contains(group)) estimate = estimate with { Unstable = true };
            rows.Add(new(group.Combination, group.Key, group.Context.Length, group.Baseline, group.Score, estimate));
        }
        return new(bySlots, combinations, appearances, pool.Count, Timing(pool.ToArray()), presence, stacks, groups.Count, rows);
    }
}

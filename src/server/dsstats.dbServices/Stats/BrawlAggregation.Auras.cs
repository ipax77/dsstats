using dsstats.shared;

namespace dsstats.dbServices.Stats;

internal static partial class BrawlAggregation
{
    private static bool Complete(BrawlPick[]? picks, int slots, BrawlPickCoverage? counts)
    {
        if (picks is not { Length: > 0 })
        {
            if (counts != null) counts.Missing++;
            return false;
        }
        bool unknown = picks.Any(p => p.Aura == BrawlAura.Unknown || !Enum.IsDefined(p.Aura));
        bool invalid = picks.Where((p, index) => p.Ordinal != index).Any();
        bool complete = picks.Length == slots && !unknown && !invalid;
        if (counts != null)
        {
            if (complete) counts.Complete++;
            if (picks.Length < slots) counts.Partial++;
            if (picks.Length > slots) counts.Excess++;
            if (unknown) counts.Unknown++;
            if (invalid) counts.InvalidOrder++;
        }
        return complete;
    }

    private sealed record Build(BrawlGame Game, BrawlAppearance Player);

    private static BrawlStatsResponse AuraMatrix(Observation[] games, DateTime asOf, BrawlCoverage coverage,
        BrawlStatsOptions options, Selection selection, CancellationToken token)
    {
        var counts = new Dictionary<int, BrawlPickCoverage>();
        var bySlots = new Dictionary<int, int>();
        var builds = new List<Build>();
        foreach (var row in games)
        {
            token.ThrowIfCancellationRequested();
            int slots = row.Game.Combo!.Slots;
            if (!counts.TryGetValue(slots, out var tally)) counts[slots] = tally = new();
            bySlots.TryAdd(slots, 0);
            bool include = !options.Exact || selection.Matches(row.Game.Combo);
            foreach (var player in row.Players)
            {
                if (Complete(player.Picks, slots, include ? tally : null))
                {
                    bySlots[slots]++;
                    builds.Add(new(row.Game, player));
                }
            }
        }

        // Keep explicit selections even if a filter removes every appearance.
        int? selected = options.AuraSlots ?? bySlots.Keys.OrderByDescending(n => n == 1 && bySlots[n] > 0)
            .ThenByDescending(n => bySlots[n]).ThenBy(n => n).Select(n => (int?)n).FirstOrDefault();
        var pool = builds.Where(b => b.Game.Combo!.Slots == selected);
        var combinations = pool.CountBy(b => b.Game.Combo!.Key).ToDictionary();
        var picks = counts.GetValueOrDefault(selected ?? 0) ?? new();
        if (options.Exact) pool = pool.Where(b => selection.Matches(b.Game.Combo!));

        var cells = new Dictionary<Commander, Dictionary<BrawlAura, BrawlAuraCell>>();
        var result = new BrawlStatsResponse
        {
            AsOfUtc = asOf, Coverage = coverage,
            Auras = new(selected, bySlots, combinations, picks, [], cells)
        };
        foreach (var commander in pool.GroupBy(b => b.Player.Commander))
        {
            var overall = new Sample();
            foreach (var build in commander) overall.Add(build.Game, build.Player);
            result.Baselines[commander.Key] = overall.Summarize();
            var contexts = commander.ToLookup(b => b.Game.Combo!.Key);
            result.Auras.Contexts[commander.Key] = contexts.Select(g => g.Key).ToArray();
            cells[commander.Key] = [];
            foreach (var aura in Enum.GetValues<BrawlAura>())
            {
                token.ThrowIfCancellationRequested();
                if (aura != BrawlAura.Unknown) cells[commander.Key][aura] = Compare(contexts, aura);
            }
        }
        return result;
    }

    private static BrawlAuraCell Compare(ILookup<string, Build> contexts, BrawlAura aura)
    {
        var usage = new Sample();
        var with = new Sample();
        var without = new Sample();
        var matched = new List<string>();
        int copies = 0, weight = 0;
        double withSum = 0, withoutSum = 0;
        foreach (var context in contexts)
        {
            var present = new List<Build>();
            var absent = new List<Build>();
            foreach (var build in context)
            {
                int count = build.Player.Picks!.Count(p => p.Aura == aura);
                if (count == 0) absent.Add(build);
                else
                {
                    copies += count;
                    usage.Add(build.Game, build.Player);
                    present.Add(build);
                }
            }

            // Match on the full key, including repeated slots and unknown companion names.
            int w = Math.Min(present.Count, absent.Count);
            if (w == 0) continue;
            matched.Add(context.Key);
            weight += w;
            withSum += w * present.Average(b => b.Player.Gain!.Value);
            withoutSum += w * absent.Average(b => b.Player.Gain!.Value);
            foreach (var b in present) with.Add(b.Game, b.Player);
            foreach (var b in absent) without.Add(b.Game, b.Player);
        }

        double? target = weight == 0 ? null : withSum / weight;
        double? reference = weight == 0 ? null : withoutSum / weight;
        var used = usage.Summarize();
        var left = with.Summarize();
        var right = without.Summarize();
        var (support, score) = AdjustDifference(left, right, target - reference);
        if (matched.Count == 0 && used.Appearances > 0) support = BrawlSupport.NoAlternative;
        return new(used, copies, left, right, target, reference, target - reference,
            score, support, matched.ToArray(), contexts.Count - matched.Count);
    }
}

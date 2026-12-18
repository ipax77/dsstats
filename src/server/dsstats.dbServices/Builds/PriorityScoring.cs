using dsstats.shared;
using dsstats.shared.UpgradeImpact;
using System.Collections.Concurrent;
using System.Text.Json.Serialization;

namespace dsstats.dbServices.Builds;

internal sealed class PriorityScores
{
    public sealed class Gain
    {
        public int Count { get; set; }
        public double Sum { get; set; }
        public int Relevant { get; set; }
        public int Effective { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public VolleyStatistics? Volleys { get; set; }
    }

    public Dictionary<string, Gain[]> Lines { get; set; } = [];
    public HashSet<string> Warnings { get; set; } = [];
    public int Samples { get; set; }

    public Gain Add(UpgradeOption option, int level, double percent, int count, bool relevant)
    {
        if (!Lines.TryGetValue(option.Name, out var gains))
            Lines[option.Name] = gains = Enumerable.Range(0, option.MaxLevel).Select(_ => new Gain()).ToArray();
        var gain = gains[level - 1];
        gain.Count += count;
        gain.Sum += percent * count;
        if (relevant) gain.Relevant += count;
        return gain;
    }

    public void Merge(PriorityScores other)
    {
        Samples += other.Samples;
        Warnings.UnionWith(other.Warnings);
        foreach (var (name, levels) in other.Lines)
        {
            if (!Lines.TryGetValue(name, out var gains)) Lines[name] = levels;
            else for (int i = 0; i < levels.Length; i++)
            {
                gains[i].Sum += levels[i].Sum;
                gains[i].Count += levels[i].Count;
                gains[i].Relevant += levels[i].Relevant;
                gains[i].Effective += levels[i].Effective;
                if (levels[i].Volleys is { } source)
                    (gains[i].Volleys ??= new()).Merge(source);
            }
        }
    }

    public UpgradePriorityResult Result(DateTime? updated, PriorityRoster own, PriorityRoster enemy, bool composition = false)
    {
        var rankings = new List<UpgradeRanking>();
        foreach (var (name, gains) in Lines)
        {
            // Existing daily summaries may also contain unit-specific research.
            if (own.Axis(name) is not { } axis) continue;
            int relevant = gains.Sum(g => g.Relevant);
            if (relevant == 0) continue;
            int samples = gains.Sum(g => g.Count);
            var levels = gains
                .Select((g, i) => new UpgradeGain(i + 1, g.Count == 0 ? 0 : g.Sum / g.Count,
                    g.Count, g.Relevant, g.Effective)
                {
                    Contributions = VolleyStatistics.Contributions([g], g.Count, own, enemy),
                    Changes = g.Volleys?.Results(own, enemy, axis) ?? []
                }).ToArray();
            rankings.Add(new(name, gains.Sum(g => g.Sum) / samples, samples, levels,
                relevant, gains.Sum(g => g.Effective))
            {
                Contributions = VolleyStatistics.Contributions(gains, samples, own, enemy)
            });
        }
        return new()
        {
            UpdatedUtc = updated, Snapshots = Samples,
            Rankings = rankings.OrderByDescending(r => r.Percent).ThenBy(r => r.Name, StringComparer.Ordinal).ToArray(),
            Own = composition ? own.LevelOptions : [], Enemy = composition ? enemy.LevelOptions : [],
            Warnings = Warnings.Order(StringComparer.Ordinal).ToArray()
        };
    }
}

internal sealed class PriorityScoring(PriorityRoster own, PriorityRoster enemy)
{
    internal sealed record Force(PriorityRoster Roster, Dictionary<ArmyUnit, double> Counts, char[] State)
    {
        public int Level(int line) => line < 0 ? 0 : State[line] - '0';
    }

    // One table per balance revision and pair of researched unit profiles. Build all
    // level combinations together. Neither unit count nor observed level affects this cache.
    private readonly record struct AttackResult(double Rate, long Volleys);
    private sealed record Table(AttackResult[] Results, string? Warning, int WeaponId = 0);
    private readonly record struct Attack(ImpactUnit Unit, string Form, ImpactUnit Target, string TargetForm);
    private readonly ConcurrentDictionary<Attack, Table> tables = new();

    public void Precompute()
    {
        foreach (var (a, b) in new[] { (own, enemy), (enemy, own) })
        {
            var attackers = a.Profile(new char[a.Options.Length]);
            var targets = b.Profile(new char[b.Options.Length]);
            foreach (var attacker in attackers)
            foreach (var target in targets)
                tables.GetOrAdd(new(attacker, "", target, ""), Compile);
        }
    }

    private static Table Compile(Attack key)
    {
        var (unit, form, target, targetForm) = key;
        // The same Viking profile can be present in both forms in a single army.
        if (targetForm == "Assault mode") target = target with { Movement = WeaponTarget.Ground };
        if (targetForm == "Fighter mode") target = target with { Movement = WeaponTarget.Air };
        if (target.Cost <= 0) return new([], $"Missing mineral cost for {target.Name}.");
        if (target.Movement == WeaponTarget.None) return new([], $"Unknown movement type for {target.Name}.");
        if (unit.Weapons.Count == 0) return new([], $"No direct weapon recorded for {unit.Name}.");
        var pairs = ImpactMatchup.Create([unit], [target])
            .Where(p => form == "" || p.Form == null || p.Form == form).ToList();
        if (pairs.Count == 0) return new([], null);
        // Prefer a research unlock over the weapon it replaces. Where the replay has
        // no mode information, use one supported profile and disclose the choice.
        var attack = pairs.Where(p => p.Calculator != null && p.Weapon.IntervalSeconds > 0)
            .OrderByDescending(p => p.Weapon.Research.Any(e => e.Unlock))
            .ThenByDescending(p => p.Form == "Siege mode").ThenBy(p => p.Weapon.Id).FirstOrDefault();
        if (attack == null) return new([], $"Omitted attacks by {unit.Name} against {target.Name} due to missing or unsupported weapon data.");
        var results = new AttackResult[target.Shields > 0 ? 64 : 16];
        for (int i = 0; i < results.Length; i++)
        {
            var levels = new ImpactLevels(i % 4, i / 4 % 4, i / 16);
            long volleys = attack.Calculator!.Volleys(levels);
            results[i] = new(ArmyEfficiency.MineralsPerSecond(target.Cost, volleys, attack.Weapon.IntervalSeconds), volleys);
        }
        return new(results, pairs.Count > 1 ? $"Assumed {unit.Name} uses {attack.Weapon.Name} where multiple attacks apply." : null,
            attack.Weapon.Id);
    }

    internal double Rate(Force attackers, Force targets, HashSet<string> warnings) =>
        Rate(attackers, targets, warnings, default);

    private double Rate(Force attackers, Force targets, HashSet<string> warnings, Span<AttackResult> pairs)
    {
        // The armies stay in the same order across purchases. Reserve a slot even
        // for unsupported pairs so unlocking a weapon cannot shift other comparisons.
        pairs.Clear();
        int slot = 0;
        var outgoing = attackers.Roster.Profile(attackers.State);
        var incoming = targets.Roster.Profile(targets.State);
        double total = 0;
        foreach (var (a, count) in attackers.Counts)
        {
            var attacker = outgoing[a.Index];
            int weapons = attackers.Level(attackers.Roster.Lines[a.Index].Weapons);
            if (weapons > 3)
            {
                slot += targets.Counts.Count;
                continue;
            }
            int start = slot;
            double validCount = 0, weightedRate = 0;
            foreach (var (t, targetCount) in targets.Counts)
            {
                int pair = slot++;
                var target = incoming[t.Index];
                var line = targets.Roster.Lines[t.Index];
                int armor = targets.Level(line.Armor);
                int shields = target.Shields > 0 ? targets.Level(line.Shields) : 0;
                if (armor > 3 || shields > 3) continue;
                var table = tables.GetOrAdd(new(attacker, a.Form, target, t.Form), Compile);
                if (table.Warning != null) warnings.Add(table.Warning);
                if (table.Results.Length == 0) continue;
                var result = table.Results[weapons + 4 * armor + 16 * shields];
                if (!pairs.IsEmpty) pairs[pair] = new(targetCount * result.Rate, result.Volleys);
                validCount += targetCount;
                weightedRate += targetCount * result.Rate;
            }
            if (validCount <= 0) continue;
            total += count * weightedRate / validCount;
            // Each slot must carry its share of the same normalized army rate.
            if (!pairs.IsEmpty)
                for (int i = start; i < slot; i++)
                    pairs[i] = pairs[i] with { Rate = count * pairs[i].Rate / validCount };
        }
        return total;
    }

    private bool Collect(VolleyStatistics totals, int line, Force attackers, Force targets, bool incoming,
        ReadOnlySpan<AttackResult> before, ReadOnlySpan<AttackResult> after, double pointsPerRate, int frequency,
        Dictionary<(ArmyUnit Own, ArmyUnit Enemy), int>? observed)
    {
        // Same slot order as Rate. Composition scores average armies, but only
        // real opposing pairs contribute to the explanation of that estimate.
        bool effective = false;
        int slot = 0;
        var outgoing = attackers.Roster.Profile(attackers.State);
        var incomingUnits = targets.Roster.Profile(targets.State);
        foreach (var a in attackers.Counts.Keys)
        foreach (var t in targets.Counts.Keys)
        {
            int i = slot++;
            bool comparable = before[i].Volleys > 0 && after[i].Volleys > 0;
            bool changed = comparable && before[i].Volleys != after[i].Volleys;
            effective |= changed;
            if (!own.Affects(line, incoming ? t : a)) continue;
            int weight = observed?.GetValueOrDefault(incoming ? (t, a) : (a, t)) ?? frequency;
            if (weight == 0) continue;
            // Composition models the average armies for the entire upgrade state.
            // Only breakpoint frequencies use the observed pair count within it.
            double points = (after[i].Rate - before[i].Rate) * pointsPerRate * frequency;
            if (!comparable && points == 0) continue;
            int attackMask = attackers.Roster.ResearchMask(a.Index, attackers.State);
            int targetMask = targets.Roster.ResearchMask(t.Index, targets.State);
            if (attackMask < 0 || targetMask < 0) continue;
            VolleyStatistics.Scenario? change = null;
            if (changed)
            {
                var target = incomingUnits[t.Index];
                var table = tables[new(outgoing[a.Index], a.Form, target, t.Form)];
                var defense = targets.Roster.Lines[t.Index];
                var levels = new ImpactLevels(attackers.Level(attackers.Roster.Lines[a.Index].Weapons),
                    targets.Level(defense.Armor), target.Shields > 0 ? targets.Level(defense.Shields) : 0);
                change = new(table.WeaponId, before[i].Volleys, after[i].Volleys, levels, attackMask, targetMask);
            }
            totals.Add(new(a, t, incoming), comparable ? weight : 0, change, points);
        }
        return effective;
    }

    public void Score(PriorityScores scores, Dictionary<ArmyUnit, double> ourCounts,
        Dictionary<ArmyUnit, double> theirCounts, char[] ours, char[] theirs, int frequency = 1,
        Dictionary<(ArmyUnit Own, ArmyUnit Enemy), int>? observed = null)
    {
        scores.Samples += frequency;
        if (own.Commander > Commander.Zerg || enemy.Commander > Commander.Zerg)
            scores.Warnings.Add("Commander upgrade groups are estimates. Some unit assignments are assumed.");
        if (ours.Contains(PriorityRoster.Unknown) || theirs.Contains(PriorityRoster.Unknown))
            scores.Warnings.Add("Unknown historical upgrades are omitted. Set levels in Composition to model them.");
        var a = new Force(own, ourCounts, ours);
        var b = new Force(enemy, theirCounts, theirs);
        int pairs = ourCounts.Count * theirCounts.Count;
        Span<AttackResult> baselineOut = pairs <= 128 ? stackalloc AttackResult[pairs] : new AttackResult[pairs];
        Span<AttackResult> baselineIn = pairs <= 128 ? stackalloc AttackResult[pairs] : new AttackResult[pairs];
        Span<AttackResult> after = pairs <= 128 ? stackalloc AttackResult[pairs] : new AttackResult[pairs];
        double outgoing = Rate(a, b, scores.Warnings, baselineOut);
        double incoming = Rate(b, a, scores.Warnings, baselineIn);
        if (outgoing <= 0 || incoming <= 0)
        {
            scores.Warnings.Add("Excluded snapshots where one side has no measurable direct fire.");
            return;
        }

        for (int i = 0; i < own.LevelOptions.Length; i++)
        {
            var option = own.LevelOptions[i];
            if (ours[i] == PriorityRoster.Unknown || ours[i] - '0' >= option.MaxLevel) continue;
            bool affects = ourCounts.Keys.Any(unit => own.Affects(i, unit));
            bool offense = own.IsWeapon(i);
            // Keep eligible zeroes in historical averages, including armies with
            // none of the relevant units. Otherwise rare units dominate the ranking.
            double nextOut = outgoing, nextIn = incoming;
            ours[i]++;
            if (affects && offense) nextOut = Rate(a, b, scores.Warnings, after);
            if (affects && !offense) nextIn = Rate(b, a, scores.Warnings, after);
            ours[i]--;
            var impact = ArmyEfficiency.Impact(outgoing, incoming, nextOut, nextIn);
            if (!impact.HasValue)
            {
                scores.Warnings.Add("Some purchases left no measurable two-way exchange.");
                continue;
            }
            var gain = scores.Add(option, ours[i] - '0' + 1, impact.Value, frequency, affects);
            if (!affects) continue;
            gain.Volleys ??= new();
            // Each level changes just one direction of the exchange ratio.
            bool effective = offense
                ? Collect(gain.Volleys, i, a, b, false, baselineOut, after, 100 / outgoing, frequency, observed)
                : Collect(gain.Volleys, i, b, a, true, baselineIn, after, -100 / nextIn, frequency, observed);
            if (effective) gain.Effective += frequency;
        }
    }
}

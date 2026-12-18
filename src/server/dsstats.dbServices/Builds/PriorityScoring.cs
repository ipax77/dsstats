using dsstats.shared;
using dsstats.shared.UpgradeImpact;
using System.Collections.Concurrent;

namespace dsstats.dbServices.Builds;

internal sealed class PriorityScores
{
    public sealed class Gain
    {
        public int Count { get; set; }
        public double Sum { get; set; }
        public bool Relevant { get; set; }
    }

    public Dictionary<string, Gain[]> Lines { get; set; } = [];
    public HashSet<string> Warnings { get; set; } = [];
    public int Samples { get; set; }

    public void Add(UpgradeOption option, int level, double percent, int count, bool relevant)
    {
        if (!Lines.TryGetValue(option.Name, out var gains))
            Lines[option.Name] = gains = Enumerable.Range(0, option.MaxLevel).Select(_ => new Gain()).ToArray();
        var gain = gains[level - 1];
        gain.Count += count;
        gain.Sum += percent * count;
        gain.Relevant |= relevant;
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
                gains[i].Relevant |= levels[i].Relevant;
            }
        }
    }

    public UpgradePriorityResult Result(DateTime? updated, UpgradeOption[]? own = null, UpgradeOption[]? enemy = null)
    {
        var rankings = new List<UpgradeRanking>();
        foreach (var (name, gains) in Lines)
        {
            if (!gains.Any(g => g.Relevant)) continue;
            int samples = gains.Sum(g => g.Count);
            var levels = gains.Length == 1 ? Array.Empty<UpgradeGain>() : gains
                .Select((g, i) => new UpgradeGain(i + 1, g.Count == 0 ? 0 : g.Sum / g.Count, g.Count)).ToArray();
            rankings.Add(new(name, gains.Sum(g => g.Sum) / samples, samples, levels));
        }
        return new()
        {
            UpdatedUtc = updated, Snapshots = Samples,
            Rankings = rankings.OrderByDescending(r => r.Percent).ThenBy(r => r.Name, StringComparer.Ordinal).ToArray(),
            Own = own ?? [], Enemy = enemy ?? [], Warnings = Warnings.Order(StringComparer.Ordinal).ToArray()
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
    private sealed record Table(double[] Rates, string? Warning);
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
        var rates = new double[target.Shields > 0 ? 64 : 16];
        for (int i = 0; i < rates.Length; i++)
        {
            var levels = new ImpactLevels(i % 4, i / 4 % 4, i / 16);
            rates[i] = ArmyEfficiency.MineralsPerSecond(target.Cost,
                attack.Calculator!.Volleys(levels), attack.Weapon.IntervalSeconds);
        }
        return new(rates, pairs.Count > 1 ? $"Assumed {unit.Name} uses {attack.Weapon.Name} where multiple attacks apply." : null);
    }

    internal double Rate(Force attackers, Force targets, HashSet<string> warnings)
    {
        var outgoing = attackers.Roster.Profile(attackers.State);
        var incoming = targets.Roster.Profile(targets.State);
        double total = 0;
        foreach (var (a, count) in attackers.Counts)
        {
            var attacker = outgoing[a.Index];
            int weapons = attackers.Level(attackers.Roster.Lines[a.Index].Weapons);
            if (weapons > 3) continue;
            double validCount = 0, weightedRate = 0;
            foreach (var (t, targetCount) in targets.Counts)
            {
                var target = incoming[t.Index];
                var line = targets.Roster.Lines[t.Index];
                int armor = targets.Level(line.Armor);
                int shields = target.Shields > 0 ? targets.Level(line.Shields) : 0;
                if (armor > 3 || shields > 3) continue;
                var table = tables.GetOrAdd(new(attacker, a.Form, target, t.Form), Compile);
                if (table.Warning != null) warnings.Add(table.Warning);
                if (table.Rates.Length == 0) continue;
                validCount += targetCount;
                weightedRate += targetCount * table.Rates[weapons + 4 * armor + 16 * shields];
            }
            if (validCount > 0) total += count * weightedRate / validCount;
        }
        return total;
    }

    public void Score(PriorityScores scores, Dictionary<ArmyUnit, double> ourCounts,
        Dictionary<ArmyUnit, double> theirCounts, char[] ours, char[] theirs, int frequency = 1)
    {
        scores.Samples += frequency;
        if (own.Commander > Commander.Zerg || enemy.Commander > Commander.Zerg)
            scores.Warnings.Add("Commander upgrade groups are estimates. Some unit assignments are assumed.");
        if (ours.Contains(PriorityRoster.Unknown) || theirs.Contains(PriorityRoster.Unknown))
            scores.Warnings.Add("Unknown historical upgrades are omitted. Set levels in Unit Distribution to model them.");
        var a = new Force(own, ourCounts, ours);
        var b = new Force(enemy, theirCounts, theirs);
        double outgoing = Rate(a, b, scores.Warnings);
        double incoming = Rate(b, a, scores.Warnings);
        if (outgoing <= 0 || incoming <= 0)
        {
            scores.Warnings.Add("Excluded snapshots where one side has no measurable direct fire.");
            return;
        }

        for (int i = 0; i < ours.Length; i++)
        {
            if (!own.CanBuy(i, ours)) continue;
            bool affects = own.Affects(i, ourCounts.Keys);
            var (offense, defense) = own.Directions(i);
            // Keep eligible zeroes in historical averages, including armies with
            // none of the relevant units. Otherwise rare units dominate the ranking.
            ours[i]++;
            double? impact = affects ? ArmyEfficiency.Impact(outgoing, incoming,
                offense ? Rate(a, b, scores.Warnings) : outgoing,
                defense ? Rate(b, a, scores.Warnings) : incoming) : 0;
            ours[i]--;
            if (impact.HasValue) scores.Add(own.Options[i], ours[i] - '0' + 1, impact.Value, frequency, affects);
            else scores.Warnings.Add("Some purchases left no measurable two-way exchange.");
        }
    }
}

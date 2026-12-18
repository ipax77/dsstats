using dsstats.shared.UpgradeImpact;
using System.Text.Json.Serialization;

namespace dsstats.dbServices.Builds;

// The balance revision covers roster order, weapon IDs and research order. Store
// indices and bit masks in the daily totals and expand names only after merging.
internal sealed class VolleyStatistics
{
    internal readonly record struct Pair(ArmyUnit Attacker, ArmyUnit Target, bool Incoming);
    internal readonly record struct Scenario(int WeaponId, long Before, long After, ImpactLevels Levels,
        int AttackerResearch, int TargetResearch);

    private sealed class Counts
    {
        public int Comparable;
        public Dictionary<Scenario, int> Changes { get; } = [];
    }

    private readonly Dictionary<Pair, Counts> pairs = [];

    // Keep denominators even on days when no purchase changed the shot count.
    public sealed record DailyPair(
        [property: JsonPropertyName("a")] int Attacker,
        [property: JsonPropertyName("f")] string Form,
        [property: JsonPropertyName("t")] int Target,
        [property: JsonPropertyName("g")] string TargetForm,
        [property: JsonPropertyName("i")] bool Incoming,
        [property: JsonPropertyName("n")] int Comparable,
        [property: JsonPropertyName("c")] DailyChange[] Changes);
    public sealed record DailyChange(
        [property: JsonPropertyName("id")] int Weapon,
        [property: JsonPropertyName("b")] long Before,
        [property: JsonPropertyName("e")] long After,
        [property: JsonPropertyName("w")] int Weapons,
        [property: JsonPropertyName("a")] int Armor,
        [property: JsonPropertyName("s")] int Shields,
        [property: JsonPropertyName("r")] int AttackerResearch,
        [property: JsonPropertyName("d")] int TargetResearch,
        [property: JsonPropertyName("n")] int Count);

    [JsonPropertyName("Pairs")]
    public DailyPair[] Daily
    {
        get => pairs.Select(p => new DailyPair(p.Key.Attacker.Index, p.Key.Attacker.Form,
            p.Key.Target.Index, p.Key.Target.Form, p.Key.Incoming, p.Value.Comparable,
            p.Value.Changes.Select(c => new DailyChange(c.Key.WeaponId, c.Key.Before, c.Key.After,
                c.Key.Levels.Weapons, c.Key.Levels.Armor, c.Key.Levels.Shields,
                c.Key.AttackerResearch, c.Key.TargetResearch, c.Value)).ToArray())).ToArray();
        init
        {
            foreach (var row in value)
            {
                var counts = new Counts { Comparable = row.Comparable };
                pairs.Add(new(new(row.Attacker, row.Form), new(row.Target, row.TargetForm), row.Incoming), counts);
                foreach (var c in row.Changes)
                    counts.Changes.Add(new(c.Weapon, c.Before, c.After, new(c.Weapons, c.Armor, c.Shields),
                        c.AttackerResearch, c.TargetResearch), c.Count);
            }
        }
    }

    public void Add(Pair pair, int weight, Scenario? change)
    {
        if (!pairs.TryGetValue(pair, out var counts)) pairs[pair] = counts = new();
        counts.Comparable += weight;
        if (change is { } key)
            counts.Changes[key] = counts.Changes.GetValueOrDefault(key) + weight;
    }

    public void Merge(VolleyStatistics other)
    {
        foreach (var (pair, source) in other.pairs)
        {
            if (!pairs.TryGetValue(pair, out var target)) pairs[pair] = source;
            else
            {
                target.Comparable += source.Comparable;
                foreach (var (key, weight) in source.Changes)
                    target.Changes[key] = target.Changes.GetValueOrDefault(key) + weight;
            }
        }
    }

    public UpgradeVolleyChange[] Results(PriorityRoster own, PriorityRoster enemy, ImpactAxis? axis)
    {
        List<UpgradeVolleyChange> results = [];
        foreach (var (pair, counts) in pairs)
        {
            var (attackers, targets) = pair.Incoming ? (enemy, own) : (own, enemy);
            var unit = attackers.Units[pair.Attacker.Index];
            var target = targets.Units[pair.Target.Index];
            foreach (var group in counts.Changes.GroupBy(x => (x.Key.WeaponId, x.Key.Before, x.Key.After)))
            {
                var (id, before, after) = group.Key;
                var weapon = unit.Weapons.First(w => w.Id == id);
                var conditions = group.OrderByDescending(c => c.Value)
                    .ThenBy(c => c.Key.Levels.Weapons).ThenBy(c => c.Key.Levels.Armor)
                    .ThenBy(c => c.Key.Levels.Shields).ThenBy(c => c.Key.AttackerResearch).ThenBy(c => c.Key.TargetResearch)
                    .Select(c => new VolleyCondition(c.Key.Levels,
                        attackers.Settings(pair.Attacker.Index, c.Key.AttackerResearch),
                        targets.Settings(pair.Target.Index, c.Key.TargetResearch), c.Value)).ToArray();
                results.Add(new(unit.Id, unit.Name, pair.Attacker.Form, target.Id, target.Name,
                    pair.Target.Form, target.Shields > 0, id, weapon.Name, pair.Incoming, axis, before, after,
                    group.Sum(c => c.Value), counts.Comparable, conditions));
            }
        }
        return results.OrderByDescending(r => r.Changed).ThenBy(r => r.Incoming)
            .ThenBy(r => r.AttackerId).ThenBy(r => r.Form, StringComparer.Ordinal)
            .ThenBy(r => r.TargetId).ThenBy(r => r.TargetForm, StringComparer.Ordinal)
            .ThenBy(r => r.WeaponId).ThenBy(r => r.Before).ThenBy(r => r.After).ToArray();
    }
}

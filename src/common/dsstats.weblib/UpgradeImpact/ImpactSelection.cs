using dsstats.shared;
using dsstats.shared.UpgradeImpact;
using System.Text.Json;

namespace dsstats.weblib.UpgradeImpact;

public sealed record ImpactSelection(int Attacker, int Weapon, int Target, string Form, string TargetForm,
    ImpactAxis Axis, ImpactLevels Levels, long Before, long After,
    Dictionary<string, bool> Attack, Dictionary<string, bool> Defense)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public (int Attacker, int Weapon, int Target) Key => (Attacker, Weapon, Target);

    public static string Matchup(Commander attacker, Commander defender) =>
        $"te/upgrade-impact?attacker={attacker}&defender={defender}";

    public static string Comparison(Commander own, Commander enemy, UpgradeVolleyChange row, VolleyCondition condition)
    {
        var url = row.Incoming ? Matchup(enemy, own) : Matchup(own, enemy);
        if (row.Axis is not { } axis) return url;
        var selection = new ImpactSelection(row.AttackerId, row.WeaponId, row.TargetId, row.Form,
            row.TargetForm, axis, condition.Levels, row.Before, row.After,
            condition.AttackerResearch.ToDictionary(r => r.Id, r => r.Enabled),
            condition.TargetResearch.ToDictionary(r => r.Id, r => r.Enabled));
        return url + "&compare=" + Uri.EscapeDataString(JsonSerializer.Serialize(selection));
    }

    // Treat a link as a temporary scenario. A stale roster or changed balance
    // must not silently open a different comparison under the same label.
    public static ImpactSelection? Open(string value, List<ImpactUnit> attackers, List<ImpactUnit> defenders,
        out ImpactArmy? attack, out ImpactArmy? defense)
    {
        attack = defense = null;
        if (value.Length > 4096) return null;
        ImpactSelection? selection;
        try { selection = JsonSerializer.Deserialize<ImpactSelection>(value); }
        catch (JsonException) { return null; }
        if (selection is not { Attack: not null, Defense: not null } s || !Enum.IsDefined(s.Axis)
            || s.Levels is { Weapons: < 0 or > 3 } or { Armor: < 0 or > 3 } or { Shields: < 0 or > 3 }
            || s.Levels[s.Axis] >= 3 || s.Form is null || s.TargetForm is null) return null;

        var a = new ImpactArmy(attackers, new(s.Attack));
        var b = new ImpactArmy(defenders, new(s.Defense));
        var unit = a.Units.FirstOrDefault(u => u.Id == s.Attacker);
        var target = b.Units.FirstOrDefault(u => u.Id == s.Target);
        if (unit == null || target == null || ((s.Axis == ImpactAxis.Shields || s.Levels.Shields > 0) && target.Shields == 0)
            || !Matches(a, unit, s.Attack) || !Matches(b, target, s.Defense)) return null;

        if (s.TargetForm is "Assault mode" or "Fighter mode")
        {
            if (!target.Name.Contains("Viking", StringComparison.Ordinal)) return null;
            var movement = s.TargetForm == "Assault mode" ? WeaponTarget.Ground : WeaponTarget.Air;
            defenders = defenders.Select(u => u.Id == s.Target ? u with { Movement = movement } : u).ToList();
            b = new ImpactArmy(defenders, new(s.Defense));
        }
        else if (s.TargetForm != "" && !(s.TargetForm == "Siege mode" && target.Name.Contains("Siege Tank")))
            return null;

        var pair = ImpactMatchup.Create([unit], b.Units).FirstOrDefault(p => p.Key == s.Key);
        if (pair?.Calculator is not { } calculator || (s.Form != "" && s.Form != pair.Form)
            || calculator.Volleys(s.Levels) != s.Before
            || calculator.Volleys(s.Levels.Set(s.Axis, s.Levels[s.Axis] + 1)) != s.After) return null;
        attack = a;
        defense = b;
        return s;
    }

    private static bool Matches(ImpactArmy army, ImpactUnit unit, Dictionary<string, bool> settings)
    {
        var relevant = army.Research.Where(r => r.Effects.Any(e => e.Unit == unit.Name)).ToArray();
        return relevant.Length == settings.Count &&
            relevant.All(r => settings.TryGetValue(r.Id, out bool enabled) && army.Enabled(r) == enabled);
    }
}

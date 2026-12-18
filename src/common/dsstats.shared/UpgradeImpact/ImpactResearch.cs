using System.Text.Json;
using System.Text.Json.Serialization;

namespace dsstats.shared.UpgradeImpact;

// A purchase can affect several units. Only its stable Id is saved with the player's army.
public sealed record ImpactResearch(string Id, string Name, string Description, bool DefaultEnabled,
    ImpactEffect[] Effects, string? Requires = null, bool ActiveAbility = false)
{
    private static readonly Dictionary<Commander, ImpactResearch[]> Catalog = Load();

    private static Dictionary<Commander, ImpactResearch[]> Load()
    {
        using var stream = typeof(ImpactResearch).Assembly.GetManifestResourceStream("research-v1.json")!;
        return JsonSerializer.Deserialize<Dictionary<Commander, ImpactResearch[]>>(stream, new JsonSerializerOptions
        {
            Converters = { new JsonStringEnumConverter() },
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        })!;
    }

    public static ImpactResearch[] Available(IReadOnlyList<ImpactUnit> roster)
    {
        if (roster.Count == 0 || !Catalog.TryGetValue(roster[0].Commander, out var research)) return [];
        var names = roster.SelectMany(u => u.UpgradeNames).ToHashSet(StringComparer.Ordinal);
        return research.Where(r => names.Contains(r.Name) && r.Effects.All(e => roster.Any(e.Matches)))
            .OrderBy(r => r.ActiveAbility).ThenBy(r => r.Name, StringComparer.Ordinal).ToArray();
    }
}

public sealed record ImpactEffect(string Unit)
{
    public decimal Life { get; init; }
    public int Armor { get; init; }
    public int Shields { get; init; }
    public int ShieldArmor { get; init; }
    public int ArmorBelowHalf { get; init; }
    public int DamageCap { get; init; }
    public int DamageReductionPercent { get; init; }
    public int AttackSpeedPercent { get; init; }
    public string? Weapon { get; init; }
    public DsUnitType Against { get; init; }
    public int Damage { get; init; }
    public int Scaling { get; init; }
    public int BonusDamage { get; init; }
    public int Multiplier { get; init; } = 1;
    public int ExtraHit { get; init; }
    public bool ExtraIgnoresArmor { get; init; }
    public bool Unlock { get; init; }
    public bool OnlyWeapon { get; init; }
    public WeaponTarget Targets { get; init; }

    // Fail closed if a subsequent balance update already includes the bonus.
    public int? BaseLife { get; init; }
    public int? BaseArmor { get; init; }
    public int? BaseShields { get; init; }
    public int? BaseShieldArmor { get; init; }
    public int? BaseDamage { get; init; }
    public int? BaseBonus { get; init; }

    public bool Matches(ImpactUnit unit) =>
        Unit == unit.Name &&
        (BaseLife is null || unit.Life == BaseLife) &&
        (BaseArmor is null || unit.Armor == BaseArmor) &&
        (BaseShields is null || unit.Shields == BaseShields) &&
        (BaseShieldArmor is null || unit.ShieldArmor == BaseShieldArmor) &&
        (Weapon is null || unit.Weapons.Any(w => w.Name == Weapon &&
            (BaseDamage is null || w.Damage == BaseDamage) &&
            (Against == DsUnitType.None || w.Bonuses.FirstOrDefault(b => b.Attributes == Against)?.Damage == BaseBonus)));
}

public sealed class ImpactArmy
{
    private readonly IReadOnlyList<ImpactUnit> roster;
    private readonly Dictionary<string, bool> overrides;
    public ImpactResearch[] Research { get; }
    public IReadOnlyList<ImpactUnit> Units { get; private set; } = [];

    public ImpactArmy(IReadOnlyList<ImpactUnit> roster, Dictionary<string, bool> overrides)
    {
        this.roster = roster;
        this.overrides = overrides;
        Research = ImpactResearch.Available(roster);
        Recalculate();
    }

    public bool CanSelect(ImpactResearch item) => item.Requires is null ||
        Research.Any(r => r.Id == item.Requires && overrides.GetValueOrDefault(r.Id, r.DefaultEnabled));

    public bool Enabled(ImpactResearch item) => CanSelect(item) &&
        overrides.GetValueOrDefault(item.Id, item.DefaultEnabled);

    public void Set(ImpactResearch item, bool enabled)
    {
        if (!CanSelect(item)) return;
        if (enabled == item.DefaultEnabled) overrides.Remove(item.Id);
        else overrides[item.Id] = enabled;
        if (!enabled)
            foreach (var dependent in Research.Where(r => r.Requires == item.Id))
                overrides.Remove(dependent.Id);
        Recalculate();
    }

    public void Reset()
    {
        overrides.Clear();
        Recalculate();
    }

    private void Recalculate()
    {
        var effects = Research.SelectMany(r => r.Effects.Select(e => (Effect: e, Active: Enabled(r))))
            .ToLookup(x => x.Effect.Unit);
        Units = roster.Select(original =>
        {
            var unit = original;
            foreach (var (effect, active) in effects[original.Name])
            {
                if (!effect.Matches(original)) continue;
                if (!active)
                {
                    if (effect.Unlock)
                        unit = unit with { Weapons = unit.Weapons.Where(w => w.Name != effect.Weapon).ToList() };
                    continue;
                }
                unit = unit with
                {
                    Life = unit.Life + effect.Life,
                    Armor = unit.Armor + effect.Armor,
                    Shields = unit.Shields + effect.Shields,
                    ShieldArmor = unit.ShieldArmor + effect.ShieldArmor,
                    ArmorBelowHalf = unit.ArmorBelowHalf + effect.ArmorBelowHalf,
                    DamageCap = unit.DamageCap + effect.DamageCap,
                    DamageReductionPercent = unit.DamageReductionPercent + effect.DamageReductionPercent
                };
                if (effect.AttackSpeedPercent > 0)
                    unit = unit with
                    {
                        Weapons = unit.Weapons.Select(w => w with
                        {
                            IntervalSeconds = w.IntervalSeconds * 100 / (100 + effect.AttackSpeedPercent)
                        }).ToList()
                    };
                if (effect.Weapon != null)
                    unit = unit with
                    {
                        Weapons = unit.Weapons.Where(w => !effect.OnlyWeapon || w.Name == effect.Weapon)
                            .Select(w => w.Name != effect.Weapon ? w : w with
                            {
                                Targets = effect.Targets == WeaponTarget.None ? w.Targets : effect.Targets,
                                Research = [.. w.Research, effect]
                            }).ToList()
                    };
            }
            return unit;
        }).ToList();
    }
}

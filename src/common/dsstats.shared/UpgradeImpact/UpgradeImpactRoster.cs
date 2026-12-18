namespace dsstats.shared.UpgradeImpact;

public sealed record UpgradeImpactRequest(Commander Attacker, Commander Defender)
{
    public static bool IsSelectable(Commander commander) =>
        Enum.IsDefined(commander) && commander is not (Commander.None or Commander.Random);
}

// A mirror matchup only needs one copy of the roster.
public sealed record ImpactUnit(int Id, Commander Commander, string Name, decimal Life, int Armor,
    int Shields, int ShieldArmor, DsUnitType Attributes, WeaponTarget Movement, List<ImpactWeapon> Weapons)
{
    public List<string> UpgradeNames { get; init; } = [];
    public int Cost { get; init; }
    public int ArmorBelowHalf { get; init; }
    public int DamageCap { get; init; }
    public int DamageReductionPercent { get; init; }

    // The catalog combines both Viking forms. Other units (e.g. Liberators)
    // also have a Fighter mode but do not switch between ground and air.
    public WeaponTarget? VikingMovement(string? form)
    {
        if (Name is not ("Viking" or "Deimos Viking" or "Sky Fury")) return null;
        return form switch
        {
            "Assault mode" => WeaponTarget.Ground,
            "Fighter mode" => WeaponTarget.Air,
            _ => null
        };
    }
}

public sealed record ImpactWeapon(int Id, string Name, int Hits, WeaponTarget Targets,
    int Damage, int Scaling, List<ImpactBonus> Bonuses)
{
    // DsWeapon.AttackSpeed stores seconds per volley. Zero means timing is unavailable.
    public decimal IntervalSeconds { get; init; }
    public ImpactEffect[] Research { get; init; } = [];
}

public sealed record ImpactBonus(DsUnitType Attributes, int Damage, int Scaling);

namespace dsstats.shared.UpgradeImpact;

public sealed record UpgradeImpactRequest(Commander Attacker, Commander Defender)
{
    public static bool IsSelectable(Commander commander) =>
        Enum.IsDefined(commander) && commander is not (Commander.None or Commander.Random);
}

// A mirror matchup only needs one copy of the roster.
public sealed record ImpactUnit(int Id, Commander Commander, string Name, int Life, int Armor,
    int Shields, int ShieldArmor, DsUnitType Attributes, WeaponTarget Movement, List<ImpactWeapon> Weapons);

public sealed record ImpactWeapon(int Id, string Name, int Hits, WeaponTarget Targets,
    int Damage, int Scaling, List<ImpactBonus> Bonuses);

public sealed record ImpactBonus(DsUnitType Attributes, int Damage, int Scaling);

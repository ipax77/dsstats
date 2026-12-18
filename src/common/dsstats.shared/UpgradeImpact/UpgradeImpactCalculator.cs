namespace dsstats.shared.UpgradeImpact;

public enum ImpactAxis { Weapons, Armor, Shields }

public readonly record struct ImpactLevels(int Weapons, int Armor, int Shields)
{
    public int this[ImpactAxis axis] => axis switch
    {
        ImpactAxis.Weapons => Weapons,
        ImpactAxis.Armor => Armor,
        ImpactAxis.Shields => Shields,
        _ => throw new ArgumentOutOfRangeException(nameof(axis))
    };

    public ImpactLevels Set(ImpactAxis axis, int level) => axis switch
    {
        ImpactAxis.Weapons => this with { Weapons = level },
        ImpactAxis.Armor => this with { Armor = level },
        ImpactAxis.Shields => this with { Shields = level },
        _ => throw new ArgumentOutOfRangeException(nameof(axis))
    };
}

// Resolve the weapon against one target once, then evaluate any slice of the same three levels.
public sealed record UpgradeImpactCalculator(int Damage, int Scaling, int Hits, int ShieldBonus,
    int Life, int Armor, int Shields, int ShieldArmor)
{
    public static (UpgradeImpactCalculator? Calculator, string? Reason) Resolve(ImpactWeapon weapon, ImpactUnit target)
    {
        const WeaponTarget both = WeaponTarget.Ground | WeaponTarget.Air;
        if ((weapon.Targets & ~both) != 0 || (target.Movement & ~both) != 0 ||
            (weapon.Targets & target.Movement) == 0)
            return (null, "Unknown or incompatible target type.");
        if (target.Life <= 0 || target.Shields < 0 || target.Armor < 0 || target.ShieldArmor < 0)
            return (null, "Missing health or defense data.");
        if (weapon.Hits <= 0 || weapon.Damage <= 0 || weapon.Scaling < 0)
            return (null, "Missing hit count, damage or scaling.");
        if (weapon.Bonuses.Count > 0 && target.Attributes == DsUnitType.None)
            return (null, "Unknown target attributes.");

        // DsWeapon bonuses are totals for that attribute, including the base damage and scaling.
        ImpactBonus? bonus = null;
        foreach (var candidate in weapon.Bonuses)
        {
            if (candidate.Attributes == DsUnitType.None)
                return (null, "Unknown bonus condition.");
            if ((candidate.Attributes & target.Attributes) == 0) continue;
            if (bonus != null || candidate.Damage <= 0 || candidate.Scaling < 0)
                return (null, "Ambiguous or incomplete attribute bonus.");
            bonus = candidate;
        }

        // StandardUnitDetails encodes the Sentry's shield-only bonus in the weapon name.
        int shieldBonus = weapon.Name == "Disruption Beam (+4 vs shields)" ? 4 : 0;
        return (new(bonus?.Damage ?? weapon.Damage, bonus?.Scaling ?? weapon.Scaling, weapon.Hits,
            shieldBonus, target.Life, target.Armor, target.Shields, target.ShieldArmor), null);
    }

    public long Volleys(ImpactLevels levels)
    {
        if (levels.Weapons is < 0 or > 3 || levels.Armor is < 0 or > 3 || levels.Shields is < 0 or > 3)
            throw new ArgumentOutOfRangeException(nameof(levels));

        // Count half points to keep the 0.5 minimum exact. Armor is applied to each hit.
        long damage = 2L * (Damage + (long)Scaling * levels.Weapons);
        long armor = 2L * (Armor + (long)levels.Armor);
        long life = 2L * Life;
        long hits = 0;
        if (Shields > 0)
        {
            long shieldHit = Math.Max(1, damage + 2L * (ShieldBonus - (long)ShieldArmor - levels.Shields));
            hits = RoundUp(2L * Shields, shieldHit);
            long excess = hits * shieldHit - 2L * Shields;
            // Exact depletion costs the entire hit. Only excess can reach health.
            if (excess > 0)
                life -= Math.Max(1, excess - 2L * ShieldBonus - armor);
        }
        if (life > 0)
            hits += RoundUp(life, Math.Max(1, damage - armor));
        return RoundUp(hits, Hits);
    }

    private static long RoundUp(long value, long divisor) => 1 + (value - 1) / divisor;
}

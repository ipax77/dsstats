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
    decimal Life, int Armor, int Shields, int ShieldArmor)
{
    public int ArmorBelowHalf { get; init; }
    public int DamageCap { get; init; }
    public int DamageReductionPercent { get; init; }
    public int ExtraHit { get; init; }
    public bool ExtraIgnoresArmor { get; init; }
    public bool IgnoresArmor { get; init; }

    public static (UpgradeImpactCalculator? Calculator, string? Reason) Resolve(ImpactWeapon weapon, ImpactUnit target)
    {
        const WeaponTarget both = WeaponTarget.Ground | WeaponTarget.Air;
        if ((weapon.Targets & ~both) != 0 || (target.Movement & ~both) != 0 ||
            (weapon.Targets & target.Movement) == 0)
            return (null, "Unknown or incompatible target type.");
        if (target.Life <= 0 || target.Shields < 0 || target.Armor < 0 || target.ShieldArmor < 0 ||
            target.DamageReductionPercent is < 0 or >= 100)
            return (null, "Missing health or defense data.");
        if (weapon.Hits <= 0 || weapon.Damage <= 0 || weapon.Scaling < 0)
            return (null, "Missing hit count, damage or scaling.");
        if (target.Attributes == DsUnitType.None &&
            (weapon.Bonuses.Count > 0 || weapon.Research.Any(e => e.Against != DsUnitType.None)))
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
        int damage = bonus?.Damage ?? weapon.Damage;
        int scaling = bonus?.Scaling ?? weapon.Scaling;
        int extraHit = 0;
        bool extraIgnoresArmor = false;
        foreach (var effect in weapon.Research)
        {
            bool matches = effect.Against == DsUnitType.None || (target.Attributes & effect.Against) != 0;
            damage += effect.Damage;
            scaling += effect.Scaling;
            if (!matches) continue;
            damage = damage * effect.Multiplier + effect.BonusDamage;
            scaling *= effect.Multiplier;
            if (effect.ExtraHit > 0)
            {
                extraHit = effect.ExtraHit;
                extraIgnoresArmor = effect.ExtraIgnoresArmor;
            }
        }
        return (new(damage, scaling, weapon.Hits, shieldBonus, target.Life, target.Armor,
            target.Shields, target.ShieldArmor)
        {
            ArmorBelowHalf = target.ArmorBelowHalf,
            DamageCap = target.DamageCap,
            DamageReductionPercent = target.DamageReductionPercent,
            ExtraHit = extraHit,
            ExtraIgnoresArmor = extraIgnoresArmor,
            IgnoresArmor = weapon.Name == "Ventorini Beam"
        }, null);
    }

    public long Volleys(ImpactLevels levels)
    {
        if (levels.Weapons is < 0 or > 3 || levels.Armor is < 0 or > 3 || levels.Shields is < 0 or > 3)
            throw new ArgumentOutOfRangeException(nameof(levels));

        // Count half points to keep the 0.5 minimum exact. Armor is applied to each hit.
        long damage = 2L * (Damage + (long)Scaling * levels.Weapons);
        long armor = IgnoresArmor ? 0 : 2L * (Armor + (long)levels.Armor);
        int shieldArmor = IgnoresArmor ? 0 : ShieldArmor + levels.Shields;
        if (ExtraHit > 0 || ArmorBelowHalf > 0 || DamageReductionPercent > 0 || DamageCap > 0)
            return SequentialVolleys(damage / 2, armor / 2, shieldArmor);

        long life = (long)decimal.Ceiling(2 * Life);
        long hits = 0;
        if (Shields > 0)
        {
            long shieldHit = Math.Max(1, damage + 2L * (ShieldBonus - (long)shieldArmor));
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

    // A separate damage event or a defense that changes mid-fight cannot use the constant-hit shortcut.
    private long SequentialVolleys(long damage, long armor, int shieldArmor)
    {
        decimal life = Life, shields = Shields;
        long hits = 0;
        while (life > 0)
        {
            hits++;
            ApplyHit(ref life, ref shields, damage, armor, shieldArmor);
        }
        return RoundUp(hits, Hits);
    }

    // Measure one full volley against starting defenses, including any overkill.
    public decimal PotentialDamage(ImpactLevels levels)
    {
        decimal life = Life, shields = Shields;
        long damage = Damage + (long)Scaling * levels.Weapons;
        for (int i = 0; i < Hits; i++)
            ApplyHit(ref life, ref shields, damage, Armor + (long)levels.Armor, ShieldArmor + levels.Shields);
        return Life - life + Shields - shields;
    }

    private void ApplyHit(ref decimal life, ref decimal shields, long damage, long armor, int shieldArmor)
    {
        if (ExtraHit > 0)
            Deal(ref life, ref shields, ExtraHit, ExtraIgnoresArmor, 0, armor, shieldArmor);
        Deal(ref life, ref shields, damage, IgnoresArmor, ShieldBonus, armor, shieldArmor);
    }

    private void Deal(ref decimal life, ref decimal shields, decimal amount, bool bypassArmor,
        int shieldBonus, long armor, int shieldArmor)
    {
        if (shields > 0)
        {
            var dealt = Math.Max(0.5m, amount + shieldBonus - (bypassArmor ? 0 : shieldArmor));
            amount = dealt - shields;
            shields = Math.Max(0, shields - dealt);
            if (amount <= 0) return;
            amount -= shieldBonus;
        }
        if (!bypassArmor) amount -= armor + (life * 2 < Life ? ArmorBelowHalf : 0);
        amount = Math.Max(0.5m, amount) * (100 - DamageReductionPercent) / 100;
        life -= DamageCap > 0 ? Math.Min(amount, DamageCap) : amount;
    }

    private static long RoundUp(long value, long divisor) => 1 + (value - 1) / divisor;
}

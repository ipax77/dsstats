namespace dsstats.shared.UpgradeImpact;

public sealed record CombatImpact(long Before, long After, decimal? SecondsBefore, decimal? SecondsAfter,
    decimal? ExtraAttacks, decimal? ExtraDamage)
{
    public decimal? ExtraSurvival => SecondsAfter - SecondsBefore;

    public static CombatImpact Compare(ImpactMatchup incoming, ImpactMatchup? outgoing,
        ImpactAxis defense, ImpactLevels incomingLevels, ImpactLevels outgoingLevels)
    {
        if (defense is not (ImpactAxis.Armor or ImpactAxis.Shields))
            throw new ArgumentOutOfRangeException(nameof(defense));
        var calculator = incoming.Calculator ?? throw new ArgumentException("Unsupported attack.", nameof(incoming));
        long before = calculator.Volleys(incomingLevels);
        long after = calculator.Volleys(incomingLevels.Set(defense, incomingLevels[defense] + 1));
        decimal? interval = incoming.Weapon.IntervalSeconds > 0 ? incoming.Weapon.IntervalSeconds : null;

        // The first volley hits at t = 0. Fractional attacks assume continuous fire with unknown attack phase.
        decimal? attacks = outgoing is { Calculator: not null, Weapon.IntervalSeconds: > 0 }
            ? (after - before) * interval / outgoing.Weapon.IntervalSeconds : null;
        return new(before, after, (before - 1) * interval, (after - 1) * interval,
            attacks, attacks * outgoing?.Calculator?.PotentialDamage(outgoingLevels));
    }
}

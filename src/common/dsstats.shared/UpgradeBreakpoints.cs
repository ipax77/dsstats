namespace dsstats.shared;

public enum UpgradeDirection { Weapons, Armor }
public enum BreakpointEvidence { Verified, LimitedData, NeedsReview }
public enum UpgradePriority { Unranked, Situational, Medium, High }

public sealed record UpgradeBreakpointRequest(BuildsRequest Builds, UpgradeDirection Direction, int EnemyLevel)
{
    public static bool Supports(Commander own, Commander enemy) =>
        (own, enemy) is (Commander.Horner, Commander.Nova) or (Commander.Nova, Commander.Horner);
}

public sealed record BalanceRevision(string Balance, string Rules, string Review, DateOnly ReviewedOn,
    string Source, DateOnly? EffectiveFrom, DateOnly? EffectiveUntil, string? ReviewReason, DateOnly? ValidatedFrom);

public sealed class UpgradeBreakpointResponse
{
    public BalanceRevision? Revision { get; init; }
    public string ReplayPeriod { get; init; } = "";
    public bool Historical { get; init; }
    public int EligiblePairs { get; init; }
    public int DistinctReplays { get; init; }
    public BreakpointThresholds Thresholds { get; init; } = new();
    public string Assumptions { get; init; } = "";
    public List<UpgradeMatchup> Matchups { get; init; } = [];
    public List<string> Exclusions { get; init; } = [];
}

public sealed record UpgradeMatchup(
    string OwnRaw, string EnemyRaw, string OwnName, string EnemyName, string Weapon, string Form,
    string UpgradeLine, string EnemyLine, string? Prerequisite, int? PrerequisiteCost, int? ResearchedPairs,
    int TargetLife, int BaseArmor, int Hits, int PairCount, int ReplayCount, double Exposure,
    double MineralShare, BreakpointEvidence Evidence, string EvidenceReason,
    IReadOnlyList<VolleyLevel> Levels, IReadOnlyList<VolleyChange> Changes);

public sealed record VolleyLevel(int Level, int Damage, int Armor, int DamagePerHit, int Volleys);
public sealed record VolleyChange(int Level, double Improvement, double Score, UpgradePriority Priority,
    int? IncrementalCost, int? CumulativeCost);

public sealed record BreakpointThresholds(int MinimumReplays = 10, double HighExposure = .20,
    double HighImprovement = .25, double MediumExposure = .10, double MediumImprovement = .10);

public sealed record AttackProfile(int Damage, int? Scaling, int Hits, WeaponTarget Targets,
    int Life, int Armor, WeaponTarget Movement, int Shields = 0, bool IgnoresArmor = false);

public static class VolleyCalculator
{
    public const string Rules = "direct-hit-v1";

    // Inputs are totals per hit for one resolved form and attribute profile.
    public static (VolleyLevel[] Levels, string? Exclusion) Calculate(
        AttackProfile attack, UpgradeDirection direction, int enemyLevel)
    {
        if (enemyLevel is < 0 or > 3 || !Enum.IsDefined(direction))
            return ([], "Choose a direction and an enemy level from +0 to +3.");
        if (attack.Movement is not (WeaponTarget.Air or WeaponTarget.Ground)
            || (attack.Targets & attack.Movement) == 0
            || (attack.Targets & ~(WeaponTarget.Ground | WeaponTarget.Air)) != 0)
            return ([], "Unknown or incompatible target or movement.");
        if (attack.Shields != 0 || attack.Armor < 0 || attack.Life <= 0)
            return ([], "Unsupported defenses or missing HP.");
        if (attack.Hits <= 0 || attack.Damage <= 0 || attack.Scaling is null or < 0)
            return ([], "Missing damage, hit count or scaling.");

        var levels = new VolleyLevel[4];
        for (int level = 0; level <= 3; level++)
        {
            int weapons = direction == UpgradeDirection.Weapons ? level : enemyLevel;
            int plating = direction == UpgradeDirection.Armor ? level : enemyLevel;
            long damage = attack.Damage + (long)weapons * attack.Scaling.Value;
            long armor = attack.IgnoresArmor ? 0 : (long)attack.Armor + plating;
            if (damage > int.MaxValue || damage <= armor)
                return ([], "Invalid damage or unverified minimum damage rule.");
            long hit = damage - armor;
            int volleys = (int)(1 + (attack.Life - 1) / (hit * attack.Hits));
            levels[level] = new(level, (int)damage, (int)armor, (int)hit, volleys);
        }
        return (levels, null);
    }

    public static VolleyChange[] Compare(VolleyLevel[] levels, UpgradeDirection direction,
        double exposure, BreakpointEvidence evidence, BreakpointThresholds thresholds, int[]? verifiedCosts = null)
    {
        var changes = new VolleyChange[3];
        for (int level = 1; level <= 3; level++)
        {
            int previous = levels[level - 1].Volleys;
            double change = (levels[level].Volleys - previous) / (double)previous;
            if (direction == UpgradeDirection.Weapons) change = -change;
            var priority = UpgradePriority.Unranked;
            if (change > 0 && evidence == BreakpointEvidence.Verified)
            {
                priority = exposure >= thresholds.HighExposure && change >= thresholds.HighImprovement
                    ? UpgradePriority.High
                    : exposure >= thresholds.MediumExposure && change >= thresholds.MediumImprovement
                        ? UpgradePriority.Medium : UpgradePriority.Situational;
            }
            changes[level - 1] = new(level, change, change * exposure, priority,
                verifiedCosts?[level - 1], verifiedCosts?.Take(level).Sum());
        }
        return changes;
    }
}

namespace dsstats.shared.UpgradeImpact;

public sealed record UpgradePriorityRequest(BuildsRequest Builds, bool Distribution = false)
{
    // An absent entry uses the observed level in each paired snapshot.
    public Dictionary<string, int> Own { get; init; } = [];
    public Dictionary<string, int> Enemy { get; init; } = [];

    public bool IsValid() => Builds != null && UpgradeImpactRequest.IsSelectable(Builds.Interest)
        && UpgradeImpactRequest.IsSelectable(Builds.Versus) && Enum.IsDefined(Builds.RatingType)
        && (!Distribution || Builds.Breakpoint is >= Breakpoint.Min5 and <= Breakpoint.All)
        && Valid(Own) && Valid(Enemy);

    private static bool Valid(Dictionary<string, int>? levels) =>
        levels is { Count: <= 64 } && levels.All(p => p.Key.Length <= 100 && p.Value is >= 0 and <= 3);
}

public sealed record UpgradeOption(string Name, int MaxLevel, bool ActiveAbility = false, bool ManualOnly = false);
public sealed record VolleyResearch(string Id, string Name, bool Enabled);
public sealed record VolleyCondition(ImpactLevels Levels, VolleyResearch[] AttackerResearch,
    VolleyResearch[] TargetResearch, int Samples);
public sealed record UpgradeVolleyChange(int AttackerId, string Attacker, string Form, int TargetId, string Target,
    string TargetForm, bool HasShields, int WeaponId, string Weapon, bool Incoming, ImpactAxis? Axis,
    long Before, long After, int Changed, int Comparable, VolleyCondition[] Conditions);

public sealed record UpgradeContribution(int AttackerId, string Attacker, int TargetId, string Target,
    bool Incoming, double Points);

public sealed record UpgradeGain(int Level, double Percent, int Samples, int Relevant, int Effective)
{
    public UpgradeContribution[] Contributions { get; init; } = [];
    public UpgradeVolleyChange[] Changes { get; init; } = [];
}
public sealed record UpgradeRanking(string Name, double Percent, int Samples, UpgradeGain[] Levels,
    int Relevant, int Effective)
{
    public UpgradeContribution[] Contributions { get; init; } = [];
    public UpgradeVolleyChange[] Changes { get; init; } = [];
}

public enum UpgradePriorityStatus { Ready, AwaitingActivation, Refreshing }

public sealed record UpgradePriorityResult
{
    public UpgradePriorityStatus Status { get; init; }
    public UpgradeRanking[] Rankings { get; init; } = [];
    public UpgradeOption[] Own { get; init; } = [];
    public UpgradeOption[] Enemy { get; init; } = [];
    public string[] Warnings { get; init; } = [];
    public int Snapshots { get; init; }
    public DateTime? UpdatedUtc { get; init; }
}

// The first volley occurs at t=0 in CombatImpact. Sustained fire consumes one full
// interval per volley, including the last volley before moving on to another target.
public static class ArmyEfficiency
{
    public static double MineralsPerSecond(int cost, long volleys, decimal interval) =>
        cost > 0 && volleys > 0 && interval > 0 ? cost / (volleys * (double)interval) : 0;

    public static double? Impact(double outgoing, double incoming, double afterOutgoing, double afterIncoming) =>
        outgoing > 0 && incoming > 0 && afterOutgoing > 0 && afterIncoming > 0
            ? ((afterOutgoing / outgoing) * (incoming / afterIncoming) - 1) * 100
            : null;
}

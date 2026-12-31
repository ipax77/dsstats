namespace dsstats.shared;

public sealed record BrawlInterval(double Low, double High);
public sealed record BrawlPeriod(DateTime First, DateTime Last);

public sealed record BrawlTiming(double? FirstSeconds, double? LastSeconds, BrawlSample Early, BrawlSample Late)
{
    public const int EarlySeconds = 60;
}

public sealed record BrawlEstimate(BrawlSample Sample, BrawlInterval? GainInterval,
    double? EqualPlayerGain, double? WithoutTopGain, BrawlTiming Timing,
    BrawlSample Matched, BrawlSample Reference, int MatchedContexts, double? Difference,
    BrawlInterval? DifferenceInterval, double? EqualPlayerDifference, double? WithoutTopDifference,
    bool Unstable);

public sealed record BrawlStack(int Copies, BrawlEstimate Estimate, Dictionary<BrawlAura, int> OtherPicks);

public sealed record BrawlBuildRow(string Combination, string Key, int Total, double Baseline,
    double? AdjustedGain, BrawlEstimate Estimate);

public sealed record BrawlBuildReport(Dictionary<int, int> CompleteBySlots, Dictionary<string, int> Combinations,
    int Appearances, int Complete, BrawlTiming Timing, BrawlEstimate? Presence, List<BrawlStack> Stacks,
    int BuildCount, List<BrawlBuildRow> Rows);

public sealed record BrawlRecentChoice(string Key, int Games, int Rated, DateTime Last);
public enum BrawlDetectionStatus { Confirmed, Sparse, Split, Stale, NoData }

public sealed record BrawlRegion(int RegionId, int Total, int Known, DateTime? Last,
    BrawlDetectionStatus Status, List<BrawlRecentChoice> Choices, List<BrawlRecentChoice> Earlier);

public sealed record BrawlCurrent(DateTime From, DateTime Through, List<BrawlRegion> Regions,
    string? Detected, string? Selected, DateTime? LastRated, string[] ModifierNames)
{
    public static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(15);
}

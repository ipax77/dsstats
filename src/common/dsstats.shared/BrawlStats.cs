using System.Text.Json.Serialization;

namespace dsstats.shared;

public enum BrawlStatsView { Matrix, Examples, Auras, AuraExamples }
public enum BrawlSupport { NoData, NoAlternative, Insufficient, VerySparse, Preliminary, Supported }

public sealed record BrawlStatsOptions
{
    public const int PageSize = 5;
    public BrawlStatsView View { get; init; }
    public bool IncludeScheduled { get; init; } = true;
    public int RegionId { get; init; }
    // A name repeated N times requires at least N slots. Exact also excludes any extra slots.
    public string[] Modifiers { get; init; } = [];
    public bool Exact { get; init; }
    // Omit for automatic selection. Aura comparisons always use exactly one slot count.
    public int? AuraSlots { get; init; }
    public BrawlAura Aura { get; init; }
    public int Page { get; init; }

    public static string Key(IEnumerable<string> names) => string.Join(",", names.Order(StringComparer.Ordinal));

    public static bool IsCommander(Commander commander) =>
        commander is >= Commander.Abathur and < Commander.Random && Enum.IsDefined(commander);

    public static string? Validate(StatsRequest request)
    {
        if (request.RatingType != RatingType.Brawl || request.Comparison != null ||
            request.Brawl is not { } options || !Enum.IsDefined(options.View))
            return "Choose Brawl ratings and a supported Brawl view without a period comparison.";
        if (options.RegionId is < 0 or > 4 || options.Modifiers is not { Length: <= 32 } names ||
            names.Any(n => n is not { Length: > 0 and <= 80 } || !char.IsAsciiLetter(n[0])
                || n.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_') || n == "Commanders"))
            return "Invalid region or modifier list.";
        if (options.View is BrawlStatsView.Auras or BrawlStatsView.AuraExamples)
        {
            if (options.AuraSlots is < 1 or > 32 || options.Exact != (names.Length > 0) ||
                options.Exact && names.Count(n => n == "Aura") != options.AuraSlots)
                return "Choose a positive slot count and optionally an exact combination with that many Aura slots.";
            if (options.View == BrawlStatsView.AuraExamples &&
                (options.AuraSlots == null || options.Aura == BrawlAura.Unknown || !Enum.IsDefined(options.Aura)))
                return "Aura examples require a known Aura and a slot count.";
        }
        else if (options.AuraSlots != null)
            return "Slot counts apply only to Aura views.";
        if (options.View != BrawlStatsView.AuraExamples && options.Aura != BrawlAura.Unknown)
            return "Only Aura examples accept an individual Aura.";
        if (options.View is BrawlStatsView.Examples or BrawlStatsView.AuraExamples)
        {
            if (options.View == BrawlStatsView.Examples && names.Length == 0 ||
                !IsCommander(request.Interest) || options.Page is < 0 or > 9999)
                return "Examples require a commander, selection and valid page.";
        }
        else if (options.Page != 0 || request.Interest != Commander.None || options.Exact && names.Length == 0)
            return "Choose a combination for exact filtering. Only examples accept a commander and page.";

        if (request.Filter is { } f)
        {
            if (f.DateRange is not { } dates || dates.From < new DateTime(2010, 1, 1) ||
                dates.To > DateTime.UtcNow.Date.AddDays(1) || dates.From >= dates.To ||
                dates.From != dates.From.Date || dates.To != dates.To.Date)
                return "Choose whole UTC dates from 2010 through today, with an exclusive end date.";
            if (!Valid(f.DurationRange, Data.MinDuration, Data.MaxDuration) ||
                !Valid(f.RatingRange, Data.MinBuildRating, Data.MaxBuildRating) ||
                !Valid(f.TeamRatingRange, Data.MinBuildRating, Data.MaxBuildRating) ||
                !Valid(f.Exp2WinRange, 0, 100))
                return "Invalid Brawl filter range.";
        }
        return null;

        static bool Valid(FilterRange<int>? range, int min, int max) =>
            range != null && min <= range.From && range.From <= range.To && range.To <= max;
    }
}

public sealed class BrawlStatsResponse : IStatsResponse
{
    public DateTime AsOfUtc { get; init; }
    public BrawlCoverage Coverage { get; init; } = new();
    public List<BrawlRun> History { get; init; } = [];
    public List<BrawlColumn> Columns { get; init; } = [];
    public Dictionary<Commander, BrawlSample> Baselines { get; init; } = [];
    public BrawlAuraMatrix? Auras { get; init; }
    public List<BrawlExample> Examples { get; init; } = [];
    public int ExampleCount { get; init; }
}

public sealed record BrawlAuraMatrix(int? Slots, Dictionary<int, int> CompleteBySlots,
    Dictionary<string, int> Combinations, BrawlPickCoverage Picks,
    Dictionary<Commander, string[]> Contexts,
    Dictionary<Commander, Dictionary<BrawlAura, BrawlAuraCell>> Cells);

public sealed class BrawlPickCoverage
{
    public int Complete { get; set; }
    public int Missing { get; set; }
    public int Partial { get; set; }
    public int Excess { get; set; }
    public int Unknown { get; set; }
    public int InvalidOrder { get; set; }
}

// With includes unmatched contexts. The two matched means use identical context weights.
public sealed record BrawlAuraCell(BrawlSample With, int Copies, BrawlSample MatchedWith,
    BrawlSample MatchedWithout, double? WithMean, double? WithoutMean, double? Difference,
    double? AdjustedDifference, BrawlSupport Support, string[] MatchedKeys, int ExcludedContexts)
{
    [JsonIgnore] public int MatchedContexts => MatchedKeys.Length;
}

public sealed class BrawlCoverage
{
    public int Total { get; set; }
    public int Decoded { get; set; }
    public int Scheduled { get; set; }
    public int Unrated { get; set; }
    public int Preliminary { get; set; }
    public int Leavers { get; set; }
    public int InvalidRosters { get; set; }
    public int ExcludedCommanders { get; set; }
    public int Eligible { get; set; }
    [JsonIgnore] public int Known => Decoded + Scheduled;
}

public sealed record BrawlRun(string Key, DateTime First, DateTime Last, int Games, int Rated,
    int Eligible, int Players, int AuraSlots, int Scheduled);

public sealed record BrawlColumn(string Key, bool Exact, int Games, Dictionary<Commander, BrawlCell> Cells)
{
    [JsonIgnore] public bool CompareToOtherCombinations => Exact || Key.Split(',').Distinct().Count() > 1;
}

public sealed record BrawlSample(int Appearances, int Wins, int Replays, int Players,
    int TopPlayerAppearances, double? AvgRating, double? AvgGain)
{
    public static BrawlSupport GetSupport(int replays, int players) => replays switch
    {
        0 => BrawlSupport.NoData,
        _ when replays < 10 || players < 3 => BrawlSupport.Insufficient,
        < 50 => BrawlSupport.VerySparse,
        < 200 => BrawlSupport.Preliminary,
        _ => BrawlSupport.Supported
    };
}

public sealed record BrawlCell(BrawlSample With, BrawlSample Without, double? Difference,
    double? AdjustedGain, double? AdjustedDifference, BrawlSupport StrengthSupport,
    BrawlSupport DifferenceSupport, int Combinations, Dictionary<string, int> Companions)
{
    public double? Score(bool improvement) => improvement ? AdjustedDifference : AdjustedGain;
    public BrawlSupport Support(bool improvement) => improvement ? DifferenceSupport : StrengthSupport;
}

public sealed record BrawlExample(string ReplayHash, DateTime Gametime, int RegionId, string Key,
    BrawlModifierSource Source, int Appearances, int Wins, double AvgGain);

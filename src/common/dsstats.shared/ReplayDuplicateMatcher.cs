namespace dsstats.shared;

public sealed record ReplayPlayerTiming(int GamePos, int TeamId, Commander Race,
    IReadOnlyList<int> Refineries, IReadOnlyList<int> TierUpgrades);

// The public hash belongs to a recording. The server may already know it as an alias.
public sealed record ReplayEvidence(
    string Hash, string Candidate, long? Seed, DateTime End, int Duration,
    int Region, GameMode Mode, string Title, int? Build, ToonIdDto[] Roster, int[] Middle, int WinnerTeam = 0)
{
    // Same order as Roster. Stored recordings load this only for plausible V2 pairs.
    public ReplayPlayerTiming[]? Timings { get; init; }

    public static ReplayEvidence From(ReplayDto dto, string? payloadHash = null)
    {
        var players = dto.Players.OrderBy(p => p.GamePos).ThenBy(p => p.Player.ToonId.Id)
            .ThenBy(p => p.Player.ToonId.Region).ThenBy(p => p.Player.ToonId.Realm)
            .ToArray();
        return new(payloadHash ?? dto.ComputeHash(), dto.ComputeCandidateHash(), dto.RandomSeed,
            Utc(dto.Gametime), dto.Duration, dto.RegionId, dto.GameMode, dto.Title,
            BuildForMatching(dto.Version, dto.BaseBuild), players.Select(p => p.Player.ToonId).ToArray(),
            dto.MiddleChanges.ToArray(), dto.WinnerTeam)
        {
            Timings = players.Select(p => new ReplayPlayerTiming(p.GamePos, p.TeamId, p.Race,
                p.Refineries, p.TierUpgrades)).ToArray()
        };
    }

    // ReplayV2DtoMapper supplies zero because the legacy format has no build.
    public static int? BuildForMatching(string version, int baseBuild) =>
        baseBuild == 0 && version == "v2" ? null : baseBuild;

    public static DateTime Utc(DateTime time) => time.Kind == DateTimeKind.Local
        ? time.ToUniversalTime() : DateTime.SpecifyKind(time, DateTimeKind.Utc);

    public bool InvalidSeed => Seed is < 0 or > uint.MaxValue;
}

public enum ReplayMatchKind
{
    Separate, Exact, Seed, Fallback, Conflict, InvalidSeed, InsufficientEvidence, EarlyLeaver, Ambiguous,
    LegacyV2Timing
}

public static class ReplayDuplicateMatcher
{
    public static readonly TimeSpan Window = TimeSpan.FromHours(12);

    public static bool IsCandidate(this ReplayMatchKind kind) =>
        kind is ReplayMatchKind.Seed or ReplayMatchKind.Fallback or ReplayMatchKind.LegacyV2Timing;

    public static bool NeedsTimings(ReplayEvidence a, ReplayEvidence b) =>
        a.Build.HasValue != b.Build.HasValue && Math.Abs((a.End - b.End).TotalSeconds) <= 90
        && Classify(a, b, false) == ReplayMatchKind.LegacyV2Timing;

    public static ReplayMatchKind Compare(ReplayEvidence a, ReplayEvidence b, bool alias = false)
    {
        var kind = Classify(a, b, alias);
        return kind == ReplayMatchKind.LegacyV2Timing && !TimingsAgree(a, b)
            ? ReplayMatchKind.InsufficientEvidence : kind;
    }

    private static ReplayMatchKind Classify(ReplayEvidence a, ReplayEvidence b, bool alias)
    {
        if (a.InvalidSeed || b.InvalidSeed) return ReplayMatchKind.InvalidSeed;

        bool exact = alias || a.Hash == b.Hash;
        bool seeded = a.Seed.HasValue && b.Seed.HasValue;
        if ((seeded && a.Seed != b.Seed) || a.Region != b.Region || a.Mode != b.Mode
            || a.Title.EndsWith("TE", StringComparison.OrdinalIgnoreCase) != b.Title.EndsWith("TE", StringComparison.OrdinalIgnoreCase)
            || !a.Roster.SequenceEqual(b.Roster))
            return exact ? ReplayMatchKind.Conflict : ReplayMatchKind.Separate;

        if (exact) return ReplayMatchKind.Exact;

        double end = (a.End - b.End).TotalSeconds;
        if (Math.Abs(end) > Window.TotalSeconds || a.Roster.Length < 2
            || a.Roster.Any(t => t.Id <= 0 || t.Region <= 0 || t.Realm <= 0)
            || a.Roster.Distinct().Count() != a.Roster.Length)
            return ReplayMatchKind.Separate;

        double start = Math.Abs(end - a.Duration + b.Duration);
        bool close = Math.Abs(end) <= 90;
        if (seeded)
            return close || start <= 90 ? ReplayMatchKind.Seed : ReplayMatchKind.InsufficientEvidence;

        if (string.IsNullOrEmpty(a.Candidate) || a.Candidate != b.Candidate)
            return ReplayMatchKind.Separate;
        if (!close && start > 30) return ReplayMatchKind.Separate;
        int length = Math.Min(a.Middle.Length, b.Middle.Length);
        if (length < 4 || a.Title != b.Title
            || a.Middle[0] is not (1 or 2)
            || !a.Middle.AsSpan(0, length).SequenceEqual(b.Middle.AsSpan(0, length)))
            return ReplayMatchKind.InsufficientEvidence;

        if (a.Build is null || b.Build is null)
        {
            if (a.Middle.Length != b.Middle.Length) return ReplayMatchKind.InsufficientEvidence;
            if (a.End == b.End && a.Duration == b.Duration) return ReplayMatchKind.Fallback;
            if (!close || start > 90 || Math.Min(a.Duration, b.Duration) < 90 || (a.Build ?? b.Build) is not > 0
                || (a.WinnerTeam != 0 && b.WinnerTeam != 0 && a.WinnerTeam != b.WinnerTeam))
                return ReplayMatchKind.InsufficientEvidence;
            return ReplayMatchKind.LegacyV2Timing;
        }
        if (a.Build != b.Build) return ReplayMatchKind.InsufficientEvidence;
        if (!close) return ReplayMatchKind.EarlyLeaver;
        return start <= 90 ? ReplayMatchKind.Fallback : ReplayMatchKind.InsufficientEvidence;
    }

    private static bool TimingsAgree(ReplayEvidence a, ReplayEvidence b)
    {
        if (a.Timings is not { } left || b.Timings is not { } right
            || left.Length != a.Roster.Length || right.Length != left.Length) return false;

        int duration = Math.Min(a.Duration, b.Duration);
        HashSet<int> seconds = [];
        int players = 0;
        for (int i = 0; i < left.Length; i++)
        {
            var x = left[i];
            var y = right[i];
            bool contributed = false;
            if (x.GamePos != y.GamePos || x.TeamId != y.TeamId || x.Race != y.Race
                || !Agree(x.Refineries, y.Refineries, ref contributed)
                || !Agree(x.TierUpgrades, y.TierUpgrades, ref contributed)) return false;
            if (contributed) players++;
        }
        return players >= 2 && seconds.Count >= 4;

        // A truncated list supplies no positive evidence. A conflict at any shared
        // index vetoes the pair, even after enough other players have matched.
        bool Agree(IReadOnlyList<int> x, IReadOnlyList<int> y, ref bool contributed)
        {
            int shared = Math.Min(x.Count, y.Count);
            for (int i = 0; i < shared; i++)
            {
                if (x[i] != y[i]) return false;
                if (x.Count != y.Count || x[i] < 30 || x[i] > duration) continue;
                seconds.Add(x[i]);
                contributed = true;
            }
            return true;
        }
    }
}

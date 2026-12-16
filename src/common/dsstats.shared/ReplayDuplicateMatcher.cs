namespace dsstats.shared;

// The public hash belongs to a recording. The server may already know it as an alias.
public sealed record ReplayEvidence(
    string Hash, string Candidate, long? Seed, DateTime End, int Duration,
    int Region, GameMode Mode, string Title, int? Build, ToonIdDto[] Roster, int[] Middle)
{
    public static ReplayEvidence From(ReplayDto dto, string? payloadHash = null) => new(
        payloadHash ?? dto.ComputeHash(), dto.ComputeCandidateHash(), dto.RandomSeed,
        Utc(dto.Gametime), dto.Duration, dto.RegionId, dto.GameMode, dto.Title,
        BuildForMatching(dto.Version, dto.BaseBuild),
        dto.Players.OrderBy(p => p.GamePos).ThenBy(p => p.Player.ToonId.Id)
            .ThenBy(p => p.Player.ToonId.Region).ThenBy(p => p.Player.ToonId.Realm)
            .Select(p => p.Player.ToonId).ToArray(), dto.MiddleChanges.ToArray());

    // ReplayV2DtoMapper supplies zero because the legacy format has no build.
    public static int? BuildForMatching(string version, int baseBuild) =>
        baseBuild == 0 && version == "v2" ? null : baseBuild;

    public static DateTime Utc(DateTime time) => time.Kind == DateTimeKind.Local
        ? time.ToUniversalTime() : DateTime.SpecifyKind(time, DateTimeKind.Utc);

    public bool InvalidSeed => Seed is < 0 or > uint.MaxValue;
}

public enum ReplayMatchKind
{
    Separate, Exact, Seed, Fallback, Conflict, InvalidSeed, InsufficientEvidence, EarlyLeaver, Ambiguous
}

public static class ReplayDuplicateMatcher
{
    public static readonly TimeSpan Window = TimeSpan.FromHours(12);

    public static ReplayMatchKind Compare(ReplayEvidence a, ReplayEvidence b, bool alias = false)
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

        // Without a build, a matching prefix and nearby times are insufficient.
        if (a.Build is null || b.Build is null)
            return a.End == b.End && a.Duration == b.Duration && a.Middle.Length == b.Middle.Length
                ? ReplayMatchKind.Fallback : ReplayMatchKind.InsufficientEvidence;
        if (a.Build != b.Build) return ReplayMatchKind.InsufficientEvidence;
        if (!close) return ReplayMatchKind.EarlyLeaver;
        return start <= 90 ? ReplayMatchKind.Fallback : ReplayMatchKind.InsufficientEvidence;
    }
}

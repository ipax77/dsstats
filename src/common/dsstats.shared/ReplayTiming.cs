namespace dsstats.shared;

public enum GameStartTimeSource { Unknown = 0, LegacyDuration = 1, ArcadeSummary = 2, ReplayHeader = 3 }

public static class ReplayTiming
{
    // Estimated from one player's EU and NA recordings. Exit timing can vary by player.
    private const int LegacyCorrectionSeconds = 4;

    // Only Faster Direct Strike recordings have been verified against the parser.
    public static int? HeaderMilliseconds(int loops, int speed, int build) =>
        speed == 4 && build > 0 && loops is > 0 and <= 967680
            ? (int)Math.Round(loops * 1000d / 22.4, MidpointRounding.AwayFromZero) : null;

    public static DateTime? HeaderStart(DateTime end, int duration, int? milliseconds)
    {
        if (milliseconds is not (> 0 and <= 43_200_000) || duration <= 0
            || milliseconds.Value + 1000L < duration * 1000L || end.Year < 2010) return null;
        long ticks = ReplayEvidence.Utc(end).Ticks - milliseconds.Value * TimeSpan.TicksPerMillisecond;
        return new DateTime((ticks + 5000) / 10000 * 10000, DateTimeKind.Utc);
    }

    public static DateTime? LegacyStart(DateTime end, int duration, int winnerTeam = 0)
    {
        var start = StartFromDuration(end, duration);
        return winnerTeam is 1 or 2 ? start?.AddSeconds(-LegacyCorrectionSeconds) : start;
    }

    public static DateTime? ArcadeStart(DateTime end, int durationSeconds) =>
        StartFromDuration(end, durationSeconds);

    private static DateTime? StartFromDuration(DateTime end, int duration) =>
        end.Year >= 2010 && duration is > 0 and <= 43200 ? ReplayEvidence.Utc(end).AddSeconds(-duration) : null;

    // Always reconstruct timing at the upload boundary. A claimed source is not evidence.
    public static void Validate(ReplayDto dto)
    {
        dto.GameStartTime = HeaderStart(dto.Gametime, dto.Duration, dto.RecordingDurationMs);
        if (dto.GameStartTime == null) dto.RecordingDurationMs = null;
        dto.GameStartTimeSource = dto.GameStartTime == null ? GameStartTimeSource.Unknown : GameStartTimeSource.ReplayHeader;
    }
}

public sealed record ReplayTimingPolicy(int HeaderSeconds = 15, int ArcadeSeconds = 60, int LegacySeconds = 90)
{
    public (string Rule, int Threshold, double? Delta) Measure(ReplayEvidence a, ReplayEvidence b)
    {
        var left = a.StartSource;
        var right = b.StartSource;
        double? delta = (a.Start - b.Start)?.TotalSeconds;
        if (delta == null) return ("Missing", 0, null);
        if (left == GameStartTimeSource.ReplayHeader && right == left) return ("HeaderHeader", HeaderSeconds, delta);
        if (left == GameStartTimeSource.LegacyDuration || right == GameStartTimeSource.LegacyDuration)
            return ("Legacy", LegacySeconds, delta);
        if (left != right && (left == GameStartTimeSource.ArcadeSummary || right == GameStartTimeSource.ArcadeSummary))
            return ("HeaderArcade", ArcadeSeconds, delta);
        return ("Unverified", 0, delta);
    }
}

namespace dsstats.shared;

public enum YearHighlight
{
    Longest,
    MostCompetitive,
    GreatestComeback,
    StrongestReplay,
    StrongestWin,
    HardestLoss,
    GreatestUnderdogWin,
    LongestWinStreak,
    LongestLossStreak
}

public sealed record HighlightPlayer(string Name, Commander Commander, bool IsProfilePlayer, int PlayerId = 0);

public sealed record HighlightTeam(int TeamId, bool Won, HighlightPlayer[] Players);

public sealed record HighlightStreak(DateTime Start, int PlayerId);

public sealed record ReplayHighlight(string ReplayHash, DateTime Gametime, decimal Value,
    HighlightTeam[]? Teams = null, HighlightStreak? Streak = null);

public sealed record YearReview(
    RatingType RatingType,
    Dictionary<YearHighlight, ReplayHighlight> Highlights,
    string? PlayerName = null,
    DateTime? RefreshedUtc = null,
    bool IsFinal = false);

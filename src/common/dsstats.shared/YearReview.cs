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

public sealed record HighlightPlayer(string Name, Commander Commander, bool IsProfilePlayer, int PlayerId = 0,
    ToonIdDto? ToonId = null);

public sealed record HighlightTeam(int TeamId, bool Won, HighlightPlayer[] Players);

public sealed record HighlightStreak(DateTime Start, int PlayerId);

public sealed record ReplayHighlight(string ReplayHash, DateTime Gametime, decimal Value,
    HighlightTeam[]? Teams = null, HighlightStreak? Streak = null);

public sealed record YearReviewStatistics(int Games, long DurationSeconds, int? UniquePlayers = null,
    int? Wins = null, double? PeakRating = null);

public sealed record YearReviewContact(string Name, ToonIdDto ToonId, Commander Commander, int Wins, int Losses);

public sealed record YearReviewConnections(YearReviewContact? Partner, YearReviewContact? Nemesis,
    YearReviewContact? FavoriteVictim);

public sealed record YearReview(
    RatingType RatingType,
    Dictionary<YearHighlight, ReplayHighlight> Highlights,
    string? PlayerName = null,
    DateTime? RefreshedUtc = null,
    bool IsFinal = false,
    YearReviewStatistics? Statistics = null,
    YearReviewConnections? Connections = null)
{
    public const int MinimumComebackMinutes = 15;
}

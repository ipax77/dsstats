namespace dsstats.shared;

public enum YearHighlight
{
    Longest,
    MostCompetitive,
    GreatestComeback,
    StrongestReplay,
    StrongestWin,
    HardestLoss,
    GreatestUnderdogWin
}

public sealed record HighlightPlayer(string Name, Commander Commander, bool IsProfilePlayer);

public sealed record HighlightTeam(int TeamId, bool Won, HighlightPlayer[] Players);

public sealed record ReplayHighlight(string ReplayHash, DateTime Gametime, decimal Value, HighlightTeam[]? Teams = null);

public sealed record YearReview(
    RatingType RatingType,
    Dictionary<YearHighlight, ReplayHighlight> Highlights,
    string? PlayerName = null,
    DateTime? RefreshedUtc = null,
    bool IsFinal = false);

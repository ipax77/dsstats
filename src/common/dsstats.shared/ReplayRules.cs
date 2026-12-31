namespace dsstats.shared;

public static class ReplayRules
{
    public const int LeaverGracePeriodSeconds = 90;

    public static RatingType GetDefaultRatingType(GameMode mode, int playerCount, bool isTE)
        => (mode, playerCount) switch
        {
            (GameMode.Standard, 6) => isTE ? RatingType.StandardTE : RatingType.Standard,
            (GameMode.Commanders, 6) => isTE ? RatingType.CommandersTE : RatingType.Commanders,
            (GameMode.BrawlCommanders, 6) => RatingType.Brawl,
            _ => RatingType.All,
        };

    public static GameMode? GetRatingGameMode(RatingType type)
        => type switch
        {
            RatingType.Standard or RatingType.StandardTE => GameMode.Standard,
            RatingType.Commanders or RatingType.CommandersTE => GameMode.Commanders,
            RatingType.Brawl => GameMode.BrawlCommanders,
            _ => null,
        };

    public static bool IsLeaver(int replayDuration, int playerDuration)
        => playerDuration < replayDuration - LeaverGracePeriodSeconds;

    public static int? GetMiddleChangeCount(IReadOnlyList<int>? changes, int duration)
    {
        // The first team and initial capture time precede the actual changes of ownership.
        if (changes is not [1 or 2, >= 0, ..] || changes[1] >= duration)
            return null;
        // Distinct captures can share a timestamp because the parser stores whole seconds.
        for (int i = 2; i < changes.Count; i++)
            if (changes[i] < changes[i - 1] || changes[i] > duration)
                return null;
        return changes.Count - 2;
    }
}

namespace dsstats.shared;

public static class ReplayRules
{
    public const int LeaverGracePeriodSeconds = 90;

    public static RatingType GetDefaultRatingType(GameMode mode, int playerCount, bool isTE)
        => (mode, playerCount) switch
        {
            (GameMode.Standard, 6) => isTE ? RatingType.StandardTE : RatingType.Standard,
            (GameMode.Commanders, 6) => isTE ? RatingType.CommandersTE : RatingType.Commanders,
            _ => RatingType.All,
        };

    public static bool IsLeaver(int replayDuration, int playerDuration)
        => playerDuration < replayDuration - LeaverGracePeriodSeconds;
}

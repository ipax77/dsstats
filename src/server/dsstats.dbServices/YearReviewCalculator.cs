using dsstats.shared;

namespace dsstats.dbServices;

internal sealed record ReviewMatch(int ReplayId, string Hash, DateTime Time, int Duration, int Winner, int[] Middle);
internal sealed record ReviewPlayer(int ReplayId, RatingType Type, int PlayerId, int Team, int Duration, double? Rating);

internal sealed class YearReviewCalculator(int? playerId)
{
    private readonly Dictionary<int, (bool Won, int Count, DateTime Start)> streaks = [];
    public Dictionary<YearHighlight, ReplayHighlight> Highlights { get; } = [];

    public void Consider(ReviewMatch match, IReadOnlyList<ReviewPlayer> players)
    {
        if (players.Count != 6 || match.Winner is not (1 or 2) || match.Duration <= 0 ||
            players.Count(p => p.Team == 1) != 3 || players.Count(p => p.Team == 2) != 3 ||
            players.Any(p => ReplayRules.IsLeaver(match.Duration, p.Duration)))
            return;

        var participant = playerId.HasValue ? players.FirstOrDefault(p => p.PlayerId == playerId) : null;
        if (playerId.HasValue && participant is null)
            return;

        bool won = participant is null || participant.Team == match.Winner;
        if (participant is not null)
            TrackStreak(match, participant);
        else
            foreach (var player in players)
                TrackStreak(match, player);

        Record(YearHighlight.Longest, match.Duration);
        if (HasValidMiddle(match))
        {
            // The first two entries identify the first team and capture time.
            Record(YearHighlight.MostCompetitive, match.Middle.Length - 2);
            if (won)
            {
                var (one, two) = ReplayDtoExtensions.GetMiddleControlSeconds(match.Middle, match.Duration);
                Record(YearHighlight.GreatestComeback, 100m * (match.Winner == 1 ? one : two) / match.Duration);
            }
        }

        if (players.Any(p => p.Rating is null))
            return;

        // Compare totals before division so equal gaps tie even for repeating averages.
        decimal winners = 0, losers = 0;
        foreach (var p in players)
        {
            if (p.Team == match.Winner)
                winners += (decimal)p.Rating!.Value;
            else
                losers += (decimal)p.Rating!.Value;
        }
        if (won && winners < losers)
            Record(YearHighlight.GreatestUnderdogWin, (losers - winners) / 3);
        if (participant is null)
            Record(YearHighlight.StrongestReplay, (winners + losers) / 6);
        else if (won)
            Record(YearHighlight.StrongestWin, losers / 3);
        else
            Record(YearHighlight.HardestLoss, winners / 3);

        void Record(YearHighlight category, decimal value)
        {
            if (Highlights.TryGetValue(category, out var current))
            {
                bool minimize = category is YearHighlight.GreatestComeback or YearHighlight.HardestLoss;
                if (minimize ? value > current.Value : value < current.Value)
                    return;
                if (value == current.Value && (match.Time > current.Gametime ||
                    match.Time == current.Gametime && string.CompareOrdinal(match.Hash, current.ReplayHash) >= 0))
                    return;
            }
            Highlights[category] = new(match.Hash, match.Time, value);
        }
    }

    private void TrackStreak(ReviewMatch match, ReviewPlayer player)
    {
        bool won = player.Team == match.Winner;
        if (!streaks.TryGetValue(player.PlayerId, out var run) || run.Won != won)
            run = (won, 0, match.Time);
        run.Count++;
        streaks[player.PlayerId] = run;

        // Keep the first run to reach this length. Break ties within one team by player ID.
        var category = won ? YearHighlight.LongestWinStreak : YearHighlight.LongestLossStreak;
        if (Highlights.TryGetValue(category, out var best) &&
            (run.Count < best.Value || run.Count == best.Value &&
                (match.Hash != best.ReplayHash || player.PlayerId >= best.Streak!.PlayerId)))
            return;

        Highlights[category] = new(match.Hash, match.Time, run.Count,
            Streak: new(run.Start, player.PlayerId));
    }

    private static bool HasValidMiddle(ReviewMatch match)
    {
        var times = match.Middle;
        if (times is not [1 or 2, >= 0, ..] || times[1] >= match.Duration)
            return false;
        for (int i = 2; i < times.Length; i++)
            if (times[i] <= times[i - 1] || times[i] > match.Duration)
                return false;
        return true;
    }
}

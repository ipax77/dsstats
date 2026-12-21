using dsstats.shared;

namespace dsstats.dbServices;

internal sealed record ReviewMatch(int ReplayId, string Hash, DateTime Time, int Duration, int Winner, int[] Middle);
internal sealed record ReviewPlayer(int ReplayId, RatingType Type, int PlayerId, int Team, int Duration, double? Rating);

internal sealed class YearReviewCalculator(int? playerId)
{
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

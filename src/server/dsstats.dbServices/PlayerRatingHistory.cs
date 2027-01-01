using dsstats.shared;
using System.Globalization;

namespace dsstats.dbServices;

// Feed rated games in (Gametime, ReplayId) order so only weekly summaries need to be retained.
internal sealed class PlayerRatingHistory
{
    public List<RatingAtDateTime> Ratings { get; } = [];
    public TopRating TopRating { get; } = new();
    public StreakPlayerStats CurrentStreak { get; } = new();
    public StreakPlayerStats LongestWinStreak { get; } = new();
    public StreakPlayerStats LongestLoseStreak { get; } = new();

    public void Add(DateTime time, bool won, double rating, int games)
    {
        int year = ISOWeek.GetYear(time);
        int week = ISOWeek.GetWeekOfYear(time);
        if (Ratings.Count == 0 || Ratings[^1].Year != year || Ratings[^1].Week != week)
            Ratings.Add(new() { Year = year, Week = week, Games = games });
        var current = Ratings[^1];
        current.Games = Math.Max(current.Games, games);
        current.Rating = (float)rating;

        if (rating > TopRating.Rating)
        {
            TopRating.Rating = rating;
            TopRating.DateAchieved = time;
        }

        // Current losses are negative. Both record lengths are positive and keep the first tie.
        if (CurrentStreak.Count == 0 || (CurrentStreak.Count > 0) != won)
        {
            CurrentStreak.StartDate = time;
            CurrentStreak.Count = 0;
        }
        CurrentStreak.Count += won ? 1 : -1;
        CurrentStreak.EndDate = time;
        var best = won ? LongestWinStreak : LongestLoseStreak;
        int length = Math.Abs(CurrentStreak.Count);
        if (length > best.Count)
        {
            best.Count = length;
            best.StartDate = CurrentStreak.StartDate;
            best.EndDate = time;
        }
    }
}

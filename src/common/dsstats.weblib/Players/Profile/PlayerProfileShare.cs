using dsstats.shared;
using static System.FormattableString;

namespace dsstats.weblib.Players.Profile;

public static class PlayerProfileShare
{
    public static string Category(RatingType type) => type switch
    {
        RatingType.StandardTE => "Standard TE",
        RatingType.CommandersTE => "Commanders TE",
        RatingType.All => "All modes",
        _ => type.ToString()
    };

    public static (string Title, string Description) FormatPreview(PlayerProfilePreview profile, RatingType type)
    {
        var region = Data.GetRegionString(profile.RegionId);
        var name = region.Length == 0 ? profile.Name : $"{profile.Name} ({region})";
        var title = $"{name} · Direct Strike · {Category(type)} | dsstats";
        if (profile.Rating is not { Games: > 0 } rating)
            return (title, "No rated games in this category yet.");

        var rank = rating.Pos > 0 ? Invariant($"Rank #{rating.Pos:N0}") : "Unranked";
        var games = rating.Games == 1 ? "1 game" : Invariant($"{rating.Games:N0} games");
        var description = Invariant($"🏆 {rank} · Rating {rating.Rating:N0}\n🎮 {games} · {rating.Wins / (double)rating.Games:0.0%} win rate");
        if (rating.Main is not (Commander.None or Commander.Random))
        {
            var label = rating.Main is Commander.Protoss or Commander.Terran or Commander.Zerg ? "race" : "commander";
            description += $"\n⭐ Main {label} — {rating.Main}";
        }
        return (title, description);
    }
}

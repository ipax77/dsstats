using dsstats.shared;

namespace dsstats.weblib;

public static class YearReviewLinks
{
    public const string GlobalPath = "/year-in-review/2026";

    public static string PlayerPath(ToonIdDto player, RatingType type) =>
        $"{GlobalPath}/{player.Region}/{player.Realm}/{player.Id}?Rt={(int)type}";

    public static string Summary(HostOptions host, ToonIdDto? player = null, RatingType type = RatingType.All)
    {
        var origin = host.Kind == HostAppKind.BlazorServer ? "" : host.WebOrigin.TrimEnd('/');
        return origin + (player is null ? GlobalPath : PlayerPath(player, type));
    }
}

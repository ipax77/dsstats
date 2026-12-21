using dsstats.shared;

namespace dsstats.weblib;

public static class YearReviewLinks
{
    public static string Summary(HostOptions host, ToonIdDto? player = null, RatingType type = RatingType.All)
    {
        var origin = host.Kind == HostAppKind.BlazorServer ? "" : host.WebOrigin.TrimEnd('/');
        var url = $"{origin}/year-in-review/2026";
        return player is null ? url : $"{url}/{player.Region}/{player.Realm}/{player.Id}?Rt={(int)type}";
    }
}

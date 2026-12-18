using System.Globalization;

namespace dsstats.weblib.UpgradeImpact;

internal static class VolleyChangeText
{
    public static string Absolute(long before, long after) =>
        $"{Signed(before, after)} {(Math.Abs(after - before) == 1 ? "volley" : "volleys")}";

    public static string Signed(long before, long after) =>
        (after - before).ToString("+0;-0;0", CultureInfo.InvariantCulture);

    public static string Relative(long before, long after) =>
        ((after - before) / (double)before).ToString("+0.0%;-0.0%;0.0%", CultureInfo.InvariantCulture);
}

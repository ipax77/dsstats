using dsstats.shared;
using System.Text.RegularExpressions;

namespace dsstats.weblib.Stats;

internal static class BrawlDisplay
{
    internal static string Name(string name) => name switch
    {
        "HeavensDevils" => "Heaven’s Devils",
        "HillsCantina" => "Hill’s Cantina",
        "TychusHomebrew" => "Tychus’ Homebrew",
        "Rescue" => "Rescue Nukes",
        _ => Regex.Replace(name, "(?<=[a-z])([A-Z])", " $1")
    };

    internal static string Label(string key) => string.Join(" · ", key.Split(',').CountBy(x => x)
        .Select(g => Name(g.Key) + (g.Value > 1 ? $" ×{g.Value}" : "")));

    internal static string Gain(double? value) => value?.ToString("+0.00;-0.00;0.00") ?? "—";
    internal static string Share(int count, int total) => total == 0 ? "—" : $"{(double)count / total:P1}";
    internal static string Support(BrawlSupport support) => support switch
    {
        BrawlSupport.NoData => "No data",
        BrawlSupport.NoAlternative => "No comparison",
        BrawlSupport.Insufficient => "Too few games or players",
        BrawlSupport.VerySparse => "Very sparse",
        BrawlSupport.Preliminary => "Preliminary",
        _ => "200+ games"
    };
}

public sealed record BrawlFocus(string Key, bool Exact, Commander Commander = Commander.None, bool Inspect = false);

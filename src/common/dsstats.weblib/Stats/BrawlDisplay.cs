using dsstats.shared;
using System.Text.RegularExpressions;

namespace dsstats.weblib.Stats;

internal static class BrawlDisplay
{
    internal static readonly IReadOnlyDictionary<string, string> ModifierEffects = new Dictionary<string, string>
    {
        ["Accord"] = "Controlling the middle no longer grants bonus income.",
        ["AlphaTimeline"] = "No dead commanders. Applies to Tychus and Mengsk.",
        ["Aura"] = "Choose one of three bonuses for each Aura slot.",
        ["Bastion"] = "Base structures have double life.",
        ["Bountiful"] = "Refineries grant double income.",
        ["Brilliance"] = "Start with maximum weapon and armor upgrades.",
        ["Discharge"] = "Base structures have no shields.",
        ["Downtime"] = "Refineries have an initial cooldown and longer cooldowns between purchases. No longer used.",
        ["Endurance"] = "Units no longer time out.",
        ["Entropy"] = "Unit costs are reduced by a random amount.",
        ["Equality"] = "Each player gets a random set of attributes that applies to all their units.",
        ["Forceful"] = "Gain the Force Field ability. No longer used.",
        ["Gridlock"] = "Tier upgrades have an initial cooldown.",
        ["Hallowed"] = "Parts of your staging area grant different buffs.",
        ["HeavensDevils"] = "Each player gets a random Tychus outlaw.",
        ["HillsCantina"] = "You can purchase Terran mercenaries.",
        ["Insight"] = "Fog of war is removed, but staging areas cannot be revealed.",
        ["KitchenSink"] = "You can periodically switch to any race or commander.",
        ["LizzyBrigade"] = "Get a free Dehaka hero.",
        ["Mercs"] = "You can purchase single-use hybrid units.",
        ["RaidBoss"] = "Gain the Infested Thor calldown ability.",
        ["Rescue"] = "Get a single-use nuke.",
        ["Sap"] = "Base structures attack at half speed.",
        ["Shroud"] = "Staging areas cannot be scanned. Now part of Insight.",
        ["Stockpile"] = "Start with 320 extra minerals.",
        ["Stronghold"] = "An allied force builds a base as you advance.",
        ["Synergy"] = "All waves spawn together. Units cost 50% more.",
        ["TheBestOil"] = "Get a free Gary.",
        ["TychusHomebrew"] = "Units gain the effects of Stim and Combat Drugs.",
        ["Unstoppable"] = "Units gain 1 HP for every 10 minerals’ worth of units they kill.",
        ["Void"] = "Unit sight range is reduced by 3."
    };

    internal static string Effect(string name) => ModifierEffects.GetValueOrDefault(name, "Effect unavailable.");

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

public enum BrawlMetric { Strength, Difference, Overall }

public sealed record BrawlFocus(string Key, bool Exact, Commander Commander = Commander.None, bool Inspect = false);

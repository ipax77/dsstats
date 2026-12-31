using dsstats.shared;
using Microsoft.AspNetCore.Components;
using System.Text.RegularExpressions;

namespace dsstats.weblib.Stats;

internal static class BrawlDisplay
{
    // Keep the common filters, while dropping selections that belong to a different view.
    internal static string ViewUrl(NavigationManager nav, string? view, params (string Key, object? Value)[] values)
    {
        var query = new Dictionary<string, object?>
        {
            ["view"] = view, ["mod"] = null, ["exact"] = null, ["metric"] = null, ["detail"] = null,
            ["combo"] = null, ["cmdr"] = null, ["slots"] = null, ["aura"] = null, ["run"] = null,
            ["page"] = null, ["order"] = null
        };
        foreach (var (key, value) in values) query[key] = value;
        return nav.GetUriWithQueryParameters(query);
    }

    internal static string Range(BrawlInterval? interval) => interval == null
        ? "—" : $"{Gain(interval.Low)} to {Gain(interval.High)}";

    internal static string TimingLabel(BrawlTiming timing) => timing.FirstSeconds == null ? "No recorded timing." :
        $"Mean first / last pick {timing.FirstSeconds:F0}s / {timing.LastSeconds:F0}s. " +
        $"Completed by {BrawlTiming.EarlySeconds}s · {Gain(timing.Early.AvgGain)} gain ({timing.Early.Appearances}). " +
        $"Later · {Gain(timing.Late.AvgGain)} gain ({timing.Late.Appearances}).";

    internal static string BuildBonuses(string key) =>
        Describe(AuraEffects.Total(key.Split(',').Select(a => new AuraPick(a, 0))));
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

    internal const int Scale = 12;
    internal static string Placeholder(BrawlSupport s) => s switch
    {
        BrawlSupport.NoData => "—", BrawlSupport.NoAlternative => "n/a", _ => "·"
    };
    internal static string Color(double? value, int scale = Scale) => value.HasValue
        ? FormattableString.Invariant($"background-color:rgba({(value >= 0 ? "14,136,117" : "176,60,74")},{Math.Min(1, Math.Abs(value.Value) / scale):0.00})")
        : "";

    internal static string Describe(AuraBonus b)
    {
        List<string> parts = [];
        if (b.Range > 0) parts.Add($"+{b.Range} ranged weapon range");
        if (b.MoveSpeed > 0) parts.Add($"+{b.MoveSpeed} movement speed");
        if (b.Life > 0) parts.Add($"+{b.Life} life");
        if (b.Armor > 0) parts.Add($"+{b.Armor} armor (life and shields)");
        if (b.Damage > 0) parts.Add($"+{b.Damage} damage");
        if (b.LifeRegen > 0) parts.Add($"+{b.LifeRegen} life/s");
        if (b.EnergyRegen > 0) parts.Add($"+{b.EnergyRegen}% energy regeneration");
        if (b.AttackSpeed > 0) parts.Add($"+{b.AttackSpeed}% attack speed");
        if (b.CooldownSpeed > 0) parts.Add($"+{b.CooldownSpeed}% cooldown and charge recovery speed");
        return parts.Count == 0 ? "Effect unavailable" : string.Join(" · ", parts);
    }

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

public sealed record BrawlAuraFocus(int? Slots, string Key, Commander Commander, BrawlAura Aura, bool Inspect = false);

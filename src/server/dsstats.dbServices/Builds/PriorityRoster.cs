using dsstats.shared;
using dsstats.shared.Units;
using dsstats.shared.UpgradeImpact;
using System.Collections.Concurrent;

namespace dsstats.dbServices.Builds;

internal readonly record struct Purchase(string Name, int Seconds);
internal readonly record struct ArmyUnit(int Index, string Form);
internal readonly record struct UnitLines(int Weapons, int Armor, int Shields);

// One index per purchase line, shared by every unit it affects. The history string
// preserves a complete, correlated snapshot (including both sides in a mirror).
internal sealed class PriorityRoster
{
    internal const char Unknown = '?';
    private readonly Dictionary<string, (int Line, int Level)> events = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> names = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<UpgradeOption> options = [];
    private readonly ConcurrentDictionary<int, IReadOnlyList<ImpactUnit>> variants = new();
    private readonly ImpactResearch[] research;
    private readonly int[] researchMasks;
    private readonly int firstResearch;
    private readonly bool[] offensive;
    public Commander Commander { get; }
    public IReadOnlyList<ImpactUnit> Units { get; }
    public UnitLines[] Lines { get; }
    public UpgradeOption[] Options { get; }

    public PriorityRoster(IReadOnlyList<ImpactUnit> units)
    {
        Units = units;
        Commander = units[0].Commander;
        Lines = units.Select((u, i) =>
        {
            names.TryAdd(u.Name, i);
            var (weapons, armor) = Families(u);
            return new UnitLines(weapons, armor, u.Shields > 0 && IsProtoss
                ? Family("Shields", "ProtossShields") : -1);
        }).ToArray();
        firstResearch = options.Count;
        offensive = Enumerable.Range(0, firstResearch).Select(i => Lines.Any(l => l.Weapons == i)).ToArray();
        research = ImpactResearch.Available(units);
        researchMasks = units.Select(unit => research.Select((item, i) =>
            item.Effects.Any(e => e.Unit == unit.Name) ? 1 << i : 0).Aggregate(0, (a, b) => a | b)).ToArray();
        foreach (var item in research)
        {
            int line = options.Count;
            options.Add(new(item.Name, 1, item.ActiveAbility));
            if (item.ActiveAbility) continue;
            if (ResearchEvent(item.Id) is { } key) events[key] = (line, 1);
            else options[line] = options[line] with { ManualOnly = true };
        }
        Options = [.. options];
    }

    public ArmyUnit? Resolve(string raw)
    {
        var mapped = UnitMapNg.Resolve(raw, Commander);
        if (!names.TryGetValue(mapped.CanonicalName, out int index) &&
            !names.TryGetValue(mapped.DisplayName, out index) && !names.TryGetValue(raw, out index)) return null;
        return new(index, raw switch
        {
            "HornerDeimosVikingAssault" or "VikingAssault" or "VikingMengskAssault" => "Assault mode",
            "HornerDeimosVikingFighter" or "VikingFighter" or "VikingMengskFighter" => "Fighter mode",
            "SiegeTankSieged" or "HeavySiegeTankSieged" => "Siege mode",
            _ => ""
        });
    }

    public string Observe(Purchase[] history, int cutoff)
    {
        var state = new char[Options.Length];
        for (int i = 0; i < state.Length; i++)
            state[i] = Options[i].ActiveAbility || (history.Length > 0 && !Options[i].ManualOnly) ? '0' : Unknown;
        foreach (var purchase in history)
        {
            if (purchase.Seconds > cutoff || !events.TryGetValue(purchase.Name, out var e)) continue;
            state[e.Line] = (char)Math.Max(state[e.Line], '0' + e.Level);
        }
        return new(state);
    }

    public char[] Apply(string observed, Dictionary<string, int> overrides)
    {
        var state = observed.ToCharArray();
        for (int i = 0; i < Options.Length; i++)
            if (overrides.TryGetValue(Options[i].Name, out int level) && level <= Options[i].MaxLevel)
                state[i] = (char)('0' + level);
        return state;
    }

    public bool CanBuy(int line, char[] state)
    {
        if (Options[line].ActiveAbility || state[line] == Unknown || state[line] - '0' >= Options[line].MaxLevel)
            return false;
        if (line < firstResearch || research[line - firstResearch].Requires is not { } id) return true;
        int required = Array.FindIndex(research, r => r.Id == id);
        return required >= 0 && state[firstResearch + required] == '1';
    }

    public (bool Offense, bool Defense) Directions(int line)
    {
        // Research can change both weapon speed and health. A conventional level
        // affects only one direction, so reuse the opposite baseline.
        if (line >= firstResearch) return (true, true);
        return (offensive[line], !offensive[line]);
    }

    public bool Affects(int line, ArmyUnit unit) => line < firstResearch
            ? Lines[unit.Index].Weapons == line || Lines[unit.Index].Armor == line || Lines[unit.Index].Shields == line
            : (researchMasks[unit.Index] & (1 << (line - firstResearch))) != 0;

    public ImpactAxis? Axis(string name)
    {
        int line = Array.FindIndex(Options, o => o.Name == name);
        if (line < 0 || line >= firstResearch) return null;
        if (offensive[line]) return ImpactAxis.Weapons;
        return Lines.Any(l => l.Shields == line) ? ImpactAxis.Shields : ImpactAxis.Armor;
    }

    public int ResearchMask(int index, char[] state)
    {
        int mask = researchMasks[index];
        for (int i = 0; i < research.Length; i++)
        {
            if ((mask & (1 << i)) == 0) continue;
            if (state[firstResearch + i] == Unknown) return -1;
            if (state[firstResearch + i] != '1') mask &= ~(1 << i);
        }
        return mask;
    }

    public VolleyResearch[] Settings(int index, int mask) => research
        .Select((r, i) => (r, bit: 1 << i))
        .Where(x => (researchMasks[index] & x.bit) != 0)
        .Select(x => new VolleyResearch(x.r.Id, x.r.Name, (mask & x.bit) != 0)).ToArray();

    public IReadOnlyList<ImpactUnit> Profile(char[] state)
    {
        if (research.Length == 0) return Units;
        int mask = 0;
        for (int i = 0; i < research.Length; i++)
            if (state[firstResearch + i] == '1') mask |= 1 << i;
        return variants.GetOrAdd(mask, static (bits, roster) =>
        {
            var choices = new Dictionary<string, bool>();
            for (int i = 0; i < roster.research.Length; i++)
                choices[roster.research[i].Id] = (bits & (1 << i)) != 0;
            return new ImpactArmy(roster.Units, choices).Units;
        }, this);
    }

    private int Family(string name, params string[] prefixes)
    {
        int line = options.FindIndex(o => o.Name == name);
        if (line >= 0) return line;
        line = options.Count;
        options.Add(new(name, 3));
        if (prefixes.Length == 0 || Commander == Commander.Zeratul) options[line] = options[line] with { ManualOnly = true };
        else foreach (string prefix in prefixes)
            for (int level = 1; level <= 3; level++) events[$"{prefix}Level{level}"] = (line, level);
        return line;
    }

    private bool IsProtoss => Commander is Commander.Protoss or Commander.Alarak or Commander.Artanis
        or Commander.Fenix or Commander.Karax or Commander.Vorazun or Commander.Zeratul;

    private (int Weapons, int Armor) Families(ImpactUnit unit)
    {
        bool air = unit.Movement == WeaponTarget.Air;
        if (IsProtoss)
        {
            var group = air ? "Air" : "Ground";
            return (Family($"{group} Weapons", $"Protoss{group}Weapons"), Family($"{group} Armor", $"Protoss{group}Armors"));
        }
        if (Commander is Commander.Zerg or Commander.Abathur or Commander.Kerrigan or Commander.Zagara or Commander.Stetmann)
        {
            string race = Commander == Commander.Stetmann ? "Stetmann" : "Zerg";
            if (air) return (Family("Flyer Weapons", race + "FlyerWeapons"), Family("Flyer Armor", race + "FlyerArmors"));
            bool melee = unit.Name is "Zergling" or "Baneling" or "Ultralisk" or "Raptorling" or "Swarmling"
                or "Aberration" or "Splitterling" or "Mecha Zergling" or "Mecha Baneling" or "Mecha Ultralisk" or "Torrasque";
            string group = melee ? "Melee" : "Missile";
            return (Family($"{group} Weapons", race + group + "Weapons"), Family("Ground Armor", race + "GroundArmors"));
        }
        if (Commander is Commander.Horner or Commander.Tychus or Commander.Dehaka)
            return (Family("Weapons", Commander == Commander.Horner ? "HornerWeapons" : Commander + "Attacks"),
                Family("Armor", Commander + "Armor"));
        if (Commander == Commander.Mengsk)
            return unit.Name.Contains("Trooper") ? (Family("Trooper Weapons", "MengskTrooperWeapons"),
                Family("Trooper Armor", "MengskTrooperArmors")) : (-1, -1);

        if (Commander == Commander.Nova && unit.Name is "Nova" or "Holo Decoy" or "Defensive Drone") return (-1, -1);
        if (unit.Name is "Marine" or "Marauder" or "Reaper" or "Ghost" or "Firebat" or "Medic"
            or "Elite Marine" or "Marauder Commando" or "Spec Ops Ghost" or "Infested Marine" or "Infested Civilian")
            return (Family("Infantry Weapons", "TerranInfantryWeapons"), Family("Infantry Armor", "TerranInfantryArmors"));
        // These commanders emit paired ship and vehicle events for a single purchase.
        int weapons = Commander != Commander.Terran
            ? Family("Vehicle and Ship Weapons", "TerranVehicleWeapons", "TerranShipWeapons")
            : air || unit.Name == "Viking" ? Family("Ship Weapons", "TerranShipWeapons")
            : Family("Vehicle Weapons", "TerranVehicleWeapons");
        return (weapons, Family("Vehicle and Ship Armor", "TerranVehicleAndShipArmors"));
    }

    // Only names linked to a known purchase are interpreted. A research display name
    // is not a replay identifier. Unmapped effects remain available for manual scenarios.
    private string? ResearchEvent(string id) => id switch
    {
        "glaives" => "AdeptPiercingAttack",
        "combat-shield" => "ShieldWall",
        "infernal" => Commander == Commander.Nova ? "HellbatRangerInfernalPreIgniter" : "HighCapacityBarrels",
        "plating" => Commander == Commander.Swann ? "HellbatInfernalPlating" : "ChitinousPlating",
        "adaptive" => "VileRoachAdaptivePlating",
        "bile" => "VileRoachHydriodicBile",
        "glands" => "SwarmHostPressurizedGlands",
        "sundering" => "BroodMutaliskSunderingGlave",
        "blood" => "SupplicantBloodShields",
        "soul" => "SupplicantSoulAugmentation",
        "mortars" => "VanguardFusionMortars",
        "tracking" => "WrathwalkerAerialTracking",
        "mesh" => "DragoonTrillicCompressionMesh",
        "acid" => Commander == Commander.Zagara ? "SplitterlingCorrosiveAcid" : "DehakaPrimalRavasaurDissolvingAcid",
        "fire" => "DehakaPrimalIgniterConcentratedFire",
        "glave" => "DehakaPrimalMutaliskSlicingGlave",
        "armaments" => "FenixPurifierArmaments",
        "reactor" => "HornerSovereignBattlecruiserOverchargedReactor",
        "fire-beam" => "PurifierColossusFireBeam",
        "adrenal" => "zerglingattackspeed",
        "hardened" => "ZerglingHardenedCarapace",
        "ancillary" => "HydraliskAncillaryCarapace",
        "porous" => "BroodLordPorousCartilage",
        "fortitude" => Commander + "HeroicFortitude",
        "neosteel" => "MengskStructureArmor",
        "siege" => "SiegeTankAdvancedSiegeTech",
        "chitanium" => "UltraliskStetmannArmor",
        "missiles" => "HydraliskStetmannDamage",
        "calcified" => "InfestedBunkerCalcifiedArmor",
        "braced" => "InfestedBansheeBracedExoskeleton",
        "enzymes" => "InfestedSiegeTankAcidicEnzymes",
        "viral" => "InfestedLiberatorViralContamination",
        "maelstrom" => "MaelstromRounds",
        _ => null
    };
}

namespace dsstats.shared.UpgradeImpact;

public sealed record ImpactMatchup(ImpactUnit Attacker, ImpactWeapon Weapon, ImpactUnit Target,
    UpgradeImpactCalculator? Calculator, string? Unsupported)
{
    public (int Attacker, int Weapon, int Target) Key => (Attacker.Id, Weapon.Id, Target.Id);

    public string? Form => (Attacker.Name, Weapon.Name) switch
    {
        ("Siege Tank" or "Heavy Siege Tank", "90mm Cannons" or "90mm Cannon") => "Tank mode",
        ("Siege Tank" or "Heavy Siege Tank", "Crucio Shock Cannon" or "Crucio Shock Cannons" or "Arclite Shock Cannon") => "Siege mode",
        ("Viking" or "Deimos Viking", "Lanzer Torpedoes" or "Lanzer Torpedos") => "Fighter mode",
        ("Viking", "Twin Gatling Cannon") or ("Deimos Viking", "Gatling Cannon") => "Assault mode",
        ("Liberator" or "Raid Liberator", "Concord Cannon") => "Defender mode",
        ("Liberator" or "Raid Liberator", "Lexington Rockets") => "Fighter mode",
        ("Sovereign Battlecruiser", "Mini Yamato Gun") => "Overcharged Reactor active",
        ("Sovereign Battlecruiser", "ATX Laser Battery") => "Overcharged Reactor inactive",
        _ => null
    };

    public string Upgrade(ImpactAxis axis) => axis switch
    {
        ImpactAxis.Weapons => Line(Attacker, true),
        ImpactAxis.Armor => Line(Target, false),
        _ => "Shields"
    };

    // Standard groups follow BuilderUnitCatalog. Commander data has no explicit research links.
    private static string Line(ImpactUnit unit, bool weapons)
    {
        bool air = unit.Movement == WeaponTarget.Air;
        string group = unit.Commander switch
        {
            Commander.Terran when unit.Name is "Marine" or "Marauder" or "Ghost" or "Reaper" => "Infantry",
            Commander.Terran when !weapons => "Vehicle and ship",
            Commander.Terran => air || unit.Name == "Viking" ? "Ship" : "Vehicle",
            Commander.Zerg when air => "Flyer",
            Commander.Zerg when weapons => unit.Name is "Zergling" or "Baneling" or "Ultralisk" ? "Melee" : "Missile",
            Commander.Nova when unit.Name is "Elite Marine" or "Marauder Commando" or "Spec Ops Ghost" => "Infantry",
            Commander.Nova when unit.Name is "Strike Goliath" or "Heavy Siege Tank" or "Raid Liberator"
                or "Hellbat Ranger" or "Covert Banshee" or "Raven Type-II" => "Vehicle and ship",
            Commander.Protoss or Commander.Zerg => air ? "Air" : "Ground",
            Commander.Nova => "Other",
            _ => ""
        };
        return group == "" ? (weapons ? "Weapons" : "Armor") : group + (weapons ? " weapons" : " armor");
    }

    public string? Assumption(ImpactLevels levels, ImpactAxis axis)
    {
        bool weapons = (axis == ImpactAxis.Weapons || levels.Weapons > 0) &&
            Attacker.Commander > Commander.Zerg;
        bool armor = (axis == ImpactAxis.Armor || levels.Armor > 0) && Target.Commander > Commander.Zerg;
        bool shields = (axis == ImpactAxis.Shields || levels.Shields > 0) && Target.Shields > 0 &&
            Target.Commander != Commander.Protoss;
        if (!weapons && !armor && !shields) return null;

        var assumptions = new List<string>();
        if (weapons) assumptions.Add($"weapon upgrades affect {Attacker.Name}");
        if (armor) assumptions.Add($"armor upgrades affect {Target.Name}");
        if (shields) assumptions.Add($"shield upgrades affect {Target.Name}");
        return "Assumes " + string.Join(" and ", assumptions) + ".";
    }

    public static IEnumerable<ImpactMatchup> Create(IEnumerable<ImpactUnit> attackers, IReadOnlyList<ImpactUnit> targets)
    {
        foreach (var attacker in attackers)
        foreach (var weapon in attacker.Weapons)
        {
            string? exclusion = (attacker.Commander, weapon.Name) switch
            {
                (Commander.Horner, "Gatling Cannon") when weapon.Hits != 1 => "Conflicting primary hit counts for Assault Viking.",
                (Commander.Horner, "Sentinel Missiles (+35 vs shields)") or (Commander.Mengsk, "Inferno Volley")
                    or (Commander.Zeratul, "Purification Nova") => "Special attack outside the direct hit model.",
                (_, "Precision Strike" or "Percision Strike" or "Mag Mine" or "D9 Charge" or "Toxic Nest"
                    or "Spider Mines" or "Bile Bomb" or "Bombardment") => "Special attack outside the direct hit model.",
                _ => null
            };

            foreach (var target in targets)
            {
                if (weapon.Targets != WeaponTarget.None && target.Movement != WeaponTarget.None
                    && (weapon.Targets & target.Movement) == 0) continue;
                var (calculator, reason) = UpgradeImpactCalculator.Resolve(weapon, target);
                yield return new(attacker, weapon, target, exclusion == null ? calculator : null, exclusion ?? reason);
            }
        }
    }
}

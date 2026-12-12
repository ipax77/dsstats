using dsstats.shared;
using static dsstats.shared.AbilityTarget;
using static dsstats.shared.DsUnitType;
using static dsstats.shared.WeaponTarget;

namespace dsstats.migrations.mysql.Migrations;

public sealed partial class StandardUnitDetails
{
    // Frozen catalog for the 48 standard units in UnitInfo. Sources: Direct Strike's
    // Starlight Assets (2cf9848c) worker command cards, research, requirements and
    // ability controls, SC2 balance data (3ec7e730), and the standard PatchNotes.
    // For inherited stats see https://www.starcraft2.ai/en/ai-coach/units
    // and https://news.blizzard.com/en-us/article/24309308/starcraft-ii-5-0-17-patch-notes
    // Order determines the reserved IDs. Make later balance changes in a new migration.
    private const int Protoss = 1, Terran = 2, Zerg = 3;
    private const WeaponTarget Both = Air | Ground;

    // Attack intervals use faster game seconds. Damage is per hit, before upgrades.
    private sealed record Weapon(int Race, string Unit, string Name, float Range, float Speed,
        int Attacks, WeaponTarget Target, int Damage, int PerUpgrade);

    private static readonly Weapon[] Weapons =
    [
        new(Protoss, "Adept", "Glaive Cannon", 4, 1.61f, 1, Ground, 10, 1),
        new(Protoss, "Archon", "Psionic Shockwave", 3, 1.25f, 1, Both, 25, 3),
        new(Protoss, "Carrier", "Interceptor Beam", 8, 2.14f, 2, Both, 5, 1),
        new(Protoss, "Colossus", "Thermal Lances", 7, 1.07f, 2, Ground, 10, 1),
        new(Protoss, "Dark Templar", "Warp Blades", 0, 1.21f, 1, Ground, 45, 5),
        new(Protoss, "High Templar", "Psi Blast", 6, 1.25f, 1, Ground, 4, 1),
        new(Protoss, "Immortal", "Phase Disruptors", 6, 1.14f, 1, Ground, 20, 2),
        new(Protoss, "Mothership", "Purifier Beam", 7, 1.58f, 4, Both, 6, 1),
        new(Protoss, "Oracle", "Pulsar Beam", 4, 0.61f, 1, Ground, 15, 0),
        new(Protoss, "Phoenix", "Ion Cannons", 5, 0.79f, 2, Air, 5, 1),
        // Shields have no DsUnitType flag.
        new(Protoss, "Sentry", "Disruption Beam (+4 vs shields)", 5, 0.71f, 1, Both, 6, 1),
        new(Protoss, "Stalker", "Particle Disruptors", 6, 1.34f, 1, Both, 13, 1),
        new(Protoss, "Tempest", "Kinetic Overload", 13, 2.36f, 1, Air, 30, 3),
        new(Protoss, "Tempest", "Resonance Coil", 10, 2.36f, 1, Ground, 40, 4),
        new(Protoss, "Void Ray", "Prismatic Beam", 6, 0.36f, 1, Both, 6, 1),
        new(Protoss, "Zealot", "Psi Blades", 0, 0.86f, 2, Ground, 8, 1),

        new(Terran, "Banshee", "Backlash Rockets", 6, 0.89f, 2, Ground, 12, 1),
        new(Terran, "Battlecruiser", "ATA Laser Battery", 6, 0.16f, 1, Air, 5, 1),
        new(Terran, "Battlecruiser", "ATS Laser Battery", 6, 0.16f, 1, Ground, 8, 1),
        new(Terran, "Cyclone", "Typhoon Missile Pod", 5, 0.71f, 1, Both, 18, 2),
        new(Terran, "Ghost", "C-10 Canister Rifle", 6, 1.07f, 1, Both, 10, 1),
        new(Terran, "Hellbat", "Napalm Spray", 2, 1.43f, 1, Ground, 18, 2),
        new(Terran, "Hellion", "Infernal Flamethrower", 5, 1.79f, 1, Ground, 8, 1),
        new(Terran, "Liberator", "Concord Cannon", 10, 1.14f, 1, Ground, 75, 5),
        new(Terran, "Liberator", "Lexington Rockets", 5, 1.29f, 2, Air, 5, 1),
        new(Terran, "Marauder", "Punisher Grenades", 6, 1.07f, 1, Ground, 10, 1),
        new(Terran, "Marine", "C-14 Gauss Rifle", 5, 0.61f, 1, Both, 6, 1),
        new(Terran, "Reaper", "P-38 Scythe Gauss Pistol", 5, 0.79f, 2, Ground, 4, 1),
        new(Terran, "Siege Tank", "90mm Cannons", 7, 0.74f, 1, Ground, 15, 2),
        new(Terran, "Siege Tank", "Crucio Shock Cannon", 13, 2.14f, 1, Ground, 40, 4),
        new(Terran, "Thor", "Thor's Hammer", 7, 0.91f, 2, Ground, 30, 3),
        new(Terran, "Thor", "Javelin Missile Launchers", 10, 2.14f, 4, Air, 6, 1),
        new(Terran, "Thor", "High Impact Payload", 11, 0.91f, 1, Air, 25, 3),
        new(Terran, "Viking", "Lanzer Torpedoes", 9, 1.43f, 2, Air, 10, 1),
        new(Terran, "Viking", "Twin Gatling Cannon", 6, 0.71f, 1, Ground, 12, 1),
        new(Terran, "Widow Mine", "Sentinel Missiles", 5, 29, 1, Both, 125, 0),

        new(Zerg, "Baneling", "Volatile Burst", 0, 1, 1, Ground, 16, 2),
        new(Zerg, "Brood Lord", "Broodling Strike", 10, 1.79f, 1, Ground, 20, 2),
        new(Zerg, "Corruptor", "Parasite Spore", 6, 1.36f, 1, Air, 14, 1),
        new(Zerg, "Hydralisk", "Needle Spines", 5, 0.59f, 1, Both, 12, 1),
        new(Zerg, "Lurker", "Spines", 8, 1.43f, 1, Ground, 20, 2),
        new(Zerg, "Mutalisk", "Glave Wurm", 3, 1.09f, 1, Both, 9, 1),
        new(Zerg, "Queen", "Acid Spines", 7, 0.71f, 1, Air, 9, 1),
        new(Zerg, "Queen", "Talons", 5, 0.71f, 2, Ground, 4, 1),
        new(Zerg, "Ravager", "Plasma Discharge", 6, 1.14f, 1, Ground, 16, 2),
        new(Zerg, "Roach", "Acid Saliva", 4, 1.43f, 1, Ground, 16, 2),
        new(Zerg, "Ultralisk", "Kaiser Blades", 1, 0.61f, 1, Ground, 35, 3),
        new(Zerg, "Zergling", "Claws", 0, 0.5f, 1, Ground, 5, 1),
    ];

    // As in the existing commander catalog, these are totals against the target
    // attribute, including the base weapon damage and its upgrade increment.
    private sealed record Bonus(int Race, string Unit, string Weapon, DsUnitType Type, int Damage, int PerUpgrade);

    private static readonly Bonus[] Bonuses =
    [
        new(Protoss, "Adept", "Glaive Cannon", Light, 22, 2),
        new(Protoss, "Archon", "Psionic Shockwave", Biological, 35, 4),
        new(Protoss, "Colossus", "Thermal Lances", Light, 15, 2),
        new(Protoss, "Immortal", "Phase Disruptors", Armored, 50, 5),
        new(Protoss, "Oracle", "Pulsar Beam", Light, 22, 0),
        new(Protoss, "Phoenix", "Ion Cannons", Light, 10, 1),
        new(Protoss, "Stalker", "Particle Disruptors", Armored, 18, 2),
        new(Protoss, "Tempest", "Kinetic Overload", Massive, 52, 5),
        new(Protoss, "Void Ray", "Prismatic Beam", Armored, 10, 1),
        new(Terran, "Ghost", "C-10 Canister Rifle", Light, 20, 2),
        new(Terran, "Hellion", "Infernal Flamethrower", Light, 14, 2),
        new(Terran, "Marauder", "Punisher Grenades", Armored, 20, 2),
        new(Terran, "Siege Tank", "90mm Cannons", Armored, 25, 3),
        new(Terran, "Siege Tank", "Crucio Shock Cannon", Armored, 70, 5),
        new(Terran, "Thor", "Javelin Missile Launchers", Light, 12, 2),
        new(Terran, "Thor", "High Impact Payload", Massive, 35, 4),
        new(Terran, "Viking", "Lanzer Torpedoes", Armored, 14, 1),
        new(Terran, "Viking", "Twin Gatling Cannon", Mechanical, 20, 2),
        new(Zerg, "Baneling", "Volatile Burst", Light, 35, 2),
        new(Zerg, "Baneling", "Volatile Burst", Structure, 80, 5),
        new(Zerg, "Corruptor", "Parasite Spore", Massive, 20, 2),
        new(Zerg, "Lurker", "Spines", Armored, 30, 3),
    ];

    // Unit-specific research on the three builders. Tier 0 means no extra tier requirement.
    private sealed record Upgrade(int Race, string Unit, string Name, int Cost, string Description, int Tier = 0);

    private static readonly Upgrade[] Upgrades =
    [
        new(Protoss, "Adept", "Resonating Glaives", 150, "Increases the Adept's attack speed by 45%."),
        new(Protoss, "Colossus", "Extended Thermal Lance", 75, "Increases the range of Thermal Lances by 2."),
        new(Protoss, "Dark Templar", "Shadow Stride", 100, "Allows Dark Templars to teleport a short distance."),
        new(Protoss, "High Templar", "Psionic Storm", 150, "Unlocks Psionic Storm for High Templars."),
        new(Protoss, "Observer", "Gravitic Boosters", 25, "Increases the Observer's movement speed."),
        new(Protoss, "Phoenix", "Anion Pulse-Crystals", 75, "Increases the range of Ion Cannons by 2.", 3),
        new(Protoss, "Stalker", "Blink", 125, "Allows Stalkers to teleport a short distance."),
        new(Protoss, "Void Ray", "Flux Vanes", 75, "Increases Void Ray movement speed and acceleration."),
        new(Protoss, "Zealot", "Charge", 75, "Increases movement speed and lets Zealots charge nearby enemies."),

        new(Terran, "Banshee", "Cloaking Field", 125, "Allows Banshees to cloak."),
        new(Terran, "Banshee", "Hyperflight Rotors", 50, "Increases the Banshee's movement speed."),
        new(Terran, "Battlecruiser", "Weapon Refit", 200, "Unlocks the Yamato Cannon."),
        new(Terran, "Cyclone", "Mag-Field Accelerator", 100, "Increases Lock On damage by 10 per missile."),
        new(Terran, "Ghost", "Personal Cloaking", 100, "Allows Ghosts to cloak."),
        new(Terran, "Hellbat", "Infernal Pre-Igniter", 75, "Increases damage against light units by 12."),
        new(Terran, "Hellbat", "Smart Servos", 100, "Reduces the time needed to transform into a Hellion."),
        new(Terran, "Hellion", "Infernal Pre-Igniter", 75, "Increases damage against light units by 5."),
        new(Terran, "Hellion", "Smart Servos", 100, "Reduces the time needed to transform into a Hellbat."),
        new(Terran, "Liberator", "Advanced Ballistics", 150, "Extends the Liberator's Defender Mode range by 2.", 3),
        new(Terran, "Marauder", "Concussive Shells", 25, "Attacks slow non-massive targets."),
        new(Terran, "Marauder", "Stimpack", 100, "Allows Marauders to trade life for attack and movement speed."),
        new(Terran, "Marine", "Combat Shield", 50, "Increases Marine life by 10."),
        new(Terran, "Marine", "Stimpack", 100, "Allows Marines to trade life for attack and movement speed."),
        new(Terran, "Medivac", "Caduceus Reactor", 75, "Doubles the Medivac's energy regeneration."),
        new(Terran, "Medivac", "High Capacity Fuel Tanks", 25, "Reduces the afterburner cooldown by 5 seconds."),
        new(Terran, "Raven", "Hi-Sec Auto Tracking", 25, "Increases the attack range of Auto-Turrets by 1."),
        new(Terran, "Thor", "Smart Servos", 100, "Speeds up switching between anti-air payloads."),
        new(Terran, "Viking", "Smart Servos", 100, "Speeds up switching between Fighter and Assault Modes."),
        new(Terran, "Widow Mine", "Drilling Claws", 100, "Allows Widow Mines to burrow faster and stay cloaked while reloading."),

        new(Zerg, "Baneling", "Centrifugal Hooks", 125, "Increases the Baneling's movement speed."),
        new(Zerg, "Hydralisk", "Grooved Spines", 25, "Increases Hydralisk attack range by 1."),
        new(Zerg, "Hydralisk", "Muscular Augments", 25, "Increases Hydralisk movement speed."),
        new(Zerg, "Hydralisk", "Lunge", 50, "Allows Hydralisks to make a short burst of movement."),
        new(Zerg, "Infestor", "Neural Parasite", 125, "Allows Infestors to take temporary control of enemy units.", 3),
        new(Zerg, "Infestor", "Microbial Shroud", 200, "Unlocks a protective cloud against ranged attacks."),
        new(Zerg, "Lurker", "Adaptive Talons", 50, "Reduces burrow time and increases the Lurker's movement speed.", 3),
        new(Zerg, "Lurker", "Seismic Spines", 100, "Increases the range of the Lurker's spines by 2."),
        new(Zerg, "Overseer", "Pneumatized Carapace", 25, "Increases Overseer movement speed."),
        new(Zerg, "Roach", "Glial Reconstitution", 50, "Increases the Roach's movement speed."),
        new(Zerg, "Roach", "Tunneling Claws", 75, "Allows burrowed Roaches to move and regenerate life faster."),
        new(Zerg, "Ultralisk", "Chitinous Plating", 100, "Increases Ultralisk armor by 2."),
        new(Zerg, "Ultralisk", "Anabolic Synthesis", 50, "Increases Ultralisk movement speed off creep."),
        new(Zerg, "Zergling", "Metabolic Boost", 125, "Increases Zergling movement speed."),
        new(Zerg, "Zergling", "Adrenal Glands", 75, "Increases Zergling attack speed.", 3),
    ];

    // Cooldowns are rounded to whole seconds at Faster speed (game seconds / 1.4).
    // Leave unspecified values at zero, as the unit cards hide those fields.
    private sealed record Ability(int Race, string Unit, string Name, AbilityTarget Target, string Description,
        string Requires = "", int Cooldown = 0, int Energy = 0, int Range = 0, float Radius = 0);

    private static readonly Ability[] Abilities =
    [
        new(Protoss, "Adept", "Psionic Transfer", Self, "Sends out a shade and transfers the Adept to its location when the shade expires.", Cooldown: 11),
        new(Protoss, "Archon", "Splash Damage", AOE, "Psionic Shockwave also damages enemies near the primary target."),
        new(Protoss, "Carrier", "Interceptors", Multiple, "Launches up to eight Interceptors. The weapon statistics are for one Interceptor.", Range: 8),
        new(Protoss, "Colossus", "Cliff Walk", Self, "Can walk across cliffs and over smaller ground units. Both ground and air attacks can target it."),
        new(Protoss, "Dark Templar", "Permanent Cloak", Self, "Remains cloaked even while attacking."),
        new(Protoss, "Dark Templar", "Shadow Stride", Self, "Blinks forward or retreats from danger.", "Shadow Stride", Cooldown: 20),
        new(Protoss, "Dark Templar", "Morph to Archon", Self, "Converts the Dark Templar into an Archon."),
        new(Protoss, "Disruptor", "Purification Nova", AOE, "Launches a moving nova that detonates for 100 damage to ground units and 100 additional shield damage.", Cooldown: 17, Radius: 1.75f),
        new(Protoss, "High Templar", "Feedback", AbilityTarget.Single, "Drains the target's energy and deals damage based on the energy removed.", Cooldown: 4, Energy: 25, Range: 10),
        new(Protoss, "High Templar", "Psionic Storm", AOE, "Creates a storm that damages ground and air units over time.", "Psionic Storm", Cooldown: 7, Energy: 75, Range: 8, Radius: 2),
        new(Protoss, "High Templar", "Morph to Archon", Self, "Converts the High Templar into an Archon."),
        new(Protoss, "Immortal", "Barrier", Self, "Automatically absorbs up to 100 damage when the Immortal comes under fire.", Cooldown: 32),
        new(Protoss, "Mothership", "Cloaking Field", AOE, "Temporarily cloaks nearby friendly units.", Cooldown: 50),
        new(Protoss, "Mothership", "Time Warp", AOE, "Slows enemy movement and attack speed in the targeted area.", Cooldown: 15, Range: 9),
        new(Protoss, "Mothership", "Purifier Beam", Multiple, "Fires at up to four targets at once. The attack count is per target."),
        new(Protoss, "Observer", "Permanent Cloak", Self, "Remains cloaked while scouting."),
        new(Protoss, "Observer", "Detector", AOE, "Reveals cloaked and burrowed enemies within detection range."),
        new(Protoss, "Oracle", "Pulsar Beam", Self, "Activates the Oracle's ground attack, draining energy while active.", Energy: 25),
        new(Protoss, "Oracle", "Revelation", AOE, "Reveals affected enemies, including cloaked and burrowed units.", Cooldown: 10, Energy: 25, Range: 12, Radius: 6),
        new(Protoss, "Oracle", "Stasis Trap", AOE, "Places a trap that lasts 15 seconds. Enemies caught in stasis cannot act or take damage for 3 seconds.", Cooldown: 5, Energy: 50, Range: 7),
        new(Protoss, "Phoenix", "Graviton Beam", AbilityTarget.Single, "Lifts a non-massive ground unit, disabling it and making it vulnerable to anti-air attacks.", Energy: 50, Range: 4),
        new(Protoss, "Sentry", "Guardian Shield", AOE, "Reduces incoming ranged damage to nearby friendly units by 2 per hit.", Cooldown: 13, Energy: 25, Radius: 4.5f),
        new(Protoss, "Sentry", "Hallucination", Multiple, "Creates temporary copies of Protoss units that draw attacks but deal no damage.", Energy: 75),
        new(Protoss, "Stalker", "Blink", Self, "Teleports the Stalker a short distance.", "Blink", Cooldown: 7, Range: 8),
        new(Protoss, "Void Ray", "Prismatic Alignment", Self, "Increases beam damage against armored targets at the cost of movement speed.", Cooldown: 43),
        new(Protoss, "Zealot", "Charge", AbilityTarget.Single, "Closes the distance to a nearby ground enemy.", "Charge", Cooldown: 7, Range: 4),

        new(Terran, "Banshee", "Cloaking Field", Self, "Cloaks the Banshee while it has energy.", "Cloaking Field", Cooldown: 4),
        new(Terran, "Battlecruiser", "Yamato Cannon", AbilityTarget.Single, "Charges a shot that deals 240 damage to one target.", "Weapon Refit", Cooldown: 71, Range: 10),
        new(Terran, "Battlecruiser", "Tactical Jump", Self, "Teleports the Battlecruiser after a short delay.", Cooldown: 86),
        new(Terran, "Cyclone", "Lock On", AbilityTarget.Single, "Fires a series of missiles at a target while moving. Autocast favors targets with more than 50 combined life and shields."),
        new(Terran, "Ghost", "Steady Targeting", AbilityTarget.Single, "Channels a shot against a biological target for 130 damage, plus 40 against psionic targets.", Energy: 50, Range: 10),
        new(Terran, "Ghost", "EMP Round", AOE, "Removes shields and energy and temporarily reveals cloaked units.", Cooldown: 11, Energy: 50, Range: 10, Radius: 1.5f),
        new(Terran, "Ghost", "Personal Cloaking", Self, "Cloaks the Ghost while it has energy.", "Personal Cloaking", Cooldown: 4),
        new(Terran, "Hellbat", "Hellion Mode", Self, "Transforms into a faster Hellion with a longer, narrower flame attack."),
        new(Terran, "Hellion", "Hellbat Mode", Self, "Transforms into a tougher Hellbat with a short, wide flame attack."),
        new(Terran, "Liberator", "Defender Mode", AOE, "Deploys to fire the Concord Cannon at ground units inside a designated zone.", Range: 10),
        new(Terran, "Liberator", "Fighter Mode", Self, "Returns to mobile flight and uses rockets against groups of air units."),
        new(Terran, "Marauder", "Stimpack", Self, "Spends 20 life to increase attack and movement speed by 50%.", "Stimpack"),
        new(Terran, "Marauder", "Concussive Shells", AbilityTarget.Single, "Punisher Grenades briefly slow non-massive enemies.", "Concussive Shells"),
        new(Terran, "Marine", "Stimpack", Self, "Spends 10 life to increase attack and movement speed by 50%.", "Stimpack"),
        new(Terran, "Medivac", "Heal", AbilityTarget.Single, "Spends energy to restore life to a damaged friendly biological unit.", Range: 4),
        new(Terran, "Medivac", "Ignite Afterburners", Self, "Temporarily increases movement speed.", Cooldown: 14),
        new(Terran, "Raven", "Detector", AOE, "Reveals cloaked and burrowed enemies within detection range."),
        new(Terran, "Raven", "Auto-Turret", AbilityTarget.Single, "Deploys a temporary turret that attacks ground and air targets.", Cooldown: 10, Energy: 50, Range: 9),
        new(Terran, "Raven", "Interference Matrix", AbilityTarget.Single, "Disables attacks and abilities on a mechanical or psionic enemy. Autocast avoids targets already affected or targeted.", Cooldown: 5, Energy: 50, Range: 9),
        new(Terran, "Raven", "Anti-Armor Missile", AOE, "Reduces the armor and shield armor of enemies near the impact.", Energy: 75, Range: 10, Radius: 2.88f),
        new(Terran, "Reaper", "KD8 Charge", AOE, "Throws an explosive that deals 5 damage and knocks back nearby ground units.", Cooldown: 14, Range: 7),
        new(Terran, "Reaper", "Combat Drugs", Self, "Regenerates life after a short time out of combat."),
        new(Terran, "Siege Tank", "Siege Mode", Self, "Deploys the tank to fire long-range shells that deal splash damage. The tank cannot move while deployed."),
        new(Terran, "Siege Tank", "Tank Mode", Self, "Restores mobility and switches back to the 90mm Cannons."),
        new(Terran, "Thor", "Explosive Payload", AOE, "Uses Javelin missiles to deal splash damage to air units."),
        new(Terran, "Thor", "High Impact Payload", AbilityTarget.Single, "Switches to a long-range anti-air attack against a single target."),
        new(Terran, "Thor", "Retract Anti-Air Weaponry", Self, "Disables anti-air attacks so the Thor focuses on ground units."),
        new(Terran, "Viking", "Assault Mode", Self, "Lands and switches to the Twin Gatling Cannon to attack ground units."),
        new(Terran, "Viking", "Fighter Mode", Self, "Takes flight and switches to Lanzer Torpedoes to attack air units."),
        new(Terran, "Widow Mine", "Burrow", Self, "Burrows to arm Sentinel Missiles."),
        new(Terran, "Widow Mine", "Sentinel Missiles", AOE, "Fires while burrowed, dealing extra damage to shields and splash damage around the target.", Range: 5, Radius: 1.5f),

        new(Zerg, "Baneling", "Volatile Burst", AOE, "Detonates on contact, sacrificing the Baneling to damage nearby ground targets."),
        new(Zerg, "Brood Lord", "Spawn Broodlings", Multiple, "Can store two Broodlings for the first volley. Each Broodling continues to attack on the ground after impact."),
        new(Zerg, "Corruptor", "Caustic Spray", AbilityTarget.Single, "Channels an attack against a structure that intensifies over time.", Range: 6),
        new(Zerg, "Corruptor", "Morph to Brood Lord", Self, "Converts the Corruptor into a Brood Lord."),
        new(Zerg, "Hydralisk", "Lunge", Self, "Briefly increases movement speed.", "Lunge", Cooldown: 10),
        new(Zerg, "Hydralisk", "Upgrade to Lurker", Self, "Converts the Hydralisk into a Lurker."),
        new(Zerg, "Infestor", "Fungal Growth", AOE, "Damages and slows enemies in the area and reveals cloaked and burrowed units.", Cooldown: 7, Energy: 25, Range: 10, Radius: 2.25f),
        new(Zerg, "Infestor", "Microbial Shroud", AOE, "Creates a cloud that halves incoming ranged attack damage to ground units inside it.", "Microbial Shroud", Energy: 100, Range: 9),
        new(Zerg, "Infestor", "Neural Parasite", AbilityTarget.Single, "Channels to take temporary control of an enemy unit.", "Neural Parasite", Cooldown: 11, Energy: 25, Range: 8),
        new(Zerg, "Lurker", "Burrow", Self, "Burrows to attack ground units with a line of spines."),
        new(Zerg, "Mutalisk", "Glave Wurm", Multiple, "The attack bounces to two additional targets, dealing less damage with each bounce."),
        new(Zerg, "Overseer", "Detector", AOE, "Reveals cloaked and burrowed enemies within detection range."),
        new(Zerg, "Queen", "Transfusion", AbilityTarget.Single, "Restores life to a friendly biological target immediately and over time.", Cooldown: 4, Energy: 50, Range: 7),
        new(Zerg, "Ravager", "Corrosive Bile", AOE, "Launches a delayed projectile that deals 60 damage to ground and air units at the impact point.", Cooldown: 7, Range: 9),
        new(Zerg, "Roach", "Burrow", Self, "Burrows to hide and regenerate life. Tunneling Claws allows movement while burrowed."),
        new(Zerg, "Roach", "Upgrade to Ravager", Self, "Converts the Roach into a Ravager."),
        new(Zerg, "Swarm Host", "Spawn Locusts", Multiple, "Launches a pair of flying Locusts that land to attack ground targets.", Cooldown: 18),
        new(Zerg, "Ultralisk", "Frenzied", Self, "Resists slows, stuns and mind control."),
        new(Zerg, "Ultralisk", "Cleave", AOE, "Kaiser Blades also damage enemies in front of the Ultralisk."),
        new(Zerg, "Viper", "Abduct", AbilityTarget.Single, "Pulls an enemy unit toward the Viper.", Energy: 75, Range: 9),
        new(Zerg, "Viper", "Blinding Cloud", AOE, "Reduces the attack range of ground units inside the cloud to melee range.", Energy: 100, Range: 11, Radius: 2),
        new(Zerg, "Viper", "Parasitic Bomb", AOE, "Attaches a damaging cloud to an air unit, also damaging nearby enemy air units.", Energy: 100, Range: 8, Radius: 3),
        new(Zerg, "Zergling", "Upgrade to Baneling", Self, "Converts the Zergling into a Baneling."),
    ];
}

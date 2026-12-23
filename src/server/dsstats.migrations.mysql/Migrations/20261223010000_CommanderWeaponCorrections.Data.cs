using dsstats.shared;
using static dsstats.shared.WeaponTarget;

namespace dsstats.migrations.mysql.Migrations;

public sealed partial class CommanderWeaponCorrections
{
    // Frozen Direct Strike 2cf9848cb9d2 comparison. See docs/commander-weapon-audit.md.
    // Order determines reserved IDs. Stats are hits, damage per hit, damage per level,
    // target, reach and interval in Faster seconds. Bonuses are totals, including base.
    private const WeaponTarget Both = Air | Ground;
    private sealed record Stats(int Hits, int Damage, int Scaling, WeaponTarget Targets, decimal Range, decimal Interval);
    private sealed record Bonus(DsUnitType Type, int Damage, int Scaling);
    private sealed record Correction(Commander Commander, string Unit, string Weapon, Stats? Before, Stats After,
        Bonus? OldBonus = null, Bonus? NewBonus = null, string? Rename = null);

    private static readonly Correction[] Changes =
    [
        new(Commander.Abathur, "Brutalisk", "Ferocious Spew", // FerociousSpew / FerociousSpewDamage
            new(1, 50, 5, Air, 6, 1.43m), new(1, 50, 4, Air, 6, 1.43m)),
        new(Commander.Abathur, "Leviathan", "Bile Swarm", // LeviathanStarlightAir / LeviathanStarlightAirDamage
            new(4, 9, 1, Air, 9, 1.07m), new(4, 9, 1, Air, 9, 1.07m), new(DsUnitType.Massive, 15, 2), new(DsUnitType.Massive, 18, 1)),
        new(Commander.Abathur, "Spore Crawler", "Seeker Spores", // AcidSpew / SporeCrawlerU
            new(1, 15, 0, Air, 7, 0.61m), new(1, 20, 0, Air, 7, 0.61m)),
        new(Commander.Abathur, "Swarm Queen", "Acid Spines", // AcidSpines
            new(1, 9, 1, Air, 7, 0.71m), new(1, 9, 1, Air, 8, 0.71m)),
        new(Commander.Abathur, "Toxic Nest", "Toxic Nest", // ToxicNest / AbathurToxicNestDamage
            new(0, 125, 0, Ground, 0, 0), new(1, 125, 0, Ground, 0, 0)),
        new(Commander.Abathur, "Vile Roach", "Acid Saliva", // VileRoach / VileRoachDamage
            new(2, 16, 2, Ground, 4, 1.43m), new(1, 16, 2, Ground, 4, 1.43m)),

        new(Commander.Alarak, "Destroyer", "Destruction Beam", // Destroyer / DestroyerDamage
            new(1, 6, 1, Both, 6, 0.36m), new(1, 6, 1, Both, 6, 0.36m), new(DsUnitType.Armored, 10, 1), new(DsUnitType.Armored, 10, 2)),
        new(Commander.Alarak, "Photon Cannon", "Phase Disruptor", // PhotonCannon / PhotonCannonU
            new(1, 20, 0, Both, 7, 1.25m), new(1, 20, 0, Both, 7, 0.89m)),
        new(Commander.Alarak, "Slayer", "Particle Disruptor", // Slayer / SlayerDamage
            new(0, 13, 1, Both, 6, 1.03m), new(1, 13, 1, Both, 6, 1.03m), null, new(DsUnitType.Armored, 18, 2)),
        new(Commander.Alarak, "Vanguard", "Scatter Cannons", // Vanguard / VanguardDamageDummy
            new(9, 8, 1, Ground, 6, 2.68m), new(8, 8, 1, Ground, 6, 2.68m)),

        new(Commander.Artanis, "High Templar", "Psi Blast", // HighTemplarWeapon / HighTemplarWeaponDamage
            new(1, 4, 0, Ground, 6, 1.25m), new(1, 4, 1, Ground, 6, 1.25m)),
        new(Commander.Artanis, "Immortal", "Phase Disruptors", // PhaseDisruptors
            new(1, 20, 2, Ground, 6, 1.04m), new(1, 20, 2, Ground, 6, 1.14m)),
        new(Commander.Artanis, "Photon Cannon", "Phase Disruptor", // PhotonCannon / PhotonCannonU
            new(1, 20, 0, Both, 7, 1.25m), new(1, 20, 0, Both, 7, 0.89m)),
        new(Commander.Artanis, "Purifier Tempest", "Resonance Coil", // PurifierTempest / PurifierTempestDamage
            new(1, 60, 6, Ground, 10, 2), new(1, 60, 5, Ground, 10, 2)),
        new(Commander.Artanis, "Purifier Tempest", "Kinetic Overload", // PurifierTempestAir / PurifierTempestAirDamage
            new(1, 60, 6, Air, 10, 2), new(1, 60, 5, Air, 10, 2)),
        new(Commander.Artanis, "Reaver", "Scarabs", // ReaverStarlight / ReaverStarlightDamage
            new(1, 100, 10, Ground, 9, 1.43m), new(1, 100, 5, Ground, 9, 1.43m), new(DsUnitType.Structure, 110, 10), new(DsUnitType.Structure, 110, 6)),

        new(Commander.Dehaka, "Explosive Creeper", "Swooping Burst", // DehakaCreeperHostExplosiveCreeperSwoop / DehakaCreeperHostExplosiveCreeperDamageSplash
            new(1, 40, 4, Ground, 0, 0.57m), new(1, 40, 4, Ground, 4, 0.57m)),
        new(Commander.Dehaka, "Explosive Creeper", "Aerial Burst Sacs", // DehakaCreeperHostExplosiveCreeperSuicide / DehakaCreeperHostExplosiveCreeperDamageSuicide
            new(1, 110, 10, Air, 4, 0.59m), new(1, 110, 5, Air, 4, 0.59m)),
        new(Commander.Dehaka, "Primal Mutalisk", "Slicing Glave", // DehakaPrimalMutaliskAir / DehakaPrimalMutaliskAirDamage
            new(1, 21, 1, Air, 3, 1.43m), new(1, 28, 2, Air, 3, 1.09m)),

        new(Commander.Fenix, "Clolarion", "Interceptors", // InterceptorBeam / InterceptorBeamDamage
            new(2, 5, 0, Both, 8, 2.14m), new(2, 5, 1, Both, 8, 2.14m)),
        new(Commander.Fenix, "Clolarion", "Solar Beam", // ClolarionDummy / ClolarionDamagePhase1
            new(1, 10, 1, Air, 8, 0.36m), new(1, 10, 1, Air, 8, 0.36m), new(DsUnitType.Armored, 16, 1), new(DsUnitType.Armored, 16, 2)),
        new(Commander.Fenix, "Immortal", "Phase Disruptors", // PhaseDisruptors
            new(1, 20, 2, Ground, 6, 1.04m), new(1, 20, 2, Ground, 6, 1.14m)),
        new(Commander.Fenix, "Kaldalis", "Psi Blades", // Kaldalis / KaldalisDamage
            new(2, 18, 0, Ground, 0, 0.57m), new(2, 18, 2, Ground, 0, 0.57m)),
        new(Commander.Fenix, "Mojo", "Photon Blaster", // MojoGround / MojoGroundDamage
            new(1, 24, 0, Ground, 4, 1.21m), new(1, 24, 2, Ground, 4, 1.21m)),
        new(Commander.Fenix, "Photon Cannon", "Phase Disruptor", // PhotonCannon / PhotonCannonU
            new(1, 20, 0, Both, 7, 1.25m), new(1, 20, 0, Both, 7, 0.89m)),
        new(Commander.Fenix, "Taldarin", "Phase Disruptors", // Taldarin / TaldarinDamage
            new(1, 30, 0, Ground, 6, 1.04m), new(1, 30, 3, Ground, 6, 1.04m), new(DsUnitType.Armored, 75, 8), new(DsUnitType.Armored, 75, 5)),
        new(Commander.Fenix, "Talis", "Glaive Cannon", // PurifierTalis / PurifierTalisDamage
            new(1, 25, 0, Both, 5, 1.61m), new(1, 25, 3, Both, 5, 1.61m)),
        new(Commander.Fenix, "Warbringer", "Chrono Lance", // Warbringer / WarbringerDamage
            new(2, 25, 0, Ground, 9, 1.18m), new(2, 25, 3, Ground, 9, 1.18m)),

        new(Commander.Horner, "Deimos Viking", "Gatling Cannon", // HornerDeimosVikingAssault / HornerDeimosVikingAssaultDamage
            new(2, 18, 2, Ground, 6, 0.71m), new(1, 18, 2, Ground, 6, 0.71m)),
        new(Commander.Horner, "Mag Mine", "Mag Mine", // HornerDeployMagMinesDummy / HornerDeployMagMinesWeaponSearchDamage
            new(0, 50, 0, Both, 7, 0.59m), new(1, 50, 0, Both, 7, 0.59m)),
        new(Commander.Horner, "Missile Turret", "Longbolt Missiles", // LongboltMissile / LongboltMissileU
            new(2, 12, 0, Air, 7, 0.86m), new(2, 12, 0, Air, 7, 0.61m)),
        new(Commander.Horner, "Reaper", "P-55 Scythe Gauss Pistol", // HornerReaper / HornerReaperDamage
            new(2, 4, 0, Ground, 5, 0.86m), new(2, 4, 1, Ground, 5, 0.86m)),
        new(Commander.Horner, "Reaper", "D9 Charge", // HornerReaperStructure / HornerReaperStructureDamage
            new(1, 20, 2, WeaponTarget.None, 5, 1.29m), new(1, 20, 2, Ground, 5, 1.29m)),
        new(Commander.Horner, "Strike Fighter", "Percision Strike", // HornerStrikeFighterPrecisionStrike / HornerStrikeFighterPrecisionStrikeDamage
            new(1, 175, 18, Ground, 0, 1), new(1, 175, 0, Ground, 7, 0.71m), new(DsUnitType.Structure, 225, 0), null, "Precision Strike"),
        new(Commander.Horner, "Widow Mine", "Sentinel Missiles (+35 vs shields)", // HornerWidowMineAttack / HornerWidowMineAttackDamage
            null, new(1, 125, 0, Both, 5, 28.57m)),

        new(Commander.Karax, "Khaydarin Monolith", "Khaydarin Beam", // KhaydarinMonolithKaraxLow / KhaydarinMonolithKaraxDamage
            new(1, 100, 0, Both, 13, 3), new(1, 100, 0, Both, 13, 2.14m)),
        new(Commander.Karax, "Photon Cannon", "Phase Disruptor", // PhotonCannon / PhotonCannonU
            new(1, 20, 0, Both, 7, 1.25m), new(1, 20, 0, Both, 7, 0.89m)),

        new(Commander.Kerrigan, "Brood Lord", "Broodling Strike", // BroodlingStrike / BroodlingEscortDamage
            new(1, 20, 2, Ground, 0, 1.79m), new(1, 20, 2, Ground, 9.5m, 1.79m)),
        new(Commander.Kerrigan, "Lurker", "Spines", // LurkerMP / LurkerMPDamage
            new(1, 20, 2, Ground, 8, 1.43m), new(1, 20, 2, Ground, 9, 1.43m)),
        new(Commander.Kerrigan, "Queen", "Acid Spines", // AcidSpines
            new(1, 9, 1, Air, 7, 0.71m), new(1, 9, 1, Air, 8, 0.71m)),
        new(Commander.Kerrigan, "Spore Crawler", "Seeker Spores", // AcidSpew / SporeCrawlerU
            new(1, 15, 0, Air, 7, 0.61m), new(1, 20, 0, Air, 7, 0.61m)),
        new(Commander.Kerrigan, "Torrasque", "Kaiser Blades", // KaiserBlades / KaiserBladesDamage
            new(1, 35, 4, Ground, 1, 0.61m), new(1, 35, 2, Ground, 1, 0.61m)),

        new(Commander.Mengsk, "Aegis Guard", "Punisher Grenades", // PunisherGrenadesMengsk / PunisherGrenadesMengskU
            new(1, 20, 5, Ground, 6, 1.07m), new(1, 20, 0, Ground, 6, 1.07m), new(DsUnitType.Armored, 40, 10), new(DsUnitType.Armored, 40, 0)),
        new(Commander.Mengsk, "Blackhammer", "Inferno Volley", // ThorMengskSieged / ThorMengskSiegedDamage
            null, new(1, 8, 0, Air, 18, 0.24m)),
        new(Commander.Mengsk, "Hailstorm Dominion Trooper", "Ferromag SMG", // TrooperMengskRocketGun / TrooperMengskDamage
            new(1, 6, 1, Both, 5, 0.61m), new(1, 6, 1, Ground, 5, 0.61m), new(DsUnitType.Armored, 16, 2), null),
        new(Commander.Mengsk, "Hailstorm Dominion Trooper", "Hailstorm Launcher", // TrooperMengskRocket / TrooperMengskRocketDamage
            null, new(2, 8, 1, Air, 10, 1.07m), null, new(DsUnitType.Armored, 16, 2)),
        new(Commander.Mengsk, "Missile Turret", "Longbolt Missiles", // LongboltMissile / LongboltMissileU
            new(2, 12, 0, Air, 7, 0.86m), new(2, 12, 0, Air, 7, 0.61m)),
        new(Commander.Mengsk, "Shock Division", "90mm Cannons", // SiegeTankMengsk / SiegeTankMengskDamage
            new(1, 25, 0, Ground, 7, 0.74m), new(1, 25, 0, Ground, 7, 0.74m), null, new(DsUnitType.Armored, 40, 0)),
        new(Commander.Mengsk, "Shock Division", "Crucio Shock Cannons", // SiegeTankMengskSieged / SiegeTankMengskSiegedDummy
            new(1, 40, 10, Ground, 7, 2.14m), new(1, 40, 0, Ground, 13, 2.14m)),
        new(Commander.Mengsk, "Supply Bunker", "Ferromag SMG", // BunkerDepotMengskTrooper6 / BunkerDepotMengskTrooperDamage
            null, new(1, 6, 1, Both, 6, 0.1m)),
        new(Commander.Mengsk, "Ultralisk", "Kaiser Blades", // UltraliskMengskKaiserBlades / UltraliskMengskKaiserBladesDamage
            new(1, 35, 4, Ground, 1, 0.61m), new(1, 35, 2, Ground, 1, 0.61m)),

        new(Commander.Nova, "Heavy Siege Tank", "90mm Cannon", // HeavySiegeTank / HeavySiegeTankDamage
            new(1, 25, 3, Ground, 7, 0.74m), new(1, 25, 3, Ground, 7, 0.74m), new(DsUnitType.Armored, 40, 4), new(DsUnitType.Armored, 40, 5)),
        new(Commander.Nova, "Hellbat Ranger", "Napalm Spray", // HellbatRanger / HellbatRangerDamage
            new(1, 27, 3, Ground, 2, 1.43m), new(1, 27, 3, Ground, 2, 1.43m), new(DsUnitType.Light, 45, 5), new(DsUnitType.Light, 45, 3)),
        new(Commander.Nova, "Holo Decoy", "Monomolecular Blade", // HoloDecoy / HoloDecoyDamage
            new(1, 100, 10, Ground, 2, 1.07m), new(1, 100, 10, Ground, 0.5m, 1.07m)),
        new(Commander.Nova, "Marauder Commando", "Punisher Grenades", // MarauderCommando / MarauderCommandoDamage
            new(1, 15, 2, Ground, 6, 1.07m), new(1, 15, 2, Ground, 6, 1.07m), new(DsUnitType.Armored, 30, 3), new(DsUnitType.Armored, 30, 4)),
        new(Commander.Nova, "Missile Turret", "Longbolt Missiles", // LongboltMissile / LongboltMissileU
            new(2, 12, 0, Air, 7, 0.86m), new(2, 12, 0, Air, 7, 0.61m)),
        new(Commander.Nova, "Spec Ops Ghost", "C-10 Canister Rifle", // SpecOpsGhost / SpecOpsGhostDamage
            new(1, 15, 2, Both, 6, 1.07m), new(1, 15, 2, Both, 6, 1.07m), new(DsUnitType.Light, 30, 3), new(DsUnitType.Light, 30, 4)),

        new(Commander.Raynor, "Hyperion", "ATS Laser Battery", // RaynorHyperionGround / RaynorHyperionGroundDamage
            new(1, 20, 0, Ground, 6, 0.21m), new(1, 20, 2, Ground, 6, 0.21m)),
        new(Commander.Raynor, "Missile Turret", "Longbolt Missiles", // LongboltMissile / LongboltMissileU
            new(2, 12, 0, Air, 7, 0.86m), new(2, 12, 0, Air, 7, 0.61m)),
        new(Commander.Raynor, "Spectre", "AGR-14 Gauss Rifle", // Specter / SpecterU
            new(1, 15, 2, Both, 6, 1.43m), new(1, 15, 1, Both, 6, 1.43m)),
        new(Commander.Raynor, "Spider Mine", "Spider Mines", // VultureSpiderMines / VultureSpiderMinesDamage
            new(1, 70, 0, Ground, 0, 1), new(1, 70, 0, Ground, 0, 0.59m)),

        new(Commander.Stetmann, "Mecha Baneling", "Volatile Burst", // BanelingExplodeStetmann / BanelingExplodeLargeDirectStetmann
            new(1, 40, 4, Ground, 0, 4.13m), new(1, 40, 4, Ground, 0, 0.14m)),
        new(Commander.Stetmann, "Mecha Battlecarrier Lord", "Mecha Broodling Strike", // BroodlingStrikeStetmann / BroodlingEscortDamageStetmann
            new(1, 30, 3, Ground, 0, 1.75m), new(1, 30, 3, Ground, 9.5m, 1.79m)),
        new(Commander.Stetmann, "Mecha Broodling", "Mecha Needle Claws", // BroodlingNeedleClawsStetmann
            new(1, 4, 0, Ground, 0, 0.46m), new(1, 4, 1, Ground, 0, 0.46m)),
        new(Commander.Stetmann, "Mecha Ravager", "Mecha Plasma Discharge", // RavagerStetmannPlasmaDischarge / RavagerStetmannDamage
            new(1, 16, 2, Ground, 6, 1.6m), new(1, 16, 2, Ground, 6, 1.14m)),
        new(Commander.Stetmann, "Mecha Roach", "Mecha Acid Saliva", // RoachStetmannAcidSaliva / RoachStetmannDamageRanged
            new(1, 12, 1, Ground, 4, 2), new(1, 12, 1, Ground, 4, 1.43m)),
        new(Commander.Stetmann, "Mecha Spore Crawler", "Mecha Acid Spew", // SporeCrawlerStetmannAcidSpew / SporeCrawlerStetmannU
            new(1, 15, 0, Air, 7, 0.61m), new(1, 20, 0, Air, 7, 0.61m)),

        new(Commander.Stukov, "Aleksander", "Infested Cannon", // StukovAleksanderInfestedCannon / StukovAleksanderInfestedDropPodLaunchMissileDamage
            new(1, 10, 0, Ground, 8, 1.07m), new(1, 10, 1, Ground, 8, 1.07m)),
        new(Commander.Stukov, "Aleksander", "Tentacles", // StukovAleksanderTentacleDisplayWeapon / StukovAleksanderAirStunDamageVisual
            new(4, 10, 1, Air, 5, 0.71m), new(4, 10, 1, Air, 8, 0.71m)),
        new(Commander.Stukov, "Apocalisk", "Apocalisk Blades", // ApocaliskStarlight / ApocaliskStarlightDamage
            new(1, 80, 0, Ground, 1, 0.64m), new(1, 80, 8, Ground, 1, 0.64m)),
        new(Commander.Stukov, "Infested Missile Turret", "Longbolt Missiles", // LongboltMissile / LongboltMissileU
            new(2, 12, 0, Air, 7, 0.86m), new(2, 12, 0, Air, 7, 0.61m)),
        new(Commander.Stukov, "Infested Siege Tank", "Volatile Infested", // InfestedSiegeTankStarlightSieged / VolatileInfestedStarlightDamage
            new(1, 40, 4, Both, 13, 2.14m), new(1, 40, 4, Ground, 13, 2.14m), new(DsUnitType.Structure, 50, 10), new(DsUnitType.Structure, 80, 8)),
        new(Commander.Stukov, "Volatile Infested", "Volatile Burst", // VolatileInfestedStarlight / VolatileInfestedStarlightDamage
            new(1, 40, 4, Ground, 0, 0.71m), new(1, 40, 4, Ground, 0, 0.71m), new(DsUnitType.Structure, 50, 5), new(DsUnitType.Structure, 80, 8)),

        new(Commander.Swann, "Devastation Turret", "Concussive Grenades", // DevastationTurret / DevastationTurretDamage
            new(1, 25, 0, Ground, 6, 1.5m), new(1, 25, 0, Ground, 6, 1.07m)),
        new(Commander.Swann, "Missile Turret", "Longbolt Missiles", // LongboltMissile / LongboltMissileU
            new(2, 12, 0, Air, 7, 0.86m), new(2, 12, 0, Air, 7, 0.61m)),
        new(Commander.Swann, "Thor", "Thors Hammer", // ThorsHammer / ThorsHammerDamage
            new(1, 30, 3, Ground, 7, 0.91m), new(2, 30, 3, Ground, 7, 0.91m)),
        new(Commander.Swann, "Wraith", "Gemini Missiles", // WraithA / WraithAU
            new(2, 5, 1, Air, 5, 0.89m), new(2, 5, 1, Air, 5, 0.89m), new(DsUnitType.Armored, 10, 1), new(DsUnitType.Armored, 10, 2)),

        new(Commander.Tychus, "Auto-Turret", "20mm Gauss Cannon", // TychusAutoTurret / TychusAutoTurretDamage
            new(1, 18, 0, Both, 7, 0.57m), new(1, 18, 0, Both, 7, 0.41m)),
        new(Commander.Tychus, "Miles \"Blaze\" Lewis", "Brimstone Mk. 1 Flamethrower", // TychusBlaze / TychusBlazeDamage
            new(1, 36, 4, Ground, 0, 1), new(1, 36, 4, Ground, 2.5m, 1)),

        new(Commander.Vorazun, "Photon Cannon", "Phase Disruptor", // PhotonCannon / PhotonCannonU
            new(1, 20, 0, Both, 7, 1.25m), new(1, 20, 0, Both, 7, 0.89m)),
        new(Commander.Vorazun, "Shadow Guard", "Shadow Scythe", // ShadowGuard / ShadowGuardDamage
            new(1, 85, 9, Ground, 0, 1.21m), new(1, 85, 5, Ground, 0, 1.21m)),

        new(Commander.Zagara, "Aberration", "Pustulant Smash", // InfestedAbomination
            new(1, 20, 2, Ground, 0, 0.86m), new(1, 20, 2, Ground, 1.5m, 0.86m)),
        new(Commander.Zagara, "Queen", "Acid Spines", // AcidSpines
            new(1, 9, 1, Air, 7, 0.71m), new(1, 9, 1, Air, 8, 0.71m)),
        new(Commander.Zagara, "Scourge", "Suicide", // Suicide / SuicideDamage
            new(1, 110, 11, Air, 0, 0.59m), new(1, 110, 5, Air, 0, 0.59m)),
        new(Commander.Zagara, "Splitterling Spawn", "Volatile Burst", // SplitterlingSpawn / SplitterlingSpawnDamageDirect
            new(1, 5, 1, Ground, 0, 1), new(1, 5, 1, Ground, 0, 1), new(DsUnitType.Structure, 6, 1), new(DsUnitType.Structure, 6, 2)),
        new(Commander.Zagara, "Spore Crawler", "Seeker Spores", // AcidSpew / SporeCrawlerU
            new(1, 15, 0, Air, 7, 0.61m), new(1, 20, 0, Air, 7, 0.61m)),

        new(Commander.Zeratul, "Honor Guard", "Solarite Reaper", // HonorGuard / HonorGuardDamage
            null, new(1, 16, 0, Ground, 0, 0.86m)),
        new(Commander.Zeratul, "Telbrus", "Psi Discharge", // ZeratulSummonKarassPsiDischarge / ZeratulPsiDischargeDamage
            null, new(1, 24, 2, Both, 6, 0.89m)),
        new(Commander.Zeratul, "Void Templar", "Warp Blades", // ZeratulDarkTemplarWarpBlades
            null, new(1, 60, 6, Ground, 0, 0.86m)),
        new(Commander.Zeratul, "Xel'Naga Abrogator", "Purification Nova", // ZeratulDisruptorWeapon / ZeratulPurificationNovaDamage
            null, new(1, 100, 10, Ground, 10, 8.57m)),
        new(Commander.Zeratul, "Xel'Naga Ambusher", "Particle Disruptors", // ZeratulParticleDisruptors / ZeratulParticleDisruptorsU
            null, new(1, 26, 3, Both, 6, 1.03m), null, new(DsUnitType.Armored, 36, 4)),
        new(Commander.Zeratul, "Xel'Naga Enforcer", "Annihilation Cannon", // ZeratulPhaseDisruptorsAir
            null, new(1, 40, 4, Air, 11, 1.56m), null, new(DsUnitType.Armored, 100, 10)),
        new(Commander.Zeratul, "Xel'Naga Enforcer", "Phase Disruptors", // ZeratulPhaseDisruptors
            null, new(1, 20, 2, Ground, 5, 1.04m), null, new(DsUnitType.Armored, 50, 5)),
        new(Commander.Zeratul, "Xel'Naga Shieldguard", "Disruption Beam", // ZeratulDisruptionBeam / ZeratulDisruptionBeamDamage
            null, new(1, 12, 1, Both, 5, 0.71m)),
        new(Commander.Zeratul, "Zeratul", "Master Warp Blade", // ZeratulCoopWeapon / ZeratulCoopDamage
            null, new(1, 100, 10, Ground, 0, 1.07m)),
        new(Commander.Zeratul, "Zeratul", "Psionic Lightning", // ZeratulCoopAA / ZeratulCoopAADamage
            null, new(1, 100, 10, Air, 2, 1.07m)),
    ];
}

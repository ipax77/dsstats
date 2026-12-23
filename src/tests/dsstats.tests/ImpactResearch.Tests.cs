using dsstats.shared;
using dsstats.shared.UpgradeImpact;
using System.Text.Json;

namespace dsstats.tests;

[TestClass]
public class ImpactResearchTests
{
    private static readonly ImpactWeapon Rifle = new(1, "C-14 Gauss Rifle", 1, WeaponTarget.Ground, 6, 1, []);
    private static readonly ImpactUnit Marine = new(1, Commander.Terran, "Marine", 45, 0, 0, 0,
        DsUnitType.Light | DsUnitType.Biological, WeaponTarget.Ground, [Rifle])
    {
        UpgradeNames = ["Combat Shield", "Stimpack"]
    };

    private static UpgradeImpactCalculator Attack(ImpactUnit unit, ImpactUnit target) =>
        ImpactMatchup.Create([unit], [target]).Single().Calculator!;

    [TestMethod]
    public void DefaultsAndOverridesAreIndependentInAMirrorAndRoundTrip()
    {
        var roster = new[] { Marine };
        Dictionary<string, bool> saved = [];
        var a = new ImpactArmy(roster, saved);
        var b = new ImpactArmy(roster, []);
        var shield = a.Research.Single();
        Assert.AreEqual("Combat Shield", shield.Name);
        Assert.IsTrue(a.Enabled(shield));
        Assert.AreEqual(55m, a.Units.Single().Life);
        a.Set(shield, false);
        Assert.AreEqual(45m, Marine.Life);
        Assert.AreEqual(45m, a.Units.Single().Life);
        Assert.AreEqual(55m, b.Units.Single().Life);
        Assert.AreEqual(10L, Attack(a.Units[0], b.Units[0]).Volleys(default));
        Assert.AreEqual(8L, Attack(b.Units[0], a.Units[0]).Volleys(default));
        var restored = JsonSerializer.Deserialize<Dictionary<string, bool>>(JsonSerializer.Serialize(saved))!;
        var reopened = new ImpactArmy(roster, restored);
        Assert.IsFalse(reopened.Enabled(shield));
        reopened.Reset();
        Assert.AreEqual(55m, reopened.Units[0].Life);
        Assert.IsEmpty(restored);
        a.Set(shield, true);
        Assert.IsEmpty(saved);
        Assert.IsEmpty(new ImpactArmy([Marine with { Life = 55 }], []).Research);
        Assert.IsEmpty(new ImpactArmy([Marine with { Commander = Commander.Nova }], []).Research);
    }

    [TestMethod]
    public void ActiveStimpackChargesLifeOnceAndShortensBothWeaponIntervals()
    {
        var marine = Marine with { Weapons = [Rifle with { IntervalSeconds = 0.61m }] };
        var marauder = Marine with { Name = "Marauder", Id = 2, Life = 125,
            UpgradeNames = ["Stimpack"], Weapons = [Rifle with { IntervalSeconds = 1.07m }] };
        var army = new ImpactArmy([marine, marauder], []);
        var stim = army.Research.Single(x => x.ActiveAbility);
        Assert.IsFalse(army.Enabled(stim));
        army.Set(stim, true);
        army.Set(stim, true);
        Assert.AreEqual(45m, army.Units[0].Life);
        Assert.AreEqual(105m, army.Units[1].Life);
        Assert.AreEqual(0.61m / 1.5m, army.Units[0].Weapons.Single().IntervalSeconds);
        Assert.AreEqual(1.07m / 1.5m, army.Units[1].Weapons.Single().IntervalSeconds);
        Assert.AreEqual(6, Attack(army.Units[0], Marine).Damage);
        army.Set(army.Research.Single(x => x.Name == "Combat Shield"), false);
        Assert.AreEqual(35m, army.Units[0].Life);
        army.Reset();
        Assert.AreEqual(55m, army.Units[0].Life);
        Assert.AreEqual(0.61m, army.Units[0].Weapons.Single().IntervalSeconds);
    }

    [TestMethod]
    public void OnePurchaseUsesDifferentBonusesAndPreservesExistingTotals()
    {
        var car = Marine with
        {
            Name = "Hellion", UpgradeNames = ["Infernal Pre-Igniter"],
            Weapons = [Rifle with { Name = "Infernal Flamethrower", Damage = 8, Bonuses = [new(DsUnitType.Light, 14, 2)] }]
        };
        var bat = car with { Name = "Hellbat", Id = 2, Weapons = [Rifle with { Name = "Napalm Spray", Damage = 18 }] };
        var army = new ImpactArmy([car, bat], []);
        var item = army.Research.Single();
        army.Set(item, true);
        army.Set(item, true);
        var hit = Attack(army.Units[0], Marine);
        Assert.AreEqual(19, hit.Damage);
        Assert.AreEqual(2, hit.Scaling);
        Assert.AreEqual(30, Attack(army.Units[1], Marine).Damage);
        Assert.AreEqual(8, Attack(army.Units[0], Marine with { Attributes = DsUnitType.Armored }).Damage);
        Assert.AreEqual(14, Attack(car, Marine).Damage);
        army.Reset();
        Assert.AreEqual(18, Attack(army.Units[1], Marine).Damage);
    }

    [TestMethod]
    public void ShieldAndShieldArmorResearchStackWithoutChangingLifeArmor()
    {
        var supplicant = Marine with { Commander = Commander.Alarak, Name = "Supplicant",
            Life = 75, Shields = 125, UpgradeNames = ["Blood Shields", "Soul Augmentation"] };
        var army = new ImpactArmy([supplicant], []);
        foreach (var item in army.Research) army.Set(item, true);
        var attack = Attack(Marine, army.Units.Single());
        Assert.AreEqual(150, attack.Shields);
        Assert.AreEqual(2, attack.ShieldArmor);
        Assert.AreEqual(0, attack.Armor);
        Assert.AreEqual(51L, attack.Volleys(default));
    }

    [TestMethod]
    public void ModeAndLevelRequirementsApplyOnlyToEligibleWeapons()
    {
        var tank = Marine with { Commander = Commander.Swann, Name = "Siege Tank",
            UpgradeNames = ["Maelstrom Rounds"], Weapons = [
                Rifle with { Name = "90mm Cannons", Damage = 15 },
                Rifle with { Id = 2, Name = "Crucio Shock Cannons", Damage = 35 }] };
        var drill = tank with { Id = 2, Name = "Drakken Laser Drill",
            UpgradeNames = ["Laser Drill Level 1", "Laser Drill Level 2"],
            Weapons = [Rifle with { Name = "Ventorini Beam", Damage = 20, Scaling = 0 }] };
        var army = new ImpactArmy([tank, drill], []);
        var level1 = army.Research.Single(x => x.Name == "Laser Drill Level 1");
        var level2 = army.Research.Single(x => x.Name == "Laser Drill Level 2");
        Assert.IsFalse(army.CanSelect(level2));
        army.Set(level1, true);
        army.Set(level2, true);
        Assert.AreEqual(50, Attack(army.Units[1], Marine).Damage);
        army.Set(level1, false);
        Assert.IsFalse(army.Enabled(level2));
        Assert.AreEqual(20, Attack(army.Units[1], Marine).Damage);
        army.Set(army.Research.Single(x => x.Name == "Maelstrom Rounds"), true);
        var pairs = ImpactMatchup.Create([army.Units[0]], [Marine with { Armor = 3, Life = 70 }]).ToArray();
        Assert.AreEqual(0, pairs[0].Calculator!.ExtraHit);
        Assert.AreEqual("Siege mode", pairs[1].Form);
        // Two separate hits do 37 + 32, so one volley falls just short.
        Assert.AreEqual(2L, pairs[1].Calculator!.Volleys(default));
    }

    [TestMethod]
    public void ConditionalDefensesResolvePerHitAndFractionalLifeIsPreserved()
    {
        var shooter = Marine with { Weapons = [Rifle with { Hits = 2, Damage = 10 }] };
        var target = Marine with { Life = 40, ArmorBelowHalf = 6 };
        // At exactly 50% the third hit still does 10, followed by three hits of 4.
        Assert.AreEqual(3L, Attack(shooter, target).Volleys(default));
        Assert.AreEqual(4L, Attack(shooter, Marine with { Life = 45.5m, DamageReductionPercent = 25 }).Volleys(default));
        Assert.AreEqual(5L, Attack(shooter, Marine with { DamageCap = 5 }).Volleys(default));
        Assert.AreEqual(3L, Attack(shooter, Marine with { Life = 40.5m }).Volleys(default));
    }

    [TestMethod]
    public void CommanderVariantsUseIndependentRulesAndGuardAgainstPatchedBaseDamage()
    {
        var ranger = Marine with
        {
            Commander = Commander.Nova, Name = "Hellbat Ranger", UpgradeNames = ["Infernal Pre-Igniter"],
            Weapons = [Rifle with { Name = "Napalm Spray", Damage = 27, Bonuses = [new(DsUnitType.Light, 45, 5)] }]
        };
        var army = new ImpactArmy([ranger], []);
        army.Set(army.Research.Single(), true);
        Assert.AreEqual(60, Attack(army.Units[0], Marine).Damage);
        Assert.AreEqual(27, Attack(army.Units[0], Marine with { Attributes = DsUnitType.Armored }).Damage);
        var updated = ranger with { Weapons = [ranger.Weapons[0] with { Bonuses = [new(DsUnitType.Light, 60, 5)] }] };
        Assert.IsEmpty(ImpactResearch.Available([updated]));
    }

    [TestMethod]
    public void SharedPurchaseCanAffectUnitsWithoutTheirOwnResearchLink()
    {
        var units = new[] { "Fenix - Praetor", "Fenix - Dragoon", "Fenix - Arbiter" };
        string[] weapons = ["Purifier Blades", "Phase Disruptor", "Warspace Cannon"];
        var army = new ImpactArmy(units.Select((name, i) => Marine with
        {
            Commander = Commander.Fenix, Name = name, Id = i + 1,
            UpgradeNames = i == 1 ? ["Purifier Armaments"] : [],
            Weapons = [Rifle with { Name = weapons[i], Damage = i == 1 ? 55 : 35 }]
        }).ToList(), []);
        army.Set(army.Research.Single(), true);
        CollectionAssert.AreEqual(new[] { 50, 70, 50 }, army.Units.Select(u => Attack(u, Marine).Damage).ToArray());
    }

    [TestMethod]
    public void NeosteelUsesTheCorrectedMissileTurretArmor()
    {
        var bunker = Marine with { Commander = Commander.Mengsk, Name = "Supply Bunker",
            Life = 400, Armor = 1, UpgradeNames = ["Neosteel Fortified Armor"] };
        var turret = bunker with { Name = "Missile Turret", Id = 2, Life = 250 };
        var artillery = bunker with { Name = "Earthsplitter Ordnance", Id = 3 };
        var army = new ImpactArmy([bunker, turret, artillery], []);
        army.Set(army.Research.Single(), true);
        Assert.AreEqual(450m, army.Units.Single(u => u.Id == 2).Life);
        Assert.IsTrue(army.Units.All(u => u.Armor == 3));
    }

    [TestMethod]
    public void NewShieldsAndWeaponUnlocksApplyInBothDirections()
    {
        var intercessor = Marine with { Commander = Commander.Mengsk, Name = "Imperial Intercessor",
            Life = 150, Weapons = [], UpgradeNames = ["Scatter Veil"] };
        var defender = new ImpactArmy([intercessor], []);
        defender.Set(defender.Research.Single(), true);
        Assert.AreEqual(100, Attack(Marine, defender.Units[0]).Shields);
        Assert.IsEmpty(ImpactMatchup.Create(defender.Units, [Marine]));

        var ship = Marine with { Commander = Commander.Horner, Name = "Sovereign Battlecruiser",
            UpgradeNames = ["Overcharged Reactor"], Weapons = [
                Rifle with { Name = "ATX Laser Battery" }, Rifle with { Id = 2, Name = "Mini Yamato Gun" }] };
        var army = new ImpactArmy([ship], []);
        Assert.AreEqual("ATX Laser Battery", army.Units[0].Weapons.Single().Name);
        army.Set(army.Research.Single(), true);
        Assert.AreEqual(2, army.Units[0].Weapons.Count);
        army.Reset();
        Assert.AreEqual(1, army.Units[0].Weapons.Count);
        Assert.AreEqual(2, ship.Weapons.Count);
    }

    [TestMethod]
    public void UnlockingAWeaponChangesOnlyEligibleMatchups()
    {
        var walker = Marine with { Name = "Wrathwalker", Commander = Commander.Alarak,
            Weapons = [Rifle with { Name = "Charged Blast" }], UpgradeNames = ["Aerial Tracking"] };
        var air = Marine with { Movement = WeaponTarget.Air };
        var army = new ImpactArmy([walker], []);
        Assert.IsEmpty(ImpactMatchup.Create(army.Units, [air]));
        army.Set(army.Research.Single(), true);
        Assert.AreEqual(2, ImpactMatchup.Create(army.Units, [Marine, air]).Count());
        army.Reset();
        Assert.IsEmpty(ImpactMatchup.Create(army.Units, [air]));
    }
}

using dsstats.api.Controllers;
using dsstats.db.UnitModels;
using dsstats.shared;
using dsstats.shared.UpgradeImpact;
using dsstats.weblib.UpgradeImpact;
using Microsoft.AspNetCore.Mvc;

namespace dsstats.tests;

public sealed partial class BuildsServiceTests
{
    [TestMethod]
    public async Task UpgradeImpactCompositionUsesOnlyThePairsRecordedTogether()
    {
        await using var f = await TestFixture.CreateAsync();
        foreach (var (name, commander, health, damage) in new[]
        {
            ("Adept", Commander.Protoss, 70, 22), ("Stalker", Commander.Protoss, 80, 17),
            ("Marine", Commander.Terran, 45, 6), ("Marauder", Commander.Terran, 125, 10)
        })
        {
            var unit = new DsUnit
            {
                Commander = commander, Name = name, MovementType = WeaponTarget.Ground,
                Cost = 100, Life = health, UnitType = DsUnitType.Light,
                Weapons = [new DsWeapon { Name = name + " weapon", Attacks = 1, Damage = damage,
                    DamagePerUpgrade = 2, AttackSpeed = 1, CanTarget = WeaponTarget.Ground }]
            };
            if (name == "Marine") unit.Upgrades = [new DsUpgrade { Commander = commander, Upgrade = "Combat Shield" }];
            f.Context.DsUnits.Add(unit);
        }
        for (int id = 1; id <= 2; id++)
        {
            await f.SeedReplayPlayerAsync(id, id * 1000 + 1, Commander.Protoss, Commander.Terran,
                gametime: DateTime.UtcNow.AddDays(-1), min5Units: [(id == 1 ? "Adept" : "Stalker", 3)],
                upgrades: [("ProtossGroundWeaponsLevel1", 400)]);
            var enemy = AddPosition(f, id, 4, Commander.Terran, id == 1 ? "Marine" : "Marauder");
            enemy.OppRace = Commander.Protoss;
            await f.AddUpgradeAsync(enemy.ReplayPlayerId, "ShieldWall", 400);
        }
        var builds = PriorityBuilds();
        builds.Interest = Commander.Protoss;
        builds.Versus = Commander.Terran;
        var request = new UpgradePriorityRequest(builds, true);
        async Task<UpgradeGain> Step(UpgradePriorityRequest r) =>
            (await f.Service.GetUpgradePriorities(r)).Rankings.Single(x => x.Name == "Ground Weapons").Levels[0];
        var observed = await Step(request);
        Assert.AreEqual(2, observed.Samples);
        Assert.AreEqual(2, observed.Changes.Length);
        Assert.IsTrue(observed.Changes.All(c => c.Comparable == 1 && c.Changed == 1));
        var overridden = await Step(request with { Enemy = new() { ["Combat Shield"] = 1 } });
        Assert.AreEqual("Marauder", overridden.Changes.Single().Target);
        Assert.AreEqual("Marine", (await Step(request)).Changes.Single(c => c.Attacker == "Adept").Target);
    }

    [TestMethod]
    public void UpgradeImpactMirrorLinkKeepsResearchSeparateAndRejectsStaleResults()
    {
        var request = new ImpactSelection(1, 1, 1, "", "", ImpactAxis.Armor, default, 8, 9,
            new() { ["combat-shield"] = true }, new() { ["combat-shield"] = false });
        string Encode(ImpactSelection value) => System.Text.Json.JsonSerializer.Serialize(value);
        Assert.IsNotNull(ImpactSelection.Open(Encode(request), [Marine], [Marine], out var attack, out var defense));
        Assert.AreEqual((55m, 45m), (attack!.Units.Single().Life, defense!.Units.Single().Life));
        Assert.IsNull(ImpactSelection.Open(Encode(request with { After = 8 }), [Marine], [Marine], out _, out _));
        Assert.IsNull(ImpactSelection.Open(Encode(request with { Levels = new(0, 3, 0) }), [Marine], [Marine], out _, out _));
    }

    [TestMethod]
    public async Task UpgradeImpactLoadsOnlyRequestedRostersWithNestedWeaponData()
    {
        await using var fixture = await TestFixture.CreateAsync();
        fixture.Context.DsUnits.AddRange(
            new DsUnit
            {
                Commander = Commander.Protoss, Name = "Adept", MovementType = WeaponTarget.Ground,
                Life = 70, Shields = 70, Armor = 1, ShieldArmor = 2,
                Weapons = [new DsWeapon
                {
                    Name = "Glaive Cannon", Damage = 10, Attacks = 1, DamagePerUpgrade = 1, AttackSpeed = 1.61f,
                    CanTarget = WeaponTarget.Ground,
                    BonusDamages = [new BonusDamage { UnitType = DsUnitType.Light, Damage = 22, PerUpgrade = 2 }]
                }]
            },
            new DsUnit { Commander = Commander.Zerg, Name = "Zergling", Life = 35 },
            new DsUnit { Commander = Commander.Terran, Name = "Marine", Life = 45,
                Upgrades = [new DsUpgrade { Commander = Commander.Terran, Upgrade = "Combat Shield" }] });
        await fixture.Context.SaveChangesAsync();

        var service = fixture.Service;
        var request = new UpgradeImpactRequest(Commander.Protoss, Commander.Zerg);
        var units = await service.GetUpgradeImpactRosters(request);
        Assert.AreEqual(2, units.Count);
        var adept = units.Single(u => u.Name == "Adept");
        Assert.AreEqual(2, adept.ShieldArmor);
        Assert.AreEqual(70, adept.Shields);
        Assert.AreEqual(1.61m, adept.Weapons.Single().IntervalSeconds);
        Assert.AreEqual(new ImpactBonus(DsUnitType.Light, 22, 2), adept.Weapons.Single().Bonuses.Single());
        Assert.IsEmpty(units.Single(u => u.Name == "Zergling").Weapons);
        var terran = await service.GetUpgradeImpactRosters(new(Commander.Terran, Commander.Terran));
        Assert.AreEqual("Combat Shield", terran.Single().UpgradeNames.Single());
        Assert.AreEqual(55m, new ImpactArmy(terran, []).Units.Single().Life);
        Assert.AreEqual(1, (await service.GetUpgradeImpactRosters(new(Commander.Zerg, Commander.Zerg))).Count);
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            service.GetUpgradeImpactRosters(request, new CancellationToken(true)));

        var controller = new BuildsController(service, fixture.UnitLifeCostService);
        Assert.IsInstanceOfType<BadRequestObjectResult>(
            (await controller.GetUpgradeImpactRosters(request with { Defender = Commander.Random })).Result);
        Assert.IsInstanceOfType<BadRequestObjectResult>(
            (await controller.GetUpgradeImpactRosters(request with { Attacker = Commander.None })).Result);
        Assert.AreEqual(21, Enum.GetValues<Commander>().Count(UpgradeImpactRequest.IsSelectable));
    }
}

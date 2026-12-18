using dsstats.api.Controllers;
using dsstats.db.UnitModels;
using dsstats.shared;
using dsstats.shared.UpgradeImpact;
using Microsoft.AspNetCore.Mvc;

namespace dsstats.tests;

public sealed partial class BuildsServiceTests
{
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

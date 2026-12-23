using dsstats.db;
using dsstats.db.UnitModels;
using dsstats.migrations.mysql.Migrations;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace dsstats.tests;

public sealed partial class PlayerReplayCountsMySqlTests
{
    private static async Task ApplyCommanderWeapons(DsstatsContext db, bool rollback = false)
    {
        var migration = new CommanderWeaponCorrections();
        var operations = rollback ? migration.DownOperations : migration.UpOperations;
        foreach (var command in db.GetService<IMigrationsSqlGenerator>().Generate(operations, migration.TargetModel))
            await db.Database.ExecuteSqlRawAsync(command.CommandText);
    }

    [TestMethod]
    public async Task CommanderWeapons_CorrectsKnownProfilesWithoutReplacingNewerStats()
    {
        await using var fixture = await Fixture.Create();
        await using var db = fixture.CreateContext();
        static DsWeapon Disruptor(int damage) => new()
        {
            Name = "Particle Disruptor", Range = 6, AttackSpeed = 1.03f, Damage = damage,
            DamagePerUpgrade = 1, CanTarget = WeaponTarget.Air | WeaponTarget.Ground
        };
        var slayer = new DsUnit { Commander = Commander.Alarak, Name = "Slayer", Weapons = [Disruptor(13)] };
        var enforcer = new DsUnit { Commander = Commander.Zeratul, Name = "Xel'Naga Enforcer" };
        var trooper = new DsUnit
        {
            Commander = Commander.Mengsk, Name = "Hailstorm Dominion Trooper",
            Weapons = [new()
            {
                Name = "Ferromag SMG", Attacks = 1, Damage = 6, DamagePerUpgrade = 1, Range = 5, AttackSpeed = 0.61f,
                CanTarget = WeaponTarget.Ground | WeaponTarget.Air,
                BonusDamages = [new() { UnitType = DsUnitType.Armored, Damage = 16, PerUpgrade = 2 }]
            }]
        };
        var other = new DsUnit { Commander = Commander.Protoss, Name = "Slayer", Weapons = [Disruptor(13)] };
        db.DsUnits.AddRange(slayer, enforcer, trooper, other);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await ApplyCommanderWeapons(db);
        await ApplyCommanderWeapons(db);
        var weapons = await db.DsWeapons.AsNoTracking().Include(w => w.BonusDamages).ToListAsync();
        Assert.AreEqual(6, weapons.Count);
        var shot = weapons.Single(w => w.DsUnitId == slayer.DsUnitId);
        Assert.AreEqual((1, 13, 1), (shot.Attacks, shot.Damage, shot.DamagePerUpgrade));
        var armored = shot.BonusDamages.Single();
        Assert.AreEqual((DsUnitType.Armored, 18, 2), (armored.UnitType, armored.Damage, armored.PerUpgrade));
        Assert.AreEqual(0, weapons.Single(w => w.DsUnitId == other.DsUnitId).Attacks);
        var air = weapons.Single(w => w.DsUnitId == enforcer.DsUnitId && w.CanTarget == WeaponTarget.Air);
        Assert.AreEqual((40, 100, 10), (air.Damage, air.BonusDamages.Single().Damage, air.BonusDamages.Single().PerUpgrade));
        var gun = weapons.Single(w => w.Name == "Ferromag SMG");
        Assert.AreEqual(WeaponTarget.Ground, gun.CanTarget);
        Assert.AreEqual(0, gun.BonusDamages.Count);
        var launcher = weapons.Single(w => w.Name == "Hailstorm Launcher");
        Assert.AreEqual((WeaponTarget.Air, 2, 16), (launcher.CanTarget, launcher.Attacks, launcher.BonusDamages.Single().Damage));

        await ApplyCommanderWeapons(db, rollback: true);
        Assert.AreEqual(3, await db.DsWeapons.CountAsync());
        Assert.AreEqual(0, (await db.DsWeapons.SingleAsync(w => w.DsUnitId == slayer.DsUnitId)).Attacks);
        Assert.AreEqual(16, (await db.BonusDamages.SingleAsync()).Damage);

        await db.DsWeapons.Where(w => w.DsUnitId == slayer.DsUnitId).ExecuteUpdateAsync(s => s.SetProperty(w => w.Damage, 17));
        await ApplyCommanderWeapons(db);
        var revised = await db.DsWeapons.AsNoTracking().Include(w => w.BonusDamages)
            .SingleAsync(w => w.DsUnitId == slayer.DsUnitId);
        Assert.AreEqual((17, 0, 0), (revised.Damage, revised.Attacks, revised.BonusDamages.Count));
    }
}

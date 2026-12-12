using dsstats.db;
using dsstats.db.UnitModels;
using dsstats.dbServices;
using dsstats.dbServices.Builds;
using dsstats.migrations.mysql.Migrations;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Caching.Memory;

namespace dsstats.tests;

[TestClass]
public sealed class StandardUnitDetailsMigrationTests
{
    private const string Previous = "20261209000000_SessionRatingMode";
    private const string Current = "20261211000000_StandardUnitDetails";

    [TestMethod]
    public void MySqlGeneratesImportAndRollbackScripts()
    {
        var options = new DbContextOptionsBuilder<DsstatsContext>()
            .UseMySql("Server=localhost;Database=dsstats", new MySqlServerVersion(new Version(8, 4, 0)),
                o => o.MigrationsAssembly("dsstats.migrations.mysql"))
            .Options;
        using var db = new DsstatsContext(options);
        var migrator = db.GetService<IMigrator>();
        StringAssert.Contains(migrator.GenerateScript(Previous, Current), "INSERT INTO `DsWeapons`");
        StringAssert.Contains(migrator.GenerateScript(Current, Previous), "DELETE FROM `DsWeapons`");
    }
}

public sealed partial class PlayerReplayCountsMySqlTests
{
    private static async Task ApplyStandardUnitDetails(DsstatsContext db, bool rollback = false)
    {
        var migration = new StandardUnitDetails();
        var operations = rollback ? migration.DownOperations : migration.UpOperations;
        var generator = db.GetService<IMigrationsSqlGenerator>();
        foreach (var command in generator.Generate(operations, migration.TargetModel))
            await db.Database.ExecuteSqlRawAsync(command.CommandText);
    }

    [TestMethod]
    public async Task StandardUnits_PopulatesTheFullCatalogAndReturnsDetailsThroughBuildsService()
    {
        await using var fixture = await Fixture.Create();
        await using var db = fixture.CreateContext();

        void AddUnits(Commander race, string names)
        {
            foreach (var name in names.Split(", "))
                db.DsUnits.Add(new DsUnit { Commander = race, Name = name });
        }

        AddUnits(Commander.Zerg, "Baneling, Brood Lord, Corruptor, Hydralisk, Infestor, Lurker, Mutalisk, Overseer, Queen, Ravager, Roach, Swarm Host, Ultralisk, Viper, Zergling");
        AddUnits(Commander.Terran, "Banshee, Battlecruiser, Cyclone, Ghost, Hellbat, Hellion, Liberator, Marauder, Marine, Medivac, Raven, Reaper, Siege Tank, Thor, Viking, Widow Mine");
        AddUnits(Commander.Protoss, "Adept, Archon, Carrier, Colossus, Dark Templar, Disruptor, High Templar, Immortal, Mothership, Observer, Oracle, Phoenix, Sentry, Stalker, Tempest, Void Ray, Zealot");
        await db.SaveChangesAsync();
        await ApplyStandardUnitDetails(db);

        Assert.AreEqual(48, await db.DsUnits.CountAsync(u => u.Weapons.Any() || u.Abilities.Any() || u.Upgrades.Any()));
        Assert.AreEqual(48, await db.DsWeapons.CountAsync());
        Assert.AreEqual(22, await db.BonusDamages.CountAsync());
        Assert.AreEqual(44, await db.DsUpgrades.CountAsync());
        Assert.AreEqual(80, await db.DsAbilities.CountAsync());
        Assert.IsFalse(await db.DsAbilities.AnyAsync(a => !a.DsUnits.Any() || a.DsUnits.Any(u => u.Commander != a.Commander)));
        Assert.IsFalse(await db.DsUnits.AnyAsync(u => u.Upgrades.Any(x => x.Commander != u.Commander)));

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var factory = new TestDbContextFactory<DsstatsContext>((DbContextOptions<DsstatsContext>)db.GetService<IDbContextOptions>());
        var service = new BuildsService(factory, cache, new UnitLifeCostService(factory, cache));
        var ids = await db.DsUnits.ToDictionaryAsync(u => u.Name, u => u.DsUnitId);
        var marine = await service.GetUnit(ids["Marine"]);
        Assert.AreEqual(WeaponTarget.Air | WeaponTarget.Ground, marine.Weapons.Single().CanTarget);
        Assert.AreEqual(0.61f, marine.Weapons.Single().AttackSpeed);
        Assert.AreEqual(50, marine.Upgrades.Single(x => x.Upgrade == "Combat Shield").Cost);
        Assert.AreEqual("Stimpack", marine.Abilities.Single().Requirements);

        var colossus = await service.GetUnit(ids["Colossus"]);
        Assert.AreEqual(75, colossus.Upgrades.Single().Cost);
        Assert.AreEqual(15, colossus.Weapons.Single().BonusDamages.Single(x => x.UnitType == DsUnitType.Light).Damage);
        var infestor = await service.GetUnit(ids["Infestor"]);
        Assert.AreEqual(10, infestor.Abilities.Single(x => x.Name == "Fungal Growth").CastRange);
        Assert.AreEqual(3, infestor.Upgrades.Single(x => x.Upgrade == "Neural Parasite").RequiredTier);
        Assert.AreEqual(3, (await service.GetUnit(ids["Thor"])).Weapons.Count);
        Assert.AreEqual(0, (await service.GetUnit(ids["Observer"])).Weapons.Count);

        await ApplyStandardUnitDetails(db, rollback: true);
        Assert.AreEqual(48, await db.DsUnits.CountAsync());
        Assert.AreEqual(0, await db.DsWeapons.CountAsync());
        Assert.AreEqual(0, await db.BonusDamages.CountAsync());
        Assert.AreEqual(0, await db.DsAbilities.CountAsync());
        Assert.AreEqual(0, await db.DsUpgrades.CountAsync());
        Assert.AreEqual(0, await db.Set<Dictionary<string, object>>("DsAbilityDsUnit").CountAsync());
    }

    [TestMethod]
    public async Task PartialCatalog_PreservesExistingDetailsAndSameNamedCommanderUnitsOnRollback()
    {
        await using var fixture = await Fixture.Create();
        await using var db = fixture.CreateContext();
        var standard = new DsUnit
        {
            DsUnitId = 812, Commander = Commander.Terran, Name = "Marauder", Cost = 99,
            Weapons = [new() { Name = "Punisher Grenades", Damage = 11 }],
            Abilities = [new() { Name = "Stimpack", Commander = Commander.Terran, Description = "Existing" }],
            Upgrades = [new() { Upgrade = "Stimpack", Commander = Commander.Terran, Cost = 123 }]
        };
        db.DsUnits.AddRange(standard, new DsUnit { Commander = Commander.Raynor, Name = "Marauder" });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await ApplyStandardUnitDetails(db);
        Assert.AreEqual(1, await db.DsWeapons.CountAsync());
        Assert.AreEqual(20, (await db.BonusDamages.SingleAsync()).Damage);
        Assert.AreEqual(2, await db.DsAbilities.CountAsync());
        Assert.AreEqual(2, await db.DsUpgrades.CountAsync());
        Assert.IsFalse(await db.DsUnits.AnyAsync(u => u.Commander == Commander.Raynor &&
            (u.Weapons.Any() || u.Upgrades.Any() || u.Abilities.Any())));

        await ApplyStandardUnitDetails(db, rollback: true);
        Assert.AreEqual(0, await db.BonusDamages.CountAsync());
        Assert.AreEqual(11, (await db.DsWeapons.SingleAsync()).Damage);
        Assert.AreEqual(123, (await db.DsUpgrades.SingleAsync()).Cost);
        var original = await db.DsAbilities.Include(a => a.DsUnits).SingleAsync();
        Assert.AreEqual("Existing", original.Description);
        Assert.AreEqual(99, original.DsUnits.Single().Cost);
    }
}

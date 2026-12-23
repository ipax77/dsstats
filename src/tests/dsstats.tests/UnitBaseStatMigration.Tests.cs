using System.Globalization;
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
    private static async Task<int> ApplyUnitBaseStats(DsstatsContext db, bool rollback = false)
    {
        var migration = new UnitBaseStatCorrections();
        var operations = rollback ? migration.DownOperations : migration.UpOperations;
        int affected = 0;
        foreach (var command in db.GetService<IMigrationsSqlGenerator>().Generate(operations, migration.TargetModel))
            affected += await db.Database.ExecuteSqlRawAsync(command.CommandText);
        return affected;
    }

    [TestMethod]
    public async Task UnitBaseStats_MatchesAllAuditedValuesAndRollsBack()
    {
        await using var fixture = await Fixture.Create();
        await using var db = fixture.CreateContext();
        var path = Path.Combine(AppContext.BaseDirectory, "testdata", "unit-base-stat-audit.tsv");
        var audit = File.ReadLines(path).Skip(1).Select(line => line.Split('\t'))
            .Select(f => new { Commander = Enum.Parse<Commander>(f[0]), Name = f[1], Field = f[2],
                Before = Parse(f[2], f[3]), After = Parse(f[2], f[4]) }).ToArray();

        static object Parse(string field, string value) => field switch
        {
            nameof(DsUnit.Speed) => float.Parse(value, CultureInfo.InvariantCulture),
            nameof(DsUnit.MovementType) => Enum.Parse<WeaponTarget>(value),
            _ => int.Parse(value, CultureInfo.InvariantCulture)
        };

        Assert.AreEqual(85, audit.Length);
        foreach (var group in audit.GroupBy(x => (x.Commander, x.Name)))
        {
            var entry = db.DsUnits.Add(new DsUnit { Commander = group.Key.Commander, Name = group.Key.Name });
            foreach (var item in group)
                entry.Property(item.Field).CurrentValue = item.Before;
        }
        Assert.AreEqual(61, db.DsUnits.Local.Count);
        await db.SaveChangesAsync();

        async Task Check(bool original)
        {
            db.ChangeTracker.Clear();
            var units = await db.DsUnits.ToDictionaryAsync(u => (u.Commander, u.Name));
            foreach (var item in audit)
            {
                var entry = db.Entry(units[(item.Commander, item.Name)]);
                Assert.AreEqual(original ? item.Before : item.After, entry.Property(item.Field).CurrentValue,
                    $"{item.Commander} {item.Name} {item.Field}");
            }
        }

        Assert.AreEqual(85, await ApplyUnitBaseStats(db));
        Assert.AreEqual(0, await ApplyUnitBaseStats(db));
        await Check(original: false);
        Assert.AreEqual(85, await ApplyUnitBaseStats(db, rollback: true));
        await Check(original: true);
    }

    [TestMethod]
    public async Task UnitBaseStats_SkipsDuplicateProfilesAndProtectsUnrelatedOrNewerValues()
    {
        await using var fixture = await Fixture.Create();
        await using var db = fixture.CreateContext();
        db.DsUnits.AddRange(
            new DsUnit { Commander = Commander.Terran, Name = "Cyclone", Cost = 125, Life = 160, HealthRegen = 2 },
            new DsUnit { Commander = Commander.Swann, Name = "Cyclone", Cost = 125, Life = 130 },
            new DsUnit { Commander = Commander.Stetmann, Name = "Mecha Hydralisk", Life = 850 },
            new DsUnit { Commander = Commander.Stetmann, Name = "Mecha Hydralisk", Life = 850 });
        await db.SaveChangesAsync();

        Assert.AreEqual(2, await ApplyUnitBaseStats(db));
        var units = await db.DsUnits.AsNoTracking().ToListAsync();
        var cyclone = units.Single(u => u.Commander == Commander.Terran);
        Assert.AreEqual((140, 160, 1, 2f), (cyclone.Cost, cyclone.Life, cyclone.Armor, cyclone.HealthRegen));
        var swann = units.Single(u => u.Commander == Commander.Swann);
        Assert.AreEqual((125, 130, 0), (swann.Cost, swann.Life, swann.Armor));
        Assert.AreEqual(2, units.Count(u => u.Life == 850));

        await db.DsUnits.Where(u => u.Commander == Commander.Terran).ExecuteUpdateAsync(s => s.SetProperty(u => u.Cost, 155));
        Assert.AreEqual(1, await ApplyUnitBaseStats(db, rollback: true));
        var restored = await db.DsUnits.AsNoTracking().SingleAsync(u => u.Commander == Commander.Terran);
        Assert.AreEqual((155, 160, 0), (restored.Cost, restored.Life, restored.Armor));
    }
}

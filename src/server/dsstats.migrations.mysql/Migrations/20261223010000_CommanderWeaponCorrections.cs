using dsstats.db;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using static System.FormattableString;

namespace dsstats.migrations.mysql.Migrations;

[DbContext(typeof(DsstatsContext))]
[Migration("20261223010000_CommanderWeaponCorrections")]
public sealed partial class CommanderWeaponCorrections : Migration
{
    // Match imported rows by profile. Reserve independent keys only for rows we add.
    private const int FirstId = -1223001;

    private static string Quote(string text) => $"'{text.Replace("'", "''")}'";

    private static string Match(Stats s) => Invariant($"""
        w.`Attacks` = {s.Hits} AND w.`Damage` = {s.Damage} AND w.`DamagePerUpgrade` = {s.Scaling}
        AND w.`CanTarget` = {(int)s.Targets} AND ABS(w.`Range` - {s.Range}) < 0.0001
        AND ABS(w.`AttackSpeed` - {s.Interval}) < 0.0001
        """);

    protected override void Up(MigrationBuilder migrationBuilder) => Apply(migrationBuilder, rollback: false);
    protected override void Down(MigrationBuilder migrationBuilder) => Apply(migrationBuilder, rollback: true);

    private static void Apply(MigrationBuilder builder, bool rollback)
    {
        for (int i = 0; i < Changes.Length; i++)
        {
            var change = Changes[i];
            int id = FirstId - i;
            // Some imports have multiple profiles with the same name (e.g. Nova's Railgun Turret).
            string unit = $"""
                u.`Commander` = {(int)change.Commander} AND u.`Name` = {Quote(change.Unit)}
                AND NOT EXISTS (SELECT 1 FROM `DsUnits` duplicateUnit
                    WHERE duplicateUnit.`Commander` = u.`Commander` AND duplicateUnit.`Name` = u.`Name`
                    AND duplicateUnit.`DsUnitId` <> u.`DsUnitId`)
                """;
            string original = Quote(change.Weapon);
            string revised = Quote(change.Rename ?? change.Weapon);
            string name = rollback ? original : revised;
            string previousName = rollback ? revised : original;
            var before = rollback ? change.After : change.Before;
            var after = rollback ? change.Before : change.After;

            if (before is null)
            {
                var s = change.After;
                builder.Sql(Invariant($"""
                    INSERT INTO `DsWeapons` (`DsWeaponId`, `DsUnitId`, `Name`, `Attacks`, `Damage`,
                        `DamagePerUpgrade`, `CanTarget`, `Range`, `AttackSpeed`)
                    SELECT {id}, u.`DsUnitId`, {name}, {s.Hits}, {s.Damage}, {s.Scaling},
                        {(int)s.Targets}, {s.Range}, {s.Interval}
                    FROM `DsUnits` u
                    LEFT JOIN `DsWeapons` w ON w.`DsUnitId` = u.`DsUnitId` AND w.`Name` = {name}
                    WHERE {unit} AND w.`DsWeaponId` IS NULL;
                    """));
            }
            else if (after != null && (before != after || name != previousName))
            {
                builder.Sql(Invariant($"""
                    UPDATE `DsWeapons` w
                    JOIN `DsUnits` u ON u.`DsUnitId` = w.`DsUnitId`
                    LEFT JOIN `DsWeapons` other ON other.`DsUnitId` = w.`DsUnitId`
                        AND other.`Name` = {name} AND other.`DsWeaponId` <> w.`DsWeaponId`
                    SET w.`Name` = {name}, w.`Attacks` = {after.Hits}, w.`Damage` = {after.Damage},
                        w.`DamagePerUpgrade` = {after.Scaling}, w.`CanTarget` = {(int)after.Targets},
                        w.`Range` = {after.Range}, w.`AttackSpeed` = {after.Interval}
                    WHERE {unit} AND w.`Name` = {previousName} AND other.`DsWeaponId` IS NULL
                        AND {Match(before)};
                    """));
            }

            string weapon = $"{unit} AND w.`Name` = {name} AND {Match(after ?? change.After)}";
            ChangeBonus(builder, weapon, id, rollback ? change.NewBonus : change.OldBonus,
                rollback ? change.OldBonus : change.NewBonus, rollback);

            if (after is null)
            {
                // Don't cascade-delete a bonus added after this migration.
                builder.Sql($"""
                    DELETE w FROM `DsWeapons` w
                    JOIN `DsUnits` u ON u.`DsUnitId` = w.`DsUnitId`
                    LEFT JOIN `BonusDamages` b ON b.`DsWeaponId` = w.`DsWeaponId`
                    WHERE {weapon} AND w.`DsWeaponId` = {id} AND b.`BonusDamageId` IS NULL;
                    """);
            }
        }
    }

    private static void ChangeBonus(MigrationBuilder builder, string weapon, int id,
        Bonus? before, Bonus? after, bool rollback)
    {
        if (before == after) return;
        if (before is null && after != null)
        {
            builder.Sql($"""
                INSERT INTO `BonusDamages` (`BonusDamageId`, `DsWeaponId`, `UnitType`, `Damage`, `PerUpgrade`)
                SELECT {id}, w.`DsWeaponId`, {(int)after.Type}, {after.Damage}, {after.Scaling}
                FROM `DsWeapons` w
                JOIN `DsUnits` u ON u.`DsUnitId` = w.`DsUnitId`
                LEFT JOIN `DsWeapons` other ON other.`DsUnitId` = w.`DsUnitId`
                    AND other.`Name` = w.`Name` AND other.`DsWeaponId` <> w.`DsWeaponId`
                LEFT JOIN `BonusDamages` b ON b.`DsWeaponId` = w.`DsWeaponId` AND b.`UnitType` = {(int)after.Type}
                WHERE {weapon} AND other.`DsWeaponId` IS NULL AND b.`BonusDamageId` IS NULL;
                """);
        }
        else if (before != null)
        {
            string action = after is null ? "DELETE b FROM" : "UPDATE";
            string set = after is null ? "" : $"SET b.`Damage` = {after.Damage}, b.`PerUpgrade` = {after.Scaling}";
            string owned = rollback && after is null ? $"AND b.`BonusDamageId` = {id}" : "";
            builder.Sql($"""
                {action} `BonusDamages` b
                JOIN `DsWeapons` w ON w.`DsWeaponId` = b.`DsWeaponId`
                JOIN `DsUnits` u ON u.`DsUnitId` = w.`DsUnitId`
                {set}
                WHERE {weapon} AND b.`UnitType` = {(int)before.Type}
                    AND b.`Damage` = {before.Damage} AND b.`PerUpgrade` = {before.Scaling} {owned};
                """);
        }
    }
}

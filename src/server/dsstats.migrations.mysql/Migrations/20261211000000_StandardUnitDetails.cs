using dsstats.db;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using static System.FormattableString;

namespace dsstats.migrations.mysql.Migrations;

[DbContext(typeof(DsstatsContext))]
[Migration("20261211000000_StandardUnitDetails")]
public sealed partial class StandardUnitDetails : Migration
{
    // Keep the seed independent of the IDs assigned by each catalog import.
    // These negative keys belong to this migration and leave identity sequences alone.
    private const int FirstId = -1211001;

    private static string Quote(string value) => $"'{value.Replace("'", "''")}'";

    private static string Rows<T>(T[] data, Func<T, FormattableString> columns) =>
        string.Join("\nUNION ALL\n", data.Select((item, index) =>
            Invariant($"SELECT {FirstId - index} AS seed_id, {columns(item)}")));

    private static string WeaponRows => Rows(Weapons, w =>
        $"""
        {w.Race} AS race_id, {Quote(w.Unit)} AS unit_name, {Quote(w.Name)} AS item_name,
        {w.Range} AS reach, {w.Speed} AS period_seconds, {w.Attacks} AS hits, {(int)w.Target} AS targets,
        {w.Damage} AS damage_base, {w.PerUpgrade} AS per_level
        """);

    private static string BonusRows => Rows(Bonuses, b =>
        $"""
        {b.Race} AS race_id, {Quote(b.Unit)} AS unit_name, {Quote(b.Weapon)} AS item_name,
        {(int)b.Type} AS type_id, {b.Damage} AS damage_total, {b.PerUpgrade} AS per_level
        """);

    private static string UpgradeRows => Rows(Upgrades, x =>
        $"""
        {x.Race} AS race_id, {Quote(x.Unit)} AS unit_name, {Quote(x.Name)} AS item_name,
        {x.Cost} AS minerals, {x.Tier} AS tier_id, {Quote(x.Description)} AS details
        """);

    private static string AbilityRows => Rows(Abilities, a =>
        $"""
        {a.Race} AS race_id, {Quote(a.Unit)} AS unit_name, {Quote(a.Name)} AS item_name,
        {Quote(a.Requires)} AS prerequisite, {a.Cooldown} AS cd, {a.Energy} AS energy,
        {a.Range} AS reach, {a.Radius} AS radius_value, {(int)a.Target} AS target_id, {Quote(a.Description)} AS details
        """);

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql($"""
            INSERT INTO `DsWeapons` (`DsWeaponId`, `DsUnitId`, `Name`, `Range`, `AttackSpeed`,
                                     `Attacks`, `CanTarget`, `Damage`, `DamagePerUpgrade`)
            SELECT s.seed_id, u.`DsUnitId`, s.item_name, s.reach, s.period_seconds,
                   s.hits, s.targets, s.damage_base, s.per_level
            FROM ({WeaponRows}) s
            JOIN `DsUnits` u ON u.`Commander` = s.race_id AND u.`Name` = s.unit_name
            LEFT JOIN `DsWeapons` w ON w.`DsUnitId` = u.`DsUnitId` AND w.`Name` = s.item_name
            WHERE w.`DsWeaponId` IS NULL;
            """);

        migrationBuilder.Sql($"""
            INSERT INTO `BonusDamages` (`BonusDamageId`, `DsWeaponId`, `UnitType`, `Damage`, `PerUpgrade`)
            SELECT s.seed_id, w.`DsWeaponId`, s.type_id, s.damage_total, s.per_level
            FROM ({BonusRows}) s
            JOIN `DsUnits` u ON u.`Commander` = s.race_id AND u.`Name` = s.unit_name
            JOIN `DsWeapons` w ON w.`DsUnitId` = u.`DsUnitId` AND w.`Name` = s.item_name
            LEFT JOIN `BonusDamages` b ON b.`DsWeaponId` = w.`DsWeaponId` AND b.`UnitType` = s.type_id
            WHERE b.`BonusDamageId` IS NULL;
            """);

        migrationBuilder.Sql($"""
            INSERT INTO `DsUpgrades` (`DsUpgradeId`, `DsUnitId`, `Commander`, `Upgrade`, `Cost`, `RequiredTier`, `Description`)
            SELECT s.seed_id, u.`DsUnitId`, s.race_id, s.item_name, s.minerals, s.tier_id, s.details
            FROM ({UpgradeRows}) s
            JOIN `DsUnits` u ON u.`Commander` = s.race_id AND u.`Name` = s.unit_name
            LEFT JOIN `DsUpgrades` x ON x.`DsUnitId` = u.`DsUnitId` AND x.`Upgrade` = s.item_name
            WHERE x.`DsUpgradeId` IS NULL;
            """);

        // Match through the link table. Different units can have different versions of a spell.
        migrationBuilder.Sql($"""
            INSERT INTO `DsAbilities` (`DsAbilityId`, `Commander`, `Name`, `Requirements`, `Cooldown`, `GlobalTimer`,
                                       `EnergyCost`, `CastRange`, `AoeRadius`, `AbilityTarget`, `Description`)
            SELECT s.seed_id, s.race_id, s.item_name, s.prerequisite, s.cd, FALSE,
                   s.energy, s.reach, s.radius_value, s.target_id, s.details
            FROM ({AbilityRows}) s
            JOIN `DsUnits` u ON u.`Commander` = s.race_id AND u.`Name` = s.unit_name
            LEFT JOIN (`DsAbilityDsUnit` l JOIN `DsAbilities` a ON a.`DsAbilityId` = l.`AbilitiesDsAbilityId`)
                ON l.`DsUnitsDsUnitId` = u.`DsUnitId` AND a.`Name` = s.item_name
            WHERE a.`DsAbilityId` IS NULL;
            """);

        migrationBuilder.Sql($"""
            INSERT INTO `DsAbilityDsUnit` (`AbilitiesDsAbilityId`, `DsUnitsDsUnitId`)
            SELECT a.`DsAbilityId`, u.`DsUnitId`
            FROM ({AbilityRows}) s
            JOIN `DsUnits` u ON u.`Commander` = s.race_id AND u.`Name` = s.unit_name
            JOIN `DsAbilities` a ON a.`DsAbilityId` = s.seed_id AND a.`Commander` = s.race_id AND a.`Name` = s.item_name
            LEFT JOIN `DsAbilityDsUnit` l ON l.`AbilitiesDsAbilityId` = a.`DsAbilityId` AND l.`DsUnitsDsUnitId` = u.`DsUnitId`
            WHERE l.`AbilitiesDsAbilityId` IS NULL;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Match both the reserved key and the original owner. Ability links cascade on delete.
        migrationBuilder.Sql($"""
            DELETE FROM `DsAbilities` WHERE (`DsAbilityId`, `Commander`, `Name`) IN
                (SELECT seed_id, race_id, item_name FROM ({AbilityRows}) s);
            """);
        migrationBuilder.Sql($"""
            DELETE FROM `DsUpgrades` WHERE (`DsUpgradeId`, `DsUnitId`, `Upgrade`) IN
                (SELECT s.seed_id, u.`DsUnitId`, s.item_name FROM ({UpgradeRows}) s
                 JOIN `DsUnits` u ON u.`Commander` = s.race_id AND u.`Name` = s.unit_name);
            """);
        migrationBuilder.Sql($"""
            DELETE FROM `BonusDamages` WHERE (`BonusDamageId`, `DsWeaponId`, `UnitType`) IN
                (SELECT s.seed_id, w.`DsWeaponId`, s.type_id FROM ({BonusRows}) s
                 JOIN `DsUnits` u ON u.`Commander` = s.race_id AND u.`Name` = s.unit_name
                 JOIN `DsWeapons` w ON w.`DsUnitId` = u.`DsUnitId` AND w.`Name` = s.item_name);
            """);
        migrationBuilder.Sql($"""
            DELETE FROM `DsWeapons` WHERE (`DsWeaponId`, `DsUnitId`, `Name`) IN
                (SELECT s.seed_id, u.`DsUnitId`, s.item_name FROM ({WeaponRows}) s
                 JOIN `DsUnits` u ON u.`Commander` = s.race_id AND u.`Name` = s.unit_name);
            """);
    }
}

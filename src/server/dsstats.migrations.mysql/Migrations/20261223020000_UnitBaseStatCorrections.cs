using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using static dsstats.shared.Commander;

namespace dsstats.migrations.mysql.Migrations;

[DbContext(typeof(DsstatsContext))]
[Migration("20261223020000_UnitBaseStatCorrections")]
public sealed class UnitBaseStatCorrections : Migration
{
    private sealed record Change(Commander Commander, string Unit, decimal Before, decimal After);

    protected override void Up(MigrationBuilder migrationBuilder) => Apply(migrationBuilder, rollback: false);
    protected override void Down(MigrationBuilder migrationBuilder) => Apply(migrationBuilder, rollback: true);

    private static void Apply(MigrationBuilder builder, bool rollback)
    {
        // Match each field independently so an unrelated balance edit survives in either direction.
        // Skip duplicate profiles. Speed is a FLOAT stored to two decimal places.
        void Update(string column, Change[] changes)
        {
            var rows = string.Join("\nUNION ALL\n", changes.Select(change =>
            {
                string name = change.Unit.Replace("'", "''");
                var (fromValue, toValue) = rollback
                    ? (change.After, change.Before)
                    : (change.Before, change.After);
                return FormattableString.Invariant(
                    $"SELECT {(int)change.Commander} AS commander_id, '{name}' AS unit_name, {fromValue} AS old_value, {toValue} AS new_value");
            }));
            string condition = column == "Speed"
                ? "ABS(u.`Speed` - s.old_value) < 0.0001"
                : $"u.`{column}` = s.old_value";

            builder.Sql($"""
                UPDATE `DsUnits` AS u
                JOIN ({rows}) AS s ON u.`Commander` = s.commander_id AND u.`Name` = s.unit_name
                LEFT JOIN `DsUnits` AS other ON other.`Commander` = u.`Commander`
                    AND other.`Name` = u.`Name` AND other.`DsUnitId` <> u.`DsUnitId`
                SET u.`{column}` = s.new_value
                WHERE other.`DsUnitId` IS NULL AND {condition};
                """);
        }

        // Frozen comparison of 61 profiles against Direct Strike 2cf9848cb9d2,
        // balance 3ec7e730b73b and SC2 5.0.17.98745. Includes worker-granted
        // modifiers (Raynor's bunker, Zeratul's Charge). Speed uses Faster seconds.
        Update("Life",
        [
            new(Fenix, "Kaldalis", 180, 400),
            new(Nova, "Missile Turret", 250, 500),
            new(Protoss, "Colossus", 200, 250),
            new(Protoss, "Mothership", 1, 350),
            new(Raynor, "Bunker", 400, 600),
            new(Stetmann, "Mecha Hydralisk", 850, 80),
            new(Terran, "Cyclone", 130, 120),
            new(Terran, "Ghost", 100, 125),
            new(Terran, "Medivac", 45, 150),
            new(Zerg, "Lurker", 200, 190),
        ]);

        Update("Shields",
        [
            new(Protoss, "Colossus", 150, 100),
            new(Protoss, "Mothership", 250, 350),
        ]);

        Update("Armor",
        [
            new(Abathur, "Toxic Nest", 0, 1),
            new(Dehaka, "Explosive Creeper", 1, 0),
            new(Fenix, "Observer", 1, 0),
            new(Horner, "Missile Turret", 0, 1),
            new(Mengsk, "Missile Turret", 0, 1),
            new(Nova, "Missile Turret", 0, 1),
            new(Raynor, "Missile Turret", 0, 1),
            new(Stukov, "Infested Missile Turret", 0, 1),
            new(Stukov, "Overseer", 0, 1),
            new(Swann, "Devastation Turret", 0, 1),
            new(Swann, "Missile Turret", 0, 1),
            new(Terran, "Cyclone", 0, 1),
            new(Zeratul, "Xel'Naga Watcher", 1, 0),
            new(Zerg, "Roach", 0, 1),
        ]);

        Update("Cost",
        [
            new(Mengsk, "Sky Fury", 425, 450),
            new(Protoss, "Stalker", 125, 115),
            new(Raynor, "Dusk Wings", 200, 190),
            new(Swann, "Drakken Laser Drill", 200, 150),
            new(Terran, "Cyclone", 125, 140),
            new(Terran, "Viking", 180, 190),
            new(Zagara, "Roach", 65, 60),
            new(Zeratul, "Honor Guard", 80, 75),
            new(Zerg, "Ravager", 145, 140),
            new(Zerg, "Ultralisk", 335, 325),
        ]);

        Update("Tier",
        [
            new(Alarak, "Havoc", 1, 2),
            new(Dehaka, "Primal Wurm", 1, 2),
            new(Fenix, "Disruptor", 2, 3),
            new(Karax, "Shield Battery", 1, 2),
            new(Zeratul, "Honor Guard", 2, 1),
            new(Zeratul, "Telbrus", 0, 2),
            new(Zeratul, "Xel'Naga Abrogator", 0, 2),
            new(Zeratul, "Xel'Naga Ambusher", 2, 1),
            new(Zeratul, "Xel'Naga Enforcer", 2, 3),
            new(Zeratul, "Xel'Naga Shieldguard", 2, 1),
            new(Zeratul, "Zeratul", 2, 1),
        ]);

        Update("Speed",
        [
            new(Abathur, "Locust", 2.25m, 2.62m),
            new(Abathur, "Swarm Host", 2.25m, 3.15m),
            new(Abathur, "Swarm Queen", 2.25m, 3.15m),
            new(Dehaka, "Primal Locusts", 1.88m, 2.62m),
            new(Fenix, "Clolarion", 2.62m, 2.98m),
            new(Kerrigan, "Broodling", 3.84m, 4.13m),
            new(Kerrigan, "Kerrigan", 3.15m, 4.2m),
            new(Stetmann, "Mecha Ravager", 3, 4.2m),
            new(Stetmann, "Mecha Roach", 3, 4.2m),
            new(Stukov, "Volatile Infested", 175, 1.75m),
            new(Swann, "Drakken Laser Drill", 3.15m, 0),
            new(Zagara, "Splitterling Spawn", 2.95m, 4.13m),
            new(Zeratul, "Honor Guard", 0, 4.13m),
            new(Zeratul, "Telbrus", 0, 3.85m),
            new(Zeratul, "Void Templar", 0, 3.94m),
            new(Zeratul, "Xel'Naga Abrogator", 0, 3.15m),
            new(Zeratul, "Xel'Naga Ambusher", 0, 4.13m),
            new(Zeratul, "Xel'Naga Enforcer", 0, 3.15m),
            new(Zeratul, "Xel'Naga Shieldguard", 0, 3.15m),
            new(Zeratul, "Xel'Naga Watcher", 0, 2.62m),
            new(Zeratul, "Zeratul", 0, 4.2m),
        ]);

        Update("StartingEnergy",
        [
            new(Karax, "Shield Battery", 0, 50),
            new(Protoss, "High Templar", 0, 50),
            new(Protoss, "Oracle", 0, 50),
            new(Protoss, "Phoenix", 0, 50),
            new(Protoss, "Sentry", 0, 50),
            new(Stukov, "Infested Banshee", 0, 50),
            new(Zeratul, "Xel'Naga Shieldguard", 0, 50),
        ]);

        Update("MaxEnergy",
        [
            new(Karax, "Shield Battery", 0, 200),
            new(Protoss, "High Templar", 0, 200),
            new(Protoss, "Oracle", 0, 200),
            new(Protoss, "Phoenix", 0, 200),
            new(Protoss, "Sentry", 0, 200),
            new(Stukov, "Infested Banshee", 0, 200),
            new(Zeratul, "Xel'Naga Shieldguard", 0, 200),
        ]);

        Update("MovementType",
        [
            new(Mengsk, "Blackhammer", (int)WeaponTarget.Air, (int)WeaponTarget.Ground),
            new(Mengsk, "Earthsplitter Ordnance", (int)WeaponTarget.Air, (int)WeaponTarget.Ground),
            new(Terran, "Raven", (int)WeaponTarget.Ground, (int)WeaponTarget.Air),
        ]);
    }
}

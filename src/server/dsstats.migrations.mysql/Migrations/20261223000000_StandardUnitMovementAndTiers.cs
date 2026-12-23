using dsstats.db;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace dsstats.migrations.mysql.Migrations;

[DbContext(typeof(DsstatsContext))]
[Migration("20261223000000_StandardUnitMovementAndTiers")]
public sealed class StandardUnitMovementAndTiers : Migration
{
    private const int Protoss = 1, Terran = 2, Zerg = 3;

    // Frozen Direct Strike 2cf9848cb9d2 worker cards -> placement ability -> Execute requirement.
    // No tier gate means tier 1. MothershipPlace has its own tier 3 and uniqueness requirement.
    // Resolve EffectData.SpawnUnit (Observer, not the ArtanisObserver placement placeholder).
    // CUnit.Speed comes from SC2 5.0.17.98745 Liberty/Swarm/Void plus the replay's 3ec7e730b73b
    // balance data and Direct Strike overrides. Use base forms before upgrades, buffs and creep.
    // The single Viking profile uses VikingFighter. Both Thor forms share their speed and tier.
    private static readonly (int Race, string Name, int Tier, decimal Speed)[] Units =
    [
        (Protoss, "Adept", 1, 2.5m),
        (Protoss, "Archon", 2, 2.8125m),
        (Protoss, "Carrier", 3, 1.875m),
        (Protoss, "Colossus", 3, 2.25m),
        (Protoss, "Dark Templar", 2, 2.8125m),
        (Protoss, "Disruptor", 2, 2.25m),
        (Protoss, "High Templar", 2, 2.0156m),
        (Protoss, "Immortal", 2, 2.25m),
        (Protoss, "Mothership", 3, 1.6054m),
        (Protoss, "Observer", 2, 2.0156m),
        (Protoss, "Oracle", 2, 4m),
        (Protoss, "Phoenix", 2, 4.25m),
        (Protoss, "Sentry", 1, 2.5m),
        (Protoss, "Stalker", 1, 2.9531m),
        (Protoss, "Tempest", 3, 2.25m),
        (Protoss, "Void Ray", 2, 2.75m),
        (Protoss, "Zealot", 1, 2.25m),

        (Terran, "Banshee", 2, 2.75m),
        (Terran, "Battlecruiser", 3, 1.875m),
        (Terran, "Cyclone", 2, 3.375m),
        (Terran, "Ghost", 2, 2.75m),
        (Terran, "Hellbat", 2, 2.25m),
        (Terran, "Hellion", 2, 4.25m),
        (Terran, "Liberator", 2, 3.375m),
        (Terran, "Marauder", 1, 2.25m),
        (Terran, "Marine", 1, 2.25m),
        (Terran, "Medivac", 2, 2.5m),
        (Terran, "Raven", 2, 2.9492m),
        (Terran, "Reaper", 1, 3.75m),
        (Terran, "Siege Tank", 2, 2.25m),
        (Terran, "Thor", 3, 1.875m),
        (Terran, "Viking", 2, 2.75m),
        (Terran, "Widow Mine", 2, 2.8125m),

        (Zerg, "Baneling", 1, 2.5m),
        (Zerg, "Brood Lord", 3, 1.6015m),
        (Zerg, "Corruptor", 2, 3.375m),
        (Zerg, "Hydralisk", 2, 2.25m),
        (Zerg, "Infestor", 2, 2.25m),
        (Zerg, "Lurker", 2, 2.9531m),
        (Zerg, "Mutalisk", 2, 4m),
        (Zerg, "Overseer", 2, 1.875m),
        (Zerg, "Queen", 1, 0.9375m),
        (Zerg, "Ravager", 2, 2.75m),
        (Zerg, "Roach", 1, 2.25m),
        (Zerg, "Swarm Host", 2, 2.25m),
        (Zerg, "Ultralisk", 3, 2.9531m),
        (Zerg, "Viper", 3, 2.9531m),
        (Zerg, "Zergling", 1, 2.9531m),
    ];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Convert catalog game seconds to Faster real-time seconds, using the existing
        // profile precision (e.g. Marine 2.25 -> 3.15, Carrier 1.875 -> 2.62).
        var rows = string.Join("\nUNION ALL\n", Units.Select(unit =>
        {
            var speed = decimal.Round(unit.Speed * 1.4m, 2, MidpointRounding.ToEven);
            return FormattableString.Invariant(
                $"SELECT {unit.Race} AS race_id, '{unit.Name}' AS unit_name, {unit.Tier} AS tier_id, {speed} AS move_speed");
        }));

        migrationBuilder.Sql($"""
            UPDATE `DsUnits` AS u
            JOIN ({rows}) AS s ON u.`Commander` = s.race_id AND u.`Name` = s.unit_name
            SET u.`Speed` = IF(u.`Speed` = 0, s.move_speed, u.`Speed`),
                u.`Tier` = IF(u.`Tier` = 0, s.tier_id, u.`Tier`)
            WHERE u.`Speed` = 0 OR u.`Tier` = 0;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // This data correction is compatible with older versions. An existing value
        // equal to the backfill cannot be distinguished from one we supplied.
    }
}

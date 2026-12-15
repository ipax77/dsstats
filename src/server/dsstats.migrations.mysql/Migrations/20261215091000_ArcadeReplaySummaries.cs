using dsstats.db;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace dsstats.migrations.mysql.Migrations;

[DbContext(typeof(DsstatsContext))]
[Migration("20261215091000_ArcadeReplaySummaries")]
public sealed class ArcadeReplaySummaries : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.RenameTable("ArcadeReplayS2gsHashes", newName: "ArcadeReplaySummaries");
        migrationBuilder.AddColumn<long>("RandomSeed", "ArcadeReplaySummaries", type: "bigint", nullable: true);
        migrationBuilder.AddColumn<int>("DurationSeconds", "ArcadeReplaySummaries", type: "int", nullable: true);
        migrationBuilder.AddColumn<DateTime>("EndedAt", "ArcadeReplaySummaries", type: "datetime(6)", nullable: true);
        migrationBuilder.AddColumn<int>("LobbyMode", "ArcadeReplaySummaries", type: "int", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("RandomSeed", "ArcadeReplaySummaries");
        migrationBuilder.DropColumn("DurationSeconds", "ArcadeReplaySummaries");
        migrationBuilder.DropColumn("EndedAt", "ArcadeReplaySummaries");
        migrationBuilder.DropColumn("LobbyMode", "ArcadeReplaySummaries");
        migrationBuilder.RenameTable("ArcadeReplaySummaries", newName: "ArcadeReplayS2gsHashes");
    }
}

using dsstats.db;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace dsstats.migrations.sqlite.Migrations;

[DbContext(typeof(DsstatsContext))]
[Migration("20261215091000_ArcadeReplaySummaries")]
public sealed class ArcadeReplaySummaries : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.RenameTable("ArcadeReplayS2gsHashes", newName: "ArcadeReplaySummaries");
        migrationBuilder.AddColumn<long>("RandomSeed", "ArcadeReplaySummaries", type: "INTEGER", nullable: true);
        migrationBuilder.AddColumn<int>("DurationSeconds", "ArcadeReplaySummaries", type: "INTEGER", nullable: true);
        migrationBuilder.AddColumn<DateTime>("EndedAt", "ArcadeReplaySummaries", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<int>("LobbyMode", "ArcadeReplaySummaries", type: "INTEGER", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("ALTER TABLE ArcadeReplaySummaries DROP COLUMN RandomSeed");
        migrationBuilder.Sql("ALTER TABLE ArcadeReplaySummaries DROP COLUMN DurationSeconds");
        migrationBuilder.Sql("ALTER TABLE ArcadeReplaySummaries DROP COLUMN EndedAt");
        migrationBuilder.Sql("ALTER TABLE ArcadeReplaySummaries DROP COLUMN LobbyMode");
        migrationBuilder.RenameTable("ArcadeReplaySummaries", newName: "ArcadeReplayS2gsHashes");
    }
}

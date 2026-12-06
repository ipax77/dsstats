using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace dsstats.migrations.postgresql.Migrations;

public partial class UniqueReplayArcadeLinks : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Deliberately do not choose historical winners or delete data here.
        // Resolve duplicate/orphan links before applying this migration.
        migrationBuilder.CreateIndex(
            name: "IX_ReplayArcadeMatches_ReplayId",
            table: "ReplayArcadeMatches", column: "ReplayId", unique: true);
        migrationBuilder.CreateIndex(
            name: "IX_ReplayArcadeMatches_ArcadeReplayId",
            table: "ReplayArcadeMatches", column: "ArcadeReplayId", unique: true);
        migrationBuilder.AddForeignKey(
            name: "FK_ReplayArcadeMatches_Replays_ReplayId",
            table: "ReplayArcadeMatches", column: "ReplayId",
            principalTable: "Replays", principalColumn: "ReplayId",
            onDelete: ReferentialAction.Cascade);
        migrationBuilder.AddForeignKey(
            name: "FK_ReplayArcadeMatches_ArcadeReplays_ArcadeReplayId",
            table: "ReplayArcadeMatches", column: "ArcadeReplayId",
            principalTable: "ArcadeReplays", principalColumn: "ArcadeReplayId",
            onDelete: ReferentialAction.Cascade);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_ReplayArcadeMatches_Replays_ReplayId", table: "ReplayArcadeMatches");
        migrationBuilder.DropForeignKey(
            name: "FK_ReplayArcadeMatches_ArcadeReplays_ArcadeReplayId", table: "ReplayArcadeMatches");
        migrationBuilder.DropIndex(
            name: "IX_ReplayArcadeMatches_ReplayId", table: "ReplayArcadeMatches");
        migrationBuilder.DropIndex(
            name: "IX_ReplayArcadeMatches_ArcadeReplayId", table: "ReplayArcadeMatches");
    }
}

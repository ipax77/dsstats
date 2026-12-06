using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace dsstats.migrations.mysql.Migrations
{
    /// <inheritdoc />
    public partial class PlayerReplayCounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PlayerReplayCounts",
                columns: table => new
                {
                    PlayerId = table.Column<int>(type: "int", nullable: false),
                    DsstatsReplayCount = table.Column<long>(type: "bigint", nullable: false),
                    ArcadeReplayCount = table.Column<long>(type: "bigint", nullable: false),
                    MatchedReplayCount = table.Column<long>(type: "bigint", nullable: false),
                    AsOfUtc = table.Column<DateTime>(type: "datetime(6)", precision: 6, nullable: false),
                    PublishedAtUtc = table.Column<DateTime>(type: "datetime(6)", precision: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlayerReplayCounts", x => x.PlayerId);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ReplayPlayers_PlayerId_ReplayId",
                table: "ReplayPlayers",
                columns: new[] { "PlayerId", "ReplayId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReplayArcadeMatches_ReplayId_ArcadeReplayId",
                table: "ReplayArcadeMatches",
                columns: new[] { "ReplayId", "ArcadeReplayId" });

            migrationBuilder.CreateIndex(
                name: "IX_ArcadeReplayPlayers_PlayerId_ArcadeReplayId",
                table: "ArcadeReplayPlayers",
                columns: new[] { "PlayerId", "ArcadeReplayId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PlayerReplayCounts");

            migrationBuilder.DropIndex(
                name: "IX_ReplayPlayers_PlayerId_ReplayId",
                table: "ReplayPlayers");

            migrationBuilder.DropIndex(
                name: "IX_ReplayArcadeMatches_ReplayId_ArcadeReplayId",
                table: "ReplayArcadeMatches");

            migrationBuilder.DropIndex(
                name: "IX_ArcadeReplayPlayers_PlayerId_ArcadeReplayId",
                table: "ArcadeReplayPlayers");
        }
    }
}
